using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// The last resort, for a type with no list view and no view model of its
/// own (a <c>PSCustomObject</c>, an unknown .NET type): its properties, as
/// <c>Format-List</c> shows them, the default display set when the type has
/// one. The provider's own note properties (<c>PSPath</c>, <c>PSDrive</c>,
/// ...) are left out: the tree and the path already say all of that.
/// </summary>
public sealed class ObjectInfo : ItemInfo
{
    /// <summary>How many properties are listed.</summary>
    public const int MaxProperties = 24;

    private static readonly HashSet<string> ProviderProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "PSPath", "PSParentPath", "PSChildName", "PSDrive", "PSProvider", "PSIsContainer",
    };

    private readonly List<InfoLine> _lines = [];

    /// <summary>The properties of <paramref name="item"/>; null shows nothing (a flat drive's root).</summary>
    public ObjectInfo(PSObject? item)
    {
        if (item is null)
        {
            return;
        }

        var defaults = (item.Members["PSStandardMembers"]?.Value as PSMemberSet)?
            .Members["DefaultDisplayPropertySet"]?.Value as PSPropertySet;
        var names = defaults?.ReferencedPropertyNames.ToList()
            ?? item.Properties.Select(p => p.Name).Where(n => !ProviderProperties.Contains(n)).ToList();
        foreach (var name in names.Take(MaxProperties))
        {
            try
            {
                _lines.Add(Line(name, item.Properties[name]?.Value));
            }
            catch (GetValueException ex)
            {
                _lines.Add(new InfoLine(name, ex.InnerException?.Message ?? ex.Message) { ValueStyle = ErrorStyle });
            }
        }
    }


    /// <inheritdoc/>
    public override IReadOnlyList<InfoLine> Lines => _lines;
}
