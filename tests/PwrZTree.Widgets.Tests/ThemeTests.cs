using PwrZTree.Terminal;

namespace PwrZTree.Widgets.Tests;

/// <summary>Elements draw with their theme, inherited from their parent; windows follow its chrome.</summary>
public class ThemeTests
{
    private const int Height = 6;
    private const int Width = 40;
    private const string Title = "Directory";
    private static readonly Style Folder = Style.Colors(Color.BrightYellow, Color.Blue);
    private static readonly Style Bar = Style.Colors(Color.Black, Color.White);
    private static readonly Style Background = Style.Colors(Color.BrightCyan, Color.Blue);

    private static Theme Blue => Theme.Ansi with { Name = "Blue", Folder = Folder, Bar = Bar, Background = Background };

    [Fact]
    public void A_tree_takes_its_screens_theme_and_explicit_colours_still_win()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Blue };
        var tree = screen.Add(new TreeView(new TreeModel(new FakeTreeSource(), FakeTreeSource.Item("Z:"))) { Bounds = new Rect(0, 0, Height, Width) });

        Assert.Equal(Folder, tree.Colors.Normal);
        Assert.Equal(Bar, tree.Colors.Highlight);
        Assert.Equal(Theme.On(Theme.Ansi.Error, Folder), tree.Colors.Error); // a mark on the folders' background

        tree.Colors = TreeViewColors.Default;
        Assert.Equal(TreeViewColors.Default, tree.Colors);
    }

    [Fact]
    public void Without_a_theme_elements_keep_the_built_in_colours_and_the_screen_is_not_cleared()
    {
        var screen = new Screen(Height, Width, new UiThread());
        var surface = new Surface(Height, Width);

        screen.Render(surface);

        Assert.Equal(Theme.Ansi, screen.Theme);
        Assert.NotEqual(Background.Background, surface.StyleAt(0, 0).Background);
    }

    [Fact]
    public void What_no_element_covers_takes_the_themes_background()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Blue };
        var surface = new Surface(Height, Width);

        screen.Render(surface);

        Assert.Equal(Background.Background, surface.StyleAt(Height - 1, Width - 1).Background);
    }

    [Fact]
    public void Windows_chrome_puts_the_title_left_and_minimise_full_screen_close_on_the_right()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Theme.Ansi with { Chrome = WindowChrome.Windows } };
        var window = screen.Add(new Window(new Element(), Title) { Bounds = new Rect(0, 0, Height, Width) });
        var surface = new Surface(Height, Width);

        screen.Render(surface);
        var bar = surface.RowText(0);

        Assert.StartsWith(" " + Title, bar, StringComparison.Ordinal);
        Assert.EndsWith("─ □ × ", bar, StringComparison.Ordinal);
        Assert.Equal(WindowCommand.Close, window.ButtonAt(Width - 2));
        Assert.Equal(WindowCommand.FullScreen, window.ButtonAt(Width - 4));
        Assert.Equal(WindowCommand.Minimise, window.ButtonAt(Width - 6));
        Assert.Null(window.ButtonAt(1)); // where the macOS lights would be: the title
    }
}
