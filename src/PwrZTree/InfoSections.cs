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
/// are cached per node until <see cref="Invalidate(TreeNode)"/>, so a frame redrawn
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
    public string PSItemSpec { get; set; } = "*";

    /// <summary>Colours for marks and errors, by attention.</summary>
    public TreeViewColors Colors { get; set; } = TreeViewColors.Default;

    /// <summary>
    /// The panel's lines: for the tree's cursor, or, when the item list has
    /// the focus, for its current <paramref name="item"/>. <paramref name="items"/>
    /// (the cursor container's items) adds their count and bytes; while
    /// they are read a window at a time, the counts so far, with a <c>+</c>.
    /// </summary>
    public IReadOnlyList<InfoLine> For(TreeNode cursor, TreeModel model, PSItemListModel? items = null, PSItemEntry? item = null)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(model);
        var path = item?.Path ?? cursor.Item.Path;
        if (!_cache.TryGetValue(path, out var entry))
        {
            entry = Describe(path, item is null ? cursor.Item.Data : item.Data);
            _cache[path] = entry;
        }

        var lines = new List<InfoLine> { InfoLine.Text("ITEMS " + PSItemSpec), InfoLine.Separator };
        lines.AddRange(entry.Drive);
        lines.Add(InfoLine.Separator);
        string Number(long n) => n.ToString("N0", CultureInfo.CurrentCulture);
        string SoFar(long n) => Number(n) + (items is { IsComplete: false } ? "+" : string.Empty); // the rest not read yet
        if (item is null)
        {
            lines.Add(InfoLine.Text("TREE Statistics"));
            lines.Add(InfoLine.Heading("Logged"));
            lines.Add(new InfoLine("Containers", Number(Count(model.Root, n => n.State == NodeState.Logged))));
            lines.Add(new InfoLine("Shown", Number(model.Rows.Count)));
        }

        if (items is { State: PSItemListState.Loaded })
        {
            if (item is not null)
            {
                lines.Add(InfoLine.Text($"{items.Scope.ToString().ToUpperInvariant()} Statistics")); // CONTAINER, BRANCH, SHOWALL, GLOBAL
            }

            if (items.Spec.IsAll && !items.TagsOnly)
            {
                lines.Add(InfoLine.Heading(item is null ? "Current Container" : "Logged"));
                lines.Add(new InfoLine("Items", SoFar(items.Entries.Count)));
                lines.Add(new InfoLine("Bytes", SoFar(items.Bytes)));
            }
            else
            {
                // A filter: ZTW's Total (everything read) and Matching (listed).
                lines.Add(InfoLine.Heading("Total"));
                lines.Add(new InfoLine("Items", SoFar(items.TotalCount)));
                lines.Add(new InfoLine("Bytes", SoFar(items.TotalBytes)));
                lines.Add(InfoLine.Heading("Matching"));
                lines.Add(new InfoLine("Items", SoFar(items.Entries.Count)));
                lines.Add(new InfoLine("Bytes", SoFar(items.Bytes)));
            }
            lines.Add(InfoLine.Heading("Tagged"));
            lines.Add(new InfoLine("Items", Number(items.TaggedCount)));
            lines.Add(new InfoLine("Bytes", Number(items.TaggedBytes)));
        }

        lines.Add(InfoLine.Separator);
        lines.Add(entry.Path);
        if (item is not null)
        {
            lines.AddRange(entry.Info.Lines);
            return lines;
        }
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
        Invalidate(node.Item.Path);
    }

    /// <summary>Forgets what was read about the item at <paramref name="path"/>.</summary>
    public void Invalidate(string path) => _cache.Remove(path);

    /// <summary>Forgets everything (e.g. after <c>Update-FormatData</c>).</summary>
    public void Clear()
    {
        _cache.Clear();
        _views.Clear();
    }

    private (IReadOnlyList<InfoLine>, InfoLine, ItemInfo) Describe(string path, object? data)
    {
        var drive = new List<InfoLine>();
        Hyperlink? link = null;
        try
        {
            var native = _session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var psDrive);
            var isFileSystem = provider.Name == "FileSystem";
            link = ItemInfo.LinkFor(data);
            if (link is null && isFileSystem && Path.IsPathFullyQualified(native))
            {
                link = Hyperlink.ForFile(native);
            }

            if (psDrive is not null)
            {
                var name = SessionMode.DriveLabel(psDrive); // "C:" before its label, as ZTW ("C:OSDisk"); "/ " on Unix
                drive.Add(InfoLine.Text($"{(isFileSystem ? "DISK" : "DRIVE")} {name}{(name.EndsWith(':') ? "" : " ")}{DriveLabelOf(psDrive, provider, isFileSystem)}"));
                if (FreeBytes(psDrive) is { } free)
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
            info = ItemInfo.For(data as PSObject, path, _views);
        }
        catch (RuntimeException ex)
        {
            info = new FailedInfo(ex.Message, Colors.Error);
        }

        return (drive, new InfoLine(path) { Kind = InfoLineKind.Text, IsPath = true, Link = link }, info);
    }

    // After the drive's name: a disk's volume label (its Description), as ZTW
    // shows "C:OSDisk"; else the provider. Other drives' descriptions are
    // sentences ("Drive that contains a view of the environment ...").
    private static string DriveLabelOf(PSDriveInfo drive, ProviderInfo provider, bool isFileSystem) =>
        isFileSystem && !string.IsNullOrEmpty(drive.Description) ? drive.Description : provider.Name;

    // The drive's free space when it has one (a number): the registry's and
    // Env:'s Free is empty, and "Available" with nothing under it is noise.
    private static object? FreeBytes(PSDriveInfo drive) =>
        PSObject.AsPSObject(drive).Properties["Free"]?.Value is { } free && IsNumber(free) ? free : null;

    private static bool IsNumber(object value) =>
        PSObject.AsPSObject(value).BaseObject is long or ulong or int or uint or double or decimal;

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
