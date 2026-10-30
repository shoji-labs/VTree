using System.Management.Automation;
using System.Text;

namespace PwrZTree;

/// <summary>An entry of a history list.</summary>
/// <param name="List">The list's two-letter code (<see cref="ZtwHistory.FileRename"/>...).</param>
/// <param name="Text">What was typed.</param>
/// <param name="Mark">Null when unmarked; <c>+</c> for a plain mark (Ins), else the letter or digit it is marked with.</param>
public sealed record HistoryEntry(string List, string Text, char? Mark = null);

/// <summary>
/// PwrZTree's own history lists, in ZTreeWin's <c>ZTW.HST</c> format (user,
/// 2026-10-26: a rename's history "is a PwrZTree specific history ... use the
/// same files if possible"): one list per kind of prompt, as ZTreeWin keeps them.
/// </summary>
/// <remarks>
/// <para>
/// The format, observed in ZTreeWin 2.4.217 (spec §3.6): UTF-16 LE with a
/// byte order mark, CRLF between lines, no line end after the last. Each line
/// is a two-letter list code and the text: <c>ws=a1.txt</c> unmarked (the code
/// in lower case and <c>=</c>), <c>WS+a1.txt</c> marked, <c>WSBa1.txt</c>
/// marked with B (the code in upper case, then the mark). A list's entries are
/// newest first; lists are grouped by code. Lines PwrZTree does not use
/// (ZTreeWin's settings, <c>zt=</c>, its other lists) are kept as they are.
/// </para>
/// <para>
/// The file is never next to the module (user: "writing to the same location
/// as the module is bad"): <c>$PwrZTreeHistoryPath</c> names it, by default in
/// the user's data folder (<see cref="DefaultPath"/>), and the user may point
/// it anywhere. The first time it is missing, ZTreeWin's own <c>ZTW.HST</c> is
/// copied there when ZTreeWin is found (<see cref="SeedAsync"/>).
/// </para>
/// <para>
/// Each <see cref="Add"/> reads the file again and writes it whole (through a
/// temporary file), so two sessions do not lose each other's entries, which
/// ZTreeWin's write-on-exit does.
/// </para>
/// </remarks>
public static class ZtwHistory
{
    /// <summary>The variable that names the file.</summary>
    public const string VariableName = "PwrZTreeHistoryPath";

    /// <summary>ZTreeWin's file name.</summary>
    public const string FileName = "ZTW.HST";

    /// <summary>Unmarked entries a list keeps (ZTreeWin's 64); marked ones are kept however many.</summary>
    public const int MaxUnmarked = 64;

    /// <summary>File renames (single and tagged): ZTreeWin's "File" mode of the rename history.</summary>
    public const string FileRename = "ws";

    /// <summary>Directory renames: ZTreeWin's "Dir" mode of the rename history.</summary>
    public const string DirectoryRename = "dn";

    /// <summary>Copy's and Move's destinations ("to:").</summary>
    public const string Destination = "dp";

    /// <summary>File specifications (F).</summary>
    public const string PSItemSpec = "fs";

    /// <summary>eXecute's commands.</summary>
    public const string Execute = "xq";

    // ZTreeWin and XTree Gold, by the names of their programs: a ZTW.HST next to one is the first history.
    private static readonly string[] Programs = ["ZTW64.EXE", "ZTW.EXE", "ZTREEWIN.EXE", "XTG.EXE", "XTGOLD.COM"];

    /// <summary>
    /// The default file: <c>PwrZTree\ZTW.HST</c> in the user's roaming
    /// application data on Windows (where PSReadLine keeps its history),
    /// <c>$XDG_DATA_HOME/PwrZTree/ZTW.HST</c> (else <c>~/.local/share</c>) elsewhere.
    /// </summary>
    public static string DefaultPath
    {
        get
        {
            var folder = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data ? data
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(folder, "PwrZTree", FileName);
        }
    }

