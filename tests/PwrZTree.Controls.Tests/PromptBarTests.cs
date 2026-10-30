using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The item prompt: ZTW's lines in the command menu's place, modal, with completion and history.</summary>
public class PromptBarTests
{
    private const int ScreenRows = 3;
    private const int ScreenColumns = 60;

    private static (Screen Screen, PromptBar Prompt, List<string> Root) Show(LineEditor editor, string title = "COPY item:", string subject = "notes.txt")
    {
        var screen = new Screen(ScreenRows, ScreenColumns, new UiThread());
        var prompt = screen.Add(new PromptBar(title, subject, editor) { Bounds = new Rect(0, 0, ScreenRows, ScreenColumns) });
        var reachedRoot = new List<string>();
        screen.KeyPressed += (s, e) => reachedRoot.Add(e.Key.ToString()); // the windows' commands listen here
        screen.Focus.Focus(prompt);
        return (screen, prompt, reachedRoot);
    }

    private static void Type(Screen screen, string text)
    {
        foreach (var c in text)
        {
            screen.Dispatch(new KeyInput(KeyCode.Character, c));
        }
    }

    [Fact]
    public void It_shows_what_is_acted_on_the_line_and_its_keys()
    {
        const string title = "COPY item:", subject = "notes.txt", label = "to:", typed = "dst";
        const int subjectRow = 0, lineRow = 1, keysRow = 2;
        var editor = new LineEditor(label.PadRight(CommandMenu.TitleWidth - 1), typed);
        var (screen, _, _) = Show(editor, title, subject);
        var surface = new Surface(ScreenRows, ScreenColumns);

        screen.Render(surface);

        var subjectColumn = Math.Max(CommandMenu.TitleWidth, title.Length + 1); // a long title pushes the subject on
        Assert.StartsWith(title.PadRight(subjectColumn) + subject, surface.RowText(subjectRow));
        Assert.StartsWith(label.PadRight(CommandMenu.TitleWidth) + typed, surface.RowText(lineRow));
        Assert.Contains("OK", surface.RowText(keysRow), StringComparison.Ordinal);
        Assert.Contains("Esc", surface.RowText(keysRow), StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_accepts_the_line_and_no_key_reaches_the_windows()
    {
        const string typed = "..\\dst";
        var (screen, prompt, reachedRoot) = Show(new LineEditor("to:"));
        string? accepted = null;
        prompt.Accepted += (s, e) => accepted = e.Text;

        Type(screen, typed);   // c, m, r... are commands elsewhere: not while the prompt reads
        screen.Dispatch(new KeyInput(KeyCode.Enter));

        Assert.Equal(typed, accepted);
        Assert.Empty(reachedRoot);
    }

    [Fact]
    public void Esc_cancels()
    {
        var (screen, prompt, _) = Show(new LineEditor("to:"));
        var cancelled = false;
        prompt.Cancelled += (s, e) => cancelled = true;

        screen.Dispatch(new KeyInput(KeyCode.Escape));

        Assert.True(cancelled);
    }

    [Fact]
    public void Tab_steps_through_the_completions_and_Shift_Tab_steps_back()
    {
        const string typed = "cd d";
        const int wordStart = 3, wordLength = 1;
        string[] choices = ["dst", "docs", "data"];
        var (screen, prompt, _) = Show(new LineEditor("to:", typed));
        var completer = new Completer(new PromptCompletion(wordStart, wordLength, choices));
        prompt.Complete = completer.CompleteAsync;
        var tab = new KeyInput(KeyCode.Tab);
        var shiftTab = new KeyInput(KeyCode.Tab, '\0', KeyModifiers.Shift);
        string Line() => prompt.Editor.Text;
        var before = typed[..wordStart];

        screen.Dispatch(tab);
        Assert.Equal(before + choices[0], Line());
        screen.Dispatch(tab);
        Assert.Equal(before + choices[1], Line());
        screen.Dispatch(shiftTab);
        Assert.Equal(before + choices[0], Line());
        screen.Dispatch(shiftTab);
        Assert.Equal(before + choices[^1], Line());   // round the end
        Assert.Equal(1, completer.Asked);               // asked once, then stepped

        Type(screen, "/");                              // another key keeps the choice
        Assert.Equal(before + choices[^1] + "/", Line());
    }

    [Fact]
    public void Completions_that_come_after_the_line_changed_are_dropped_and_a_ring_turns_meanwhile()
    {
        const string typed = "cd d";
        const string more = "x";
        const int wordStart = 3, wordLength = 1;
        string[] choices = ["dst"];
        var (screen, prompt, _) = Show(new LineEditor("to:", typed));
        var late = new TaskCompletionSource<PromptCompletion?>();
        var completer = new Completer(late.Task);
        prompt.Complete = completer.CompleteAsync;

        screen.Dispatch(new KeyInput(KeyCode.Tab));
        var waiting = BusyRing.IsRunning(prompt.Completing);
        Type(screen, more);
        late.SetResult(new PromptCompletion(wordStart, wordLength, choices));

        Assert.True(waiting);
        Assert.Equal(typed + more, prompt.Editor.Text);
    }

    // Completions as a host gives them: at once, or when a task ends.
    private sealed class Completer
    {
        private readonly Task<PromptCompletion?> _answer;

        public Completer(PromptCompletion answer) => _answer = Task.FromResult<PromptCompletion?>(answer);

        public Completer(Task<PromptCompletion?> answer) => _answer = answer;

        public int Asked { get; private set; }

        public Task<PromptCompletion?> CompleteAsync(string line, int cursor)
        {
            Asked++;
            return _answer;
        }
    }

    [Fact]
    public void Up_recalls_PowerShell_history()
    {
        string[] history = ["C:\\newest", "C:\\older"];
        var (screen, prompt, _) = Show(new LineEditor("to:") { History = history });

        screen.Dispatch(new KeyInput(KeyCode.Up));

        Assert.Equal(history[0], prompt.Editor.Text);
    }

    [Fact]
    public void A_message_line_is_shown_as_written()
    {
        const string message = "Copied Tom & Jerry {1}.txt → dst";
        const int messageRow = 0;
        var screen = new Screen(ScreenRows, ScreenColumns, new UiThread());
        screen.Add(new CommandMenu { Bounds = new Rect(0, 0, ScreenRows, ScreenColumns), Lines = [CommandLine.Message(message)] });
        var surface = new Surface(ScreenRows, ScreenColumns);

        screen.Render(surface);

        Assert.StartsWith(message, surface.RowText(messageRow));   // & and braces are text here, not keys
    }
}
