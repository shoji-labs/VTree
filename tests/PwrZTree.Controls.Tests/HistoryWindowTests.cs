using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>ZTW's history window: the lists of a prompt, marks, filters, sorts, Tab between lists.</summary>
public class HistoryWindowTests
{
    private const string Files = "ws";
    private const string Dirs = "dn";
    private const string Newest = "*<_>:001:.*";
    private const string Middle = "\"v2\"final\"";
    private const string Oldest = "a1.txt";
    private const string Folder = "newdir";
    private const char Kept = '+';
    private const char LetterB = 'B';
    private const int Height = 30;
    private const int Width = 100;
    private const int PromptRow = 25;
    private const int PromptRows = 3;

    private sealed class FakeStore : IHistoryStore
    {
        public Dictionary<string, List<HistoryItem>> Lists { get; } = new()
        {
            [Files] = [new(Newest), new(Middle, LetterB), new(Oldest)],
            [Dirs] = [new(Folder)],
        };

        public IReadOnlyList<HistoryItem> Read(string list) => Lists.TryGetValue(list, out var items) ? items.ToList() : [];

        public void Add(string list, string text) => Lists[list].Insert(0, new HistoryItem(text));

        public bool Remove(string list, string text) => Lists[list].RemoveAll(i => i.Text == text && i.Mark is null) > 0;

        public bool SetMark(string list, string text, char? mark)
        {
            var items = Lists[list];
            if (mark is { } m && m != Kept && items.Any(i => i.Mark == m && i.Text != text))
            {
                return false;
            }

            var at = items.FindIndex(i => i.Text == text);
            items[at] = items[at] with { Mark = mark };
            return true;
        }
    }

    private static readonly IReadOnlyList<HistoryMode> Modes = [new("File", Files), new("Dir", Dirs)];

    private static (Screen Screen, PromptBar Prompt, FakeStore Store, List<string> Accepted) Prompt()
    {
        var screen = new Screen(Height, Width, new UiThread());
        var store = new FakeStore();
        var prompt = screen.Add(new PromptBar("RENAME:", "a.txt", new LineEditor("to:", "a.txt") { ReplaceOnType = true })
        {
            Bounds = new Rect(PromptRow, 0, PromptRows, Width),
            HistoryStore = store,
            HistoryModes = Modes,
            AppendSeparator = "|",
        });
        var accepted = new List<string>();
        prompt.Accepted += (s, e) => accepted.Add(e.Text);
        screen.Focus.Focus(prompt);
        return (screen, prompt, store, accepted);
    }

    private static void Press(Screen screen, KeyCode key, KeyModifiers modifiers = KeyModifiers.None) =>
        screen.Dispatch(new KeyInput(key, '\0', modifiers));

    private static void Type(Screen screen, char c, KeyModifiers modifiers = KeyModifiers.None) =>
        screen.Dispatch(new KeyInput(KeyCode.Character, c, modifiers));

