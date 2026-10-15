using System.Globalization;
using System.Text;

namespace PwrZTree.Terminal;

/// <summary>
/// How many terminal cells a character occupies. Getting this wrong puts the
/// cursor model out of step with the terminal, which breaks scrolling.
/// </summary>
/// <remarks>
/// A deliberately small table of the common wide ranges (CJK, Hangul,
/// full-width forms, most emoji). TODO: replace with a complete wcwidth
/// implementation (e.g. the Wcwidth package) before relying on exotic text.
/// </remarks>
internal static class CellWidth
{
    public static int Of(Rune rune)
    {
        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            return 0;
        }

        var v = rune.Value;
        return IsWide(v) ? 2 : 1;
    }

    private static bool IsWide(int v) =>
        (v >= 0x1100 && v <= 0x115F) ||   // Hangul Jamo
        (v >= 0x2E80 && v <= 0x303E) ||   // CJK radicals, punctuation
        (v >= 0x3041 && v <= 0x33FF) ||   // Kana, CJK symbols
        (v >= 0x3400 && v <= 0x4DBF) ||   // CJK extension A
        (v >= 0x4E00 && v <= 0x9FFF) ||   // CJK unified ideographs
        (v >= 0xA000 && v <= 0xA4CF) ||   // Yi
        (v >= 0xAC00 && v <= 0xD7A3) ||   // Hangul syllables
        (v >= 0xF900 && v <= 0xFAFF) ||   // CJK compatibility ideographs
        (v >= 0xFE30 && v <= 0xFE4F) ||   // CJK compatibility forms
        (v >= 0xFF00 && v <= 0xFF60) ||   // full-width forms
        (v >= 0xFFE0 && v <= 0xFFE6) ||
        (v >= 0x1F300 && v <= 0x1F64F) || // emoji: symbols, pictographs, emoticons
        (v >= 0x1F900 && v <= 0x1F9FF) || // supplemental symbols and pictographs
        (v >= 0x20000 && v <= 0x3FFFD);   // CJK extensions B and later
}