    /// <summary>The file <paramref name="session"/>'s <c>$PwrZTreeHistoryPath</c> names, else <see cref="DefaultPath"/>.</summary>
    public static string PathOf(SessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return LanguagePrimitives.ConvertTo<string>(session.PSVariable.GetValue(VariableName)) is { Length: > 0 } path
            ? session.Path.GetUnresolvedProviderPathFromPSPath(path)
            : DefaultPath;
    }

    /// <summary>
    /// When <paramref name="path"/> does not exist: the <c>ZTW.HST</c> of
    /// ZTreeWin's install folder, else of the ZTreeWin (or XTree Gold)
    /// program <c>Get-Command</c> finds on PATH (in <paramref name="space"/>),
    /// copied there. Returns where it came from, or null. It reads the disk:
    /// never call it on the UI thread.
    /// </summary>
    public static async Task<string?> SeedAsync(ProviderSpace space, string path)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(path);
        if (File.Exists(path))
        {
            return null;
        }

        // ZTreeWin's install folders (its manual's default, C:\Program Files\ZTree),
        // then the programs Get-Command finds on PATH.
        const string Find = """
            param([string[]] $Programs, [string] $FileName)
            $folders = @(${env:ProgramFiles}, ${env:ProgramFiles(x86)}) | Where-Object { $_ } |
                ForEach-Object { Join-Path $_ 'ZTree'; Join-Path $_ 'ZTreeWin' }
            $folders += @(Get-Command -Name $Programs -CommandType Application -ErrorAction Ignore | ForEach-Object { Split-Path $_.Source })
            foreach ($folder in $folders) {
                $history = Join-Path $folder $FileName
                if (Test-Path -LiteralPath $history -PathType Leaf) { return $history }
            }
            """;
        var found = await space.InvokeAsync(Find, new Dictionary<string, object?> { ["Programs"] = Programs, ["FileName"] = FileName }, null, CancellationToken.None).ConfigureAwait(false);
        if (found.Count == 0 || found[0]?.BaseObject is not string source)
        {
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(source, path);
        return source;
    }

    /// <summary>A list's entries, newest first (marked ones too); empty when the file is missing.</summary>
    public static IReadOnlyList<string> Recent(string path, string list) => Entries(path, list).Select(e => e.Text).ToList();

