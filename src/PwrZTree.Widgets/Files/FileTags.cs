namespace PwrZTree.Widgets;

/// <summary>
/// The tag set a file window reads and edits. The module's is <c>$Tagged</c>,
/// a live PowerShell variable shared with the prompt and scripts, so tags
/// may also change from outside the UI: <see cref="Changed"/> says so.
/// </summary>
public interface IFileTags
{
    /// <summary>Whether <paramref name="entry"/> is tagged.</summary>
    bool IsTagged(FileEntry entry);

    /// <summary>Tags or untags <paramref name="entries"/>, as one change.</summary>
    void SetTagged(IEnumerable<FileEntry> entries, bool tagged);

    /// <summary>Raised after the set changed, on the thread that changed it.</summary>
    event EventHandler? Changed;
}

/// <summary>A tag set of <see cref="FileEntry.Path"/>s, for hosts without PowerShell and for tests.</summary>
public sealed class FileTags : IFileTags
{
    private readonly HashSet<string> _paths;

    /// <summary>Paths compared with <paramref name="comparer"/> (default: exactly).</summary>
    public FileTags(StringComparer? comparer = null) => _paths = new HashSet<string>(comparer ?? StringComparer.Ordinal);

    /// <summary>How many are tagged.</summary>
    public int Count => _paths.Count;

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public bool IsTagged(FileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _paths.Contains(entry.Path);
    }

    /// <inheritdoc/>
    public void SetTagged(IEnumerable<FileEntry> entries, bool tagged)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var changed = false;
        foreach (var entry in entries)
        {
            changed |= tagged ? _paths.Add(entry.Path) : _paths.Remove(entry.Path);
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
