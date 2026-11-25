using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>A source backed by a dictionary; loads can be held open, and paths can fail.</summary>
internal sealed class FakeTreeSource : ITreeSource
{
    private readonly Dictionary<string, string[]> _children = new(StringComparer.Ordinal);

    public Dictionary<string, TaskCompletionSource<bool>> Gates { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Exception> Failures { get; } = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    /// <summary>Items of another root shown as children of a path of this one (an archive opened in the tree).</summary>
    public Dictionary<string, TreeItem> Grafts { get; } = new(StringComparer.Ordinal);

    /// <summary>Children by path; names are the last segment.</summary>
    public FakeTreeSource Dir(string path, params string[] children)
    {
        _children[path] = children;
        return this;
    }

    public static TreeItem Item(string path) => new(path.Contains('/', StringComparison.Ordinal) ? path[(path.LastIndexOf('/') + 1)..] : path, path);

    public async Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        Calls.Add(parent.Path);
        if (Gates.TryGetValue(parent.Path, out var gate))
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (Failures.TryGetValue(parent.Path, out var failure))
        {
            throw failure;
        }

        List<TreeItem> items = _children.TryGetValue(parent.Path, out var names)
            ? names.Select(n => Item($"{parent.Path}/{n}")).ToList()
            : [];
        if (Grafts.TryGetValue(parent.Path, out var graft))
        {
            items.Add(graft);
        }

        return items;
    }
}

/// <summary>The tree Model: logging, re-logging, releasing, collapsing.</summary>
public class TreeModelTests
{
    private static FakeTreeSource Sample() => new FakeTreeSource()
        .Dir("Z:", "src", "archive", ".config", "build")
        .Dir("Z:/archive", "2025", "2024")
        .Dir("Z:/build", "bin")
        .Dir("Z:/build/bin", "Release", "Debug");

    [Fact]
    public async Task Logging_reads_children_sorted_by_name()
    {
        var model = new TreeModel(Sample(), FakeTreeSource.Item("Z:"));
        Assert.Equal(NodeState.Unlogged, model.Root.State);

        await model.LogAsync(model.Root);

        Assert.Equal(NodeState.Logged, model.Root.State);
        Assert.Equal([".config", "archive", "build", "src"], model.Root.Children.Select(c => c.Item.Name));
        Assert.All(model.Root.Children, c => Assert.Equal(NodeState.Unlogged, c.State));
        Assert.Equal(5, model.Rows.Count);
    }

    [Fact]
    public async Task Logging_a_branch_reads_every_level()
    {
        var model = new TreeModel(Sample(), FakeTreeSource.Item("Z:"));
        await model.LogBranchAsync(model.Root);
        Assert.Equal(
            ["Z:", ".config", "archive", "2024", "2025", "build", "bin", "Debug", "Release", "src"],
            model.Rows.Select(r => r.Item.Name));
    }

