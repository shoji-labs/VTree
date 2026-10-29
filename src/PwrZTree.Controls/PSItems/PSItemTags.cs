using ShojiTty.Controls;
namespace PwrZTree.Controls;

/// <summary>
/// The tag set a item list reads and edits. The module's is <c>$Tagged</c>,
/// a live PowerShell variable shared with the prompt and scripts, so tags
/// may also change from outside the UI: <see cref="Changed"/> says so.
/// </summary>
public interface IPSItemTags
{
    /// <summary>Whether <paramref name="entry"/> is tagged.</summary>
    bool IsTagged(PSItemEntry entry);

    /// <summary>Tags or untags <paramref name="entries"/>, as one change.</summary>
    void SetTagged(IEnumerable<PSItemEntry> entries, bool tagged);

    /// <summary>Raised after the set changed, on the thread that changed it.</summary>
    event EventHandler? Changed;
}

/// <summary>A tag set of <see cref="PSItemEntry.Path"/>s, for hosts without PowerShell and for tests.</summary>
public sealed class PSItemTags : IPSItemTags
{
    private readonly HashSet<string> _paths;

    /// <summary>Paths compared with <paramref name="comparer"/> (default: exactly).</summary>
    public PSItemTags(StringComparer? comparer = null) => _paths = new HashSet<string>(comparer ?? StringComparer.Ordinal);

    /// <summary>How many are tagged.</summary>
    public int Count => _paths.Count;

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <inheritdoc/>
    public bool IsTagged(PSItemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return _paths.Contains(entry.Path);
    }

    /// <inheritdoc/>
    public void SetTagged(IEnumerable<PSItemEntry> entries, bool tagged)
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
