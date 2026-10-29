using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>The tree's colours, by role. Dark by default (ZTW's directory window in a dark scheme); <see cref="Classic"/> is ZTW's blue.</summary>
public sealed record TreeViewColors
{
    /// <summary>Lines, markers and names.</summary>
    public Style Normal { get; init; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>The highlight bar on the cursor.</summary>
    public Style Highlight { get; init; } = Style.Colors(Color.Black, Color.BrightCyan);

    /// <summary>The text after a name (<see cref="TreeItem.Detail"/>: a drive's target, a value in a document).</summary>
    public Style Detail { get; init; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>Names of nodes whose last log failed; the path to, and badge of, an <see cref="Attention.Error"/>.</summary>
    public Style Error { get; init; } = Style.Colors(Color.BrightRed, Color.Black);

    /// <summary>The path to, and badge of, a node whose contents changed.</summary>
    public Style Changed { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>The path to, and badge of, a node a job is working on.</summary>
    public Style Busy { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The dark scheme.</summary>
    public static TreeViewColors Default { get; } = new();

    /// <summary>A theme's tree: its folders, its bar, its marks on the folders' background.</summary>
    public static TreeViewColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Normal = theme.Container,
            Highlight = theme.Bar,
            Detail = theme.Container,
            Error = Theme.On(theme.Error, theme.Container),
            Changed = Theme.On(theme.Changed, theme.Container),
            Busy = Theme.On(theme.Busy, theme.Container),
        };
    }

    /// <summary>A theme's tree in a window over the others (Browse, the application menu): its <see cref="Theme.Popup"/> colours.</summary>
    public static TreeViewColors Popup(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Normal = theme.Popup,
            Highlight = theme.PopupBar,
            Detail = theme.Popup,
            Error = Theme.On(theme.Error, theme.Popup),
            Changed = Theme.On(theme.Changed, theme.Popup),
            Busy = theme.PopupKey,
        };
    }

    /// <summary>ZTW's original blue: yellow on blue, black-on-grey bar.</summary>
    public static TreeViewColors Classic { get; } = new()
    {
        Normal = Style.Colors(Color.BrightYellow, Color.Blue),
        Highlight = Style.Colors(Color.Black, Color.White),
        Detail = Style.Colors(Color.BrightYellow, Color.Blue),
        Error = Style.Colors(Color.BrightRed, Color.Blue),
        Changed = Style.Colors(Color.BrightWhite, Color.Blue),
        Busy = Style.Colors(Color.BrightCyan, Color.Blue),
    };

    /// <summary>The style for an attention level (<see cref="Normal"/> for none).</summary>
    public Style For(Attention attention) => attention switch
    {
        Attention.Error => Error,
        Attention.Busy => Busy,
        Attention.Changed => Changed,
        _ => Normal,
    };
}

/// <summary>The tree's status glyphs (data, so a narrow or ASCII set can replace them).</summary>
public sealed record TreeGlyphs
{
    /// <summary>The badge of a node whose contents changed.</summary>
    public string Changed { get; init; } = "∆";

    /// <summary>The badge of a node where something failed.</summary>
    public string Error { get; init; } = "!";

    /// <summary>A job without known progress, and a node being read: the frames of the tree's <see cref="BusyRing"/>.</summary>
    public IReadOnlyList<string> Spinner { get; init; } = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    /// <summary>A job's progress in one cell, in eighths.</summary>
    public IReadOnlyList<string> Progress { get; init; } = ["▁", "▂", "▃", "▄", "▅", "▆", "▇", "█"];

    /// <summary>Measured to be one cell and present in common terminal fonts (see CLAUDE.md, "Status marks").</summary>
    public static TreeGlyphs Default { get; } = new();