    [Fact]
    public async Task Revealing_a_path_logs_only_the_way_to_it()
    {
        var source = Sample();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));

        var node = await model.RevealAsync("Z:/BUILD/bin/", StringComparison.OrdinalIgnoreCase);

        Assert.Equal("Z:/build/bin", node.Item.Path);
        Assert.Equal(["Z:", "Z:/build"], source.Calls); // not archive, not bin's children
        Assert.Contains(node, model.Rows);
    }

    [Fact]
    public async Task Revealing_a_path_of_another_root_starts_at_its_node_already_in_the_tree()
    {
        const string host = "Z:/build";          // the container the archive's file is in
        const string archiveRoot = "pack:";      // the archive, mounted as a drive of its own
        const string inside = "pack:/lib/net10"; // a container two levels inside it
        var source = Sample().Dir(archiveRoot, "lib").Dir("pack:/lib", "net10");
        source.Grafts[host] = new TreeItem("pack.zip", archiveRoot);
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));

        // Not in the tree yet: nothing is on the way, so the root is as far as it gets.
        Assert.Same(model.Root, await model.RevealAsync(inside, StringComparison.Ordinal));

        var hostNode = await model.RevealAsync(host, StringComparison.Ordinal);
        await model.LogAsync(hostNode);
        var node = await model.RevealAsync(inside, StringComparison.Ordinal);

        Assert.Equal(inside, node.Item.Path);
        Assert.Equal(["Z:", "build", "pack.zip", "lib", "net10"], Ancestry(node));
    }

    // The names from the root down to a node.
    private static List<string> Ancestry(TreeNode node)
    {
        var names = new List<string>();
        for (TreeNode? at = node; at is not null; at = at.Parent)
        {
            names.Insert(0, at.Item.Name);
        }

        return names;
    }

    [Fact]
    public async Task Revealing_a_missing_or_unreadable_path_stops_at_the_nearest_ancestor()
    {
        var source = Sample();
        source.Failures["Z:/archive"] = new UnauthorizedAccessException("denied");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));

        Assert.Equal("Z:/build", (await model.RevealAsync("Z:/build/nope", StringComparison.Ordinal)).Item.Path);
        Assert.Equal("Z:/archive", (await model.RevealAsync("Z:/archive/2024", StringComparison.Ordinal)).Item.Path);
        Assert.Same(model.Root, await model.RevealAsync("Z:/Build", StringComparison.Ordinal)); // case counts here
        Assert.Same(model.Root, await model.RevealAsync("Z:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Relogging_keeps_the_subtrees_of_children_that_still_exist()
    {
        var source = Sample();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogBranchAsync(model.Root);
        var build = model.Find("Z:/build")!;

        source.Dir("Z:", "build", "new");                 // archive, src, .config gone
        await model.LogAsync(model.Root);

        Assert.Equal(["build", "new"], model.Root.Children.Select(c => c.Item.Name));
        Assert.Same(build, model.Root.Children[0]);
        Assert.Equal(NodeState.Logged, build.State);      // its subtree survived
        Assert.Null(model.Find("Z:/archive"));
    }

    [Fact]
    public async Task A_running_load_is_shared_and_shows_as_loading()
    {
        var source = Sample();
        var gate = source.Gates["Z:"] = new TaskCompletionSource<bool>();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));

        var first = model.LogAsync(model.Root);
        var second = model.LogAsync(model.Root);
        Assert.Same(first, second);
        Assert.Equal(NodeState.Loading, model.Root.State);
        Assert.Equal(TreeMarker.Unlogged, model.Root.Marker);

        gate.SetResult(true);
        await first;
        Assert.Single(source.Calls);
        Assert.Equal(NodeState.Logged, model.Root.State);
    }

    [Fact]
    public async Task A_refresh_during_a_load_reads_once_more_afterwards()
    {
        var source = Sample();
        var gate = source.Gates["Z:"] = new TaskCompletionSource<bool>();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        var load = model.LogAsync(model.Root);

        var refresh = model.RefreshAsync(model.Root);
        Assert.Same(refresh, model.RefreshAsync(model.Root));  // requests meanwhile share the extra read
        source.Dir("Z:", "src", "new");                        // changed while the first read ran
        gate.SetResult(true);
        await load;
        await refresh;

        Assert.Equal(["Z:", "Z:"], source.Calls);
        Assert.Equal(["new", "src"], model.Root.Children.Select(c => c.Item.Name));
    }

    [Fact]
    public async Task Refreshing_rereads_a_logged_node_and_leaves_an_unlogged_one_alone()
    {
        var source = Sample();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        var archive = model.Find("Z:/archive")!;

        source.Dir("Z:", "archive", "new");
        await model.RefreshAsync(model.Root);
        await model.RefreshAsync(archive);

        Assert.Equal(["archive", "new"], model.Root.Children.Select(c => c.Item.Name));
        Assert.Same(archive, model.Root.Children[0]);
        Assert.Equal(NodeState.Unlogged, archive.State);
        Assert.DoesNotContain("Z:/archive", source.Calls);
    }

    [Fact]
    public async Task Failures_are_recorded_on_the_node_not_thrown()
    {
        var source = Sample();
        source.Failures["Z:/build"] = new UnauthorizedAccessException("denied");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        var build = model.Find("Z:/build")!;

        await model.LogAsync(build);

        Assert.IsType<UnauthorizedAccessException>(build.Error);
        Assert.Equal(NodeState.Unlogged, build.State);

        source.Failures.Clear();
        await model.LogAsync(build);
        Assert.Null(build.Error);
        Assert.Equal(NodeState.Logged, build.State);
    }

    [Fact]
    public async Task Release_drops_the_branch_and_cancels_its_loads()
    {
        var source = Sample();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        var build = model.Find("Z:/build")!;
        await model.LogAsync(build);
        var bin = build.Children[0];
        var gate = source.Gates["Z:/build/bin"] = new TaskCompletionSource<bool>();
        var loading = model.LogAsync(bin);

        model.Release(build);
        await loading;                                     // cancelled quietly

        Assert.Equal(NodeState.Unlogged, build.State);
        Assert.Empty(build.Children);
        Assert.Equal(TreeMarker.Unlogged, build.Marker);
        Assert.False(gate.Task.IsCompleted);
        Assert.Equal(NodeState.Loading, bin.State);        // detached node: never applied
    }

    [Fact]
    public async Task Collapsing_hides_children_without_releasing_them()
    {
        var model = new TreeModel(Sample(), FakeTreeSource.Item("Z:"));
        await model.LogBranchAsync(model.Root);
        var archive = model.Find("Z:/archive")!;
        var changes = new List<TreeChange>();
        model.Changed += (_, e) => changes.Add(e.Change);

        model.SetCollapsed(archive, true);

        Assert.DoesNotContain(model.Rows, r => r.Parent == archive);
        Assert.Equal(2, archive.Children.Count);
        Assert.Equal(TreeMarker.Collapsed, archive.Marker);
        Assert.Equal([TreeChange.Collapsed], changes);
    }
}

