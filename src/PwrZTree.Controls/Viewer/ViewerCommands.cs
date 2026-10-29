using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// A viewer's VIEW command line: its own commands, then the letter commands
/// its host binds within its reach (<see cref="Element.ReachableCommands"/>:
/// Edit, eXecute), Quit last. So the line shows what works in the viewer,
/// the host's commands too, and nothing that does not.
/// </summary>
internal static class ViewerCommands
{
    private const string Quit = "&Quit";

    /// <summary><paramref name="own"/> with the host's letter commands reachable from <paramref name="view"/> before Quit.</summary>
    public static string[] With(Element view, IReadOnlyList<string> own)
    {
        // A host command whose letter the view already takes is the view's (it handles the key first).
        var taken = own.SelectMany(label => RoutedCommand.LabelRuns(label))
            .Where(run => run.IsKey && run.Text.Length == 1)
            .Select(run => char.ToLowerInvariant(run.Text[0]))
            .ToHashSet();
        var host = view.ReachableCommands()
            .Select(binding => binding.Command)
            .Where(command => command.Placement == CommandPlacement.Letters && command.AccessKey is { } key && !taken.Contains(char.ToLowerInvariant(key)))
            .Select(command => command.Label);
        return [.. own.Where(label => label != Quit), .. host, .. own.Where(label => label == Quit)];
    }
}
