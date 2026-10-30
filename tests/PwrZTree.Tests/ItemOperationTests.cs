using System.Management.Automation;
using ShojiTty.Terminal;

namespace PwrZTree.Tests;

/// <summary>
/// Item operations say what they do from the cmdlet's own progress records,
/// then what they did; the terminal's indicator follows them; typed paths
/// resolve and complete as at the prompt.
/// </summary>
public sealed class ItemOperationTests : IDisposable
{
    private const string Verb = "Copy", Subject = "notes.txt", Target = "dst";
    private const string Osc = "\u001b]9;4;", Bel = "\a";
    private const int Running = 1, Failed = 2, Busy = 3, Hidden = 0;

    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public void Dispose()
    {
        _engine.Run("Get-Job | Remove-Job -Force");
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private Task<Job> StartAsync(string script) => new ThreadJobs(_space).StartAsync("probe", script, [], []);

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30); // the first thread job loads its module
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    private static string Indicator(int state, int percent) => $"{Osc}{state};{percent}{Bel}";

    [Fact]
    public async Task While_it_runs_it_says_what_the_cmdlet_reports_with_its_percent()
    {
        const string activity = "Copied 3 of 120 files", status = "1.3 GB of 1.5 GB (685 MB/s)", current = "a.txt"; // Copy-Item's own words
        const int percent = 62;
        var job = await StartAsync($"Write-Progress -Activity '{activity}' -Status '{status}' -CurrentOperation '{current}' -PercentComplete {percent}; Start-Sleep -Seconds 30");
        var operation = new ItemOperation(job, Verb, Subject, Target);
        try
        {
            await UntilAsync(() => operation.Percent is not null, "the progress record");

            Assert.True(operation.IsRunning);
            Assert.Equal(percent, operation.Percent);
            Assert.Equal(ProgressState.Normal, operation.State);
            var line = operation.Describe();
            Assert.Equal($"{Verb} {Subject} → {Target}: {activity} · {status} · {current}", line); // the percent is drawn before it, as a bar
            Assert.DoesNotContain("%", line, StringComparison.Ordinal);
        }
        finally
        {
            job.StopJob();
        }
    }

    [Fact]
    public async Task Without_progress_records_the_items_passed_through_are_the_progress()
    {
        const int items = 4, passedThrough = 3;
        var expectedPercent = passedThrough * 100 / items;
        var job = await StartAsync($"1..{passedThrough}; Start-Sleep -Seconds 30"); // Copy-Item -PassThru with many paths: items, no records
        var operation = new ItemOperation(job, Verb, Subject, Target, items);
        try
        {
            await UntilAsync(() => job.Output.Count == passedThrough, "the items passed through");

            Assert.Equal(expectedPercent, operation.Percent);
            Assert.Contains($"{passedThrough} of {items} items", operation.Describe(), StringComparison.Ordinal);
        }
        finally
        {
            job.StopJob();
        }
    }

    [Fact]
    public async Task A_cmdlet_that_reports_nothing_is_busy()
    {
        var job = await StartAsync("Start-Sleep -Seconds 30");
        var operation = new ItemOperation(job, Verb, Subject, Target);
        try
        {
            Assert.Null(operation.Percent);
            Assert.Equal(ProgressState.Indeterminate, operation.State);
            Assert.EndsWith(": working", operation.Describe(), StringComparison.Ordinal);
        }
        finally
        {
            job.StopJob();
        }
    }

    [Fact]
    public async Task When_it_ends_it_says_what_was_done_or_what_went_wrong()
    {
        const string error = "access denied";
        var done = new ItemOperation(await StartAsync("'ok'"), Verb, Subject, Target);
        var partly = new ItemOperation(await StartAsync($"Write-Error '{error}'; 'the rest'"), Verb, Subject, Target);

        await UntilAsync(() => !done.IsRunning && !partly.IsRunning, "both jobs to end");

        Assert.Equal($"Copied {Subject} → {Target}", done.Describe());
        Assert.Equal(ProgressState.Normal, done.State);
        Assert.Equal(ProgressState.Warning, partly.State); // some items failed, the rest went
        Assert.Contains(error, partly.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_terminal_indicator_follows_the_operations_and_a_failure_stays_red()
    {
        const int percent = 40;
        var output = new MemoryTerminalOutput();
        var indicator = new OperationIndicator(new ShojiTty.Terminal.Terminal(output, new TerminalSize(80, 24)));
        var job = await StartAsync($"Write-Progress -Activity Copy-Item -PercentComplete {percent}; Start-Sleep -Milliseconds 300; throw 'boom'"); // fails: red
        var operation = new ItemOperation(job, Verb, Subject, Target);
        List<ItemOperation> operations = [operation];

        await UntilAsync(() => operation.Percent is not null, "the progress record");
        indicator.Update(operations);
        Assert.Contains(Indicator(Busy, 0), output.Text, StringComparison.Ordinal);       // begun
        Assert.Contains(Indicator(Running, percent), output.Text, StringComparison.Ordinal);

        await UntilAsync(() => !operation.IsRunning, "the job to end");
        indicator.Update(operations);
        Assert.EndsWith(Indicator(Failed, 100), output.Text, StringComparison.Ordinal);   // red, and it stays
        Assert.DoesNotContain(Indicator(Hidden, 0), output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public Task A_typed_path_is_relative_to_PWD_and_stays_on_its_drive() => _engine.OnUiThreadAsync(() =>
    {
        const string drive = "ZT", inside = "dst", outside = "elsewhere";
        var sep = Path.DirectorySeparatorChar;
        Directory.CreateDirectory(Path.Combine(_dir, "src"));
        _engine.Run($"New-PSDrive -Name {drive} -PSProvider FileSystem -Root '{_dir}' | Out-Null; Set-Location {drive}:{sep}src");
        var elsewhere = Path.Combine(Path.GetDirectoryName(_dir)!, outside); // not under ZT: its own drive's path (C:\…, /…)

        Assert.Equal($"{drive}:{sep}{inside}", TypedPath.Resolve(_engine.Session, $"..{sep}{inside}"));
        Assert.Equal(elsewhere, TypedPath.Resolve(_engine.Session, elsewhere));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Tab_completes_paths_as_PowerShell_does_off_the_UI_thread_at_the_users_location() => _engine.OnUiThreadAsync(async () =>
    {
        const string folder = "destination", typedStart = "des";
        const int cursorAtEnd = 3;
        Directory.CreateDirectory(Path.Combine(_dir, folder));
        using var space = ConsoleSpace.Start(_engine.Session, tags: null, loadProfile: false); // starts elsewhere: the location is given

        var completion = await TypedPath.CompleteAsync(space, DriveSpec.Of(_engine.Session, _dir), _dir, "Copy-Item -Destination", typedStart, cursorAtEnd);

        Assert.NotNull(completion);
        Assert.Equal(0, completion.Start);
        Assert.Equal(typedStart.Length, completion.Length);
        Assert.Contains(completion.Choices, c => c.Contains(folder, StringComparison.Ordinal));
    });
}
