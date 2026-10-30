using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PwrZTree;

/// <summary>
/// A small pool of PowerShell runspaces, each with its own thread, where
/// provider reads run off the UI thread, so a huge container never freezes
/// the UI, and one slow read (a OneDrive file downloading, a share that
/// does not answer) never holds up the others.
/// </summary>
/// <remarks>
/// <para>
/// The user's runspace can only be used from its pipeline thread, which is
/// the UI thread. These are separate: each runspace (a lane) runs its
/// pipelines on one thread of its own (<see cref="PSThreadOptions.ReuseThread"/>),
/// one at a time; up to <see cref="Size"/> reads run at once, the rest wait
/// in arrival order. A lane is opened when a read finds none free, so a
/// session that never reads in parallel keeps one (user, 2026-10-30: "use a
/// small pool for reads").
/// </para>
/// <para>
/// They do not see the user's session, so the user's drives are
/// <b>mirrored</b> into each lane on demand (<see cref="DriveSpec"/>): a read
/// first makes sure its drive exists there with the same provider and root,
/// loading the provider's module if needed. Paths are drive-qualified, so the
/// same path means the same thing in every runspace. Nothing else is kept in
/// a lane between reads that another read relies on.
/// </para>
/// <para>
/// <see cref="Global"/> is the pool the module shares; tests create their own.
/// </para>
/// </remarks>
public sealed class ProviderSpace : IDisposable
{
    /// <summary>The reads that run at once by default.</summary>
    public const int DefaultSize = 4;

    private static readonly Lazy<ProviderSpace> s_global = new(() => new ProviderSpace());

    private readonly SemaphoreSlim _turn;
    private readonly Stack<Lane> _free = new();
    private readonly List<Lane> _lanes = [];
    private readonly Lock _lanesLock = new();
    private bool _disposed;

    /// <summary>A new pool of up to <paramref name="size"/> runspaces with the default session state (built-in providers; others load on demand).</summary>
    public ProviderSpace(int size = DefaultSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        Size = size;
        _turn = new SemaphoreSlim(size, size);
    }

    /// <summary>How many reads run at once.</summary>
    public int Size { get; }

    /// <summary>The runspaces opened so far (at most <see cref="Size"/>).</summary>
    public int Opened
    {
        get
        {
            lock (_lanesLock)
            {
                return _lanes.Count;
            }
        }
    }

    /// <summary>The space shared by the module, created on first use and closed when the module is removed.</summary>
    public static ProviderSpace Global => s_global.Value;

    internal static void DisposeGlobal()
    {
        if (s_global.IsValueCreated)
        {
            s_global.Value.Dispose();
        }
    }

    /// <summary>
    /// Runs <paramref name="script"/> here, off the caller's thread, after
    /// making sure <paramref name="drive"/> exists. Terminating errors and
    /// errors written with <c>-ErrorAction Stop</c> fault the task; cancelling
    /// stops the pipeline.
    /// </summary>
    public Task<IReadOnlyList<PSObject>> InvokeAsync(
        string script,
        IDictionary<string, object?>? parameters,
        DriveSpec? drive,
        CancellationToken cancellationToken) =>
        InvokeOnDrivesAsync(script, parameters, drive is null ? [] : [drive], cancellationToken);

    /// <summary>As the other <c>InvokeAsync</c>, after making sure every one of <paramref name="drives"/> exists.</summary>
    public async Task<IReadOnlyList<PSObject>> InvokeOnDrivesAsync(
        string script,
        IDictionary<string, object?>? parameters,
        IReadOnlyList<DriveSpec> drives,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(drives);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        var lane = Take();
        try
        {
            foreach (var drive in drives)
            {
                if (!(lane.Mirrored.TryGetValue(drive.Name, out var known) && known == drive))
                {
                    await RunAsync(lane, MirrorScript, drive.Parameters(), cancellationToken).ConfigureAwait(false);
                    lane.Mirrored[drive.Name] = drive;
                }
            }

            return await RunAsync(lane, script, parameters, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Give(lane);
            _turn.Release();
        }
    }

    /// <summary>Closes the runspaces; pipelines still running are stopped.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_lanesLock)
        {
            foreach (var lane in _lanes)
            {
                lane.Runspace.Dispose();
            }
        }

        _turn.Dispose();
    }

