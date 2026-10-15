using System.Text;

namespace PwrZTree.Terminal;

/// <summary>A rectangle of cells (0-based).</summary>
/// <param name="Row">Top row.</param>
/// <param name="Column">Left column.</param>
/// <param name="Height">Rows.</param>
/// <param name="Width">Columns.</param>
public readonly record struct Rect(int Row, int Column, int Height, int Width)
{
    /// <summary>One past the bottom row.</summary>
    public int Bottom => Row + Height;

    /// <summary>One past the right column.</summary>
    public int Right => Column + Width;

    /// <summary>Has no cells.</summary>
    public bool IsEmpty => Height <= 0 || Width <= 0;

    /// <summary>The overlap of two rectangles (empty if none).</summary>
    public Rect Intersect(Rect other)
    {
        var top = Math.Max(Row, other.Row);
        var left = Math.Max(Column, other.Column);
        var bottom = Math.Min(Bottom, other.Bottom);
        var right = Math.Min(Right, other.Right);
        return new Rect(top, left, Math.Max(0, bottom - top), Math.Max(0, right - left));
    }

    /// <summary>Whether the cell is inside.</summary>
    public bool Contains(int row, int column) =>
        row >= Row && row < Bottom && column >= Column && column < Right;
}

/// <summary>One character cell of a <see cref="Surface"/>.</summary>
internal struct Cell : IEquatable<Cell>
{
    /// <summary>The grapheme shown (a character plus any combining marks); "" for the right half of a wide character.</summary>
    public string Text;

    public TextAttributes Attributes;

    public Hyperlink? Link;

    /// <summary>The right half of a wide character drawn in the cell to its left.</summary>
    public readonly bool IsContinuation => Text.Length == 0;

    public static Cell Blank(TextAttributes attributes) => new() { Text = " ", Attributes = attributes };

    public readonly bool Equals(Cell other) =>
        string.Equals(Text, other.Text, StringComparison.Ordinal) && Attributes == other.Attributes && Link == other.Link;

    public override readonly bool Equals(object? obj) => obj is Cell c && Equals(c);

    public override readonly int GetHashCode() => HashCode.Combine(Text, Attributes, Link);
}

/// <summary>
/// An in-memory screen that widgets draw into. Nothing reaches the terminal
/// until a <see cref="SurfaceRenderer"/> renders it, sending only what changed.
/// </summary>
public sealed class Surface
{
    private readonly Cell[] _cells;

    /// <summary>Creates a blank surface.</summary>
    public Surface(int height, int width)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        Height = height;
        Width = width;
        _cells = new Cell[height * width];
        Clear();
    }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>Columns.</summary>
    public int Width { get; }

    /// <summary>The whole surface as a canvas.</summary>
    public Canvas Canvas => new(this, new Rect(0, 0, Height, Width), new Rect(0, 0, Height, Width));

    /// <summary>Fills every cell with a blank in the given style.</summary>
    public void Clear(Style style = default)
    {
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        Array.Fill(_cells, Cell.Blank(attributes));
    }

    /// <summary>The text of a row, for tests and diagnostics (continuation cells omitted).</summary>
    public string RowText(int row) =>
        string.Concat(Enumerable.Range(0, Width).Select(c => _cells[(row * Width) + c].Text));

    /// <summary>The full style of a cell (every attribute set), for tests and diagnostics.</summary>
    public Style StyleAt(int row, int column)
    {
        var a = Get(row, column).Attributes;
        return new Style
        {
            Foreground = a.Foreground,
            Background = a.Background,
            UnderlineColor = a.UnderlineColor,
            Bold = a.Bold,
            Dim = a.Dim,
            Italic = a.Italic,
            Underline = a.Underline,
            Blink = a.Blink,
            Inverse = a.Inverse,
            Hidden = a.Hidden,
            Strikethrough = a.Strikethrough,
            Overline = a.Overline,
        };
    }
    internal ref Cell At(int row, int column) => ref _cells[(row * Width) + column];

    internal Cell Get(int row, int column) => _cells[(row * Width) + column];

    /// <summary>A copy of this surface (the renderer keeps the previous frame).</summary>
    public Surface Clone()
    {
        var copy = new Surface(Height, Width);
        Array.Copy(_cells, copy._cells, _cells.Length);
        return copy;
    }
}

