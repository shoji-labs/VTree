using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>ZTW's command menu: made from the commands within reach, and its status line.</summary>
public class CommandMenuTests
{
    private const int Rows = 1;
    private const int Columns = 60;
    private const string RenameLabel = "&Rename";
    private const string HelpLabel = "{F1} Help";
    private const string QuitLabel = "&Quit";
    private const string CopyLabel = "&Copy";
    private const string BranchLabel = "&Branch";
    private const string HelpOnlyLabel = "Hidden";
    private const string TreeTitle = "TREE";
    private const string CommandsTitle = "COMMANDS";

    [Fact]
    public void The_menu_has_the_letters_by_key_over_two_lines_quit_last_and_the_keys_in_order()
    {
        var quit = new RoutedCommand(QuitLabel) { Last = true };
        var commands = new[]
        {
            new RoutedCommand(RenameLabel), quit, new RoutedCommand(CopyLabel), new RoutedCommand(BranchLabel),
            new RoutedCommand(HelpLabel, null, new KeyInput(KeyCode.F1)), new RoutedCommand(HelpOnlyLabel, null, new KeyInput(KeyCode.F2)),
        };

        var (letters, more, keys) = CommandLine.MenuOf(TreeTitle, commands);

        Assert.Equal(TreeTitle, letters.Title);
        Assert.Equal([BranchLabel, CopyLabel], letters.Commands);
        Assert.Equal(CommandsTitle, more.Title);
        Assert.Equal([RenameLabel, QuitLabel], more.Commands);
        Assert.Equal([HelpLabel], keys.Commands);
    }

    [Fact]
    public void The_key_line_has_enter_first_then_the_function_keys_in_order_then_the_rest()
    {
        const string sortLabel = "{Alt+S} Sort";
        const string refreshLabel = "{F3} Refresh";
        const string enterLabel = "{◄─┘} Items";
        var commands = new[]
        {
            new RoutedCommand(sortLabel, null, new KeyInput(KeyCode.Character, 's', KeyModifiers.Alt)),
            new RoutedCommand(refreshLabel, null, new KeyInput(KeyCode.F3)),
            new RoutedCommand(HelpLabel, null, new KeyInput(KeyCode.F1)),
            new RoutedCommand(enterLabel),
        };

        var (_, _, keys) = CommandLine.MenuOf(TreeTitle, commands);

        Assert.Equal([enterLabel, HelpLabel, refreshLabel, sortLabel], keys.Commands);
    }

    [Fact]
    public void A_status_line_turns_a_ring_before_its_message_only_while_its_read_runs()
    {
        const int firstRow = 0;
        var text = "reading 40 folders of Demo: to tag…";
        var reading = new TaskCompletionSource();
        var menu = new CommandMenu { Bounds = new Rect(0, 0, Rows, Columns) };
        var screen = new Screen(Rows, Columns, new UiThread());
        screen.Add(menu);
        var surface = new Surface(Rows, Columns);

        menu.Lines = [CommandLine.Message(text) with { Work = reading.Task }];
        screen.Render(surface);
        var running = surface.RowText(firstRow);
        reading.SetResult();
        screen.Render(surface);
        var done = surface.RowText(firstRow);

        Assert.StartsWith($"{BusyRing.Ring[menu.Ring.Frame % BusyRing.Ring.Count]} {text}", running, StringComparison.Ordinal);
        Assert.StartsWith(text, done, StringComparison.Ordinal); // ended: the message alone
    }
}
