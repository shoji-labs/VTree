using ShojiTty.Terminal;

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

    // PSReadLine's console as far as these tests go: its members' names and shapes (its IConsole).
    public interface IReadLineConsole
    {
        int CursorLeft { get; set; }

        int CursorTop { get; set; }

        int BufferWidth { get; set; }

        int WindowHeight { get; set; }

        void SetCursorPosition(int left, int top);

        void Write(string s);

        void WriteLine(string s);

        void BlankRestOfLine();
    }

    private const int ConsoleWidth = 200;
    private const int ConsoleHeight = 50;

    // The real console: as wide as the terminal, and it records what reaches it.
    private sealed class RealConsole : IReadLineConsole
    {
        public List<string> Written { get; } = [];

        public int CursorLeft { get; set; }

        public int CursorTop { get; set; }

        public int BufferWidth { get; set; } = ConsoleWidth;

        public int WindowHeight { get; set; } = ConsoleHeight;

        public void SetCursorPosition(int left, int top) => (CursorLeft, CursorTop) = (left, top);

        public void Write(string s) => Written.Add(s);

        public void WriteLine(string s) => Written.Add(s);

        public void BlankRestOfLine() => Written.Add(string.Empty);
    }

    // A pane that records what is drawn in it; text moves its cursor right.
    private sealed class RecordingPane(int rows, int columns) : IPromptPane
    {
        public List<string> Drawn { get; } = [];

        public (int Row, int Column) Cursor { get; private set; }

        public (int Rows, int Columns) Size => (rows, columns);

        public void Write(string text)
        {
            Drawn.Add(text);
            Cursor = (Cursor.Row, Cursor.Column + text.Length);
        }

        public void MoveTo(int row, int column) => Cursor = (row, column);

        public void EraseToEndOfLine() => Drawn.Add("<erase>");

        public void ShowCursor(bool visible) => Drawn.Add(visible ? "<show>" : "<hide>");
    }

    private static (IReadLineConsole Console, RealConsole Real, PromptConsole StandIn) StandIn()
    {
        var real = new RealConsole();
        var console = System.Reflection.DispatchProxy.Create<IReadLineConsole, PromptConsole>();
        var standIn = (PromptConsole)(object)console;
        standIn.Target = real;
        return (console, real, standIn);
    }

    [Fact]
    public void With_a_pane_PSReadLine_draws_measures_and_moves_in_the_pane_not_on_the_console()
    {
        const int paneRows = 12, paneColumns = 80;
        const int row = 3, column = 7;
        const string typed = "dir";
        var (console, real, standIn) = StandIn();
        var pane = new RecordingPane(paneRows, paneColumns);
        standIn.Pane = pane;

        var width = console.BufferWidth;
        var height = console.WindowHeight;
        console.SetCursorPosition(column, row);
        console.Write(typed);
        var (left, top) = (console.CursorLeft, console.CursorTop);
        console.BlankRestOfLine();

        Assert.Equal((paneColumns, paneRows), (width, height)); // it wraps at the pane's edge, not the terminal's
        Assert.Equal((column + typed.Length, row), (left, top));
        Assert.Equal([typed, "<erase>"], pane.Drawn);
        Assert.Empty(real.Written);
        Assert.Equal((0, 0), (real.CursorLeft, real.CursorTop)); // the console's own cursor was never moved
    }

    [Fact]
    public void Without_a_pane_the_console_itself_is_drawn_on()
    {
        const string typed = "dir";
        var (console, real, _) = StandIn();

        console.Write(typed);

        Assert.Equal(ConsoleWidth, console.BufferWidth);
        Assert.Equal([typed], real.Written);
    }

    [Fact]
    public void Without_PSReadLine_nothing_is_installed() =>
        Assert.Null(PromptInput.Install());   // the test host has no PSReadLine loaded
}
