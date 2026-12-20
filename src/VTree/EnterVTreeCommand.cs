using System.Management.Automation;

namespace VTree;

/// <summary>
/// <c>Enter-VTree</c> (aliases <c>vtree</c>, <c>xtree</c> and <c>ztw</c>): enters VTree's session mode from
/// the prompt, as the hotkey does (user, 2026-10-24: a command besides the
/// hotkey). Typing it also autoloads the module, which binds the hotkey.
/// </summary>
/// <remarks>
/// It returns nothing: the UI is a mode of the console, like
/// <c>Enter-PSSession</c>'s. <c>$PWD</c> follows the UI while it runs (rule
/// 4); Quit (<c>q</c>, Esc in the tree) puts it back where <c>ztw</c> was
/// typed, as ZTreeWin's Quit does, and Alt+Q or the hotkey leave it at the
/// UI's location (ZTW's Alt-Quit). Each object piped in is one session, in
/// pipeline order, with that object at the top of the tree
/// (<see cref="StartLocation"/>): a drive's root, an item itself.
/// </remarks>
/// <example>
/// <code>ztw</code>
/// <code>Enter-VTree HKCU:\Software</code>
/// <code>Get-Item foo | Enter-VTree</code>
/// <code>Get-PSDrive -PSProvider Registry | Enter-VTree</code> (HKCU:, then HKLM:)
/// </example>
[Cmdlet(VerbsCommon.Enter, "VTree", DefaultParameterSetName = PathSet, HelpUri = "https://shoji-labs.github.io/docs/vtree/enter-vtree")]
[Alias("vtree", "xtree", "ztw")]
[OutputType(typeof(void))]
public sealed class EnterVTreeCommand : PSCmdlet
{
    private const string PathSet = "Path";
    private const string InputObjectSet = "InputObject";
    private string _startup = "";

    /// <summary>Where to start: <c>$PWD</c> moves there first (default: <c>$PWD</c> as it is).</summary>
    [Parameter(Position = 0, ParameterSetName = PathSet)]
    [ValidateNotNullOrEmpty]
    public string? Path { get; set; }

    /// <summary>
    /// The top of the tree, as an object: a drive (<c>Get-PSDrive</c>), an
    /// item (<c>Get-Item</c>, <c>Get-ChildItem</c>; a leaf's container), a
    /// string or <c>PathInfo</c>.
    /// Each object piped in is a session of its own, one after the other: the
    /// next starts when the user leaves the one before.
    /// </summary>
    [Parameter(Mandatory = true, ValueFromPipeline = true, ParameterSetName = InputObjectSet)]
    [ValidateNotNull]
    public PSObject? InputObject { get; set; }

    /// <inheritdoc/>
    protected override void BeginProcessing() =>
        _startup = SessionState.Path.CurrentLocation.Path; // where Q returns, before any start moves $PWD

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        if (ParameterSetName != InputObjectSet || InputObject is not { } input)
        {
            return;
        }

        if (StartLocation.Of(SessionState, input) is not { } location)
        {
            WriteError(new ErrorRecord(
                new ArgumentException($"A {input.BaseObject.GetType().Name} names no location: pipe a drive (Get-PSDrive), an item (Get-Item) or a path."),
                "NoLocation", ErrorCategory.InvalidArgument, input));
            return;
        }

        Enter(location, input);
    }

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (ParameterSetName == PathSet)
        {
            Enter(Path, Path);
        }
    }

    // One session, started at location (null: $PWD as it is). A start that
    // fails is that object's error; the pipeline goes on to the next.
    private void Enter(string? location, object? target)
    {
        if (SessionMode.IsRunning)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException("VTree is already running."), "AlreadyRunning", ErrorCategory.InvalidOperation, null));
        }

        if (location is not null)
        {
            try
            {
                SessionState.Path.SetLocation(location);
            }
            catch (Exception e) when (e is RuntimeException or ArgumentException) // the provider's errors: no such drive, item or provider
            {
                // -Path keeps failing with the provider's error, as before; a piped object is one error of many
                if (ParameterSetName == PathSet)
                {
                    throw;
                }

                WriteError(new ErrorRecord(e, "StartLocationNotFound", ErrorCategory.ObjectNotFound, target));
                return;
            }
        }

        // A piped object is the top of the tree, as $PWD names it once there; -Path only moves the cursor.
        var root = ParameterSetName == InputObjectSet ? SessionState.Path.CurrentLocation.Path : null;
        var chord = SessionHotKey.Chord;
        SessionMode.Run(SessionState, new SessionModeOptions { LeaveKey = chord is null ? null : SessionHotKey.KeyOf(chord), ReturnTo = _startup, Root = root });
    }
}
