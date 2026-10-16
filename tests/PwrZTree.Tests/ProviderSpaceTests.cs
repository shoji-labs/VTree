using System.Management.Automation;

namespace PwrZTree.Tests;

/// <summary>The runspace where provider reads run off the UI thread.</summary>
public sealed class ProviderSpaceTests : IDisposable
{
    private readonly ProviderSpace _space = new();

    public void Dispose() => _space.Dispose();

    private async Task<int> ThreadOfSpaceAsync() =>
        (int)(await _space.InvokeAsync("[Environment]::CurrentManagedThreadId", null, null, default)).Single().BaseObject;

    [Fact]
    public async Task Pipelines_run_on_one_thread_of_its_own()
    {
        var first = await ThreadOfSpaceAsync();
        var second = await ThreadOfSpaceAsync();

        Assert.NotEqual(Environment.CurrentManagedThreadId, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Concurrent_calls_take_turns_in_order()
    {
        var calls = Enumerable.Range(0, 5)
            .Select(i => _space.InvokeAsync("param($i) $global:order += ,$i", new Dictionary<string, object?> { ["i"] = i }, null, default))
            .ToList();
        await Task.WhenAll(calls);

        var order = await _space.InvokeAsync("$global:order", null, null, default);
        Assert.Equal([0, 1, 2, 3, 4], order.Select(o => (int)o.BaseObject));
    }

    [Fact]
    public async Task Cancelling_stops_the_running_pipeline()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _space.InvokeAsync("Start-Sleep -Seconds 30", null, null, cancel.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.Single(await _space.InvokeAsync("'still usable'", null, null, default));
    }

    [Fact]
    public async Task A_stopping_error_faults_the_task()
    {
        await Assert.ThrowsAnyAsync<RuntimeException>(
            () => _space.InvokeAsync("Get-Item -LiteralPath '/no/such/item' -ErrorAction Stop", null, null, default));
    }

    [Fact]
    public async Task A_users_drive_is_mirrored_before_the_read()
    {
        using var engine = new Engine();
        var dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;
        try
        {
            engine.Run($"New-PSDrive -Name Mine -PSProvider FileSystem -Root '{dir}' | Out-Null");
            var spec = DriveSpec.Of(engine.Session, "Mine:\\");

            var root = await _space.InvokeAsync("(Get-PSDrive Mine).Root", null, spec, default);

            Assert.Equal(dir, (string)root.Single().BaseObject);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }
}
