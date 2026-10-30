using System.Collections;
using System.Globalization;
using System.Management.Automation;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;
using static PwrZTree.ConfigurationFiles;

namespace PwrZTree;

/// <summary>
/// The themes of every configuration level (<c>Theme.psd1</c>, key
/// <c>Themes</c>), merged by
/// name as every topic is (CLAUDE.md, "Configuration: levels"). An entry:
/// <list type="bullet">
/// <item><c>Name</c>; <c>Description</c>;</item>
/// <item><c>Base</c>: the theme it starts from (an earlier entry), else the built-in <see cref="Theme.Ansi"/>;</item>
/// <item><c>Chrome</c>: <c>MacOS</c> or <c>Windows</c> (the windows' title bars);</item>
/// <item><c>Roles</c>: a role (<see cref="Theme.Roles"/>) to a style, written as ZTW's <c>ZCOLORS.INI</c> does:
/// <c>'Bright Yellow on Blue'</c>, or with RGB, <c>'#FFFF55 on #0000AA'</c>, then <c>bold</c>, <c>underline</c>, <c>italic</c>, <c>dim</c>;</item>
/// <item><c>Remove = $true</c> takes a theme away.</item>
/// </list>
/// Which one is used: <c>$PwrZTreeTheme</c>, else <see cref="DefaultTheme"/>.
/// </summary>
public sealed class ThemeConfiguration
{
    /// <summary>The file name at every level.</summary>
    public const string FileName = "Theme.psd1";

    /// <summary>The theme used when <c>$PwrZTreeTheme</c> names none (user, 2026-10-26: XTreeGold's look is the default).</summary>
    public const string DefaultTheme = "XTreeGold";

    /// <summary>The variable that names the theme to use.</summary>
    public const string Variable = "PwrZTreeTheme";

    private readonly SessionState _session;

    /// <summary>The configuration of <paramref name="session"/> (the user's), with the module's level in <paramref name="moduleFolder"/>.</summary>
    public ThemeConfiguration(SessionState session, string? moduleFolder = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ModuleFolder = moduleFolder ?? ConfigurationFiles.ModuleFolder;
    }

    /// <summary>The module's level.</summary>
    public string ModuleFolder { get; }

    /// <summary>
    /// <c>$PwrZTreeTheme</c> and <c>$PwrZTreeWindowStyle</c> as the user's
    /// session has them, read by the host on the user's thread
    /// (<see cref="UserVariablesOf"/>), when the files are read in another
    /// session, off that thread; null: read from the session given.
    /// </summary>
    public (string? Theme, string? WindowStyle)? UserVariables { get; init; }

    /// <summary>The user's <c>$PwrZTreeTheme</c> and <c>$PwrZTreeWindowStyle</c> (call on the user's thread; nothing is read from the disk).</summary>
    public static (string? Theme, string? WindowStyle) UserVariablesOf(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (VariableText(session, Variable), VariableText(session, WindowStyleVariable));
    }

