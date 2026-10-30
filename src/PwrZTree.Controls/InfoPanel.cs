using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>How an <see cref="InfoLine"/> is laid out.</summary>
public enum InfoLineKind
{
    /// <summary>A label on the left and its value on the right (ZTW's <c>Files      11</c>).</summary>
    Item,

    /// <summary>The label alone, centred (ZTW's <c>Logged</c>, <c>Current File</c>).</summary>
    Heading,

    /// <summary>The label alone, from the left (ZTW's <c>DISK Z:SystemDisk</c>, a file's name).</summary>
    Text,

    /// <summary>A horizontal rule joined to the frame (<c>├────┤</c>).</summary>
    Separator,
}

/// <summary>One line of an <see cref="InfoPanel"/>.</summary>
public sealed record InfoLine(string Label, string Value = "")
{
    /// <summary>The layout.</summary>
    public InfoLineKind Kind { get; init; }

    /// <summary>
    /// The value's style, over the panel's <see cref="InfoPanelColors.Value"/>:
    /// what it leaves unset (e.g. the background) comes from the panel.
    /// </summary>
    public Style? ValueStyle { get; init; }

    /// <summary>
    /// The value is a path: when it is too long it is shortened by
    /// <see cref="PathText.Compact"/> (root, …, nearest parents, name)
    /// instead of being wrapped.
    /// </summary>
    public bool IsPath { get; init; }

    /// <summary>
    /// Shorter ways to write the value, longest first (a date and time:
    /// with seconds, without, the date alone). The panel uses the first that
    /// fits, beside the label or on the line below; such a value always
    /// takes one line, never wrapped.
    /// </summary>
    public IReadOnlyList<string> Shorter { get; init; } = [];

    /// <summary>
    /// Where the value leads (a file, a web page): its cells are a terminal
    /// hyperlink (OSC 8), which the terminal itself opens (Ctrl+click).
    /// </summary>
    public Hyperlink? Link { get; init; }

    /// <summary>
    /// What the line is waiting for (an item being read off the UI thread),
    /// or null: while it runs, a <see cref="BusyRing"/> turns before the line.
    /// </summary>
    public Task? Work { get; init; }

    /// <summary>A rule across the panel.</summary>
    public static InfoLine Separator { get; } = new(string.Empty) { Kind = InfoLineKind.Separator };

    /// <summary>A centred heading.</summary>
    public static InfoLine Heading(string text) => new(text) { Kind = InfoLineKind.Heading };

    /// <summary>Text from the left, across the panel.</summary>
    public static InfoLine Text(string text) => new(text) { Kind = InfoLineKind.Text };
}

