using System.Globalization;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>A document's colours, by role (<see cref="DocumentRole"/>).</summary>
public sealed record DocumentColors
{
    /// <summary>Running text.</summary>
    public Style Text { get; init; } = Style.Colors(Color.White, Color.Black);

    /// <summary>Headings.</summary>
    public Style Heading { get; init; } = new() { Foreground = Color.BrightYellow, Background = Color.Black, Bold = true };

    /// <summary>Code in running text.</summary>
    public Style Code { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>Links (underlined).</summary>
    public Style Link { get; init; } = new() { Foreground = Color.BrightCyan, Background = Color.Black, Underline = true };

    /// <summary>Bullets, numbers, bars, rules, a table's lines.</summary>
    public Style Marker { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>A quote's text.</summary>
    public Style Quote { get; init; } = new() { Foreground = Color.BrightBlack, Background = Color.Black, Italic = true };

    /// <summary>The current search hit, the link chosen with Tab.</summary>
    public Style Hit { get; init; } = Style.Colors(Color.BrightWhite, Color.Cyan);

    /// <summary>Other matches in view.</summary>
    public Style OtherHit { get; init; } = Style.Colors(Color.Black, Color.White);

    /// <summary>Code blocks' colours, by role (on the text's background).</summary>
    public Func<SyntaxRole, Style> Syntax { get; init; } = Theme.Ansi.Syntax;

    /// <summary>The dark scheme.</summary>
    public static DocumentColors Default { get; } = new();

    /// <summary>A theme's documents: headings and code as its source colours, links as its containers.</summary>
    public static DocumentColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Text = theme.Text,
            Heading = theme.Syntax(SyntaxRole.Heading),
            Code = Theme.On(theme.Value, theme.Text),
            Link = Theme.On(theme.Container, theme.Text) with { Underline = true },
            Marker = Theme.On(theme.Frame, theme.Text),
            Quote = theme.Syntax(SyntaxRole.Comment),
            Hit = theme.Hit,
            OtherHit = theme.OtherHit,
            Syntax = theme.Syntax,
        };
    }

    /// <summary>A run's style: its role's, its source colour in a code block, its emphasis on top.</summary>
    public Style For(DocumentRun run)
    {
        var style = run.Role switch
        {
            DocumentRole.Heading or DocumentRole.TableHeader => Heading,
            DocumentRole.Code => Code,
            DocumentRole.CodeBlock => Syntax(run.Syntax),
            DocumentRole.Link => Link,
            DocumentRole.Marker => Marker,
            DocumentRole.Quote => Quote,
            _ => Text,
        };
        var emphasis = run.Emphasis;
        return style with
        {
            Bold = emphasis.HasFlag(DocumentEmphasis.Bold) ? true : style.Bold,
            Italic = emphasis.HasFlag(DocumentEmphasis.Italic) ? true : style.Italic,
            Strikethrough = emphasis.HasFlag(DocumentEmphasis.Strikethrough) ? true : style.Strikethrough,
            Underline = emphasis.HasFlag(DocumentEmphasis.Underline) ? true : style.Underline,
        };
    }
}

/// <summary>
/// A document's View (MVC): a Markdown file laid out to the window's width
/// (again whenever it changes), then the viewer's status line (where you
/// are, the section you are in) and its command line; a prompt
/// (<see cref="Editor"/>) takes the status line.
/// </summary>
/// <remarks>
/// Links are the terminal's (OSC 8): web addresses as they are, a path
/// relative to <see cref="BaseFolder"/> as a file link; a <c>#heading</c>
/// link goes there in the view (a click, or Tab to it and Enter). Search
/// looks through the text as shown, a row at a time.
/// </remarks>
public sealed class DocumentView : Element
{
    private const int HitRow = 3; // a hit is shown this far down the page, as the raw viewer shows one
    private DocumentLayout _layout = DocumentLayout.Empty;
    private (int Line, int Column, int Length)? _hit;
    private int _link = -1;

