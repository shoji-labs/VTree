using ShojiTty.Terminal;

namespace VTree.Tests;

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
        engine.Run("Import-Module -Assembly ([VTree.SessionHotKey].Assembly)");

        Assert.Null(SessionHotKey.Chord);
    }

    [Theory]
    [InlineData("/", "/", "/", "/")] // Linux and macOS: the file system's drive is named for its root
    [InlineData("C", @"C:\", @"C:\", "C:")]
    [InlineData("Temp", "/tmp/", @"Temp:\", "Temp:")]
    public void A_drive_is_entered_at_its_root(string name, string root, string expectedRoot, string expectedLabel)
    {
        using var engine = new Engine();
        var fileSystem = engine.Invoke<System.Management.Automation.ProviderInfo>("Get-PSProvider FileSystem");
        var drive = new System.Management.Automation.PSDriveInfo(name, fileSystem, root, string.Empty, null);

        Assert.Equal(expectedRoot.Replace('\\', fileSystem.ItemSeparator), SessionMode.DriveRoot(drive)); // was "/:/" on a Mac
        Assert.Equal(expectedLabel, SessionMode.DriveLabel(drive));
    }

    [Theory]
    [InlineData("vtree")]
    [InlineData("xtree")] // what an XTree user types
    [InlineData("ztw")] // what a ZTreeWin user types
    public void Its_short_names_are_Enter_VTree(string alias)
    {
        using var engine = new Engine();
        engine.Run("Import-Module -Assembly ([VTree.SessionHotKey].Assembly)");

        Assert.Equal("Enter-VTree", engine.Invoke<string>($"(Get-Command {alias}).ResolvedCommandName"));
    }
}
