using System.Management.Automation;

namespace VTree;

/// <summary>One property of one item to set (New date, Attributes).</summary>
/// <param name="Path">The item.</param>
/// <param name="Name">The property (<c>LastWriteTime</c>, <c>Attributes</c>, <c>UnixFileMode</c>).</param>
/// <param name="Value">Its new value.</param>
public sealed record ItemPropertyChange(string Path, string Name, object Value);

/// <summary>
/// One operation as a thread job: the cmdlet's script, the items it acts on,
/// and what else it needs. <see cref="Operations"/> starts it.
/// </summary>
/// <param name="Name">The cmdlet's name, for the job's label (<c>Copy-Item</c>).</param>
/// <param name="Script">The job's script; its parameters are <see cref="JobArguments"/>, by position.</param>
/// <param name="Paths">The items it acts on.</param>
internal sealed record OperationJob(string Name, string Script, IReadOnlyList<string> Paths)
{
    /// <summary>Where it puts the items (Copy, Move), or null.</summary>
    public string? Destination { get; init; }

    /// <summary>The items' new names (Rename; Copy's and Move's "as:"), or null.</summary>
    public IReadOnlyList<string>? NewNames { get; init; }

    /// <summary>It changes the items' own containers (Move, Rename, Delete): they are busy, and refreshed at the end.</summary>
    public bool TouchesSources { get; init; }

    /// <summary>The script's arguments when they are not the usual (paths, then destination or new names).</summary>
    public object?[]? Arguments { get; init; }

    /// <summary>The job's name when it is not the usual.</summary>
    public string? Label { get; init; }

    /// <summary>What the script is given.</summary>
    public object?[] JobArguments => Arguments ?? (Destination is not null ? [Paths.ToArray(), Destination, NewNames?.ToArray()]
        : NewNames is not null ? [Paths.ToArray(), NewNames.ToArray()]
        : [Paths.ToArray()]);

    /// <summary>The job's name (<c>Get-Job</c>).</summary>
    public string JobLabel => Label ?? (Destination is not null ? $"{Name} → {Destination}"
        : NewNames is not null ? $"{Name} {string.Join(", ", Paths)} → {string.Join(", ", NewNames)}"
        : $"{Name} {string.Join(", ", Paths)}");
}

