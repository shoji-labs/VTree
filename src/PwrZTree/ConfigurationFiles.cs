using System.Collections;
using System.Management.Automation;

namespace PwrZTree;

/// <summary>One level's table of a configuration topic (a <c>.psd1</c> file, or a plug-in's manifest).</summary>
/// <param name="Level">Module, Plugin, AllUsers or CurrentUser.</param>
/// <param name="Path">The file it comes from.</param>
/// <param name="Entries">The topic's entries there (the file's <c>Key</c> list).</param>
public sealed record ConfigurationLevel(string Level, string Path, IReadOnlyList<object?> Entries);

/// <summary>
/// The data files of a configuration topic at every level (CLAUDE.md,
/// "Configuration: levels of PowerShell files"), lowest first: the module's
/// (<c>Configuration</c> next to the assembly), each imported module's
/// manifest (<c>PrivateData.PwrZTree.&lt;Key&gt;</c>: a plug-in), all users'
/// and the current user's (<c>PwrZTree</c> next to their profiles). The
/// files are data: each is checked with the parser before
/// <c>Import-PowerShellDataFile</c> (which fails a file with code in it by
/// a terminating error), and one that fails is said and skipped.
/// </summary>
public static class ConfigurationFiles
{
    // Each level's file, lowest first, and the plug-ins' entries.
    private const string LevelsScript = """
        & {
            param([string] $ModuleFolder, [string] $FileName, [string] $Key)
            $levels = [ordered]@{ Module = Join-Path $ModuleFolder $FileName; Plugin = $null }
            foreach ($scope in 'AllUsers', 'CurrentUser') {
                $profilePath = if ($PROFILE) { $PROFILE."$($scope)AllHosts" }
                if ($profilePath) { $levels[$scope] = Join-Path (Split-Path $profilePath) 'PwrZTree' $FileName }
            }
            foreach ($level in $levels.GetEnumerator()) {
                if ($level.Key -eq 'Plugin') {
                    foreach ($plugin in Get-Module) {
                        $declared = if ($plugin.PrivateData -is [hashtable] -and $plugin.PrivateData.PwrZTree -is [hashtable]) { $plugin.PrivateData.PwrZTree[$Key] }
                        if ($declared) { [pscustomobject]@{ Level = 'Plugin'; Path = $plugin.Path; Data = @{ $Key = @($declared) }; Problem = $null } }
                    }
                    continue
                }
                if (-not (Test-Path -LiteralPath $level.Value -PathType Leaf)) { continue }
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

    /// <summary>The module's level: <c>Configuration</c> next to the assembly (<c>lib/Configuration</c>).</summary>
    public static string ModuleFolder { get; } =
        Path.Combine(Path.GetDirectoryName(typeof(ConfigurationFiles).Assembly.Location)!, "Configuration");

    /// <summary>
    /// The <paramref name="key"/> lists of <paramref name="fileName"/> at every
    /// level of <paramref name="session"/> (the user's), lowest first; what
    /// went wrong goes to <paramref name="problems"/>. Call on the user's
    /// pipeline thread.
    /// </summary>
    public static IReadOnlyList<ConfigurationLevel> Read(SessionState session, string fileName, string key, List<string> problems, string? moduleFolder = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(problems);
        var levels = new List<ConfigurationLevel>();
        foreach (var level in session.InvokeCommand.InvokeScript(LevelsScript, moduleFolder ?? ModuleFolder, fileName, key))
        {
            var name = LanguagePrimitives.ConvertTo<string>(level.Properties["Level"].Value);
            var path = LanguagePrimitives.ConvertTo<string>(level.Properties["Path"].Value);
            if (Unwrap(level.Properties["Problem"].Value) is string problem)
            {
                problems.Add($"{path}: {problem}");
                continue;
            }

            if (Unwrap(level.Properties["Data"].Value) is IDictionary data && data.Contains(key) && Unwrap(data[key]) is { } entries)
            {
                levels.Add(new ConfigurationLevel(name, path, entries is IEnumerable list and not string ? list.Cast<object?>().ToList() : [entries]));
            }
        }

        return levels;
    }

    /// <summary>A value without its PowerShell wrapper.</summary>
    public static object? Unwrap(object? value) => value is PSObject pso ? pso.BaseObject : value;

    /// <summary>A table's value as text, or null.</summary>
    public static string? Text(IDictionary data, string key)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Contains(key) && Unwrap(data[key]) is { } value ? LanguagePrimitives.ConvertTo<string>(value) : null;
    }

    /// <summary>A table's value as a list of texts (one text is a list of one).</summary>
    public static List<string> Texts(IDictionary data, string key)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Contains(key) ? Unwrap(data[key]) switch
        {
            null => [],
            string one => [one],
            IEnumerable many => many.Cast<object?>().Select(v => LanguagePrimitives.ConvertTo<string>(Unwrap(v)) ?? string.Empty).ToList(),
            var one => [LanguagePrimitives.ConvertTo<string>(one) ?? string.Empty],
        } : [];
    }
}