    // A free lane, or a new one (the semaphore says there is room for it).
    private Lane Take()
    {
        lock (_lanesLock)
        {
            if (_free.TryPop(out var lane))
            {
                return lane;
            }

            var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
            runspace.ThreadOptions = PSThreadOptions.ReuseThread;
            runspace.Name = $"PwrZTree {_lanes.Count + 1}";
            runspace.Open();
            lane = new Lane(runspace);
            _lanes.Add(lane);
            return lane;
        }
    }

    private void Give(Lane lane)
    {
        lock (_lanesLock)
        {
            _free.Push(lane);
        }
    }

    // One runspace of the pool, and the drives mirrored into it.
    private sealed class Lane(Runspace runspace)
    {
        public Runspace Runspace { get; } = runspace;

        public Dictionary<string, DriveSpec> Mirrored { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<IReadOnlyList<PSObject>> RunAsync(
        Lane lane, string script, IDictionary<string, object?>? parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var ps = PowerShell.Create();
        ps.Runspace = lane.Runspace;
        ps.AddScript(script);
        if (parameters is not null)
        {
            ps.AddParameters((System.Collections.IDictionary)new Dictionary<string, object?>(parameters));
        }

        using var stop = cancellationToken.Register(() => ps.BeginStop(null, null));
        try
        {
            var results = await ps.InvokeAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // Nothing fails silently: a script-terminating error (or any error
            // record) comes back as an exception, not as an empty result.
            if (ps.Streams.Error.Count > 0)
            {
                var error = ps.Streams.Error[0];
                throw new RuntimeException(error.ToString(), error.Exception, error);
            }

            return [.. results];
        }
        catch (PipelineStoppedException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    // Creates the drive, or re-creates it when its provider or root changed.
    // The provider's module is imported first when the provider is missing.
    internal const string MirrorScript = """
        param($Name, $Provider, $Root, $Description, $Credential, $Module)
        $existing = Get-PSDrive -Name $Name -ErrorAction Ignore
        if ($existing -and $existing.Provider.Name -eq $Provider -and $existing.Root -eq $Root) { return }
        if (-not (Get-PSProvider -PSProvider $Provider -ErrorAction Ignore) -and $Module) {
            Import-Module -Name $Module -ErrorAction Stop
        }
        if ($existing) { Remove-PSDrive -Name $Name -Force -ErrorAction Stop }
        $drive = @{ Name = $Name; PSProvider = $Provider; Root = $Root; Scope = 'Global'; ErrorAction = 'Stop' }
        if ($Description) { $drive.Description = $Description }
        if ($Credential) { $drive.Credential = $Credential }
        New-PSDrive @drive | Out-Null
        """;
}

/// <summary>
/// What it takes to re-create one of the user's drives in a
/// <see cref="ProviderSpace"/>: snapshot it on the user's thread with
/// <see cref="Of"/>, then hand it to the space.
/// </summary>
public sealed record DriveSpec(
    string Name, string Provider, string Root, string? Description, PSCredential? Credential, string? Module)
{
    /// <summary>
    /// The drive <paramref name="path"/> is on, read from the user's session
    /// (call on its pipeline thread); null for a provider-qualified path.
    /// </summary>
    public static DriveSpec? Of(SessionState session, string path)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.Path.GetUnresolvedProviderPathFromPSPath(path, out var provider, out var drive);
        if (drive is null)
        {
            return null;
        }

        var credential = drive.Credential is { } c && c != PSCredential.Empty ? c : null;
        return new DriveSpec(
            drive.Name,
            provider.Name,
            drive.Root,
            string.IsNullOrEmpty(drive.Description) ? null : drive.Description,
            credential,
            provider.Module?.Path);
    }

    // For splatting into the mirror script inside a job.
    internal System.Collections.Hashtable ToHashtable() => new(Parameters(), StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, object?> Parameters() => new()
    {
        ["Name"] = Name,
        ["Provider"] = Provider,
        ["Root"] = Root,
        ["Description"] = Description,
        ["Credential"] = Credential,
        ["Module"] = Module,
    };
}
