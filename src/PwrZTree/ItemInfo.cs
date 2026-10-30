using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Text;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// What the information panel shows about the current item: a view model
/// per kind of object, as labelled lines. No type names: they are noise
/// (user, 2026-10-16); the lines say what the item is.
/// </summary>
/// <remarks>
/// <see cref="For"/> picks, in this order:
/// <list type="number">
/// <item>PowerShell's own list view for the type, the one <c>Format-List</c>
/// uses (<see cref="FormatListInfo"/>). It takes precedence (user,
/// 2026-10-16): files, folders, certificates, commands and the user's own
/// formatted types show exactly what PowerShell shows for them;</item>
/// <item>a view model of our own for a type PowerShell has no list view for
/// (<see cref="RegistryKeyInfo"/>);</item>
/// <item>only for a truly unknown type (a <c>PSCustomObject</c>, a type with
/// no format data), its properties (<see cref="ObjectInfo"/>).</item>
/// </list>
/// Never build it on the UI thread: evaluating a view reads the item (a
/// file's <c>VersionInfo</c> opens it; on OneDrive that downloads it).
/// <see cref="InfoSections"/> builds it in a space with the user's profiles,
/// so their type and format data count, on that space's thread.
/// </remarks>
public abstract class ItemInfo
{

    /// <summary>The lines to show, top to bottom.</summary>
    public abstract IReadOnlyList<InfoLine> Lines { get; }

    /// <summary>Values that could not be read: red.</summary>
    internal static Style ErrorStyle { get; } = new() { Foreground = Color.BrightRed };

    /// <summary>
    /// The view model for <paramref name="item"/> (a provider's object;
    /// null for a flat drive's root), found at <paramref name="path"/>.
    /// </summary>
    public static ItemInfo For(PSObject? item, string path, ListViews views)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(views);
        if (item is null)
        {
            return new ObjectInfo(null);
        }

        // A new wrapper made here takes its type members (Mode, LinkType...)
        // from this thread's runspace, not from the space that read the item.
        var own = item.BaseObject is PSCustomObject ? item : PSObject.AsPSObject(item.BaseObject);
        foreach (var name in item.TypeNames.Except(own.TypeNames))
        {
            own.TypeNames.Add(name); // keep extra type names a provider added
        }

        if (views.For(own) is { } view)
        {
            return new FormatListInfo(own, view, views);
        }

        return RegistryKeyInfo.From(own) ?? (ItemInfo)new ObjectInfo(own);
    }

    /// <summary>
    /// A value as one line of plain text, the way <c>Format-List</c> writes
    /// it: collections as <c>{a, b, c}</c>, formattable values in the current
    /// culture, an optional .NET format string (<c>N0</c> or <c>{0:N0}</c>).
    /// Text styled for a terminal (colours, icons, hyperlinks from the user's
    /// format views) is reduced to its text; line breaks become spaces.
    /// </summary>
    public static string Text(object? value, string? format = null) => Clean(Raw(value, format), out _);

    /// <summary>
    /// A labelled value line. Anything in the file system is a link the
    /// terminal opens: a file or folder object (<c>Parent</c>,
    /// <c>Directory</c>, <c>Root</c>), a hyperlink the format view drew, a
    /// full path when <paramref name="fileSystem"/> (a link's
    /// <c>Target</c>), and a web address.
    /// </summary>
    internal static InfoLine Line(string label, object? value, string? format = null, bool fileSystem = false)
    {
        var text = Clean(Raw(value, format), out var drawn);
        var link = LinkFor(value)
            ?? Link(drawn)
            ?? WebLink(text)
            ?? (fileSystem && text.Length > 0 && Path.IsPathFullyQualified(text) ? Hyperlink.ForFile(text) : null);
        return new InfoLine(label, text)
        {
            Link = link,
            IsPath = LinkFor(value) is not null || (fileSystem && link is not null && link.Uri.StartsWith("file:", StringComparison.Ordinal)),
            Shorter = format is null ? ShorterForms(value) : [],
        };
    }

    /// <summary>
    /// Shorter forms of a date and time, so it always fits on one line:
    /// <c>2026-10-15 23:50:35</c>, <c>2026-10-15 23:50</c>, <c>2026-10-15</c>.
    /// Nothing for other values.
    /// </summary>
    public static IReadOnlyList<string> ShorterForms(object? value)
    {
        value = value is PSObject wrapped ? wrapped.BaseObject : value;
        DateTime? time = value switch
        {
            DateTime t => t,
            DateTimeOffset o => o.LocalDateTime,
            _ => null,
        };
        return time is { } when
            ? [When(when, "yyyy-MM-dd HH:mm:ss"), When(when, "yyyy-MM-dd HH:mm"), When(when, "yyyy-MM-dd")]
            : [];
    }

    private static string When(DateTime time, string format) => time.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>The <c>file://</c> link of a file system object (a file or a folder), or null for anything else.</summary>
    public static Hyperlink? LinkFor(object? value) =>
        (value is PSObject wrapped ? wrapped.BaseObject : value) is FileSystemInfo item && Path.IsPathFullyQualified(item.FullName)
            ? Hyperlink.ForFile(item.FullName)
            : null;

    /// <summary>A link for a value that is a web address, or null.</summary>
    internal static Hyperlink? WebLink(string text) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? Link(uri.AbsoluteUri)
            : null;

    // A hyperlink to an absolute URI, or null when it cannot be one.
    private static Hyperlink? Link(string? target)
    {
        if (target is null || !Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            return null;
        }

        try
        {
            return new Hyperlink(uri);
        }
        catch (ArgumentException)
        {
            return null; // too long, or not encodable: shown as plain text
        }
    }

    private static string Raw(object? value, string? format)
    {
        value = value is PSObject { BaseObject: not PSCustomObject } wrapped ? wrapped.BaseObject : value;
        if (value is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrEmpty(format))
        {
            var pattern = format.Contains("{0", StringComparison.Ordinal) ? format : "{0:" + format + "}";
            return string.Format(CultureInfo.CurrentCulture, pattern, value);
        }

        switch (value)
        {
            case string s:
                return s;
            case IDictionary:
                return value.ToString() ?? string.Empty;
            case IEnumerable items:
                var sb = new StringBuilder("{");
                var count = 0;
                foreach (var element in items)
                {
                    if (count == 8)
                    {
                        sb.Append(", …");
                        break;
                    }

                    sb.Append(count++ == 0 ? string.Empty : ", ").Append(Text(element));
                }

                return sb.Append('}').ToString();
            case IFormattable formattable:
                return formattable.ToString(null, CultureInfo.CurrentCulture);
            default:
                return value.ToString() ?? string.Empty;
        }
    }

    // Plain text on one line; the target of a hyperlink the text drew, if any.
    private static string Clean(string raw, out string? link)
    {
        link = null;
        return raw.Any(char.IsControl) ? ForeignText.Plain(raw, out link) : raw;
    }
}