using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>
/// A program running inside the UI (CLAUDE.md, "Terminal pane"): a frame
/// with the program's title, focus and progress on its border, and an
/// interior the program draws itself. The View only draws the frame and
/// reserves the interior (<see cref="Canvas.Reserve"/>), so the renderer
/// never writes there; the program's output reaches the terminal through
/// the host's <c>WriteTransaction.WritePane</c>.
/// </summary>
/// <remarks>Minimised, it is one line: a strip saying what runs and how to get it back.</remarks>
public sealed class TerminalPane : Element
{
    /// <summary>A pane; focusable, so the program gets the keys.</summary>
    public TerminalPane() => IsFocusable = true;

    /// <summary>What runs (the program's own title when it sets one).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The program's progress (OSC 9;4).</summary>
    public ProgressState Progress { get; set; }

    /// <summary>The percent of <see cref="Progress"/>.</summary>
    public int ProgressPercent { get; set; }

    /// <summary>One line: the program keeps running, its screen is hidden.</summary>
    public bool IsMinimised { get; set; }

    /// <summary>No frame: the program has all of the pane (the host gives it the whole terminal).</summary>
    public bool IsFullScreen { get; set; }

    /// <summary>
    /// Only a title bar on top, no sides or bottom: the interior is full
    /// width, as a console's is (the eXecute pane, where PSReadLine draws
    /// the prompt inside the pane and wraps at the console's width).
    /// </summary>
    public bool IsTitleBarOnly { get; set; }

    /// <summary>The key that starts a pane command (shown on the frame).</summary>
    public string PrefixLabel { get; set; } = "F12";

    /// <summary>Frame and labels.</summary>
    public Style FrameStyle { get => _frameStyle ?? Theme.Frame; set => _frameStyle = value; }

    private Style? _frameStyle;

    /// <summary>The title.</summary>
    public Style TitleStyle { get => _titleStyle ?? Theme.PaneTitle; set => _titleStyle = value; }

    private Style? _titleStyle;

    /// <summary>The focus label and a running progress.</summary>
    public Style ActiveStyle { get => _activeStyle ?? Theme.On(Theme.Done, Theme.Frame); set => _activeStyle = value; }

    private Style? _activeStyle;

    /// <summary>A failed or failing progress.</summary>
    public Style ErrorStyle { get => _errorStyle ?? Theme.On(Theme.Error, Theme.Frame); set => _errorStyle = value; }

    private Style? _errorStyle;

    /// <summary>A progress with warnings.</summary>
    public Style WarningStyle { get => _warningStyle ?? Theme.On(Theme.Warning, Theme.Frame); set => _warningStyle = value; }

    private Style? _warningStyle;

    /// <summary>Where the program draws, relative to the pane: inside the frame. Empty when minimised.</summary>
    public Rect Interior => IsMinimised ? default
        : IsFullScreen ? new Rect(0, 0, Bounds.Height, Bounds.Width)
        : IsTitleBarOnly ? (Bounds.Height < 2 ? default : new Rect(1, 0, Bounds.Height - 1, Bounds.Width))
        : Bounds.Height < 3 || Bounds.Width < 3 ? default
        : new Rect(1, 1, Bounds.Height - 2, Bounds.Width - 2);

    /// <summary><see cref="Interior"/> in screen coordinates: the viewport to give the program.</summary>
    public Rect ScreenInterior
    {
        get
        {
            var screen = ScreenBounds;
            var interior = Interior;
            return new Rect(screen.Row + interior.Row, screen.Column + interior.Column, interior.Height, interior.Width);
        }
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        if (canvas.Height == 0 || canvas.Width == 0)
        {
            return;
        }

        if (IsMinimised)
        {
            RenderStrip(canvas);
            return;
        }

        if (IsFullScreen)
        {
            canvas.Reserve(Interior);
            return;
        }

        var w = canvas.Width;
        var h = canvas.Height;
        if (IsTitleBarOnly)
        {
            RenderTitleBar(canvas, w);
            if (!Interior.IsEmpty)
            {
                canvas.Reserve(Interior);
            }

            return;
        }
        canvas.Fill(new Rect(0, 0, 1, w), '─', FrameStyle);
        canvas.Fill(new Rect(h - 1, 0, 1, w), '─', FrameStyle);
        canvas.Fill(new Rect(1, 0, h - 2, 1), '│', FrameStyle);
        canvas.Fill(new Rect(1, w - 1, h - 2, 1), '│', FrameStyle);
        canvas.Write(0, 0, "┌", FrameStyle);
        canvas.Write(0, w - 1, "┐", FrameStyle);
        canvas.Write(h - 1, 0, "└", FrameStyle);
        canvas.Write(h - 1, w - 1, "┘", FrameStyle);

        // ┤ label ├ pieces on the top border: the state on the right, the title in what is left.
        var right = 1 + RightLabels(out var labels);
        var column = w - 1 - right;
        canvas.Write(0, column, "┤", FrameStyle);
        column++;
        foreach (var label in labels)
        {
            column = DrawLabel(canvas, column, label);
        }

        canvas.Write(0, column, "├", FrameStyle);
        var room = w - 1 - right - 2 - 4;
        if (room > 0 && Title.Length > 0)
        {
            var title = TextCells.Truncate(" " + Title + " ", room);
            var end = canvas.Write(0, 2, "┤", FrameStyle);
            end = canvas.Write(0, end, title, TitleStyle);
            canvas.Write(0, end, "├", FrameStyle);
        }

        if (!Interior.IsEmpty)
        {
            canvas.Reserve(Interior);
        }
    }

