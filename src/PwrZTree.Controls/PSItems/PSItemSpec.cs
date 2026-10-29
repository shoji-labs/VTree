using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// ZTW's filespec (spec §1.4): which items the item list lists. Names,
/// dates and sizes, positive and negative, e.g. <c>*.log,-debug*</c>,
/// <c>&gt;=1-1-2026,&lt;2-1-2026</c>, <c>&gt;s1048576</c>, with an optional
/// label (<c>Big: &gt;s50000000</c>). Matching ignores case.
/// </summary>
/// <remarks>
/// <para>
/// Names split into a name part and an extension at the rightmost dot that
/// is not the first character, patterns the same way, and wildcards never
/// cross the dot (§1.4.2). <c>*</c> is any run in its part, <c>?</c> one
/// character (trailing: one or none; a part of only <c>?</c>: one to that
/// many), <c>[a-j]</c> or <c>◄a-j►</c> one of a set (<c>[!…]</c> none of
/// it). A pattern without a dot wants no extension, except one ending in
/// <c>*</c>, which takes any (so <c>*</c> alone lists everything, as a
/// PowerShell user expects). <c>*?</c> is rejected.
/// </para>
/// <para>
/// Groups (§1.4.3): an item passes the name group when it matches any
/// positive name and no negative one (no positive: all); the date and size
/// groups OR their positives, except that <c>&gt;</c> followed by a higher
/// <c>&lt;</c> is a range, and AND NOT their negatives (<c>&lt;&gt;</c>,
/// <c>-=</c>); the groups are ANDed. An item without a date or size (most
/// providers' items) is not judged by that group.
/// </para>
/// </remarks>
public sealed class PSItemSpec
{
    private readonly List<NamePattern> _names = [];
    private readonly List<Bound> _dates = [];
    private readonly List<Bound> _sizes = [];

    private PSItemSpec(string text) => Text = text;

    /// <summary>Everything (<c>*</c>).</summary>
    public static PSItemSpec All { get; } = Parse("*");

    /// <summary>The spec as typed.</summary>
    public string Text { get; }

    /// <summary>The label before the colon, or null (display only).</summary>
    public string? Label { get; private set; }

    /// <summary>Whether it lists everything (no filter to show).</summary>
    public bool IsAll => _dates.Count == 0 && _sizes.Count == 0 && _names.All(n => !n.Negative && n.MatchesEverything);

    /// <summary>The spec, or why it is not one (<see cref="FormatException"/>).</summary>
    public static PSItemSpec Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spec = new PSItemSpec(text.Trim());
        var body = spec.Text;
        if (Regex.Match(body, @"^\s*([^\s"":,;<>=\-][^"":,;]*?)\s*:\s*(.*)$") is { Success: true } labelled && !IsDriveLetter(labelled.Groups[1].Value))
        {
            spec.Label = labelled.Groups[1].Value;
            body = labelled.Groups[2].Value;
        }

        foreach (var token in Tokens(body))
        {
            spec.Add(token.Text, token.Quoted);
        }

