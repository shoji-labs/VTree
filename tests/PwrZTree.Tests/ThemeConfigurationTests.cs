using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree.Tests;

/// <summary>Themes are configuration: Theme.psd1 at every level, XTreeGold's look the default.</summary>
public sealed class ThemeConfigurationTests : IDisposable
{
    private const string XTreeGold = "XTreeGold";
    private const string Dark = "Dark";
    private const string DarkColourBlind = "Dark (colour-blind)";
    private const string Mine = "Mine";
    private static readonly Color VgaBlue = Color.FromRgb(0x00, 0x00, 0xAA);
    private static readonly Color VgaBrightYellow = Color.FromRgb(0xFF, 0xFF, 0x55);

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-theme-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void The_module_level_has_XTreeGold_first_and_by_default_with_dark_light_colour_blind_and_ANSI_ones()
    {
        var configuration = new ThemeConfiguration(_engine.Session);
        var problems = new List<string>();

        var themes = configuration.Load();
        var chosen = configuration.Chosen(themes, problems);

        Assert.Empty(configuration.Problems);
        Assert.Empty(problems);
        string[] shipped = [XTreeGold, Dark, "Light", DarkColourBlind, "Light (colour-blind)", "Dark ANSI", "Light ANSI"];
        Assert.Equal(shipped, themes.Select(t => t.Name));
        Assert.Equal(XTreeGold, chosen.Name);
        Assert.Equal(new Style { Foreground = VgaBrightYellow, Background = VgaBlue }, chosen.Folder); // ZTW's DIRECTORY: bright yellow on blue
        Assert.Equal(Theme.Ansi.Folder, themes.Single(t => t.Name == "Dark ANSI").Folder);
    }

    [Fact]
    public void A_theme_starts_from_its_base_and_PwrZTreeTheme_chooses()
    {
        var configuration = new ThemeConfiguration(_engine.Session);
        var themes = configuration.Load();
        var dark = themes.Single(t => t.Name == Dark);
        var colourBlind = themes.Single(t => t.Name == DarkColourBlind);
        _engine.Run($"$global:{ThemeConfiguration.Variable} = '{Dark}'");

        var chosen = configuration.Chosen(themes, []);

        Assert.Equal(dark.Folder, colourBlind.Folder);      // from its base
        Assert.NotEqual(dark.Done, colourBlind.Done);       // blue, not green
        Assert.Equal(Dark, chosen.Name);

        configuration.Remember(colourBlind);
        configuration.Remember(WindowChrome.Windows);
        Assert.Equal(DarkColourBlind, _engine.Invoke<string>($"$global:{ThemeConfiguration.Variable}"));
        Assert.Equal(nameof(WindowChrome.Windows), _engine.Invoke<string>($"$global:{ThemeConfiguration.WindowStyleVariable}"));
    }

    [Fact]
    public void A_users_theme_and_window_style_add_to_the_module_level_and_what_is_wrong_is_said()
    {
        var profile = Path.Combine(_dir, "profile", "profile.ps1");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "profile", "PwrZTree")).FullName;
        File.WriteAllText(Path.Combine(folder, ThemeConfiguration.FileName), $$"""
            @{ Themes = @(
                @{ Name = '{{Mine}}'; Base = '{{XTreeGold}}'; Chrome = 'Windows'; Roles = @{ Bar = 'Black on Bright Cyan'; Nope = 'Red'; Tag = 'Puce' } }
            ) }
            """);
        _engine.Run($"$global:{ThemeConfiguration.WindowStyleVariable} = 'MacOS'");
        var configuration = new ThemeConfiguration(_engine.Session);

        var mine = configuration.Load().Single(t => t.Name == Mine);
        var problems = new List<string>();
        var styled = configuration.WithWindowStyle(mine, problems);

        Assert.Equal(WindowChrome.Windows, mine.Chrome);
        Assert.Equal(WindowChrome.MacOS, styled.Chrome);
        Assert.Equal(Style.Colors(Color.Black, Color.BrightCyan), mine.Bar);
        Assert.Equal(new Style { Foreground = VgaBrightYellow, Background = VgaBlue }, mine.Folder); // XTreeGold's
        Assert.Equal(2, configuration.Problems.Count);    // the role that is not one, the colour that is not one
        Assert.Contains(configuration.Problems, p => p.Contains("Nope", StringComparison.Ordinal));
        Assert.Contains(configuration.Problems, p => p.Contains("Puce", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Bright Yellow on Blue")]
    [InlineData("brightyellow ON blue")]
    public void Colours_are_written_as_ZCOLORS_INI_writes_them(string text)
    {
        Assert.True(StyleText.TryParse(text, out var style, out _));
        Assert.Equal(Style.Colors(Color.BrightYellow, Color.Blue), style);
    }

    [Fact]
    public void RGB_the_terminals_own_colours_and_attributes_are_styles_too()
    {
        Assert.True(StyleText.TryParse("#FFFF55 on Default bold underline", out var style, out _));

        Assert.Equal(new Style { Foreground = VgaBrightYellow, Background = Color.Default, Bold = true, Underline = true }, style);
        Assert.False(StyleText.TryParse("Yellow on", out _, out var why));
        Assert.Contains("missing", why, StringComparison.Ordinal);
    }
}
