using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// Long paths shortened to a number of cells, keeping the parts that tell
/// where the item is: the name, then its nearest parents, then the root
/// (<c>X:\</c>, <c>HKCU:\</c>, <c>/</c>, <c>\\server\share\</c>), then the
/// first folders; what is left out becomes one <c>…</c>.
/// </summary>
/// <remarks>
/// Works on any provider's path: the separator is <c>\</c> if the path has
/// one, otherwise <c>/</c>. Plain text only, measured by
/// <see cref="TextCells"/>.
/// </remarks>
public static class PathText
{
    private const char Ellipsis = '…';

    /// <summary>
    /// <paramref name="path"/> in at most <paramref name="cells"/> cells, for
    /// example <c>X:\source\…\src\alpha\docs</c>. A name too long on its own
    /// is cut in the middle, keeping its extension (<c>very…name.txt</c>).
    /// </summary>
    public static string Compact(string path, int cells)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (cells <= 0)
        {
            return string.Empty;
        }

        if (TextCells.Width(path) <= cells)
        {
            return path;
        }

        var separator = path.Contains('\\', StringComparison.Ordinal) ? '\\' : '/';
        var root = RootOf(path, separator);
        var parts = path[root.Length..].Split(separator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return Middle(path, cells);
        }

        var leaf = parts[^1];
        var sep = separator.ToString();

        // The nearest parents first, as many as fit after the root and "…".
        var tail = 1;
        string Build(int head, int tailCount)
        {
            var sb = new StringBuilder(root);
            for (var i = 0; i < head; i++)
            {
                sb.Append(parts[i]).Append(separator);
            }

            if (head + tailCount < parts.Length)
            {
                sb.Append(Ellipsis).Append(separator);
            }

            sb.AppendJoin(sep, parts[^tailCount..]);
            return sb.ToString();
        }

        if (TextCells.Width(Build(0, 1)) > cells)
        {
            // Not even root…name: drop the root, then cut the name itself.
            var bare = Ellipsis + sep + leaf;
            return TextCells.Width(bare) <= cells ? bare : Middle(leaf, cells);
        }

        while (tail + 1 < parts.Length && TextCells.Width(Build(0, tail + 1)) <= cells)
        {
            tail++;
        }

        // Then the first folders after the root, if there is room left.
        var head = 0;
        while (head + tail + 1 < parts.Length && TextCells.Width(Build(head + 1, tail)) <= cells)
        {
            head++;
        }

        return Build(head, tail);
    }

    /// <summary>
    /// <paramref name="text"/> cut in the middle to <paramref name="cells"/>
    /// cells, keeping a file extension whole when there is room for it.
    /// </summary>
    public static string Middle(string text, int cells)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (TextCells.Width(text) <= cells)
        {
            return text;
        }

        if (cells <= 1)
        {
            return cells == 1 ? Ellipsis.ToString() : string.Empty;
        }

        var dot = text.LastIndexOf('.');
        var extension = dot > 0 && text.Length - dot <= 8 ? text[dot..] : string.Empty;
        var room = cells - 1 - TextCells.Width(extension);
        if (extension.Length > 0 && room >= 2)
        {
            var stem = text[..dot];
            var back = room / 3;
            return Take(stem, room - back) + Ellipsis + TakeLast(stem, back) + extension;
        }

        var end = (cells - 1) / 2;
        return Take(text, cells - 1 - end) + Ellipsis + TakeLast(text, end);
    }

    // The part that names where the path starts, separator included.
    private static string RootOf(string path, char separator)
    {
        var provider = path.IndexOf("::", StringComparison.Ordinal);
        var start = provider >= 0 ? provider + 2 : 0;
        var doubled = new string(separator, 2);
        if (path.AsSpan(start).StartsWith(doubled, StringComparison.Ordinal))
        {
            // \\server\share\ : up to the separator after the share.
            var server = path.IndexOf(separator, start + 2);
            var share = server < 0 ? -1 : path.IndexOf(separator, server + 1);
            return share < 0 ? path : path[..(share + 1)];
        }

        var first = path.IndexOf(separator, start);
        return first < 0 ? path[..start] : path[..(first + 1)];
    }

    private static string Take(string text, int cells)
    {
        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var width = TextCells.Width(rune.ToString());
            if (used + width > cells)
            {
                break;
            }

            sb.Append(rune.ToString());
            used += width;
        }

        return sb.ToString();
    }

    private static string TakeLast(string text, int cells)
    {
        var runes = text.EnumerateRunes().ToArray();
        var used = 0;
        var i = runes.Length;
        while (i > 0)
        {
            var width = TextCells.Width(runes[i - 1].ToString());
            if (used + width > cells)
            {
                break;
            }

            used += width;
            i--;
        }

        return string.Concat(runes[i..].Select(r => r.ToString()));
    }
}
