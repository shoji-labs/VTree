using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// <c>Enter-ZTree</c> (alias <c>ztw</c>): enters PwrZTree's session mode from
/// the prompt, as the hotkey does (user, 2026-10-24: a command besides the
/// hotkey). Typing it also autoloads the module, which binds the hotkey.
/// </summary>
/// <remarks>
/// It returns nothing: the UI is a mode of the console, like
/// <c>Enter-PSSession</c>'s, and leaving it (<c>q</c>, Esc in the tree, or the
/// hotkey) leaves the session at the UI's location, so the prompt that
/// follows is already there (rule 4).
/// </remarks>
/// <example>
/// <code>ztw</code>
/// <code>Enter-ZTree HKCU:\Software</code>
/// </example>
[Cmdlet(VerbsCommon.Enter, "ZTree")]
[Alias("ztw")]
[OutputType(typeof(void))]
public sealed class EnterZTreeCommand : PSCmdlet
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
                new InvalidOperationException("PwrZTree is already running."), "AlreadyRunning", ErrorCategory.InvalidOperation, null));
        }

        if (Path is { } path)
        {
            SessionState.Path.SetLocation(path); // a path that does not exist fails here, with the provider's error
        }

        var chord = SessionHotKey.Chord;
        SessionMode.Run(SessionState, new SessionModeOptions { LeaveKey = chord is null ? null : SessionHotKey.KeyOf(chord) });
    }
}