    /// <summary>For fonts or terminals without them.</summary>
    public static TreeGlyphs Ascii { get; } = new()
    {
        Changed = "*",
        Spinner = ["|", "/", "-", "\\"],
        Progress = ["1", "2", "3", "4", "5", "6", "7", "8"],
    };
}

/// <summary>
/// The tree's View (MVC): draws the visible rows of a <see cref="TreeModel"/>
/// with ZTW's glyphs, and owns its view state (cursor, scroll position).
/// It neither reads input nor changes the model: <see cref="TreeController"/> does.
/// </summary>
/// <remarks>
/// <para>
/// Layout of a line: column 0 the log marker, column 1 onwards the
/// connectors (3 columns per level: <c>│  </c>, <c>├──</c>, <c>└──</c>) and
/// the name. The root's name starts at column 1. Only the rows on screen are
/// drawn (virtualised).
/// </para>
/// <para>
/// Marks (<see cref="TreeModel.Marks"/>) are drawn in the connectors and in a badge
/// at the right edge: every line segment on the path from the root to a
/// marked node is heavy (<c>┃ ┣ ┗ ━</c>), in the colour of the most severe
/// mark beyond it; the node's own badge says what it is. A node being read
/// has a dashed run ending in a turning <see cref="BusyRing"/> just before its name (<c>├┄⠋</c>).
/// </para>
/// </remarks>
public sealed class TreeView : Element
{
    /// <summary>Indent per level, in columns.</summary>
    public const int Indent = 3;

    /// <summary>The highlight bar covers at least this many name cells (ZTW pads short names).</summary>
    public const int MinimumBarName = 12;

    /// <summary>Columns reserved at the right edge for the badge; names never reach them.</summary>
    public const int BadgeColumns = 1;

    // The name cells a row keeps beside a job's progress bar; narrower, the one-cell badge shows the percent.
    private const int MinimumBarRoom = 8;

    /// <summary>A view of <paramref name="model"/>, cursor on the root.</summary>
    public TreeView(TreeModel model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Cursor = model.Root;
        IsFocusable = true;
        model.Changed += OnModelChanged;
    }

    /// <summary>The model drawn.</summary>
    public TreeModel Model { get; }

    /// <summary>Stops following the model (a view that goes away while its model stays: the browse window's).</summary>
    public void Detach() => Model.Changed -= OnModelChanged;

    /// <summary>The ring of a node being read, just before its name (it follows the node's <see cref="TreeNode.Reading"/>), and of a job without a percent, as its badge.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>The highlighted node (always a visible row).</summary>
    public TreeNode Cursor { get; private set; }

    /// <summary>Index of the first row on screen.</summary>
    public int Top { get; private set; }

    /// <summary>Colours by role.</summary>
    public TreeViewColors Colors { get => _colors ?? ThemeColors(Theme); set => _colors = value; }

    /// <summary>The colours a theme gives this tree, unless <see cref="Colors"/> was set: <see cref="TreeViewColors.From"/>, or <see cref="TreeViewColors.Popup"/> over other windows.</summary>
    public Func<Theme, TreeViewColors> ThemeColors { get; set; } = TreeViewColors.From;

    private TreeViewColors? _colors;

    /// <summary>Status glyphs.</summary>
    public TreeGlyphs Glyphs { get; set; } = TreeGlyphs.Default;

    /// <summary>
    /// A node's decoration (e.g. what its prompt shows that its parent's
    /// does not: a repository's branch and state), or null. Drawn one cell
    /// after the name, up to the badge column, as foreign text: never
    /// measured, cut at that edge by the renderer. Called for visible rows only.
    /// </summary>
    public Func<TreeNode, ForeignText?>? Decorations { get; set; }

    /// <summary>
    /// Where a node's name leads (a folder's <c>file://</c> link), or null.
    /// The name's cells are a terminal hyperlink (OSC 8), which the terminal
    /// opens itself. Called for visible rows only.
    /// </summary>
    public Func<TreeNode, Hyperlink?>? Links { get; set; }

    /// <summary>Rows that fit on screen.</summary>
    public int PageSize => Math.Max(1, Bounds.Height);

    /// <summary>The cursor's row index in <see cref="TreeModel.Rows"/>.</summary>
    public int CursorIndex => Model.IndexOf(Cursor);

    /// <summary>Raised after the cursor moved to another node (the host syncs <c>$PWD</c> here).</summary>
    public event EventHandler? CursorMoved;

    /// <summary>The node drawn on a row of this view, or null below the last row.</summary>
    public TreeNode? NodeAt(int row)
    {
        var index = Top + row;
        return row >= 0 && index < Model.Rows.Count ? Model.Rows[index] : null;
    }

