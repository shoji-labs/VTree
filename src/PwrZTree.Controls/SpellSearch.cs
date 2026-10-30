using ShojiTty.Terminal;

namespace PwrZTree.Controls;

/// <summary>
/// ZTW's spell search, its default form (spec 01 §1.3.4): Shift with a
/// letter, or a digit, moves to the next name that starts with it, after the
/// cursor and round to the top. Upper-case letters are therefore not commands
/// in the tree or the item list; a command's letter runs on its lower case.
/// </summary>
public static class SpellSearch
{
    /// <summary>The character <paramref name="key"/> searches for, or null when it is not a spell-search key.</summary>
    public static char? CharacterOf(KeyInput key) =>
        key.Key == KeyCode.Character && (key.Modifiers & ~KeyModifiers.Shift) == KeyModifiers.None
            && (char.IsUpper(key.Character) || char.IsAsciiDigit(key.Character))
            ? key.Character
            : null;

    /// <summary>
    /// The index of the next of <paramref name="items"/> after
    /// <paramref name="from"/> whose name (<paramref name="nameOf"/>) starts
    /// with <paramref name="first"/>, in either case; -1 when none does.
    /// </summary>
    public static int Next<T>(IReadOnlyList<T> items, Func<T, string> nameOf, int from, char first)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(nameOf);
        var wanted = first.ToString();
        for (var step = 1; step <= items.Count; step++)
        {
            var index = (from + step) % items.Count;
            if (nameOf(items[index]).StartsWith(wanted, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }
}