/// <summary>The tree View: ZTW's line layout, highlight bar and scrolling.</summary>
public class TreeViewTests
{
    private static async Task<TreeView> LoggedView(int height = 20, int width = 40)
    {
        var source = new FakeTreeSource()
            .Dir("Z:", "src", "archive", ".config", "build")
            .Dir("Z:/archive", "2025", "2024")
            .Dir("Z:/build", "bin")
            .Dir("Z:/build/bin", "Release", "Debug");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:") with { Name = @"Z:\", Detail = @"C:\sandbox" });
        await model.LogBranchAsync(model.Root);
        model.Release(model.Find("Z:/src")!);
        return new TreeView(model) { Bounds = new Rect(0, 0, height, width) };
    }

    private static Surface Draw(TreeView view)
    {
        var surface = new Surface(view.Bounds.Height, view.Bounds.Width);
        view.Render(surface.Canvas);
        return surface;
    }

    [Fact]
    public async Task Lines_match_ztw_layout()
    {
        var view = await LoggedView();
        var s = Draw(view);

        Assert.Equal(@" Z:\ C:\sandbox", s.RowText(0).TrimEnd());
        Assert.Equal(" ├──.config", s.RowText(1).TrimEnd());
        Assert.Equal(" ├──archive", s.RowText(2).TrimEnd());
        Assert.Equal(" │  ├──2024", s.RowText(3).TrimEnd());
        Assert.Equal(" │  └──2025", s.RowText(4).TrimEnd());
        Assert.Equal(" ├──build", s.RowText(5).TrimEnd());
        Assert.Equal(" │  └──bin", s.RowText(6).TrimEnd());
        Assert.Equal(" │     ├──Debug", s.RowText(7).TrimEnd());
        Assert.Equal(" │     └──Release", s.RowText(8).TrimEnd());
        Assert.Equal("+└──src", s.RowText(9).TrimEnd());
    }

    [Fact]
    public async Task A_decoration_sits_one_cell_after_the_name_and_stops_before_the_badge()
    {
        var view = await LoggedView(width: 30);
        var main = ForeignText.FromVt("\u001b[43m main \u001b[0m");
        view.Decorations = n => n.Item.Path is "Z:/build" or "Z:/archive" ? main : null;
        view.MoveTo(view.Model.Find("Z:/build")!);
        view.Model.Marks.Set("Z:/build", new TreeMark(Attention.Changed));
        var s = Draw(view);

        // " ├──archive main": name at 4, decoration at 4 + 7 + 1 = 12, to the badge column.
        Assert.Equal([" main "], s.OverlayText(2));
        Assert.Equal(" ┠──archive", s.RowText(2).TrimEnd());   // the cells under it stay the tree's
        Assert.Equal([" main "], s.OverlayText(5));
        Assert.Equal("∆", s.RowText(5)[^1..]);

        // On the cursor's row the bar stops one cell after the name (no padding to 12).
        Assert.Equal(view.Colors.Highlight.Background, s.StyleAt(5, 9).Background);
        Assert.Equal(view.Colors.Normal.Background, s.StyleAt(5, 10).Background);
        Assert.Empty(s.OverlayText(1));                         // undecorated rows
        Assert.Empty(s.OverlayText(0));                         // and the root's detail stays
        Assert.Equal(@" Z:\ C:\sandbox", s.RowText(0).TrimEnd());
    }

    [Fact]
    public async Task The_bar_starts_on_the_last_connector_and_pads_short_names()
    {
        var view = await LoggedView();
        view.MoveTo(view.Model.Find("Z:/build/bin/Debug")!);
        var s = Draw(view);
        var bar = view.Colors.Highlight;
        var normal = view.Colors.Normal;

        // " │     ├──Debug": the name is at column 10, the bar from 9 for 1 + 12 + 2 cells.
        Assert.Equal(normal.Foreground, s.StyleAt(7, 8).Foreground);
        Assert.Equal("─", s.RowText(7)[9].ToString());
        Assert.Equal(bar.Background, s.StyleAt(7, 9).Background);
        Assert.Equal(bar.Background, s.StyleAt(7, 23).Background);
        Assert.Equal(normal.Background, s.StyleAt(7, 24).Background);
    }

