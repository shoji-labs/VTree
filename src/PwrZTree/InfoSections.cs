using System.Globalization;
using System.Management.Automation;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// The information panel's lines, laid out like ZTW's statistics panel:
/// the file spec; the drive and its free space; the statistics of the
/// logged tree; then the current item (its path, linked, and its
/// <see cref="ItemInfo"/>), and its error or mark if it has one.
/// </summary>
/// <remarks>
/// <para>
/// Call on the user's pipeline thread (the UI thread). Nothing that reads an
/// item or a drive runs there (user, 2026-10-30: "ALL I/O operation on an
/// item must always happen offthread"; a file's own list view reads it, for
/// its <c>VersionInfo</c>, and on OneDrive that downloads it): the drive's
/// free space and the item's <see cref="ItemInfo"/> are read in a
/// <see cref="ConsoleSpace"/> of their own (the user's profiles loaded, so
/// their format views count), and until they come the panel shows a
/// <see cref="BusyRing"/> on the item's line.
/// </para>
/// <para>
/// One read at a time; while one runs, only the latest item asked for waits
/// (holding Down reads nothing in between). What was read is cached per item
/// until <see cref="Invalidate(TreeNode)"/>.
/// </para>
/// </remarks>
public sealed class InfoSections : IDisposable
{
    private readonly SessionState _session;
    private readonly Func<ConsoleSpace> _start;
    private readonly Dictionary<string, Description> _cache = new(LiveTree.PathComparer);
    private ConsoleSpace? _space;
    private ListViews? _views; // the space's, used on its thread only
    private Description? _reading;
    private Description? _next;

