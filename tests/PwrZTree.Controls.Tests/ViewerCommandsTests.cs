using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The viewer's VIEW line shows its host's commands within reach (Edit), Quit still last.</summary>
public class ViewerCommandsTests
{
    private const string EditLabel = "&Edit";
    private const string QuitLabel = "&Quit";

    private static (Element Host, ViewerView View) InHost()
    {
        var host = new Element();
        var view = host.Add(new ViewerView(new ViewerModel(new MemoryByteSource(ReadOnlyMemory<byte>.Empty))));
        return (host, view);
    }

    [Fact]
    public void A_hosts_letter_command_shows_before_quit()
    {
        var (host, view) = InHost();
        host.CommandBindings.Add(new CommandBinding(new RoutedCommand(EditLabel), () => { }));

        var commands = view.Commands.Commands;

        Assert.Equal([EditLabel, QuitLabel], commands.TakeLast(2));
    }

    [Fact]
    public void A_host_command_that_cannot_run_or_whose_letter_the_viewer_takes_is_not_shown()
    {
        const string hexLabel = "He&x"; // its key is x: free in the viewer
        const string takenLabel = "&Hold"; // h: the viewer's Hex
        var (host, view) = InHost();
        host.CommandBindings.Add(new CommandBinding(new RoutedCommand(EditLabel), () => { }, () => false));
        host.CommandBindings.Add(new CommandBinding(new RoutedCommand(takenLabel), () => { }));
        host.CommandBindings.Add(new CommandBinding(new RoutedCommand(hexLabel), () => { }));

        var commands = view.Commands.Commands;

        Assert.DoesNotContain(EditLabel, commands);
        Assert.DoesNotContain(takenLabel, commands);
        Assert.Contains(hexLabel, commands);
        Assert.Equal(QuitLabel, commands[^1]);
    }
}