    private void RenderTitleBar(Canvas canvas, int w)
    {
        canvas.Fill(new Rect(0, 0, 1, w), '─', FrameStyle);
        var right = 1 + RightLabels(out var labels);
        var column = Math.Max(0, w - right);
        canvas.Write(0, column, "┤", FrameStyle);
        column++;
        foreach (var label in labels)
        {
            column = DrawLabel(canvas, column, label);
        }

        var room = w - right - 6;
        if (room > 0 && Title.Length > 0)
        {
            var end = canvas.Write(0, 1, "┤", FrameStyle);
            end = canvas.Write(0, end, TextCells.Truncate(" " + Title + " ", room), TitleStyle);
            canvas.Write(0, end, "├", FrameStyle);
        }
    }

    private void RenderStrip(Canvas canvas)
    {
        canvas.Fill(new Rect(0, 0, 1, canvas.Width), ' ', FrameStyle);
        var column = canvas.Write(0, 0, "▸ ", FrameStyle);
        column = canvas.Write(0, column, Title, TitleStyle);
        column = canvas.Write(0, column, " · running", FrameStyle);
        if (Progress != ProgressState.Hidden)
        {
            column = canvas.Write(0, column, " · ", FrameStyle);
            column = DrawLabel(canvas, column, (ProgressText(), ProgressStyle(), ShowsBar));
        }

        canvas.Write(0, column, $" · {PrefixLabel} m to restore", FrameStyle);
    }

    // The right-hand labels and their total width.
    private int RightLabels(out List<(string Text, Style Style, bool IsBar)> labels)
    {
        labels = [(IsFocused ? " focused " : $" {PrefixLabel} to focus ", IsFocused ? ActiveStyle : FrameStyle, false)];
        if (Progress != ProgressState.Hidden)
        {
            labels.Add((ProgressText() + " ", ProgressStyle(), ShowsBar));
        }

        return labels.Sum(l => TextCells.Width(l.Text)) + 1;
    }

    // The progress label's text: "⠿ working" without a percent; with one, the
    // room a ProgressBar takes, which DrawLabel draws there.
    private string ProgressText() => Progress == ProgressState.Indeterminate ? "⠿ working" : new string(' ', ProgressBar.Width);

    private bool ShowsBar => Progress is not (ProgressState.Indeterminate or ProgressState.Hidden);

    // A label at `column`: the progress one as a ProgressBar, any other as its text; returns the column after it.
    private int DrawLabel(Canvas canvas, int column, (string Text, Style Style, bool IsBar) label)
    {
        if (!label.IsBar)
        {
            return canvas.Write(0, column, label.Text, label.Style);
        }

        var end = ProgressBar.Draw(canvas, 0, column, ProgressPercent, label.Style);
        return canvas.Write(0, end, label.Text[ProgressBar.Width..], label.Style);
    }

    private Style ProgressStyle() => Progress switch
    {
        ProgressState.Error => ErrorStyle,
        ProgressState.Warning => WarningStyle,
        _ => ActiveStyle,
    };
}

/// <summary>What the pane's prefix key can be followed by.</summary>
public enum PaneCommand
{
    /// <summary>Focus leaves the pane; the program keeps running.</summary>
    Leave,

    /// <summary>Collapse to a one-line strip, or restore.</summary>
    Minimise,

    /// <summary>Take the whole UI area, or restore.</summary>
    Maximise,

    /// <summary>The whole terminal, without a frame, or restore.</summary>
    FullScreen,

    /// <summary>End the program.</summary>
    Kill,