    /// <summary>
    /// Sections over <paramref name="session"/> (the user's), reading in the
    /// space <paramref name="start"/> makes when the first item is described
    /// (<see cref="ConsoleSpace.Start"/>, the user's profiles loaded).
    /// </summary>
    public InfoSections(SessionState session, Func<ConsoleSpace> start)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _start = start ?? throw new ArgumentNullException(nameof(start));
    }

    /// <summary>The read of the item last asked for, or null: it is done when its lines are.</summary>
    public Task? Reading { get; private set; }

    /// <summary>The file spec shown in the first section (no filter yet: everything).</summary>
    public string PSItemSpec { get; set; } = "*";

    /// <summary>Colours for marks and errors, by attention.</summary>
    public TreeViewColors Colors { get; set; } = TreeViewColors.Default;

    /// <summary>A logged container's leaf items, as the tree read them (<see cref="ProviderTreeSource.TotalsOf"/>), or null.</summary>
    public Func<string, LeafTotals?>? LeafTotalsOf { get; set; }

    /// <summary>The tagged items (<c>$Tagged</c>): how many, and their bytes; null: not shown.</summary>
    public Func<LeafTotals>? TaggedTotals { get; set; }

    // The items of every logged container below `node`, and whether one of them was not counted.
    private (long Count, long Bytes, bool Unread) Logged(TreeNode node)
    {
        var (count, bytes, unread) = (0L, 0L, false);
        if (node.State == NodeState.Logged)
        {
            if (LeafTotalsOf?.Invoke(node.Item.Path) is { } totals)
            {
                (count, bytes) = (totals.Items, totals.Bytes);
            }
            else
            {
                unread = true;
            }

            foreach (var child in node.Children)
            {
                var below = Logged(child);
                (count, bytes, unread) = (count + below.Count, bytes + below.Bytes, unread || below.Unread);
            }
        }

        return (count, bytes, unread);
    }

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
            Read(entry);
        }

        Reading = entry.Done.Task;
        var lines = new List<InfoLine> { InfoLine.Text("ITEMS " + PSItemSpec), InfoLine.Separator };
        lines.AddRange(entry.Drive);
        lines.Add(InfoLine.Separator);
        string Number(long n) => n.ToString("N0", CultureInfo.CurrentCulture);
        string SoFar(long n) => Number(n) + (items is { IsComplete: false } ? "+" : string.Empty); // the rest not read yet
        void Totals(string heading, long count, long bytes, string suffix = "")
        {
            lines.Add(InfoLine.Heading(heading));
            lines.Add(new InfoLine("Items", Number(count) + suffix));
            lines.Add(new InfoLine("Bytes", Number(bytes) + suffix));
        }

        if (item is null)
        {
            // ZTW's DISK Statistics, named by the drive's kind (VOLUME, HIVE...):
            // the items of every logged container of the drive (counted as the
            // tree read them), those the filespec matches, the tagged ones,
            // then the current container's.
            var kind = entry.Drive.Count > 0 ? entry.Drive[0].Label.Split(' ')[0] : "CONTAINER"; // the drive line starts with KindOf
            lines.Add(InfoLine.Text($"{kind} Statistics"));
            var (count, bytes, unread) = Logged(model.Root);
            var suffix = unread ? "+" : string.Empty; // a logged container whose items were not counted
            Totals("Logged", count, bytes, suffix);
            if (items is null or { Spec.IsAll: true, TagsOnly: false })
            {
                Totals("Matching", count, bytes, suffix);
            }

            if (TaggedTotals?.Invoke() is { } tagged)
            {
                Totals("Tagged", tagged.Items, tagged.Bytes);
            }

            if (LeafTotalsOf?.Invoke(cursor.Item.Path) is { } current && cursor.State == NodeState.Logged)
            {
                Totals("Current Container", current.Items, current.Bytes);
            }
            else if (items is { State: PSItemListState.Loaded })
            {
                Totals("Current Container", items.TotalCount, items.TotalBytes, items.IsComplete ? string.Empty : "+");
            }

            if (items is { State: PSItemListState.Loaded } && !(items.Spec.IsAll && !items.TagsOnly))
            {
                Totals("Matching here", items.Entries.Count, items.Bytes, items.IsComplete ? string.Empty : "+"); // the filespec, in the current container
            }
        }
        else if (items is { State: PSItemListState.Loaded })
        {
            lines.Add(InfoLine.Text($"{items.Scope.ToString().ToUpperInvariant()} Statistics")); // CONTAINER, BRANCH, SHOWALL, GLOBAL
            if (items.Spec.IsAll && !items.TagsOnly)
            {
                lines.Add(InfoLine.Heading("Logged"));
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
        lines.Add(entry.Info is null ? entry.Path with { Work = entry.Done.Task } : entry.Path);
        var info = entry.Info?.Lines ?? [];
        if (item is not null)
        {
            lines.AddRange(info);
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

        lines.AddRange(info);
        return lines;
    }

    /// <summary>Forgets what was read about <paramref name="node"/> (it changed).</summary>
    public void Invalidate(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Invalidate(node.Item.Path);
    }

    /// <summary>Forgets what was read about the item at <paramref name="path"/>.</summary>
    public void Invalidate(string path)
    {
        if (_cache.Remove(path, out var entry) && entry == _next)
        {
            Skip(entry);
        }
    }

    /// <summary>Forgets everything (e.g. after <c>Update-FormatData</c>).</summary>
    public void Clear()
    {
        if (_next is { } waiting)
        {
            Skip(waiting);
        }

        _cache.Clear();
        _space?.Post(ForgetViews);
    }

    /// <summary>Closes the space the items are read in.</summary>
    public void Dispose() => _space?.Dispose();

    // What can be said at once, on the UI thread, without reading anything:
    // the drive's name and kind, the item's path and link. The rest is read.
    private Description Describe(string path, object? data)
    {
        var entry = new Description(this, path, data);
        try
        {
            var native = _session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var psDrive);
            var isFileSystem = provider.Name == "FileSystem";
            var link = ItemInfo.LinkFor(data);
            if (link is null && isFileSystem && Path.IsPathFullyQualified(native))
            {
                link = Hyperlink.ForFile(native);
            }

            entry.Path = entry.Path with { Link = link };
            if (psDrive is not null)
            {
                var name = SessionMode.DriveLabel(psDrive); // "C:" before its label, as ZTW ("C:OSDisk"); "/ " on Unix
                entry.Drive.Add(InfoLine.Text($"{KindOf(provider)} {name}{(name.EndsWith(':') ? "" : " ")}{DriveLabelOf(psDrive, provider, isFileSystem)}"));
                entry.PSDrive = psDrive;
                entry.Mirror = DriveSpec.Of(_session, path);
            }
        }
        catch (Exception ex) when (ex is RuntimeException or ArgumentException or NotSupportedException)
        {
            entry.Drive.Add(new InfoLine("Drive", ex.Message) { ValueStyle = Colors.Error });
        }

        return entry;
    }

    // Reads it now, or after the read running: then only the latest waits.
    private void Read(Description entry)
    {
        if (_reading is not null)
        {
            if (_next is { } skipped)
            {
                Skip(skipped);
            }

            _next = entry;
            return;
        }

        _reading = entry;
        _ = ReadAsync(entry);
    }

    // A waiting item no longer wanted: forgotten, so it is read when it is shown again.
    private void Skip(Description entry)
    {
        _next = null;
        _cache.Remove(entry.Item);
        entry.Done.TrySetCanceled();
    }

    // In the space, off the UI thread; back on it (its context) to take the answer.
    private async Task ReadAsync(Description entry)
    {
        _space ??= _start();
        var colors = Colors;
        (object? Free, ItemInfo Info) answer;
        try
        {
            answer = await _space.InvokeAsync(entry.ReadIn);
        }
        catch (Exception ex) when (ex is RuntimeException or InvalidOperationException)
        {
            answer = (null, new FailedInfo(ex.Message, colors.Error));
        }

        if (answer.Free is { } free)
        {
            entry.Drive.Add(InfoLine.Text("   Available"));
            entry.Drive.Add(new InfoLine(string.Empty, ItemInfo.Text(free, "N0")));
        }

        entry.Info = answer.Info;
        entry.Done.TrySetResult();
        _reading = null;
        if (_next is { } next)
        {
            _next = null;
            Read(next);
        }
    }

    // Format views are looked up anew (after Update-FormatData), on the space's thread.
    private void ForgetViews(SessionState space) => _views?.Clear();

    // The space's list views, made on its thread the first time.
    private ListViews ViewsIn(SessionState space) => _views ??= new ListViews(space);

    // One item's lines: the quick part at once, the rest when it has been read.
    private sealed class Description(InfoSections owner, string item, object? data)
    {
        public string Item { get; } = item;

        public object? Data { get; } = data;

        public List<InfoLine> Drive { get; } = [];

        public InfoLine Path { get; set; } = new(item) { Kind = InfoLineKind.Text, IsPath = true };

        public PSDriveInfo? PSDrive { get; set; }

        public DriveSpec? Mirror { get; set; }

        // Null until read.
        public ItemInfo? Info { get; set; }

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // On the space's thread: the drive's free space and the item's view
        // model, evaluated with the space's type and format data. Reading may
        // fail as reading does (a file gone, access denied): said in red.
        public (object? Free, ItemInfo Info) ReadIn(SessionState space)
        {
            try
            {
                ConsoleSpace.Mirror(space, Mirror); // a drive made with New-PSDrive is there too
                var free = PSDrive is null ? null : FreeBytes(PSDrive);
                return (free, ItemInfo.For(Data as PSObject, Item, owner.ViewsIn(space)));
            }
            catch (Exception ex) when (ex is RuntimeException or IOException or UnauthorizedAccessException)
            {
                return (null, new FailedInfo(ex.Message, ItemInfo.ErrorStyle));
            }
        }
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

    /// <summary>
    /// What a drive is, in its provider's words, for the panel's headings
    /// (user, 2026-10-28: ZTW's DISK is a volume in most systems): a
    /// FileSystem drive is a VOLUME, a registry drive a HIVE, a certificate
    /// drive a STORE, any other a CONTAINER.
    /// </summary>
    public static string KindOf(ProviderInfo provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.Name switch
        {
            "FileSystem" => "VOLUME",
            "Registry" => "HIVE",
            "Certificate" => "STORE",
            _ => "CONTAINER",
        };
    }

    // Reading the item failed: say so, in red.
    private sealed class FailedInfo(string message, Style style) : ItemInfo
    {

        public override IReadOnlyList<InfoLine> Lines { get; } = [new InfoLine("Error", message) { ValueStyle = style }];
    }
}
