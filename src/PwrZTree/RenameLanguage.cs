using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Text.RegularExpressions;

namespace PwrZTree;

/// <summary>
/// A line of the rename prompt as PowerShell (CLAUDE.md, "The rename
/// language"): its stages (split at <c>|</c> when it is ZTreeWin's syntax),
/// each a PowerShell expression giving the new name.
/// </summary>
/// <param name="Line">The line as typed.</param>
/// <param name="Stages">Each stage's PowerShell; a stage's result is the next one's <c>$Name</c>.</param>
/// <param name="IsLegacy">Whether the line was ZTreeWin's syntax, translated.</param>
public sealed record RenameTranslation(string Line, IReadOnlyList<string> Stages, bool IsLegacy)
{
    /// <summary>The PowerShell it runs, as shown under the line.</summary>
    public string Expression => string.Join(" | ", Stages);
}

/// <summary>A countdown went below 0 (spec §3.3.3): the user gives the next number, or stops.</summary>
public sealed class RenameSequenceException(int index) : Exception($"the sequence number went below 0 at item {index + 1}")
{
    /// <summary>The item (from 0) that had no number.</summary>
    public int Index { get; } = index;
}

/// <summary>
/// <c>$Counter</c>: the sequence number all of a mask's counters share (spec
/// §3.3.3), for the item at <see cref="Index"/>; a restart (the number the
/// user gave after a countdown went below 0) continues from there.
/// </summary>
public sealed class RenameCounter
{
    private readonly SortedDictionary<int, long> _restarts = [];

    /// <summary>The item being named, from 0.</summary>
    public int Index { get; set; }

    /// <summary>From item <paramref name="index"/> on, the sequence goes on from <paramref name="value"/>.</summary>
    public void Restart(int index, long value) => _restarts[index] = value;

    /// <summary>Counting up from <paramref name="start"/> by <paramref name="step"/>.</summary>
    public long Up(long start, long step = 1) => Value(start, step);

    /// <summary>Counting down from <paramref name="start"/> by <paramref name="step"/>; below 0 stops (<see cref="RenameSequenceException"/>).</summary>
    public long Down(long start, long step = 1)
    {
        var value = Value(start, -step);
        return value < 0 ? throw new RenameSequenceException(Index) : value;
    }

    private long Value(long start, long step)
    {
        var (from, value) = (0, start);
        foreach (var (index, restart) in _restarts)
        {
            if (index <= Index)
            {
                (from, value) = (index, restart);
            }
        }

        return value + (step * (Index - from));
    }
}

/// <summary><c>$Context</c>: where the item is (spec §3.3.4's place elements).</summary>
/// <param name="Container">The item's container (its directory).</param>
/// <param name="OtherContainer">The other pane's container in a split screen, or null.</param>
public sealed record RenameContext(string Container, string? OtherContainer)
{
    /// <summary>The item's drive: its <c>VolumeLabel</c> (a file system's label; another provider's drive description).</summary>
    public RenameDrive Drive { get; init; } = new(string.Empty);
}

/// <summary>A drive as the place elements see it.</summary>
/// <param name="VolumeLabel">The label (<c>%v</c>).</param>
public sealed record RenameDrive(string VolumeLabel);

/// <summary>
/// The rename language: the translators of every <c>Rename.ps1</c> level
/// (the module's in <c>lib/Configuration</c>, then all users' and the
/// current user's next to their profiles), loaded into a runspace, and the
/// names its translations give.
/// </summary>
/// <remarks>
/// <para>
/// Each file is loaded as a module of its own (<c>New-Module -ReturnResult</c>):
/// its helper functions are private to it, its translators run in it, and
/// what it exports (<c>ConvertTo-WordCaps</c>) is there for the translated
/// code. Entries merge by <c>Name</c> (<c>Remove = $true</c> takes one away);
/// a later level's translators are tried first, since the module's
/// <c>Mask</c> takes anything.
/// </para>
/// <para>
/// A line is PowerShell when it starts with <c>=</c> (forced), with an
/// operator (<c>-replace …</c>, read as <c>$Name -replace …</c>), with
/// <c>{</c> (a script block), or with a quoted string followed by <c>-f</c>;
/// otherwise it is ZTreeWin's syntax, split at <c>|</c> and translated stage by
/// stage. Use it on the runspace's own thread (a cmdlet's).
/// </para>
/// </remarks>
public sealed class RenameLanguage
{
    /// <summary>The file name at every level.</summary>
    public const string FileName = "Rename.ps1";

