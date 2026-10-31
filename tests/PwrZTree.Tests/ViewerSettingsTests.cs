namespace PwrZTree.Tests;

/// <summary>The text viewer's toggles (L, U) are kept in the user's Settings.psd1 for the next session.</summary>
public sealed class ViewerSettingsTests : IDisposable
{
    private const string NotABoolean = "maybe";

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-viewer-settings-").FullName;

    public ViewerSettingsTests()
    {
        var profile = Path.Combine(_dir, "profile", "profile.ps1");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Nothing_kept_shows_no_line_numbers_and_colours_source()
    {
        var settings = new ViewerSettings();

        settings.Read(_engine.Session);

        Assert.False(settings.LineNumbers);
        Assert.True(settings.SyntaxColors);
        Assert.Empty(settings.Problems);
    }

    [Fact]
    public void The_toggles_kept_are_what_the_next_session_starts_with()
    {
        var turnedOn = true.ToString();
        var turnedOff = false.ToString();
        UserSettings.Set(_engine.Session, ViewerSettings.LineNumbersSetting, turnedOn);
        UserSettings.Set(_engine.Session, ViewerSettings.SyntaxColorsSetting, turnedOff);
        var next = new ViewerSettings();

        next.Read(_engine.Session);

        Assert.True(next.LineNumbers);
        Assert.False(next.SyntaxColors);
        Assert.Empty(next.Problems);
    }

    [Fact]
    public void A_value_that_is_not_true_or_false_keeps_the_default_and_says_so()
    {
        UserSettings.Set(_engine.Session, ViewerSettings.LineNumbersSetting, NotABoolean);
        var settings = new ViewerSettings();

        settings.Read(_engine.Session);

        Assert.False(settings.LineNumbers);
        Assert.Contains(settings.Problems, p => p.Contains(NotABoolean, StringComparison.Ordinal));
    }
}
