using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Management.Automation.Runspaces;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>
/// The runspace an eXecute console (and <c>E</c>'s <c>ef</c>) runs commands
/// in (CLAUDE.md, "The UI thread never runs commands"): created once, like a
/// new terminal tab, on a thread of its own, so a command that takes a while
/// (<c>while ($true) { sleep 1; echo "Hola" }</c>) never holds the UI.
/// </summary>
/// <remarks>
/// <para>
/// It shares the user's host (so profiles and prompts that read
/// <c>$Host</c> behave as at the prompt) and the live <c>$Tagged</c> set, by
/// reference; it loads the user's profiles, so their functions (<c>ef</c>),
/// prompt (oh-my-posh) and modules are there. Its own state (variables,
/// <c>cd</c>) persists from command to command, as in a console, and stays in
/// it: the host syncs <c>$PWD</c> with the tree.
/// </para>
/// <para>
/// Work runs inside one long pipeline on the runspace's thread
/// (<see cref="Pump"/>), so each piece can run commands and scripts in the
/// runspace (<c>InvokeScript</c>, <c>PowerShell.Create(RunspaceMode.CurrentRunspace)</c>,
/// PSReadLine), one at a time, in the order posted.
/// </para>
/// </remarks>
public sealed class ConsoleSpace : IDisposable
{
    private readonly BlockingCollection<Action<SessionState>> _work = [];
    private readonly Runspace _runspace;
    private readonly PSPowerShell _pump;
    private readonly IAsyncResult _pumping;
    private int _threadId;
    private int _disposed;
    private volatile bool _busy;

    private ConsoleSpace(PSHost? host, string location, InitialSessionState? state)
    {
        state ??= InitialSessionState.CreateDefault2();
        _runspace = host is null ? RunspaceFactory.CreateRunspace(state) : RunspaceFactory.CreateRunspace(host, state);
        _runspace.ThreadOptions = PSThreadOptions.ReuseThread;
        _runspace.Name = "PwrZTree console";
        _runspace.Open();
        _pump = PSPowerShell.Create();
        _pump.Runspace = _runspace;
        _pump.AddScript("param($space, $location) Set-Location -LiteralPath $location; $space.Pump($ExecutionContext.SessionState)")
            .AddArgument(this)
            .AddArgument(location);
        _pumping = _pump.BeginInvoke();
    }

    /// <summary>
    /// A console runspace for the user of <paramref name="user"/>: their host,
    /// their location, <paramref name="tags"/> as its <c>$Tagged</c>, and (when
    /// <paramref name="loadProfile"/>) their profiles. Call on the user's
    /// pipeline thread. Returns at once; the profile loads in the console's
    /// own thread, its output, errors and all, given to <paramref name="output"/>
    /// (formatted for <paramref name="width"/> columns). <paramref name="state"/>
    /// is what the runspace starts from (default: pwsh's, as a new console tab).
    /// </summary>
    public static ConsoleSpace Start(SessionState user, TagSet? tags, bool loadProfile, Action<string>? output = null, int width = 120, InitialSessionState? state = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        var host = user.PSVariable.GetValue("Host") as PSHost;
        var profile = user.PSVariable.GetValue("PROFILE");
        var space = new ConsoleSpace(host, user.Path.CurrentLocation.Path, state);
        space.Post(session =>
        {
            tags?.ShareWith(session);
            if (profile is not null)
            {
                session.PSVariable.Set("PROFILE", profile);
            }

            if (loadProfile)
            {
                // As the console host does: every profile that exists, dot-sourced, in order.
                const string LoadProfiles = """
                    foreach ($p in 'AllUsersAllHosts', 'AllUsersCurrentHost', 'CurrentUserAllHosts', 'CurrentUserCurrentHost') {
                        $path = $PROFILE.$p
                        if ($path -and (Test-Path -LiteralPath $path)) { . $path }
                    }
                    """;
                new PromptLine(session).Run(LoadProfiles, output ?? (_ => { }), width, addToHistory: false);
            }
        });
        return space;
    }

    /// <summary>
    /// Makes sure <paramref name="drive"/> (snapshot from the user's session
    /// with <see cref="DriveSpec.Of"/>) exists in the console, as
    /// <see cref="ProviderSpace"/> mirrors drives: a drive the user made after
    /// the console started (<c>New-PSDrive</c>) is there too. Call on the
    /// console's thread (inside work); null does nothing.
    /// </summary>
    public static void Mirror(SessionState console, DriveSpec? drive)
    {
        ArgumentNullException.ThrowIfNull(console);
        if (drive is not null)
        {
            console.InvokeCommand.InvokeScript(console, ScriptBlock.Create(ProviderSpace.MirrorScript),
                drive.Name, drive.Provider, drive.Root, drive.Description, drive.Credential, drive.Module);
        }
    }

    /// <summary>Whether a piece of work (a prompt, a command) is running now.</summary>
    public bool IsBusy => _busy;

    /// <summary>Whether the caller is the console's own thread.</summary>
    public bool CheckAccess() => Environment.CurrentManagedThreadId == Volatile.Read(ref _threadId);

    /// <summary>Queues work for the console's thread, with its session state. Callable from any thread.</summary>
    public void Post(Action<SessionState> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            _work.Add(work);
        }
        catch (InvalidOperationException)
        {
            // Closed: nothing runs any more.
        }
    }

    /// <summary>Runs work on the console's thread and returns its result (awaiting never blocks the caller's thread).</summary>
    public Task<T> InvokeAsync<T>(Func<SessionState, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(session =>
        {
            try
            {
                done.SetResult(work(session));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    /// <summary>Runs work on the console's thread.</summary>
    public Task InvokeAsync(Action<SessionState> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return InvokeAsync(session =>
        {
            work(session);
            return true;
        });
    }

    /// <summary>
    /// The console's loop, inside its one long pipeline (called by the pump
    /// script, not by the host). An exception in a piece of work is that
    /// work's: the loop goes on.
    /// </summary>
    public void Pump(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Volatile.Write(ref _threadId, Environment.CurrentManagedThreadId);
        foreach (var work in _work.GetConsumingEnumerable())
        {
            _busy = true;
            try
            {
                work(session);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Work posted without a result to report to: its own handlers report what matters.
                System.Diagnostics.Trace.WriteLine($"PwrZTree console: {ex}");
            }
            finally
            {
                _busy = false;
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _work.CompleteAdding();
        if (!_pumping.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
        {
            _pump.Stop(); // a command still running: stop it, as closing a console tab does
        }

        try
        {
            _pump.EndInvoke(_pumping);
        }
        catch (Exception ex) when (ex is RuntimeException or PipelineStoppedException)
        {
            // Stopped while running a command.
        }

        _pump.Dispose();
        _runspace.Dispose();
        _work.Dispose();
    }
}