    [Fact]
    public async Task The_path_to_a_marked_node_is_heavy_and_its_badge_at_the_right_edge()
    {
        var view = await LoggedView();
        view.MoveTo(view.Model.Find("Z:/src")!);
        view.Model.Marks.Set("Z:/build/bin/Debug", new TreeMark(Attention.Busy));
        var s = Draw(view);

        Assert.Equal(" ┠──.config", s.RowText(1).TrimEnd());     // the root's line passes through
        Assert.Equal(" ┠──archive", s.RowText(2).TrimEnd());
        Assert.Equal(" ┃  ├──2024", s.RowText(3).TrimEnd());
        Assert.Equal(" ┃  └──2025", s.RowText(4).TrimEnd());
        Assert.Equal(" ┡━━build", s.RowText(5).TrimEnd());       // into build, light on towards src
        Assert.Equal(" │  ┗━━bin", s.RowText(6).TrimEnd());
        Assert.StartsWith(" │     ┡━━Debug", s.RowText(7));
        Assert.Equal(" │     └──Release", s.RowText(8).TrimEnd());
        Assert.Equal("+└──src", s.RowText(9).TrimEnd());

        var busy = view.Colors.Busy.Foreground;
        Assert.Equal(busy, s.StyleAt(5, 1).Foreground);
        Assert.Equal(busy, s.StyleAt(7, 8).Foreground);
        Assert.Equal(view.Colors.Normal.Foreground, s.StyleAt(8, 7).Foreground);
        Assert.Equal("⠋", s.RowText(7)[^1..]);                     // spinner frame 0, last column
        Assert.Equal(busy, s.StyleAt(7, 39).Foreground);
        Assert.Equal(' ', s.RowText(5)[^1]);                       // only the marked node has a badge
    }

    [Fact]
    public async Task A_shared_segment_takes_the_most_severe_mark_beyond_it()
    {
        var view = await LoggedView();
        view.Model.Marks.Set("Z:/build/bin/Debug", new TreeMark(Attention.Busy));
        view.Model.Marks.Set("Z:/archive/2024", new TreeMark(Attention.Error));
        var s = Draw(view);

        Assert.Equal(view.Colors.Error.Foreground, s.StyleAt(1, 1).Foreground);  // .config row: both are beyond
        Assert.Equal(view.Colors.Error.Foreground, s.StyleAt(2, 1).Foreground);  // into archive
        Assert.Equal(view.Colors.Busy.Foreground, s.StyleAt(3, 1).Foreground);   // past archive, only build is left
        Assert.Equal(" ┣━━archive", s.RowText(2).TrimEnd());
        Assert.Equal("!", s.RowText(3)[^1..]);
    }

    [Fact]
    public async Task Badges_show_progress_in_eighths_change_and_spinner_frames()
    {
        var view = await LoggedView();
        Assert.Equal("▅", view.Badge(new TreeMark(Attention.Busy, 0.5)));
        Assert.Equal("█", view.Badge(new TreeMark(Attention.Busy, 1.0)));
        Assert.Equal("∆", view.Badge(new TreeMark(Attention.Changed)));
        Assert.Equal(TreeGlyphs.Default.Spinner[view.Ring.Frame], view.Badge(new TreeMark(Attention.Busy))); // the ring's frame
        view.Glyphs = TreeGlyphs.Ascii;
        Assert.Equal("*", view.Badge(new TreeMark(Attention.Changed)));
    }

    [Fact]
    public async Task A_job_with_a_percent_shows_a_progress_bar_at_the_end_of_its_row()
    {
        var view = await LoggedView();
        var width = 40;
        var narrow = 14;
        var half = 0.5;
        view.Bounds = new Rect(0, 0, view.Bounds.Height, width);
        var node = view.Model.Root.Children[0];
        view.Model.Marks.Set(node.Item.Path, new TreeMark(Attention.Busy, half));
        var row = view.Model.Rows.ToList().IndexOf(node);

        var wide = Draw(view);
        view.Bounds = new Rect(0, 0, view.Bounds.Height, narrow);
        var cramped = Draw(view);

        Assert.EndsWith("50%    ]", wide.RowText(row), StringComparison.Ordinal); // the bar fills the row's end
        Assert.Contains(node.Item.Name, wide.RowText(row), StringComparison.Ordinal); // the name stays before it
        Assert.Equal("▅", cramped.RowText(row)[(narrow - 1)..]); // too narrow: the one-cell badge
    }

