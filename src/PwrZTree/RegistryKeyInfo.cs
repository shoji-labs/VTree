using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// A registry key: PowerShell has no list view for it (<c>Format-List</c>
/// shows the provider's note properties and a handle), so this view model
/// shows what a key is about: its subkey and value counts, then its values,
/// <c>(default)</c> first, as <c>Get-ItemProperty</c> would.
/// </summary>
/// <remarks>
/// Read through the PowerShell object's members, never the registry API, so
/// it compiles and loads on every platform; only Windows has the provider.
/// </remarks>
public sealed class RegistryKeyInfo : ItemInfo
{
    /// <summary>How many values are listed; the rest are counted.</summary>
    public const int MaxValues = 12;

    private readonly List<InfoLine> _lines = [];

    private RegistryKeyInfo(PSObject key)
    {
        _lines.Add(new InfoLine("Subkeys", Text(key.Properties["SubKeyCount"]?.Value)));
        var names = (key.Properties["Property"]?.Value as IEnumerable<string> ?? [])
            .OrderBy(n => n.Length == 0 ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        _lines.Add(new InfoLine("Values", names.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        if (names.Count == 0)
        {
            return;
        }

        _lines.Add(InfoLine.Heading("Values"));
        var getValue = key.Methods["GetValue"];
        foreach (var name in names.Take(MaxValues))
        {
            var label = name.Length == 0 ? "(default)" : name;
            try
            {
                _lines.Add(Line(label, Value(getValue?.Invoke(name))));
            }
            catch (MethodInvocationException ex)
            {
                _lines.Add(new InfoLine(label, ex.InnerException?.Message ?? ex.Message) { ValueStyle = ErrorStyle });
            }
        }

        if (names.Count > MaxValues)
        {
            _lines.Add(InfoLine.Text($"… {names.Count - MaxValues} more"));
        }
    }


    /// <inheritdoc/>
    public override IReadOnlyList<InfoLine> Lines => _lines;

    /// <summary>The view model for a registry key, or null for anything else.</summary>
    public static RegistryKeyInfo? From(PSObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.TypeNames.Contains("Microsoft.Win32.RegistryKey", StringComparer.Ordinal) ? new RegistryKeyInfo(item) : null;
    }

    // Binary data as hex bytes, like regedit; everything else as Format-List writes it.
    private static string Value(object? value) => value switch
    {
        PSObject { BaseObject: byte[] b } => Hex(b),
        byte[] b => Hex(b),
        _ => Text(value),
    };

    private static string Hex(byte[] bytes) => string.Join(' ', bytes.Take(16).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)))
        + (bytes.Length > 16 ? " …" : string.Empty);
}
