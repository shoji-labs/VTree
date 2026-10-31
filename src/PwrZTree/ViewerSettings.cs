using System.Management.Automation;

namespace PwrZTree;

/// <summary>
/// The text viewer's toggles the user keeps (user, 2026-10-31: "the &amp;Line
/// numbers setting must be remembered"): line numbers (L) and source colours
/// (U), in <see cref="UserSettings"/> as the theme is. Read and written on a
/// configuration space's thread, never the UI thread (the file is under the
/// user's Documents).
/// </summary>
public sealed class ViewerSettings
{
    /// <summary>The setting that keeps whether the text viewer shows line numbers.</summary>
    public const string LineNumbersSetting = "LineNumbers";

    /// <summary>The setting that keeps whether the text viewer colours source code.</summary>
    public const string SyntaxColorsSetting = "SyntaxColors";

    /// <summary>Whether the text viewer shows line numbers (off unless kept).</summary>
    public bool LineNumbers { get; private set; }

    /// <summary>Whether the text viewer colours source code (on unless kept).</summary>
    public bool SyntaxColors { get; private set; } = true;

    /// <summary>What went wrong reading them: a file that failed, a value that is not true or false.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>Reads the kept toggles of <paramref name="space"/>'s configuration levels; one not kept keeps its default.</summary>
    public void Read(SessionState space)
    {
        ArgumentNullException.ThrowIfNull(space);
        LineNumbers = Flag(space, LineNumbersSetting, LineNumbers);
        SyntaxColors = Flag(space, SyntaxColorsSetting, SyntaxColors);
    }

    private bool Flag(SessionState space, string name, bool fallback)
    {
        if (UserSettings.Get(space, name, Problems) is not { } text)
        {
            return fallback;
        }

        if (bool.TryParse(text, out var value))
        {
            return value;
        }

        Problems.Add($"{name}: True or False, not '{text}'");
        return fallback;
    }
}
