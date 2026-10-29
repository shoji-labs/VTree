using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>ZTW's confirmation line: a letter answers, Enter takes the default, Esc cancels.</summary>
public class ConfirmBarTests
{
    private const char QuitKey = 'q';
    private const char OtherKey = 'x';
    private const int Height = 3;
    private const int Width = 60;

    private static (Screen Screen, List<ConfirmChoice> Answers) Open(ConfirmChoice defaultChoice, char? againKey)
    {
        var screen = new Screen(Height, Width, new UiThread());
        var bar = screen.Add(new ConfirmBar("QUIT:", "PwrZTree", "prompt at:", "Z:\\", "Quit PwrZTree?", offerAll: false)
        {
            Default = defaultChoice,
            AgainKey = againKey,
            Bounds = new Rect(0, 0, Height, Width),
        });
        screen.UpdateLayout();
        screen.Focus.Focus(bar);
        var answers = new List<ConfirmChoice>();
        bar.Answered += (s, choice) => answers.Add(choice);
        return (screen, answers);
    }

    [Fact]
    public void The_commands_own_key_again_answers_yes_and_other_letters_do_nothing()
    {
        var (screen, answers) = Open(ConfirmChoice.Yes, QuitKey);

        screen.Dispatch(new KeyInput(KeyCode.Character, OtherKey));
        screen.Dispatch(new KeyInput(KeyCode.Character, char.ToUpperInvariant(QuitKey)));

        Assert.Equal([ConfirmChoice.Yes], answers);
    }

    [Fact]
    public void Enter_takes_the_default_and_Esc_and_N_do_not_say_yes()
    {
        var (screen, answers) = Open(ConfirmChoice.Yes, QuitKey);

        screen.Dispatch(new KeyInput(KeyCode.Enter));
        screen.Dispatch(new KeyInput(KeyCode.Escape));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'n'));

        Assert.Equal([ConfirmChoice.Yes, ConfirmChoice.Cancel, ConfirmChoice.No], answers);
    }

    [Fact]
    public void Without_an_again_key_the_letter_is_not_an_answer()
    {
        var (screen, answers) = Open(ConfirmChoice.No, againKey: null);

        screen.Dispatch(new KeyInput(KeyCode.Character, QuitKey));

        Assert.Empty(answers);
    }

    [Fact]
    public void Quit_is_drawn_in_ZTWs_pattern_the_title_alone_then_the_question_and_No_by_default()
    {
        const string title = "QUIT", question = "Leave PwrZTree?", answers = "[No]  Yes/Quit  Esc Cancel";
        var screen = new Screen(Height, Width, new UiThread());
        screen.Add(new ConfirmBar(title, string.Empty, string.Empty, string.Empty, question, offerAll: false)
        {
            Default = ConfirmChoice.No,
            AgainKey = QuitKey,
            YesLabel = "&Yes/&Quit",
            Bounds = new Rect(0, 0, Height, Width),
        });
        var surface = new Surface(Height, Width);

        screen.Render(surface);

        Assert.Equal(title, surface.RowText(0).Trim());
        Assert.Equal(string.Empty, surface.RowText(1).Trim());
        Assert.StartsWith(question, surface.RowText(2), StringComparison.Ordinal);
        Assert.EndsWith(answers, surface.RowText(2).TrimEnd(), StringComparison.Ordinal);
    }
}
