using System.Management.Automation;
using System.Management.Automation.Runspaces;
using ShojiTty.Terminal;
using PSPowerShell = System.Management.Automation.PowerShell;

namespace PwrZTree;

/// <summary>
/// The hotkey that enters PwrZTree from the user's prompt, and leaves it
/// (CLAUDE.md, "Interaction model"): a PSReadLine key handler, bound when the
/// module is imported into an interactive console. Default <c>Alt+z</c>; set
/// <c>$PwrZTreeHotKey</c> before importing to choose another chord, or to
/// <c>''</c> for none. A chord the user has already bound is never taken.
/// </summary>
/// <remarks>
/// The UI does not run inside the key handler: that is inside PSReadLine's
/// <c>ReadLine</c>, and the eXecute consoles read lines with PSReadLine too
/// (one per process, not re-entrant). The handler ends the line instead, and
/// the UI runs when the host next looks up <c>prompt</c> (a one-shot
/// <c>PreCommandLookupAction</c>), in an ordinary pipeline. When it ends, the
/// user's prompt is drawn at the location the UI left. Verified through wmux:
/// a ReadLine on a console's thread inside it, then the outer prompt, work.
/// </remarks>
public static class SessionHotKey
{
    /// <summary>The chord bound when <c>$PwrZTreeHotKey</c> is not set.</summary>
    public const string DefaultChord = "Alt+z";

    // Binds the chord, unless the host is not an interactive console with
    // PSReadLine, or the chord is taken. Returns the chord bound.
    private const string InstallScript = """
        if ($Host.Name -ne 'ConsoleHost' -or [Console]::IsInputRedirected -or -not (Get-Module PSReadLine)) { return }
        $chord = if (Get-Variable PwrZTreeHotKey -Scope Global -ErrorAction Ignore) { $global:PwrZTreeHotKey } else { $args[0] }
        if (-not $chord) { return }
        $bound = Get-PSReadLineKeyHandler -Chord $chord -ErrorAction Ignore | Where-Object Function -NotIn '', 'PwrZTree'
        if ($bound) {
            $Host.UI.WriteWarningLine("PwrZTree: $chord is already bound to $($bound.Function); set `$PwrZTreeHotKey to another chord before Import-Module PwrZTree.")
            return
        }
        Set-PSReadLineKeyHandler -Chord $chord -BriefDescription PwrZTree -Description 'Enter or leave PwrZTree' -ScriptBlock {
            if ([PwrZTree.SessionMode]::IsRunning) { [PwrZTree.SessionMode]::Leave(); return }
            $line = $null; $cursor = 0
            [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
            if ($line.Trim()) { [Microsoft.PowerShell.PSConsoleReadLine]::AddToHistory($line) } # Up brings it back
            [Microsoft.PowerShell.PSConsoleReadLine]::RevertLine()
            [PwrZTree.SessionHotKey]::Pressed($ExecutionContext)
            [Microsoft.PowerShell.PSConsoleReadLine]::AcceptLine()
        }
        $chord
        """;

    private static string? _chord;

    /// <summary>The chord bound, or null.</summary>
    public static string? Chord => _chord;

    /// <summary>
    /// The key handler's work: the UI starts when the host next looks up
    /// <c>prompt</c>, right after the (empty) line the handler accepts.
    /// </summary>
    public static void Pressed(EngineIntrinsics engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var commands = engine.InvokeCommand;
        var previous = commands.PreCommandLookupAction;
        EventHandler<CommandLookupEventArgs>? enter = null;
        enter = (sender, e) =>
        {
            if (sender is string name && name.Equals("prompt", StringComparison.OrdinalIgnoreCase) && commands.PreCommandLookupAction == enter)
            {
                commands.PreCommandLookupAction = previous; // once
                Enter(engine);
            }

            previous?.Invoke(sender, e);
        };
        commands.PreCommandLookupAction = enter;
    }

    /// <summary>The key a chord such as <c>Alt+z</c>, <c>Ctrl+Alt+t</c> or <c>F11</c> sends, or null.</summary>
    public static KeyInput? KeyOf(string chord)
    {
        ArgumentNullException.ThrowIfNull(chord);
        var parts = chord.Split('+');
        var modifiers = KeyModifiers.None;
        foreach (var modifier in parts[..^1])
        {
            modifiers |= modifier.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => KeyModifiers.Control,
                "ALT" => KeyModifiers.Alt,
                "SHIFT" => KeyModifiers.Shift,
                _ => (KeyModifiers)(-1),
            };
        }

        var key = parts[^1];
        if (modifiers < 0 || key.Length == 0)
        {
            return null;
        }

        if (key.Length == 1)
        {
            return new KeyInput(KeyCode.Character, key[0], modifiers);
        }

        return Enum.TryParse<KeyCode>(key, ignoreCase: true, out var code) && code != KeyCode.Character ? new KeyInput(code, '\0', modifiers) : null;
    }

    /// <summary>Binds the hotkey (on import, on the importing thread).</summary>
    internal static void Install()
    {
        if (Runspace.DefaultRunspace is null)
        {
            return;
        }

        using var ps = PSPowerShell.Create(RunspaceMode.CurrentRunspace);
        ps.AddScript(InstallScript).AddArgument(DefaultChord);
        _chord = ps.Invoke<string>().LastOrDefault();
    }

    /// <summary>Unbinds the hotkey (on Remove-Module).</summary>
    internal static void Uninstall()
    {
        if (_chord is not { } chord || Runspace.DefaultRunspace is null)
        {
            return;
        }

        using var ps = PSPowerShell.Create(RunspaceMode.CurrentRunspace);
        ps.AddScript("Remove-PSReadLineKeyHandler -Chord $args[0]").AddArgument(chord).Invoke();
        _chord = null;
    }

    private static void Enter(EngineIntrinsics engine)
    {
        try
        {
            SessionMode.Run(engine.SessionState, new SessionModeOptions { LeaveKey = _chord is { } chord ? KeyOf(chord) : null });
        }
#pragma warning disable CA1031 // The prompt must come back whatever happened; the failure is shown.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            engine.Host.UI.WriteErrorLine($"PwrZTree: {ex.Message}");
            if (Environment.GetEnvironmentVariable("PWRZTREE_DEBUG") is { } log)
            {
                File.AppendAllText(log, $"SessionMode: {ex}{Environment.NewLine}");
            }
        }
    }
}
