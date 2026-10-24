using PwrZTree.Terminal;

namespace PwrZTree.Tests;

/// <summary>The hotkey's chord, as the UI sees the key that leaves.</summary>
public sealed class SessionHotKeyTests
{
    [Theory]
    [InlineData("Alt+z", KeyCode.Character, 'z', KeyModifiers.Alt)]
    [InlineData("Ctrl+Alt+t", KeyCode.Character, 't', KeyModifiers.Control | KeyModifiers.Alt)]
    [InlineData("F11", KeyCode.F11, '\0', KeyModifiers.None)]
    [InlineData("shift+f2", KeyCode.F2, '\0', KeyModifiers.Shift)]
    public void A_chord_is_the_key_it_sends(string chord, KeyCode code, char character, KeyModifiers modifiers) =>
        Assert.Equal(new KeyInput(code, character, modifiers), SessionHotKey.KeyOf(chord));

    [Theory]
    [InlineData("Hyper+z")]
    [InlineData("Alt+")]
    [InlineData("Alt+Character")]
    [InlineData("Banana")]
    public void A_chord_it_cannot_read_is_no_key(string chord) => Assert.Null(SessionHotKey.KeyOf(chord));

    [Fact]
    public void Importing_outside_an_interactive_console_binds_nothing()
    {
        using var engine = new Engine();
        engine.Run("Import-Module -Assembly ([PwrZTree.SessionHotKey].Assembly)");

        Assert.Null(SessionHotKey.Chord);
    }

    [Fact]
    public void Ztw_is_Enter_ZTree()
    {
        using var engine = new Engine();
        engine.Run("Import-Module -Assembly ([PwrZTree.SessionHotKey].Assembly)");

        Assert.Equal("Enter-ZTree", engine.Invoke<string>("(Get-Command ztw).ResolvedCommandName"));
    }
}