/// <summary>An information panel's colours, by role.</summary>
public sealed record InfoPanelColors
{
    /// <summary>The frame and the title.</summary>
    public Style Frame { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Labels and headings.</summary>
    public Style Label { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Values (ZTW's file colour: bright yellow).</summary>
    public Style Value { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>ZTW's statistics panel in the dark scheme.</summary>
    public static InfoPanelColors Default { get; } = new();

    /// <summary>A theme's panel: frames and labels, values.</summary>
    public static InfoPanelColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new() { Frame = theme.Frame, Label = theme.Frame, Value = theme.Value };
    }

    /// <summary>ZTW's original blue.</summary>
    public static InfoPanelColors Classic { get; } = new()
    {
        Frame = Style.Colors(Color.BrightCyan, Color.Blue),
        Label = Style.Colors(Color.BrightCyan, Color.Blue),
        Value = Style.Colors(Color.BrightYellow, Color.Blue),
    };
}

/// <summary>
/// A framed panel of lines, laid out like ZTW's statistics panel: sections
/// split by rules, centred headings, labels on the left with their values
/// right-aligned. A value too long for its line goes below its label: a
/// path shortened in the middle, anything else wrapped over up to
/// <see cref="MaxValueRows"/> rows. Everything is cut by cells
/// (<see cref="TextCells"/>) inside the frame; nothing is drawn past it.
/// </summary>
public sealed class InfoPanel : Element
{
    /// <summary>The most rows one wrapped value may take.</summary>
    public const int MaxValueRows = 3;

    /// <summary>The title in the top border.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The lines, top to bottom; the host replaces them as things change.</summary>
    public IReadOnlyList<InfoLine> Lines { get; set; } = [];

    /// <summary>Colours by role.</summary>
    public InfoPanelColors Colors { get => _colors ?? InfoPanelColors.From(Theme); set => _colors = value; }

    private InfoPanelColors? _colors;

    /// <summary>
    /// The panel shares its left side with the window frame beside it (ZTW):
    /// the corners there become junctions (<c>┬</c>, <c>┴</c>).
    /// </summary>
    public bool Joined { get; set; }

    /// <summary>Rows (panel coordinates) where a rule from the window on the left meets the panel's side: drawn <c>┤</c>.</summary>
    public IReadOnlyList<int> LeftJoins { get; set; } = [];

    /// <summary>
    /// Whether the panel draws its own frame. Inside a window it does not:
    /// the window's title bar and the border beside it are the panel's edges,
    /// so between two windows there is one line, never two (ZTW).
    /// </summary>
    public bool Framed { get; set; } = true;

    // The first column inside the frame: 1 framed, 0 without one.
    private int _left;

    private ImageView? _preview;

    /// <summary>The ring drawn before a line whose <see cref="InfoLine.Work"/> runs.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>
    /// A picture of the current item at the panel's foot (an image's
    /// thumbnail), under a rule, as wide as the panel. Null or hidden: the
    /// lines have the whole panel.
    /// </summary>
    public ImageView? Preview
    {
        get => _preview;
        set
        {
            if (_preview is not null)
            {
                Remove(_preview);
            }

            _preview = value;
            if (value is not null)
            {
                Add(value);
            }
        }
    }

    /// <summary>A preview with fewer rows than this is not shown: the lines need the room more.</summary>
    public const int MinPreviewRows = 4;

    /// <summary>The share of the panel a preview may always take, whatever the lines need: half.</summary>
    public const int PreviewShare = 2;

    /// <summary>
    /// The rows of a preview <paramref name="columns"/> wide in a panel of
    /// <paramref name="rows"/>, with <paramref name="free"/> rows left under
    /// the lines: square in pixels, in what the lines leave or half the
    /// panel, whichever is more (a file's own list view can fill any panel,
    /// and its picture says more than the properties at its end, which are
    /// cut as they are at the panel's foot); none below <see cref="MinPreviewRows"/>.
    /// </summary>
    public static int PreviewRows(int columns, int rows, int free, (int Width, int Height) cellPixels)
    {
        var square = (int)Math.Round((double)columns * cellPixels.Width / Math.Max(1, cellPixels.Height));
        var room = Math.Max(free, (rows / PreviewShare) - 1);
        var shown = Math.Min(square, room);
        return shown >= MinPreviewRows ? shown : 0;
    }

    // The rows the lines take from the panel's top (frame included), drawn on a scratch surface.
    private int LinesHeight(Size size)
    {
        var frame = Framed ? 1 : 0;
        var scratch = new Surface(Math.Max(1, size.Height), Math.Max(1, size.Width)).Canvas;
        _left = frame;
        return DrawLines(scratch, frame, size.Height - 1 - frame, size.Width - (2 * frame));
    }

    private bool ShowsPreview => _preview is { IsVisible: true };

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_preview is { } preview)
        {
            var frame = Framed ? 1 : 0;
            var inner = finalSize.Width - (2 * frame);
            var free = finalSize.Height - frame - LinesHeight(finalSize) - 1; // under the lines and the rule above the picture
            var rows = PreviewRows(inner, finalSize.Height - (2 * frame), free, preview.CellPixels);
            preview.Bounds = new Rect(finalSize.Height - frame - rows, frame, rows, inner);
        }

        return base.ArrangeOverride(finalSize);
    }

    // The last row the lines may use: above the preview's rule when there is one.
    private int LastLine(int last) => ShowsPreview && _preview!.Bounds.Height > 0 ? _preview.Bounds.Row - 2 : last;

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        var height = canvas.Height;
        if (width < 2 || height < 2)
        {
            return;
        }

        canvas.Clear(Colors.Value);
        if (ShowsPreview && _preview!.Bounds.Height > 0)
        {
            var rule = _preview.Bounds.Row - 1;
            if (Framed)
            {
                canvas.Write(rule, 0, "├" + new string('─', width - 2) + "┤", Colors.Frame);
            }
            else
            {
                canvas.HorizontalRule(rule, 0, width, Colors.Frame);
            }
        }

        if (!Framed)
        {
            _left = 0;
            DrawLines(canvas, 0, LastLine(height - 1), width);
            return;
        }

        _left = 1;
        canvas.Write(0, 0, (Joined ? "┬" : "┌") + new string('─', width - 2) + "┐", Colors.Frame);
        canvas.Write(height - 1, 0, (Joined ? "┴" : "└") + new string('─', width - 2) + "┘", Colors.Frame);
        for (var r = 1; r < height - 1; r++)
        {
            canvas.Write(r, 0, "│", Colors.Frame);
            canvas.Write(r, width - 1, "│", Colors.Frame);
        }

        foreach (var join in LeftJoins)
        {
            if (join > 0 && join < height - 1)
            {
                canvas.Write(join, 0, "┤", Colors.Frame);
            }
        }

        if (Title.Length > 0 && width > 4)
        {
            canvas.Write(0, 1, TextCells.Truncate(Title, width - 2), Colors.Frame);
        }

        DrawLines(canvas, 1, LastLine(height - 2), width - 2);
    }

    // The lines from row `first` to row `last`, `inner` cells wide; returns the next free row.
    private int DrawLines(Canvas canvas, int first, int last, int inner)
    {
        var row = first;
        foreach (var line in Lines)
        {
            if (row > last || inner <= 0)
            {
                break;
            }

            row = Draw(canvas, line, row, last, inner);
        }

        return row;
    }

