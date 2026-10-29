using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>The history window's store: the lists of a <c>ZTW.HST</c> file (<see cref="ZtwHistory"/>), read and written at each change.</summary>
/// <param name="path">The file (<c>$PwrZTreeHistoryPath</c>).</param>
public sealed class ZtwHistoryStore(string path) : IHistoryStore
{
    /// <summary>The file.</summary>
    public string Path { get; } = path ?? throw new ArgumentNullException(nameof(path));

    /// <summary>
    /// A prompt's lists for the window's Tab, and which one is its own:
    /// a rename's (and Copy/Move's "as:") are ZTW's File and Dir lists; any
    /// other prompt has its one list.
    /// </summary>
    public static (IReadOnlyList<HistoryMode> Modes, int Mode) ModesFor(string list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (list is ZtwHistory.FileRename or ZtwHistory.DirectoryRename)
        {
            return ([new("File", ZtwHistory.FileRename), new("Dir", ZtwHistory.DirectoryRename)], list == ZtwHistory.FileRename ? 0 : 1);
        }

        var name = list switch
        {
            ZtwHistory.Destination => "Path",
            ZtwHistory.PSItemSpec => "Filespec",
            ZtwHistory.Execute => "Command",
            _ => list,
        };
        return ([new(name, list)], 0);
    }

    /// <summary>What goes between the line and an entry appended from the window: <c>|</c> chains renames, <c>,</c> joins filespecs (spec §3.6.1).</summary>
    public static string? SeparatorFor(string list) => list switch
    {
        ZtwHistory.FileRename or ZtwHistory.DirectoryRename => "|",
        ZtwHistory.PSItemSpec => ",",
        _ => null,
    };

    /// <inheritdoc/>
    public IReadOnlyList<HistoryItem> Read(string list) =>
        ZtwHistory.Entries(Path, list).Select(e => new HistoryItem(e.Text, e.Mark)).ToList();

    /// <inheritdoc/>
    public void Add(string list, string text) => ZtwHistory.Add(Path, list, text);

    /// <inheritdoc/>
    public bool Remove(string list, string text) => ZtwHistory.Remove(Path, list, text);

    /// <inheritdoc/>
    public bool SetMark(string list, string text, char? mark) => ZtwHistory.SetMark(Path, list, text, mark);
}
