using System.Globalization;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// Rows of named columns (a CSV file's records) for <see cref="GridView"/>.
/// Rows may still be arriving: <see cref="Count"/> grows until
/// <see cref="IsComplete"/>, and only as far as <see cref="Demand"/> asks.
/// </summary>
/// <remarks>Read on the UI thread; implementations are filled on another.</remarks>
public interface IGridSource
{
    /// <summary>The column names (the header row), in order; empty until known.</summary>
    IReadOnlyList<string> Columns { get; }

    /// <summary>Rows read so far.</summary>
    int Count { get; }

    /// <summary>Every row has been read (or reading stopped with an error).</summary>
    bool IsComplete { get; }

    /// <summary>The reading of the rows: completes at their end, faults if it stopped on an error.</summary>
    Task Reading { get; }

    /// <summary>What the source says of itself (rows read, a parse error), or null.</summary>
    string? Status { get; }

    /// <summary>A cell's text (empty when the row has no such column).</summary>
    string Cell(int row, int column);

    /// <summary>Asks for at least <paramref name="rows"/> rows, when there are that many.</summary>
    void Demand(int rows);
}

/// <summary>The grid's colours, by role.</summary>
public sealed record GridColors
{
    /// <summary>Cells (underlined: the rows' lines).</summary>
    public Style Cell { get; init; } = new() { Foreground = Color.White, Background = Color.Black, Underline = true };

    /// <summary>The header row (bold and underlined).</summary>
    public Style Header { get; init; } = new() { Foreground = Color.BrightYellow, Background = Color.Black, Bold = true, Underline = true };

    /// <summary>Row numbers, and the columns' lines.</summary>
    public Style Lines { get; init; } = new() { Foreground = Color.BrightBlue, Background = Color.Black, Underline = true };

    /// <summary>The current cell, and its row number and column name.</summary>
    public Style Cursor { get; init; } = new() { Foreground = Color.Black, Background = Color.BrightCyan, Underline = true };

    /// <summary>The dark scheme.</summary>
    public static GridColors Default { get; } = new();

    /// <summary>A theme's grid: every row underlined.</summary>
    public static GridColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Cell = theme.Text with { Underline = true },
            Header = theme.Heading with { Underline = true },
            Lines = Theme.On(theme.Frame, theme.Text) with { Underline = true },
            Cursor = theme.Bar with { Underline = true },
        };
    }
}

/// <summary>
/// The grid's View (MVC): a table drawn as a spreadsheet. The header row (the
/// column names) and the row numbers stay in place while the cells scroll;
/// columns are divided by <see cref="Separator"/>, and every row is
/// underlined, so the grid's lines cost no rows. Then the viewer's status
/// line (where the cursor is, and the current cell's whole text) and its
/// command line.
/// </summary>
/// <remarks>
/// Column widths come from the header and the first <see cref="SampleRows"/>
/// rows, at most <see cref="MaxColumnWidth"/>, so they do not change while
/// scrolling; longer text is cut with <c>…</c> and shown whole on the status
/// line. Numbers are aligned right.
/// </remarks>
public sealed class GridView : Element
{
    /// <summary>Rows measured for the column widths.</summary>
    public const int SampleRows = 200;

    /// <summary>The widest a column is drawn.</summary>
    public const int MaxColumnWidth = 30;

    /// <summary>How many rows past the page are asked for, so scrolling finds them read.</summary>
    public const int ReadAhead = 1000;

    /// <summary>Blank cells on each side of a column's text.</summary>
    public const int Padding = 1;

    private int[] _widths = [];
    private int _measuredRows = -1;