/// <summary>
/// The item operations behind ZTW's command letters, each the real provider
/// cmdlet run as a thread job ("Command letters are real PowerShell
/// cmdlets", "Background work" in CLAUDE.md): <c>Copy-Item</c>,
/// <c>Move-Item</c>, <c>Rename-Item</c>, <c>Remove-Item</c>. Items, not
/// files: on any provider, containers included.
/// </summary>
/// <remarks>
/// <para>
/// Every method is called on the user's pipeline thread (the UI thread):
/// it snapshots what the job needs from the user's session (drives, the
/// containers it will change), starts the job off that thread, then adds it
/// to the user's <c>Get-Job</c> and lets the live tree follow it.
/// </para>
/// <para>
/// Each cmdlet runs with <c>-PassThru</c> where it has one, so the job's
/// output is both what the user gets from <c>Receive-Job</c> and the live
/// tree's change feed.
/// </para>
/// </remarks>
public sealed class Operations
{
    // With names ("as:"), each item goes into the destination under its own.
    // Copy-Item refuses a source and a destination on different providers
    // ("did not resolve to the same provider": the engine's own rule), so
    // such an item is converted to a file operation (user, 2026-11-25:
    // "support item operations or conversion to file operations"): its bytes
    // are read through its provider's content (Get-Content -AsByteStream)
    // and written as a file, containers level by level. Only onto the file
    // system, and only from a provider that reads content as bytes (an
    // archive's members; not a database's rows, an environment variable).
    // An item is read whole: a provider's content reader gives no stream, and
    // PwrArchive's gives a member's bytes in one read whatever is asked.
    private const string CopyScript = """
        param([string[]] $Path, [string] $Destination, [string[]] $NewName)
        $session = $ExecutionContext.SessionState
        $readsBytes = @{}

        function Get-ProviderOf([string] $Of) {
            $provider = $null
            $drive = $null
            $null = $session.Path.GetUnresolvedProviderPathFromPSPath($Of, [ref] $provider, [ref] $drive)
            $provider
        }

        # Whether Get-Content has -AsByteStream on this provider (a dynamic parameter: the provider's own).
        function Test-ReadsBytes([string] $Of, $Provider) {
            if (-not $readsBytes.ContainsKey($Provider.Name)) {
                $command = Get-Command Get-Content -ArgumentList ([WildcardPattern]::Escape($Of))
                $readsBytes[$Provider.Name] = $command.Parameters.ContainsKey('AsByteStream') -and $command.Parameters.ContainsKey('Raw')
            }
            $readsBytes[$Provider.Name]
        }

        function Copy-Across([string] $Source, [string] $To) {
            $item = Get-Item -LiteralPath $Source -Force -ErrorAction Stop
            if ($item.PSIsContainer) {
                if (Test-Path -LiteralPath $To -PathType Container) { Get-Item -LiteralPath $To -Force }
                else { New-Item -ItemType Directory -Path $To -Force -ErrorAction Stop }
                foreach ($child in Get-ChildItem -LiteralPath $Source -Force) {
                    Copy-Across ($session.Path.Combine($Source, $child.PSChildName)) (Join-Path $To $child.PSChildName)
                }
                return
            }
            if (-not (Test-ReadsBytes $Source $item.PSProvider)) {
                Write-Error "$Source has no bytes to copy: its provider ($($item.PSProvider.Name)) does not read content as bytes."
                return
            }
            $bytes = Get-Content -LiteralPath $Source -AsByteStream -Raw -ErrorAction Stop
            if ($null -eq $bytes) { $bytes = [byte[]]::new(0) }   # an empty item
            # Not Set-Content: it takes the array a byte at a time (200 MB in half a minute).
            [System.IO.File]::WriteAllBytes($session.Path.GetUnresolvedProviderPathFromPSPath($To), [byte[]] $bytes)
            if ($item.LastWriteTime -is [datetime]) { Set-ItemProperty -LiteralPath $To -Name LastWriteTime -Value $item.LastWriteTime }
            Get-Item -LiteralPath $To -Force
        }

        $target = Get-ProviderOf $Destination
        $across = @($Path | Where-Object { (Get-ProviderOf $_).Name -ne $target.Name })
        if ($across.Count -eq 0) {
            if (-not $NewName) { Copy-Item -LiteralPath $Path -Destination $Destination -Recurse -PassThru; return }
            for ($i = 0; $i -lt $Path.Count; $i++) {
                Copy-Item -LiteralPath $Path[$i] -Destination (Join-Path $Destination $NewName[$i]) -Recurse -PassThru
            }
            return
        }

        if ($target.Name -ne 'FileSystem') {
            Write-Error "Copy across providers writes files: $Destination is on $($target.Name), not the file system."
            return
        }

        # As Copy-Item: into the destination when it is a container, else the destination is the new item.
        $into = Test-Path -LiteralPath $Destination -PathType Container
        for ($i = 0; $i -lt $Path.Count; $i++) {
            $to = if ($NewName) { Join-Path $Destination $NewName[$i] }
                elseif ($into) { Join-Path $Destination $session.Path.ParseChildName($Path[$i]) }
                else { $Destination }
            if ($across -notcontains $Path[$i]) {
                Copy-Item -LiteralPath $Path[$i] -Destination $to -Recurse -PassThru
                continue
            }
            try { Copy-Across $Path[$i] $to }
            catch { Write-Error -ErrorRecord $_ }   # reported, and the next item is still copied
        }
        """;

    private const string MoveScript = """
        param([string[]] $Path, [string] $Destination, [string[]] $NewName)
        if (-not $NewName) { Move-Item -LiteralPath $Path -Destination $Destination -PassThru; return }
        for ($i = 0; $i -lt $Path.Count; $i++) {
            Move-Item -LiteralPath $Path[$i] -Destination (Join-Path $Destination $NewName[$i]) -PassThru
        }
        """;

