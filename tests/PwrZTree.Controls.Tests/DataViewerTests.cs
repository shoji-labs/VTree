using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>A document's members as a tree: values, leaves, the source's order.</summary>
internal sealed class FakeDocument : ITreeSource
{
    private readonly Dictionary<string, TreeItem[]> _children = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    public FakeDocument Members(string path, params TreeItem[] children)
    {
        _children[path] = children;
        return this;
    }

    public Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        Calls.Add(parent.Path);
        return Task.FromResult<IReadOnlyList<TreeItem>>(_children.TryGetValue(parent.Path, out var items) ? items : []);
    }
}

/// <summary>The structured viewer: a document as a tree, values beside names.</summary>
public class DataTreeTests
{
    private const string RootPath = "$";
    private const string RootName = "people.json";
    private const string ZuluPath = "$/0";
    private const string AlphaPath = "$/1";
    private const string CityPath = "$/0/0";
    private const string ZuluName = "zulu:";
    private const string AlphaName = "alpha:";
    private const string CityName = "city:";
    private const string ZuluValue = "{ city: \"Lisbon\" }";
    private const string AlphaValue = "42";
    private const string CityValue = "\"Lisbon\"";
    private const int Height = 10;
    private const int Width = 60;

    private static (FakeDocument Source, TreeModel Model) Sample()
    {
        var source = new FakeDocument()
            .Members(RootPath,
                new TreeItem(ZuluName, ZuluPath) { Detail = ZuluValue },
                new TreeItem(AlphaName, AlphaPath) { Detail = AlphaValue, IsLeaf = true })
            .Members(ZuluPath, new TreeItem(CityName, CityPath) { Detail = CityValue, IsLeaf = true });
        return (source, new TreeModel(source, new TreeItem(RootName, RootPath), TreeModel.SourceOrder));
    }

    [Fact]
    public async Task Members_keep_the_documents_order_and_a_leaf_is_never_read()
    {
        var (source, model) = Sample();

        await model.LogBranchAsync(model.Root);

        Assert.Equal([RootName, ZuluName, CityName, AlphaName], model.Rows.Select(r => r.Item.Name)); // zulu before alpha
        Assert.Equal([RootPath, ZuluPath], source.Calls);                                         // never the leaves
        Assert.All(model.Rows.Where(r => r.Item.IsLeaf), r => Assert.Equal(TreeMarker.None, r.Marker));
    }

    [Fact]
    public async Task A_value_shows_beside_its_name_on_the_cursors_row_too()
    {
        var (_, model) = Sample();
        await model.LogBranchAsync(model.Root);
        var view = new TreeView(model) { Bounds = new Rect(0, 0, Height, Width) };
        var city = model.Find(CityPath)!;
        view.MoveTo(city);

        var surface = new Surface(Height, Width);
        view.Render(surface.Canvas);

        var row = model.IndexOf(city);
        Assert.EndsWith(CityName + " " + CityValue, surface.RowText(row).TrimEnd(), StringComparison.Ordinal);
        Assert.EndsWith(AlphaName + " " + AlphaValue, surface.RowText(model.IndexOf(model.Find(AlphaPath)!)).TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Right_expands_left_collapses_and_Q_or_Esc_close()
    {
        var (_, model) = Sample();
        var screen = new Screen(Height, Width, new UiThread());
        var view = screen.Add(new DataTreeView(model) { Bounds = new Rect(0, 0, Height, Width) });
        var controller = new DataTreeController(view);
        var closings = 0;
        controller.Closed += (s, e) => closings++;
        screen.UpdateLayout();
        await model.LogAsync(model.Root);
        screen.Focus.Focus(view.Tree);
        var zulu = model.Find(ZuluPath)!;
        view.Tree.MoveTo(zulu);

        screen.Dispatch(new KeyInput(KeyCode.Right)); // read and shown
        Assert.Equal(NodeState.Logged, zulu.State);
        Assert.Contains(model.Find(CityPath)!, model.Rows);
        screen.Dispatch(new KeyInput(KeyCode.Right)); // in
        Assert.Equal(CityPath, view.Tree.Cursor.Item.Path);
        screen.Dispatch(new KeyInput(KeyCode.Left));  // out
        Assert.Same(zulu, view.Tree.Cursor);
        screen.Dispatch(new KeyInput(KeyCode.Left));  // collapsed
        Assert.True(zulu.IsCollapsed);
        Assert.Same(view.Tree, screen.Focus.Focused); // nothing moved focus out of the viewer

        screen.Dispatch(new KeyInput(KeyCode.Character, 'q'));
        screen.Dispatch(new KeyInput(KeyCode.Escape));
        var bothClosed = 2;
        Assert.Equal(bothClosed, closings);
    }

    [Fact]
    public void The_raw_viewers_modes_stay_one_key_away()
    {
        var (_, model) = Sample();
        var screen = new Screen(Height, Width, new UiThread());
        var view = screen.Add(new DataTreeView(model) { Bounds = new Rect(0, 0, Height, Width), CanSwitch = true });
        var controller = new DataTreeController(view);
        var asked = new List<ViewMode>();
        controller.RawRequested += (s, e) => asked.Add(e.Mode);
        screen.UpdateLayout();
        screen.Focus.Focus(view.Tree);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'h'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'D'));

        Assert.Equal([ViewMode.Hex, ViewMode.Dump], asked);
    }
}

