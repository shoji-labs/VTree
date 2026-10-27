using System.Globalization;
using System.Text.RegularExpressions;

namespace PwrZTree;

/// <summary>Which of an item's timestamps New date changes (ZTW's F4: Written, Created, Accessed, all).</summary>
public enum TimestampKind
{
    /// <summary><c>LastWriteTime</c>.</summary>
    Written,

    /// <summary><c>CreationTime</c> (Linux cannot set it: left out there).</summary>
    Created,

    /// <summary><c>LastAccessTime</c>.</summary>
    Accessed,

    /// <summary>All three.</summary>
    All,
}

/// <summary>How New date's line is read (ZTW's F5).</summary>
public enum TimestampMode
{
    /// <summary>A date and time: what the item gets.</summary>
    Set,

    /// <summary>An offset (<c>+1y-5n</c>) from each item's own value.</summary>
    Adjust,

    /// <summary>Tagged items only: the first gets its value plus the offset, each next one the previous one's new value plus it.</summary>
    Increment,
}

/// <summary>
/// ZTW's New date (spec 02 P-DATE): the line read as a date and time (Set:
/// a blank date keeps the item's date, a blank time its time) or as an
/// offset (Adjust, Increment: <c>[±N(d|m|y)]…[±N(h|n|s)]…[e]</c>, days,
/// months, years, hours, minutes, seconds, then <c>e</c> to round up to the
/// next even second).
/// </summary>
public static partial class ItemTimes
{
    /// <summary>How a timestamp is shown and typed.</summary>
    public const string Format = "yyyy-MM-dd HH:mm:ss";

    /// <summary>The property names a kind sets, as <c>Set-ItemProperty</c> knows them; Created left out on Linux.</summary>
    public static IReadOnlyList<string> Properties(TimestampKind kind)
    {
        string[] all = ["LastWriteTime", "CreationTime", "LastAccessTime"];
        IEnumerable<string> names = kind switch
        {
            TimestampKind.Written => ["LastWriteTime"],
            TimestampKind.Created => ["CreationTime"],
            TimestampKind.Accessed => ["LastAccessTime"],
            _ => all,
        };
        return names.Where(n => n != "CreationTime" || !OperatingSystem.IsLinux()).ToList();
    }

    /// <summary>An item's timestamp by its property name.</summary>
    public static DateTime Of(FileSystemInfo item, string property)
    {
        ArgumentNullException.ThrowIfNull(item);
        return property switch
        {
            "CreationTime" => item.CreationTime,
            "LastAccessTime" => item.LastAccessTime,
            _ => item.LastWriteTime,
        };
    }

    /// <summary>
    /// Set: <paramref name="text"/> as a date and time (<c>2026-10-26 14:30</c>,
    /// seconds optional), a date alone (the time of <paramref name="current"/>
    /// kept), or a time alone (its date kept). False when it is none of them.
    /// </summary>
    public static bool TryParseSet(string text, DateTime current, out DateTime value)
    {
        var line = (text ?? string.Empty).Trim();
        string[] full = ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm"];
        string[] dateOnly = ["yyyy-MM-dd"];
        string[] timeOnly = ["HH:mm:ss", "HH:mm", "H:mm:ss", "H:mm"];
        const DateTimeStyles Local = DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces;
        if (DateTime.TryParseExact(line, full, CultureInfo.InvariantCulture, Local, out value))
        {
            return true;
        }

        if (DateTime.TryParseExact(line, dateOnly, CultureInfo.InvariantCulture, Local, out var date))
        {
            value = date.Date + current.TimeOfDay;
            return true;
        }

        if (DateTime.TryParseExact(line, timeOnly, CultureInfo.InvariantCulture, Local, out var time))
        {
            value = current.Date + time.TimeOfDay;
            return true;
        }

        // The user's own way of writing dates last.
        return DateTime.TryParse(line, CultureInfo.CurrentCulture, Local, out value);
    }

    /// <summary>Adjust and Increment: <paramref name="text"/> as an offset, the change it makes to a timestamp; false when it is not one.</summary>
    public static bool TryParseOffset(string text, out Func<DateTime, DateTime> offset)
    {
        offset = t => t;
        var line = (text ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var whole = OffsetPattern().Match(line);
        if (line.Length == 0 || !whole.Success)
        {
            return false;
        }

        var steps = whole.Groups["step"].Captures.Select(c => (Amount: int.Parse(c.Value[..^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), Unit: c.Value[^1])).ToList();
        var even = whole.Groups["even"].Success;
        offset = t =>
        {
            foreach (var (amount, unit) in steps)
            {
                t = unit switch
                {
                    'y' => t.AddYears(amount),
                    'm' => t.AddMonths(amount),
                    'd' => t.AddDays(amount),
                    'h' => t.AddHours(amount),
                    'n' => t.AddMinutes(amount),
                    _ => t.AddSeconds(amount),
                };
            }

            if (even)
            {
                // Up to the next even second (the FAT clock's step), unless already on one.
                var second = new DateTime(t.Ticks - (t.Ticks % TimeSpan.TicksPerSecond), t.Kind);
                if (second != t)
                {
                    second = second.AddSeconds(1);
                }

                t = second.Second % 2 == 1 ? second.AddSeconds(1) : second;
            }

            return t;
        };
        return true;
    }

    [GeneratedRegex(@"^(?<step>[+-]\d+[dmyhns])*(?<even>e)?$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetPattern();
}