    private const string RenameScript = """
        param([string[]] $Path, [string[]] $NewName)
        for ($i = 0; $i -lt $Path.Count; $i++) {
            Rename-Item -LiteralPath $Path[$i] -NewName $NewName[$i] -PassThru
        }
        """;

    private const string RemoveScript = """
        param([string[]] $Path)
        Remove-Item -LiteralPath $Path -Recurse
        """;

    // D, Del, Ctrl+D (spec FN-03, FC-04, DN-04): each item removed alone,
    // never with -Recurse. What is checked again here, on the drive, before
    // anything goes: the item is still there; it is a file or folder (other
    // providers are not built yet: a registry key would take its values, an
    // Env: or Variable: item would go from this job's runspace); it is not a
    // link (refused: a junction's removal may ask, and nothing may go through
    // one; a hard link is not that: PowerShell's LinkType says HardLink of
    // any file with a second name, and removing it only takes this name
    // away, so it goes like any file); a folder is still empty (one with anything in it, even hidden, is
    // left and said: Alt-P prunes). -Force only when the user said yes to
    // removing read-only, hidden and system items. -Confirm:$false: VTree's
    // own prompts are the confirmation. What went is untagged when the job
    // ends, stopped or not ($Tags, the live $Tagged): once, from the paths
    // already in hand, so a big delete is no slower for it.
    private const string DeleteScript = """
        param([string[]] $Path, [bool] $Force, $Tags)
        $gone = [System.Collections.Generic.List[string]]::new()
        try {
        foreach ($one in $Path) {
            if (-not (Test-Path -LiteralPath $one)) {
                Write-Error "$one is not an item here (gone, or a registry value): not deleted"
                continue
            }
            $item = Get-Item -LiteralPath $one -Force
            if ($item.PSProvider.Name -ne 'FileSystem') {
                Write-Error "$one is not a file or folder: not deleted (other drives are not built yet)"
                continue
            }
            if ($item.LinkType -and $item.LinkType -ne 'HardLink') {
                Write-Error "$one is a link ($($item.LinkType)): not deleted"
                continue
            }
            if ($item.PSIsContainer -and @(Get-ChildItem -LiteralPath $one -Force | Select-Object -First 1).Count -gt 0) {
                Write-Error "$one is not empty: not deleted (Alt+P prunes a branch)"
                continue
            }
            Remove-Item -LiteralPath $one -Force:$Force -Confirm:$false
            if ($?) { $gone.Add($item.PSPath) }
        }
        }
        finally {
            if ($null -ne $Tags -and $gone.Count -gt 0) { $Tags.Untag($gone) }
        }
        """;

    // Alt-P (spec DA-11): a branch removed from the bottom up, item by item,
    // only through the folders VTree has logged ($Containers, deepest first,
    // $Top last). Never -Recurse: a folder that still holds anything (an
    // unlogged subfolder, a hidden item without -Force, a link, an item that
    // failed) stays, and so do the folders above it. Links are never entered
    // or removed. Every folder must be inside $Top, and $Top must be a folder
    // of a file system drive, not a link, not a drive's root. $KeepTop keeps
    // $Top and its own items (only what is below goes); $EmptyOnly removes
    // only folders that are already empty.
    private const string PruneScript = """
        param([string[]] $Containers, [string] $Top, [bool] $KeepTop, [bool] $EmptyOnly, [bool] $Force, $Tags)
        if (-not (Split-Path -LiteralPath $Top -Parent)) { throw "$Top is a drive's root: not pruned" }
        $topItem = Get-Item -LiteralPath $Top -Force -ErrorAction Stop
        if ($topItem.PSProvider.Name -ne 'FileSystem') { throw "$Top is not a folder: not pruned (other drives are not built yet)" }
        if (-not $topItem.PSIsContainer) { throw "$Top is not a folder: not pruned" }
        if ($topItem.LinkType) { throw "$Top is a link ($($topItem.LinkType)): not pruned" }
        $topPath = $topItem.PSPath.TrimEnd('\', '/')
        $gone = [System.Collections.Generic.List[string]]::new()   # untagged when the job ends, as Delete's
        try {
        foreach ($folder in $Containers) {
            if (-not (Test-Path -LiteralPath $folder)) { continue }
            $item = Get-Item -LiteralPath $folder -Force
            $here = $item.PSPath.TrimEnd('\', '/')
            $inside = $here -eq $topPath -or $here.StartsWith($topPath + '\') -or $here.StartsWith($topPath + '/')
            if (-not $inside) { Write-Error "$folder is not inside ${Top}, left alone"; continue }
            if ($item.LinkType) { Write-Warning "$folder is a link: left alone"; continue }
            $isTop = $here -eq $topPath
            if (-not $EmptyOnly -and -not ($isTop -and $KeepTop)) {
                foreach ($child in @(Get-ChildItem -LiteralPath $folder -Force:$Force)) {
                    if ($child.PSIsContainer) { continue }                       # a folder goes as itself, if it was logged and is empty
                    if ($child.LinkType -and $child.LinkType -ne 'HardLink') { Write-Warning "$($child.PSPath) is a link: left alone"; continue }
                    Remove-Item -LiteralPath $child.PSPath -Force:$Force -Confirm:$false
                    if ($?) { $gone.Add($child.PSPath) }
                }
            }
            if ($isTop -and $KeepTop) { continue }
            if (@(Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1).Count -eq 0) {
                Remove-Item -LiteralPath $folder -Force:$Force -Confirm:$false
                if ($?) { $gone.Add($item.PSPath) }
            }
            elseif (-not $EmptyOnly) {
                Write-Warning "$folder still holds items (unlogged, hidden, links, or failed): kept"
            }
        }
        }
        finally {
            if ($null -ne $Tags -and $gone.Count -gt 0) { $Tags.Untag($gone) }
        }
        """;

