using ShojiTty.Terminal;
using VTree.Controls;
using ShojiTty.Controls;

namespace VTree;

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

    /// <summary>
    /// Where Quit (<c>Q</c>, Esc in the tree) puts the session back, as
    /// ZTreeWin's Quit returns to the startup directory; Alt+Q (ZTW's
    /// Alt-Quit) and the hotkey leave it at the UI's location. Null: the
    /// location when the UI starts.
    /// </summary>
    public string? ReturnTo { get; init; }

    /// <summary>
    /// The container at the top of the start drive's tree (drive-qualified,
    /// as <c>$PWD</c> names it), for <c>Get-Item foo | Enter-VTree</c>. Null:
    /// the drive's root.
    /// </summary>
    public string? Root { get; init; }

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

    /// <summary>Keys played into the session once it has started, as if typed (<see cref="PlayScript"/>; for a recorded demo).</summary>
    public IReadOnlyList<string> Play { get; init; } = [];

    /// <summary>With <see cref="Play"/>: the folder where its <c>signal</c> steps write their files, or null (they do nothing).</summary>
    public string? PlaySignals { get; init; }
}
