using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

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
    // Containers, each with its drive-qualified path, built by the provider;
    // then, last, the container's own leaf items counted and their Length
    // added up in the same pass (ZTW's statistics need no second read). A
    // registry key's leaf items are its values (spec §5.1).
    private const string ChildrenScript = """
        param([string] $Path)
        $items = 0
        $bytes = [long] 0
        # -Force: hidden containers too (AppData, .git), as ZTW lists them; $PWD may be in one.
        foreach ($child in Get-ChildItem -LiteralPath $Path -Force -ErrorAction Stop) {
            if ($child.PSIsContainer) {
                $child
                $ExecutionContext.SessionState.Path.Combine($Path, $child.PSChildName)
            } else {
                $items++
                if ($child.Length -is [long]) { $bytes += $child.Length }
            }
        }
        $provider = $ExecutionContext.SessionState.Path.GetResolvedPSPathFromPSPath($Path)[0].Provider.Name
        if ($provider -eq 'Registry') { $items = (Get-Item -LiteralPath $Path).ValueCount }
        [pscustomobject]@{ PwrZTreeLeafItems = $items; Bytes = $bytes }
        """;

    private readonly SessionState _session;
    private readonly ProviderSpace _space;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LeafTotals> _totals = new(LiveTree.PathComparer);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Graft> _grafts = new(LiveTree.PathComparer);

    // A container of another drive shown as a child of a container of this one.
    private sealed record Graft(string Parent, TreeItem Item);

    /// <summary>
    /// Makes <paramref name="item"/> (another drive's container: an archive
    /// mounted as a drive, named after its file) a child of the container at
    /// <paramref name="parentPath"/>, from the next read of that container
    /// on. Its own children are read at its own path, as any container's.
    /// </summary>
    public void AddGraft(string parentPath, TreeItem item)
    {
        ArgumentNullException.ThrowIfNull(parentPath);
        ArgumentNullException.ThrowIfNull(item);
        _grafts[item.Path] = new Graft(parentPath, item);
    }

    /// <summary>Takes the graft at <paramref name="path"/> away again; false when there was none.</summary>
    public bool RemoveGraft(string path) => _grafts.TryRemove(path, out _);

    /// <summary>Whether <paramref name="path"/> is a grafted container (<see cref="AddGraft"/>).</summary>
    public bool IsGraft(string path) => _grafts.ContainsKey(path);

    private static bool IsGraftedUnder(Graft graft, string parentPath) => LiveTree.PathComparer.Equals(graft.Parent, parentPath);

    /// <summary>
    /// The leaf items of <paramref name="path"/> (a container read by the
    /// tree): how many, and their bytes; null for one not read. The Info
    /// panel's statistics, as ZTW counts them when it logs a container.
    /// </summary>
    public LeafTotals? TotalsOf(string path) => _totals.TryGetValue(path, out var totals) ? totals : null;

    /// <summary>
    /// A source over the user's session (a cmdlet's <c>SessionState</c>),
    /// reading in <paramref name="space"/> (default: <see cref="ProviderSpace.Global"/>).
    /// </summary>
    public ProviderTreeSource(SessionState session, ProviderSpace? space = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _space = space ?? ProviderSpace.Global;
    }

    /// <summary>
    /// The tree item for a path (drive-qualified), made without reading
    /// anything, so on the UI thread: a drive root is named by its path,
    /// any other item by its last part; its object comes from
    /// <see cref="ReadDataAsync"/> (<see cref="TreeModel.Describe"/>).
    /// </summary>
    public TreeItem UnreadItemFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var drive);
        var isRoot = !IsNavigable(provider) || IsDriveRoot(drive, path);
        return new TreeItem(isRoot ? path : _session.Path.ParseChildName(path), path);
    }

    /// <summary>The provider's object for <paramref name="path"/>, read in the space (null for a flat drive's root, which has none).</summary>
    public async Task<object?> ReadDataAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out _);
        if (!IsNavigable(provider))
        {
            return null;
        }

        var drive = DriveSpec.Of(_session, path); // on the caller's thread, before the first await
        var found = await _space.InvokeAsync("param([string] $Path) Get-Item -LiteralPath $Path -Force -ErrorAction Stop",
            new Dictionary<string, object?> { ["Path"] = path }, drive, CancellationToken.None).ConfigureAwait(false);
        return found.Count > 0 ? found[0] : null;
    }

    /// <summary>
    /// The tree item for a path (drive-qualified, as the user types it); a
    /// drive root is named by its path. It reads the item: never on the UI
    /// thread (<see cref="UnreadItemFor"/> there).
    /// </summary>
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

        // Pairs of container and path, then the leaf items' totals, last.
        var totals = results.Count > 0 && results[^1].Properties["PwrZTreeLeafItems"]?.Value is not null ? results[^1] : null;
        var pairs = totals is null ? results.Count : results.Count - 1;
        var containers = new List<TreeItem>(pairs / 2);
        for (var i = 0; i + 1 < pairs; i += 2)
        {
            var child = results[i];
            containers.Add(new TreeItem(ChildName(child, parent.Path), (string)results[i + 1].BaseObject) { Data = child });
        }

        if (totals is not null)
        {
            _totals[parent.Path] = new LeafTotals(
                LanguagePrimitives.ConvertTo<long>(totals.Properties["PwrZTreeLeafItems"].Value),
                LanguagePrimitives.ConvertTo<long>(totals.Properties["Bytes"]?.Value));
        }

        foreach (var graft in _grafts.Values)
        {
            if (IsGraftedUnder(graft, parent.Path))
            {
                containers.Add(graft.Item);
            }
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

/// <summary>A container's leaf items: how many, and the sum of their <c>Length</c> (where they have one).</summary>
/// <param name="Items">How many.</param>
/// <param name="Bytes">Their bytes.</param>
public readonly record struct LeafTotals(long Items, long Bytes);