    /// <summary>A view of <paramref name="source"/> from its top.</summary>
    public DocumentView(IDocumentSource source)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        IsFocusable = true;
    }

    /// <summary>The document drawn.</summary>
    public IDocumentSource Source { get; }

    /// <summary>The folder relative links start from (the document's), or null: they are not links then.</summary>
    public string? BaseFolder { get; init; }

    /// <summary>The host has another view of the same item (its raw text): <c>R</c> and <c>T</c> switch.</summary>
    public bool CanSwitch { get; set; }

    /// <summary>The ring before "Reading…" while the document is read and parsed.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>The prompt open on the status line, or null.</summary>
    public LineEditor? Editor { get; set; }

    /// <summary>Colours of the document.</summary>
    public DocumentColors Colors { get => _colors ?? DocumentColors.From(Theme); set => _colors = value; }

    private DocumentColors? _colors;

    /// <summary>Colours of the status and command lines.</summary>
    public ViewerColors LineColors { get => _lineColors ?? ViewerColors.From(Theme); set => _lineColors = value; }

    private ViewerColors? _lineColors;

    /// <summary>The first row on screen.</summary>
    public int Top { get; private set; }

    /// <summary>Rows of the document on screen (the rest is the status and command lines).</summary>
    public int PageRows => RowsFor(Bounds.Height);

    /// <summary>The text searched for last, or null.</summary>
    public string? SearchText { get; private set; }

    /// <summary>Searches match case (F2 toggles).</summary>
    public bool CaseSensitive { get; set; }

    /// <summary>What the last command said (a search that found nothing, a link's target), shown on the status line until the next.</summary>
    public string? Notice { get; private set; }

    /// <summary>The document as laid out to the view's width now.</summary>
    public DocumentLayout Layout => Lay(Bounds.Width);

    /// <summary>The command line at the bottom (kept as it was while the view's own menu has the focus).</summary>
    public CommandLine Commands => HeldCommands ?? new("VIEW", ViewerCommands.With(this, CanSwitch
        ? ["&Text", "&Hex", "&Dump", "&Find", "{/\\} Search", "{+-} Next", "&Goto heading", "{Tab Enter} Links", "&Quit"]
        : ["&Find", "{/\\} Search", "{+-} Next", "&Goto heading", "{Tab Enter} Links", "&Quit"]));

    // The command line while the headings' menu is open: the host's commands
    // ask whether the viewer has the focus, and the menu has it meanwhile.
    internal CommandLine? HeldCommands { get; set; }

    /// <summary>Shows row <paramref name="line"/> at the top (clamped so the page stays full).</summary>
    public void ScrollTo(int line) => Top = Math.Clamp(line, 0, Math.Max(0, Layout.Lines.Count - PageRows));

    /// <summary>Scrolls by <paramref name="rows"/> (down when positive).</summary>
    public void ScrollBy(int rows) => ScrollTo(Top + rows);

    /// <summary>The heading the top row is under, or null above the first.</summary>
    public DocumentHeading? Section => Layout.Headings.LastOrDefault(h => h.Line <= Top);

    /// <summary>Goes to a heading: its row at the top.</summary>
    public void GoTo(DocumentHeading heading)
    {
        ArgumentNullException.ThrowIfNull(heading);
        Notice = null;
        Top = Math.Clamp(heading.Line, 0, Math.Max(0, Layout.Lines.Count - 1));
    }

    /// <summary>
    /// Searches for <paramref name="text"/>: from the start (or the end,
    /// backwards) when <paramref name="fromEdge"/>, else from the page; the
    /// hit is shown a few rows down. Says so when there is none.
    /// </summary>
    public void Search(string text, bool forward, bool fromEdge)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        SearchText = text;
        var lines = Layout.Lines.Count;
        var from = fromEdge ? (forward ? (Line: 0, Column: -1) : (Line: lines - 1, Column: int.MaxValue)) : (Line: Top, Column: -1);
        Find(from, forward);
    }

    /// <summary>The next (or previous) match of the last search after the current hit.</summary>
    public void Continue(bool forward)
    {
        if (SearchText is null)
        {
            return;
        }

        var from = _hit is { } hit ? (hit.Line, hit.Column) : (Line: Top, Column: -1);
        Find(from, forward);
    }

    /// <summary>Moves to the next (or previous) link, from the one chosen, else from the page.</summary>
    public void NextLink(bool forward)
    {
        var links = Links();
        if (links.Count == 0)
        {
            Notice = "no links";
            return;
        }

        var page = links.FindIndex(l => l.Line >= Top);
        _link = _link < 0 || _link >= links.Count
            ? (forward ? (page < 0 ? 0 : page) : (page <= 0 ? links.Count - 1 : page - 1))
            : (_link + (forward ? 1 : -1) + links.Count) % links.Count;
        var chosen = links[_link];
        if (chosen.Line < Top || chosen.Line >= Top + PageRows)
        {
            ScrollTo(chosen.Line - HitRow);
        }

        Notice = chosen.Target;
    }

    /// <summary>
    /// Follows the chosen link (Tab): a <c>#heading</c> in the document goes
    /// there; any other is the terminal's to open (OSC 8), and is said.
    /// </summary>
    public void FollowLink()
    {
        var links = Links();
        if (_link >= 0 && _link < links.Count)
        {
            Follow(links[_link].Target);
        }
    }

    /// <summary>The link drawn at a position of this view (its own coordinates), or null.</summary>
    public string? LinkAt(int row, int column)
    {
        var line = Top + row;
        if (row < 0 || row >= PageRows || line >= Layout.Lines.Count)
        {
            return null;
        }

        var x = 0;
        foreach (var run in Layout.Lines[line].Runs)
        {
            var w = TextCells.Width(run.Text);
            if (column >= x && column < x + w)
            {
                return run.Link;
            }

            x += w;
        }

        return null;
    }

    /// <summary>A <c>#heading</c> goes there; any other link is said (the terminal opens it on Ctrl+click).</summary>
    public void Follow(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.StartsWith('#'))
        {
            if (Layout.LineOf(target) is { } line)
            {
                Top = Math.Clamp(line, 0, Math.Max(0, Layout.Lines.Count - 1));
                Notice = null;
            }
            else
            {
                Notice = "no heading " + target;
            }

            return;
        }

        Notice = HyperlinkOf(target) is null ? target : target + " (Ctrl+click opens it)";
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Colors.Text);
        var layout = Lay(canvas.Width);
        var rows = RowsFor(canvas.Height);
        Top = Math.Clamp(Top, 0, Math.Max(0, layout.Lines.Count - 1));
        if (!Source.Reading.IsCompleted)
        {
            Ring.Style = LineColors.Status;
            Ring.DrawAt(canvas, 0, 0, Source.Reading, "Reading…");
        }

        var links = _link >= 0 ? Links() : [];
        for (var i = 0; i < rows && Top + i < layout.Lines.Count; i++)
        {
            DrawLine(canvas, i, Top + i, links);
        }

        if (canvas.Height < 3)
        {
            return;
        }

        DrawStatus(canvas, rows);
        if (canvas.Height >= 4)
        {
            ViewerView.DrawCommands(canvas, rows + 1, Commands, LineColors);
        }
    }

    private void DrawLine(Canvas canvas, int row, int line, List<(int Line, int Column, string Text, string Target)> links)
    {
        var x = 0;
        foreach (var run in _layout.Lines[line].Runs)
        {
            x = canvas.Write(row, x, run.Text, Colors.For(run), run.Link is { } target ? HyperlinkOf(target) : null);
        }

        // Matches of the last search in view, the current one in the hit colour; the link chosen with Tab.
        if (SearchText is { } text)
        {
            var plain = _layout.Lines[line].Text;
            for (var at = IndexOf(plain, text, 0); at >= 0; at = IndexOf(plain, text, at + text.Length))
            {
                var current = _hit is { } hit && hit.Line == line && hit.Column == at;
                Mark(canvas, row, plain, at, text.Length, current ? Colors.Hit : Colors.OtherHit);
            }
        }

        if (_link >= 0 && _link < links.Count && links[_link].Line == line)
        {
            var chosen = links[_link];
            canvas.Write(row, chosen.Column, chosen.Text, Colors.Hit);
        }
    }

    private static void Mark(Canvas canvas, int row, string plain, int at, int length, Style style) =>
        canvas.Write(row, TextCells.Width(plain[..at]), plain.Substring(at, length), style);

    private void DrawStatus(Canvas canvas, int row)
    {
        if (Editor is { } editor)
        {
            editor.Render(canvas, row, LineColors.Status, LineColors.Value, LineColors.Cursor);
            return;
        }

        var lines = _layout.Lines.Count;
        var place = lines == 0 ? string.Empty : string.Create(CultureInfo.CurrentCulture, $"Line {Top + 1:N0} of {lines:N0}");
        var column = canvas.Write(row, 0, place, LineColors.Status);
        if (Section is { } section)
        {
            column = canvas.Write(row, column, "  ", LineColors.Status);
            column = canvas.Write(row, column, TextCells.Truncate(section.Text, Math.Max(0, (canvas.Width / 2) - column)), LineColors.Value);
        }

        var said = Notice ?? Source.Status ?? string.Empty;
        if (said.Length > 0)
        {
            var shown = TextCells.Truncate(said, Math.Max(0, canvas.Width - column - 2));
            canvas.Write(row, canvas.Width - TextCells.Width(shown), shown, Source.Reading.IsFaulted && Notice is null ? LineColors.Error : LineColors.Status);
        }
    }

    private static int RowsFor(int height) => Math.Max(1, height - (height >= 4 ? 2 : height >= 3 ? 1 : 0));

    private DocumentLayout Lay(int width)
    {
        var layout = width > 0 ? Source.Lay(width) : DocumentLayout.Empty;
        if (!ReferenceEquals(layout, _layout))
        {
            _layout = layout; // another width: the rows are not the ones a hit or a chosen link counted
            _hit = null;
            _link = -1;
        }

        return layout;
    }

    private void Find((int Line, int Column) from, bool forward)
    {
        var lines = Layout.Lines;
        var text = SearchText!;
        for (var line = Math.Clamp(from.Line, 0, Math.Max(0, lines.Count - 1)); line >= 0 && line < lines.Count; line += forward ? 1 : -1)
        {
            var plain = lines[line].Text;
            var at = forward
                ? IndexOf(plain, text, line == from.Line ? from.Column + 1 : 0)
                : LastIndexOf(plain, text, line == from.Line ? from.Column - 1 : plain.Length - 1);
            if (at >= 0)
            {
                _hit = (line, at, text.Length);
                Notice = null;
                if (line < Top || line >= Top + PageRows)
                {
                    ScrollTo(line - HitRow);
                }

                return;
            }
        }

        Notice = $"\"{text}\" not found" + (forward ? " below" : " above");
    }

    private int IndexOf(string text, string value, int from) =>
        from > text.Length - value.Length ? -1 : text.IndexOf(value, Math.Max(0, from), CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private int LastIndexOf(string text, string value, int from)
    {
        if (from < 0 || text.Length < value.Length)
        {
            return -1;
        }

        var start = Math.Min(from, text.Length - value.Length);
        return text.LastIndexOf(value, start + value.Length - 1, start + value.Length, CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    // Every link in the layout: its row, first cell, width and target (one per run of a link).
    private List<(int Line, int Column, string Text, string Target)> Links()
    {
        var links = new List<(int, int, string, string)>();
        var lines = Layout.Lines;
        for (var line = 0; line < lines.Count; line++)
        {
            var x = 0;
            foreach (var run in lines[line].Runs)
            {
                var w = TextCells.Width(run.Text);
                if (run.Link is { } target && run.Role == DocumentRole.Link)
                {
                    links.Add((line, x, run.Text, target));
                }

                x += w;
            }
        }

        return links;
    }

    // A link the terminal can open: a web or mail address, else a file next to the document; a #heading is the view's.
    private Hyperlink? HyperlinkOf(string target)
    {
        if (target.StartsWith('#') || target.Length == 0)
        {
            return null;
        }

        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" or "mailto" or "file")
        {
            return absolute.AbsoluteUri.Length <= Hyperlink.MaxUriLength && absolute.AbsoluteUri.All(c => c is >= ' ' and <= '~') ? new Hyperlink(absolute) : null;
        }

        if (BaseFolder is null || Uri.TryCreate(target, UriKind.Absolute, out _))
        {
            return null; // another scheme, or nowhere to start from
        }

        var path = Uri.UnescapeDataString(target.Split('#', 2)[0]);
        return path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? null : Hyperlink.ForFile(Path.Combine(BaseFolder, path));
    }
}

/// <summary>
/// A document's Controller (MVC): arrows, PgUp/PgDn, Home/End and the wheel
/// scroll; the raw viewer's search keys (<c>F</c> from the start, <c>/</c>
/// <c>S</c> down, <c>\</c> up, <c>N</c> <c>+</c> next, <c>Shift+N</c>
/// <c>-</c> previous, F2 case); <c>G</c> lists the headings to go to; Tab
/// and Shift+Tab choose a link, Enter follows it; a click on a
/// <c>#heading</c> link follows it. <c>Q</c> or Esc close; <c>R</c>,
/// <c>T</c>, <c>A</c> <c>W</c> <c>H</c> <c>D</c> show the raw text.
/// </summary>
public sealed class DocumentController
{
    private Action<string>? _accept;

    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public DocumentController(DocumentView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        view.KeyPressed += OnKey;
        view.Navigate += OnNavigate;
        view.Wheel += (_, e) =>
        {
            View.ScrollBy(-e.Delta * 3);
            e.Handled = true;
        };
        view.Click += (_, e) =>
        {
            var at = e.PositionIn(View);
            if (View.LinkAt(at.Row, at.Column) is { } target && target.StartsWith('#'))
            {
                View.Follow(target);
                e.Handled = true;
            }
        };
    }

    /// <summary>The view controlled.</summary>
    public DocumentView View { get; }

    /// <summary>Earlier search lines, newest first (PowerShell's history; rule 5).</summary>
    public Func<IReadOnlyList<string>>? History { get; set; }

    /// <summary>Records an accepted search line in that history.</summary>
    public Action<string>? Remember { get; set; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>R</c> when the view can switch (<see cref="DocumentView.CanSwitch"/>).</summary>
    public event EventHandler? SwitchRequested;

    /// <summary>Raised for <c>T</c> when the view can switch: the file's text (the raw view in a text mode).</summary>
    public event EventHandler? TextRequested;

    /// <summary>Raised for the raw viewer's mode letters (<c>A</c>, <c>W</c>, <c>H</c>, <c>D</c>): its view, in that mode.</summary>
    public event EventHandler<ViewModeEventArgs>? RawRequested;

    /// <summary>Opens the list of headings under the view's top-left corner; choosing one goes there.</summary>
    public void ShowContents()
    {
        var headings = View.Layout.Headings;
        if (View.Screen is not { } screen || headings.Count == 0)
        {
            return;
        }

        var deepest = headings.Min(h => h.Level);
        var width = Math.Max(10, (screen.Bounds.Width * 2) / 3);
        var items = headings.Select(h => new MenuItem(TextCells.Truncate(new string(' ', 2 * (h.Level - deepest)) + h.Text, width), () => View.GoTo(h))).ToList();
        var origin = View.ScreenBounds;
        var menu = new ContextMenu(items);
        View.HeldCommands = View.Commands;
        menu.Closed += (_, _) => View.HeldCommands = null;
        menu.Show(screen, origin.Row, origin.Column);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var view = View;
        if (view.Editor is { } editor)
        {
            // The prompt has every key.
            if (e.Key.Key == KeyCode.Enter)
            {
                view.Editor = null;
                if (editor.Text.Length > 0 && _accept is { } accept)
                {
                    Remember?.Invoke(editor.Text);
                    accept(editor.Text);
                }
            }
            else if (e.Key.Key == KeyCode.Escape)
            {
                view.Editor = null;
            }
            else
            {
                editor.Handle(e.Key);
            }

            e.Handled = true;
            return;
        }

        var control = (e.Key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
        var letter = e.Key.Key == KeyCode.Character && !control ? e.Key.Character : '\0';
        switch (e.Key.Key)
        {
            case KeyCode.PageDown:
                view.ScrollBy(view.PageRows);
                break;
            case KeyCode.PageUp:
                view.ScrollBy(-view.PageRows);
                break;
            case KeyCode.Home:
                view.ScrollTo(0);
                break;
            case KeyCode.End:
                view.ScrollTo(int.MaxValue);
                break;
            case KeyCode.F2:
                view.CaseSensitive = !view.CaseSensitive;
                break;
            case KeyCode.Tab:
                view.NextLink(forward: (e.Key.Modifiers & KeyModifiers.Shift) == 0);
                break;
            case KeyCode.Enter:
                view.FollowLink();
                break;
            case KeyCode.Character when letter is 'f' or 'F':
                Ask("Search for (from the start):", t => view.Search(t, forward: true, fromEdge: true));
                break;
            case KeyCode.Character when letter is '/' or 's' or 'S':
                Ask("Search for:", t => view.Search(t, forward: true, fromEdge: false));
                break;
            case KeyCode.Character when letter is '\\':
                Ask("Search back for:", t => view.Search(t, forward: false, fromEdge: false));
                break;
            case KeyCode.Character when letter is '+' or 'n':
                view.Continue(forward: true);
                break;
            case KeyCode.Character when letter is '-' or 'N':
                view.Continue(forward: false);
                break;
            case KeyCode.Character when letter is ' ':
                view.ScrollBy(view.PageRows);
                break;
            case KeyCode.Character when letter is 'g' or 'G':
                ShowContents();
                break;
            case KeyCode.Character when letter is 'q' or 'Q':
                Closed?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when letter is 't' or 'T' && view.CanSwitch:
                TextRequested?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when letter is 'r' or 'R' && view.CanSwitch:
                SwitchRequested?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when letter != '\0' && view.CanSwitch && ViewModeEventArgs.ModeOf(letter) is { } mode:
                RawRequested?.Invoke(this, new ViewModeEventArgs(mode));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Ask(string label, Action<string> accept)
    {
        View.Editor = new LineEditor(label, View.SearchText ?? "") { History = History?.Invoke() ?? [] };
        _accept = accept;
    }

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        switch (e.Action)
        {
            case NavigationAction.Up:
                View.ScrollBy(-1);
                break;
            case NavigationAction.Down:
                View.ScrollBy(1);
                break;
            case NavigationAction.Back:
                Closed?.Invoke(this, EventArgs.Empty);
                break;
            case NavigationAction.Next:
                View.NextLink(forward: true);
                break;
            case NavigationAction.Previous:
                View.NextLink(forward: false);
                break;
            case NavigationAction.Accept:
                View.FollowLink();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
