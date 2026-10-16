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
}
