using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// The frame around a ZTW window (the tree, later the file list): a box
/// whose left side is the window's scroll bar (<c>░</c>, with <c>▓</c> where
/// the cursor is) and whose top border carries a counter (<c>┤1/8├</c>, the
/// cursor's position and the number of rows). The window itself is placed
/// inside it by the host, one cell in from each side.
/// </summary>
/// <remarks>
/// A panel to its right shares its right side (<see cref="InfoPanel.Joined"/>
/// draws the junctions), as ZTW's statistics panel does.
/// </remarks>
public sealed class WindowFrame : Element
{
    /// <summary>The label at the right of the top border (the tree's <c>1/8</c>, a file window's sort <c>n</c>); none when empty.</summary>
    public string Counter { get; set; } = string.Empty;

    /// <summary>The label at the right of the bottom border (a file window's ordinal, <c>31/91</c>); none when empty.</summary>
    public string BottomLabel { get; set; } = string.Empty;

    /// <summary>
    /// The top border is shared with a frame above (ZTW's divider between the
    /// tree and the small file window): its corners are <c>├</c> and <c>┤</c>.
    /// </summary>
    public bool JoinedAbove { get; set; }

    /// <summary>The cursor's row index, for the scroll bar's thumb.</summary>
    public int Cursor { get; set; }

    /// <summary>The first row shown.</summary>
    public int Top { get; set; }

    /// <summary>How many rows there are in all.</summary>
    public int Total { get; set; }

    /// <summary>The frame's style.</summary>
    public Style Style { get => _style ?? Theme.Frame; set => _style = value; }

    private Style? _style;

    /// <summary>The scroll bar's glyphs: the track and the thumb.</summary>
    public (string Track, string Thumb) ScrollGlyphs { get; set; } = ("░", "▓");

    /// <summary>
    /// The row (inside the frame) of the scroll bar's thumb: the cursor's
    /// row while everything fits, else the cursor's position scaled to the bar.
    /// </summary>
    public static int ThumbRow(int cursor, int top, int total, int rows)
    {
        if (rows <= 0 || total <= 0)
        {
            return 0;
        }

        if (total <= rows)
        {
            return Math.Clamp(cursor - top, 0, rows - 1);
        }

        return (int)Math.Round((double)Math.Clamp(cursor, 0, total - 1) * (rows - 1) / (total - 1));
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        var height = canvas.Height;
        if (width < 2 || height < 2)
        {
            return;
        }

        canvas.Write(0, 0, (JoinedAbove ? "├" : "┌") + new string('─', width - 2) + (JoinedAbove ? "┤" : "┐"), Style);
        canvas.Write(height - 1, 0, "└" + new string('─', width - 2) + "┘", Style);
        var rows = height - 2;
        var thumb = ThumbRow(Cursor, Top, Total, rows);
        for (var r = 0; r < rows; r++)
        {
            canvas.Write(r + 1, 0, r == thumb && Total > 0 ? ScrollGlyphs.Thumb : ScrollGlyphs.Track, Style);
            canvas.Write(r + 1, width - 1, "│", Style);
        }

        Label(canvas, 0, Counter);
        Label(canvas, height - 1, BottomLabel);
    }

    private void Label(Canvas canvas, int row, string text)
    {
        if (text.Length > 0 && TextCells.Width(text) + 4 < canvas.Width)
        {
            var label = "┤" + text + "├";
            canvas.Write(row, canvas.Width - 1 - TextCells.Width(label), label, Style);
        }
    }
}
