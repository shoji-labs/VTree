using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace PwrZTree;

/// <summary>
/// A PowerShell runspace with its own thread, where provider reads run off
/// the UI thread, so a huge container never freezes the UI.
/// </summary>
/// <remarks>
/// <para>
/// The user's runspace can only be used from its pipeline thread, which is
/// the UI thread. This one is separate: it runs every pipeline on one thread
/// of its own (<see cref="PSThreadOptions.ReuseThread"/>), one pipeline at a
/// time, in arrival order.
/// </para>
/// <para>
/// It does not see the user's session, so the user's drives are
/// <b>mirrored</b> into it on demand (<see cref="DriveSpec"/>): a read first
/// makes sure its drive exists here with the same provider and root, loading
/// the provider's module if needed. Paths are drive-qualified, so the same
/// path means the same thing in both runspaces.
/// </para>
/// <para>
/// <see cref="Global"/> is the one space the module shares; tests create
/// their own.
/// </para>
/// </remarks>
public sealed class ProviderSpace : IDisposable
{
    private static readonly Lazy<ProviderSpace> s_global = new(() => new ProviderSpace());

    private readonly Runspace _runspace;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<string, DriveSpec> _mirrored = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <summary>A new space with the default session state (built-in providers; others load on demand).</summary>
    public ProviderSpace()
    {
        _runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
        _runspace.ThreadOptions = PSThreadOptions.ReuseThread;
        _runspace.Name = "PwrZTree";
        _runspace.Open();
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
    public async Task<IReadOnlyList<PSObject>> InvokeAsync(
        string script,
        IDictionary<string, object?>? parameters,
        DriveSpec? drive,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(script);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (drive is not null && !(_mirrored.TryGetValue(drive.Name, out var known) && known == drive))
            {
                await RunAsync(MirrorScript, drive.Parameters(), cancellationToken).ConfigureAwait(false);
                _mirrored[drive.Name] = drive;
            }

            return await RunAsync(script, parameters, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Closes the runspace; pipelines still running are stopped.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runspace.Dispose();
        _turn.Dispose();
    }

    private async Task<IReadOnlyList<PSObject>> RunAsync(
        string script, IDictionary<string, object?>? parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var ps = PowerShell.Create();
        ps.Runspace = _runspace;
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
