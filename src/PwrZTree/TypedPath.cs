using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// What the user types at an item prompt (<c>Copy to:</c>): a PowerShell
/// path, relative to <c>$PWD</c> (which is the UI's location, rule 4), on
/// any drive or provider, completed by PowerShell itself.
/// </summary>
public static class TypedPath
{
    private const string CompleteScript = "param($line, $at) TabExpansion2 -inputScript $line -cursorColumn $at";

    /// <summary>
    /// The full path of <paramref name="typed"/>: drive-qualified (<c>Demo:\dst</c>)
    /// when a drive holds it, else provider-qualified. Thread jobs start
    /// elsewhere than <c>$PWD</c>, so a relative path must not reach them.
    /// It need not exist (a copy's new name). Call on the user's pipeline
    /// thread.
    /// </summary>
    public static string Resolve(SessionState session, string typed)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(typed);
        var native = session.Path.GetUnresolvedProviderPathFromPSPath(typed, out var provider, out var drive);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal; // as the providers compare
        if (drive is not null && drive.Root.Length > 0 && native.StartsWith(drive.Root, comparison) && IsBoundary(native, drive.Root))
        {
            var rest = native[drive.Root.Length..].TrimStart('\\', '/');
            return SessionMode.DriveRoot(drive) + rest;
        }

        return $"{provider.Name}::{native}";
    }

    // The root ends where a path segment does (C:\a holds C:\a\b, not C:\ab).
    private static bool IsBoundary(string path, string root) =>
        path.Length == root.Length || root[^1] is '\\' or '/' || path[root.Length] is '\\' or '/';

    /// <summary>
    /// <see cref="Complete"/> off the UI thread (completing a path reads the
    /// drive): in <paramref name="space"/> (the user's profiles loaded, so
    /// their argument completers count), at <paramref name="location"/>, the
    /// user's <c>$PWD</c> (with <paramref name="drive"/> mirrored there).
    /// </summary>
    public static async Task<PromptCompletion?> CompleteAsync(ConsoleSpace space, DriveSpec? drive, string location, string command, string line, int cursor)
    {
        ArgumentNullException.ThrowIfNull(space);
        var request = new CompletionRequest(drive, location, command, line, cursor);
        return await space.InvokeAsync(request.Complete).ConfigureAwait(false);
    }

    private sealed record CompletionRequest(DriveSpec? Drive, string Location, string Command, string Line, int Cursor)
    {
        public PromptCompletion? Complete(SessionState space)
        {
            ConsoleSpace.Mirror(space, Drive);
            space.Path.SetLocation(Location);
            return TypedPath.Complete(space, Command, Line, Cursor);
        }
    }

    /// <summary>
    /// PowerShell's completion for the line as an argument of
    /// <paramref name="command"/> (<c>Copy-Item -Destination</c>), so paths on
    /// any provider and registered argument completers work as at the prompt
    /// (rule 5). Call on <paramref name="session"/>'s own thread, never the
    /// UI's (<see cref="CompleteAsync"/>).
    /// </summary>
    public static PromptCompletion? Complete(SessionState session, string command, string line, int cursor)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(line);
        var prefix = command + " ";
        var result = session.InvokeCommand.InvokeScript(CompleteScript, prefix + line, prefix.Length + cursor)
            .Select(o => o.BaseObject).OfType<CommandCompletion>().FirstOrDefault();
        if (result is null || result.CompletionMatches.Count == 0 || result.ReplacementIndex < prefix.Length)
        {
            return null;
        }

        return new PromptCompletion(result.ReplacementIndex - prefix.Length, result.ReplacementLength, result.CompletionMatches.Select(m => m.CompletionText).ToList());
    }
}
