using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.PowerShell.Commands;

namespace PwrZTree.Tests;

/// <summary>
/// The console runspace eXecute runs commands in: never the caller's thread,
/// the user's $Tagged by reference, their profile and location.
/// </summary>
public sealed class ConsoleSpaceTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-console-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // As the Engine: Bypass on Windows, so the test's profile script may run.
    private static InitialSessionState State()
    {
        var state = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows())
        {
            state.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
        }

        return state;
    }

    private ConsoleSpace Start(TagSet? tags = null, bool loadProfile = false, Action<string>? output = null) =>
        ConsoleSpace.Start(_engine.Session, tags, loadProfile, output, 80, State());

    [Fact]
    public async Task Work_runs_on_the_consoles_own_thread_in_its_own_runspace()
    {
        using var space = Start();

        var (thread, runspace) = await space.InvokeAsync(_ => (Environment.CurrentManagedThreadId, Runspace.DefaultRunspace));

        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
        Assert.NotNull(runspace);
        Assert.NotEqual(_engine.Runspace.InstanceId, runspace.InstanceId);
    }

    [Fact]
    public async Task A_command_that_runs_for_ever_never_holds_the_caller_and_stops_on_request()
    {
        using var space = Start();
        var prompt = await space.InvokeAsync(s => new PromptLine(s));

        var running = space.InvokeAsync(_ => prompt.Run("while ($true) { Start-Sleep -Milliseconds 100 }", _ => { }, 80));
        while (!prompt.IsRunning)
        {
            await Task.Delay(20);
        }

        await Task.Delay(300);
        Assert.False(running.IsCompleted); // the caller went on
        Assert.True(space.IsBusy);

        prompt.Stop(); // Ctrl-C
        Assert.False(await running.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Work_runs_one_piece_at_a_time_in_the_order_posted()
    {
        using var space = Start();
        var order = new List<int>();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => space.InvokeAsync(_ => order.Add(i))));

        Assert.Equal(Enumerable.Range(0, 20), order);
    }

    [Fact]
    public async Task Tagged_in_the_console_is_the_users_set_by_reference()
    {
        var file = Path.Combine(_dir, "a.txt");
        File.WriteAllText(file, "a");
        var tags = new TagSet();
        using var space = Start(tags);

        await space.InvokeAsync(s => new PromptLine(s).Run($"$Tagged = Get-Item -LiteralPath '{file}'", _ => { }, 80)); // as typed at its prompt

        Assert.Single(tags);
        Assert.Equal(file, ((FileInfo)tags[0].BaseObject).FullName);
    }

    [Fact]
    public async Task A_line_run_in_the_console_is_in_the_users_history_too()
    {
        using var space = Start();
        var prompt = await space.InvokeAsync(s => new PromptLine(s));
        var before = _engine.Invoke<int>("@(Get-History).Count");

        // Copied inside a pipeline of the user's runspace, as the UI does
        // (it runs inside the host's prompt pipeline): Add-History needs one.
        void Copy()
        {
            using var ps = PowerShell.Create();
            ps.Runspace = _engine.Runspace;
            ps.AddScript("param($prompt, $session) $prompt.CopyLastHistoryTo($session)").AddArgument(prompt).AddArgument(_engine.Session).Invoke();
            Assert.False(ps.HadErrors, string.Join("; ", ps.Streams.Error));
        }

        await space.InvokeAsync(_ => prompt.Run("Write-Error 'boom'", _ => { }, 80));
        Copy();
        Copy(); // once only
        await space.InvokeAsync(_ => prompt.Run("   ", _ => { }, 80)); // a blank line is no history
        Copy();

        Assert.Equal(before + 1, _engine.Invoke<int>("@(Get-History).Count"));
        var entry = _engine.Invoke<HistoryInfo>("Get-History -Count 1");
        Assert.Equal("Write-Error 'boom'", entry.CommandLine);
        Assert.Equal(PipelineState.Failed, entry.ExecutionStatus);
        Assert.True(entry.EndExecutionTime >= entry.StartExecutionTime);
    }

    [Fact]
    public async Task It_loads_the_users_profile_and_shows_what_the_profile_writes()
    {
        var profile = Path.Combine(_dir, "profile.ps1");
        File.WriteAllText(profile, "function global:Get-FromProfile { 'from the profile' }\nWrite-Host 'profile says hello'\n");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
        var output = new System.Text.StringBuilder();

        using var space = Start(loadProfile: true, output: text => { lock (output) { output.Append(text); } });
        var result = await space.InvokeAsync(s => s.InvokeCommand.InvokeScript("Get-FromProfile").Single().BaseObject);

        Assert.Equal("from the profile", result);
        lock (output)
        {
            Assert.Contains("profile says hello", output.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_drive_the_user_made_after_the_console_started_is_mirrored_into_it()
    {
        using var space = Start();
        _engine.Run($"New-PSDrive -Name Later -PSProvider FileSystem -Root '{_dir}' -Scope Global | Out-Null");
        var drive = DriveSpec.Of(_engine.Session, "Later:\\");

        var location = await space.InvokeAsync(s =>
        {
            ConsoleSpace.Mirror(s, drive);
            s.Path.SetLocation("Later:\\");
            return s.Path.CurrentFileSystemLocation.ProviderPath;
        });

        Assert.Equal(_dir, location.TrimEnd('\\', '/'), ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task It_starts_where_the_user_is()
    {
        _engine.Run($"Set-Location -LiteralPath '{_dir}'");
        try
        {
            using var space = Start();

            var location = await space.InvokeAsync(s => s.Path.CurrentFileSystemLocation.ProviderPath);

            Assert.Equal(_dir, location, ignoreCase: OperatingSystem.IsWindows());
        }
        finally
        {
            _engine.Run("Set-Location -LiteralPath ([IO.Path]::GetTempPath())");
        }
    }
}