    // M in the tree (spec DN-11): the new container(s) under $Parent; a name
    // with \ or / makes every level (New-Item makes the ones missing).
    private const string MakeScript = """
        param([string] $Parent, [string] $Name)
        New-Item -ItemType Directory -Path (Join-Path -Path $Parent -ChildPath $Name) -ErrorAction Stop
        """;

    // Alt+G in the tree (spec DA-05, §3.2.2): the container, with everything
    // in it, into $Destination, made first when the user said so. Move-Item
    // into a path that is not a container would rename the branch to it, so
    // nothing moves unless the destination is a container by then.
    private const string GraftScript = """
        param([string] $Path, [string] $Destination, [bool] $MakeDestination)
        if ($MakeDestination -and -not (Test-Path -LiteralPath $Destination)) {
            New-Item -ItemType Directory -Path $Destination -ErrorAction Stop
        }
        if (-not (Test-Path -LiteralPath $Destination -PathType Container)) {
            Write-Error "$Destination is not a container: nothing moved"
            return
        }
        Move-Item -LiteralPath $Path -Destination $Destination -PassThru -ErrorAction Stop
        """;

    // N and A (spec 02 P-DATE, P-ATTR): one property of one item per entry,
    // through Set-ItemProperty (-Force: hidden and read-only items too: the
    // user asked for exactly this change); a Unix mode through .NET's
    // File.SetUnixFileMode, the one property no provider cmdlet sets (spec 02
    // §11.2's documented exception). Each item is written out after its change,
    // for the live tree.
    private const string SetScript = """
        param([string[]] $Path, [string[]] $Name, [object[]] $Value)
        for ($i = 0; $i -lt $Path.Count; $i++) {
            if ($Name[$i] -eq 'UnixFileMode') {
                [System.IO.File]::SetUnixFileMode((Convert-Path -LiteralPath $Path[$i]), [System.IO.UnixFileMode] $Value[$i])
            }
            else {
                Set-ItemProperty -LiteralPath $Path[$i] -Name $Name[$i] -Value $Value[$i] -Force
            }
            Get-Item -LiteralPath $Path[$i] -Force
        }
        """;

    private readonly SessionState _session;
    private readonly ThreadJobs _jobs;
    private readonly LiveTree? _live;

    /// <summary>Operations on the user's session, started through <paramref name="jobs"/>, followed by <paramref name="live"/>.</summary>
    public Operations(SessionState session, ThreadJobs jobs, LiveTree? live = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _live = live;
    }

