using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// The file operations behind ZTW's command letters, each the real provider
/// cmdlet run as a thread job ("Command letters are real PowerShell
/// cmdlets", "Background work" in CLAUDE.md): <c>Copy-Item</c>,
/// <c>Move-Item</c>, <c>Remove-Item</c>.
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
    private const string CopyScript = """
        param([string[]] $Path, [string] $Destination)
        Copy-Item -LiteralPath $Path -Destination $Destination -Recurse -PassThru
        """;

    private const string MoveScript = """
        param([string[]] $Path, [string] $Destination)
        Move-Item -LiteralPath $Path -Destination $Destination -PassThru
        """;

    private const string RemoveScript = """
        param([string[]] $Path)
        Remove-Item -LiteralPath $Path -Recurse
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

    /// <summary>Copies items (recursively) to <paramref name="destination"/>: <c>Copy-Item -Recurse -PassThru</c>.</summary>
    public Task<Job> CopyAsync(IReadOnlyList<string> paths, string destination, CancellationToken cancellationToken = default) =>
        StartAsync("Copy-Item", CopyScript, paths, destination, touchesSources: false, cancellationToken);

    /// <summary>Moves items to <paramref name="destination"/>: <c>Move-Item -PassThru</c>; their old containers change too.</summary>
    public Task<Job> MoveAsync(IReadOnlyList<string> paths, string destination, CancellationToken cancellationToken = default) =>
        StartAsync("Move-Item", MoveScript, paths, destination, touchesSources: true, cancellationToken);

    /// <summary>Deletes items (recursively): <c>Remove-Item -Recurse</c>, which has no <c>-PassThru</c>, so their containers are refreshed when it ends.</summary>
    public Task<Job> RemoveAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        StartAsync("Remove-Item", RemoveScript, paths, null, touchesSources: true, cancellationToken);

    private async Task<Job> StartAsync(
        string name,
        string script,
        IReadOnlyList<string> paths,
        string? destination,
        bool touchesSources,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            throw new ArgumentException("No items to act on.", nameof(paths));
        }

        // On the user's thread: what the job needs from the user's session.
        var drives = paths.Append(destination).OfType<string>()
            .Select(p => DriveSpec.Of(_session, p)).OfType<DriveSpec>()
            .DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Busy from the start, refreshed at the end: where it writes, and where it takes from.
        var busy = touchesSources ? ParentsOf(paths) : [];
        if (destination is not null && ContainerOf(destination) is { } target)
        {
            busy.Add(target);
        }
        object?[] arguments = destination is null ? [paths.ToArray()] : [paths.ToArray(), destination];
        var label = destination is null ? $"{name} {string.Join(", ", paths)}" : $"{name} → {destination}";

        // No ConfigureAwait(false): registering needs the user's thread again.
        var job = await _jobs.StartAsync(label, script, arguments, drives, cancellationToken);
        ThreadJobs.Register(_session, job);
        _live?.Follow(job, busy);
        return job;
    }

    // The destination itself when it is an existing container, else the container it will be created in.
    private string? ContainerOf(string destination)
    {
        var path = _session.InvokeProvider.Item.Exists(destination, force: true, literalPath: true)
            ? destination
            : _session.Path.ParseParent(destination, string.Empty);
        return path.Length == 0
            ? null
            : _session.InvokeProvider.Item.Get([path], force: true, literalPath: true)
                .Where(item => item.Properties["PSIsContainer"]?.Value is true)
                .Select(item => item.Properties["PSPath"]?.Value as string)
                .FirstOrDefault();
    }

    private List<string> ParentsOf(IEnumerable<string> paths) =>
        paths.SelectMany(p => _session.InvokeProvider.Item.Get([p], force: true, literalPath: true))
            .Select(item => item.Properties["PSParentPath"]?.Value as string)
            .OfType<string>()
            .Distinct(LiveTree.PathComparer)
            .ToList();
}
