using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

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

    /// <summary>The reading of the picture, or null: while it runs, a <see cref="BusyRing"/> turns before the <see cref="Message"/>.</summary>
    public Task? Reading { get; set; }

    /// <summary>The ring before the message while the picture is read (it follows <see cref="Reading"/>).</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>
    /// The full-screen viewer's: the file named on a status line, and the
    /// viewer's command line under it (Alpha, Dump, Hex, Wrap, the zoom, Quit),
    /// as for any file the viewer shows (user, 2026-10-27: the hex and ASCII
    /// views are "always present"); null for neither (the thumbnail). The
    /// two lines also keep the picture off the screen's last row: a Sixel
    /// image reaching it would scroll the screen.
    /// </summary>
    public string? Caption { get; set; }

    /// <summary>
    /// What a command from the viewer did (Open), after the zoom on the status
    /// line, while the viewer covers the session's own status line; null for none.
    /// </summary>
    public string? Notice { get; set; }

    /// <summary>The <see cref="Notice"/> is a failure: drawn in the error colour.</summary>
    public bool NoticeFailed { get; set; }

    /// <summary>The rows under the picture with a <see cref="Caption"/>: a status line and the command line.</summary>
    public const int ViewerLines = 2;

    /// <summary>The viewer's command line under the picture: its modes, the zoom, Open, Quit.</summary>
    public static CommandLine Commands { get; } = new("VIEW",["&Alpha", "&Dump", "&Hex", "&Wrap", "{+ - Wheel} Zoom", "{←↑↓→ Drag} Move", "{Home} Whole", "&Open", "&Quit"]);

    /// <summary>The steps of <see cref="ZoomIn"/> and <see cref="ZoomOut"/>: 1 is the whole picture fitted.</summary>
    public static IReadOnlyList<double> ZoomSteps { get; } = [1, 1.5, 2, 3, 4, 6, 8];

    /// <summary>How much of a view an arrow moves it: a quarter.</summary>
    public const double PanShare = 0.25;

    /// <summary>The magnification: 1 shows the whole picture, 2 half of it twice as big.</summary>
    public double Zoom { get; private set; } = 1;

    /// <summary>The point of the picture at the view's centre, each from 0 to 1 (0.5, 0.5: the middle).</summary>
    public (double X, double Y) Center { get; private set; } = (0.5, 0.5);

    /// <summary>Raised when <see cref="Zoom"/> or <see cref="Center"/> changes (the host makes the picture again).</summary>
    public event EventHandler? ViewChanged;

    /// <summary>The next step up of <see cref="ZoomSteps"/>; false at the last.</summary>
    public bool ZoomIn() => ZoomTo(ZoomSteps.FirstOrDefault(z => z > Zoom, Zoom));

    /// <summary>The next step down of <see cref="ZoomSteps"/>; false at the whole picture.</summary>
    public bool ZoomOut() => ZoomTo(ZoomSteps.LastOrDefault(z => z < Zoom, Zoom));

    /// <summary>The whole picture again.</summary>
    public bool Fit() => ZoomTo(ZoomSteps[0]);

    /// <summary>
    /// Moves the view by <paramref name="columns"/> and <paramref name="rows"/>
    /// of <see cref="PanShare"/> each, never past the picture's edges; false
    /// when it cannot move that way (the whole picture is shown, or an edge).
    /// </summary>
    public bool Pan(int columns, int rows)
    {
        var step = PanShare / Zoom;
        return MoveTo(Center.X + (columns * step), Center.Y + (rows * step));
    }

    /// <summary>
    /// One zoom step in or out, keeping the point of the picture under the
    /// pointer where it is (the wheel): <paramref name="across"/> and
    /// <paramref name="down"/> are where the pointer is in the view, each a
    /// share from 0 to 1.
    /// </summary>
    public bool ZoomAt(bool zoomIn, double across, double down)
    {
        var (pointX, pointY) = (Center.X + ((across - 0.5) / Zoom), Center.Y + ((down - 0.5) / Zoom));
        var zoom = zoomIn ? ZoomSteps.FirstOrDefault(z => z > Zoom, Zoom) : ZoomSteps.LastOrDefault(z => z < Zoom, Zoom);
        if (zoom == Zoom)
        {
            return false;
        }

        Zoom = zoom;
        Center = Inside(pointX - ((across - 0.5) / zoom), pointY - ((down - 0.5) / zoom));
        ViewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Moves the picture with the pointer (a drag): <paramref name="columns"/>
    /// and <paramref name="rows"/> are how far the pointer went, so the
    /// picture follows it; never past the picture's edges.
    /// </summary>
    public bool Drag(int columns, int rows)
    {
        var (width, height) = (Math.Max(1, Bounds.Width), Math.Max(1, PictureRows(Bounds.Height)));
        return MoveTo(Center.X - (columns / (double)width / Zoom), Center.Y - (rows / (double)height / Zoom));
    }

    /// <summary>Where a cell of the element is in the picture's part of it, each a share from 0 to 1 (for <see cref="ZoomAt"/>).</summary>
    public (double Across, double Down) ShareAt(CellPosition cell) =>
        ((cell.Column + 0.5) / Math.Max(1, Bounds.Width), (cell.Row + 0.5) / Math.Max(1, PictureRows(Bounds.Height)));

    private bool ZoomTo(double zoom)
    {
        if (zoom == Zoom)
        {
            return false;
        }

        Zoom = zoom;
        Center = Inside(Center.X, Center.Y); // the view stays on the picture at its new size
        ViewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private bool MoveTo(double x, double y)
    {
        var inside = Inside(x, y);
        if (inside == Center)
        {
            return false;
        }

        Center = inside;
        ViewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // The nearest centre that keeps the whole view on the picture.
    private (double X, double Y) Inside(double x, double y)
    {
        var half = 0.5 / Zoom; // half the view, as a share of the picture
        return (Math.Clamp(x, half, 1 - half), Math.Clamp(y, half, 1 - half));
    }

    // The rows the picture may take: all, or all but the viewer's lines.
    private int PictureRows(int rows) => Caption is null ? rows : Math.Max(0, rows - ViewerLines);

    // The status line: the file, then how far it is zoomed, then the notice.
    private void DrawStatus(Canvas canvas, int row, string caption, ViewerColors colors)
    {
        var percent = (int)Math.Round(Zoom * 100);
        var column = canvas.Write(row, 0, TextCells.Truncate(caption, canvas.Width), colors.Value);
        column = canvas.Write(row, column + 2, $"Picture  {percent}%", colors.Status);
        if (Notice is { Length: > 0 } notice && column + 2 < canvas.Width)
        {
            canvas.Write(row, column + 2, TextCells.Truncate(notice, canvas.Width - column - 2), NoticeFailed ? colors.Error : colors.Value);
        }
    }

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
        if (Caption is { } caption && canvas.Height > ViewerLines)
        {
            var colors = ViewerColors.From(Theme);
            var status = canvas.Height - ViewerLines;
            DrawStatus(canvas, status, caption, colors);
            ViewerView.DrawCommands(canvas, status + 1, Commands, colors);
            canvas = canvas.Sub(new Rect(0, 0, PictureRows(canvas.Height), canvas.Width));
        }

        if (Image is not { } image)
        {
            if (Message is { Length: > 0 } message)
            {
                var reading = BusyRing.IsRunning(Reading);
                var ring = reading ? 2 : 0; // the ring and a space before the text
                var text = TextCells.Truncate(message, Math.Max(0, canvas.Width - ring));
                var at = Math.Max(0, (canvas.Width - TextCells.Width(text) - ring) / 2);
                if (reading)
                {
                    Ring.Style = Theme.Frame;
                    Ring.DrawAt(canvas, canvas.Height / 2, at, Reading, text);
                }
                else
                {
                    canvas.Write(canvas.Height / 2, at, text, Theme.Frame);
                }
            }

            return;
        }

        Draw(canvas, image, Sixel, CellPixels, background);
    }

    /// <summary>
    /// Draws <paramref name="image"/> centred in <paramref name="canvas"/>: a
    /// Sixel image over cells of <paramref name="cellPixels"/> when
    /// <paramref name="sixel"/>, else half blocks. Also how the item list
    /// draws its thumbnails.
    /// </summary>
    public static void Draw(Canvas canvas, TerminalImage image, bool sixel, (int Width, int Height) cellPixels, Style background)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (sixel)
        {
            var columns = Math.Min(canvas.Width, Ceiling(image.Width, cellPixels.Width));
            var rows = Math.Min(canvas.Height, Ceiling(image.Height, cellPixels.Height));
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
/// The image viewer's keys: <c>+</c> and <c>-</c> zoom in and out,
/// the arrows move around a zoomed picture, Home shows it whole again
/// (user, 2026-10-27); Esc or <c>Q</c> close it; the viewer's mode
/// letters (<c>A</c> <c>W</c> <c>H</c> <c>D</c>) show the file in that mode,
/// as they do for any file. The picture is not an option of its own: it is
/// what the viewer shows when a plug-in takes the file (user, 2026-10-27).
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
            switch (e.Action)
            {
                case NavigationAction.Back:
                    Closed?.Invoke(this, EventArgs.Empty);
                    break;
                case NavigationAction.Left:
                    View.Pan(-1, 0);
                    break;
                case NavigationAction.Right:
                    View.Pan(1, 0);
                    break;
                case NavigationAction.Up:
                    View.Pan(0, -1);
                    break;
                case NavigationAction.Down:
                    View.Pan(0, 1);
                    break;
                default:
                    return;
            }

            e.Handled = true; // an arrow at an edge stays here: focus has nowhere to go in a full-screen view
        };

        // The wheel zooms at the pointer; a drag with the left button moves the picture.
        view.Wheel += (_, e) =>
        {
            var (across, down) = View.ShareAt(e.PositionIn(View));
            View.ZoomAt(e.Delta > 0, across, down);
            e.Handled = true;
        };
        view.Mouse += OnMouse;
    }

    private CellPosition? _dragFrom;

    private void OnMouse(object? sender, MouseEventArgs e)
    {
        var at = e.PositionIn(View);
        switch (e.Action)
        {
            case MouseAction.Press when e.Button == MouseButton.Left:
                _dragFrom = at;
                break;
            case MouseAction.Move when _dragFrom is { } from:
                View.Drag(at.Column - from.Column, at.Row - from.Row);
                _dragFrom = at;
                break;
            case MouseAction.Release:
                _dragFrom = null;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>The view controlled.</summary>
    public ImageView View { get; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>O</c>: the file opened with its program, as the file window's Open does.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>Raised for the viewer's mode letters (<c>A</c>, <c>W</c>, <c>H</c>, <c>D</c>): the file in that mode.</summary>
    public event EventHandler<ViewModeEventArgs>? RawRequested;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key.Key == KeyCode.Home)
        {
            View.Fit();
            e.Handled = true;
            return;
        }

        if (!IsPlainLetter(e.Key))
        {
            return;
        }

        var letter = char.ToLowerInvariant(e.Key.Character);
        if (letter is '+' or '=') // = is + without Shift
        {
            View.ZoomIn();
        }
        else if (letter is '-' or '_')
        {
            View.ZoomOut();
        }
        else if (letter == 'q')
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
        else if (letter == 'o')
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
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
