using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>How a <see cref="SplitContainer"/> places its children.</summary>
public enum SplitOrientation
{
    /// <summary>Side by side, with vertical borders between them.</summary>
    Columns,

    /// <summary>One above the other, with horizontal borders between them.</summary>
    Rows,
}

/// <summary>
/// Tiles its children (windows, or other split containers) side by side or
/// one above the other, with a one-cell border between neighbours that the
/// mouse can drag (CLAUDE.md, "Windows and the taskbar": windows cannot be
/// moved, only the borders between them resized). Hidden children (a
/// minimised window) give their space to the others.
/// </summary>
public sealed class SplitContainer : Element
{
    private readonly Dictionary<Element, int> _sizes = [];
    private readonly List<(int Position, Element Before, Element After)> _borders = [];
    private int _dragging = -1;

    /// <summary>A container tiling its children as <paramref name="orientation"/> says.</summary>
    public SplitContainer(SplitOrientation orientation)
    {
        Orientation = orientation;
        Mouse += OnMouse;
    }

    /// <summary>Columns or rows.</summary>
    public SplitOrientation Orientation { get; }

    /// <summary>The smallest a child can be made by dragging (rows or columns).</summary>
    public int MinimumSize { get; set; } = 3;

    /// <summary>The borders.</summary>
    public Style BorderStyle { get; set; } = Style.Colors(Color.BrightBlack, Color.Black);

    /// <summary>A border while it is dragged.</summary>
    public Style DragStyle { get; set; } = Style.Colors(Color.BrightCyan, Color.Black);

    /// <summary>
    /// Adds a child with a preferred size (rows or columns); 0 means "what is
    /// left". When the space differs, the sized children keep their sizes and
    /// the unsized ones share the rest.
    /// </summary>
    public T Add<T>(T child, int size)
        where T : Element
    {
        Add(child);
        _sizes[child] = Math.Max(0, size);
        return child;
    }

    /// <summary>Adds a child at <paramref name="index"/> with a preferred size (see <see cref="Add{T}(T, int)"/>).</summary>
    public T Insert<T>(int index, T child, int size)
        where T : Element
    {
        Insert(index, child);
        _sizes[child] = Math.Max(0, size);
        return child;
    }

    /// <summary>The preferred size of <paramref name="child"/> (0: what is left).</summary>
    public int PreferredSize(Element child) => _sizes.GetValueOrDefault(child);

    /// <summary>The size the layout gives <paramref name="child"/> (rows or columns), as last arranged.</summary>
    public int SizeOf(Element child) =>
        Orientation == SplitOrientation.Columns ? child.Bounds.Width : child.Bounds.Height;

    /// <summary>Sets a child's preferred size (rows or columns); 0 means "what is left".</summary>
    public void Resize(Element child, int size)
    {
        ArgumentNullException.ThrowIfNull(child);
        _sizes[child] = Math.Max(0, size);
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        Arrange(canvas.Height, canvas.Width);
        for (var i = 0; i < _borders.Count; i++)
        {
            var style = i == _dragging ? DragStyle : BorderStyle;
            var position = _borders[i].Position;
            if (Orientation == SplitOrientation.Columns)
            {
                canvas.Fill(new Rect(0, position, canvas.Height, 1), '│', style);
            }
            else
            {
                canvas.Fill(new Rect(position, 0, 1, canvas.Width), '─', style);
            }
        }
    }

    // Lays the visible children out along the axis, a border between each two.
    private void Arrange(int height, int width)
    {
        var visible = Children.Where(c => c.IsVisible).ToList();
        _borders.Clear();
        if (visible.Count == 0)
        {
            return;
        }

        var total = Orientation == SplitOrientation.Columns ? width : height;
        var space = Math.Max(0, total - (visible.Count - 1));
        var fixedSizes = visible.Select(c => _sizes.GetValueOrDefault(c)).ToArray();
        var flexible = fixedSizes.Count(s => s == 0);
        var wanted = fixedSizes.Sum();
        var sizes = new int[visible.Count];
        if (flexible == 0)
        {
            // All sized: scale them to the space, the last one taking the remainder.
            var scaled = 0;
            for (var i = 0; i < sizes.Length; i++)
            {
                sizes[i] = i == sizes.Length - 1 ? space - scaled : Math.Max(1, (int)((long)fixedSizes[i] * space / Math.Max(1, wanted)));
                scaled += sizes[i];
            }
        }
        else
        {
            var left = Math.Max(0, space - wanted);
            var share = left / flexible;
            var extra = left - (share * flexible);
            for (var i = 0; i < sizes.Length; i++)
            {
                sizes[i] = fixedSizes[i] > 0 ? Math.Min(fixedSizes[i], space) : share + (extra-- > 0 ? 1 : 0);
            }
        }

        var position = 0;
        for (var i = 0; i < visible.Count; i++)
        {
            var size = Math.Max(0, Math.Min(sizes[i], total - position));
            visible[i].Bounds = Orientation == SplitOrientation.Columns
                ? new Rect(0, position, height, size)
                : new Rect(position, 0, size, width);
            position += size;
            if (i < visible.Count - 1)
            {
                _borders.Add((position, visible[i], visible[i + 1]));
                position++;
            }
        }
    }

    // A press on a border takes the mouse (the dispatcher captures it until
    // release); moves resize the two windows on either side.
    private void OnMouse(object? sender, MouseEventArgs e)
    {
        var at = e.PositionIn(this);
        var along = Orientation == SplitOrientation.Columns ? at.Column : at.Row;
        switch (e.Action)
        {
            case MouseAction.Press when e.Button == MouseButton.Left:
                _dragging = _borders.FindIndex(b => b.Position == along);
                e.Handled = _dragging >= 0;
                break;
            case MouseAction.Move when _dragging >= 0:
                Drag(along);
                e.Handled = true;
                break;
            case MouseAction.Release when _dragging >= 0:
                _dragging = -1;
                e.Handled = true;
                break;
        }
    }

    private void Drag(int to)
    {
        var (position, before, after) = _borders[_dragging];
        var beforeSize = SizeOf(before);
        var afterSize = SizeOf(after);
        var delta = Math.Clamp(to - position, MinimumSize - beforeSize, afterSize - MinimumSize);
        if (delta == 0)
        {
            return;
        }

        // Both neighbours become explicitly sized, so the drag holds when the
        // container is laid out again; the other windows keep theirs (when
        // every window is sized, the layout scales them to the space).
        _sizes[before] = beforeSize + delta;
        _sizes[after] = afterSize - delta;
    }
}
