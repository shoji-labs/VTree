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
/// UI's location (ZTW's Alt-Quit).
/// </remarks>
/// <example>
/// <code>ztw</code>
/// <code>Enter-VTree HKCU:\Software</code>
/// </example>
[Cmdlet(VerbsCommon.Enter, "VTree")]
[Alias("vtree", "xtree", "ztw")]
[OutputType(typeof(void))]
public sealed class EnterVTreeCommand : PSCmdlet
{
    /// <summary>Where to start: <c>$PWD</c> moves there first (default: <c>$PWD</c> as it is).</summary>
    [Parameter(Position = 0)]
    [ValidateNotNullOrEmpty]
    public string? Path { get; set; }

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        if (SessionMode.IsRunning)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException("VTree is already running."), "AlreadyRunning", ErrorCategory.InvalidOperation, null));
        }

        var startup = SessionState.Path.CurrentLocation.Path; // where Q returns, before -Path moves $PWD
        if (Path is { } path)
        {
            SessionState.Path.SetLocation(path); // a path that does not exist fails here, with the provider's error
        }

        var chord = SessionHotKey.Chord;
        SessionMode.Run(SessionState, new SessionModeOptions { LeaveKey = chord is null ? null : SessionHotKey.KeyOf(chord), ReturnTo = startup });
    }
}