    /// <summary>The tag set (<c>$Tagged</c>) that Delete and Prune take the items they removed out of, or null.</summary>
    public TagSet? Tags { get; init; }

    /// <summary>
    /// Copies items (recursively) to <paramref name="destination"/>:
    /// <c>Copy-Item -Recurse -PassThru</c>; with <paramref name="newNames"/>
    /// (Copy's "as:"), each under its own name there.
    /// </summary>
    public Task<Job> CopyAsync(IReadOnlyList<string> paths, string destination, IReadOnlyList<string>? newNames = null, CancellationToken cancellationToken = default) =>
        StartAsync(new OperationJob("Copy-Item", CopyScript, paths) { Destination = destination, NewNames = newNames }, cancellationToken);

    /// <summary>Moves items to <paramref name="destination"/>: <c>Move-Item -PassThru</c>, each under its new name if given; their old containers change too.</summary>
    public Task<Job> MoveAsync(IReadOnlyList<string> paths, string destination, IReadOnlyList<string>? newNames = null, CancellationToken cancellationToken = default) =>
        StartAsync(new OperationJob("Move-Item", MoveScript, paths) { Destination = destination, NewNames = newNames, TouchesSources = true }, cancellationToken);

    /// <summary>Renames items in their containers, each to its name: <c>Rename-Item -PassThru</c>, in one job.</summary>
    public Task<Job> RenameAsync(IReadOnlyList<string> paths, IReadOnlyList<string> newNames, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(newNames);
        if (paths.Count != newNames.Count || newNames.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Every item needs a new name.", nameof(newNames));
        }

        return StartAsync(new OperationJob("Rename-Item", RenameScript, paths) { NewNames = newNames, TouchesSources = true }, cancellationToken);
    }

    /// <summary>Renames an item in its container: <c>Rename-Item -PassThru</c>.</summary>
    public Task<Job> RenameAsync(string path, string newName, CancellationToken cancellationToken = default) =>
        RenameAsync([path], [newName], cancellationToken);

    /// <summary>Deletes items (recursively): <c>Remove-Item -Recurse</c>, which has no <c>-PassThru</c>, so their containers are refreshed when it ends.</summary>
    public Task<Job> RemoveAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        StartAsync(new OperationJob("Remove-Item", RemoveScript, paths) { TouchesSources = true }, cancellationToken);

    /// <summary>
    /// Deletes items one by one, never recursively: a container only when it
    /// is empty (checked again on the drive); <paramref name="force"/> removes
    /// read-only, hidden and system items too.
    /// </summary>
    public Task<Job> DeleteAsync(IReadOnlyList<string> paths, bool force, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return StartAsync(new OperationJob("Delete", DeleteScript, paths)
        {
            TouchesSources = true,
            Arguments = [paths.ToArray(), force, Tags],
            Label = $"Remove-Item {string.Join(", ", paths)}",
        }, cancellationToken);
    }

    /// <summary>
    /// Prunes the branch at <paramref name="top"/>: <paramref name="containers"/>
    /// are its logged folders (it included), removed from the deepest up, item
    /// by item; anything not logged keeps its folder. <paramref name="keepTop"/>
    /// keeps the folder itself and its own items; <paramref name="emptyOnly"/>
    /// removes only folders already empty.
    /// </summary>
    public Task<Job> PruneAsync(string top, IReadOnlyList<string> containers, bool keepTop, bool emptyOnly, bool force, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(top);
        ArgumentNullException.ThrowIfNull(containers);
        return StartAsync(new OperationJob("Prune", PruneScript, [top])
        {
            TouchesSources = true,
            Arguments = [containers.ToArray(), top, keepTop, emptyOnly, force, Tags],
            Label = $"Prune {top}",
        }, cancellationToken);
    }

    /// <summary>Makes the folder <paramref name="name"/> (levels separated by <c>\</c> or <c>/</c>) in <paramref name="parent"/>: <c>New-Item -ItemType Directory</c>.</summary>
    public Task<Job> MakeFolderAsync(string parent, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return StartAsync(new OperationJob("New-Item", MakeScript, [parent])
        {
            Destination = parent, // busy while it runs, read again at the end
            Arguments = [parent, name],
            Label = $"New-Item -ItemType Directory {parent} {name}",
        }, cancellationToken);
    }