    [Fact]
    public async Task A_node_being_read_has_a_dashed_run_and_a_turning_ring()
    {
        var source = new FakeTreeSource().Dir("Z:", "big", "small");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        var gate = source.Gates["Z:/big"] = new TaskCompletionSource<bool>();
        var load = model.LogAsync(model.Root.Children[0]);
        var width = 20;
        var view = new TreeView(model) { Bounds = new Rect(0, 0, 3, width) };

        var s = Draw(view);
        gate.SetResult(true);
        await load;
        var read = Draw(view);

        var ring = TreeGlyphs.Default.Spinner[view.Ring.Frame];
        Assert.Equal($"+├┄{ring}big", s.RowText(1).TrimEnd()); // still unlogged: ZTW's + marker, dashes, and the ring just before the name
        Assert.Equal("+└──small", s.RowText(2).TrimEnd());
        Assert.Equal("├──big", read.RowText(1).Trim()); // read: no ring, no dashes
    }

    [Fact]
    public async Task Long_names_stop_before_the_badge_and_nothing_is_drawn_past_the_view()
    {
        var source = new FakeTreeSource().Dir("Z:", "a-very-long-folder-name-indeed", "日本語のフォルダ名前");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        model.Marks.Set("Z:/a-very-long-folder-name-indeed", new TreeMark(Attention.Changed));
        var screen = new Screen(5, 40, new UiThread());
        var left = screen.Add(new Fill('L') { Bounds = new Rect(0, 0, 5, 10) });
        var view = screen.Add(new TreeView(model) { Bounds = new Rect(0, 10, 4, 20) });
        var right = screen.Add(new Fill('R') { Bounds = new Rect(0, 30, 5, 10) });
        view.MoveTo(model.Root.Children[0]);
        var s = new Surface(5, 40);

        screen.Render(s);

        Assert.Equal("LLLLLLLLLL+┡━━a-very-long-fo…∆RRRRRRRRRR", s.RowText(1));   // unlogged +, heavy to its mark
        Assert.Equal("LLLLLLLLLL+└──日本語のフォル… RRRRRRRRRR", s.RowText(2));     // wide: 7 characters, 14 cells + …
        Assert.All(Enumerable.Range(0, 5), r => Assert.Equal(new string('L', 10), s.RowText(r)[..10]));
        Assert.All(Enumerable.Range(0, 5), r => Assert.Equal(new string('R', 10), s.RowText(r)[^10..]));
        Assert.Equal(view.Colors.Highlight.Background, s.StyleAt(1, 28).Background);  // the bar ends before the badge
        Assert.NotEqual(view.Colors.Highlight.Background, s.StyleAt(1, 29).Background);
    }

    private sealed class Fill(char c) : Element
    {
        public override void Render(Canvas canvas) => canvas.Fill(new Rect(0, 0, canvas.Height, canvas.Width), c, Style.Colors(Color.White, Color.Black));
    }

    [Fact]
    public async Task On_the_root_the_bar_spans_the_line()
    {
        var view = await LoggedView();
        var s = Draw(view);
        Assert.All(Enumerable.Range(0, 40), c => Assert.Equal(view.Colors.Highlight.Background, s.StyleAt(0, c).Background));
    }

    [Fact]
    public async Task Failed_nodes_draw_in_the_error_colour()
    {
        var source = new FakeTreeSource().Dir("Z:", "locked");
        source.Failures["Z:/locked"] = new UnauthorizedAccessException();
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        await model.LogAsync(model.Root.Children[0]);
        var view = new TreeView(model) { Bounds = new Rect(0, 0, 3, 20) };

        var s = Draw(view);
        Assert.Equal(view.Colors.Error.Foreground, s.StyleAt(1, 4).Foreground);
    }

    [Fact]
    public async Task Only_rows_on_screen_are_drawn_and_the_cursor_stays_visible()
    {
        var view = await LoggedView(height: 4);
        view.MoveToIndex(8);                               // Release
        Assert.Equal(5, view.Top);
        var s = Draw(view);
        Assert.Equal(" ├──build", s.RowText(0).TrimEnd());
        Assert.Equal(" │     └──Release", s.RowText(3).TrimEnd());
    }

    [Fact]
    public async Task Paging_goes_to_the_edge_first_then_a_page()
    {
        var view = await LoggedView(height: 4);
        view.PageDown();
        Assert.Equal(3, view.CursorIndex);                 // bottom of the screen
        view.PageDown();
        Assert.Equal(7, view.CursorIndex);
        Assert.Equal(4, view.Top);
        view.PageUp();
        Assert.Equal(4, view.CursorIndex);                 // top of the screen
        view.PageUp();
        Assert.Equal(0, view.CursorIndex);
        Assert.Equal(0, view.Top);
    }

    [Fact]
    public async Task Scrolling_moves_rows_not_the_cursor_and_never_past_the_end()
    {
        var view = await LoggedView(height: 4);
        view.ScrollBy(100);
        Assert.Equal(6, view.Top);                         // 10 rows - 4
        Assert.Same(view.Model.Root, view.Cursor);
        view.ScrollBy(-100);
        Assert.Equal(0, view.Top);
    }