    /// <summary>A view of <paramref name="source"/>, the cursor on the first cell.</summary>
    public GridView(IGridSource source)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        IsFocusable = true;
    }

    /// <summary>The rows drawn.</summary>
    public IGridSource Source { get; }

    /// <summary>The ring before "Reading…" while the columns are not known (it follows <see cref="IGridSource.Reading"/>).</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>The line between columns.</summary>
    public string Separator { get; set; } = "│";

    /// <summary>Colours by role.</summary>
    public GridColors Colors { get => _colors ?? GridColors.From(Theme); set => _colors = value; }

    private GridColors? _colors;

    /// <summary>Colours of the status and command lines.</summary>
    public ViewerColors LineColors { get => _lineColors ?? ViewerColors.From(Theme); set => _lineColors = value; }

    private ViewerColors? _lineColors;

    /// <summary>The host has another view of the same item (its raw text): <c>R</c> switches.</summary>
    public bool CanSwitch { get; set; }

    /// <summary>The current cell's row (from 0).</summary>
    public int Row { get; private set; }

    /// <summary>The current cell's column (from 0).</summary>
    public int Column { get; private set; }

    /// <summary>The first row on screen.</summary>
    public int TopRow { get; private set; }

    /// <summary>The first column on screen, after the row numbers.</summary>
    public int LeftColumn { get; private set; }

    /// <summary>Rows of cells on screen (under the header).</summary>
    public int PageRows => Math.Max(1, Bounds.Height - (Bounds.Height >= 5 ? 3 : 2));

    /// <summary>The command line at the bottom.</summary>
    public CommandLine Commands => new("VIEW", ViewerCommands.With(this, CanSwitch
        ? ["&Text", "&Hex", "&Dump", "{←↑→↓} Cell", "{Home End} Row", "{Ctrl+Home Ctrl+End} Sheet", "&Quit"]
        : ["{←↑→↓} Cell", "{Home End} Row", "{Ctrl+Home Ctrl+End} Sheet", "&Quit"]));

    /// <summary>Moves the current cell (clamped to the rows read and the columns), and scrolls it into view.</summary>
    public void MoveTo(int row, int column)
    {
        Row = Math.Clamp(row, 0, Math.Max(0, Source.Count - 1));
        Column = Math.Clamp(column, 0, Math.Max(0, Source.Columns.Count - 1));
        if (Row < TopRow)
        {
            TopRow = Row;
        }
        else if (Row >= TopRow + PageRows)
        {
            TopRow = Row - PageRows + 1;
        }

        if (Column < LeftColumn)
        {
            LeftColumn = Column;
        }
        else
        {
            while (LeftColumn < Column && !FitsFrom(LeftColumn, Column))
            {
                LeftColumn++;
            }
        }

        Source.Demand(TopRow + PageRows + ReadAhead);
    }

    /// <summary>Moves the current cell by rows and columns.</summary>
    public void MoveBy(int rows, int columns) => MoveTo(Row + rows, Column + columns);

    /// <summary>Scrolls the rows without moving the current cell (the wheel).</summary>
    public void ScrollBy(int rows)
    {
        TopRow = Math.Clamp(TopRow + rows, 0, Math.Max(0, Source.Count - PageRows));
        Source.Demand(TopRow + PageRows + ReadAhead);
    }

    /// <summary>The cell drawn at a position of this view (its own coordinates), or null outside the cells.</summary>
    public (int Row, int Column)? CellAt(int row, int column)
    {
        var at = TopRow + row - 1;
        if (row < 1 || row > PageRows || at >= Source.Count || column < GutterWidth)
        {
            return null;
        }

        var x = GutterWidth;
        var widths = Widths();
        for (var c = LeftColumn; c < widths.Length; c++)
        {
            x += widths[c] + 1;
            if (column < x)
            {
                return (at, c);
            }
        }

        return null;
    }

    /// <summary>The row numbers' column, with its line.</summary>
    public int GutterWidth => Math.Max(Source.Count, 1).ToString(CultureInfo.InvariantCulture).Length + 2;

    /// <summary>Each column's width in cells, its padding included (from the header and the first rows).</summary>
    public IReadOnlyList<int> ColumnWidths => Widths();

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(LineColors.Text);
        var columns = Source.Columns;
        var pageRows = Math.Max(1, canvas.Height - (canvas.Height >= 5 ? 3 : 2));
        Source.Demand(TopRow + pageRows + ReadAhead);
        if (columns.Count == 0)
        {
            if (Source.IsComplete)
            {
                canvas.Write(0, 0, "(no columns)", LineColors.Status);
            }
            else
            {
                Ring.Style = LineColors.Status;
                Ring.DrawAt(canvas, 0, 0, Source.Reading, "Reading…");
            }
        }
        else
        {
            DrawHeader(canvas, columns);
            for (var i = 0; i < pageRows && TopRow + i < Source.Count; i++)
            {
                DrawRow(canvas, i + 1, TopRow + i);
            }
        }

        if (canvas.Height < 3)
        {
            return;
        }

        DrawStatus(canvas, pageRows + 1, columns);
        if (canvas.Height >= 5)
        {
            ViewerView.DrawCommands(canvas, pageRows + 2, Commands, LineColors);
        }
    }

    private void DrawHeader(Canvas canvas, IReadOnlyList<string> columns)
    {
        var gutter = GutterWidth;
        canvas.Fill(new Rect(0, 0, 1, gutter), ' ', Colors.Header); // the lines stop where the grid does
        canvas.Write(0, gutter - 1, Separator, Colors.Lines);
        var widths = Widths();
        var x = gutter;
        for (var c = LeftColumn; c < columns.Count && x < canvas.Width; c++)
        {
            var style = c == Column ? Colors.Cursor : Colors.Header;
            canvas.Fill(new Rect(0, x, 1, widths[c]), ' ', style);
            canvas.Write(0, x + Padding, TextCells.Truncate(Plain(columns[c]), widths[c] - (2 * Padding)), style);
            x += widths[c];
            canvas.Write(0, x, Separator, Colors.Lines);
            x++;
        }
    }

    private void DrawRow(Canvas canvas, int y, int row)
    {
        var gutter = GutterWidth;
        canvas.Fill(new Rect(y, 0, 1, gutter), ' ', Colors.Cell);
        var number = (row + 1).ToString(CultureInfo.InvariantCulture);
        canvas.Write(y, gutter - 2 - number.Length, number, row == Row ? Colors.Cursor : Colors.Lines);
        canvas.Write(y, gutter - 1, Separator, Colors.Lines);
        var widths = Widths();
        var x = gutter;
        for (var c = LeftColumn; c < widths.Length && x < canvas.Width; c++)
        {
            var width = widths[c];
            var style = row == Row && c == Column ? Colors.Cursor : Colors.Cell;
            var text = TextCells.Truncate(Plain(Source.Cell(row, c)), width - (2 * Padding));
            canvas.Fill(new Rect(y, x, 1, width), ' ', style);
            canvas.Write(y, IsNumber(text) ? x + width - Padding - TextCells.Width(text) : x + Padding, text, style);
            x += width;
            canvas.Write(y, x, Separator, Colors.Lines);
            x++;
        }
    }

    private void DrawStatus(Canvas canvas, int y, IReadOnlyList<string> columns)
    {
        var place = columns.Count == 0 || Source.Count == 0
            ? string.Empty
            : $"Row {Row + 1:N0} of {Source.Count:N0}{(Source.IsComplete ? "" : "+")}  {Plain(columns[Column])}: ";
        var column = canvas.Write(y, 0, place, LineColors.Status);
        var said = Source.Status ?? string.Empty;
        var room = canvas.Width - column - TextCells.Width(said) - 2;
        if (columns.Count > 0 && Source.Count > 0 && room > 0)
        {
            canvas.Write(y, column, TextCells.Truncate(Plain(Source.Cell(Row, Column)), room), LineColors.Value); // the whole cell, as a formula bar shows it
        }

        if (said.Length > 0)
        {
            canvas.Write(y, Math.Max(column, canvas.Width - TextCells.Width(said)), said, LineColors.Status);
        }
    }

    // Whether the columns first..last all fit on screen beside the row numbers.
    private bool FitsFrom(int first, int last)
    {
        var widths = Widths();
        var used = GutterWidth;
        for (var c = first; c <= last && c < widths.Length; c++)
        {
            used += widths[c] + 1;
        }

        return used <= Math.Max(1, Bounds.Width);
    }

    private int[] Widths()
    {
        var columns = Source.Columns;
        var sampled = Math.Min(Source.Count, SampleRows);
        if (_widths.Length == columns.Count && _measuredRows == sampled)
        {
            return _widths;
        }

        var widths = new int[columns.Count];
        for (var c = 0; c < columns.Count; c++)
        {
            var width = TextCells.Width(Plain(columns[c]));
            for (var r = 0; r < sampled; r++)
            {
                width = Math.Max(width, TextCells.Width(Plain(Source.Cell(r, c))));
            }

            widths[c] = Math.Clamp(width, 1, MaxColumnWidth) + (2 * Padding);
        }

        _widths = widths;
        _measuredRows = sampled;
        return widths;
    }

    private static bool IsNumber(string text) =>
        text.Length > 0 && double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _);

    /// <summary>A cell's text on one line: line breaks shown as <c>↵</c>, other controls as <c>·</c> (nothing in a file reaches the terminal as a command).</summary>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
        {
            return text;
        }

        return string.Concat(text.ReplaceLineEndings("↵").Select(c =>
            char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? LaidOutLine.ControlMark : c.ToString()));
    }
}