    /// <summary>Moves the cursor to a node (to its nearest visible ancestor if it is hidden) and scrolls it into view.</summary>
    public void MoveTo(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        while (Model.IndexOf(node) < 0 && node.Parent is not null)
        {
            node = node.Parent;
        }

        var moved = node != Cursor;
        Cursor = node;
        EnsureVisible();
        if (moved)
        {
            CursorMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Moves the cursor to a row index (clamped).</summary>
    public void MoveToIndex(int index) =>
        MoveTo(Model.Rows[Math.Clamp(index, 0, Model.Rows.Count - 1)]);

    /// <summary>Moves the cursor by rows (clamped); returns whether it moved.</summary>
    public bool MoveBy(int rows)
    {
        var before = Cursor;
        MoveToIndex(CursorIndex + rows);
        return Cursor != before;
    }

    /// <summary>ZTW PgDn: first to the bottom row on screen, then a page further.</summary>
    public void PageDown()
    {
        var index = CursorIndex;
        var bottom = Math.Min(Top + PageSize - 1, Model.Rows.Count - 1);
        if (index < bottom)
        {
            MoveToIndex(bottom);
            return;
        }

        Top = ClampTop(Top + PageSize);
        MoveToIndex(index + PageSize);
    }

    /// <summary>ZTW PgUp: first to the top row on screen, then a page back.</summary>
    public void PageUp()
    {
        var index = CursorIndex;
        if (index > Top)
        {
            MoveToIndex(Top);
            return;
        }

        Top = ClampTop(Top - PageSize);
        MoveToIndex(index - PageSize);
    }

    /// <summary>Scrolls the rows without moving the cursor (the wheel).</summary>
    public void ScrollBy(int rows) => Top = ClampTop(Top + rows);

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Colors.Normal);
        var paths = new AttentionPaths(Model, Model.Marks);
        for (var row = 0; row < canvas.Height; row++)
        {
            if (NodeAt(row) is { } node)
            {
                DrawLine(canvas, row, node, paths);
            }
        }
    }

    /// <summary>The badge glyph for a mark (empty for none).</summary>
    public string Badge(TreeMark mark) => mark.Attention switch
    {
        Attention.Error => Glyphs.Error,
        Attention.Changed => Glyphs.Changed,
        Attention.Busy when mark.Progress is { } p => Glyphs.Progress[Math.Clamp((int)(p * Glyphs.Progress.Count), 0, Glyphs.Progress.Count - 1)],
        Attention.Busy => Glyphs.Spinner[Ring.Frame % Glyphs.Spinner.Count],
        _ => string.Empty,
    };

    /// <summary>The connectors left of a node's name (empty for the root).</summary>
    public static string Connectors(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Depth == 0)
        {
            return string.Empty;
        }

        var text = new StringBuilder(node.Depth * Indent);
        for (var depth = 1; depth < node.Depth; depth++)
        {
            text.Append(node.AncestorAt(depth).IsLastChild ? "   " : "│  ");
        }

        text.Append(node.IsLastChild ? "└──" : "├──");
        return text.ToString();
    }

    /// <summary>The marker glyph for a state.</summary>
    public static char Glyph(TreeMarker marker) => marker switch
    {
        TreeMarker.Unlogged => '+',
        TreeMarker.Collapsed => '·',
        TreeMarker.CollapsedUnlogged => ':',
        TreeMarker.Pruned => '-',
        TreeMarker.PrunedUnlogged => '÷',
        _ => ' ',
    };

