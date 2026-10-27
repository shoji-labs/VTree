using System.Globalization;
using PwrZTree.Terminal;

namespace PwrZTree.Widgets.Tests;

/// <summary>The file window: ZTW's four formats, column-major columns, and loading.</summary>
public class FileListTests
{
    private sealed class Source(Func<string, IReadOnlyList<FileEntry>> files) : IFileSource
    {
        public TaskCompletionSource? Gate { get; set; }

        public async Task<IReadOnlyList<FileEntry>> GetFilesAsync(string container, CancellationToken cancellationToken)
        {
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return files(container);
        }
    }

    private static FileEntry File(string name, long length = 1234, string attributes = "-a---") =>
        new(name, @"Z:\" + name) { Length = length, Attributes = attributes, Modified = new DateTime(2026, 9, 26, 18, 0, 0) };

    private static (FileListModel Model, FileListView View, Surface Surface, Screen Screen) Make(int height, int width, params FileEntry[] entries)
    {
        var model = new FileListModel(new Source(_ => entries));
        model.LoadAsync("Z:\\").GetAwaiter().GetResult();
        var screen = new Screen(height, width, new UiThread());
        var view = screen.Add(new FileListView(model) { Bounds = new Rect(0, 0, height, width) });
        return (model, view, new Surface(height, width), screen);
    }

    private static string Row(Surface s, int row) => s.RowText(row).TrimEnd();

    [Fact]
    public async Task Reloading_reads_the_same_containers_again()
    {
        var reads = new List<string>();
        var listed = new List<FileEntry> { File("a.txt") };
        var model = new FileListModel(new Source(container => { reads.Add(container); return listed.ToList(); }));
        string[] containers = [@"Z:\one", @"Z:\two"];
        await model.LoadAsync(containers, FileScope.Branch);
        listed.Add(File("b.txt"));

        await model.ReloadAsync();

        Assert.Equal([.. containers, .. containers], reads);
        Assert.Equal(FileScope.Branch, model.Scope);
        var each = 2;
        Assert.Equal(each * containers.Length, model.Entries.Count);
    }

    [Fact]
    public void Names_split_at_the_extension_and_dotfiles_have_none()
    {
        Assert.Equal(("notes", ".log"), (File("notes.log").Stem, File("notes.log").Extension));
        Assert.Equal((".gitignore", ""), (File(".gitignore").Stem, File(".gitignore").Extension));
        Assert.Equal(("LICENSE", ""), (File("LICENSE").Stem, File("LICENSE").Extension));
        Assert.Equal(("archive.tar", ".gz"), (File("archive.tar.gz").Stem, File("archive.tar.gz").Extension));
    }

    [Fact]
    public void Name_format_fills_columns_top_to_bottom()
    {
        var entries = Enumerable.Range(1, 7).Select(i => File($"file{i}.txt")).ToArray();
        var (_, view, s, screen) = Make(3, 60, entries);

        screen.Render(s);

        // Each entry: gutter, 18 cells of name, the extension; 3 spaces between columns.
        Assert.Equal(" file1             .txt    file4             .txt", Row(s, 0));
        Assert.Equal(" file2             .txt    file5             .txt", Row(s, 1));
        Assert.Equal(2, view.Columns);   // a third does not fit in 60 cells: file7 is off screen
        Assert.Equal(6, view.PageSize);
    }

    [Fact]
    public void Right_moves_a_whole_column_and_scrolls_by_columns()
    {
        var entries = Enumerable.Range(1, 10).Select(i => File($"f{i:D2}.txt")).ToArray();
        var (_, view, _, _) = Make(3, 30, entries);   // one column of 3 fits

        view.MoveBy(1);
        Assert.True(view.MoveColumn(1));
        Assert.Equal(4, view.Cursor);                 // item 2 → item 5
        Assert.Equal(3, view.Top);                    // the second column is now the first on screen
        view.MoveTo(9);
        Assert.False(view.MoveColumn(1));             // already in the last column
        Assert.Equal(9, view.Top);
    }

    [Fact]
    public void Name_size_shows_size_with_separators_and_attributes()
    {
        var (_, view, s, screen) = Make(2, 60, File("deploy.ps1", 1563, ".a.."));
        view.Format = FileListFormat.NameSize;

        screen.Render(s);

        var size = 1563.ToString("N0", CultureInfo.CurrentCulture);
        Assert.Equal(" deploy                 .ps1" + new string(' ', 1 + 13 - size.Length) + size + " .a..", Row(s, 0));
    }

    [Fact]
    public void Details_is_one_column_with_date_and_time()
    {
        var (_, view, s, screen) = Make(2, 70, File("deploy.ps1", 1563, ".a.."));
        view.Format = FileListFormat.Details;

        screen.Render(s);

        Assert.EndsWith(".a.. 2026-09-26  6:00:00 pm", Row(s, 0), StringComparison.Ordinal);
        Assert.StartsWith(" deploy", Row(s, 0), StringComparison.Ordinal);
        Assert.Equal(1, view.Columns);
    }

    [Fact]
    public void Details_keeps_the_extension_and_size_beside_the_longest_name_in_a_wide_window()
    {
        const int wide = 160;
        const string longest = "release-notes";
        var (_, view, s, screen) = Make(3, wide, File(longest + ".md", 1563, ".a.."), File("a.txt", 7, ".a.."));
        view.Format = FileListFormat.Details;

        screen.Render(s);

        var extensionColumn = 1 + longest.Length;               // the gutter, then the longest name
        string[] rows = [Row(s, 0), Row(s, 1)];                  // sorted by name: a.txt first
        Assert.Equal(extensionColumn, rows.Single(r => r.Contains(".md", StringComparison.Ordinal)).IndexOf(".md", StringComparison.Ordinal));
        Assert.Equal(extensionColumn, rows.Single(r => r.Contains(".txt", StringComparison.Ordinal)).IndexOf(".txt", StringComparison.Ordinal));
        Assert.All(rows, r => Assert.True(r.Length < wide / 2, "the fields stay together, not spread over the window"));
    }

    [Fact]
    public void Long_name_keeps_the_extension_on_the_name_and_cycling_returns_to_name()
    {
        var (_, view, s, screen) = Make(2, 40, File("deploy.ps1"));
        view.CycleFormat();
        view.CycleFormat();
        view.CycleFormat();

        screen.Render(s);

        Assert.Equal(FileListFormat.LongName, view.Format);
        Assert.Equal(" deploy.ps1", Row(s, 0));
        view.CycleFormat();
        Assert.Equal(FileListFormat.Name, view.Format);
    }

    [Fact]
    public void Values_take_the_place_of_sizes()
    {
        var (_, view, s, screen) = Make(2, 60, new FileEntry("PATH", @"Env:\PATH") { Value = @"C:\bin;C:\tools" });
        view.Format = FileListFormat.NameSize;

        screen.Render(s);

        // A provider with values and no sizes: one column, the value after the name.
        Assert.Equal(" PATH".PadRight(29) + @"C:\bin;C:\tools", Row(s, 0));
        Assert.Equal(1, view.Columns);
    }

    [Fact]
    public void The_cursor_bar_and_links_are_drawn()
    {
        var link = new Hyperlink(new Uri("file://host/Z:/a.txt"));
        var (_, view, s, screen) = Make(2, 30, File("a.txt"), File("b.txt"));
        view.Links = e => e.Name == "a.txt" ? link : null;

        screen.Render(s);

        Assert.Equal(view.Colors.Highlight.Background, s.StyleAt(0, 1).Background);
        Assert.Equal(link, s.LinkAt(0, 1));
        Assert.Null(s.LinkAt(1, 1));
    }

    [Fact]
    public async Task Empty_loading_and_failed_lists_say_so()
    {
        var (model, _, s, screen) = Make(1, 30);
        screen.Render(s);
        Assert.Equal(" No files", Row(s, 0));

        model.Clear();
        screen.Render(s);
        Assert.Equal(" Not logged", Row(s, 0));

        var failing = new FileListModel(new Source(_ => throw new UnauthorizedAccessException("Access denied!")));
        await failing.LoadAsync("Z:\\");
        Assert.Equal(FileListState.Failed, failing.State);
        Assert.Equal("Access denied!", failing.Error?.Message);
    }

    [Fact]
    public async Task A_later_load_wins_over_one_still_reading()
    {
        var source = new Source(path => [File(path.Trim('\\', ':') + ".txt")]) { Gate = new TaskCompletionSource() };
        var model = new FileListModel(source);

        var first = model.LoadAsync("A:\\");
        source.Gate = null;
        await model.LoadAsync("B:\\");
        await first;

        Assert.Equal("B:\\", model.Container);
        Assert.Equal("B.txt", Assert.Single(model.Entries).Name);
    }

    [Fact]
    public async Task Sorting_by_extension_size_and_descending()
    {
        var model = new FileListModel(new Source(_ => [File("b.log", 5), File("a.txt", 50), File("c.ini", 500)]));
        await model.LoadAsync("Z:\\");
        Assert.Equal(["a.txt", "b.log", "c.ini"], model.Entries.Select(e => e.Name));

        model.SetSort(FileSort.Extension);
        Assert.Equal(["c.ini", "b.log", "a.txt"], model.Entries.Select(e => e.Name));

        model.SetSort(FileSort.Size, descending: true);
        Assert.Equal(["c.ini", "a.txt", "b.log"], model.Entries.Select(e => e.Name));
        Assert.Equal(555, model.Bytes);
    }

    private static (FileListModel Model, FileListView View, FileTags Tags, Screen Screen) Tagging(params FileEntry[] entries)
    {
        var (model, view, _, screen) = Make(4, 40, entries);
        var tags = new FileTags();
        model.Tags = tags;
        _ = new FileListController(view);
        screen.Focus.Focus(view);
        return (model, view, tags, screen);
    }

    private static string[] TaggedNames(FileListModel model) => [.. model.Tagged.Select(e => e.Name)];

    [Fact]
    public void T_and_U_tag_and_untag_the_current_item_and_move_down()
    {
        var (model, view, _, screen) = Tagging(File("a.txt"), File("b.txt"), File("c.txt"));

        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'T'));
        Assert.Equal(["a.txt", "b.txt"], TaggedNames(model));
        Assert.Equal(2, view.Cursor);

