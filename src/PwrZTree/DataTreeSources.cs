using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Numerics;
using System.Text;
using System.Xml;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// A tree of structured data, read a page at a time: a container with many
/// children (a JSON array of a million objects, a table's rows) shows the
/// first ones and a <see cref="MoreEntries"/> node that reads the next.
/// </summary>
public interface IPagedTreeSource : ITreeSource
{
    /// <summary>
    /// The next page of <paramref name="parent"/>'s children: the host
    /// re-reads the parent afterwards (<see cref="TreeModel.RefreshAsync"/>),
    /// which keeps the children already shown.
    /// </summary>
    void More(TreeItem parent);
}

/// <summary>The last child of a container with more children than shown: moving onto it reads the next page.</summary>
public sealed record MoreEntries
{
    /// <summary>The node's name.</summary>
    public const string Name = "…";
}

/// <summary>A value in a document, or a member of an item: the node's data.</summary>
/// <param name="Value">The value (a <see cref="PSObject"/>, an <see cref="XmlElement"/>, a list, a scalar...).</param>
public sealed record DataValue(object? Value);

/// <summary>An item a provider listed (a database's table or row): the node's data.</summary>
/// <param name="Item">The provider's object.</param>
/// <param name="IsContainer">Its children are items (read through the provider); else they are its properties.</param>
public sealed record ProviderEntry(PSObject Item, bool IsContainer);

/// <summary>
/// How values look in a data tree: a value's members (an object's
/// properties, a list's elements, an element's attributes and children) and
/// the text beside its name.
/// </summary>
public static class DataValues
{
    /// <summary>The most a value's text takes beside its name (the view cuts it to the window).</summary>
    public const int MaxDetail = 400;

    // The provider's own properties, not the item's.
    private static readonly HashSet<string> ProviderProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "PSPath", "PSParentPath", "PSChildName", "PSDrive", "PSProvider", "PSIsContainer",
    };

    /// <summary>The members of <paramref name="value"/>, each with its name; null for a value that has none (a scalar).</summary>
    public static IReadOnlyList<(string Name, object? Value)>? Members(object? value)
    {
        var pso = value as PSObject;
        var raw = pso?.BaseObject ?? value;
        switch (raw)
        {
            case null or string or char or bool or DateTime or DateTimeOffset or TimeSpan or Guid or Uri or BigInteger or byte[] or Enum:
                return null;
            case var _ when raw.GetType().IsPrimitive || raw is decimal:
                return null;
            case XmlElement element:
                return IsSimple(element) ? null : ElementMembers(element);
            case XmlAttribute or XmlCharacterData:
                return null;
            case IDictionary dictionary:
                return dictionary.Keys.Cast<object>().Select(k => (Text(k), dictionary[k])).ToList();
            case IEnumerable list:
                return list.Cast<object?>().Select((v, i) => ($"[{i}]", v)).ToList();
        }

        // An object: its properties (a JSON object's, a database row's), without the provider's.
        var members = (pso ?? PSObject.AsPSObject(raw)).Properties
            .Where(p => p.MemberType is PSMemberTypes.NoteProperty or PSMemberTypes.Property && !ProviderProperties.Contains(p.Name))
            .Select(p => (p.Name, Get(p)))
            .ToList();
        return members;
    }

    /// <summary>The text beside a value's name: a scalar as JSON writes it, an object or list by its first members.</summary>
    public static string Detail(object? value)
    {
        var raw = value is PSObject pso ? pso.BaseObject : value;
        if (raw is XmlElement { } simple && IsSimple(simple))
        {
            return Quote(simple.InnerText);
        }

        if (Members(value) is not { } members)
        {
            return Scalar(raw);
        }

        var (open, close) = raw is IEnumerable and not IDictionary and not XmlElement ? ("[", "]") : ("{", "}");
        var text = new StringBuilder(open).Append(' ');
        for (var i = 0; i < members.Count && text.Length < MaxDetail; i++)
        {
            text.Append(i == 0 ? "" : ", ");
            if (open == "{")
            {
                text.Append(members[i].Name).Append(": ");
            }

            text.Append(Members(members[i].Value) is { } inner ? Brief(members[i].Value, inner.Count) : Detail(members[i].Value));
        }

        text.Append(' ').Append(close);
        var shown = text.ToString();
        return shown.Length > MaxDetail ? shown[..MaxDetail] + "…" : shown;
    }

    /// <summary>The tree item for a member: its name and value, a leaf when the value has no members.</summary>
    public static TreeItem Item(string name, string path, object? value) =>
        new(Name(name), path) { Detail = Detail(value), Data = new DataValue(value), IsLeaf = Members(value) is null };

    /// <summary>A member's name as the tree shows it: with a colon, the value after it.</summary>
    public static string Name(string name) => GridView.Plain(name ?? string.Empty) + ":";

    private static object? Unwrap(object? value) => value is PSObject pso ? pso.BaseObject : value;

    // A value inside another's detail: how many members, in its own brackets.
    private static string Brief(object? value, int count) =>
        Unwrap(value) is IEnumerable and not IDictionary and not XmlElement ? $"[{count}]" : $"{{{count}}}";