/// <summary>
/// The grid's Controller (MVC): arrows move the current cell, PgUp/PgDn a
/// page, Home/End the row's first and last column, Ctrl+Home/Ctrl+End the
/// first and last cell, Tab/Shift+Tab the next and previous column; the
/// wheel scrolls; a click chooses a cell; <c>Q</c> or Esc close it,
/// <c>R</c> switches to the raw text.
/// </summary>
public sealed class GridController
{
    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public GridController(GridView view)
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
            if (View.CellAt(at.Row, at.Column) is { } cell)
            {
                View.MoveTo(cell.Row, cell.Column);
                e.Handled = true;
            }
        };
    }

    /// <summary>The view controlled.</summary>
    public GridView View { get; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>R</c> when the view can switch (<see cref="GridView.CanSwitch"/>).</summary>
    public event EventHandler? SwitchRequested;

    /// <summary>Raised for <c>T</c> when the view can switch: the file's text (the raw view in a text mode).</summary>
    public event EventHandler? TextRequested;

    /// <summary>Raised for the raw viewer's mode letters (<c>A</c>, <c>W</c>, <c>H</c>, <c>D</c>): its view, in that mode.</summary>
    public event EventHandler<ViewModeEventArgs>? RawRequested;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var view = View;
        var control = (e.Key.Modifiers & KeyModifiers.Control) != 0;
        switch (e.Key.Key)
        {
            case KeyCode.PageDown:
                view.MoveBy(view.PageRows, 0);
                break;
            case KeyCode.PageUp:
                view.MoveBy(-view.PageRows, 0);
                break;
            case KeyCode.Home when control:
                view.MoveTo(0, 0);
                break;
            case KeyCode.End when control:
                view.MoveTo(int.MaxValue, int.MaxValue);
                break;
            case KeyCode.Home:
                view.MoveTo(view.Row, 0);
                break;
            case KeyCode.End:
                view.MoveTo(view.Row, int.MaxValue);
                break;
            case KeyCode.Tab:
                view.MoveBy(0, (e.Key.Modifiers & KeyModifiers.Shift) != 0 ? -1 : 1);
                break;
            case KeyCode.Character when !control && char.ToLowerInvariant(e.Key.Character) == 'q':
                Closed?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when !control && char.ToLowerInvariant(e.Key.Character) == 't' && view.CanSwitch:
                TextRequested?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when !control && char.ToLowerInvariant(e.Key.Character) == 'r' && view.CanSwitch:
                SwitchRequested?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Character when !control && view.CanSwitch && ViewModeEventArgs.ModeOf(e.Key.Character) is { } mode:
                RawRequested?.Invoke(this, new ViewModeEventArgs(mode));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        switch (e.Action)
        {
            case NavigationAction.Up:
                View.MoveBy(-1, 0);
                break;
            case NavigationAction.Down:
                View.MoveBy(1, 0);
                break;
            case NavigationAction.Left:
                View.MoveBy(0, -1);
                break;
            case NavigationAction.Right:
                View.MoveBy(0, 1);
                break;
            case NavigationAction.Back:
                Closed?.Invoke(this, EventArgs.Empty);
                break;
        }

        e.Handled = true; // a move with nowhere to go stays in the viewer
    }
}