    [Fact]
    public void Up_opens_the_window_above_the_prompt_oldest_at_the_top_on_the_newest()
    {
        var (screen, prompt, _, _) = Prompt();

        Press(screen, KeyCode.Up);

        var window = prompt.Window!;
        Assert.Same(window, screen.Focus.Focused);
        Assert.Equal([Oldest, Middle, Newest], window.Shown.Select(i => i.Text));
        Assert.Equal(Newest, window.Current!.Text);
        Assert.True(window.Bounds.Bottom <= PromptRow); // above the prompt

        var surface = new Surface(Height, Width);
        screen.Render(surface);
        var mark = LetterB.ToString();
        Assert.Contains(mark + " " + Middle, string.Join("\n", Enumerable.Range(0, Height).Select(surface.RowText)), StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_takes_the_entry_into_the_line_and_closes()
    {
        var (screen, prompt, _, accepted) = Prompt();
        Press(screen, KeyCode.Down); // at the oldest

        Press(screen, KeyCode.Enter);

        Assert.Null(prompt.Window);
        Assert.Equal(Oldest, prompt.Editor.Text);
        Assert.Same(prompt, screen.Focus.Focused);
        Assert.Empty(accepted);
    }

    [Fact]
    public void A_bookmark_letter_takes_its_entry_and_Alt_with_it_does_it()
    {
        var (screen, prompt, _, accepted) = Prompt();
        Press(screen, KeyCode.Up);

        Type(screen, char.ToLowerInvariant(LetterB));
        Assert.Equal(Middle, prompt.Editor.Text);

        Type(screen, LetterB, KeyModifiers.Alt); // at the prompt: recall and accept
        Assert.Equal([Middle], accepted);
    }

    [Fact]
    public void Ins_keeps_Ctrl_letter_bookmarks_and_a_letter_in_use_goes_to_its_entry()
    {
        var (screen, prompt, store, _) = Prompt();
        Press(screen, KeyCode.Up);
        var window = prompt.Window!;

        Press(screen, KeyCode.Insert);
        Assert.Equal(Kept, store.Lists[Files][0].Mark);

        Press(screen, KeyCode.Home);
        Type(screen, LetterB, KeyModifiers.Control); // B is the middle one's: go there
        Assert.Equal(Middle, window.Current!.Text);

        var letterC = 'C';
        Press(screen, KeyCode.Home);
        Type(screen, letterC, KeyModifiers.Control);
        Assert.Equal(letterC, store.Lists[Files][^1].Mark);
    }

    [Fact]
    public void Del_removes_only_unmarked_entries()
    {
        var (screen, prompt, store, _) = Prompt();
        Press(screen, KeyCode.Up);
        Press(screen, KeyCode.Up); // the bookmarked one

        Press(screen, KeyCode.Delete);
        Assert.Contains(store.Lists[Files], i => i.Text == Middle);

        Press(screen, KeyCode.Home);
        Press(screen, KeyCode.Delete);
        Assert.DoesNotContain(store.Lists[Files], i => i.Text == Oldest);
        Assert.Equal(Middle, prompt.Window!.Current!.Text);
    }

    [Fact]
    public void Left_and_Right_filter_Alt_sorts_and_Tab_switches_lists()
    {
        var (screen, prompt, _, _) = Prompt();
        Press(screen, KeyCode.Up);
        var window = prompt.Window!;

        Press(screen, KeyCode.Right);
        Assert.Equal(HistoryFilter.Marked, window.Filter);
        Assert.Equal([Middle], window.Shown.Select(i => i.Text));
        Press(screen, KeyCode.Left);

        Press(screen, KeyCode.Right, KeyModifiers.Alt);
        Assert.Equal(HistorySort.Mark, window.Sort);
        Assert.Equal(Middle, window.Shown[0].Text);

        Press(screen, KeyCode.Tab);
        Assert.Equal(Dirs, window.Modes[window.Mode].List);
        Assert.Equal([Folder], window.Shown.Select(i => i.Text));
    }

    [Fact]
    public void Bar_appends_with_the_separator_and_the_window_stays()
    {
        var (screen, prompt, _, _) = Prompt();
        Press(screen, KeyCode.Up);
        Press(screen, KeyCode.Up);
        Type(screen, '|');
        Press(screen, KeyCode.Down);
        Type(screen, '|');

        Assert.NotNull(prompt.Window);
        Assert.Equal("a.txt|" + Middle + "|" + Newest, prompt.Editor.Text);
        Press(screen, KeyCode.Escape);
        Assert.Null(prompt.Window);
    }

    [Fact]
    public void F3_recalls_the_newest_and_Alt_Up_keeps_the_line()
    {
        var (screen, prompt, store, _) = Prompt();

        Press(screen, KeyCode.F3);
        Assert.Equal(Newest, prompt.Editor.Text);

        var typed = "x.txt";
        Type(screen, 'x', KeyModifiers.Control); // no entry marked X: nothing happens
        prompt.Editor.Replace(0, prompt.Editor.Text.Length, typed);
        Press(screen, KeyCode.Up, KeyModifiers.Alt);
        Assert.Equal(typed, store.Lists[Files][0].Text);
        Assert.Null(prompt.Window);
    }
}
