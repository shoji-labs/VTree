using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>
/// What the information panel shows about an item: PowerShell's own list
/// view first, then our view models, then plain properties.
/// </summary>
public sealed class ItemInfoTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public ItemInfoTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllText(Path.Combine(_dir, "sub", "notes.txt"), "hello");
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private PSObject Get(string script) => _engine.Session.InvokeCommand.InvokeScript(script).Single();

    private ItemInfo Info(string script, ListViews? views = null) =>
        ItemInfo.For(Get(script), "unused", views ?? new ListViews(_engine.Session));

    private static InfoLine LineOf(ItemInfo info, string label) => info.Lines.Single(l => l.Label == label);

    private ConsoleSpace StartSpace() => ConsoleSpace.Start(_engine.Session, tags: null, loadProfile: false);

    private InfoSections Sections() => new(_engine.Session, StartSpace);

    // The panel's lines once the item has been read, off the UI thread (they come at once without its view).
    private static async Task<IReadOnlyList<InfoLine>> ReadAsync(InfoSections sections, TreeNode cursor, TreeModel model)
    {
        sections.For(cursor, model);
        await sections.Reading!;
        return sections.For(cursor, model);
    }

    [Fact]
    public Task A_folder_shows_what_Format_List_shows() => _engine.OnUiThreadAsync(() =>
    {
        var info = Info($"Get-Item -LiteralPath '{Path.Combine(_dir, "sub")}'");

        Assert.IsType<FormatListInfo>(info);

        string[] owner = OperatingSystem.IsWindows() ? [] : ["User", "Group"];   // on Linux and macOS, after Mode
        Assert.Equal(["Name", "CreationTime", "LastWriteTime", "LastAccessTime", "Mode", .. owner, "LinkType", "Target"], info.Lines.Select(l => l.Label));
        Assert.Equal("sub", LineOf(info, "Name").Value);
        Assert.StartsWith("d", LineOf(info, "Mode").Value, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Matches("^d[r-][w-][x-]", LineOf(info, "Mode").Value);   // UnixMode (drwxr-xr-x), not Windows' flags
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_lookup_leaves_the_callers_variables_alone() => _engine.OnUiThreadAsync(() =>
    {
        // A typed variable of the caller's with a name the lookup uses (the demo's [string] $View).
        var callersText = "the callers text";
        _engine.Run($"[string] $view = '{callersText}'");

        var info = Info($"Get-Item -LiteralPath '{Path.Combine(_dir, "sub")}'");

        Assert.IsType<FormatListInfo>(info);
        Assert.Equal(callersText, _engine.Session.PSVariable.GetValue("view"));
        var lookupsOwnVariable = "data";
        Assert.Null(_engine.Session.PSVariable.Get(lookupsOwnVariable));
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_file_gets_its_own_entry_of_the_view() => _engine.OnUiThreadAsync(() =>
    {
        var info = Info($"Get-Item -LiteralPath '{Path.Combine(_dir, "sub", "notes.txt")}'");


        Assert.Contains(info.Lines, l => l.Label == "Length");
        return Task.CompletedTask;
    });

    [Fact]
    public Task Dates_have_shorter_forms_so_they_stay_on_one_line() => _engine.OnUiThreadAsync(() =>
    {
        var info = Info($"Get-Item -LiteralPath '{_dir}'");

        var created = LineOf(info, "CreationTime");
        Assert.Equal(3, created.Shorter.Count);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d$", created.Shorter[0]);
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", created.Shorter[2]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_users_own_list_view_takes_precedence() => _engine.OnUiThreadAsync(() =>
    {
        var format = Path.Combine(_dir, "thing.format.ps1xml");
        File.WriteAllText(format, """
            <Configuration><ViewDefinitions><View>
              <Name>Thing</Name><ViewSelectedBy><TypeName>Demo.Thing</TypeName></ViewSelectedBy>
              <ListControl><ListEntries><ListEntry><ListItems>
                <ListItem><Label>Shout</Label><ScriptBlock>$_.Word.ToUpper()</ScriptBlock></ListItem>
                <ListItem><PropertyName>Count</PropertyName><FormatString>N0</FormatString></ListItem>
              </ListItems></ListEntry></ListEntries></ListControl>
            </View></ViewDefinitions></Configuration>
            """);
        _engine.Run($"Update-FormatData -AppendPath '{format}'");

        var info = Info("[pscustomobject]@{ PSTypeName = 'Demo.Thing'; Word = 'hi'; Count = 12345; Hidden = 1 }");

        Assert.IsType<FormatListInfo>(info);
        Assert.Equal(["Shout", "Count"], info.Lines.Select(l => l.Label));
        Assert.Equal("HI", LineOf(info, "Shout").Value);
        Assert.Equal(12345.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), LineOf(info, "Count").Value);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Only_an_unknown_type_falls_back_to_its_properties() => _engine.OnUiThreadAsync(() =>
    {
        var info = Info("[pscustomobject]@{ Word = 'hi'; Items = 1, 2, 3; Site = 'https://example.com/x' }");

        Assert.IsType<ObjectInfo>(info);
        Assert.Equal(["Word", "Items", "Site"], info.Lines.Select(l => l.Label));
        Assert.Equal("{1, 2, 3}", LineOf(info, "Items").Value);
        Assert.Equal("https://example.com/x", LineOf(info, "Site").Link?.Uri);   // a web address is a link
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_file_system_object_is_a_link() => _engine.OnUiThreadAsync(() =>
    {
        var sub = Path.Combine(_dir, "sub");
        var info = Info($"[pscustomobject]@{{ Folder = Get-Item -LiteralPath '{sub}'; File = Get-Item -LiteralPath '{Path.Combine(sub, "notes.txt")}' }}");

        var folder = LineOf(info, "Folder");
        Assert.StartsWith("file://", folder.Link?.Uri, StringComparison.Ordinal);
        Assert.EndsWith("/sub", folder.Link!.Uri, StringComparison.Ordinal);
        Assert.True(folder.IsPath);
        Assert.EndsWith("/notes.txt", LineOf(info, "File").Link?.Uri, StringComparison.Ordinal);
        Assert.NotNull(ItemInfo.LinkFor(Get($"Get-Item -LiteralPath '{sub}'")));
        Assert.Null(ItemInfo.LinkFor(Get("Get-Item Env:\\PATH")));
        return Task.CompletedTask;
    });

    [Fact]
    public Task Text_styled_for_a_terminal_becomes_plain_text_and_keeps_its_link() => _engine.OnUiThreadAsync(() =>
    {
        var info = Info("$e = [char]27; [pscustomobject]@{ Name = \"$e[31m$e]8;;https://example.com/n$e\\red$e]8;;$e\\$e[0m\" }");

        var name = LineOf(info, "Name");
        Assert.Equal("red", name.Value);
        Assert.Equal("https://example.com/n", name.Link?.Uri);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_registry_key_shows_its_counts_and_values() => _engine.OnUiThreadAsync(() =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.CompletedTask; // only Windows has the Registry provider
        }

        var info = Info(@"Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer'");

        Assert.IsType<RegistryKeyInfo>(info);

        Assert.Equal(["Subkeys", "Values"], info.Lines.Take(2).Select(l => l.Label));
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_sections_follow_ZTW_and_link_the_current_folder() => _engine.OnUiThreadAsync(async () =>
    {
        var source = new ProviderTreeSource(_engine.Session, new ProviderSpace());
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogAsync(model.Root);
        using var sections = Sections();

        var first = sections.For(model.Root, model);
        var lines = await ReadAsync(sections, model.Root, model);

        Assert.NotNull(first.Single(l => l.IsPath).Work);                 // being read: the ring turns on the item's line
        Assert.DoesNotContain(first, l => l.Label == "CreationTime");     // nothing of the item before it is read
        Assert.Null(lines.Single(l => l.IsPath).Work);
        Assert.Equal("ITEMS *", lines[0].Label);
        Assert.Equal(InfoLineKind.Separator, lines[1].Kind);
        Assert.StartsWith("VOLUME ", lines[2].Label, StringComparison.Ordinal); // a FileSystem drive is a volume
        var path = lines.Single(l => l.Kind == InfoLineKind.Text && l.IsPath);
        Assert.Equal(_dir, path.Label);
        Assert.StartsWith("file://", path.Link?.Uri, StringComparison.Ordinal);
        Assert.Contains(lines, l => l.Label == "VOLUME Statistics");               // ZTW's DISK Statistics
        Assert.DoesNotContain(lines, l => l.Kind == InfoLineKind.Heading && l.Label.Contains("Info", StringComparison.Ordinal)); // no type names
        Assert.Contains(lines, l => l.Label == "CreationTime");
    });

    [Fact]
    public Task While_an_item_is_read_only_the_latest_one_asked_for_waits() => _engine.OnUiThreadAsync(async () =>
    {
        var source = new ProviderTreeSource(_engine.Session, new ProviderSpace());
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogAsync(model.Root);
        using var sections = Sections();
        var passed = new PSItemEntry("passed", Path.Combine(_dir, "passed"));
        var latest = new PSItemEntry("latest", Path.Combine(_dir, "latest"));

        sections.For(model.Root, model);
        var first = sections.Reading!;
        sections.For(model.Root, model, item: passed);
        var skipped = sections.Reading!;
        sections.For(model.Root, model, item: latest);
        var waiting = sections.Reading!;
        await first;
        await waiting;

        Assert.True(skipped.IsCanceled);
        Assert.True(waiting.IsCompletedSuccessfully);
    });

    [Fact]
    public Task The_volumes_statistics_add_up_the_items_the_tree_counted_in_every_logged_container() => _engine.OnUiThreadAsync(async () =>
    {
        var source = new ProviderTreeSource(_engine.Session, new ProviderSpace());
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogBranchAsync(model.Root); // the root (no items of its own) and sub (notes.txt)
        var sub = model.Root.Children.Single();
        using var sections = new InfoSections(_engine.Session, StartSpace) { LeafTotalsOf = source.TotalsOf };
        var (items, bytes) = (1L, 5L); // notes.txt: "hello"

        var lines = sections.For(sub, model).ToList();

        var statistics = lines.FindIndex(l => l.Label == "VOLUME Statistics");
        Assert.True(statistics > 0, string.Join(" | ", lines.Select(l => l.Label)));
        Assert.Equal(new LeafTotals(items, bytes), source.TotalsOf(sub.Item.Path));
        string Value(string heading, string label) => lines.Skip(lines.FindIndex(l => l.Label == heading)).First(l => l.Label == label).Value;
        Assert.Equal($"{items}", Value("Logged", "Items"));
        Assert.Equal($"{bytes}", Value("Logged", "Bytes"));
        Assert.Equal($"{items}", Value("Current Container", "Items")); // the cursor's container, counted by the tree
    });

    [Fact]
    public Task A_drive_without_free_space_says_its_provider_and_no_Available() => _engine.OnUiThreadAsync(async () =>
    {
        const string env = "Env:\\";
        var source = new ProviderTreeSource(_engine.Session, new ProviderSpace());
        var model = new TreeModel(source, source.ItemFor(env));
        await model.LogAsync(model.Root);
        using var sections = Sections();

        var lines = await ReadAsync(sections, model.Root, model);

        Assert.Contains(lines, l => l.Label == "CONTAINER Env:Environment");      // not its description, a sentence
        Assert.DoesNotContain(lines, l => l.Label.Contains("Available", StringComparison.Ordinal));
    });
}