    private const string LoadScript = """
        & {
            param([string] $Path, [string] $Name)
            New-Module -Name $Name -ScriptBlock ([scriptblock]::Create((Get-Content -LiteralPath $Path -Raw))) -ReturnResult
        } @args
        """;

    private static readonly Regex Modern = new(@"^(=|\{|-[A-Za-z]+\s|'[^']*'\s*-f\b|""[^""]*""\s*-f\b)", RegexOptions.CultureInvariant);

    private readonly List<Hashtable> _translators;
    private readonly PSObject _translation;
    private readonly Dictionary<string, ScriptBlock> _compiled = new(StringComparer.Ordinal);

    private RenameLanguage(List<Hashtable> translators, List<Hashtable> elements)
    {
        _translators = translators;
        var translation = new PSObject();
        translation.Properties.Add(new PSNoteProperty("ColonElements", elements.ToArray()));
        _translation = translation;
    }

    /// <summary>The files of the levels, lowest first, that exist.</summary>
    public static IReadOnlyList<(string Level, string Path)> Levels(SessionState session, string? moduleFolder = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var levels = new List<(string, string)>
        {
            ("Module", Path.Combine(moduleFolder ?? Path.Combine(Path.GetDirectoryName(typeof(RenameLanguage).Assembly.Location)!, "Configuration"), FileName)),
        };
        if (session.PSVariable.GetValue("PROFILE") is { } profile)
        {
            foreach (var scope in new[] { "AllUsers", "CurrentUser" })
            {
                if (PSObject.AsPSObject(profile).Properties[scope + "AllHosts"]?.Value is string path && path.Length > 0)
                {
                    levels.Add((scope, Path.Combine(Path.GetDirectoryName(path)!, "PwrZTree", FileName)));
                }
            }
        }

        return levels.Where(l => File.Exists(l.Item2)).ToList();
    }

    /// <summary>Loads every level into <paramref name="session"/> (a runspace of the caller's: the cmdlet's).</summary>
    public static RenameLanguage Load(SessionState session, string? moduleFolder = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var translators = new List<(int Level, Hashtable Entry)>();
        var elements = new List<(int Level, Hashtable Entry)>();
        var levels = Levels(session, moduleFolder);
        for (var level = 0; level < levels.Count; level++)
        {
            var (name, path) = levels[level];
            var loaded = session.InvokeCommand.InvokeScript(LoadScript, path, "PwrZTree.Rename." + name).Select(o => o.BaseObject).OfType<Hashtable>().LastOrDefault()
                ?? throw new InvalidOperationException($"{path} returned no table of translators");
            Merge(translators, loaded["Translators"], level);
            Merge(elements, loaded["ColonElements"], level);
        }

        // A later level's entries are tried first; within a level, in their order.
        static List<Hashtable> Ordered(List<(int Level, Hashtable Entry)> list) =>
            list.Select((e, i) => (e, i)).OrderByDescending(x => x.e.Level).ThenBy(x => x.i).Select(x => x.e.Entry).ToList();
        return new RenameLanguage(Ordered(translators), Ordered(elements));
    }