    /// <summary>A list's entries with their marks, newest first.</summary>
    public static IReadOnlyList<HistoryEntry> Entries(string path, string list)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(list);
        return Read(path).OfType<HistoryEntry>().Where(e => e.List.Equals(list, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Removes an unmarked entry (ZTW: Del removes it, unless it is marked); false when there was none.</summary>
    public static bool Remove(string path, string list, string text)
    {
        var removed = false;
        Update(path, list, entries =>
        {
            removed = RemoveFrom(entries, text);
            return entries;
        });
        return removed;
    }

    /// <summary>Removes an unmarked entry from a list's entries; false when there was none.</summary>
    internal static bool RemoveFrom(List<HistoryEntry> entries, string text) =>
        entries.RemoveAll(e => e.Mark is null && e.Text == text) > 0;

    /// <summary>Marks an entry of a list's entries (see <see cref="SetMark"/>); false when the letter is another's, or there is no such entry.</summary>
    internal static bool MarkIn(List<HistoryEntry> entries, string text, char? mark)
    {
        var upper = mark is { } letter ? char.ToUpperInvariant(letter) : (char?)null;
        if (upper is not null and not '+' && entries.Any(e => e.Mark == upper && e.Text != text))
        {
            return false;
        }

        var at = entries.FindIndex(e => e.Text == text);
        if (at < 0)
        {
            return false;
        }

        entries[at] = entries[at] with { Mark = upper };
        return true;
    }

    /// <summary>A list's entries with <paramref name="text"/> first (see <see cref="Add"/>).</summary>
    internal static List<HistoryEntry> Added(List<HistoryEntry> mine, string list, string text)
    {
        if (mine.Any(e => e.Mark is not null && e.Text == text))
        {
            return mine;
        }

        var kept = mine.Where(e => !(e.Mark is null && e.Text == text)).ToList();
        kept.Insert(0, new HistoryEntry(list.ToLowerInvariant(), text));
        var unmarked = 0;
        return kept.Where(e => e.Mark is not null || ++unmarked <= MaxUnmarked).ToList();
    }

    /// <summary>Whether <paramref name="text"/> can go in a list (one line, not empty).</summary>
    internal static bool Fits(string text) =>
        text.Length > 0 && !text.Contains('\n', StringComparison.Ordinal) && !text.Contains('\r', StringComparison.Ordinal);

    /// <summary>
    /// Marks an entry: <c>+</c> (Ins: kept, never rolled off) or a letter or
    /// digit (recalled by it); null takes the mark away. A letter or digit
    /// another entry has is not taken from it: false.
    /// </summary>
    public static bool SetMark(string path, string list, string text, char? mark)
    {
        if (mark is { } m && m != '+' && !char.IsAsciiLetterOrDigit(m))
        {
            throw new ArgumentOutOfRangeException(nameof(mark), mark, "A mark is +, a letter or a digit.");
        }

        var set = false;
        Update(path, list, entries =>
        {
            set = MarkIn(entries, text, mark);
            return entries;
        });
        return set;
    }

    /// <summary>
    /// Puts <paramref name="text"/> first in <paramref name="list"/> (an
    /// unmarked entry of the same text moves there; a marked one stays as it
    /// is), keeps the newest <see cref="MaxUnmarked"/> unmarked entries, and
    /// writes the file.
    /// </summary>
    public static void Add(string path, string list, string text)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(text);
        if (!Fits(text))
        {
            return;
        }

        Update(path, list, mine => Added(mine, list, text));
    }

    // Reads the file, changes one list (newest first), writes it whole.
    private static void Update(string path, string list, Func<List<HistoryEntry>, List<HistoryEntry>> change)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(list);
        var lines = Read(path);
        var code = list.ToLowerInvariant();
        var kept = change(lines.OfType<HistoryEntry>().Where(e => e.List == code).ToList());

        // The list goes where it was, or where its code sorts among the others.
        var at = lines.FindIndex(l => l is HistoryEntry e && e.List == code);
        if (at < 0)
        {
            at = lines.FindIndex(l => l is HistoryEntry e && string.Compare(e.List, code, StringComparison.OrdinalIgnoreCase) > 0);
            at = at < 0 ? lines.Count : at;
        }

        lines.RemoveAll(l => l is HistoryEntry e && e.List == code);
        lines.InsertRange(Math.Min(at, lines.Count), kept);
        Write(path, lines);
    }

    // Each line as an entry, or as the text it was when it is not one.
    private static List<object> Read(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var text = File.ReadAllText(path, Encoding.Unicode);
        return text.Split("\r\n").Where(l => l.Length > 0).Select(Parse).ToList();
    }

    private static object Parse(string line)
    {
        if (line.Length < 3 || !char.IsLetter(line[0]) || !char.IsLetter(line[1]))
        {
            return line;
        }

        var code = line[..2];
        var lower = char.IsLower(line[0]) && char.IsLower(line[1]);
        var upper = char.IsUpper(line[0]) && char.IsUpper(line[1]);
        return lower && line[2] == '=' ? new HistoryEntry(code, line[3..])
            : upper ? new HistoryEntry(code.ToLowerInvariant(), line[3..], line[2])
            : line;
    }

    private static string Format(object line) => line switch
    {
        HistoryEntry { Mark: null } e => e.List.ToLowerInvariant() + "=" + e.Text,
        HistoryEntry e => e.List.ToUpperInvariant() + e.Mark + e.Text,
        _ => (string)line,
    };

    private static void Write(string path, List<object> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, string.Join("\r\n", lines.Select(Format)), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        File.Move(temp, path, overwrite: true);
    }
}
