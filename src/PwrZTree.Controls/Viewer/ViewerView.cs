using System.Globalization;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>The viewer's colours, by role (ZTW's viewer, and its hit colours VHITC / VHITO).</summary>
public sealed record ViewerColors
{
    /// <summary>The content.</summary>
    public Style Text { get; init; } = Style.Colors(Color.White, Color.Black);

    /// <summary>The offset column (Hex, Dump).</summary>
    public Style Offset { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>The current search hit (ZTW VHITC: bright white on cyan).</summary>
    public Style Hit { get; init; } = Style.Colors(Color.BrightWhite, Color.Cyan);

    /// <summary>Other matches on the page (ZTW VHITO: black on white).</summary>
    public Style OtherHit { get; init; } = Style.Colors(Color.Black, Color.White);

    /// <summary>The status and menu lines' words.</summary>
    public Style Status { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Values and keys on those lines.</summary>
    public Style Value { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>A failure.</summary>
    public Style Error { get; init; } = Style.Colors(Color.BrightRed, Color.Black);

    /// <summary>The prompt's cursor cell.</summary>
    public Style Cursor { get; init; } = Style.Colors(Color.Black, Color.BrightYellow);

    /// <summary>Source code's colours, by role (on the text's background).</summary>
    public Func<SyntaxRole, Style> Syntax { get; init; } = Theme.Ansi.Syntax;

    /// <summary>The dark scheme.</summary>
    public static ViewerColors Default { get; } = new();

    /// <summary>A theme's viewer.</summary>
    public static ViewerColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Text = theme.Text,
            Offset = Theme.On(theme.Frame, theme.Text),
            Hit = theme.Hit,
            OtherHit = theme.OtherHit,
            Status = theme.Frame,
            Value = theme.Value,
            Error = Theme.On(theme.Error, theme.Frame),
            Cursor = theme.Cursor,
            Syntax = theme.Syntax,
        };
    }
}

/// <summary>
/// The viewer's View (MVC): a <see cref="ViewerModel"/>'s page in its mode,
/// the matches of the last search marked, then a status line (line or
/// offset, how far, encoding, mode, what a long scan is doing) and ZTW's
/// command line; a prompt (<see cref="Editor"/>) takes the status line.
/// </summary>
/// <remarks>The view sizes the model's page to itself as it draws.</remarks>
public sealed class ViewerView : Element
{
    private static readonly string[] CommonCommands =
    [
        "&Alpha", "&Dump", "&Hex", "&Wrap", "&Line numbers", "&Charset", "&Tab", "&Find", "&Back", "{/\\} Search", "{+-} Next", "&Goto", "{F3} Reload", "&Quit",
    ];

    /// <summary>The command line at the bottom (with <c>Structured</c>, the tree or grid, when the host can switch, <see cref="CanSwitch"/>).</summary>
    public CommandLine Commands => new("VIEW", ViewerCommands.With(this, Model.Colorizer is null ? Own : [.. Own[..^1], "Colo&urs", Own[^1]]));

    // The view's own commands, Quit last.
    private string[] Own => CanSwitch ? [IsRecords ? "&Raw" : "St&ructured", .. CommonCommands] : CommonCommands;

    /// <summary>The host has another view of the same item (records and raw text): <c>R</c> switches.</summary>
    public bool CanSwitch { get; set; }

    /// <summary>This view shows the item's records (as PowerShell formats them), not its raw content.</summary>
    public bool IsRecords { get; set; }

    /// <summary>A view of <paramref name="model"/>.</summary>
    public ViewerView(ViewerModel model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        IsFocusable = true;
    }

    /// <summary>The model drawn.</summary>
    public ViewerModel Model { get; }

    /// <summary>The ring of what is still going on: reading, counting lines, a long scan.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>The prompt open on the status line, or null.</summary>
    public LineEditor? Editor { get; set; }

