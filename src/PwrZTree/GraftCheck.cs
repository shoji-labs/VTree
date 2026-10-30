using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// What stops a graft (Alt+G, spec DA-05, §3.2.2) before anything is asked:
/// a branch cannot go into itself, nor where it already is; it stays on its
/// provider; off the FileSystem it stays on its drive (a cross-drive move
/// there is refused, as the spec says); and the destination, if it exists,
/// is a container. Read on the user's thread, as <see cref="Operations"/>
/// reads its destination.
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

        if (session.InvokeProvider.Item.Exists(destination, force: true, literalPath: true)
            && !session.InvokeProvider.Item.IsContainer(destination))
        {
            return $"{destination} is not a container: nothing moved";
        }

        return null;
    }

    private static string ProviderPath(SessionState session, string path, out ProviderInfo provider, out PSDriveInfo? drive)
    {
        var resolved = session.Path.GetUnresolvedProviderPathFromPSPath(path, out provider, out drive);
        return resolved.TrimEnd('\\', '/');
    }

    // The path's own separator: a FileSystem path on Windows and a registry key use \, a Unix path /.
    private static char Separator(string path) => path.Contains('\\', StringComparison.Ordinal) ? '\\' : '/';
}
