using PwrZTree.Terminal;

namespace PwrZTree.Tests;

/// <summary>Keys PwrZTree reads, handed to PSReadLine as a Windows console would have reported them.</summary>
public class PromptInputTests
{
    [Theory]
    [InlineData(KeyCode.Character, 'a', KeyModifiers.None, 'a', ConsoleKey.A, false, false)]
    [InlineData(KeyCode.Character, 'A', KeyModifiers.None, 'A', ConsoleKey.A, true, false)]
    [InlineData(KeyCode.Character, 'r', KeyModifiers.Control, '\u0012', ConsoleKey.R, false, true)]
    [InlineData(KeyCode.Character, '7', KeyModifiers.None, '7', ConsoleKey.D7, false, false)]
    [InlineData(KeyCode.Character, ' ', KeyModifiers.None, ' ', ConsoleKey.Spacebar, false, false)]
    [InlineData(KeyCode.Enter, '\0', KeyModifiers.None, '\r', ConsoleKey.Enter, false, false)]
    [InlineData(KeyCode.Tab, '\0', KeyModifiers.Shift, '\t', ConsoleKey.Tab, true, false)]
    [InlineData(KeyCode.Up, '\0', KeyModifiers.None, '\0', ConsoleKey.UpArrow, false, false)]
    [InlineData(KeyCode.Left, '\0', KeyModifiers.Control, '\0', ConsoleKey.LeftArrow, false, true)]
    [InlineData(KeyCode.F12, '\0', KeyModifiers.None, '\0', ConsoleKey.F12, false, false)]
    public void Keys_become_console_keys(KeyCode code, char character, KeyModifiers modifiers, char keyChar, ConsoleKey key, bool shift, bool control)
    {
        var info = PromptInput.ToConsoleKey(new KeyInput(code, character, modifiers));

        Assert.NotNull(info);
        Assert.Equal(keyChar, info.Value.KeyChar);
        Assert.Equal(key, info.Value.Key);
        Assert.Equal(shift, info.Value.Modifiers.HasFlag(ConsoleModifiers.Shift));
        Assert.Equal(control, info.Value.Modifiers.HasFlag(ConsoleModifiers.Control));
    }

    [Fact]
    public void Without_PSReadLine_nothing_is_installed() =>
        Assert.Null(PromptInput.Install());   // the test host has no PSReadLine loaded
}