    [Fact]
    public async Task Releasing_the_branch_under_the_cursor_moves_it_to_the_branch()
    {
        var view = await LoggedView();
        var build = view.Model.Find("Z:/build")!;
        view.MoveTo(view.Model.Find("Z:/build/bin/Debug")!);
        var moves = 0;
        view.CursorMoved += (_, _) => moves++;

        view.Model.Release(build);

        Assert.Same(build, view.Cursor);
        Assert.Equal(1, moves);
    }

    [Fact]
    public void Markers_have_ztw_glyphs()
    {
        Assert.Equal('+', TreeView.Glyph(TreeMarker.Unlogged));
        Assert.Equal(' ', TreeView.Glyph(TreeMarker.None));
        Assert.Equal('·', TreeView.Glyph(TreeMarker.Collapsed));
        Assert.Equal(':', TreeView.Glyph(TreeMarker.CollapsedUnlogged));
        Assert.Equal('-', TreeView.Glyph(TreeMarker.Pruned));
        Assert.Equal('÷', TreeView.Glyph(TreeMarker.PrunedUnlogged));
    }
}

/// <summary>The tree Controller: keys, navigation, wheel and clicks through the screen.</summary>
public class TreeControllerTests
{
    private static async Task<(Screen Screen, TreeView View, TreeController Controller, Element Files)> Setup()
    {
        var source = new FakeTreeSource()
            .Dir("Z:", "src", "archive", "build")
            .Dir("Z:/archive", "2025", "2024")
            .Dir("Z:/build", "bin");
        var model = new TreeModel(source, FakeTreeSource.Item("Z:"));
        await model.LogAsync(model.Root);
        await model.LogAsync(model.Find("Z:/archive")!);

        var screen = new Screen(24, 80, new UiThread());
        var view = screen.Add(new TreeView(model) { Bounds = new Rect(1, 1, 10, 40) });
        var files = screen.Add(new Element { Name = "files", Bounds = new Rect(12, 0, 10, 80), IsFocusable = true });
        var controller = new TreeController(view);
        screen.Focus.Focus(view);
        return (screen, view, controller, files);
    }

    private static KeyInput Key(KeyCode code, KeyModifiers mods = KeyModifiers.None) => new(code, '\0', mods);

    private static KeyInput Char(char c) => new(KeyCode.Character, c);

    [Fact]
    public async Task Shift_and_a_letter_or_a_digit_go_to_the_next_container_starting_with_it_round_to_the_top()
    {
        var (screen, view, _, _) = await Setup();
        var build = "build";
        var year = "2024";
        var archive = "archive";
        var nothing = 'Q';

        screen.Dispatch(Char(char.ToUpperInvariant(build[0])));
        var afterLetter = view.Cursor.Item.Name;
        screen.Dispatch(Char(year[0]));
        var afterDigit = view.Cursor.Item.Name; // past src and the root, round to the top
        screen.Dispatch(Char(char.ToUpperInvariant(archive[0])));
        var afterRound = view.Cursor.Item.Name;
        screen.Dispatch(Char(nothing));

        Assert.Equal(build, afterLetter);
        Assert.Equal(year, afterDigit);
        Assert.Equal(archive, afterRound);
        Assert.Equal(archive, view.Cursor.Item.Name);
    }

    [Fact]
    public async Task F6_hides_and_shows_the_children_and_F5_the_grandchildren_without_releasing()
    {
        var (screen, view, _, _) = await Setup();
        var root = view.Model.Root;
        var archive = view.Model.Find("Z:/archive")!;
        var everything = view.Model.Rows.Count;

        screen.Dispatch(Key(KeyCode.F5));          // on the root: archive's 2024 and 2025 go
        Assert.True(archive.IsCollapsed);
        Assert.Equal(NodeState.Logged, archive.State);
        Assert.Equal(TreeMarker.Collapsed, archive.Marker);
        var grandchildren = 2;
        Assert.Equal(everything - grandchildren, view.Model.Rows.Count);

        screen.Dispatch(Key(KeyCode.F6));          // the root's children go
        Assert.True(root.IsCollapsed);
        Assert.Single(view.Model.Rows);

        screen.Dispatch(Key(KeyCode.F6));
        screen.Dispatch(Key(KeyCode.F5));          // and back
        Assert.Equal(everything, view.Model.Rows.Count);
    }

