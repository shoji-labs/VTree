using PwrZTree.Terminal;

namespace PwrZTree.Tests;

/// <summary>A recorded demo's script: keys, typed text, pauses and captions.</summary>
public class PlayScriptTests
{
    private const string Typed = "*.log";
    private const string Caption = "Tag, then copy";
    private const string Expected = "to:";
    private const double Seconds = 1.5;
    private const int Times = 3;

    [Fact]
    public void Keys_chords_repeats_text_pauses_and_captions_are_steps_and_comments_are_not()
    {
        var steps = PlayScript.Parse(["# a comment", "", "Down*3", "Ctrl+T", "Shift+F10", "t", $"type {Typed}", $"wait {Seconds}", $"say {Caption}", $"expect {Expected}"]);

        Assert.Equal(8, steps.Count);
        Assert.Equal(Enumerable.Repeat(new KeyInput(KeyCode.Down), Times), steps[0].Keys);
        Assert.Equal([new KeyInput(KeyCode.Character, 't', KeyModifiers.Control)], steps[1].Keys); // lower case, as a terminal sends it
        Assert.Equal([new KeyInput(KeyCode.F10, Modifiers: KeyModifiers.Shift)], steps[2].Keys);
        Assert.Equal([new KeyInput(KeyCode.Character, 't')], steps[3].Keys);
        Assert.Equal(Typed, string.Concat(steps[4].Keys.Select(k => k.Character)));
        Assert.Equal(TimeSpan.FromSeconds(Seconds), steps[5].Pause);
        Assert.Empty(steps[5].Keys);
        Assert.Equal(Caption, steps[6].Caption);
        Assert.Equal(Expected, steps[7].Expect);
        Assert.Empty(steps[7].Keys);
    }

    [Fact]
    public void A_signal_is_a_file_name_and_its_text_for_the_recorder()
    {
        const string name = "resize", text = "0.6";

        var step = PlayScript.Parse([$"signal {name} {text}"]).Single();

        Assert.Equal((name, text), step.Signal);
        Assert.Empty(step.Keys);
    }

    [Fact]
    public void A_drag_names_a_window_maybe_with_spaces_and_the_cells()
    {
        const string window = "eXecute Demo:";
        const int cells = -12;

        var step = PlayScript.Parse([$"drag {window} {cells}"]).Single();

        Assert.Equal((window, cells), step.Drag);
    }

    [Fact]
    public void A_line_that_is_not_a_step_names_itself()
    {
        const string bad = "Hyper+X";

        var error = Assert.Throws<FormatException>(() => PlayScript.Parse([bad]));

        Assert.Contains("Hyper", error.Message, StringComparison.Ordinal);
    }
}
