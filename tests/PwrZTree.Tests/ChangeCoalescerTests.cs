using Microsoft.Extensions.Time.Testing;

namespace PwrZTree.Tests;

/// <summary>Many changes become few deliveries.</summary>
public sealed class ChangeCoalescerTests : IDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly List<string[]> _batches = [];
    private readonly ChangeCoalescer _changes;

    public ChangeCoalescerTests()
    {
        _changes = new ChangeCoalescer(TimeSpan.FromMilliseconds(250), b => _batches.Add([.. b.Order(StringComparer.Ordinal)]), StringComparer.OrdinalIgnoreCase, _time);
    }

    public void Dispose() => _changes.Dispose();

    [Fact]
    public void Changes_within_an_interval_arrive_once_and_distinct()
    {
        for (var i = 0; i < 1000; i++)
        {
            _changes.Add(i % 2 == 0 ? @"Z:\dst" : @"z:\DST\sub");
        }

        _changes.Add(@"Z:\DST");
        _time.Advance(TimeSpan.FromMilliseconds(249));
        Assert.Empty(_batches);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal([[@"Z:\dst", @"z:\DST\sub"]], _batches);
    }

    [Fact]
    public void A_later_change_starts_a_new_batch()
    {
        _changes.Add("a");
        _time.Advance(TimeSpan.FromMilliseconds(250));
        _changes.Add("b");
        _time.Advance(TimeSpan.FromMilliseconds(250));
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([["a"], ["b"]], _batches);
    }

    [Fact]
    public void Flush_delivers_at_once_and_disarms_the_timer()
    {
        _changes.Add("a");
        _changes.Flush();
        _changes.Flush();
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal([["a"]], _batches);
    }
}