    [Fact]
    public async Task Arrows_move_the_cursor_and_leave_the_tree_at_its_edge()
    {
        var (screen, view, _, files) = await Setup();
        // Rows: Z:, archive, 2024, 2025, build, src
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Equal("archive", view.Cursor.Item.Name);
        screen.Dispatch(Key(KeyCode.Right));               // first child
        Assert.Equal("2024", view.Cursor.Item.Name);
        screen.Dispatch(Key(KeyCode.Left));                // parent
        Assert.Equal("archive", view.Cursor.Item.Name);

        screen.Dispatch(Key(KeyCode.End));
        Assert.Equal("src", view.Cursor.Item.Name);
        screen.Dispatch(Key(KeyCode.Down));                // nothing below in the tree
        Assert.Same(files, screen.Focus.Focused);
    }

    [Fact]
    public async Task Left_on_the_root_is_unhandled()
    {
        var (screen, view, controller, _) = await Setup();
        Assert.False(controller.Execute(TreeCommand.Parent));
        Assert.Same(view.Model.Root, view.Cursor);
        Assert.Same(view, screen.Focus.Focused);           // nothing focusable to the left
    }

    [Fact]
    public async Task Tab_moves_between_siblings_like_ztw()
    {
        var (screen, view, _, _) = await Setup();
        view.MoveTo(view.Model.Find("Z:/archive")!);
        screen.Dispatch(Key(KeyCode.Tab));
        Assert.Equal("build", view.Cursor.Item.Name);
        screen.Dispatch(Key(KeyCode.Tab, KeyModifiers.Shift));
        Assert.Equal("archive", view.Cursor.Item.Name);
        Assert.Same(view, screen.Focus.Focused);
    }

    [Fact]
    public async Task Plus_logs_and_minus_releases()
    {
        var (screen, view, _, _) = await Setup();
        var build = view.Model.Find("Z:/build")!;
        view.MoveTo(build);

        screen.Dispatch(Char('+'));
        Assert.Equal(NodeState.Logged, build.State);
        Assert.Single(build.Children);

        screen.Dispatch(Char('-'));
        Assert.Equal(NodeState.Unlogged, build.State);
        Assert.Empty(build.Children);
    }

    [Fact]
    public async Task Star_logs_the_whole_branch()
    {
        var (screen, view, _, _) = await Setup();
        screen.Dispatch(Char('*'));
        Assert.NotNull(view.Model.Find("Z:/build/bin"));
    }

    [Fact]
    public async Task Enter_logs_an_unlogged_node_and_activates_a_logged_one()
    {
        var (screen, view, controller, _) = await Setup();
        var build = view.Model.Find("Z:/build")!;
        view.MoveTo(build);
        TreeNode? activated = null;
        controller.Activated += (_, e) => activated = e.Node;

        screen.Dispatch(Key(KeyCode.Enter));
        Assert.Equal(NodeState.Logged, build.State);
        Assert.Null(activated);

        screen.Dispatch(Key(KeyCode.Enter));
        Assert.Same(build, activated);
    }

    [Fact]
    public async Task The_keymap_is_data_and_can_be_rebound()
    {
        var (screen, view, controller, _) = await Setup();
        controller.Keymap[Char('j')] = TreeCommand.Down;
        controller.Keymap[Key(KeyCode.Down)] = TreeCommand.End; // overrides the navigation path

        screen.Dispatch(Char('j'));
        Assert.Equal("archive", view.Cursor.Item.Name);
        screen.Dispatch(Key(KeyCode.Down));
        Assert.Equal("src", view.Cursor.Item.Name);
    }

    [Fact]
    public async Task Gamepad_moves_like_arrows()
    {
        var (screen, view, _, _) = await Setup();
        screen.Dispatch(new NavigationInput(NavigationAction.Down));
        screen.Dispatch(new NavigationInput(NavigationAction.Right));
        Assert.Equal("2024", view.Cursor.Item.Name);
    }

