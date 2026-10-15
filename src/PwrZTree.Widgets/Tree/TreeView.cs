using System.Text;
using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>The tree's colours, by role (ZTW defaults: yellow on blue, black-on-grey bar).</summary>
public sealed record TreeViewColors
{
    /// <summary>Lines, markers and names.</summary>
    public Style Normal { get; init; } = Style.Colors(Color.BrightYellow, Color.Blue);

    /// <summary>The highlight bar on the cursor.</summary>
    public Style Highlight { get; init; } = Style.Colors(Color.Black, Color.White);

    /// <summary>Names of nodes whose last log failed.</summary>
    public Style Error { get; init; } = Style.Colors(Color.BrightRed, Color.Blue);

    /// <summary>ZTW's look.</summary>
    public static TreeViewColors Default { get; } = new();
}

/// <summary>
/// The tree's View (MVC): draws the visible rows of a <see cref="TreeModel"/>
/// with ZTW's glyphs, and owns its view state (cursor, scroll position).
/// It neither reads input nor changes the model: <see cref="TreeController"/> does.
/// </summary>
/// <remarks>
/// Layout of a line: column 0 the log marker, column 1 onwards the
/// connectors (3 columns per level: <c>│  </c>, <c>├──</c>, <c>└──</c>) and
/// the name. The root's name starts at column 1. Only the rows on screen are
/// drawn (virtualised).
/// </remarks>
public sealed class TreeView : Element
{
    /// <summary>Indent per level, in columns.</summary>
    public const int Indent = 3;

    /// <summary>The highlight bar covers at least this many name cells (ZTW pads short names).</summary>
    public const int MinimumBarName = 12;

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

    /// <summary>The highlighted node (always a visible row).</summary>
    public TreeNode Cursor { get; private set; }

    /// <summary>Index of the first row on screen.</summary>
    public int Top { get; private set; }

    /// <summary>Colours by role.</summary>
    public TreeViewColors Colors { get; set; } = TreeViewColors.Default;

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
        for (var row = 0; row < canvas.Height; row++)
        {
            if (NodeAt(row) is { } node)
            {
                DrawLine(canvas, row, node);
            }
        }
    }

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

    private void DrawLine(Canvas canvas, int row, TreeNode node)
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

        var connectors = Connectors(node);
        var nameColumn = 1 + connectors.Length;
        if (!isCursor || node.Depth == 0)
        {
            canvas.Write(row, 1, connectors, lineStyle);
            var end = canvas.Write(row, nameColumn, node.Item.Name, isCursor ? Colors.Highlight : nameStyle);
            if (node.Item.Detail is { Length: > 0 } detail)
            {
                canvas.Write(row, end + 1, detail, lineStyle);
            }

            return;
        }

        // The bar starts on the last connector cell and pads short names.
        canvas.Write(row, 1, connectors[..^1], Colors.Normal);
        canvas.Write(row, nameColumn - 1, connectors[^1..], Colors.Highlight);
        var nameEnd = canvas.Write(row, nameColumn, node.Item.Name, Colors.Highlight);
        var barEnd = nameColumn + Math.Max(nameEnd - nameColumn, MinimumBarName) + 2;
        canvas.Fill(new Rect(row, nameEnd, 1, barEnd - nameEnd), ' ', Colors.Highlight);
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