    // Draws one line from row; returns the next free row.
    private int Draw(Canvas canvas, InfoLine line, int row, int last, int inner)
    {
        var label = TextCells.Truncate(Printable(line.Label), inner);
        switch (line.Kind)
        {
            case InfoLineKind.Separator:
                if (Framed)
                {
                    canvas.Write(row, 0, "├" + new string('─', inner) + "┤", Colors.Frame);
                }
                else
                {
                    canvas.HorizontalRule(row, 0, inner, Colors.Frame); // joins the border beside the window
                }

                return row + 1;
            case InfoLineKind.Heading:
                canvas.Write(row, _left + ((inner - TextCells.Width(label)) / 2), label, Colors.Label);
                return row + 1;
            case InfoLineKind.Text:
                var start = BusyRing.IsRunning(line.Work) ? Ring.DrawAt(canvas, row, _left, line.Work) + 1 : _left;
                var room = inner - (start - _left);
                if (room <= 0)
                {
                    return row + 1;
                }

                var shown = line.IsPath ? PathText.Compact(Printable(line.Label), room) : TextCells.Truncate(label, room);
                var textStyle = Over(Colors.Value, line.ValueStyle);
                canvas.Write(row, start, shown, line.Link is null ? textStyle : textStyle with { Underline = true }, line.Link);
                return row + 1;
        }

        canvas.Write(row, _left, label, Colors.Label);
        var text = Printable(line.Value);
        if (text.Length == 0)
        {
            return row + 1;
        }

        var style = Over(Colors.Value, line.ValueStyle);
        if (line.Link is not null)
        {
            style = style with { Underline = true }; // shows what the terminal will open
        }

        var labelWidth = TextCells.Width(label);
        var forms = line.Shorter.Count == 0 ? [text] : new[] { text }.Concat(line.Shorter.Select(Printable)).ToList();
        if (forms.FirstOrDefault(f => labelWidth + 1 + TextCells.Width(f) <= inner) is { } beside)
        {
            canvas.Write(row, _left + inner - TextCells.Width(beside), beside, style, line.Link);
            return row + 1;
        }

        // No room beside the label: below it.
        row++;
        if (row > last)
        {
            return row;
        }

        if (line.IsPath)
        {
            canvas.Write(row, _left, PathText.Compact(text, inner), style, line.Link);
            return row + 1;
        }

        if (line.Shorter.Count > 0)
        {
            // One line, always: the longest form that fits, else the shortest, cut.
            var below = forms.FirstOrDefault(f => TextCells.Width(f) <= inner) ?? TextCells.Truncate(forms[^1], inner);
            canvas.Write(row, _left + inner - TextCells.Width(below), below, style, line.Link);
            return row + 1;
        }

        var pieces = Wrap(text, inner, Math.Min(MaxValueRows, last - row + 1));
        for (var i = 0; i < pieces.Count; i++)
        {
            // Right-aligned like any value; a full piece fills the line anyway.
            canvas.Write(row, _left + inner - TextCells.Width(pieces[i]), pieces[i], style, line.Link);
            row++;
        }

        return row;
    }

    // Splits text into pieces of at most `cells` cells, at most `rows` of
    // them; the last is cut with … when text remains. Runs of spaces (a
    // formatted value's padding) count as one; a line breaks at a space, or
    // after a path's separator, rather than inside a word or a name.
    private static List<string> Wrap(string text, int cells, int rows)
    {
        var pieces = new List<string>();
        var rest = SpacesCollapsed(text).TrimStart();
        while (rest.Length > 0 && pieces.Count < rows)
        {
            if (pieces.Count == rows - 1 || TextCells.Width(rest) <= cells)
            {
                pieces.Add(TextCells.Truncate(rest, cells));
                break;
            }

            var piece = TextCells.Truncate(rest, cells, string.Empty);
            var cutsWord = piece.Length < rest.Length && rest[piece.Length] != ' ';
            if (cutsWord && BreakIn(piece) is var at && at > cells / 2)
            {
                piece = piece[..at]; // break at a word or a separator near the end
            }

            pieces.Add(piece);
            rest = rest[piece.Length..].TrimStart();
        }

        return pieces;
    }

    // Where a piece may end: before its last space, or after its last path separator.
    private static int BreakIn(string piece) =>
        Math.Max(piece.LastIndexOf(' '), piece.LastIndexOfAny(['\\', '/']) + 1);

    private static string SpacesCollapsed(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, " {2,}", " ");

    // Values come from arbitrary objects: line breaks and tabs become spaces.
    private static string Printable(string text) =>
        text.Any(char.IsControl) ? new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()) : text;

    private static Style Over(Style under, Style? over) => over is not { } o ? under : under with
    {
        Foreground = o.Foreground ?? under.Foreground,
        Background = o.Background ?? under.Background,
        Bold = o.Bold ?? under.Bold,
        Dim = o.Dim ?? under.Dim,
        Italic = o.Italic ?? under.Italic,
        Underline = o.Underline ?? under.Underline,
        Inverse = o.Inverse ?? under.Inverse,
        Strikethrough = o.Strikethrough ?? under.Strikethrough,
    };
}
