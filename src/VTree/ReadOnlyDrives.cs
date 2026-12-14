using System.Management.Automation;

namespace VTree;

/// <summary>
/// The drives nothing can be changed on: those a viewer marked
/// <see cref="ViewerEntry.ReadOnly"/> mounted (an archive). What would change
/// one is refused before anything is asked, with the reason for the status
/// line; the provider's own error came only after the prompts and the job.
/// </summary>
/// <remarks>
/// Kept by provider: every drive of a provider that cannot write is
/// read-only, the ones mounted later too.
/// </remarks>
internal sealed class ReadOnlyDrives
{
    private readonly HashSet<string> _providers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A read-only viewer mounted a drive of <paramref name="provider"/>.</summary>
    public void Add(ProviderInfo provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.Add(provider.Name);
    }

    /// <summary>
    /// Why <paramref name="what"/> (Move, Rename...) is refused, when one of
    /// <paramref name="paths"/> is on a read-only drive; else null.
    /// <paramref name="hint"/> ends the reason with what can be done instead.
    /// </summary>
    public string? Refusal(SessionState session, string what, IEnumerable<string> paths, string hint = "")
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var drive);
            if (_providers.Contains(provider.Name))
            {
                var where = drive is null ? provider.Name : SessionMode.DriveLabel(drive);
                return $"{what}: {where} is read-only ({provider.Name}){hint}";
            }
        }

        return null;
    }
}