    /// <summary>
    /// Grafts <paramref name="container"/>, with everything in it, into
    /// <paramref name="destination"/>: <c>Move-Item -PassThru</c>, after
    /// <c>New-Item -ItemType Directory</c> when <paramref name="makeDestination"/>
    /// and it is missing. Nothing moves unless the destination is a container.
    /// </summary>
    public Task<Job> GraftAsync(string container, string destination, bool makeDestination, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return StartAsync(new OperationJob("Move-Item", GraftScript, [container])
        {
            Destination = destination,
            TouchesSources = true,
            Arguments = [container, destination, makeDestination],
            Label = $"Move-Item {container} → {destination}",
        }, cancellationToken);
    }

    /// <summary>Sets properties of items (New date's timestamps, Attributes, a Unix mode), one entry each, in one job.</summary>
    public Task<Job> SetPropertiesAsync(IReadOnlyList<ItemPropertyChange> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var paths = changes.Select(c => c.Path).ToArray();
        var names = changes.Select(c => c.Name).Distinct().ToList();
        return StartAsync(new OperationJob("Set-ItemProperty", SetScript, paths.Distinct().ToList())
        {
            Arguments = [paths, changes.Select(c => c.Name).ToArray(), changes.Select(c => c.Value).ToArray()],
            Label = $"Set-ItemProperty {string.Join(", ", names)} ({paths.Distinct().Count()} item{(paths.Distinct().Count() == 1 ? "" : "s")})",
        }, cancellationToken);
    }

    private async Task<Job> StartAsync(OperationJob operation, CancellationToken cancellationToken)
    {
        var paths = operation.Paths;
        if (paths.Count == 0)
        {
            throw new ArgumentException("No items to act on.", nameof(operation));
        }

        // On the user's thread: what the job needs from the user's session (no reading: drives are names and roots).
        var destination = operation.Destination;
        var drives = paths.Append(destination).OfType<string>()
            .Select(p => DriveSpec.Of(_session, p)).OfType<DriveSpec>()
            .DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Busy from the start, refreshed at the end: where it writes, and where
        // it takes from. Finding them reads the items: in the pool, never here.
        // No ConfigureAwait(false): registering needs the user's thread again.
        var busy = await BusyAsync(paths, destination, operation.TouchesSources, drives, cancellationToken);
        var job = await _jobs.StartAsync(operation.JobLabel, operation.Script, operation.JobArguments, drives, cancellationToken);
        ThreadJobs.Register(_session, job);
        _live?.Follow(job, busy);
        return job;
    }

    // The containers a job changes, as PSPaths: the items' own containers
    // (when it takes from them), and the destination itself when it is an
    // existing container, else the container it will be made in.
    private const string BusyScript = """
        param([string[]] $Path, [string] $Destination, [bool] $Sources)
        if ($Sources) {
            foreach ($p in $Path) { (Get-Item -LiteralPath $p -Force -ErrorAction Ignore).PSParentPath }
        }
        if ($Destination) {
            $target = if (Test-Path -LiteralPath $Destination) { $Destination } else { Split-Path -Path $Destination -Parent }
            if ($target) {
                $item = Get-Item -LiteralPath $target -Force -ErrorAction Ignore
                if ($item.PSIsContainer) { $item.PSPath }
            }
        }
        """;

    private async Task<List<string>> BusyAsync(IReadOnlyList<string> paths, string? destination, bool sources, IReadOnlyList<DriveSpec> drives, CancellationToken cancellationToken)
    {
        var found = await _jobs.Space.InvokeOnDrivesAsync(
            BusyScript,
            new Dictionary<string, object?> { ["Path"] = paths.ToArray(), ["Destination"] = destination, ["Sources"] = sources },
            drives,
            cancellationToken);
        var busy = new List<string>();
        foreach (var container in found)
        {
            if (container?.BaseObject is string path && path.Length > 0 && !busy.Contains(path, LiveTree.PathComparer))
            {
                busy.Add(path);
            }
        }

        return busy;
    }
}
