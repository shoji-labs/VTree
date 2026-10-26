using System.Text;
using PwrZTree.Widgets;

namespace PwrZTree.Tests;

/// <summary>
/// Structured files in the viewer: JSON and XML as trees of their records,
/// CSV as a grid, any provider's items (a database's) as a tree; each read
/// only as far as it is looked at.
/// </summary>
public sealed class DataViewerTests : IDisposable
{
    private const string AdaName = "Ada";
    private const string AlanName = "Alan";
    private const int AdaAge = 36;
    private const int AlanAge = 41;
    private const string NameMember = "Name:";
    private const string AgeMember = "Age:";
    private const string FirstRecord = "[0]:";
    private const string SecondRecord = "[1]:";
    private const string Quote = "\"";

    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-data-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FileInfo Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return new FileInfo(path);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var tries = 1000;
        var pause = TimeSpan.FromMilliseconds(10);
        for (var i = 0; i < tries && !condition(); i++)
        {
            await Task.Delay(pause);
        }

        Assert.True(condition());
    }

    private static async Task<TreeModel> TreeAsync(FileInfo file)
    {
        var records = RecordReader.For(file)!;
        Assert.Equal(RecordKind.Document, records.Kind);
        var source = new RecordTreeSource(records, file.Name);
        var model = new TreeModel(source, source.Root, TreeModel.SourceOrder);
        await model.LogAsync(model.Root);
        return model;
    }

    private static string People => $$"""[{"Name":"{{AdaName}}","Age":{{AdaAge}}},{"Name":"{{AlanName}}","Age":{{AlanAge}},"Langs":["en","fr"]}]""";

    [Fact]
    public async Task A_JSON_array_is_a_tree_of_its_records_with_values_beside_their_names()
    {
        var model = await TreeAsync(Write("people.json", People));

        Assert.Equal([FirstRecord, SecondRecord], model.Root.Children.Select(c => c.Item.Name));
        var alan = model.Root.Children[1];
        Assert.Contains(AlanName, alan.Item.Detail, StringComparison.Ordinal); // a record's first members beside it
        await model.LogAsync(alan);
        var langs = "Langs:";
        Assert.Equal([NameMember, AgeMember, langs], alan.Children.Select(c => c.Item.Name)); // the file's order
        Assert.Equal(Quote + AlanName + Quote, alan.Children[0].Item.Detail);
        Assert.Equal(AlanAge.ToString(System.Globalization.CultureInfo.InvariantCulture), alan.Children[1].Item.Detail);
        Assert.True(alan.Children[0].Item.IsLeaf);
        Assert.False(alan.Children[2].Item.IsLeaf); // a list opens to its elements
    }

    [Fact]
    public async Task A_file_of_one_object_shows_its_members_right_under_the_file()
    {
        var model = await TreeAsync(Write("settings.json", $$"""{"Name":"{{AdaName}}","Note":"two\nlines"}"""));

        Assert.Equal([NameMember, "Note:"], model.Root.Children.Select(c => c.Item.Name));
        var escaped = Quote + "two\\nlines" + Quote;
        Assert.Equal(escaped, model.Root.Children[1].Item.Detail); // nothing in a file reaches the terminal as a control
    }

    [Fact]
    public async Task XML_elements_show_their_attributes_and_children()
    {
        var idValue = "7";
        var title = "Dune";
        var model = await TreeAsync(Write("books.xml", $"<books><book id='{idValue}'><title>{title}</title></book><book id='8'/></books>"));

        var first = model.Root.Children[0];
        var firstBook = "book[0]:";
        Assert.Equal(firstBook, first.Item.Name);                                         // XML's records by their element
        Assert.Contains("title: " + Quote + title + Quote, first.Item.Detail, StringComparison.Ordinal); // a child of text alone by its text
        await model.LogAsync(first);

        var idAttribute = "@id:";
        var titleElement = "title:";
        Assert.Equal([idAttribute, titleElement], first.Children.Select(c => c.Item.Name));
        Assert.Equal(Quote + idValue + Quote, first.Children[0].Item.Detail);
        Assert.Equal(Quote + title + Quote, first.Children[1].Item.Detail);
        Assert.True(first.Children[1].Item.IsLeaf); // an element of text alone is its text
    }

    [Fact]
    public async Task A_large_file_shows_a_page_of_records_then_more_as_the_cursor_reaches_the_end()
    {
        var count = RecordReader.FirstDemand * 3;
        var json = new StringBuilder("[");
        for (var i = 0; i < count; i++)
        {
            json.Append(i == 0 ? "" : ",").Append("{\"Id\":").Append(i).Append('}');
        }

        var records = RecordReader.For(Write("big.json", json.Append(']').ToString()))!;
        using var source = new RecordTreeSource(records, "big.json");
        var model = new TreeModel(source, source.Root, TreeModel.SourceOrder);
        await model.LogAsync(model.Root);

        var shown = RecordReader.FirstDemand;
        var moreNode = 1;
        Assert.Equal(shown + moreNode, model.Root.Children.Count);
        Assert.IsType<MoreEntries>(model.Root.Children[^1].Item.Data);
        Assert.False(records.IsComplete); // it stopped reading there

        var more = model.Root.Children[^1];
        source.More(model.Root.Item);
        await model.RefreshAsync(model.Root);

        var twoPages = shown * 2;
        Assert.Equal(twoPages + moreNode, model.Root.Children.Count);
        Assert.Same(more, model.Root.Children[^1]); // kept, at the end
        records.Dispose();
        await records.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_CSV_file_is_a_grid_whose_columns_are_its_header()
    {
        var idColumn = "Id";
        var colourColumn = "Colour";
        var red = "red";
        var blue = "blue";
        using var grid = new RecordGrid(RecordReader.For(Write("a.csv", $"{idColumn},{colourColumn}\n1,{red}\n2,{blue}\n"))!);
        Assert.Equal(RecordKind.Table, grid.Records.Kind);

        await UntilAsync(() => grid.IsComplete);

        var rows = 2;
        var colourIndex = 1;
        var secondRow = 1;
        Assert.Equal([idColumn, colourColumn], grid.Columns);
        Assert.Equal(rows, grid.Count);
        Assert.Equal(blue, grid.Cell(secondRow, colourIndex));
        Assert.Equal(string.Empty, grid.Cell(rows, colourIndex)); // past the end: nothing
        Assert.Null(RecordReader.For(Write("a.txt", "text")));
    }

    [Fact]
    public async Task A_broken_file_shows_its_records_then_why_it_stopped()
    {
        using var records = RecordReader.For(Write("broken.json", """[{"a":1},{"a":2},{"a":"""))!;

        await UntilAsync(() => records.IsComplete);

        var good = 2;
        Assert.Equal(good, records.Count);
        Assert.StartsWith($"{good} records, then: ", records.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_providers_items_are_a_tree_and_an_item_opens_to_its_properties()
    {
        using var engine = new Engine();
        var folder = "tables";
        var row = "row.txt";
        Directory.CreateDirectory(Path.Combine(_dir, folder));
        Write(Path.Combine(folder, row), AdaName);
        await engine.OnUiThreadAsync(async () =>
        {
            var source = new ItemTreeSource(engine.Session, new ProviderSpace());
            var model = new TreeModel(source, ItemTreeSource.RootFor(_dir, "data"), TreeModel.SourceOrder);
            await model.LogAsync(model.Root);
            var tables = model.Root.Children.Single(c => c.Item.Name == folder);
            await model.LogAsync(tables);
            var file = Assert.Single(tables.Children);
            Assert.Equal(row, file.Item.Name);

            await model.LogAsync(file);

            var length = "Length:";
            Assert.Contains(file.Children, c => c.Item.Name == length && c.Item.Detail == AdaName.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.DoesNotContain(file.Children, c => c.Item.Name.StartsWith("PSPath", StringComparison.Ordinal)); // the provider's own, not the item's
        });
    }
}