    /// <summary>What went wrong the last time (each with its file), for the status line.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>The effective themes, in their order (the theme picker's).</summary>
    public IReadOnlyList<Theme> Load()
    {
        var problems = new List<string>();
        var entries = new List<(string Name, IDictionary Data, string Path)>();
        foreach (var level in Read(_session, FileName, "Themes", problems, ModuleFolder))
        {
            foreach (var item in level.Entries)
            {
                if (Unwrap(item) is not IDictionary data || Text(data, "Name") is not { Length: > 0 } name)
                {
                    problems.Add($"{level.Path}: a theme that is not a hashtable with a Name");
                    continue;
                }

                var at = entries.FindIndex(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                if (LanguagePrimitives.IsTrue(Unwrap(data["Remove"])))
                {
                    if (at >= 0)
                    {
                        entries.RemoveAt(at);
                    }

                    continue;
                }

                if (at >= 0)
                {
                    entries[at] = (name, data, level.Path);
                }
                else
                {
                    entries.Add((name, data, level.Path));
                }
            }
        }

        var themes = new List<Theme>();
        foreach (var (name, data, path) in entries)
        {
            var theme = Build(name, data, path, themes, problems);
            themes.Add(theme);
        }

        Problems = problems;
        return themes.Count > 0 ? themes : [Theme.Ansi];
    }

    /// <summary>The setting in <see cref="UserSettings"/> that keeps the theme chosen (Alt+F6).</summary>
    public const string ThemeSetting = "Theme";

    /// <summary>The setting that keeps the title bars chosen.</summary>
    public const string WindowStyleSetting = "WindowStyle";

    /// <summary>
    /// The theme <c>$PwrZTreeTheme</c> names among <paramref name="themes"/>,
    /// else the one kept in <c>Settings.psd1</c> (the last chosen), else
    /// <see cref="DefaultTheme"/>, else the first.
    /// </summary>
    public Theme Chosen(IReadOnlyList<Theme> themes, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(problems);
        var wanted = VariableText(Variable) ?? UserSettings.Get(_session, ThemeSetting, problems, ModuleFolder) ?? DefaultTheme;
        if (Find(themes, wanted) is { } theme)
        {
            return theme;
        }

        problems.Add($"no theme named '{wanted}' (there are {string.Join(", ", themes.Select(t => t.Name))})");
        return Find(themes, DefaultTheme) ?? themes[0];
    }

    /// <summary>
    /// Keeps <paramref name="theme"/>: for this session (<c>$PwrZTreeTheme</c>)
    /// and in the current user's <c>Settings.psd1</c>, so the next session
    /// starts with it; returns that file, or null when there is no profile
    /// folder to keep it in.
    /// </summary>
    public string? Remember(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        _session.PSVariable.Set("global:" + Variable, theme.Name); // the user's, not a script's scope
        return UserSettings.Set(_session, ThemeSetting, theme.Name);
    }

    /// <summary>The variable that chooses the windows' title bars whatever the theme: <c>MacOS</c> or <c>Windows</c>.</summary>
    public const string WindowStyleVariable = "PwrZTreeWindowStyle";

    /// <summary><paramref name="theme"/> with the title bars <c>$PwrZTreeWindowStyle</c> asks for, if it asks.</summary>
    public Theme WithWindowStyle(Theme theme, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(problems);
        if ((VariableText(WindowStyleVariable) ?? UserSettings.Get(_session, WindowStyleSetting, problems, ModuleFolder)) is not { } wanted)
        {
            return theme;
        }

        if (Enum.TryParse<WindowChrome>(wanted, ignoreCase: true, out var chrome))
        {
            return theme with { Chrome = chrome };
        }

        problems.Add($"${WindowStyleVariable}: MacOS or Windows, not '{wanted}'");
        return theme;
    }

    /// <summary>Keeps the title bars chosen, as <see cref="Remember(Theme)"/> keeps a theme; returns the file, or null.</summary>
    public string? Remember(WindowChrome chrome)
    {
        _session.PSVariable.Set("global:" + WindowStyleVariable, chrome.ToString());
        return UserSettings.Set(_session, WindowStyleSetting, chrome.ToString());
    }

    // A variable of the user's session as text, or null when it is not set or empty.
    private string? VariableText(string name) => UserVariables is { } given
        ? (name == Variable ? given.Theme : given.WindowStyle)
        : VariableText(_session, name);

    private static string? VariableText(SessionState session, string name) =>
        LanguagePrimitives.ConvertTo<string>(Unwrap(session.PSVariable.GetValue(name))) is { Length: > 0 } text ? text : null;

    private static Theme? Find(IReadOnlyList<Theme> themes, string name) =>
        themes.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    private static Theme Build(string name, IDictionary data, string path, List<Theme> earlier, List<string> problems)
    {
        var theme = Theme.Ansi;
        if (Text(data, "Base") is { Length: > 0 } baseName)
        {
            if (Find(earlier, baseName) is { } found)
            {
                theme = found;
            }
            else
            {
                problems.Add($"{path}: theme {name}: no earlier theme named '{baseName}' to start from");
            }
        }

        theme = theme with { Name = name, Description = Text(data, "Description") ?? string.Empty };
        if (Text(data, "Chrome") is { Length: > 0 } chrome)
        {
            if (Enum.TryParse<WindowChrome>(chrome, ignoreCase: true, out var parsed))
            {
                theme = theme with { Chrome = parsed };
            }
            else
            {
                problems.Add($"{path}: theme {name}: Chrome is MacOS or Windows, not '{chrome}'");
            }
        }

        if (data.Contains("Roles") && Unwrap(data["Roles"]) is IDictionary roles)
        {
            foreach (DictionaryEntry role in roles)
            {
                var roleName = LanguagePrimitives.ConvertTo<string>(role.Key);
                var text = LanguagePrimitives.ConvertTo<string>(Unwrap(role.Value)) ?? string.Empty;
                if (Theme.RenamedRoles.TryGetValue(roleName, out var renamed))
                {
                    // Folder and File are Container and Item now: still applied, and said until the file is changed.
                    problems.Add($"{path}: theme {name}: the role '{roleName}' is called '{renamed}' now");
                    roleName = renamed;
                }

                if (!Theme.Roles.Contains(roleName, StringComparer.Ordinal))
                {
                    problems.Add($"{path}: theme {name}: '{roleName}' is not a role ({string.Join(", ", Theme.Roles)})");
                }
                else if (StyleText.TryParse(text, out var style, out var why))
                {
                    theme = theme.With(roleName, style);
                }
                else
                {
                    problems.Add($"{path}: theme {name}: {roleName}: {why}");
                }
            }
        }

        return theme;
    }
}

/// <summary>
/// A style written as text, as ZTW's <c>ZCOLORS.INI</c> writes its colours:
/// a foreground, <c>on</c> and a background, then attributes. A colour is
/// one of the 16 (<c>Black</c> ... <c>White</c>, each with <c>Bright</c>
/// before it, with or without a space), <c>Default</c> (the terminal's own),
/// or RGB (<c>#FFFF55</c>). Case does not matter.
/// </summary>
public static class StyleText
{
    private static readonly string[] Names = ["Black", "Red", "Green", "Yellow", "Blue", "Magenta", "Cyan", "White"];

