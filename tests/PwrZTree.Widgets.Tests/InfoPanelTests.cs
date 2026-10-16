using PwrZTree.Terminal;

namespace PwrZTree.Widgets.Tests;

/// <summary>The information panel: framed, right-aligned values, nothing past the frame.</summary>
public class InfoPanelTests
{
    [Fact]
    public void Values_are_right_aligned_wrap_below_and_are_cut_inside_the_frame()
    {
        var screen = new Screen(8, 30, new UiThread());
        var panel = screen.Add(new InfoPanel
        {
            Title = "Information about a very long title",
            Bounds = new Rect(0, 0, 7, 20),
            Lines =
            [
                new("Folders", "12"),
                new("Path", @"Z:\a\really\long\path\that\goes\on"),
                new("Current"),
                new("State", "Busy 62%"),
                new("ignored", "past the bottom"),
                new("ignored too"),
            ],
        });
        screen.Add(new Element { Bounds = new Rect(0, 20, 8, 10) });
        var s = new Surface(8, 30);

        screen.Render(s);

        Assert.Equal("┌Information about…┐", s.RowText(0)[..20]);
        Assert.Equal("│Folders         12│", s.RowText(1)[..20]);
        Assert.Equal("│Path              │", s.RowText(2)[..20]);
        Assert.Equal("│Z:\\a\\really\\long\\…│", s.RowText(3)[..20]);   // its own line, cut by cells
        Assert.Equal("│Current           │", s.RowText(4)[..20]);
        Assert.Equal("│State     Busy 62%│", s.RowText(5)[..20]);
        Assert.Equal("└──────────────────┘", s.RowText(6)[..20]);
        Assert.All(Enumerable.Range(0, 8), r => Assert.Equal(new string(' ', 10), s.RowText(r)[20..]));
        Assert.Equal(panel.Colors.Value.Foreground, s.StyleAt(1, 17).Foreground);
        Assert.Equal(panel.Colors.Label.Foreground, s.StyleAt(1, 1).Foreground);
    }
}