    /// <summary>Send the prefix key itself to the program.</summary>
    SendPrefix,
}

/// <summary>A key or mouse event for the program in a pane (mouse in screen coordinates).</summary>
public sealed class PaneInputEventArgs(InputEvent input) : EventArgs
{
    /// <summary>The key or mouse event.</summary>
    public InputEvent Input { get; } = input;
}

/// <summary>A prefix command chosen in a pane.</summary>
public sealed class PaneCommandEventArgs(PaneCommand command) : EventArgs
{
    /// <summary>The command.</summary>
    public PaneCommand Command { get; } = command;
}

/// <summary>
/// The pane's Controller: while the pane has focus, every key and mouse
/// event goes to the program (<see cref="ProgramInput"/>), except the
/// prefix key (default F12, which neither vim nor Claude Code binds), which
/// takes the next key as a pane command from <see cref="Keymap"/>.
/// </summary>
public sealed class TerminalPaneController
{
    private bool _prefixPending;

    /// <summary>Controls <paramref name="pane"/>.</summary>
    public TerminalPaneController(TerminalPane pane)
    {
        Pane = pane ?? throw new ArgumentNullException(nameof(pane));
        pane.KeyPressed += OnKey;
        pane.Mouse += OnMouse;
        pane.Wheel += OnWheel;
    }

    /// <summary>The pane.</summary>
    public TerminalPane Pane { get; }

    /// <summary>The key that starts a pane command.</summary>
    public KeyInput Prefix { get; set; } = new(KeyCode.F12);

    /// <summary>The key after the prefix → the command; data, so rebindable.</summary>
    public Dictionary<KeyInput, PaneCommand> Keymap { get; } = new()
    {
        [new KeyInput(KeyCode.Escape)] = PaneCommand.Leave,
        [new KeyInput(KeyCode.Tab)] = PaneCommand.Leave,
        [new KeyInput(KeyCode.Character, 'm')] = PaneCommand.Minimise,
        [new KeyInput(KeyCode.Character, 'z')] = PaneCommand.Maximise,
        [new KeyInput(KeyCode.Character, 'f')] = PaneCommand.FullScreen,
        [new KeyInput(KeyCode.Character, 'k')] = PaneCommand.Kill,
        [new KeyInput(KeyCode.F12)] = PaneCommand.SendPrefix,
    };

    /// <summary>Whether the prefix was pressed and the next key is a command.</summary>
    public bool IsPrefixPending => _prefixPending;

    /// <summary>A key or mouse event for the program.</summary>
    public event EventHandler<PaneInputEventArgs>? ProgramInput;

    /// <summary>A pane command. <see cref="PaneCommand.SendPrefix"/> has already sent the prefix key.</summary>
    public event EventHandler<PaneCommandEventArgs>? Command;

    /// <summary>The prefix was pressed, or the command after it chosen (to show a hint).</summary>
    public event EventHandler? PrefixChanged;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true; // everything is the program's or ours: nothing becomes navigation
        if (_prefixPending)
        {
            _prefixPending = false;
            PrefixChanged?.Invoke(this, EventArgs.Empty);
            if (Keymap.TryGetValue(e.Key, out var command))
            {
                if (command == PaneCommand.SendPrefix)
                {
                    ProgramInput?.Invoke(this, new PaneInputEventArgs(Prefix));
                }

                Command?.Invoke(this, new PaneCommandEventArgs(command));
            }

            return;
        }

        if (e.Key == Prefix)
        {
            _prefixPending = true;
            PrefixChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (Pane.IsMinimised)
        {
            return;
        }

        ProgramInput?.Invoke(this, new PaneInputEventArgs(e.Key));
    }

    private void OnMouse(object? sender, MouseEventArgs e)
    {
        if (!Pane.IsMinimised && Pane.ScreenInterior.Contains(e.Row, e.Column))
        {
            ProgramInput?.Invoke(this, new PaneInputEventArgs(e.Input));
            e.Handled = true;
        }
    }

    private void OnWheel(object? sender, WheelEventArgs e)
    {
        if (!Pane.IsMinimised && Pane.ScreenInterior.Contains(e.Row, e.Column))
        {
            var action = e.Delta > 0 ? MouseAction.WheelUp : MouseAction.WheelDown;
            for (var i = 0; i < Math.Abs(e.Delta); i++)
            {
                ProgramInput?.Invoke(this, new PaneInputEventArgs(new MouseInput(action, MouseButton.None, e.Row, e.Column, e.Modifiers)));
            }

            e.Handled = true;
        }
    }
}
