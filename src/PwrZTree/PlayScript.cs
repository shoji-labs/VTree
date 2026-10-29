using System.Globalization;
using ShojiTty.Terminal;

namespace PwrZTree;

/// <summary>One step of a <see cref="PlayScript"/>: keys to press, a pause, a caption, or text to wait for.</summary>
/// <param name="Keys">The keys, pressed <see cref="PlayScript.TypePace"/> apart (none for a pause or a caption).</param>
/// <param name="Pause">How long to wait after the step.</param>
/// <param name="Caption">Text for the status line (a demo's caption), or null.</param>
/// <param name="Expect">Text that must be on screen before the play goes on (<see cref="PlayScript.ExpectTimeout"/>), or null.</param>
/// <param name="Signal">A file to write in <see cref="SessionModeOptions.PlaySignals"/> (its name, then its text), for whoever records the play, or null.</param>
/// <param name="Drag">A window's border dragged by the mouse: the window (its title, or <c>Files</c>) and how many cells, or null.</param>
/// <param name="Select">An item of the file window to move the cursor to, by name, or null.</param>
/// <param name="Zoom">What the recorder magnifies from now on (see <see cref="PlayScript"/>'s <c>zoom</c>), <c>off</c>, or null.</param>
public sealed record PlayStep(IReadOnlyList<KeyInput> Keys, TimeSpan Pause, string? Caption, string? Expect = null, (string Name, string Text)? Signal = null, (string Target, int Cells)? Drag = null, string? Select = null, string? Zoom = null);

/// <summary>
/// Keys played into a session as if typed (<see cref="SessionModeOptions.Play"/>),
/// for a recorded demo: no keys are sent to the desktop, so nothing reaches
/// another window. A step is a line:
/// <list type="bullet">
/// <item><c>Down</c>, <c>Enter</c>, <c>F3</c>, <c>Ctrl+T</c>, <c>Alt+S</c>, <c>Shift+F10</c>, <c>t</c>: one key (KeyCode names, or one character);</item>
/// <item><c>Down*3</c>: the key three times;</item>
/// <item><c>type *.log</c>: the text, one character at a time;</item>
/// <item><c>wait 1.5</c>: seconds of nothing;</item>
/// <item><c>say Tag files, then copy them</c>: a caption on the status line;</item>
/// <item><c>expect to:</c>: waits until the text is on screen (<c>expect a|b</c>: either). If it never comes, the
/// play stops and the session ends: keys meant for a prompt that did not open
/// would otherwise run as commands (a demo once typed <c>dst</c> into the tree,
/// and <c>O</c> opened a file on the desktop).</item>
/// <item><c>signal resize 0.6</c>: writes the file <c>resize</c>, holding <c>0.6</c>, in
/// <see cref="SessionModeOptions.PlaySignals"/>: the recorder acts on it (it resizes the
/// terminal's window, which nothing inside the terminal can do).</item>
/// <item><c>drag Info -20</c>: drags the border before a window (by its title; <c>Files</c>
/// is the file list under the tree) 20 cells left or up, with the mouse, as a user does:
/// the border beside it when windows are side by side, its title bar when stacked.</item>
/// <item><c>select people.json</c>: the file window's cursor to that item, by name (a
/// script that counts rows breaks when a file is added or missing).</item>
/// <item><c>zoom eXecute/title</c>: the recorder magnifies that part of the screen until the
/// next <c>zoom</c> (<c>zoom off</c>: the whole screen). A window by its title, or with
/// <c>/title</c> its title bar, with <c>/status</c> its last two rows; also <c>footer</c>
/// (the command menu and status line), <c>taskbar</c>, <c>files</c>, <c>tree</c>. PwrZTree
/// knows where each is: it writes the rectangle, in cells, as the <c>zoom</c> signal.</item>
/// </list>
/// Every step but a <c>wait</c> is followed by <see cref="StepPace"/>.
/// A letter with Ctrl or Alt is sent in lower case, as a terminal sends it.
/// </summary>
public static class PlayScript
{
    /// <summary>How long an <c>expect</c> waits.</summary>
    public static readonly TimeSpan ExpectTimeout = TimeSpan.FromSeconds(8);

