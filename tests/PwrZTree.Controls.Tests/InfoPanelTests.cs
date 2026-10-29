using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The information panel: laid out like ZTW's statistics panel, nothing past the frame.</summary>
public class InfoPanelTests
{
    private static Surface Render(InfoPanel panel, int height, int width = 30)
    {
        var screen = new Screen(height, width, new UiThread());
        screen.Add(panel);
        screen.Add(new Element { Bounds = new Rect(0, panel.Bounds.Width, height, width - panel.Bounds.Width) });
        var s = new Surface(height, width);
        screen.Render(s);
        return s;
    }

    [Fact]
    public void A_wrapped_value_breaks_after_a_path_separator_and_its_padding_counts_as_one_space()
    {
        var panel = new InfoPanel
        {
            Bounds = new Rect(0, 0, 6, 20),
            Lines = [new("Info", @"File:        C:\Users\Public\Demo\sandbox\a.txt")],
        };

        var s = Render(panel, 7);

        // 18 cells inside the frame: "File: C:\Users\" then "Public\Demo\" (not "Pub|lic").
        Assert.Equal("│   File: C:\\Users\\│", s.RowText(2)[..20]);
        Assert.Equal("│      Public\\Demo\\│", s.RowText(3)[..20]);
    }

    [Fact]
    public void Values_are_right_aligned_go_below_when_long_and_stay_inside_the_frame()
    {
        var panel = new InfoPanel
        {
            Title = "Information about a very long title",
            Bounds = new Rect(0, 0, 9, 20),
            Lines =
            [
                new("Folders", "12"),
                new("Path", @"Z:\a\really\long\path\that\goes\on") { IsPath = true },
                new("Says", "one two three four five six seven"),
                new("State", "Busy 62%"),
                new("ignored", "past the bottom"),
            ],
        };

        var s = Render(panel, 10);

        Assert.Equal("┌Information about…┐", s.RowText(0)[..20]);
        Assert.Equal("│Folders         12│", s.RowText(1)[..20]);
        Assert.Equal("│Path              │", s.RowText(2)[..20]);
        Assert.Equal("│Z:\\…\\that\\goes\\on │", s.RowText(3)[..20]);    // a path: shortened in the middle, from the left
        Assert.Equal("│Says              │", s.RowText(4)[..20]);
        Assert.Equal("│one two three four│", s.RowText(5)[..20]);   // anything else: wrapped below, at words
        Assert.Equal("│    five six seven│", s.RowText(6)[..20]);
        Assert.Equal("│State     Busy 62%│", s.RowText(7)[..20]);
        Assert.Equal("└──────────────────┘", s.RowText(8)[..20]);
        Assert.All(Enumerable.Range(0, 10), r => Assert.Equal(new string(' ', 10), s.RowText(r)[20..]));
        Assert.Equal(panel.Colors.Value.Foreground, s.StyleAt(1, 17).Foreground);
        Assert.Equal(panel.Colors.Label.Foreground, s.StyleAt(1, 1).Foreground);
    }

    [Fact]
    public void Sections_have_rules_centred_headings_and_text_like_ZTW()
    {
        var panel = new InfoPanel
        {
            Joined = true,
            Bounds = new Rect(0, 0, 9, 22),

            Lines =
            [
                InfoLine.Text("FILE *"),
                InfoLine.Separator,
                InfoLine.Heading("Logged"),
                new("Files", "11"),
                new InfoLine(@"C:\Users\someone\source\repo\src") { Kind = InfoLineKind.Text, IsPath = true },
            ],
        };

        var s = Render(panel, 9);

        Assert.Equal("┬────────────────────┐", s.RowText(0)[..22]);   // joined to the window on its left
        Assert.Equal("│FILE *              │", s.RowText(1)[..22]);
        Assert.Equal("├────────────────────┤", s.RowText(2)[..22]);
        Assert.Equal("│       Logged       │", s.RowText(3)[..22]);
        Assert.Equal("│Files             11│", s.RowText(4)[..22]);
        Assert.Equal("│C:\\…\\source\\repo\\src│", s.RowText(5)[..22]);
        Assert.Equal("│                    │", s.RowText(7)[..22]);
        Assert.Equal("┴────────────────────┘", s.RowText(8)[..22]);
    }

    [Fact]
    public void Inside_a_window_it_has_no_frame_of_its_own()
    {
        const int panelRows = 4;
        const int panelColumns = 10;
        const string fileSpec = "FILE *", files = "Files", fileCount = "11", bytes = "Bytes", byteCount = "9";
        var panel = new InfoPanel
        {
            Framed = false,
            Bounds = new Rect(0, 0, panelRows, panelColumns),
            Lines = [InfoLine.Text(fileSpec), InfoLine.Separator, new(files, fileCount), new(bytes, byteCount)],
        };

        var s = Render(panel, panelRows);

        string Line(int row) => s.RowText(row)[..panelColumns];
        string Pair(string label, string value) => label + value.PadLeft(panelColumns - label.Length);
        var firstRow = 0;
        var lastRow = panelRows - 1;
        Assert.Equal(fileSpec.PadRight(panelColumns), Line(firstRow));   // from the first row and column: the window's edges are its edges
        Assert.Equal(new string('─', panelColumns), Line(firstRow + 1));
        Assert.Equal(Pair(files, fileCount), Line(lastRow - 1));
        Assert.Equal(Pair(bytes, byteCount), Line(lastRow));                // to the last row
    }

    [Fact]
    public void A_date_takes_the_longest_form_that_fits_on_one_line()
    {
        var panel = new InfoPanel
        {
            Bounds = new Rect(0, 0, 6, 22),
            Lines =
            [
                new("Created", "10/15/2026 11:50:35 PM") { Shorter = ["2026-10-15 23:50:35", "2026-10-15 23:50", "2026-10-15"] },
                new("LastAccessTime", "10/15/2026 11:50:35 PM") { Shorter = ["2026-10-15 23:50:35", "2026-10-15 23:50", "2026-10-15"] },
            ],
        };

        var s = Render(panel, 6);

        Assert.Equal("│Created   2026-10-15│", s.RowText(1)[..22]);   // beside its label: the date alone fits
        Assert.Equal("│LastAccessTime      │", s.RowText(2)[..22]);
        Assert.Equal("│ 2026-10-15 23:50:35│", s.RowText(3)[..22]);   // below: one line, never wrapped
        Assert.Equal("│                    │", s.RowText(4)[..22]);
    }

    [Fact]
    public void A_linked_value_is_a_terminal_hyperlink_and_underlined()
    {
        var link = new Hyperlink(new Uri("file://host/C:/a"));
        var panel = new InfoPanel
        {
            Bounds = new Rect(0, 0, 3, 20),
            Lines = [new("Parent", "a") { Link = link }],
        };

        var s = Render(panel, 3);

        Assert.Equal(link, s.LinkAt(1, 18));
        Assert.True(s.StyleAt(1, 18).Underline);
        Assert.Null(s.LinkAt(1, 1));                                  // the label is not part of it
    }

    [Fact]
    public void Line_breaks_in_values_do_not_reach_the_canvas()
    {
        var panel = new InfoPanel { Bounds = new Rect(0, 0, 3, 20), Lines = [new("Def", "a\nb\tc")] };

        var s = Render(panel, 3);

        Assert.Equal("│Def          a b c│", s.RowText(1)[..20]);
    }
}
