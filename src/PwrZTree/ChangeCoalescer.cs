namespace PwrZTree;

/// <summary>
/// Collects change keys (e.g. container paths) from any thread and hands
/// them over in batches, at most once per interval: a copy of 10,000 files
/// into one folder becomes a few refreshes of that folder, not 10,000.
/// </summary>
/// <remarks>
/// The first change of a batch waits one interval, so changes arriving
/// together are delivered together. <see cref="Flush"/> delivers at once
/// (when a job ends). The callback runs on the timer's or the caller's
/// thread; post to the UI thread from it.
/// </remarks>
public sealed class ChangeCoalescer : IDisposable
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _pending;
    private readonly Action<IReadOnlyCollection<string>> _deliver;
    private readonly TimeSpan _interval;
    private readonly ITimer _timer;
    private bool _armed;

    /// <summary>Batches keys compared with <paramref name="comparer"/> and delivers them to <paramref name="deliver"/>.</summary>
    public ChangeCoalescer(
        TimeSpan interval,
        Action<IReadOnlyCollection<string>> deliver,
        IEqualityComparer<string>? comparer = null,
        TimeProvider? time = null)
    {
        _interval = interval;
        _deliver = deliver ?? throw new ArgumentNullException(nameof(deliver));
        _pending = new HashSet<string>(comparer ?? StringComparer.Ordinal);
        _timer = (time ?? TimeProvider.System).CreateTimer(
            _ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Records a change; delivered with the next batch.</summary>
    public void Add(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            if (_pending.Add(key) && !_armed)
            {
                _armed = true;
                _timer.Change(_interval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>Delivers what is pending now, if anything.</summary>
    public void Flush()
    {
        string[] batch;
        lock (_gate)
        {
            _armed = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (_pending.Count == 0)
            {
                return;
            }

            batch = [.. _pending];
            _pending.Clear();
        }

        _deliver(batch);
    }

    /// <summary>Stops the timer; pending changes are dropped.</summary>
    public void Dispose() => _timer.Dispose();
}