    /// <summary>Reads <paramref name="text"/>; false with the reason when it is not a style.</summary>
    public static bool TryParse(string text, out Style style, out string why)
    {
        ArgumentNullException.ThrowIfNull(text);
        style = default;
        why = string.Empty;
        var words = new Queue<string>(text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries));
        Color? foreground = null, background = null;
        if (words.Count > 0 && !IsKeyword(words.Peek()))
        {
            if (Color(words, out var color) is { } bad)
            {
                why = bad;
                return false;
            }

            foreground = color;
        }

        if (words.Count > 0 && words.Peek().Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            words.Dequeue();
            if (Color(words, out var color) is { } bad)
            {
                why = bad;
                return false;
            }

            background = color;
        }

        style = new Style { Foreground = foreground, Background = background };
        while (words.Count > 0)
        {
            var word = words.Dequeue();
            switch (word.ToLowerInvariant())
            {
                case "bold": style = style with { Bold = true }; break;
                case "underline": style = style with { Underline = true }; break;
                case "italic": style = style with { Italic = true }; break;
                case "dim": style = style with { Dim = true }; break;
                default:
                    why = $"'{word}' in '{text}' is not a colour, 'on', bold, underline, italic or dim";
                    return false;
            }
        }

        return true;
    }

    private static bool IsKeyword(string word) =>
        word.ToLowerInvariant() is "on" or "bold" or "underline" or "italic" or "dim";

    // One colour from the front of words; the reason it is not one, or null.
    private static string? Color(Queue<string> words, out Color color)
    {
        color = ShojiTty.Terminal.Color.Default;
        if (words.Count == 0)
        {
            return "a colour is missing";
        }

        var word = words.Dequeue();
        if (word.StartsWith('#') && word.Length == 7 && int.TryParse(word.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            color = ShojiTty.Terminal.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return null;
        }

        if (word.Equals("Default", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var bright = false;
        if (word.StartsWith("Bright", StringComparison.OrdinalIgnoreCase))
        {
            bright = true;
            word = word.Length > "Bright".Length ? word["Bright".Length..] : words.Count > 0 ? words.Dequeue() : string.Empty;
        }

        var index = Array.FindIndex(Names, n => n.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return $"'{word}' is not a colour (Black, Red, Green, Yellow, Blue, Magenta, Cyan, White, Bright..., Default, #RRGGBB)";
        }

        color = ShojiTty.Terminal.Color.Basic(index + (bright ? Names.Length : 0));
        return null;
    }
}