/// <summary>A table as a spreadsheet: the header and row numbers stay, lines cost no rows.</summary>
public class GridViewTests
{
    private const string IdColumn = "Id";
    private const string NameColumn = "Name";
    private const string NotesColumn = "Notes";
    private const int RowCount = 50;
    private const int Height = 8;
    private const int Width = 40;
    private const string Separator = "│";
    private const string LineBreakMark = "↵";
    private const string Blank = " ";
    private const string NamePrefix = "name ";
    private const string FirstLine = "first line";
    private const string SecondLine = "second line";
    private const int IdIndex = 0;
    private const int NameIndex = 1;
    private const int HeaderRow = 0;
    private const int FirstCellRow = 1;

    private sealed class FakeGrid : IGridSource
    {
        public IReadOnlyList<string> Columns { get; } = [IdColumn, NameColumn, NotesColumn];

        public int Count => RowCount;

        public bool IsComplete => true;

        public Task Reading => Task.CompletedTask;

        public string? Status => null;

        public int Demanded { get; private set; }

        public string Cell(int row, int column) => column switch
        {
            IdIndex => (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            NameIndex => NamePrefix + row.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => FirstLine + "\n" + SecondLine,
        };

        public void Demand(int rows) => Demanded = Math.Max(Demanded, rows);
    }

    private static (Screen Screen, GridView View, FakeGrid Source) Sample()
    {
        var source = new FakeGrid();
        var screen = new Screen(Height, Width, new UiThread());
        var view = screen.Add(new GridView(source) { Bounds = new Rect(0, 0, Height, Width) });
        _ = new GridController(view);
        screen.Focus.Focus(view);
        return (screen, view, source);
    }

    private static Surface Draw(GridView view)
    {
        var surface = new Surface(Height, Width);
        view.Render(surface.Canvas);
        return surface;
    }

    [Fact]
    public void The_column_names_stay_in_the_top_row_while_the_rows_scroll()
    {
        var (screen, view, _) = Sample();
        var down = 20;
        for (var i = 0; i < down; i++)
        {
            screen.Dispatch(new KeyInput(KeyCode.Down));
        }

        var surface = Draw(view);

        var header = surface.RowText(HeaderRow);
        Assert.Contains(IdColumn, header, StringComparison.Ordinal);
        Assert.Contains(NameColumn, header, StringComparison.Ordinal);
        Assert.Equal(down, view.Row);
        Assert.True(view.TopRow > 0);
        var firstShown = (view.TopRow + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith(firstShown, surface.RowText(FirstCellRow).TrimStart(), StringComparison.Ordinal); // row numbers scroll with the rows
    }

    [Fact]
    public void Columns_are_divided_by_lines_and_every_row_is_underlined()
    {
        var (_, view, _) = Sample();

        var surface = Draw(view);

        var gutter = view.GutterWidth;
        Assert.Equal(Separator, surface.RowText(FirstCellRow)[gutter - 1].ToString());
        Assert.Equal(Separator, surface.RowText(FirstCellRow)[gutter + view.ColumnWidths[IdIndex]].ToString());
        Assert.True(surface.StyleAt(FirstCellRow, gutter).Underline == true);
        Assert.True(surface.StyleAt(FirstCellRow, gutter - 1).Underline == true);
        var nameHeader = gutter + view.ColumnWidths[IdIndex] + Separator.Length; // not the current column's, which is highlighted
        Assert.True(surface.StyleAt(HeaderRow, nameHeader).Bold == true);
    }

    [Fact]
    public void Numbers_align_right_and_line_breaks_show_as_a_mark()
    {
        var (_, view, _) = Sample();
        var surface = Draw(view);
        var gutter = view.GutterWidth;
        var lastRowShown = view.PageRows;
        var idWidth = view.ColumnWidths[IdIndex];

        var id = lastRowShown.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var idCell = surface.RowText(lastRowShown).Substring(gutter, idWidth - GridView.Padding);
        Assert.EndsWith(id, idCell, StringComparison.Ordinal);
        Assert.StartsWith(Blank, idCell, StringComparison.Ordinal);
        Assert.Contains(FirstLine + LineBreakMark + SecondLine[..1], surface.RowText(FirstCellRow), StringComparison.Ordinal);
    }

    [Fact]
    public void Hex_and_dump_are_one_key_away_from_the_grid()
    {
        var (screen, view, _) = Sample();
        view.CanSwitch = true;
        var controller = new GridController(view);
        var asked = new List<ViewMode>();
        controller.RawRequested += (s, e) => asked.Add(e.Mode);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'h'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'd'));

        Assert.Equal([ViewMode.Hex, ViewMode.Dump], asked);
    }

    [Fact]
    public void Moving_right_scrolls_the_columns_and_reading_ahead_is_asked_for()
    {
        var (screen, view, source) = Sample();

        screen.Dispatch(new KeyInput(KeyCode.End));
        var lastColumn = view.ColumnWidths.Count - 1;
        Assert.Equal(lastColumn, view.Column);
        Assert.True(view.LeftColumn > IdIndex || view.ColumnWidths.Sum() + view.ColumnWidths.Count + view.GutterWidth <= Width);
        screen.Dispatch(new KeyInput(KeyCode.Home, '\0', KeyModifiers.Control));
        var firstCell = (0, 0);
        Assert.Equal(firstCell, (view.Row, view.Column));
        Assert.True(source.Demanded >= GridView.ReadAhead);
    }
}
