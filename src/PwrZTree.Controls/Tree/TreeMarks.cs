using ShojiTty.Controls;
namespace PwrZTree.Controls;

/// <summary>
/// What a node asks of the user's attention, in order of severity: the tree
/// draws the most severe one found below a node on the path to it.
/// </summary>
public enum Attention
{
    /// <summary>Nothing to see.</summary>
    None = 0,

    /// <summary>Its contents changed since the user last looked.</summary>
    Changed = 1,

    /// <summary>A job is working on it now.</summary>
    Busy = 2,

    /// <summary>Something failed here (a read, an operation).</summary>
    Error = 3,
}

/// <summary>
/// One node's mark: its attention, and for <see cref="Attention.Busy"/> the
/// progress if known (0 to 1) and the work (a job) while it runs, which the
/// tree's <see cref="BusyRing"/> follows when there is no progress.
/// </summary>
public readonly record struct TreeMark(Attention Attention, double? Progress = null, Task? Work = null);

/// <summary>
/// The marks on the tree's nodes ("Status marks" in CLAUDE.md), keyed by
/// node path so they survive re-logging. Part of the tree's model: the view
/// draws them, the host (live tree, jobs) sets and clears them. Use on the
/// UI thread.
/// </summary>
public sealed class TreeMarks
{
    private readonly Dictionary<string, TreeMark> _marks = new(StringComparer.Ordinal);

    /// <summary>The mark on a path, or none.</summary>
    public TreeMark this[string path] => _marks.TryGetValue(path, out var mark) ? mark : default;

    /// <summary>Every marked path.</summary>
    public IReadOnlyDictionary<string, TreeMark> All => _marks;

    /// <summary>Raised after a mark was set or cleared.</summary>
    public event EventHandler? Changed;

    /// <summary>Sets a path's mark; <see cref="Attention.None"/> clears it.</summary>
    public void Set(string path, TreeMark mark)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (mark.Attention == Attention.None ? !_marks.Remove(path) : _marks.TryGetValue(path, out var old) && old == mark)
        {
            return;
        }

        if (mark.Attention != Attention.None)
        {
            _marks[path] = mark;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears a path's mark.</summary>
    public void Clear(string path) => Set(path, default);
}
