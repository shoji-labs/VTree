using System.Management.Automation;

namespace PwrZTree;

/// <summary>What is at a graft's destination.</summary>
public enum GraftDestination
{
    /// <summary>Nothing: it is made, after asking.</summary>
    Missing,

    /// <summary>A container: the branch goes into it.</summary>
    Container,

    /// <summary>An item that is not a container: refused.</summary>
    NotContainer,
}

/// <summary>
/// What stops a graft (Alt+G, spec DA-05, §3.2.2) before anything is asked:
/// a branch cannot go into itself, nor where it already is; it stays on its
/// provider; off the FileSystem it stays on its drive (a cross-drive move
/// there is refused, as the spec says). These read nothing, so they run on
/// the user's thread; what is at the destination is read off it
/// (<see cref="DestinationAsync"/>).
/// </summary>
public static class GraftCheck
{
    /// <summary>Why <paramref name="container"/> cannot be grafted into <paramref name="destination"/>, or null when it can.</summary>
    public static string? Refusal(SessionState session, string container, string destination)
    {
        ArgumentNullException.ThrowIfNull(session);
        var from = ProviderPath(session, container, out var fromProvider, out var fromDrive);
        var to = ProviderPath(session, destination, out var toProvider, out var toDrive);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (fromProvider.Name != toProvider.Name)
        {
            return $"{destination} is on {toProvider.Name}, not {fromProvider.Name}: nothing moved";
        }

        if (fromProvider.Name != "FileSystem" && !string.Equals(fromDrive?.Name, toDrive?.Name, StringComparison.OrdinalIgnoreCase))
        {
            return $"{destination} is on another drive: {fromProvider.Name} branches graft within their drive";
        }

        if (string.Equals(to, from, comparison) || to.StartsWith(from + Separator(from), comparison))
        {
            return $"{destination} is inside the branch: it cannot go into itself";
        }

        var parent = ProviderPath(session, session.Path.ParseParent(container, string.Empty), out _, out _);
        if (string.Equals(to, parent, comparison))
        {
            return $"{destination} is where it is already: nothing moved";
        }

        return null;
    }

    /// <summary>
    /// What is at <paramref name="destination"/>: read in <paramref name="space"/>
    /// (it reads the drive, so never on the UI thread), with
    /// <paramref name="drive"/> mirrored there.
    /// </summary>
    public static async Task<GraftDestination> DestinationAsync(ProviderSpace space, DriveSpec? drive, string destination)
    {
        ArgumentNullException.ThrowIfNull(space);
        const string What = """
            param([string] $Path)
            if (-not (Test-Path -LiteralPath $Path)) { 'Missing' }
            elseif (Test-Path -LiteralPath $Path -PathType Container) { 'Container' }
            else { 'NotContainer' }
            """;
        var found = await space.InvokeAsync(What, new Dictionary<string, object?> { ["Path"] = destination }, drive, CancellationToken.None).ConfigureAwait(false);
        return found.Count > 0 && Enum.TryParse<GraftDestination>(found[0]?.BaseObject as string, out var what) ? what : GraftDestination.Missing;
    }

    private static string ProviderPath(SessionState session, string path, out ProviderInfo provider, out PSDriveInfo? drive)
    {
        var resolved = session.Path.GetUnresolvedProviderPathFromPSPath(path, out provider, out drive);
        return resolved.TrimEnd('\\', '/');
    }

    // The path's own separator: a FileSystem path on Windows and a registry key use \, a Unix path /.
    private static char Separator(string path) => path.Contains('\\', StringComparison.Ordinal) ? '\\' : '/';
}
