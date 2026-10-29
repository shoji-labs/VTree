using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The pieces of ZTW's screen: long paths, the window frame, the command menu, the header line.</summary>
public class ZtwLayoutTests
{
    [Theory]
    [InlineData(@"C:\Users\someone\source\repo\src\alpha", 20, @"C:\…\repo\src\alpha")]
    [InlineData(@"C:\Users\someone\source\repo\src\alpha", 30, @"C:\…\source\repo\src\alpha")]   // nearest parents before the first folders
    [InlineData(@"C:\short", 20, @"C:\short")]
    [InlineData("/home/someone/projects/pwrztree/src", 20, "/home/…/pwrztree/src")] // room left: the first folder too
    [InlineData(@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", 26, @"HKCU:\…\CurrentVersion\Run")]
    [InlineData(@"\\server\share\deep\folder\file.txt", 25, @"\\server\share\…\file.txt")]
    [InlineData(@"\\server\share\deep\folder\file.txt", 24, @"…\file.txt")]          // no room for the root: the name first
    [InlineData(@"C:\a\an-extremely-long-file-name.txt", 16, "an-extre…ame.txt")]
    public void Long_paths_keep_the_name_its_parents_and_the_root(string path, int cells, string expected)
    {
        var shown = PathText.Compact(path, cells);

        Assert.Equal(expected, shown);
        Assert.True(TextCells.Width(shown) <= cells);
    }

    [Theory]
    [InlineData(0, 0, 5, 10, 0)]   // fits: the thumb is on the cursor's row
    [InlineData(3, 0, 5, 10, 3)]
    [InlineData(4, 2, 5, 10, 2)]
    [InlineData(0, 0, 100, 10, 0)] // longer than the bar: scaled
    [InlineData(99, 90, 100, 10, 9)]
    [InlineData(50, 45, 100, 10, 5)]
    public void The_scroll_bar_thumb_follows_the_cursor(int cursor, int top, int total, int rows, int expected) =>
        Assert.Equal(expected, WindowFrame.ThumbRow(cursor, top, total, rows));

    [Fact]
    public void The_window_frame_is_the_scroll_bar_and_carries_the_counter()
    {
        var screen = new Screen(5, 20, new UiThread());
        screen.Add(new WindowFrame { Bounds = new Rect(0, 0, 5, 20), Counter = "2/3", Cursor = 1, Total = 3 });
        var s = new Surface(5, 20);

        screen.Render(s);

        Assert.Equal("┌─────────────┤2/3├┐", s.RowText(0));
        Assert.Equal("░", s.RowText(1)[..1]);
        Assert.Equal("▓", s.RowText(2)[..1]);
        Assert.Equal("└──────────────────┘", s.RowText(4));
    }

    [Fact]
    public void Command_keys_are_marked_by_ampersand_or_braces()
    {
        Assert.Equal([("s", false), ("W", true), ("itch", false)], CommandMenu.Parse("s&Witch"));
        Assert.Equal([("F1", true), (" Help", false)], CommandMenu.Parse("{F1} Help"));
    }

    [Fact]
    public void The_command_menu_writes_keys_in_the_key_colour()
    {
        var screen = new Screen(1, 40, new UiThread());
        var menu = screen.Add(new CommandMenu
        {
            Bounds = new Rect(0, 0, 1, 40),
            Lines = [new("TREE", ["&Avail", "&Branch"])],
        });
        var s = new Surface(1, 40);

        screen.Render(s);

        Assert.Equal("TREE      Avail  Branch", s.RowText(0).TrimEnd());
        Assert.Equal(menu.Key.Foreground, s.StyleAt(0, 10).Foreground);
        Assert.Equal(menu.Text.Foreground, s.StyleAt(0, 11).Foreground);
    }

    [Fact]
    public void The_header_shows_the_path_and_the_clock()
    {
        var screen = new Screen(1, 30, new UiThread());
        screen.Add(new HeaderLine { Bounds = new Rect(0, 0, 1, 30), Path = @"C:\Users\someone\source\repo", Right = "11:44pm" });
        var s = new Surface(1, 30);

        screen.Render(s);

        Assert.Equal(@" C:\…\source\repo      11:44pm", s.RowText(0));
    }
}