        return spec;
    }

    /// <summary>Whether <paramref name="entry"/> passes.</summary>
    public bool IsMatch(PSItemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Names(entry) && Bounds(_dates, entry.Modified?.Date.Ticks) && Bounds(_sizes, entry.Length);
    }

    /// <inheritdoc/>
    public override string ToString() => Text;

    private static bool IsDriveLetter(string label) => label.Length == 1 && char.IsAsciiLetter(label[0]);

    private bool Names(PSItemEntry entry)
    {
        var (stem, extension) = (entry.Stem, entry.Extension.TrimStart('.'));
        var positives = _names.Where(n => !n.Negative).ToList();
        return (positives.Count == 0 || positives.Any(n => n.IsMatch(stem, extension)))
            && !_names.Any(n => n.Negative && n.IsMatch(stem, extension));
    }

    // Positives OR'd (a range is one positive), negatives AND NOT'd; an item without the value passes.
    private static bool Bounds(List<Bound> bounds, long? value)
    {
        if (bounds.Count == 0 || value is not { } v)
        {
            return true;
        }

        if (bounds.Any(b => b.Op == Op.NotEqual && v == b.Value))
        {
            return false;
        }

        var positives = bounds.Where(b => b.Op != Op.NotEqual).ToList();
        if (positives.Count == 0)
        {
            return true;
        }

        for (var i = 0; i < positives.Count; i++)
        {
            var b = positives[i];
            if (b.Op is Op.Greater or Op.GreaterOrEqual && i + 1 < positives.Count
                && positives[i + 1] is { Op: Op.Less or Op.LessOrEqual } upper && upper.Value > b.Value)
            {
                if (b.Holds(v) && upper.Holds(v))
                {
                    return true;
                }

                i++; // the range's upper end was used
                continue;
            }

            if (b.Holds(v))
            {
                return true;
            }
        }

        return false;
    }

    private void Add(string token, bool quoted)
    {
        var negative = false;
        if (!quoted && token.Length > 1 && token[0] == '-')
        {
            negative = true;
            token = token[1..];
        }

        if (!quoted && Relation(token) is { } relation)
        {
            var (op, rest) = relation;
            if (negative)
            {
                op = Complement(op);
            }

            if (rest.Length > 1 && rest[0] is 's' or 'S' && char.IsAsciiDigit(rest[1]))
            {
                _sizes.Add(new Bound(op, Size(rest[1..])));
            }
            else
            {
                _dates.Add(new Bound(op, Date(rest).Ticks));
            }

            return;
        }

        _names.Add(NamePattern.Parse(token, negative));
    }

    // -< is >=, -> is <=, -= is <> (§1.4.3): only "not equal" stays a negative.
    private static Op Complement(Op op) => op switch
    {
        Op.Less => Op.GreaterOrEqual,
        Op.LessOrEqual => Op.Greater,
        Op.Greater => Op.LessOrEqual,
        Op.GreaterOrEqual => Op.Less,
        Op.Equal => Op.NotEqual,
        _ => Op.Equal,
    };

    private static (Op, string)? Relation(string token)
    {
        foreach (var (text, op) in new[] { ("<=", Op.LessOrEqual), ("=<", Op.LessOrEqual), (">=", Op.GreaterOrEqual), ("=>", Op.GreaterOrEqual), ("<>", Op.NotEqual), ("<", Op.Less), (">", Op.Greater), ("=", Op.Equal) })
        {
            if (token.StartsWith(text, StringComparison.Ordinal))
            {
                return (op, token[text.Length..]);
            }
        }

        return null;
    }

    // Bytes, or with K, M, G (1024s).
    private static long Size(string text)
    {
        var match = Regex.Match(text, @"^(\d+)([kKmMgG]?)$");
        if (!match.Success)
        {
            throw new FormatException($"'s{text}' is not a size: bytes, e.g. s1048576, or s1M.");
        }

        var unit = match.Groups[2].Value.ToUpperInvariant() switch { "K" => 1L << 10, "M" => 1L << 20, "G" => 1L << 30, _ => 1L };
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) * unit;
    }

    // M-D-Y (the spec's examples) with / . or -, a two-digit year in 1970-2069; or yyyy-mm-dd; or TODAY[-n].
    private static DateTime Date(string text)
    {
        if (Regex.Match(text, @"^TODAY(?:-(\d+))?$", RegexOptions.IgnoreCase) is { Success: true } today)
        {
            var days = today.Groups[1].Success ? int.Parse(today.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            return DateTime.Today.AddDays(-days);
        }

        if (Regex.Match(text, @"^(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})$") is { Success: true } iso)
        {
            return MakeDate(iso.Groups[1].Value, iso.Groups[2].Value, iso.Groups[3].Value, text);
        }

        if (Regex.Match(text, @"^(\d{1,2})[-/.](\d{1,2})[-/.](\d{2}|\d{4})$") is { Success: true } mdy)
        {
            var year = mdy.Groups[3].Value;
            if (year.Length == 2)
            {
                var yy = int.Parse(year, CultureInfo.InvariantCulture);
                year = (yy < 70 ? 2000 + yy : 1900 + yy).ToString(CultureInfo.InvariantCulture);
            }

            return MakeDate(year, mdy.Groups[1].Value, mdy.Groups[2].Value, text);
        }

        throw new FormatException($"'{text}' is not a date: month-day-year (1-31-2026), yyyy-mm-dd, or TODAY-n.");
    }

    private static DateTime MakeDate(string year, string month, string day, string text)
    {
        var (y, m, d) = (int.Parse(year, CultureInfo.InvariantCulture), int.Parse(month, CultureInfo.InvariantCulture), int.Parse(day, CultureInfo.InvariantCulture));
        if (m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
        {
            throw new FormatException($"'{text}' is not a date.");
        }

        return new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Unspecified);
    }

    // Items split at , ; and spaces; "quoted" items keep them.
    private static IEnumerable<(string Text, bool Quoted)> Tokens(string body)
    {
        var current = new StringBuilder();
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '"')
            {
                var close = body.IndexOf('"', i + 1);
                if (close < 0)
                {
                    throw new FormatException("A quote is not closed.");
                }

                yield return (body[(i + 1)..close], true);
                i = close;
            }
            else if (c is ',' or ';' or ' ' or '\t')
            {
                if (current.Length > 0)
                {
                    yield return (current.ToString(), false);
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            yield return (current.ToString(), false);
        }
    }

    private enum Op
    {
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
        Equal,
        NotEqual,
    }

    private sealed record Bound(Op Op, long Value)
    {
        public bool Holds(long value) => Op switch
        {
            Op.Less => value < Value,
            Op.LessOrEqual => value <= Value,
            Op.Greater => value > Value,
            Op.GreaterOrEqual => value >= Value,
            Op.Equal => value == Value,
            _ => value != Value,
        };
    }

    // A name pattern: a name part and an extension part, each a regex (§1.4.2).
    private sealed class NamePattern
    {
        private readonly Regex _name;
        private readonly Regex? _extension; // null: any extension, none included

        private NamePattern(Regex name, Regex? extension, bool negative, bool everything)
        {
            _name = name;
            _extension = extension;
            Negative = negative;
            MatchesEverything = everything;
        }

        public bool Negative { get; }

        public bool MatchesEverything { get; }

        public bool IsMatch(string stem, string extension) =>
            _name.IsMatch(stem) && (_extension is null || _extension.IsMatch(extension));

        public static NamePattern Parse(string pattern, bool negative)
        {
            if (pattern.Contains("*?", StringComparison.Ordinal))
            {
                throw new FormatException($"'{pattern}': '*?' is not a pattern.");
            }

            string name;
            string? extension; // null: any
            var dot = pattern.LastIndexOf('.');
            var inner = pattern.IndexOf('.', 1) is var d && d > 0 ? d : -1; // a dot that is not the first character
            if (inner < 0)
            {
                // No separating dot: no extension, unless it ends in * (then any).
                (name, extension) = (pattern, pattern.EndsWith('*') ? null : string.Empty);
            }
            else if (dot == pattern.Length - 1)
            {
                var trimmed = pattern[..^1];
                var other = trimmed.IndexOf('.', 1);
                (name, extension) = other > 0 ? (trimmed[..trimmed.LastIndexOf('.')], trimmed[(trimmed.LastIndexOf('.') + 1)..]) : (trimmed, string.Empty);
            }
            else
            {
                (name, extension) = (pattern[..dot], pattern[(dot + 1)..]);
            }

            if (extension == "*")
            {
                extension = null; // .* takes any extension, none included
            }

            var everything = name == "*" && extension is null;
            return new NamePattern(Part(name), extension is null ? null : Part(extension), negative, everything);
        }

        private static Regex Part(string part)
        {
            var regex = new StringBuilder("^");
            var onlyQuestions = part.Length > 0 && part.All(c => c == '?');
            for (var i = 0; i < part.Length; i++)
            {
                var c = part[i];
                switch (c)
                {
                    case '*':
                        regex.Append(".*");
                        break;
                    case '?':
                        var run = 1;
                        while (i + run < part.Length && part[i + run] == '?')
                        {
                            run++;
                        }

                        var trailing = i + run == part.Length;
                        regex.Append(onlyQuestions ? $".{{1,{run}}}" : trailing ? $".{{0,{run}}}" : $".{{{run}}}");
                        i += run - 1;
                        break;
                    case '[' or '◄':
                        var close = part.IndexOf(c == '[' ? ']' : '►', i + 1);
                        if (close < 0)
                        {
                            throw new FormatException($"'{part}': a character set is not closed.");
                        }

                        var set = part[(i + 1)..close];
                        var negated = set.Length > 0 && set[0] is '!' or '^';
                        regex.Append('[').Append(negated ? "^" : string.Empty)
                            .Append(Regex.Escape(negated ? set[1..] : set)).Append(']'); // Escape leaves '-', so a-j stays a range
                        i = close;
                        break;
                    default:
                        regex.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }

            return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}
