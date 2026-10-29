using System.Globalization;
using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// One line of text as the viewer draws it, in cells: tabs expanded, and
/// every control or formatting character (an escape, a bidi override) shown
/// as <see cref="ControlMark"/>, so nothing in a file can reach the terminal
/// as a command or reorder what is drawn.
/// </summary>
public sealed class LaidOutLine
{
    /// <summary>What a control character is drawn as.</summary>
    public const string ControlMark = "·";

    private readonly List<(string Text, int Cell, int Width)> _runes;
    private readonly int[] _cellOfChar;
    private (int Width, IReadOnlyList<int> Starts)? _wrap;

    private LaidOutLine(List<(string, int, int)> runes, int[] cellOfChar, int cells)
    {
        _runes = runes;
        _cellOfChar = cellOfChar;
        Cells = cells;
    }

    /// <summary>Cells the whole line takes.</summary>
    public int Cells { get; }

    /// <summary>Lays out <paramref name="text"/> with tab stops every <paramref name="tabWidth"/> cells.</summary>
    public static LaidOutLine Of(string text, int tabWidth)
    {
        ArgumentNullException.ThrowIfNull(text);
        var runes = new List<(string, int, int)>();
        var cellOfChar = new int[text.Length + 1];
        var cell = 0;
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            for (var i = 0; i < rune.Utf16SequenceLength; i++)
            {
                cellOfChar[index + i] = cell;
            }

            index += rune.Utf16SequenceLength;
            if (rune.Value == '\t')
            {
                var spaces = tabWidth - (cell % tabWidth);
                runes.Add((new string(' ', spaces), cell, spaces));
                cell += spaces;
            }
            else if (IsControl(rune))
            {
                runes.Add((ControlMark, cell, 1));
                cell++;
            }
            else
            {
                var width = TextCells.Width(rune);
                runes.Add((rune.ToString(), cell, width));
                cell += width;
            }
        }

        cellOfChar[text.Length] = cell;
        return new LaidOutLine(runes, cellOfChar, cell);
    }

    /// <summary>The cell where the character at <paramref name="charIndex"/> of the text starts.</summary>
    public int CellOf(int charIndex) => _cellOfChar[Math.Clamp(charIndex, 0, _cellOfChar.Length - 1)];

    /// <summary>
    /// The text drawn in cells <paramref name="fromCell"/> to
    /// <paramref name="fromCell"/> + <paramref name="cells"/>: a wide
    /// character cut by either edge becomes a space.
    /// </summary>
    public string Slice(int fromCell, int cells)
    {
        var end = fromCell + cells;
        var text = new StringBuilder();
        foreach (var (rune, cell, width) in _runes)
        {
            if (cell + width <= fromCell)
            {
                continue;
            }

            if (cell >= end)
            {
                break;
            }

            if (cell < fromCell || cell + width > end)
            {
                text.Append(' ', Math.Min(cell + width, end) - Math.Max(cell, fromCell)); // cut by an edge (a wide character, a tab)
            }
            else
            {
                text.Append(rune);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Where each row starts when the line is wrapped at
    /// <paramref name="width"/> cells; a row never ends inside a character.
    /// Always at least one row (an empty line is one).
    /// </summary>
    public IReadOnlyList<int> WrapStarts(int width)
    {
        width = Math.Max(1, width);
        if (_wrap is { } known && known.Width == width)
        {
            return known.Starts;
        }

        var starts = new List<int> { 0 };
        var rowStart = 0;
        foreach (var (_, cell, runeWidth) in _runes)
        {
            if (cell + runeWidth - rowStart > width && cell > rowStart)
            {
                if (runeWidth > width)
                {
                    continue; // a tab wider than the row: it overflows, never loops
                }

                rowStart = cell;
                starts.Add(cell);
            }
        }

        _wrap = (width, starts);
        return starts;
    }

    // C0, DEL, C1, and formatting characters (bidi controls, zero-width
    // spaces, line and paragraph separators): never drawn as themselves.
    private static bool IsControl(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
