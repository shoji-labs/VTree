using System.Globalization;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The item list: ZTW's four formats, column-major columns, and reading a viewport at a time.</summary>
public class PSItemListTests
{
    private sealed class Source(Func<string, IReadOnlyList<PSItemEntry>> files) : IPSItemSource
    {
        public TaskCompletionSource? Gate { get; set; }

        public async Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken)
        {
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return files(container);
        }
    }

    private static PSItemEntry Item(string name, long length = 1234, string attributes = "-a---") =>
        new(name, @"Z:\" + name) { Length = length, Attributes = attributes, Modified = new DateTime(2026, 9, 26, 18, 0, 0) };

    private static (PSItemListModel Model, PSItemListView View, Surface Surface, Screen Screen) Make(int height, int width, params PSItemEntry[] entries)
    {
        var model = new PSItemListModel(new Source(_ => entries));
        model.LoadAsync("Z:\\").GetAwaiter().GetResult();
        var screen = new Screen(height, width, new UiThread());
        var view = screen.Add(new PSItemListView(model) { Bounds = new Rect(0, 0, height, width) });
        return (model, view, new Surface(height, width), screen);
    }

    private static string Row(Surface s, int row) => s.RowText(row).TrimEnd();

    // A container of `count` items that records every viewport asked for (skip, take), as Select-Object -Skip -First cuts it.
    private sealed class ViewportSource(int count) : IPSItemSource
    {
        public List<(int Skip, int Take)> Viewports { get; } = [];

        public Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken) =>
            GetPSItemsAsync(container, 0, int.MaxValue, cancellationToken);

        public Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, int skip, int take, CancellationToken cancellationToken)
        {
            lock (Viewports)
            {
                Viewports.Add((skip, take));
            }

            var available = Math.Max(0, count - skip);
            IReadOnlyList<PSItemEntry> viewport = [.. Enumerable.Range(skip, Math.Min(take, available)).Select(i => Item($"item{i:d6}.txt"))];
            return Task.FromResult(viewport);
        }
    }

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }

        Assert.True(condition(), "the list never got there");
    }

    [Fact]
    public async Task A_container_is_read_a_window_at_a_time_from_where_the_view_is()
    {
        var count = 10_000;
        var (top, size) = (150, 50);
        var source = new ViewportSource(count);
        var model = new PSItemListModel(source);

        await model.LoadAsync(@"Z:\big");
        var first = model.Entries.Count;
        model.SetViewport(top, size); // the view nears the end of what is read
        await UntilAsync(() => model.Entries.Count > first);

        Assert.Equal(PSItemListModel.FirstViewport, first); // only the first viewport, not the container
        Assert.Equal((0, PSItemListModel.FirstViewport), source.Viewports[0]);
        Assert.Equal(first, source.Viewports[1].Skip); // the next viewport starts where the read ended
        Assert.False(model.IsComplete);
        Assert.True(model.Entries.Count < count);
    }

    [Fact]
    public async Task Everything_is_read_when_the_whole_list_is_needed()
    {
        var count = 1_000;
        var completed = new PSItemListModel(new ViewportSource(count));
        var byDate = new PSItemListModel(new ViewportSource(count));

        await completed.LoadAsync(@"Z:\big");
        await completed.CompleteAsync(); // End, tagging every item
        await byDate.LoadAsync(@"Z:\big");
        byDate.SetSort(PSItemSort.Date); // a sort by anything but the name needs every item
        await UntilAsync(() => byDate.IsComplete);

        Assert.True(completed.IsComplete);
        Assert.Equal(count, completed.Entries.Count);
        Assert.Equal(count, byDate.Entries.Count);
    }

    [Fact]
    public async Task Reloading_reads_the_same_containers_again()
    {
        var reads = new List<string>();
        var listed = new List<PSItemEntry> { Item("a.txt") };
        var model = new PSItemListModel(new Source(container => { reads.Add(container); return listed.ToList(); }));
        string[] containers = [@"Z:\one", @"Z:\two"];
        await model.LoadAsync(containers, PSItemScope.Branch);
        listed.Add(Item("b.txt"));

        await model.ReloadAsync();

        Assert.Equal([.. containers, .. containers], reads);
        Assert.Equal(PSItemScope.Branch, model.Scope);
        var each = 2;
        Assert.Equal(each * containers.Length, model.Entries.Count);
    }

    [Fact]
    public void Names_split_at_the_extension_and_dotfiles_have_none()
    {
        Assert.Equal(("notes", ".log"), (Item("notes.log").Stem, Item("notes.log").Extension));
        Assert.Equal((".gitignore", ""), (Item(".gitignore").Stem, Item(".gitignore").Extension));
        Assert.Equal(("LICENSE", ""), (Item("LICENSE").Stem, Item("LICENSE").Extension));
        Assert.Equal(("archive.tar", ".gz"), (Item("archive.tar.gz").Stem, Item("archive.tar.gz").Extension));
    }

    [Fact]
    public void Name_format_fills_columns_top_to_bottom()
    {
        var entries = Enumerable.Range(1, 7).Select(i => Item($"file{i}.txt")).ToArray();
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
        var entries = Enumerable.Range(1, 10).Select(i => Item($"f{i:D2}.txt")).ToArray();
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
        var (_, view, s, screen) = Make(2, 60, Item("deploy.ps1", 1563, ".a.."));
        view.Format = PSItemListFormat.NameSize;

        screen.Render(s);

        var size = 1563.ToString("N0", CultureInfo.CurrentCulture);
        Assert.Equal(" deploy                 .ps1" + new string(' ', 1 + 13 - size.Length) + size + " .a..", Row(s, 0));
    }

    [Fact]
    public void Details_is_one_column_with_date_and_time()
    {
        var (_, view, s, screen) = Make(2, 70, Item("deploy.ps1", 1563, ".a.."));
        view.Format = PSItemListFormat.Details;

        screen.Render(s);

        Assert.EndsWith(".a.. 2026-09-26  6:00:00 pm", Row(s, 0), StringComparison.Ordinal);
        Assert.StartsWith(" deploy", Row(s, 0), StringComparison.Ordinal);
        Assert.Equal(1, view.Columns);
    }

    [Fact]
    public void Details_puts_the_extension_size_and_date_against_the_right_edge_as_ZTW()
    {
        const int wide = 160;
        const string name = "release-notes", longer = "a-much-longer-name-read-later";
        var (model, view, s, screen) = Make(3, wide, Item(name + ".md", 1563, ".a.."), Item("a.txt", 7, ".a.."));
        view.Format = PSItemListFormat.Details;

        screen.Render(s);
        string[] rows = [Row(s, 0), Row(s, 1)];                  // sorted by name: a.txt first
        var extensionColumn = rows[1].IndexOf(".md", StringComparison.Ordinal);
        var before = model.Entries.Count;
        var (_, view2, s2, screen2) = Make(3, wide, Item(name + ".md", 1563, ".a.."), Item("a.txt", 7, ".a.."), Item(longer + ".log", 9, ".a.."));
        view2.Format = PSItemListFormat.Details;
        screen2.Render(s2);
        var withLonger = Enumerable.Range(0, before + 1).Select(r => Row(s2, r)).Single(r => r.Contains(".md", StringComparison.Ordinal));

        Assert.Equal(extensionColumn, rows[0].IndexOf(".txt", StringComparison.Ordinal)); // one column for every row
        Assert.True(extensionColumn > wide / 2, rows[1]);                                  // in the block at the right edge
        Assert.Equal(extensionColumn, withLonger.IndexOf(".md", StringComparison.Ordinal)); // a longer name moves nothing
    }

    [Fact]
    public void A_size_wider_than_the_column_widens_it_instead_of_running_into_the_extension()
    {
        const int wide = 120;
        const long huge = 40_216_813_568;                      // a hibernation file: 14 cells with separators
        var (_, view, s, screen) = Make(3, wide, Item("hiberfil.sys", huge, "-a-hs"), Item("a.txt", 7, "-a---"));
        view.Format = PSItemListFormat.NameSize;

        screen.Render(s);

        var row = s.RowText(0).Contains("hiberfil", StringComparison.Ordinal) ? s.RowText(0) : s.RowText(1);
        var size = huge.ToString("N0", CultureInfo.CurrentCulture);
        var extensionEnd = row.IndexOf(".sys", StringComparison.Ordinal) + ".sys".Length;
        Assert.True(row.IndexOf(size, StringComparison.Ordinal) > extensionEnd, row); // a space at least between them
    }

    [Fact]
    public void Long_name_keeps_the_extension_on_the_name_and_cycling_returns_to_name()
    {
        var (_, view, s, screen) = Make(2, 40, Item("deploy.ps1"));
        view.CycleFormat();
        view.CycleFormat();
        view.CycleFormat();

        screen.Render(s);

        Assert.Equal(PSItemListFormat.LongName, view.Format);
        Assert.Equal(" deploy.ps1", Row(s, 0));
        view.CycleFormat();
        Assert.Equal(PSItemListFormat.Name, view.Format);
    }

    [Fact]
    public void Values_take_the_place_of_sizes()
    {
        var (_, view, s, screen) = Make(2, 60, new PSItemEntry("PATH", @"Env:\PATH") { Value = @"C:\bin;C:\tools" });
        view.Format = PSItemListFormat.NameSize;

        screen.Render(s);

        // A provider with values and no sizes: one column, the value after the name.
        Assert.Equal(" PATH".PadRight(29) + @"C:\bin;C:\tools", Row(s, 0));
        Assert.Equal(1, view.Columns);
    }

    [Fact]
    public void The_cursor_bar_and_links_are_drawn()
    {
        var link = new Hyperlink(new Uri("file://host/Z:/a.txt"));
        var (_, view, s, screen) = Make(2, 30, Item("a.txt"), Item("b.txt"));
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
        Assert.Equal(" No items", Row(s, 0));

        model.Clear();
        screen.Render(s);
        Assert.Equal(" Not logged", Row(s, 0));

        var failing = new PSItemListModel(new Source(_ => throw new UnauthorizedAccessException("Access denied!")));
        await failing.LoadAsync("Z:\\");
        Assert.Equal(PSItemListState.Failed, failing.State);
        Assert.Equal("Access denied!", failing.Error?.Message);
    }

    [Fact]
    public async Task A_later_load_wins_over_one_still_reading()
    {
        var source = new Source(path => [Item(path.Trim('\\', ':') + ".txt")]) { Gate = new TaskCompletionSource() };
        var model = new PSItemListModel(source);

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
        var model = new PSItemListModel(new Source(_ => [Item("b.log", 5), Item("a.txt", 50), Item("c.ini", 500)]));
        await model.LoadAsync("Z:\\");
        Assert.Equal(["a.txt", "b.log", "c.ini"], model.Entries.Select(e => e.Name));

        model.SetSort(PSItemSort.Extension);
        Assert.Equal(["c.ini", "b.log", "a.txt"], model.Entries.Select(e => e.Name));

        model.SetSort(PSItemSort.Size, descending: true);
        Assert.Equal(["c.ini", "a.txt", "b.log"], model.Entries.Select(e => e.Name));
        Assert.Equal(555, model.Bytes);
    }

    [Fact]
    public void Shift_and_a_letter_or_a_digit_go_to_the_next_item_starting_with_it_round_to_the_top_and_tag_nothing()
    {
        var first = "build.log";
        var second = "Backup.zip";
        var other = "notes.txt";
        var numbered = "2026.csv";
        var (model, view, _, screen) = Tagging(Item(first), Item(other), Item(second), Item(numbered));
        var letter = new KeyInput(KeyCode.Character, 'B');
        var digit = new KeyInput(KeyCode.Character, '2');
        var missing = new KeyInput(KeyCode.Character, 'Q');

        var startingWithLetter = new List<string>(); // in the list's order, whatever the sort
        var otherAt = -1;
        for (var i = 0; i < model.Entries.Count; i++)
        {
            var name = model.Entries[i].Name;
            otherAt = name == other ? i : otherAt;
            if (name.StartsWith(letter.Character.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                startingWithLetter.Add(name);
            }
        }

        view.MoveTo(otherAt); // the last by name: the letter goes round to the top

        screen.Dispatch(letter);
        var afterFirst = view.Current?.Name;
        screen.Dispatch(letter);
        var afterSecond = view.Current?.Name;
        screen.Dispatch(digit);
        var afterDigit = view.Current?.Name;
        screen.Dispatch(missing);

        Assert.Equivalent(new[] { first, second }, startingWithLetter); // both, in either case
        Assert.Equal(startingWithLetter[0], afterFirst);
        Assert.Equal(startingWithLetter[1], afterSecond);
        Assert.Equal(numbered, afterDigit);
        Assert.Equal(numbered, view.Current?.Name); // nothing starts with the missing letter: it stays
        Assert.Empty(TaggedNames(model));
    }

    private static (PSItemListModel Model, PSItemListView View, PSItemTags Tags, Screen Screen) Tagging(params PSItemEntry[] entries)
    {
        var (model, view, _, screen) = Make(4, 40, entries);
        var tags = new PSItemTags();
        model.Tags = tags;
        _ = new PSItemListController(view);
        screen.Focus.Focus(view);
        return (model, view, tags, screen);
    }

    private static string[] TaggedNames(PSItemListModel model) => [.. model.Tagged.Select(e => e.Name)];

    [Fact]
    public void T_and_U_tag_and_untag_the_current_item_and_move_down()
    {
        var (model, view, _, screen) = Tagging(Item("a.txt"), Item("b.txt"), Item("c.txt"));

        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));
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
        var (model, view, _, screen) = Tagging(Item("a.txt"), Item("b.txt"));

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
        var (model, _, _, screen) = Tagging(Item("a.txt", 10), Item("b.txt", 20), Item("c.txt", 30));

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
        var (model, view, _, screen) = Tagging(Item("a.txt"), Item("b.txt"));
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
        var (model, _, tags, screen) = Tagging(Item("a.txt"), Item("b.txt"));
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
        var (model, view, _, screen) = Make(4, 40, Item("a.txt"), Item("b.txt"));
        _ = new PSItemListController(view);
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));

        Assert.Equal(0, model.TaggedCount);
        Assert.Equal(0, view.Cursor);
    }
}