#pragma warning disable CA1031 // A property that throws shows its error as its value.
    private static object? Get(PSPropertyInfo property)
    {
        try
        {
            return property.Value;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
#pragma warning restore CA1031

    // An element with no attributes and no child elements is its text.
    private static bool IsSimple(XmlElement element) =>
        !element.HasAttributes && !element.ChildNodes.OfType<XmlElement>().Any();

    private static List<(string Name, object? Value)> ElementMembers(XmlElement element)
    {
        var members = new List<(string, object?)>();
        foreach (XmlAttribute attribute in element.Attributes)
        {
            members.Add(("@" + attribute.Name, attribute.Value));
        }

        foreach (XmlNode child in element.ChildNodes)
        {
            switch (child)
            {
                case XmlElement inner:
                    members.Add((inner.Name, inner));
                    break;
                case XmlCharacterData { NodeType: XmlNodeType.Text or XmlNodeType.CDATA } text when !string.IsNullOrWhiteSpace(text.Value):
                    members.Add(("#text", text.Value));
                    break;
                case XmlComment comment:
                    members.Add(("#comment", comment.Value));
                    break;
            }
        }

        return members;
    }

    private static string Scalar(object? raw) => raw switch
    {
        null => "null",
        string s => Quote(s),
        char c => Quote(c.ToString()),
        bool b => b ? "true" : "false",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        byte[] bytes => $"{bytes.Length:N0} bytes",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => GridView.Plain(raw.ToString() ?? string.Empty),
    };

    private static string Text(object? key) => key is null ? "null" : LanguagePrimitives.ConvertTo<string>(key) ?? string.Empty;

    // A string as JSON writes it: quoted, its controls escaped, cut when long.
    private static string Quote(string text)
    {
        var cut = text.Length > MaxDetail;
        var shown = new StringBuilder("\"");
        foreach (var c in cut ? text[..MaxDetail] : text)
        {
            shown.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }

        return shown.Append(cut ? "…" : "\"").ToString();
    }
}

/// <summary>
/// A JSON or XML file's records as a tree (CLAUDE.md, "The viewer"): the
/// records under the file, each record's members under it. A file of one
/// record (a JSON object, one XML document element's children) shows that
/// record's members right under the file.
/// </summary>
public sealed class RecordTreeSource(RecordReader records, string fileName) : IPagedTreeSource, IDisposable
{
    private const string RootPath = "$";
    private int _shown = RecordReader.FirstDemand;

    /// <summary>The records shown.</summary>
    public RecordReader Records { get; } = records ?? throw new ArgumentNullException(nameof(records));

    /// <summary>The tree's root: the file.</summary>
    public TreeItem Root { get; } = new(fileName, RootPath);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (parent.Path != RootPath)
        {
            var value = (parent.Data as DataValue)?.Value;
            return (DataValues.Members(value) ?? []).Select((m, i) => DataValues.Item(m.Name, $"{parent.Path}/{i}", m.Value)).ToList();
        }

        var shown = _shown;
        await Records.WaitForAsync(shown, cancellationToken).ConfigureAwait(false);
        var count = Records.Count;
        // A file of one object is that object; one XML element keeps its name
        // (a project of one PropertyGroup shows the group, not only its properties).
        if (Records.IsComplete && count == 1 && Records[0].BaseObject is not XmlElement && DataValues.Members(Records[0]) is { } members)
        {
            return members.Select((m, i) => DataValues.Item(m.Name, $"{RootPath}/{i}", m.Value)).ToList();
        }

        var items = new List<TreeItem>(Math.Min(count, shown) + 1);
        for (var i = 0; i < Math.Min(count, shown); i++)
        {
            var record = Records[i];
            var name = record.BaseObject is XmlElement element ? $"{element.Name}[{i}]" : $"[{i}]"; // XML's records by their element
            items.Add(DataValues.Item(name, $"{RootPath}/{i}", record));
        }

        if (!Records.IsComplete || count > shown)
        {
            items.Add(new TreeItem(MoreEntries.Name, $"{RootPath}/more")
            {
                Detail = $"{items.Count:N0} records shown: move here for more",
                Data = new MoreEntries(),
                IsLeaf = true,
            });
        }

        return items;
    }

    /// <inheritdoc/>
    public void More(TreeItem parent) => _shown += RecordReader.FirstDemand;

    /// <inheritdoc/>
    public void Dispose() => Records.Dispose();
}

