using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>What a window's title bar buttons ask for.</summary>
public enum WindowCommand
{
    /// <summary>The red light: close.</summary>
    Close,

    /// <summary>The yellow light: minimise to the taskbar.</summary>
    Minimise,

    /// <summary>The green light: full screen, or back.</summary>
    FullScreen,
}

/// <summary>A title bar button chosen.</summary>
public sealed class WindowCommandEventArgs(WindowCommand command) : EventArgs
{
    /// <summary>The command.</summary>
    public WindowCommand Command { get; } = command;
}

/// <summary>
/// A window, macOS style (CLAUDE.md, "Windows and the taskbar"): a title bar
/// with three lights on the left (red close, yellow minimise, green full
/// screen; grey while another window is active) and the title centred, over
/// its content, which fills the rest. Windows are tiled by a
/// <see cref="SplitContainer"/>: they cannot be moved, only the borders
/// between them resized.
/// </summary>
/// <remarks>
/// The window only asks (<see cref="Command"/>); its host minimises, closes or
/// makes it full screen, so it can also keep a window that must not close.
/// </remarks>
public sealed class Window : Element
{
    private const int CloseColumn = 1;
    private const int MinimiseColumn = 3;
    private const int FullScreenColumn = 5;
    private Element? _content;

    /// <summary>A window around <paramref name="content"/>.</summary>
    public Window(Element content, string title)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        IsFocusScope = true; // a click on the title bar activates the client area
        Click += OnClick;
    }

    /// <summary>The title, centred in the title bar.</summary>
    public string Title { get; set; }

    /// <summary>Its name on the taskbar (short, like an application's in the Dock); null: <see cref="Title"/>.</summary>
    public string? TaskTitle { get; set; }

    /// <summary>A short state on the right of the title bar (a counter, "running").</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The colours of <see cref="Status"/> (a program's progress: cyan, red, orange, green); null: the title bar's.</summary>
    public Style? StatusStyle { get; set; }

    /// <summary>What the window shows, below its title bar.</summary>
    public Element Content
    {
        get => _content!;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_content is not null)
            {
                Remove(_content);
            }

            _content = value;
            Add(value);
        }
    }

    /// <summary>In the taskbar, not on screen (the host also hides it).</summary>
    public bool IsMinimised { get; set; }

    /// <summary>Covering the whole screen (the <see cref="Desktop"/> gives it the bounds).</summary>
    public bool IsFullScreen { get; set; }

    /// <summary>What runs in it, for its taskbar entry: running, failed (red), warnings; hidden when idle.</summary>
    public ProgressState State { get; set; }

    /// <summary>Its progress when known (0–100).</summary>
    public int? Percent { get; set; }

    /// <summary>What ran in it has finished (its result colour stays until acknowledged).</summary>
    public bool IsFinished { get; set; }

    /// <summary>The title bar.</summary>
    public Style BarStyle { get; set; } = Style.Colors(Color.White, Color.BrightBlack);

    /// <summary>The title bar of the active window.</summary>
    public Style ActiveBarStyle { get; set; } = Style.Colors(Color.Black, Color.White);

    /// <summary>Close, minimise and full screen lights, active.</summary>
    public (Color Close, Color Minimise, Color FullScreen) Lights { get; set; } = (Color.BrightRed, Color.BrightYellow, Color.BrightGreen);

    /// <summary>A light while another window is active.</summary>
    public Color InactiveLight { get; set; } = Color.White;

    /// <summary>A title bar button was clicked.</summary>
    public event EventHandler<WindowCommandEventArgs>? Command;

    /// <summary>Whether <paramref name="column"/> of the title bar is one of the lights.</summary>
    public static bool IsLight(int column) => column is CloseColumn or MinimiseColumn or FullScreenColumn;

    /// <summary>Raises <see cref="Command"/> (the host's keys use it too).</summary>
    public void Request(WindowCommand command) => Command?.Invoke(this, new WindowCommandEventArgs(command));

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        // The title bar is the first row; the content is the rest.
        var content = new Rect(1, 0, Math.Max(0, finalSize.Height - 1), finalSize.Width);
        Content.Measure(new Size(content.Width, content.Height));
        Content.Arrange(content);
        return finalSize;
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        if (canvas.Height == 0 || canvas.Width == 0)
        {
            return;
        }

        var active = IsFocusWithin;
        var bar = active ? ActiveBarStyle : BarStyle;
        canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', bar);
        Light(canvas, CloseColumn, active ? Lights.Close : InactiveLight, bar);
        Light(canvas, MinimiseColumn, active ? Lights.Minimise : InactiveLight, bar);
        Light(canvas, FullScreenColumn, active ? Lights.FullScreen : InactiveLight, bar);

        var status = Status.Length > 0 ? " " + Status + " " : string.Empty;
        var room = canvas.Width - FullScreenColumn - 3 - TextCells.Width(status);
        if (room > 2)
        {
            var title = TextCells.Truncate(Title, room);
            var width = TextCells.Width(title);
            var start = Math.Max(FullScreenColumn + 2, (canvas.Width - width) / 2);
            canvas.Write(0, start, title, bar);
        }

        if (status.Length > 0)
        {
            canvas.Write(0, canvas.Width - TextCells.Width(status), status, StatusStyle ?? bar);
        }
    }

    private static void Light(Canvas canvas, int column, Color color, Style bar) =>
        canvas.Write(0, column, "●", new Style { Foreground = color, Background = bar.Background });

    private void OnClick(object? sender, ClickEventArgs e)
    {
        var at = e.PositionIn(this);
        if (at.Row != 0 || e.Button != MouseButton.Left)
        {
            return;
        }

        WindowCommand? command = at.Column switch
        {
            CloseColumn => WindowCommand.Close,
            MinimiseColumn => WindowCommand.Minimise,
            FullScreenColumn => WindowCommand.FullScreen,
            _ => null,
        };
        if (command is { } chosen)
        {
            Request(chosen);
            e.Handled = true;
        }
    }
}
