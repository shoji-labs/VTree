using System.Collections;
using System.Management.Automation;

namespace VTree;

/// <summary>How a viewer shows a file.</summary>
public enum ViewerShow
{
    /// <summary>Its records, a tree of objects (<see cref="ViewerEntry.Records"/>).</summary>
    Tree,

    /// <summary>Its records, rows of columns (<see cref="ViewerEntry.Records"/>).</summary>
    Grid,

    /// <summary>Mounted as a drive (<see cref="ViewerEntry.Mount"/>), its items a tree.</summary>
    Drive,

    /// <summary>Pictures (<see cref="ViewerEntry.Image"/>): one for a still, a stream of them for frames.</summary>
    Image,

    /// <summary>
    /// Mounted as a drive (<see cref="ViewerEntry.Mount"/>) and opened in place: no viewer, the file becomes a
    /// container of the Directory window's tree, under its own container (an archive).
    /// </summary>
    Container,

    /// <summary>A Markdown document (<see cref="ViewerEntry.Records"/> writes its text), laid out to the window.</summary>
    Markdown,
}

/// <summary>One entry of <c>Viewers.psd1</c>: which files it opens, and how.</summary>
/// <param name="Name">Identity across levels: a later level's entry of the same name replaces it.</param>
public sealed record ViewerEntry(string Name)
{
    /// <summary>The extensions it opens (with their dot), wildcards allowed (<c>.*proj</c>); empty: any file.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>Commands that must exist (they may autoload), else the entry is skipped.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>PowerShell run with <c>$Path</c>: true when the file is this kind; null: the extension decides.</summary>
    public string? Test { get; init; }

    /// <summary>How the file is shown.</summary>
    public ViewerShow Show { get; init; }

    /// <summary>PowerShell writing the records of <c>$Path</c>, streamed (Tree, Grid).</summary>
    public string? Records { get; init; }

    /// <summary>PowerShell mounting <c>$Path</c> as the drive <c>$Name</c>, writing the drive (Drive, Container).</summary>
    public string? Mount { get; init; }

    /// <summary>
    /// The drive it mounts cannot be changed (an archive): Move, Rename, Make
    /// and Graft are refused on it before anything is asked, and nothing is
    /// copied into it (Container).
    /// </summary>
    public bool ReadOnly { get; init; }

    /// <summary>
    /// PowerShell writing the pictures of <c>$Path</c> at <c>$Width</c> by
    /// <c>$Height</c> pixels, <c>$Fps</c> a second (Image): one for a still,
    /// one after another for frames, each a file path, a stream or bytes of
    /// an encoded image, or <c>@{ Width; Height; Rgba }</c> pixels.
    /// </summary>
    public string? Image { get; init; }

    /// <summary>
    /// The plug-in it needs: a module imported before its PowerShell runs, by
    /// name, or the full path of its <c>.psm1</c> / <c>.psd1</c> (written in
    /// the file as the parts of the path from its folder); null for none.
    /// </summary>
    public string? Module { get; init; }

    /// <summary>The level it comes from: Module, AllUsers, CurrentUser.</summary>
    public string Level { get; init; } = string.Empty;

    /// <summary>The file it comes from.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Whether it opens files with this extension (before <see cref="Requires"/> and <see cref="Test"/>).</summary>
    public bool Takes(string extension) =>
        Extensions.Count == 0 || Extensions.Any(e => WildcardPattern.ContainsWildcardCharacters(e)
            ? new WildcardPattern(e, WildcardOptions.IgnoreCase).IsMatch(extension)
            : string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// What <c>V</c> opens a file with: the <c>Viewers.psd1</c> of every
/// configuration level, merged entry by entry (CLAUDE.md, "Configuration:
/// levels of PowerShell files"). A plug-in is a module an entry names
/// (<see cref="ViewerEntry.Module"/>).
/// </summary>
/// <remarks>
/// <para>
/// Levels, lowest first: the module's (<c>Configuration</c> next to the
/// assembly), all users'
/// (<c>Split-Path $PROFILE.AllUsersAllHosts</c>, then <c>VTree</c>), the
/// current user's (<c>Split-Path $PROFILE.CurrentUserAllHosts</c>, then
/// <c>VTree</c>). An entry replaces an earlier one of the same name, in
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
            problems.Add($"{path}: viewer {name}: Show is Tree, Grid, Drive, Container, Image or Markdown, not '{Text(data, "Show")}'");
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
            ReadOnly = LanguagePrimitives.IsTrue(Unwrap(data["ReadOnly"])),
            Image = Text(data, "Image"),
            Module = ModuleOf(Texts(data, "Module"), path),
            Level = level,
            Path = path,
        };
        var missing = Missing(entry);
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

    // The script that Show needs, when the entry has not got it.
    private static string? Missing(ViewerEntry entry) => entry.Show switch
    {
        ViewerShow.Drive or ViewerShow.Container => entry.Mount is null ? "Mount" : null,
        ViewerShow.Image => entry.Image is null ? "Image" : null,
        _ => entry.Records is null ? "Records" : null,
    };

    // The plug-in's parts joined from the configuration file's folder
    // (Path.Combine: the platform's separator, none written in the file; a
    // rooted part starts again there); one part that is no module file is a
    // module's name.
    private static string? ModuleOf(List<string> module, string file) => module switch
    {
        [] => null,
        [var name] when !IsModuleFile(name) => name,
        _ => System.IO.Path.GetFullPath(System.IO.Path.Combine([System.IO.Path.GetDirectoryName(file)!, .. module])),
    };

    private static bool IsModuleFile(string module) =>
        module.EndsWith(".psm1", StringComparison.OrdinalIgnoreCase) || module.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase);

    private static object? Unwrap(object? value) => ConfigurationFiles.Unwrap(value);

    private static string? Text(IDictionary data, string key) => ConfigurationFiles.Text(data, key);

    private static List<string> Texts(IDictionary data, string key) => ConfigurationFiles.Texts(data, key);
}