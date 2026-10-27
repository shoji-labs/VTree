using System.Collections;
using System.Management.Automation;

namespace PwrZTree;

/// <summary>How a viewer shows a file.</summary>
public enum ViewerShow
{
    /// <summary>Its records, a tree of objects (<see cref="ViewerEntry.Records"/>).</summary>
    Tree,

    /// <summary>Its records, rows of columns (<see cref="ViewerEntry.Records"/>).</summary>
    Grid,

    /// <summary>Mounted as a drive (<see cref="ViewerEntry.Mount"/>), its items a tree.</summary>
    Drive,
}

/// <summary>One entry of <c>Viewers.psd1</c>: which files it opens, and how.</summary>
/// <param name="Name">Identity across levels: a later level's entry of the same name replaces it.</param>
public sealed record ViewerEntry(string Name)
{
    /// <summary>The extensions it opens (with their dot); empty: any file.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>Commands that must exist (they may autoload), else the entry is skipped.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>PowerShell run with <c>$Path</c>: true when the file is this kind; null: the extension decides.</summary>
    public string? Test { get; init; }

    /// <summary>How the file is shown.</summary>
    public ViewerShow Show { get; init; }

    /// <summary>PowerShell writing the records of <c>$Path</c>, streamed (Tree, Grid).</summary>
    public string? Records { get; init; }

    /// <summary>PowerShell mounting <c>$Path</c> as the drive <c>$Name</c>, writing the drive (Drive).</summary>
    public string? Mount { get; init; }

    /// <summary>The level it comes from: Module, Plugin, AllUsers, CurrentUser.</summary>
    public string Level { get; init; } = string.Empty;

    /// <summary>The file it comes from (a plug-in's manifest for a plug-in's).</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Whether it opens files with this extension (before <see cref="Requires"/> and <see cref="Test"/>).</summary>
    public bool Takes(string extension) =>
        Extensions.Count == 0 || Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// What <c>V</c> opens a file with: the <c>Viewers.psd1</c> of every
/// configuration level, merged entry by entry (CLAUDE.md, "Configuration:
/// levels of PowerShell files"), and the viewers plug-in modules declare.
/// </summary>
/// <remarks>
/// <para>
/// Levels, lowest first: the module's (<c>Configuration</c> next to the
/// assembly), each imported module's manifest
/// (<c>PrivateData.PwrZTree.Viewers</c>: a plug-in), all users'
/// (<c>Split-Path $PROFILE.AllUsersAllHosts</c>, then <c>PwrZTree</c>), the
/// current user's (<c>Split-Path $PROFILE.CurrentUserAllHosts</c>, then
/// <c>PwrZTree</c>). An entry replaces an earlier one of the same name, in
/// its place; <c>Remove = $true</c> takes it away; a new name is added at
/// the end.
/// </para>
/// <para>
/// The files are data (<c>Import-PowerShellDataFile</c>: no code runs while
/// reading them), read again each time, so an edit applies at the next
/// <c>V</c>. A file that fails is skipped and said (<see cref="Problems"/>);
/// the other levels still apply. Call on the user's pipeline thread.
/// </para>
/// </remarks>
public sealed class ViewerConfiguration
{
    /// <summary>The file name at every level.</summary>
    public const string FileName = "Viewers.psd1";

    private readonly SessionState _session;

    /// <summary>The configuration of <paramref name="session"/> (the user's), with the module's level in <paramref name="moduleFolder"/>.</summary>
    public ViewerConfiguration(SessionState session, string? moduleFolder = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ModuleFolder = moduleFolder ?? ConfigurationFiles.ModuleFolder;
    }

    /// <summary>The module's level: <c>Configuration</c> next to the assembly (<c>lib/Configuration</c>).</summary>
    public string ModuleFolder { get; }

    /// <summary>What went wrong reading the levels the last time (each with its file), for the status line.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>The effective entries, in the order they are tried.</summary>
    public IReadOnlyList<ViewerEntry> Load()
    {
        var problems = new List<string>();
        var entries = new List<ViewerEntry>();
        foreach (var level in ConfigurationFiles.Read(_session, FileName, "Viewers", problems, ModuleFolder))
        {
            foreach (var item in level.Entries)
            {
                if (Unwrap(item) is not IDictionary entry)
                {
                    problems.Add($"{level.Path}: a viewer that is not a hashtable");
                    continue;
                }

                Merge(entries, entry, level.Level, level.Path, problems);
            }
        }

        Problems = problems;
        return entries;
    }

    private static void Merge(List<ViewerEntry> entries, IDictionary data, string level, string path, List<string> problems)
    {
        if (Text(data, "Name") is not { Length: > 0 } name)
        {
            problems.Add($"{path}: a viewer without a Name");
            return;
        }

        var at = entries.FindIndex(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (LanguagePrimitives.IsTrue(Unwrap(data["Remove"])))
        {
            if (at >= 0)
            {
                entries.RemoveAt(at);
            }

            return;
        }

        if (!Enum.TryParse<ViewerShow>(Text(data, "Show"), ignoreCase: true, out var show))
        {
            problems.Add($"{path}: viewer {name}: Show is Tree, Grid or Drive, not '{Text(data, "Show")}'");
            return;
        }

        var entry = new ViewerEntry(name)
        {
            Extensions = Texts(data, "Extensions"),
            Requires = Texts(data, "Requires"),
            Test = Text(data, "Test"),
            Show = show,
            Records = Text(data, "Records"),
            Mount = Text(data, "Mount"),
            Level = level,
            Path = path,
        };
        var missing = show == ViewerShow.Drive ? (entry.Mount is null ? "Mount" : null) : (entry.Records is null ? "Records" : null);
        if (missing is not null)
        {
            problems.Add($"{path}: viewer {name}: Show {show} needs {missing}");
            return;
        }

        if (at >= 0)
        {
            entries[at] = entry;
        }
        else
        {
            entries.Add(entry);
        }
    }

    private static object? Unwrap(object? value) => ConfigurationFiles.Unwrap(value);

    private static string? Text(IDictionary data, string key) => ConfigurationFiles.Text(data, key);

    private static List<string> Texts(IDictionary data, string key) => ConfigurationFiles.Texts(data, key);
}