    [Fact]
    public async Task Clicking_a_row_moves_the_cursor_there()
    {
        var (screen, view, _, _) = await Setup();
        // The view is at row 1, column 1 on screen; screen row 5 is view row 4: build.
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 5, 10));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 5, 10));
        Assert.Equal("build", view.Cursor.Item.Name);
        Assert.Equal(NodeState.Unlogged, view.Cursor.State);
    }

    [Fact]
    public async Task Clicking_the_plus_marker_logs()
    {
        var (screen, view, _, _) = await Setup();
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, 5, 1));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, 5, 1));
        Assert.Equal(NodeState.Logged, view.Model.Find("Z:/build")!.State);
    }

    private static void ClickAt(Screen screen, MouseButton button, int row, int column = 10)
    {
        screen.Dispatch(new MouseInput(MouseAction.Press, button, row, column));
        screen.Dispatch(new MouseInput(MouseAction.Release, button, row, column));
    }

    [Fact]
    public async Task Double_click_expands_and_collapses_a_folder()
    {
        var (screen, view, controller, _) = await Setup();
        var activated = 0;
        controller.Activated += (_, _) => activated++;
        // Rows on screen: 1 Z:, 2 archive, 3 2024, 4 2025, 5 build, 6 src
        var archive = view.Model.Find("Z:/archive")!;
        var build = view.Model.Find("Z:/build")!;

        ClickAt(screen, MouseButton.Left, 5);
        ClickAt(screen, MouseButton.Left, 5);              // unlogged: read and expand
        Assert.Equal(NodeState.Logged, build.State);

        ClickAt(screen, MouseButton.Left, 2);
        ClickAt(screen, MouseButton.Left, 2);              // expanded: collapse
        Assert.True(archive.IsCollapsed);
        Assert.Equal(["Z:", "archive", "build", "bin", "src"], view.Model.Rows.Select(r => r.Item.Name));

        ClickAt(screen, MouseButton.Left, 1);              // a click elsewhere: the next two are a new double-click
        ClickAt(screen, MouseButton.Left, 2);
        ClickAt(screen, MouseButton.Left, 2);              // collapsed: expand
        Assert.False(archive.IsCollapsed);
        Assert.Equal(0, activated);
    }

    [Fact]
    public async Task A_double_click_on_the_marker_toggles_once()
    {
        var (screen, view, _, _) = await Setup();
        var archive = view.Model.Find("Z:/archive")!;

        ClickAt(screen, MouseButton.Left, 2, column: 1);  // the marker column (screen col 1 = view col 0)
        Assert.True(archive.IsCollapsed);
        ClickAt(screen, MouseButton.Left, 2, column: 1);  // second click of a double-click
        Assert.True(archive.IsCollapsed);
    }

    [Fact]
    public async Task Right_click_asks_for_a_context_menu_where_clicked()
    {
        var (screen, view, controller, _) = await Setup();
        TreeContextEventArgs? asked = null;
        controller.ContextRequested += (_, e) => asked = e;

        ClickAt(screen, MouseButton.Right, 2, column: 12);

        Assert.Equal("archive", view.Cursor.Item.Name);
        Assert.Same(view.Cursor, asked!.Node);
        Assert.Equal((2, 12), (asked.Row, asked.Column));
    }

    [Fact]
    public async Task A_right_click_opens_the_menu_and_changes_nothing_else()
    {
        var (screen, view, controller, _) = await Setup();
        ContextMenu? menu = null;
        controller.ContextRequested += (_, e) => (menu = new ContextMenu(controller.MenuFor(e.Node))).Show(screen, e.Row, e.Column);
        var archive = view.Model.Find("Z:/archive")!;

        ClickAt(screen, MouseButton.Right, 2, column: 12);

        Assert.True(menu!.IsOpen);
        Assert.Same(menu, screen.Focus.Focused);
        Assert.False(archive.IsCollapsed);
        Assert.Equal(new Rect(2, 12, 6, menu.Bounds.Width), menu.Bounds);
    }

    [Fact]
    public async Task Shift_F10_asks_for_it_at_the_cursor_name()
    {
        var (screen, view, controller, _) = await Setup();
        TreeContextEventArgs? asked = null;
        controller.ContextRequested += (_, e) => asked = e;
        screen.Dispatch(Key(KeyCode.Down));                // archive: view row 1, name at view column 4

        screen.Dispatch(Key(KeyCode.F10, KeyModifiers.Shift));

        Assert.Equal((2, 5), (asked!.Row, asked.Column));
    }

    [Fact]
    public async Task The_tree_menu_toggles_and_names_its_keys()
    {
        var (_, view, controller, _) = await Setup();
        var archive = view.Model.Find("Z:/archive")!;

        var menu = controller.MenuFor(archive);

        Assert.Equal(["Collapse", "Log branch", "Re-log", "Release"], menu.Select(m => m.Label));
        Assert.Equal(['*', '+', '-'], menu.Skip(1).Select(m => m.Key!.Value));
        menu[0].Invoke!();
        Assert.True(archive.IsCollapsed);
        Assert.Equal("Expand", controller.MenuFor(archive)[0].Label);
        Assert.False(controller.MenuFor(view.Model.Find("Z:/build")!)[3].IsEnabled);  // unlogged: nothing to release
    }

    [Fact]
    public async Task The_wheel_scrolls_three_rows_per_notch()
    {
        var (screen, view, controller, _) = await Setup();
        view.Bounds = new Rect(1, 1, 2, 40);
        controller.WheelRows = 3;
        screen.Dispatch(new MouseInput(MouseAction.WheelDown, MouseButton.None, 1, 5));
        Assert.Equal(3, view.Top);
        Assert.Same(view.Model.Root, view.Cursor);
    }
}
