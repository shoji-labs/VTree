using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PwrZTree;

/// <summary>
/// ZTW's Attributes (spec 02 P-ATTR), on each system's own terms. Windows:
/// a change string, <c>+X</c> / <c>-X</c> for X in R A S H (<c>+A-R</c>),
/// the letters not mentioned left as they are. Linux and macOS: the mode,
/// as <c>chmod</c> takes it, octal (<c>0644</c>, <c>755</c>) or symbolic
/// (<c>u+x,go-w</c>, <c>a=r</c>); hidden is a name that starts with a
/// period there, which Rename does.
/// </summary>
public static partial class ItemAttributes
{
    private static readonly (char Letter, FileAttributes Flag)[] Letters =
    [
        ('R', FileAttributes.ReadOnly), ('A', FileAttributes.Archive), ('S', FileAttributes.System), ('H', FileAttributes.Hidden),
    ];

    /// <summary>Windows: an item's R A S H as ZTW shows them (<c>RA-H</c>: a dash where one is off).</summary>
    public static string Show(FileAttributes attributes) =>
        string.Concat(Letters.Select(l => (attributes & l.Flag) != 0 ? l.Letter : '-'));

    /// <summary>Windows: <paramref name="text"/> as changes (<c>+A-R</c>); false when it is not one, or changes nothing.</summary>
    public static bool TryParseChange(string text, out FileAttributes add, out FileAttributes remove)
    {
        add = remove = 0;
        var line = (text ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (line.Length == 0 || !ChangePattern().IsMatch(line))
        {
            return false;
        }

        foreach (Match change in ChangeStep().Matches(line))
        {
            foreach (var letter in change.Groups["letters"].Value)
            {
                var flag = Letters.First(l => l.Letter == letter).Flag;
                if (change.Groups["sign"].Value == "+")
                {
                    add |= flag;
                    remove &= ~flag;
                }
                else
                {
                    remove |= flag;
                    add &= ~flag;
                }
            }
        }

        return add != 0 || remove != 0;
    }

    /// <summary>Windows: <paramref name="attributes"/> after the changes (Normal when nothing is left).</summary>
    public static FileAttributes Apply(FileAttributes attributes, FileAttributes add, FileAttributes remove)
    {
        var result = (attributes | add) & ~remove & ~FileAttributes.Normal;
        return result == 0 ? FileAttributes.Normal : result;
    }

    /// <summary>Unix: a mode as <c>ls -l</c> shows it, and in octal: <c>rwxr-xr-x (755)</c>.</summary>
    public static string ShowMode(UnixFileMode mode)
    {
        var text = new StringBuilder(9);
        (UnixFileMode Read, UnixFileMode Write, UnixFileMode Execute, UnixFileMode Special, char SpecialMark)[] who =
        [
            (UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute, UnixFileMode.SetUser, 's'),
            (UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute, UnixFileMode.SetGroup, 's'),
            (UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute, UnixFileMode.StickyBit, 't'),
        ];
        foreach (var (read, write, execute, special, mark) in who)
        {
            text.Append((mode & read) != 0 ? 'r' : '-');
            text.Append((mode & write) != 0 ? 'w' : '-');
            var x = (mode & execute) != 0;
            text.Append((mode & special) != 0 ? (x ? mark : char.ToUpperInvariant(mark)) : x ? 'x' : '-');
        }

        return $"{text} ({Convert.ToString((int)mode, 8).PadLeft(3, '0')})";
    }

    /// <summary>
    /// Unix: <paramref name="text"/> as <c>chmod</c> reads it, applied to
    /// <paramref name="current"/>: octal (three or four digits) sets the mode;
    /// symbolic clauses (<c>[ugoa]*[+-=][rwxst]*</c>, separated by commas)
    /// change it. False when it is neither; <paramref name="why"/> says why.
    /// </summary>
    public static bool TryParseMode(string text, UnixFileMode current, out UnixFileMode mode, out string? why)
    {
        mode = current;
        why = null;
        var line = (text ?? string.Empty).Trim();
        if (OctalPattern().IsMatch(line))
        {
            mode = (UnixFileMode)Convert.ToInt32(line, 8);
            return true;
        }

        if (line.Contains('h', StringComparison.OrdinalIgnoreCase)) // not chmod's: Windows' Hidden
        {
            why = "hidden is a name that starts with a period here: rename it (R)";
            return false;
        }

        foreach (var clause in line.Split(','))
        {
            var match = SymbolicPattern().Match(clause.Trim());
            if (!match.Success)
            {
                why = $"'{clause}' is not a mode: octal (0644) or chmod's symbols (u+x,go-w)";
                return false;
            }

            var who = match.Groups["who"].Value;
            if (who.Length == 0 || who.Contains('a', StringComparison.Ordinal))
            {
                who = "ugo";
            }

            UnixFileMode bits = 0;
            foreach (var who1 in who.Distinct())
            {
                foreach (var permission in match.Groups["permissions"].Value)
                {
                    bits |= (who1, permission) switch
                    {
                        ('u', 'r') => UnixFileMode.UserRead,
                        ('u', 'w') => UnixFileMode.UserWrite,
                        ('u', 'x') => UnixFileMode.UserExecute,
                        ('u', 's') => UnixFileMode.SetUser,
                        ('g', 'r') => UnixFileMode.GroupRead,
                        ('g', 'w') => UnixFileMode.GroupWrite,
                        ('g', 'x') => UnixFileMode.GroupExecute,
                        ('g', 's') => UnixFileMode.SetGroup,
                        ('o', 'r') => UnixFileMode.OtherRead,
                        ('o', 'w') => UnixFileMode.OtherWrite,
                        ('o', 'x') => UnixFileMode.OtherExecute,
                        (_, 't') => UnixFileMode.StickyBit,
                        _ => 0,
                    };
                }
            }

            UnixFileMode scope = 0;
            foreach (var who1 in who.Distinct())
            {
                scope |= who1 switch
                {
                    'u' => UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.SetUser,
                    'g' => UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.SetGroup,
                    _ => UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute | UnixFileMode.StickyBit,
                };
            }

            mode = match.Groups["op"].Value switch
            {
                "+" => mode | bits,
                "-" => mode & ~bits,
                _ => (mode & ~scope) | bits,
            };
        }

        return true;
    }

    [GeneratedRegex(@"^([+-][RASH]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex ChangePattern();

    [GeneratedRegex(@"(?<sign>[+-])(?<letters>[RASH]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ChangeStep();

    [GeneratedRegex(@"^[0-7]{3,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex OctalPattern();

    [GeneratedRegex(@"^(?<who>[ugoa]*)(?<op>[+=-])(?<permissions>[rwxst]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolicPattern();
}