/// <summary>
/// Any provider's items as a data tree (a database mounted by PwrSqlite: its
/// tables, their rows, each row's columns): containers hold items, read
/// through the provider in the global space a page at a time; an item that
/// is not a container holds its properties.
/// </summary>
public sealed class ItemTreeSource : IPagedTreeSource
{
    /// <summary>Items listed per page.</summary>
    public const int PageSize = 1000;

    // One more than asked for, to know whether there are more.
    private const string ChildrenScript = """
        param([string] $Path, [int] $First)
        Get-ChildItem -LiteralPath $Path -ErrorAction Stop | Select-Object -First $First | ForEach-Object {
            $_
            [bool] $_.PSIsContainer
            $ExecutionContext.SessionState.Path.Combine($Path, $_.PSChildName)
        }
        """;

    private readonly SessionState _session;
    private readonly ProviderSpace _space;
    private readonly Dictionary<string, int> _shown = new(StringComparer.Ordinal);

    /// <summary>A source over the user's session, reading in <paramref name="space"/>.</summary>
    public ItemTreeSource(SessionState session, ProviderSpace? space = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _space = space ?? ProviderSpace.Global;
    }

    /// <summary>The root for a container's path (a drive's root), named <paramref name="name"/>.</summary>
    public static TreeItem RootFor(string path, string name) => new(name, path) { Data = new ProviderEntry(new PSObject(), IsContainer: true) };

    /// <inheritdoc/>
    /// <remarks>Call on the user's pipeline thread; provider reads run in the space.</remarks>
    public async Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parent);
        switch (parent.Data)
        {
            case ProviderEntry { IsContainer: false } entry:
                return Members(parent.Path + "#", entry.Item);
            case DataValue value:
                return Members(parent.Path + "/", value.Value);
        }

        var shown = _shown.GetValueOrDefault(parent.Path, PageSize);
        var drive = DriveSpec.Of(_session, parent.Path); // on the caller's thread, before the first await
        var results = await _space.InvokeAsync(
            ChildrenScript, new Dictionary<string, object?> { ["Path"] = parent.Path, ["First"] = shown + 1 }, drive, cancellationToken)
            .ConfigureAwait(false);

        var items = new List<TreeItem>(results.Count / 3);
        for (var i = 0; i + 2 < results.Count && items.Count < shown; i += 3)
        {
            var item = results[i];
            var isContainer = results[i + 1].BaseObject is true;
            var name = item.Properties["PSChildName"]?.Value as string ?? (string)results[i + 2].BaseObject;
            items.Add(new TreeItem(name, (string)results[i + 2].BaseObject)
            {
                Detail = isContainer ? null : DataValues.Detail(item),
                Data = new ProviderEntry(item, isContainer),
            });
        }

        if (results.Count / 3 > shown)
        {
            items.Add(new TreeItem(MoreEntries.Name, parent.Path + "\0more")
            {
                Detail = $"{items.Count:N0} items shown: move here for more",
                Data = new MoreEntries(),
                IsLeaf = true,
            });
        }

        return items;
    }

    /// <inheritdoc/>
    public void More(TreeItem parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        _shown[parent.Path] = _shown.GetValueOrDefault(parent.Path, PageSize) + PageSize;
    }

    private static List<TreeItem> Members(string prefix, object? value) =>
        (DataValues.Members(value) ?? []).Select((m, i) => DataValues.Item(m.Name, prefix + i.ToString(CultureInfo.InvariantCulture), m.Value)).ToList();
}
