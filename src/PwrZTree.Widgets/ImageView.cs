using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>
/// A picture filling the element (CLAUDE.md, "Images in the viewer"): a
/// Sixel image where the terminal draws them, else half blocks (<c>▀</c>,
/// the top pixel the foreground, the bottom one the background). The host
/// makes the picture at <see cref="PixelSize"/>, so it fills the cells
/// exactly; a smaller one is centred.
/// </summary>
public sealed class ImageView : Element
{
    private const string HalfBlock = "▀";

    /// <summary>The picture shown, or null for none.</summary>
    public TerminalImage? Image { get; set; }

    /// <summary>The terminal draws Sixel images; otherwise half blocks are drawn.</summary>
    public bool Sixel { get; set; }

    /// <summary>A cell's size in pixels on this terminal (it says so when asked; most fonts are 1:2).</summary>
    public (int Width, int Height) CellPixels { get; set; } = (10, 20);

    /// <summary>A line of text instead of a picture (still reading, or why there is none), or null.</summary>
    public string? Message { get; set; }

    /// <summary>
    /// A line under the picture (the full-screen viewer's: the file), or
    /// null for none. It also keeps the picture off the element's last row:
    /// a Sixel image reaching the screen's last row would scroll the screen.
    /// </summary>
    public string? Caption { get; set; }

    // The rows the picture may take: all, or all but the caption's.
    private int PictureRows(int rows) => Caption is null ? rows : Math.Max(0, rows - 1);

    /// <summary>The picture's size in pixels for the element's cells: the cells' pixels for Sixel, two pixels a cell for half blocks.</summary>
    public (int Width, int Height) PixelSize => PixelSizeFor(Bounds.Width, PictureRows(Bounds.Height));

    /// <summary>The picture's size in pixels for <paramref name="columns"/> by <paramref name="rows"/> cells.</summary>
    public (int Width, int Height) PixelSizeFor(int columns, int rows) =>
        Sixel ? (columns * CellPixels.Width, rows * CellPixels.Height) : (columns, rows * 2);

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var background = Theme.Background;
        canvas.Clear(background);
        if (Caption is { } caption && canvas.Height > 0)
        {
            canvas.Write(canvas.Height - 1, 0, TextCells.Truncate(caption, canvas.Width), Theme.Frame);
            canvas = canvas.Sub(new Rect(0, 0, PictureRows(canvas.Height), canvas.Width));
        }

        if (Image is not { } image)
        {
            if (Message is { Length: > 0 } message)
            {
                var text = TextCells.Truncate(message, canvas.Width);
                canvas.Write(canvas.Height / 2, Math.Max(0, (canvas.Width - TextCells.Width(text)) / 2), text, Theme.Frame);
            }

            return;
        }

        if (Sixel)
        {
            var columns = Math.Min(canvas.Width, Ceiling(image.Width, CellPixels.Width));
            var rows = Math.Min(canvas.Height, Ceiling(image.Height, CellPixels.Height));
            canvas.Image(new Rect((canvas.Height - rows) / 2, (canvas.Width - columns) / 2, rows, columns), image, background);
            return;
        }

        DrawHalfBlocks(canvas, image);
    }

    private static void DrawHalfBlocks(Canvas canvas, TerminalImage image)
    {
        var columns = Math.Min(canvas.Width, image.Width);
        var rows = Math.Min(canvas.Height, Ceiling(image.Height, 2));
        var top = (canvas.Height - rows) / 2;
        var left = (canvas.Width - columns) / 2;
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                var upper = image.At(c, r * 2);
                var lower = (r * 2) + 1 < image.Height ? image.At(c, (r * 2) + 1) : upper;
                canvas.Write(top + r, left + c, HalfBlock, Style.Colors(upper, lower));
            }
        }
    }

    private static int Ceiling(int pixels, int cell) => (pixels + cell - 1) / Math.Max(1, cell);
}

/// <summary>
/// The image viewer's keys: Esc or <c>Q</c> close it; the raw viewer of the
/// same file is one key away, as in every viewer (<c>R</c>, or <c>A</c>
/// <c>W</c> <c>H</c> <c>D</c> for that mode at once).
/// </summary>
public sealed class ImageController
{
    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public ImageController(ImageView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        view.KeyPressed += OnKey;
        view.Navigate += (_, e) =>
        {
            if (e.Action == NavigationAction.Back)
            {
                Closed?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }
        };
    }

    /// <summary>The view controlled.</summary>
    public ImageView View { get; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>R</c>: the raw view of the file.</summary>
    public event EventHandler? SwitchRequested;

    /// <summary>Raised for the raw viewer's mode letters (<c>A</c>, <c>W</c>, <c>H</c>, <c>D</c>): its view, in that mode.</summary>
    public event EventHandler<ViewModeEventArgs>? RawRequested;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!IsPlainLetter(e.Key))
        {
            return;
        }

        var letter = char.ToLowerInvariant(e.Key.Character);
        if (letter == 'q')
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
        else if (letter == 'r')
        {
            SwitchRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (ViewModeEventArgs.ModeOf(e.Key.Character) is { } mode)
        {
            RawRequested?.Invoke(this, new ViewModeEventArgs(mode));
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    // A letter typed alone: not a chord with Ctrl or Alt.
    private static bool IsPlainLetter(KeyInput key) =>
        key.Key == KeyCode.Character && (key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0;
}