    private void DrawLine(Canvas canvas, int row, TreeNode node, AttentionPaths paths)
    {
        var isCursor = node == Cursor;
        var nameStyle = node.Error is null ? Colors.Normal : Colors.Error;
        if (isCursor && node.Depth == 0)
        {
            // On the root, the bar spans the whole line.
            canvas.Fill(new Rect(row, 0, 1, canvas.Width), ' ', Colors.Highlight);
        }

        var lineStyle = isCursor && node.Depth == 0 ? Colors.Highlight : Colors.Normal;
        canvas.Write(row, 0, Glyph(node.Marker).ToString(), lineStyle);

        var cells = ConnectorCells(node, paths);
        var nameColumn = 1 + cells.Count;
        for (var i = 0; i < cells.Count; i++)
        {
            // The bar starts on the last connector cell.
            var style = isCursor && node.Depth > 0 && i == cells.Count - 1 ? Colors.Highlight : Colors.For(cells[i].Attention);
            canvas.Write(row, 1 + i, cells[i].Glyph, style);
        }

        // A node being read (a big folder takes a while): a turning ring just
        // before its name, in the last cell of its dashed run (the marker
        // column for the root), in the bar's colours on the cursor's row.
        if (BusyRing.IsRunning(node.Reading) && nameColumn > 0)
        {
            Ring.Frames = Glyphs.Spinner;
            Ring.Style = isCursor ? Colors.Highlight : Colors.For(Attention.Busy);
            Ring.DrawAt(canvas, row, nameColumn - 1, node.Reading);
        }

        // Text stops before the badge column, cut with an ellipsis: nothing
        // runs into the badge, and nothing is drawn past the view's edge. A
        // job with a percent (a copy, a move) shows a progress bar at the
        // row's right end instead of the one-cell badge: text stops before it.
        var mark = Model.Marks[node.Item.Path];
        var barAt = canvas.Width - ProgressBar.Width;
        var showsBar = mark is { Attention: Attention.Busy, Progress: not null } && barAt - nameColumn >= MinimumBarRoom;
        var limit = showsBar ? barAt - 1 : canvas.Width - BadgeColumns;
        var name = TextCells.Truncate(node.Item.Name, limit - nameColumn);
        var decoration = Decorations?.Invoke(node) is { IsBlank: false } d ? d : null;
        var link = Links?.Invoke(node);
        var detailAt = 0; // the detail follows the name, or the bar on the cursor's row
        if (!isCursor || node.Depth == 0)
        {
            detailAt = canvas.Write(row, nameColumn, name, isCursor ? Colors.Highlight : nameStyle, link) + 1;
        }
        else
        {
            // The bar pads short names; on a decorated row, or one with a
            // detail, it stops one cell after the name, so what follows the
            // name sits beside it as on every other row.
            var nameEnd = canvas.Write(row, nameColumn, name, Colors.Highlight, link);
            var tight = decoration is not null || node.Item.Detail is { Length: > 0 };
            var padded = tight ? nameEnd - nameColumn + 1 : Math.Max(nameEnd - nameColumn, MinimumBarName) + 2;
            var barEnd = Math.Min(limit, nameColumn + padded);
            canvas.Fill(new Rect(row, nameEnd, 1, Math.Max(0, barEnd - nameEnd)), ' ', Colors.Highlight);
            detailAt = barEnd;
        }

        if (decoration is null && node.Item.Detail is { Length: > 0 } detail && detailAt < limit)
        {
            canvas.Write(row, detailAt, TextCells.Truncate(detail, limit - detailAt), isCursor && node.Depth == 0 ? Colors.Highlight : Colors.Detail);
        }

        if (decoration is not null)
        {
            var at = nameColumn + TextCells.Width(name) + 1;
            if (at < limit)
            {
                canvas.Sub(new Rect(row, 0, 1, limit)).Overlay(0, at, decoration);
            }
        }

        // The node's own badge, at the right edge.
        if (canvas.Width <= nameColumn)
        {
            return;
        }

        Ring.Frames = Glyphs.Spinner;
        Ring.Style = Colors.For(Attention.Busy);
        if (showsBar)
        {
            ProgressBar.Draw(canvas, row, barAt, (int)Math.Round(mark.Progress!.Value * 100), Colors.For(Attention.Busy));
        }
        else if (mark is { Attention: Attention.Busy, Progress: null, Work: { } job } && BusyRing.IsRunning(job))
        {
            Ring.DrawAt(canvas, row, canvas.Width - 1, job); // a job with no percent: the ring turns while it runs
        }
        else if (mark.Attention != Attention.None)
        {
            canvas.Write(row, canvas.Width - 1, Badge(mark), Colors.For(mark.Attention));
        }
    }