    private static void Merge(List<(int Level, Hashtable Entry)> into, object? table, int level)
    {
        foreach (var item in table is IEnumerable list and not string ? list.Cast<object?>() : [table])
        {
            if ((item is PSObject p ? p.BaseObject : item) is not Hashtable entry || entry["Name"] is not { } name)
            {
                continue;
            }

            var at = into.FindIndex(e => string.Equals(e.Entry["Name"]?.ToString(), name.ToString(), StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                into.RemoveAt(at);
            }

            if (!LanguagePrimitives.IsTrue(entry["Remove"]))
            {
                into.Add((level, entry));
            }
        }
    }

    /// <summary>
    /// The PowerShell for <paramref name="line"/>. ZTreeWin's syntax that no
    /// translator takes, or one that fails, throws "Invalid mask: …".
    /// </summary>
    public RenameTranslation Translate(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = line.Trim();
        if (Modern.IsMatch(text))
        {
            var code = text.StartsWith('=') ? text[1..].Trim() : text;
            return new RenameTranslation(line, [code.StartsWith('-') ? "$Name " + code : code], IsLegacy: false);
        }

        var stages = new List<string>();
        foreach (var stage in text.Split('|'))
        {
            var translator = _translators.FirstOrDefault(t => Regex.IsMatch(stage, t["Match"]?.ToString() ?? "$^", RegexOptions.CultureInvariant))
                ?? throw new InvalidOperationException($"Invalid mask: no translator takes '{stage}'");
            try
            {
                var result = ((ScriptBlock)Unwrap(translator["Translate"])!).Invoke(stage, _translation);
                stages.Add(string.Concat(result.Select(r => r?.ToString())));
            }
            catch (RuntimeException ex)
            {
                throw new InvalidOperationException("Invalid mask: " + ex.Message, ex);
            }
        }

        return new RenameTranslation(line, stages, IsLegacy: true);
    }

    /// <summary>
    /// The new name of <paramref name="item"/>, the <paramref name="index"/>th
    /// of <paramref name="count"/>: each stage run in turn with the variables
    /// of the rename language, the last one's result the name.
    /// </summary>
    public string NameFor(RenameTranslation translation, PSObject item, int index, int count, DateTime date, RenameCounter counter, RenameContext context)
    {
        ArgumentNullException.ThrowIfNull(translation);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(counter);
        var name = item.Properties["PSChildName"]?.Value as string ?? item.Properties["Name"]?.Value as string ?? item.ToString();
        counter.Index = index;
        foreach (var stage in translation.Stages)
        {
            var script = Compiled(stage);
            var extension = Path.GetExtension(name);
            var variables = new List<PSVariable>
            {
                new("_", item), new("Name", name), new("BaseName", name[..^extension.Length]), new("Extension", extension),
                new("Index", index), new("Count", count), new("Date", date), new("Counter", counter), new("Context", context),
            };
            Collection<PSObject> output;
            try
            {
                output = script.InvokeWithContext(null, variables);
            }
            catch (RuntimeException ex)
            {
                // $Counter.Down ran out: the user gives the next number. Anything else is the code's own error.
                for (Exception? inner = ex; inner is not null; inner = inner.InnerException)
                {
                    if (inner is RenameSequenceException sequence)
                    {
                        throw new RenameSequenceException(sequence.Index);
                    }
                }

                throw new InvalidOperationException($"{name}: {ex.Message}", ex);
            }

            if (output.Count != 1 || output[0]?.BaseObject is null)
            {
                throw new InvalidOperationException($"'{stage}' gave {output.Count} values for {name}, not one name");
            }

            name = LanguagePrimitives.ConvertTo<string>(output[0]);
        }

        return name;
    }

    // A stage's code: a script block's body runs as it is ({ ... } is dot-sourced).
    private ScriptBlock Compiled(string stage)
    {
        if (!_compiled.TryGetValue(stage, out var script))
        {
            script = ScriptBlock.Create(stage.TrimStart().StartsWith('{') ? ". " + stage : stage);
            _compiled[stage] = script;
        }

        return script;
    }

    private static object? Unwrap(object? value) => value is PSObject pso ? pso.BaseObject : value;
}
