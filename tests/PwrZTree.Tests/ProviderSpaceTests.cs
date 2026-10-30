namespace PwrZTree.Tests;

/// <summary>Reads run in a small pool: a slow one never holds up the others.</summary>
public sealed class ProviderSpaceTests : IDisposable
{
    private const string QuickResult = "quick";
    private const string Quick = $"'{QuickResult}'";
    private const string Slow = "Start-Sleep -Seconds 30; 'slow'";
    private readonly ProviderSpace _space = new();

    public void Dispose() => _space.Dispose();

    private Task<IReadOnlyList<System.Management.Automation.PSObject>> Run(string script, CancellationToken cancellationToken = default) =>
        _space.InvokeAsync(script, null, null, cancellationToken);

    [Fact]
    public async Task A_slow_read_does_not_hold_up_a_quick_one()
    {
        using var stop = new CancellationTokenSource();
        var slow = Run(Slow, stop.Token);

        var quick = await Run(Quick).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(QuickResult, Assert.Single(quick).BaseObject);
        Assert.False(slow.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow);
    }

    [Fact]
    public async Task Reads_one_after_the_other_use_one_runspace()
    {
        var reads = 3;

        for (var i = 0; i < reads; i++)
        {
            await Run(Quick);
        }

        Assert.Equal(1, _space.Opened);
    }

    [Fact]
    public async Task No_more_than_its_size_run_at_once()
    {
        using var stop = new CancellationTokenSource();
        var running = new List<Task>();
        for (var i = 0; i < _space.Size; i++)
        {
            running.Add(Run(Slow, stop.Token));
        }

        var waiting = Run(Quick);
        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.False(waiting.IsCompleted);
        Assert.Equal(_space.Size, _space.Opened);
        await stop.CancelAsync();
        Assert.Equal(QuickResult, Assert.Single(await waiting).BaseObject);
    }
}
