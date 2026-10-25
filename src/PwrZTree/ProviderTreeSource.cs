using System.Management.Automation;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// The tree's data source over PowerShell providers: the containers of any
/// PSDrive (FileSystem, Registry, Env:, Variable:, third-party providers),
/// read through the engine's provider API, never System.IO.
/// </summary>
/// <remarks>
/// <para>
/// Paths are drive-qualified (<c>Z:\build</c>, <c>HKCU:\Software</c>), not
/// provider-qualified, so that setting <c>$PWD</c> to one gives the prompt
/// the path the user expects.
/// </para>
/// <para>
/// Children are read in a <see cref="ProviderSpace"/>, off the UI thread, so
/// a huge container never freezes the UI. Only the quick parts touch the
/// user's session, on its pipeline thread: resolving the root
/// (<see cref="ItemFor"/>) and snapshotting the drive a read needs, which the
/// space then mirrors.
/// </para>
/// </remarks>
public sealed class ProviderTreeSource : ITreeSource
{
    // Containers only, each with its drive-qualified path, built by the provider.
    private const string ChildrenScript = """
        param([string] $Path)
        # -Force: hidden folders too (AppData, .git), as ZTW lists them; $PWD may be in one.
        foreach ($child in Get-ChildItem -LiteralPath $Path -Force -ErrorAction Stop) {
            if ($child.PSIsContainer) {
                $child
                $ExecutionContext.SessionState.Path.Combine($Path, $child.PSChildName)
            }
        }
        """;

    private readonly SessionState _session;
    private readonly ProviderSpace _space;

    /// <summary>
    /// A source over the user's session (a cmdlet's <c>SessionState</c>),
    /// reading in <paramref name="space"/> (default: <see cref="ProviderSpace.Global"/>).
    /// </summary>
    public ProviderTreeSource(SessionState session, ProviderSpace? space = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _space = space ?? ProviderSpace.Global;
    }

    /// <summary>The tree item for a path (drive-qualified, as the user types it); a drive root is named by its path.</summary>
    public TreeItem ItemFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var info = _session.Path.GetResolvedPSPathFromPSPath(path).Single();
        var resolved = info.Path;
        // Flat providers (Env:, Variable:, Function:, Alias:) have no navigation: the drive is the only container.
        var isRoot = !IsNavigable(info.Provider) || IsDriveRoot(info.Drive, resolved);
        var item = isRoot && !IsNavigable(info.Provider)
            ? null
            : _session.InvokeProvider.Item.Get([resolved], force: false, literalPath: true).SingleOrDefault();
        return new TreeItem(isRoot || item is null ? resolved : ChildName(item, resolved), resolved) { Data = item };
    }

    /// <inheritdoc/>
    /// <remarks>Call on the user's pipeline thread; the read itself runs in the space.</remarks>
    public async Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        cancellationToken.ThrowIfCancellationRequested();
        var drive = DriveSpec.Of(_session, parent.Path);   // on the caller's thread, before the first await
        var results = await _space.InvokeAsync(
            ChildrenScript, new Dictionary<string, object?> { ["Path"] = parent.Path }, drive, cancellationToken)
            .ConfigureAwait(false);

        var containers = new List<TreeItem>(results.Count / 2);
        for (var i = 0; i + 1 < results.Count; i += 2)
        {
            var child = results[i];
            containers.Add(new TreeItem(ChildName(child, parent.Path), (string)results[i + 1].BaseObject) { Data = child });
        }

        return containers;
    }

    // A drive's root: its own root path (C:\, HKCU:\, and / on Linux and
    // macOS), tested first: on Unix, asking for the parent of / throws ("the
    // value of argument path is not valid") instead of answering "" as for
    // C:\. Any other path has a parent, unless it is provider-qualified with
    // no drive.
    private bool IsDriveRoot(PSDriveInfo? drive, string resolved)
    {
        char[] separators = ['\\', '/'];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return drive is not null
            ? string.Equals(resolved.TrimEnd(separators), SessionMode.DriveRoot(drive).TrimEnd(separators), comparison)
            : _session.Path.ParseParent(resolved, string.Empty).Length == 0;
    }

    /// <summary>Whether the provider has a hierarchy (FileSystem, Registry, Certificate) rather than one flat drive.</summary>
    private static bool IsNavigable(ProviderInfo provider) =>
        typeof(System.Management.Automation.Provider.NavigationCmdletProvider).IsAssignableFrom(provider.ImplementingType);


    private static string ChildName(PSObject item, string fallback) =>
        item.Properties["PSChildName"]?.Value as string ?? fallback;
}