    /// <summary>Colours by role.</summary>
    public ViewerColors Colors { get => _colors ?? ViewerColors.From(Theme); set => _colors = value; }

    private ViewerColors? _colors;

    /// <summary>Rows of content (the rest is the status and command lines).</summary>
    public int ContentRows => Math.Max(1, Bounds.Height - (Bounds.Height >= 4 ? 2 : 1));

    /// <summary>
    /// Text shows each line's number in a gutter on the left (<c>L</c> toggles
    /// it; user, 2026-10-28). Hex and Dump show offsets instead.
    /// </summary>
    public bool LineNumbers
    {
        get => _lineNumbers;
        set
        {
            if (value != _lineNumbers)
            {
                _lineNumbers = value;
                LineNumbersChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private bool _lineNumbers;

    /// <summary>Line numbers were turned on or off (a host keeps the choice for the next file).</summary>
    public event EventHandler? LineNumbersChanged;

    /// <summary>
    /// Text is coloured as source code by <see cref="ViewerModel.Colorizer"/>
    /// when it has one (<c>U</c> toggles it; user, 2026-10-29).
    /// </summary>
    public bool SyntaxColors
    {
        get => _syntaxColors;
        set
        {
            if (value != _syntaxColors)
            {
                _syntaxColors = value;
                SyntaxColorsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private bool _syntaxColors = true;
    private LineColoring? _coloring;

    /// <summary>Source colours were turned on or off (a host keeps the choice for the next file).</summary>
    public event EventHandler? SyntaxColorsChanged;

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Colors.Text);
        var rows = Math.Max(1, canvas.Height - (canvas.Height >= 4 ? 2 : 1));
        var text = Model.Mode is not (ViewMode.Hex or ViewMode.Dump);
        var gutter = text && LineNumbers ? GutterWidth(rows, canvas.Width) : 0;
        var content = gutter == 0 ? canvas : canvas.Sub(new Rect(0, gutter, canvas.Height, canvas.Width - gutter));
        _ = Model.ResizeAsync(rows, content.Width); // nothing when it has not changed
        var page = Model.Page;
        var number = Model.TopLine;
        var spans = text ? SpansOf(page, Math.Min(rows, page.Count)) : null;
        for (var i = 0; i < Math.Min(rows, page.Count); i++)
        {
            if (!text)
            {
                DrawBytes(canvas, i, page[i]);
                continue;
            }

            var first = page[i].Position.Row == 0; // a wrapped line's first row
            if (i > 0 && first)
            {
                number++;
            }

            if (gutter > 0 && first && number is { } line)
            {
                var shown = line.ToString(CultureInfo.InvariantCulture); // digits alone: no separators in a gutter
                canvas.Write(i, gutter - 1 - shown.Length, shown, Colors.Offset);
            }

            DrawText(content, i, page[i], spans?[i] ?? []);
        }

        if (page.Count == 0 && Model.Length == 0 && !Model.IsBusy)
        {
            if (BusyRing.IsRunning(Model.Reading))
            {
                Ring.Style = Colors.Status;
                Ring.DrawAt(canvas, 0, 0, Model.Reading, "Reading…");
            }
            else
            {
                canvas.Write(0, 0, "(empty)", Colors.Status);
            }
        }

        if (canvas.Height < 2)
        {
            return;
        }

        var status = rows;
        if (Editor is { } editor)
        {
            editor.Render(canvas, status, Colors.Status, Colors.Value, Colors.Cursor);
        }
        else
        {
            DrawStatus(canvas, status);
        }

        if (canvas.Height >= 4)
        {
            DrawCommands(canvas, status + 1);
        }
    }

    // The gutter: room for the page's largest line number and a space (blank
    // while the numbers are still being counted), never most of the width.
    private int GutterWidth(int rows, int width)
    {
        const int least = 4, space = 1;
        var last = (Model.TopLine ?? 1) + rows;
        var digits = last.ToString(CultureInfo.InvariantCulture).Length;
        return Math.Min(Math.Max(least, digits + space), width / 2);
    }

    // The page's source colours, when the model has a colorizer and they are on.
    private IReadOnlyList<IReadOnlyList<SyntaxSpan>>? SpansOf(IReadOnlyList<ViewRow> page, int rows)
    {
        if (!SyntaxColors || Model.Colorizer is not { } colorizer)
        {
            return null;
        }

        if (_coloring?.Colorizer != colorizer)
        {
            _coloring = new LineColoring(colorizer);
        }

        return _coloring.For(page.Take(rows).ToList());
    }

    private void DrawText(Canvas canvas, int row, ViewRow line, IReadOnlyList<SyntaxSpan> spans)
    {
        var layout = line.Layout!;
        int from, count;
        if (Model.Mode == ViewMode.Wrap)
        {
            var starts = layout.WrapStarts(canvas.Width);
            var k = Math.Min(line.Position.Row, starts.Count - 1);
            from = starts[k];
            count = (k + 1 < starts.Count ? starts[k + 1] : layout.Cells) - from;
        }
        else
        {
            from = Model.Left;
            count = canvas.Width;
        }

        var end = canvas.Write(row, 0, layout.Slice(from, count), Colors.Text);
        if (line.Cut && layout.Cells <= from + count && end < canvas.Width)
        {
            canvas.Write(row, end, "…", Colors.Status); // the rest of a line too long to show
        }

        // Source colours over the text, then the search's matches over them.
        foreach (var span in spans)
        {
            var a = Math.Max(layout.CellOf(span.Start), from);
            var b = Math.Min(layout.CellOf(span.Start + span.Length), from + count);
            if (a < b)
            {
                canvas.Write(row, a - from, layout.Slice(a, b - a), Colors.Syntax(span.Role));
            }
        }

        foreach (var (start, stop, current) in Matches(line))
        {
            var a = Math.Max(start, from);
            var b = Math.Min(stop, from + count);
            if (a < b)
            {
                canvas.Write(row, a - from, layout.Slice(a, b - a), current ? Colors.Hit : Colors.OtherHit);
            }
        }
    }

    // The search text's matches on a text row, in cells; the current hit flagged.
    private IEnumerable<(int Start, int Stop, bool Current)> Matches(ViewRow line)
    {
        if (Model.SearchText is not { Length: > 0 } text || line.Layout is not { } layout)
        {
            yield break;
        }

        var hitChar = -1;
        if (Model.Hit is { } hit && hit.Offset >= line.TextOffset && hit.Offset < line.Position.Offset + line.Bytes.Length)
        {
            var before = line.Bytes.Span[(int)(line.TextOffset - line.Position.Offset)..(int)(hit.Offset - line.Position.Offset)];
            hitChar = Model.TextEncoding.GetCharCount(before);
        }

        var comparison = Model.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var i = line.Text.IndexOf(text, comparison); i >= 0; i = line.Text.IndexOf(text, i + text.Length, comparison))
        {
            yield return (layout.CellOf(i), layout.CellOf(i + text.Length), i == hitChar);
        }
    }

    private void DrawBytes(Canvas canvas, int row, ViewRow line)
    {
        var digits = Model.OffsetDigits;
        var perRow = Model.BytesPerRow;
        var offset = line.Position.Offset;
        canvas.Write(row, 0, offset.ToString("X" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), Colors.Offset);
        var bytes = line.Bytes.Span;
        var hexAt = digits + 2;
        var charsAt = Model.Mode == ViewMode.Hex ? hexAt + (perRow * 3) + 1 : hexAt;
        for (var i = 0; i < bytes.Length; i++)
        {
            var style = Model.Hit is { } hit && offset + i >= hit.Offset && offset + i < hit.Offset + hit.Length ? Colors.Hit : Colors.Text;
            if (Model.Mode == ViewMode.Hex)
            {
                canvas.Write(row, hexAt + (i * 3) + (i >= perRow / 2 ? 1 : 0), bytes[i].ToString("X2", CultureInfo.InvariantCulture), style);
            }

            canvas.Write(row, charsAt + i, bytes[i] is >= 0x20 and < 0x7F ? ((char)bytes[i]).ToString() : LaidOutLine.ControlMark, style);
        }
    }

    private void DrawStatus(Canvas canvas, int row)
    {
        var m = Model;
        var place = m.Mode is ViewMode.Hex or ViewMode.Dump
            ? $"Offset {m.Top.Offset:X}"
            : m.TopLine is { } line ? FormattableString.Invariant($"Line {line}") // digits alone, as in the gutter
            : m.CountPercent is { } counted ? $"Line … (counting, {counted}%)"
            : "Line …";
        var percent = m.Length == 0 ? 100 : m.PageEnd * 100 / m.Length;
        var encoding = m.Encoding switch
        {
            ViewEncoding.Utf16LE => "UTF-16LE",
            ViewEncoding.Utf16BE => "UTF-16BE",
            ViewEncoding.Latin1 => "Latin-1",
            _ => "UTF-8",
        };
        var column = canvas.Write(row, 0, place, Colors.Value);
        if (BusyRing.IsRunning(m.Counting) && m.TopLine is null && m.Mode is not (ViewMode.Hex or ViewMode.Dump))
        {
            Ring.Style = Colors.Value;
            column = Ring.DrawAt(canvas, row, column + 1, m.Counting); // still counting the lines
        }

        column = canvas.Write(row, column, $"  {percent}%  of {m.Length:N0} bytes  ", Colors.Status);
        column = canvas.Write(row, column, encoding, Colors.Value);
        column = canvas.Write(row, column, "  ", Colors.Status);
        column = canvas.Write(row, column, m.Mode.ToString(), Colors.Value);
        if (m.Mode is ViewMode.Alpha or ViewMode.Wrap && SyntaxColors && m.Colorizer is { } colorizer)
        {
            column = canvas.Write(row, column, "  " + colorizer.Language, Colors.Value);
        }
        if (m.Mode is ViewMode.Alpha or ViewMode.Wrap)
        {
            column = canvas.Write(row, column, $"  Tab {m.TabWidth}", Colors.Status);
        }

        if (m.CaseSensitive)
        {
            column = canvas.Write(row, column, "  Case", Colors.Status);
        }

        if (m.Notice is { } notice)
        {
            column = canvas.Write(row, column, "  " + notice, Colors.Value);
        }

        if (m.SourceStatus is { } growing)
        {
            column = canvas.Write(row, column, "  " + growing, Colors.Value);
        }

        var (said, style) = m.Activity is { } activity ? ($"{activity}…  (Esc stops)", Colors.Value)
            : m.Message is { } message ? (message.ReplaceLineEndings(" "), m.Failed ? Colors.Error : Colors.Value)
            : (null, Colors.Status);
        if (said is not null)
        {
            // A scan shows its percent before what it says, as a bar of a fixed
            // width; without a percent, a turning ring.
            var scanning = m.Activity is not null && BusyRing.IsRunning(m.Work);
            var lead = !scanning ? 0 : m.ActivityPercent is not null ? ProgressBar.Width + 1 : 2;
            var room = canvas.Width - column - 2 - lead;
            var shown = TextCells.Truncate(said, Math.Max(0, room));
            var at = canvas.Width - TextCells.Width(shown);
            canvas.Write(row, at, shown, style);
            if (lead > 0 && at - lead >= column)
            {
                if (m.ActivityPercent is { } scanned)
                {
                    ProgressBar.Draw(canvas, row, at - lead, scanned, style);
                }
                else
                {
                    Ring.Style = style;
                    Ring.DrawAt(canvas, row, at - lead, m.Work);
                }
            }
        }
    }

    private void DrawCommands(Canvas canvas, int row) => DrawCommands(canvas, row, Commands, Colors);

    /// <summary>A viewer's command line: the title, then each command with its key in the value colour.</summary>
    internal static void DrawCommands(Canvas canvas, int row, CommandLine commands, ViewerColors colors)
    {
        var column = canvas.Write(row, 0, commands.Title, colors.Status);
        column = Math.Max(CommandMenu.TitleWidth, column + 1);
        foreach (var command in commands.Commands)
        {
            foreach (var (text, isKey) in CommandMenu.Parse(command))
            {
                column = canvas.Write(row, column, text, isKey ? colors.Value : colors.Status);
            }

            column += 2;
        }
    }
}

/// <summary>What a viewer key does (the keymap is data: any key can be rebound).</summary>
public enum ViewerCommand
{
#pragma warning disable CS1591 // The names are the documentation (spec §3.8).
    Alpha, Wrap, Hex, Dump, Charset, TabWidth, CaseSensitivity, LineNumbers, Colors,
    GoTo, SearchFromStart, SearchFromEnd, SearchDown, SearchUp, NextHit, PreviousHit, RepeatSearch,
    PageDown, PageUp, Start, End, WideLeft, WideRight, FarLeft, FarRight, Reload, Quit, Switch,
#pragma warning restore CS1591
}

/// <summary>
/// The viewer's Controller (MVC): ZTW's viewer keys (spec §3.8.4, §3.8.5)
/// through <see cref="Keymap"/>, arrows and the wheel scroll, and the
/// prompts for searching and going to a line. Esc stops a long scan, else
/// closes (<see cref="Closed"/>).
/// </summary>
public sealed class ViewerController
{
    private Func<string, Task>? _accept;

    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public ViewerController(ViewerView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        view.KeyPressed += OnKey;
        view.Navigate += OnNavigate;
        view.Wheel += (_, e) =>
        {
            _ = e.Delta > 0 ? Model.UpAsync(3) : Model.DownAsync(3);
            e.Handled = true;
        };
    }

    /// <summary>The view controlled.</summary>
    public ViewerView View { get; }

    /// <summary>Earlier search and go-to lines, newest first (PowerShell's history; rule 5).</summary>
    public Func<IReadOnlyList<string>>? History { get; set; }

    /// <summary>Records an accepted prompt line in that history.</summary>
    public Action<string>? Remember { get; set; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>R</c> when the view can switch (<see cref="ViewerView.CanSwitch"/>): records and raw text.</summary>
    public event EventHandler? SwitchRequested;

    /// <summary>Key → command; data, so any key can be rebound.</summary>
    public Dictionary<KeyInput, ViewerCommand> Keymap { get; } = new()
    {
        [new KeyInput(KeyCode.PageDown)] = ViewerCommand.PageDown,
        [new KeyInput(KeyCode.PageUp)] = ViewerCommand.PageUp,
        [new KeyInput(KeyCode.Home)] = ViewerCommand.Start,
        [new KeyInput(KeyCode.End)] = ViewerCommand.End,
        [new KeyInput(KeyCode.Left, '\0', KeyModifiers.Control)] = ViewerCommand.WideLeft,
        [new KeyInput(KeyCode.Right, '\0', KeyModifiers.Control)] = ViewerCommand.WideRight,
        [new KeyInput(KeyCode.Home, '\0', KeyModifiers.Control)] = ViewerCommand.FarLeft,
        [new KeyInput(KeyCode.End, '\0', KeyModifiers.Control)] = ViewerCommand.FarRight,
        [new KeyInput(KeyCode.F2)] = ViewerCommand.CaseSensitivity,
        [new KeyInput(KeyCode.F3)] = ViewerCommand.Reload,
        [new KeyInput(KeyCode.Character, 'a')] = ViewerCommand.Alpha,
        [new KeyInput(KeyCode.Character, 'w')] = ViewerCommand.Wrap,
        [new KeyInput(KeyCode.Character, 'h')] = ViewerCommand.Hex,
        [new KeyInput(KeyCode.Character, 'd')] = ViewerCommand.Dump,
        [new KeyInput(KeyCode.Character, 'c')] = ViewerCommand.Charset,
        [new KeyInput(KeyCode.Character, 'l')] = ViewerCommand.LineNumbers,
        [new KeyInput(KeyCode.Character, 'u')] = ViewerCommand.Colors,
        [new KeyInput(KeyCode.Character, 't')] = ViewerCommand.TabWidth,
        [new KeyInput(KeyCode.Character, 'g')] = ViewerCommand.GoTo,
        [new KeyInput(KeyCode.Character, 'o')] = ViewerCommand.GoTo,
        [new KeyInput(KeyCode.Character, 'f')] = ViewerCommand.SearchFromStart,
        [new KeyInput(KeyCode.Character, 'b')] = ViewerCommand.SearchFromEnd,
        [new KeyInput(KeyCode.Character, '/')] = ViewerCommand.SearchDown,
        [new KeyInput(KeyCode.Character, 's')] = ViewerCommand.SearchDown,
        [new KeyInput(KeyCode.Character, '\\')] = ViewerCommand.SearchUp,
        [new KeyInput(KeyCode.Character, '+')] = ViewerCommand.NextHit,
        [new KeyInput(KeyCode.Character, 'n')] = ViewerCommand.NextHit,
        [new KeyInput(KeyCode.Character, '-')] = ViewerCommand.PreviousHit,
        [new KeyInput(KeyCode.Character, 'N')] = ViewerCommand.PreviousHit,
        [new KeyInput(KeyCode.Character, ' ')] = ViewerCommand.RepeatSearch,
        [new KeyInput(KeyCode.Character, 'r')] = ViewerCommand.Switch,
        [new KeyInput(KeyCode.Character, 'q')] = ViewerCommand.Quit,
        [new KeyInput(KeyCode.Character, 'Q')] = ViewerCommand.Quit,
    };

    private ViewerModel Model => View.Model;

    /// <summary>Runs <paramref name="command"/>.</summary>
    public void Execute(ViewerCommand command)
    {
        var m = Model;
        _ = command switch
        {
            ViewerCommand.Alpha => m.SetModeAsync(ViewMode.Alpha),
            ViewerCommand.Wrap => m.SetModeAsync(ViewMode.Wrap),
            ViewerCommand.Hex => m.SetModeAsync(ViewMode.Hex),
            ViewerCommand.Dump => m.SetModeAsync(ViewMode.Dump),
            ViewerCommand.Charset => m.CycleEncodingAsync(),
            ViewerCommand.TabWidth => m.CycleTabWidthAsync(),
            ViewerCommand.PageDown => m.PageDownAsync(),
            ViewerCommand.PageUp => m.PageUpAsync(),
            ViewerCommand.Start => m.HomeAsync(),
            ViewerCommand.End => m.EndAsync(),
            ViewerCommand.Reload => m.ReloadAsync(),
            ViewerCommand.NextHit => m.ContinueSearchAsync(forward: true),
            ViewerCommand.PreviousHit => m.ContinueSearchAsync(forward: false),
            ViewerCommand.RepeatSearch => m.SearchText is null ? m.PageDownAsync() : m.ContinueSearchAsync(),
            ViewerCommand.GoTo => Ask(m.Mode is ViewMode.Hex or ViewMode.Dump ? "Go to offset (hex, or n%):" : "Go to line (0x… offset, n%):", "", m.GoToAsync),
            ViewerCommand.SearchFromStart => Ask("Search for (from the start):", m.SearchText, t => m.SearchAsync(t, forward: true, SearchStart.Edge)),
            ViewerCommand.SearchFromEnd => Ask("Search back for (from the end):", m.SearchText, t => m.SearchAsync(t, forward: false, SearchStart.Edge)),
            ViewerCommand.SearchDown => Ask("Search for:", m.SearchText, t => m.SearchAsync(t, forward: true, SearchStart.Page)),
            ViewerCommand.SearchUp => Ask("Search back for:", m.SearchText, t => m.SearchAsync(t, forward: false, SearchStart.Page)),
            _ => Immediate(command),
        };
    }

    private Task Immediate(ViewerCommand command)
    {
        switch (command)
        {
            case ViewerCommand.LineNumbers:
                View.LineNumbers = !View.LineNumbers;
                break;
            case ViewerCommand.Colors:
                View.SyntaxColors = !View.SyntaxColors;
                break;
            case ViewerCommand.WideLeft:
                Model.ScrollSideways(-20);
                break;
            case ViewerCommand.WideRight:
                Model.ScrollSideways(20);
                break;
            case ViewerCommand.FarLeft:
                Model.ScrollSidewaysTo(end: false);
                break;
            case ViewerCommand.FarRight:
                Model.ScrollSidewaysTo(end: true);
                break;
            case ViewerCommand.CaseSensitivity:
                Model.CaseSensitive = !Model.CaseSensitive;
                break;
            case ViewerCommand.Quit:
                Closed?.Invoke(this, EventArgs.Empty);
                break;
            case ViewerCommand.Switch when View.CanSwitch:
                SwitchRequested?.Invoke(this, EventArgs.Empty);
                break;
        }

        return Task.CompletedTask;
    }

    private Task Ask(string label, string? text, Func<string, Task> accept)
    {
        View.Editor = new LineEditor(label, text ?? "") { History = History?.Invoke() ?? [] };
        _accept = accept;
        return Task.CompletedTask;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (View.Editor is { } editor)
        {
            // The prompt has every key.
            if (e.Key.Key == KeyCode.Enter)
            {
                View.Editor = null;
                if (editor.Text.Length > 0 && _accept is { } accept)
                {
                    Remember?.Invoke(editor.Text);
                    _ = accept(editor.Text);
                }
            }
            else if (e.Key.Key == KeyCode.Escape)
            {
                View.Editor = null;
            }
            else
            {
                editor.Handle(e.Key);
            }

            e.Handled = true;
            return;
        }

        if (Keymap.TryGetValue(e.Key, out var command))
        {
            Execute(command);
            e.Handled = true;
        }
        else if (e.Key is { Key: KeyCode.Character, Character: >= '0' and <= '9', Modifiers: KeyModifiers.None })
        {
            Ask("Go to line (0x… offset, n%):", e.Key.Character.ToString(), Model.GoToAsync); // ZTW: digits go to a line
            e.Handled = true;
        }
        else if (e.Key is { Key: KeyCode.Character, Modifiers: KeyModifiers.None or KeyModifiers.Shift } && char.IsUpper(e.Key.Character)
            && Keymap.TryGetValue(new KeyInput(KeyCode.Character, char.ToLowerInvariant(e.Key.Character)), out var lower))
        {
            Execute(lower); // ZTW's letters work in either case
            e.Handled = true;
        }
    }

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        switch (e.Action)
        {
            case NavigationAction.Up:
                _ = Model.UpAsync();
                break;
            case NavigationAction.Down:
                _ = Model.DownAsync();
                break;
            case NavigationAction.Left:
                Model.ScrollSideways(-2);
                break;
            case NavigationAction.Right:
                Model.ScrollSideways(2);
                break;
            case NavigationAction.Back when Model.IsBusy:
                Model.Stop();
                break;
            case NavigationAction.Back:
                Closed?.Invoke(this, EventArgs.Empty);
                break;
            default:
                return; // Tab, Shift+Tab and Enter move on as usual
        }

        e.Handled = true;
    }
}
