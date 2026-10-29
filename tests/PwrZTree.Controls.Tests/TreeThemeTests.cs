using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The tree draws with its screen's theme.</summary>
public class TreeThemeTests
{
    private const int Height = 6;
    private const int Width = 40;
    private static readonly Style Container = Style.Colors(Color.BrightYellow, Color.Blue);
    private static readonly Style Bar = Style.Colors(Color.Black, Color.White);
    private static readonly Style Background = Style.Colors(Color.BrightCyan, Color.Blue);

    private static Theme Blue => Theme.Ansi with { Name = "Blue", Container = Container, Bar = Bar, Background = Background };

    [Fact]
    public void A_tree_takes_its_screens_theme_and_explicit_colours_still_win()
    {
        var screen = new Screen(Height, Width, new UiThread()) { Theme = Blue };
        var tree = screen.Add(new TreeView(new TreeModel(new FakeTreeSource(), FakeTreeSource.Item("Z:"))) { Bounds = new Rect(0, 0, Height, Width) });

        Assert.Equal(Container, tree.Colors.Normal);
        Assert.Equal(Bar, tree.Colors.Highlight);
        Assert.Equal(Theme.On(Theme.Ansi.Error, Container), tree.Colors.Error); // a mark on the folders' background

        tree.Colors = TreeViewColors.Default;
        Assert.Equal(TreeViewColors.Default, tree.Colors);
    }
}
