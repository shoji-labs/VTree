using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>One line of an <see cref="InfoPanel"/>: a label, and a value (empty for a heading).</summary>
public sealed record InfoLine(string Label, string Value = "")
{
    /// <summary>The value's style; the panel's <see cref="InfoPanelColors.Value"/> when null.</summary>
    public Style? ValueStyle { get; init; }
}

/// <summary>An information panel's colours, by role.</summary>
public sealed record InfoPanelColors
{
    /// <summary>The frame and the title.</summary>
    public Style Frame { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Labels and headings.</summary>
    public Style Label { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Values.</summary>
    public Style Value { get; init; } = Style.Colors(Color.BrightWhite, Color.Black);

    /// <summary>ZTW's statistics panel in the dark scheme.</summary>
    public static InfoPanelColors Default { get; } = new();

    /// <summary>ZTW's original blue.</summary>
    public static InfoPanelColors Classic { get; } = new()
    {
        Frame = Style.Colors(Color.BrightCyan, Color.Blue),
        Label = Style.Colors(Color.BrightCyan, Color.Blue),
        Value = Style.Colors(Color.BrightYellow, Color.Blue),
    };
}

/// <summary>
/// A framed panel of labelled values, like ZTW's statistics panel: the
/// label on the left, the value right-aligned. A value that does not fit
/// beside its label goes on the next line. Everything is cut by cells
/// (<see cref="TextCells"/>) inside the frame; nothing is drawn past it.
/// </summary>
public sealed class InfoPanel : Element
{
    /// <summary>The title in the top border.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The lines, top to bottom; the host replaces them as things change.</summary>
    public IReadOnlyList<InfoLine> Lines { get; set; } = [];

    /// <summary>Colours by role.</summary>
    public InfoPanelColors Colors { get; set; } = InfoPanelColors.Default;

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
        canvas.Write(0, 0, "┌" + new string('─', width - 2) + "┐", Colors.Frame);
        canvas.Write(height - 1, 0, "└" + new string('─', width - 2) + "┘", Colors.Frame);
        for (var r = 1; r < height - 1; r++)
        {
            canvas.Write(r, 0, "│", Colors.Frame);
            canvas.Write(r, width - 1, "│", Colors.Frame);
        }

        if (Title.Length > 0 && width > 4)
        {
            canvas.Write(0, 1, TextCells.Truncate(Title, width - 2), Colors.Frame);
        }

        var inner = width - 2;
        var row = 1;
        foreach (var line in Lines)
        {
            if (row >= height - 1 || inner <= 0)
            {
                break;
            }

            var label = TextCells.Truncate(line.Label, inner);
            canvas.Write(row, 1, label, Colors.Label);
            if (line.Value.Length == 0)
            {
                row++;
                continue;
            }

            var valueStyle = line.ValueStyle ?? Colors.Value;
            var labelWidth = TextCells.Width(label);
            var valueWidth = TextCells.Width(line.Value);
            if (labelWidth + 1 + valueWidth > inner)
            {
                row++; // no room beside the label: the next line
                if (row >= height - 1)
                {
                    break;
                }

                labelWidth = -1;
            }

            var value = TextCells.Truncate(line.Value, inner - labelWidth - 1);
            canvas.Write(row, 1 + inner - TextCells.Width(value), value, valueStyle);
            row++;
        }
    }
}