    /// <summary>
    /// The connector cells of a line, each with the attention it carries: a
    /// segment is heavy when it lies on the path from the root to a marked
    /// node, in that mark's colour (the most severe one beyond it).
    /// </summary>
    private static List<(string Glyph, Attention Attention)> ConnectorCells(TreeNode node, AttentionPaths paths)
    {
        var cells = new List<(string, Attention)>(node.Depth * Indent);
        for (var depth = 1; depth < node.Depth; depth++)
        {
            // An ancestor's column: its parent's line continues down to later siblings, if any.
            var ancestor = node.AncestorAt(depth);
            if (ancestor.IsLastChild)
            {
                cells.Add((" ", Attention.None));
            }
            else
            {
                var below = paths.After(ancestor);
                cells.Add((below > Attention.None ? "┃" : "│", below));
            }

            cells.Add((" ", Attention.None));
            cells.Add((" ", Attention.None));
        }

        if (node.Depth > 0)
        {
            var up = paths.FromOnward(node);
            var right = paths.Within(node);
            var down = node.IsLastChild ? Attention.None : paths.After(node);
            cells.Add((Junction(node.IsLastChild, up > Attention.None, right > Attention.None, down > Attention.None), Max(up, right, down)));
            var run = right > Attention.None ? "━" : node.State == NodeState.Loading ? "┄" : "─";
            cells.Add((run, right));
            cells.Add((run, right));
        }

        return cells;
    }

    private static Attention Max(Attention a, Attention b, Attention c) => (Attention)Math.Max((int)a, Math.Max((int)b, (int)c));

    // Light/heavy box-drawing junctions by which arms are heavy.
    private static string Junction(bool last, bool up, bool right, bool down) => (last, up, right, down) switch
    {
        (true, false, false, _) => "└",
        (true, false, true, _) => "┕",
        (true, true, false, _) => "┖",
        (true, true, true, _) => "┗",
        (false, false, false, false) => "├",
        (false, false, false, true) => "┟",
        (false, false, true, false) => "┝",
        (false, false, true, true) => "┢",
        (false, true, false, false) => "┞",
        (false, true, false, true) => "┠",
        (false, true, true, false) => "┡",
        (false, true, true, true) => "┣",
    };

    /// <summary>
    /// Per render: the most severe mark within each node's subtree, so a
    /// line segment knows whether a marked node lies beyond it.
    /// </summary>
    private sealed class AttentionPaths
    {
        private readonly Dictionary<TreeNode, Attention> _within = [];

        public AttentionPaths(TreeModel model, TreeMarks marks)
        {
            foreach (var (path, mark) in marks.All)
            {
                for (var node = model.Find(path); node is not null; node = node.Parent)
                {
                    if (_within.TryGetValue(node, out var known) && known >= mark.Attention)
                    {
                        break;
                    }

                    _within[node] = mark.Attention;
                }
            }
        }

        /// <summary>The most severe mark on the node or below it.</summary>
        public Attention Within(TreeNode node) => _within.GetValueOrDefault(node);

        /// <summary>The most severe mark on this node, a later sibling, or below them: the parent's line reaches them through this row.</summary>
        public Attention FromOnward(TreeNode node) => Siblings(node, includeSelf: true);

        /// <summary>The most severe mark on a later sibling or below it: the parent's line continues past this node to reach it.</summary>
        public Attention After(TreeNode node) => Siblings(node, includeSelf: false);

        private Attention Siblings(TreeNode node, bool includeSelf)
        {
            if (node.Parent is not { } parent || Within(parent) == Attention.None)
            {
                return Attention.None;
            }

            var result = Attention.None;
            var children = parent.Children;
            for (var i = children.Count - 1; i >= 0; i--)
            {
                var child = children[i];
                if (child == node)
                {
                    return includeSelf ? (Attention)Math.Max((int)result, (int)Within(child)) : result;
                }

                result = (Attention)Math.Max((int)result, (int)Within(child));
            }

            return result;
        }
    }

    private void EnsureVisible()
    {
        var index = CursorIndex;
        if (index < Top)
        {
            Top = index;
        }
        else if (index >= Top + PageSize)
        {
            Top = index - PageSize + 1;
        }

        Top = ClampTop(Top);
    }

    private int ClampTop(int top) => Math.Clamp(top, 0, Math.Max(0, Model.Rows.Count - PageSize));

    private void OnModelChanged(object? sender, TreeChangedEventArgs e)
    {
        // The cursor may have been inside a released or collapsed branch.
        if (Model.IndexOf(Cursor) < 0)
        {
            MoveTo(Cursor.IsDescendantOf(e.Node) ? e.Node : Model.Root);
        }
        else
        {
            Top = ClampTop(Top);
        }
    }
}
