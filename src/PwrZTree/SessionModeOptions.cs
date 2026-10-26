using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>How a <see cref="SessionMode"/> starts.</summary>
public sealed class SessionModeOptions
{
    /// <summary>Where the taskbar sits: top (macOS, the default), bottom centre (Dock) or bottom right (Windows 7).</summary>
    public TaskBarPosition TaskBar { get; init; } = TaskBarPosition.Top;

    /// <summary>
    /// Whether eXecute consoles load the user's profiles, as a new terminal
    /// tab would. Default: unless this pwsh was started with <c>-NoProfile</c>.
    /// </summary>
    public bool LoadProfile { get; init; } = !SessionMode.StartedWithoutProfile();

    /// <summary>The key that also leaves (the hotkey that entered), besides <c>q</c> and Esc in the tree.</summary>
    public KeyInput? LeaveKey { get; init; }

    /// <summary>Logs the whole branch of the drive's root at the start (ZTW <c>*</c>; for small drives and demos).</summary>
    public bool LogBranch { get; init; }

    /// <summary>Starts in the expanded file window.</summary>
    public bool Expand { get; init; }

    /// <summary>Tags the files of the start folder matching these wildcards.</summary>
    public IReadOnlyList<string> Tag { get; init; } = [];

    /// <summary>Opens the eXecute prompt at the start.</summary>
    public bool Execute { get; init; }

    /// <summary>With <see cref="Execute"/>: lines typed at the first prompt, each further one in another console.</summary>
    public IReadOnlyList<string> Run { get; init; } = [];

    /// <summary>Views this file of the start folder at the start (V).</summary>
    public string? View { get; init; }

    /// <summary>With <see cref="View"/>: searches it for this text from the start (the viewer's F).</summary>
    public string? Search { get; init; }

    /// <summary>Copy the tagged items here at the start, as Ctrl+C then Enter would (for screenshots of an operation's progress).</summary>
    public string? CopyTaggedTo { get; init; }

    /// <summary>
    /// The process lives on pseudo consoles of its own while the UI runs
    /// (<see cref="Pty.ConsoleTakeover"/>): nothing a command starts, however
    /// it starts it, can draw on the terminal outside its pane. The default
    /// (user, 2026-10-25: "make this the default, it works for the most
    /// part"); Windows only for now; <c>$env:PWRZTREE_OWN_CONSOLE = 0</c>
    /// turns it off.
    /// </summary>
    public bool OwnConsole { get; init; } = Environment.GetEnvironmentVariable("PWRZTREE_OWN_CONSOLE") != "0";
}