    /// <summary>The pause after each step.</summary>
    public static readonly TimeSpan StepPace = TimeSpan.FromMilliseconds(450);

    /// <summary>The pause between the keys of one step.</summary>
    public static readonly TimeSpan TypePace = TimeSpan.FromMilliseconds(70);

    /// <summary>The steps of <paramref name="lines"/>; a line it cannot read throws, naming it.</summary>
    public static List<PlayStep> Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var steps = new List<PlayStep>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            steps.Add(Step(line));
        }

        return steps;
    }

    private static PlayStep Step(string line)
    {
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        var verb = space < 0 ? line : line[..space];
        var rest = space < 0 ? string.Empty : line[(space + 1)..];
        switch (verb)
        {
            case "wait" when double.TryParse(rest, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds):
                return new PlayStep([], TimeSpan.FromSeconds(seconds), null);
            case "type" when rest.Length > 0:
                return new PlayStep([.. rest.Select(c => new KeyInput(KeyCode.Character, c))], StepPace, null);
            case "say":
                return new PlayStep([], StepPace, rest);
            case "expect" when rest.Length > 0:
                return new PlayStep([], TimeSpan.Zero, null, rest);
            case "signal" when rest.Length > 0:
                return new PlayStep([], StepPace, null, Signal: SignalOf(rest));
            case "drag" when DragOf(rest) is { } drag:
                return new PlayStep([], StepPace, null, Drag: drag);
            case "select" when rest.Length > 0:
                return new PlayStep([], StepPace, null, Select: rest);
            case "zoom" when rest.Length > 0:
                return new PlayStep([], TimeSpan.Zero, null, Zoom: rest);
        }

        var times = 1;
        var star = line.LastIndexOf('*');
        if (star > 0 && int.TryParse(line[(star + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            (line, times) = (line[..star], count);
        }

        var key = Key(line) ?? throw new FormatException($"Play: '{line}' is not a key, 'type text', 'wait seconds' or 'say text'.");
        return new PlayStep([.. Enumerable.Repeat(key, times)], StepPace, null);
    }

    // "Info -20": the window, then the cells (the window's title may have spaces).
    private static (string Target, int Cells)? DragOf(string rest)
    {
        var space = rest.LastIndexOf(' ');
        return space > 0 && int.TryParse(rest[(space + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cells)
            ? (rest[..space], cells)
            : null;
    }

    // "resize 0.6": the file's name, then what it holds.
    private static (string Name, string Text) SignalOf(string rest)
    {
        var space = rest.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? (rest, string.Empty) : (rest[..space], rest[(space + 1)..]);
    }

    // A letter as a terminal sends it: lower case with Ctrl or Alt (an upper-case one matched no command).
    private static char AsTyped(char letter, KeyModifiers modifiers) =>
        IsChord(modifiers) ? char.ToLowerInvariant(letter) : letter;

    private static bool IsChord(KeyModifiers modifiers) => (modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;

    private static KeyInput? Key(string chord)
    {
        var modifiers = KeyModifiers.None;
        var parts = chord.Length > 1 ? chord.Split('+') : [chord];
        foreach (var part in parts[..^1])
        {
            modifiers |= part switch
            {
                "Ctrl" => KeyModifiers.Control,
                "Alt" => KeyModifiers.Alt,
                "Shift" => KeyModifiers.Shift,
                _ => throw new FormatException($"Play: '{part}' in '{chord}' is not Ctrl, Alt or Shift."),
            };
        }

        var name = parts[^1];
        if (name.Length == 1)
        {
            return new KeyInput(KeyCode.Character, AsTyped(name[0], modifiers), modifiers);
        }

        return Enum.TryParse<KeyCode>(name, ignoreCase: false, out var code) && code != KeyCode.Character
            ? new KeyInput(code, Modifiers: modifiers)
            : null;
    }
}