        view.MoveTo(0);
        screen.Dispatch(new KeyInput(KeyCode.Character, 'u'));
        Assert.Equal(["b.txt"], TaggedNames(model));
        Assert.Equal(1, view.Cursor);
    }

    [Fact]
    public void Space_flips_the_current_tag_and_moves_down()
    {
        var (model, view, _, screen) = Tagging(File("a.txt"), File("b.txt"));

        screen.Dispatch(new KeyInput(KeyCode.Character, ' '));
        Assert.Equal(["a.txt"], TaggedNames(model));
        Assert.Equal(1, view.Cursor);

        view.MoveTo(0);
        screen.Dispatch(new KeyInput(KeyCode.Character, ' '));
        Assert.Empty(TaggedNames(model));
    }

    [Fact]
    public void Ctrl_T_tags_the_whole_list_Ctrl_U_untags_it_and_Ctrl_I_inverts_it()
    {
        var (model, _, _, screen) = Tagging(File("a.txt", 10), File("b.txt", 20), File("c.txt", 30));

        screen.Dispatch(new KeyInput(KeyCode.Character, 't', KeyModifiers.Control));
        Assert.Equal(3, model.TaggedCount);
        Assert.Equal(60, model.TaggedBytes);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'u', KeyModifiers.Control));
        Assert.Equal(0, model.TaggedCount);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'i'));   // a.txt, then down
        screen.Dispatch(new KeyInput(KeyCode.Character, 'i', KeyModifiers.Control));
        Assert.Equal(["b.txt", "c.txt"], TaggedNames(model));
    }

    [Fact]
    public void A_tagged_item_has_the_diamond_in_the_gutter_and_the_bar_covers_it()
    {
        var (model, view, _, screen) = Tagging(File("a.txt"), File("b.txt"));
        model.SetTagged(model.Entries, tagged: true);
        var s = new Surface(4, 40);

        screen.Render(s);

        Assert.Equal("♦a", s.RowText(0)[..2]);
        Assert.Equal(view.Colors.Highlight.Background, s.StyleAt(0, 0).Background);   // on the cursor's row, in the bar
        Assert.Equal("♦b", s.RowText(1)[..2]);
        Assert.Equal(view.Colors.Tag.Foreground, s.StyleAt(1, 0).Foreground);
    }

    [Fact]
    public void Tags_changed_elsewhere_raise_Changed_and_show_on_the_next_frame()
    {
        var (model, _, tags, screen) = Tagging(File("a.txt"), File("b.txt"));
        var changes = 0;
        tags.Changed += (_, _) => changes++;

        tags.SetTagged([model.Entries[1]], tagged: true);   // as `$Tagged = ...` at the prompt
        tags.SetTagged([model.Entries[1]], tagged: true);   // no change: no event
        var s = new Surface(4, 40);
        screen.Render(s);

        Assert.Equal(1, changes);
        Assert.Equal('♦', s.RowText(1)[0]);
        Assert.Equal(' ', s.RowText(0)[0]);
    }

    [Fact]
    public void Without_a_tag_set_the_tag_keys_do_nothing()
    {
        var (model, view, _, screen) = Make(4, 40, File("a.txt"), File("b.txt"));
        _ = new FileListController(view);
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));

        Assert.Equal(0, model.TaggedCount);
        Assert.Equal(0, view.Cursor);
    }
}
