using System.Text;
using PwrZTree.Controls;
using ShojiTty.Controls;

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
    private readonly Engine _engine = new();
    private readonly IReadOnlyList<ViewerEntry> _viewers;

    // The shipped configuration, read here: on the engine's thread, before any await.
    public DataViewerTests() => _viewers = new ViewerConfiguration(_engine.Session).Load();

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // The shipped configuration's viewer for a file's extension, or null.
    private ViewerEntry? ViewerFor(FileInfo file) =>
        _viewers.FirstOrDefault(v => v.Extensions.Count > 0 && v.Takes(file.Extension));

    private RecordReader Reader(FileInfo file)
    {
        var viewer = ViewerFor(file)!;
        return RecordReader.Start(viewer.Records!, file.FullName, viewer.Show == ViewerShow.Grid ? RecordKind.Table : RecordKind.Document);
    }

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

    private async Task<TreeModel> TreeAsync(FileInfo file)
    {
        var records = Reader(file);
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

        var records = Reader(Write("big.json", json.Append(']').ToString()));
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
        using var grid = new RecordGrid(Reader(Write("a.csv", $"{idColumn},{colourColumn}\n1,{red}\n2,{blue}\n")));
        Assert.Equal(RecordKind.Table, grid.Records.Kind);

        await UntilAsync(() => grid.IsComplete);

        var rows = 2;
        var colourIndex = 1;
        var secondRow = 1;
        Assert.Equal([idColumn, colourColumn], grid.Columns);
        Assert.Equal(rows, grid.Count);
        Assert.Equal(blue, grid.Cell(secondRow, colourIndex));
        Assert.Equal(string.Empty, grid.Cell(rows, colourIndex)); // past the end: nothing
        Assert.Null(ViewerFor(Write("a.txt", "text"))); // text has no viewer of its own: the raw one
    }

    [Theory]
    [InlineData("Viewer.csproj")]
    [InlineData("Native.vcxproj")]
    [InlineData("Build.proj")]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    public async Task MSBuild_files_are_xml_and_open_as_a_tree_of_their_elements(string fileName)
    {
        // user, 2026-10-29: "*.*proj, *.targets, *.props are all msbuild files, but also xml files".
        const string msbuild = "MSBuild", group = "PropertyGroup", property = "TargetFramework", framework = "net10.0";
        var file = Write(fileName, $"<Project><{group}><{property}>{framework}</{property}></{group}></Project>");

        Assert.Equal(msbuild, ViewerFor(file)?.Name);
        var model = await TreeAsync(file);
        Assert.Contains(model.Root.Children, c => c.Item.Name.StartsWith(group, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Viewer.nuspec", "metadata", "<package><metadata><id>Viewer</id></metadata></package>")]
    [InlineData("Strings.resx", "data", "<root><data name='Title'><value>Viewer</value></data></root>")]
    public async Task Package_manifests_and_resources_are_xml_and_open_as_a_tree(string fileName, string element, string text)
    {
        // user, 2026-10-29: ".nuspec and .resx should open structured".
        const string xml = "Xml";
        var file = Write(fileName, text);

        Assert.Equal(xml, ViewerFor(file)?.Name);
        var model = await TreeAsync(file);
        Assert.Contains(model.Root.Children, c => c.Item.Name.StartsWith(element, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("notes.markdown")]
    public async Task Markdown_is_a_document_its_text_read_whole_by_its_Records(string fileName)
    {
        // user, 2026-10-29: "the next phase for a mark down viewer".
        const string markdown = "Markdown", title = "Usage", item = "first";
        var text = $"# {title}\n\n- {item}\n";
        var file = Write(fileName, text);
        var viewer = ViewerFor(file)!;

        using var records = RecordReader.Start(viewer.Records!, file.FullName, RecordKind.Document);
        await records.Reading;

        Assert.Equal((markdown, ViewerShow.Markdown), (viewer.Name, viewer.Show));
        var read = Assert.Single(Enumerable.Range(0, records.Count).Select(i => records[i].BaseObject));
        Assert.Equal(text.ReplaceLineEndings(), ((string)read).ReplaceLineEndings());
    }

    [Theory]
    [InlineData("ci.yaml")]
    [InlineData("compose.yml")]
    public void YAML_is_read_by_powershell_yaml_when_installed(string fileName)
    {
        // user, 2026-10-29: "Yaml files also have a struture", "is not xml".
        const string yaml = "Yaml", convert = "ConvertFrom-Yaml";
        var viewer = ViewerFor(new FileInfo(Path.Combine(_dir, fileName)))!;

        Assert.Equal(yaml, viewer.Name);
        Assert.Equal(ViewerShow.Tree, viewer.Show);
        Assert.Contains(convert, viewer.Requires);   // skipped where the module is not installed
        Assert.Contains(convert, viewer.Records, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ordered_dictionaries_and_lists_as_ConvertFrom_Yaml_writes_them_are_a_tree_in_the_files_order()
    {
        // ConvertFrom-Yaml -Ordered writes a document as an ordered dictionary, its sequences as lists.
        const string name = "Viewer", first = "name:", second = "tags:", third = "owner:";
        var file = Write("probe.yaml", string.Empty);
        var script = $"[ordered]@{{ name = '{name}'; tags = [System.Collections.Generic.List[object]]@('a', 'b'); owner = [ordered]@{{ login = 'ada' }} }}";
        using var records = RecordReader.Start(script, file.FullName, RecordKind.Document);
        var source = new RecordTreeSource(records, file.Name);
        var model = new TreeModel(source, source.Root, TreeModel.SourceOrder);

        await model.LogAsync(model.Root);

        Assert.Equal([first, second, third], model.Root.Children.Select(c => c.Item.Name)); // one document: its keys under the file
        Assert.Equal(Quote + name + Quote, model.Root.Children[0].Item.Detail);
        Assert.False(model.Root.Children[1].Item.IsLeaf); // a list opens to its elements
        Assert.False(model.Root.Children[2].Item.IsLeaf); // a mapping to its keys
        await UntilAsync(() => records.IsComplete);
        Assert.Equal("1 record", records.Status);
    }

    [Fact]
    public async Task A_broken_file_shows_its_records_then_why_it_stopped()
    {
        using var records = Reader(Write("broken.json", """[{"a":1},{"a":2},{"a":"""));

        await UntilAsync(() => records.IsComplete);

        var good = 2;
        Assert.Equal(good, records.Count);
        Assert.StartsWith($"{good} records, then: ", records.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Any_providers_items_are_a_tree_and_an_item_opens_to_its_properties()
    {
        var folder = "tables";
        var row = "row.txt";
        Directory.CreateDirectory(Path.Combine(_dir, folder));
        Write(Path.Combine(folder, row), AdaName);
        await _engine.OnUiThreadAsync(async () =>
        {
            var source = new ItemTreeSource(_engine.Session, new ProviderSpace());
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