/// <summary>
/// A clipped, translated view of a <see cref="Surface"/>: a widget draws in
/// its own coordinates (0,0 is its top-left) and can never draw outside its
/// bounds.
/// </summary>
public readonly struct Canvas
{
    private readonly Surface _surface;
    private readonly Rect _bounds; // in surface coordinates
    private readonly Rect _clip;   // in surface coordinates, inside _bounds

    internal Canvas(Surface surface, Rect bounds, Rect clip)
    {
        _surface = surface;
        _bounds = bounds;
        _clip = clip;
    }

    /// <summary>Rows of this canvas.</summary>
    public int Height => _bounds.Height;

    /// <summary>Columns of this canvas.</summary>
    public int Width => _bounds.Width;

    /// <summary>A canvas for a rectangle of this one (in this canvas's coordinates), clipped to it.</summary>
    public Canvas Sub(Rect area)
    {
        var bounds = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width);
        return new Canvas(_surface, bounds, bounds.Intersect(_clip));
    }

    /// <summary>Fills a rectangle (this canvas's coordinates) with a character in a style.</summary>
    public void Fill(Rect area, char c = ' ', Style style = default, Hyperlink? link = null)
    {
        var target = new Rect(_bounds.Row + area.Row, _bounds.Column + area.Column, area.Height, area.Width).Intersect(_clip);
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        var text = c.ToString();
        for (var r = target.Row; r < target.Bottom; r++)
        {
            for (var col = target.Column; col < target.Right; col++)
            {
                ref var cell = ref _surface.At(r, col);
                cell = new Cell { Text = text, Attributes = attributes, Link = link };
            }
        }
    }

    /// <summary>Fills the whole canvas.</summary>
    public void Clear(Style style = default) => Fill(new Rect(0, 0, Height, Width), ' ', style);

    /// <summary>
    /// Writes text at a position (this canvas's coordinates), clipped. Wide
    /// characters take two cells; combining marks join the previous cell.
    /// Control characters are not allowed. Returns the column after the text.
    /// </summary>
    public int Write(int row, int column, string text, Style style = default, Hyperlink? link = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var attributes = style.ApplyTo(TextAttributes.Defaults);
        var sr = _bounds.Row + row;
        var sc = _bounds.Column + column;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                throw new ArgumentException($"Control character U+{rune.Value:X4} in text.", nameof(text));
            }

            var cells = CellWidth.Of(rune);
            if (cells == 0)
            {
                // Combining mark: append to the previous cell if it is ours to draw.
                if (sc - 1 >= _clip.Column && _clip.Contains(sr, sc - 1))
                {
                    ref var prev = ref _surface.At(sr, sc - 1);
                    prev.Text += rune.ToString();
                }

                continue;
            }

            if (_clip.Contains(sr, sc) && (cells == 1 || _clip.Contains(sr, sc + 1)))
            {
                ref var cell = ref _surface.At(sr, sc);
                cell = new Cell { Text = rune.ToString(), Attributes = attributes, Link = link };
                if (cells == 2)
                {
                    ref var right = ref _surface.At(sr, sc + 1);
                    right = new Cell { Text = string.Empty, Attributes = attributes, Link = link };
                }
            }
            else if (cells == 2 && _clip.Contains(sr, sc))
            {
                // Half of a wide character would be clipped: show a blank instead.
                ref var cell = ref _surface.At(sr, sc);
                cell = new Cell { Text = " ", Attributes = attributes, Link = link };
            }

            sc += cells;
        }

        return sc - _bounds.Column;
    }
}

/// <summary>
/// Renders a <see cref="Surface"/> to the terminal, sending only the cells
/// that changed since the last render, in one transaction.
/// </summary>
public sealed class SurfaceRenderer
{
    private readonly Terminal _terminal;
    private Surface? _previous;

    /// <summary>Creates a renderer for <paramref name="terminal"/>.</summary>
    public SurfaceRenderer(Terminal terminal)
    {
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _terminal.Invalidated += (_, _) => Invalidate();
    }

    /// <summary>Forget what is on screen: the next render sends every cell (after a repair, resize or a foreign program).</summary>
    public void Invalidate() => _previous = null;

    /// <summary>
    /// Sends the changes in <paramref name="surface"/> (placed at
    /// <paramref name="origin"/>) since the last render, then puts the cursor
    /// back where it was. The surface must fit on the screen.
    /// </summary>
    public void Render(Surface surface, CellPosition origin = default)
    {
        ArgumentNullException.ThrowIfNull(surface);
        if (origin.Row + surface.Height > _terminal.Size.Height || origin.Column + surface.Width > _terminal.Size.Width)
        {
            throw new ArgumentException($"A {surface.Height}x{surface.Width} surface at {origin} does not fit a {_terminal.Size.Height}x{_terminal.Size.Width} screen.", nameof(surface));
        }

        var previous = _previous is { } p && p.Height == surface.Height && p.Width == surface.Width ? p : null;
        using (var tx = _terminal.BeginWrite())
        using (tx.PushPosition())
        using (tx.HideCursor())
        using (var pen = tx.OpenPen())
        {
            for (var r = 0; r < surface.Height; r++)
            {
                var c = 0;
                while (c < surface.Width)
                {
                    var cell = surface.Get(r, c);
                    var changed = previous is null || !cell.Equals(previous.Get(r, c)) ||
                                  (c + 1 < surface.Width && surface.Get(r, c + 1).IsContinuation && !surface.Get(r, c + 1).Equals(previous.Get(r, c + 1)));
                    if (!changed || cell.IsContinuation)
                    {
                        c++;
                        continue;
                    }

                    // A run of changed cells: one move, then text with only
                    // the attribute changes between cells.
                    var cursor = tx.Cursor;
                    if (!tx.CursorKnown || cursor.Row != origin.Row + r || cursor.Column != origin.Column + c || pen.PendingWrap)
                    {
                        tx.MoveTo(origin.Row + r, origin.Column + c);
                    }

                    while (c < surface.Width)
                    {
                        var run = surface.Get(r, c);
                        var runChanged = previous is null || !run.Equals(previous.Get(r, c)) ||
                                         (c + 1 < surface.Width && surface.Get(r, c + 1).IsContinuation && !surface.Get(r, c + 1).Equals(previous.Get(r, c + 1)));
                        if (!runChanged && !run.IsContinuation)
                        {
                            break;
                        }

                        if (!run.IsContinuation)
                        {
                            pen.Set(run.Attributes, run.Link);
                            tx.Write(run.Text);
                        }

                        c++;
                    }
                }
            }
        }

        _previous = surface.Clone();
    }
}
