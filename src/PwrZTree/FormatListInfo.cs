using System.Collections.ObjectModel;
using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// PowerShell's list views (the format data <c>Format-List</c> uses), looked
/// up in a session that loaded the user's profiles, so the user's own format
/// files count too.
/// </summary>
/// <remarks>
/// Cached per type name, including "no list view". Call on that session's
/// thread, never the UI's (a view reads the item). <see cref="Clear"/> after <c>Update-FormatData</c>.
/// </remarks>
public sealed class ListViews
{
    // In a scope of its own: InvokeScript with a session state dot-sources,
    // and a typed $view of the caller's ([string] $View in the demo) turned the
    // control into text, so no type had a list view.
    private const string LookupScript = """
        & {
            param([string] $TypeName)
            foreach ($data in Get-FormatData -TypeName $TypeName -PowerShellVersion $PSVersionTable.PSVersion -ErrorAction Ignore) {
                foreach ($view in $data.FormatViewDefinition) {
                    if ($view.Control -is [System.Management.Automation.ListControl]) { $view.Control; return }
                }
            }
        } @args
        """;

    private readonly SessionState _session;
    private readonly ScriptBlock _lookup = ScriptBlock.Create(LookupScript);
    private readonly Dictionary<string, ListControl?> _byType = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ScriptBlock> _scripts = new(StringComparer.Ordinal);

    /// <summary>List views from <paramref name="session"/> (the user's).</summary>
    public ListViews(SessionState session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>
    /// The list view for <paramref name="item"/>: that of its most specific
    /// type name that has one, as <c>Format-List</c> chooses; or null.
    /// </summary>
    public ListControl? For(PSObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        foreach (var name in item.TypeNames)
        {
            if (!_byType.TryGetValue(name, out var view))
            {
                view = _session.InvokeCommand.InvokeScript(_session, _lookup, name)
                    .Select(o => o?.BaseObject).OfType<ListControl>().FirstOrDefault();
                _byType[name] = view;
            }

            if (view is not null)
            {
                return view;
            }
        }

        return null;
    }

    /// <summary>Forgets every lookup.</summary>
    public void Clear() => _byType.Clear();

    /// <summary>A format file's script block, created once, in the user's session.</summary>
    internal ScriptBlock Script(string text)
    {
        if (!_scripts.TryGetValue(text, out var script))
        {
            script = ScriptBlock.Create(text);
            _scripts[text] = script;
        }

        return script;
    }
}

/// <summary>
/// An item shown through PowerShell's own list view for its type: the same
/// labels, values and format strings as <c>Format-List</c>, one line each.
/// </summary>
public sealed class FormatListInfo : ItemInfo
{
    private readonly List<InfoLine> _lines = [];

    /// <summary>Evaluates <paramref name="view"/> for <paramref name="item"/> (on the user's pipeline thread).</summary>
    public FormatListInfo(PSObject item, ListControl view, ListViews? views = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(view);

        var scripts = views;
        var fileSystem = item.BaseObject is FileSystemInfo;
        var entry = EntryFor(item, view, scripts);
        if (entry is null)
        {
            return;
        }

        foreach (var field in entry.Items)
        {
            if (field.ItemSelectionCondition is { } condition && !Truthy(Evaluate(item, condition, scripts)))
            {
                continue;
            }

            var label = field.Label ?? field.DisplayEntry.Value;
            try
            {
                var value = Evaluate(item, field.DisplayEntry, scripts);
                _lines.Add(Line(label, value, field.FormatString, fileSystem));
            }
            catch (Exception ex) when (ex is RuntimeException or GetValueException or FormatException)
            {
                _lines.Add(new InfoLine(label, ex.Message) { ValueStyle = ErrorStyle });
            }
        }

        if (fileSystem && !OperatingSystem.IsWindows())
        {
            ShowUnixPermissions(item);
        }
    }

    // On Linux and macOS a file's Mode keeps Windows' flags (-----, ---h-):
    // its permissions are UnixMode (-rw-r--r--), with its owner, as pwsh's own
    // table view there shows them.
    private void ShowUnixPermissions(PSObject item)
    {
        var mode = _lines.FindIndex(l => l.Label == "Mode");
        var unixMode = ValueOf(item, "UnixMode");
        if (mode >= 0 && unixMode is not null)
        {
            _lines[mode] = new InfoLine("Mode", unixMode);
        }

        var at = mode >= 0 ? mode + 1 : _lines.Count;
        foreach (var name in new[] { "User", "Group" })
        {
            if (ValueOf(item, name) is { } owner && !_lines.Any(l => l.Label == name))
            {
                _lines.Insert(at++, new InfoLine(name, owner));
            }
        }
    }

    private static string? ValueOf(PSObject item, string name) =>
        item.Properties[name]?.Value is { } value ? LanguagePrimitives.ConvertTo<string>(value) : null;


    /// <inheritdoc/>
    public override IReadOnlyList<InfoLine> Lines => _lines;

    // The entry for the most specific of the item's type names; else the default one.
    private static ListControlEntry? EntryFor(PSObject item, ListControl view, ListViews? scripts)
    {
        foreach (var name in item.TypeNames)
        {
            foreach (var entry in view.Entries)
            {
                var by = entry.EntrySelectedBy;
                if (by?.TypeNames is { } names && names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        foreach (var entry in view.Entries)
        {
            var by = entry.EntrySelectedBy;
            var conditions = by?.SelectionCondition;
            if (conditions is { Count: > 0 } && conditions.Any(c => Truthy(Evaluate(item, c, scripts))))
            {
                return entry;
            }
        }

        return view.Entries.FirstOrDefault(e => e.EntrySelectedBy is null ||
            ((e.EntrySelectedBy.TypeNames?.Count ?? 0) == 0 && (e.EntrySelectedBy.SelectionCondition?.Count ?? 0) == 0));
    }

    private static object? Evaluate(PSObject item, DisplayEntry entry, ListViews? scripts)
    {
        if (entry.ValueType == DisplayEntryValueType.Property)
        {
            return item.Properties[entry.Value]?.Value;
        }

        var script = scripts?.Script(entry.Value) ?? ScriptBlock.Create(entry.Value);
        Collection<PSObject> results = script.InvokeWithContext(null, [new PSVariable("_", item)]);
        return results.Count switch
        {
            0 => null,
            1 => results[0],
            _ => results.ToArray(),
        };
    }

    private static bool Truthy(object? value) => LanguagePrimitives.IsTrue(value);

}
