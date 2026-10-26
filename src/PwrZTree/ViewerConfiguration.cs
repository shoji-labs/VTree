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

    // Each level's file, lowest first, and the plug-ins' entries.
    private const string LevelsScript = """
        & {
            param([string] $ModuleFolder, [string] $FileName)
            $levels = [ordered]@{ Module = Join-Path $ModuleFolder $FileName; Plugin = $null }
            foreach ($scope in 'AllUsers', 'CurrentUser') {
                $profilePath = if ($PROFILE) { $PROFILE."$($scope)AllHosts" }
                if ($profilePath) { $levels[$scope] = Join-Path (Split-Path $profilePath) 'PwrZTree' $FileName }
            }
            foreach ($level in $levels.GetEnumerator()) {
                if ($level.Key -eq 'Plugin') {
                    foreach ($plugin in Get-Module) {
                        $declared = if ($plugin.PrivateData -is [hashtable] -and $plugin.PrivateData.PwrZTree -is [hashtable]) { $plugin.PrivateData.PwrZTree.Viewers }
                        if ($declared) { [pscustomobject]@{ Level = 'Plugin'; Path = $plugin.Path; Data = @{ Viewers = @($declared) }; Problem = $null } }
                    }
                    continue
                }
                if (-not (Test-Path -LiteralPath $level.Value -PathType Leaf)) { continue }
                # Checked before reading: Import-PowerShellDataFile fails a file
                # with code in it by a terminating error.
                $tokens = $errors = $null
                $ast = [System.Management.Automation.Language.Parser]::ParseFile($level.Value, [ref] $tokens, [ref] $errors)
                $code = $ast.Find({
                        param($node)
                        -not ($node -is [System.Management.Automation.Language.ScriptBlockAst] -or
                            $node -is [System.Management.Automation.Language.NamedBlockAst] -or
                            $node -is [System.Management.Automation.Language.PipelineAst] -or
                            $node -is [System.Management.Automation.Language.CommandExpressionAst] -or
                            $node -is [System.Management.Automation.Language.StatementBlockAst] -or
                            $node -is [System.Management.Automation.Language.HashtableAst] -or
                            $node -is [System.Management.Automation.Language.ArrayLiteralAst] -or
                            $node -is [System.Management.Automation.Language.ArrayExpressionAst] -or
                            $node -is [System.Management.Automation.Language.ConstantExpressionAst] -or
                            ($node -is [System.Management.Automation.Language.VariableExpressionAst] -and $node.VariablePath.UserPath -in 'true', 'false', 'null'))
                    }, $true)
                $problem = if ($errors) { "line $($errors[0].Extent.StartLineNumber): $($errors[0].Message)" }
                    elseif ($code) { "line $($code.Extent.StartLineNumber): only data is allowed, not '$($code.Extent.Text)'" }
                $data = if (-not $problem) { Import-PowerShellDataFile -LiteralPath $level.Value }
                [pscustomobject]@{ Level = $level.Key; Path = $level.Value; Data = $data; Problem = $problem }
            }
        } @args
        """;

    private readonly SessionState _session;

    /// <summary>The configuration of <paramref name="session"/> (the user's), with the module's level in <paramref name="moduleFolder"/>.</summary>
    public ViewerConfiguration(SessionState session, string? moduleFolder = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ModuleFolder = moduleFolder ?? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(ViewerConfiguration).Assembly.Location)!, "Configuration");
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
        foreach (var level in _session.InvokeCommand.InvokeScript(LevelsScript, ModuleFolder, FileName))
        {
            var name = LanguagePrimitives.ConvertTo<string>(level.Properties["Level"].Value);
            var path = LanguagePrimitives.ConvertTo<string>(level.Properties["Path"].Value);
            if (Unwrap(level.Properties["Problem"].Value) is string problem)
            {
                problems.Add($"{path}: {problem}");
                continue;
            }

            if (Unwrap(level.Properties["Data"].Value) is not IDictionary data || Unwrap(data["Viewers"]) is not { } viewers)
            {
                continue;
            }

            foreach (var item in viewers is IEnumerable list and not string ? list.Cast<object?>() : [viewers])
            {
                if (Unwrap(item) is not IDictionary entry)
                {
                    problems.Add($"{path}: a viewer that is not a hashtable");
                    continue;
                }

                Merge(entries, entry, name, path, problems);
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

    private static object? Unwrap(object? value) => value is PSObject pso ? pso.BaseObject : value;

    private static string? Text(IDictionary data, string key) =>
        data.Contains(key) && Unwrap(data[key]) is { } value ? LanguagePrimitives.ConvertTo<string>(value) : null;

    private static List<string> Texts(IDictionary data, string key) => data.Contains(key) ? Unwrap(data[key]) switch
    {
        null => [],
        string one => [one],
        IEnumerable many => many.Cast<object?>().Select(v => LanguagePrimitives.ConvertTo<string>(Unwrap(v)) ?? string.Empty).ToList(),
        var one => [LanguagePrimitives.ConvertTo<string>(one) ?? string.Empty],
    } : [];
}
