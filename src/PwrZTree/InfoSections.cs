using System.Globalization;
using System.Management.Automation;
using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// The information panel's lines, laid out like ZTW's statistics panel:
/// the file spec; the drive and its free space; the statistics of the
/// logged tree; then the current item (its path, linked, and its
/// <see cref="ItemInfo"/>), and its error or mark if it has one.
/// </summary>
/// <remarks>
/// Call on the user's pipeline thread. The drive and the item's view model
/// are cached per node until <see cref="Invalidate"/>, so a frame redrawn
/// while a spinner turns does not evaluate format views again.
/// </remarks>
public sealed class InfoSections
{
    private readonly SessionState _session;
    private readonly ListViews _views;
    private readonly Dictionary<string, (IReadOnlyList<InfoLine> Drive, InfoLine Path, ItemInfo Info)> _cache = new(LiveTree.PathComparer);

    /// <summary>Sections over <paramref name="session"/> (the user's).</summary>
    public InfoSections(SessionState session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _views = new ListViews(session);
    }

    /// <summary>The file spec shown in the first section (no filter yet: everything).</summary>
    public string FileSpec { get; set; } = "*";

    /// <summary>Colours for marks and errors, by attention.</summary>
    public TreeViewColors Colors { get; set; } = TreeViewColors.Default;

    /// <summary>The panel's lines for the tree's cursor.</summary>
    public IReadOnlyList<InfoLine> For(TreeNode cursor, TreeModel model)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(model);
        var path = cursor.Item.Path;
        if (!_cache.TryGetValue(path, out var entry))
        {
            entry = Describe(cursor);
            _cache[path] = entry;
        }

        var lines = new List<InfoLine> { InfoLine.Text("FILE " + FileSpec), InfoLine.Separator };
        lines.AddRange(entry.Drive);
        lines.Add(InfoLine.Separator);
        lines.Add(InfoLine.Text("TREE Statistics"));
        lines.Add(InfoLine.Heading("Logged"));
        lines.Add(new InfoLine("Folders", Count(model.Root, n => n.State == NodeState.Logged).ToString("N0", CultureInfo.CurrentCulture)));
        lines.Add(new InfoLine("Shown", model.Rows.Count.ToString("N0", CultureInfo.CurrentCulture)));

        lines.Add(InfoLine.Separator);
        lines.Add(entry.Path);
        if (cursor.Error is { } error)
        {
            lines.Add(new InfoLine("Error", error.Message) { ValueStyle = Colors.Error });
        }

        var mark = model.Marks[path];
        if (mark.Attention != Attention.None)
        {
            var what = mark.Progress is { } p ? $"{mark.Attention} {p:P0}" : mark.Attention.ToString();
            lines.Add(new InfoLine("Mark", what) { ValueStyle = Colors.For(mark.Attention) });
        }

        lines.AddRange(entry.Info.Lines);
        return lines;
    }

    /// <summary>Forgets what was read about <paramref name="node"/> (it changed).</summary>
    public void Invalidate(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _cache.Remove(node.Item.Path);
    }

    /// <summary>Forgets everything (e.g. after <c>Update-FormatData</c>).</summary>
    public void Clear()
    {
        _cache.Clear();
        _views.Clear();
    }

    private (IReadOnlyList<InfoLine>, InfoLine, ItemInfo) Describe(TreeNode node)
    {
        var path = node.Item.Path;
        var drive = new List<InfoLine>();
        Hyperlink? link = null;
        try
        {
            var native = _session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var psDrive);
            var isFileSystem = provider.Name == "FileSystem";
            link = ItemInfo.LinkFor(node.Item.Data);
            if (link is null && isFileSystem && Path.IsPathFullyQualified(native))
            {
                link = Hyperlink.ForFile(native);
            }

            if (psDrive is not null)
            {
                var label = string.IsNullOrEmpty(psDrive.Description) ? provider.Name : psDrive.Description;
                drive.Add(InfoLine.Text($"{(isFileSystem ? "DISK" : "DRIVE")} {psDrive.Name}:{label}"));
                if (PSObject.AsPSObject(psDrive).Properties["Free"]?.Value is { } free)
                {
                    drive.Add(InfoLine.Text("   Available"));
                    drive.Add(new InfoLine(string.Empty, ItemInfo.Text(free, "N0")));
                }
            }
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException or NotSupportedException)
        {
            drive.Add(new InfoLine("Drive", ex.Message) { ValueStyle = Colors.Error });
        }

        ItemInfo info;
        try
        {
            info = ItemInfo.For(node.Item.Data as PSObject, path, _views);
        }
        catch (RuntimeException ex)
        {
            info = new FailedInfo(ex.Message, Colors.Error);
        }

        return (drive, new InfoLine(path) { Kind = InfoLineKind.Text, IsPath = true, Link = link }, info);
    }

    private static int Count(TreeNode node, Func<TreeNode, bool> predicate)
    {
        var count = predicate(node) ? 1 : 0;
        foreach (var child in node.Children)
        {
            count += Count(child, predicate);
        }

        return count;
    }

    // Reading the item failed: say so, in red.
    private sealed class FailedInfo(string message, Style style) : ItemInfo
    {

        public override IReadOnlyList<InfoLine> Lines { get; } = [new InfoLine("Error", message) { ValueStyle = style }];
    }
}
