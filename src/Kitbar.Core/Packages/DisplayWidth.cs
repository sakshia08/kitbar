// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace Kitbar.Core.Packages;

/// <summary>
/// How many terminal cells text takes: East Asian wide/fullwidth characters take two, combining marks and
/// format characters none. winget pads its table columns with this measure, so slicing has to use it too.
/// </summary>
public static class DisplayWidth
{
    public static int Of(Rune r)
    {
        int v = r.Value;
        if (v == 0) return 0;
        if (v < 0x20 || v is >= 0x7F and < 0xA0) return 0;
        if (v < 0x300) return 1; // fast path: ASCII and Latin-1
        var cat = Rune.GetUnicodeCategory(r);
        if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
        if (v is >= 0x1160 and <= 0x11FF) return 0; // Hangul medial vowels / final consonants combine
        return IsWide(v) ? 2 : 1;
    }

    public static int Of(string s)
    {
        int w = 0;
        foreach (var r in s.EnumerateRunes()) w += Of(r);
        return w;
    }

    /// <summary>East Asian Width W or F (the ranges that matter in practice).</summary>
    public static bool IsWide(int v) =>
        v is >= 0x1100 and <= 0x115F          // Hangul Jamo initial consonants
        or >= 0x231A and <= 0x231B or >= 0x2329 and <= 0x232A or >= 0x23E9 and <= 0x23EC or 0x23F0 or 0x23F3
        or >= 0x25FD and <= 0x25FE or >= 0x2614 and <= 0x2615 or >= 0x2648 and <= 0x2653 or 0x267F or 0x2693
        or 0x26A1 or >= 0x26AA and <= 0x26AB or >= 0x26BD and <= 0x26BE or >= 0x26C4 and <= 0x26C5 or 0x26CE
        or 0x26D4 or 0x26EA or >= 0x26F2 and <= 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2705
        or >= 0x270A and <= 0x270B or 0x2728 or 0x274C or 0x274E or >= 0x2753 and <= 0x2755 or 0x2757
        or >= 0x2795 and <= 0x2797 or 0x27B0 or 0x27BF or >= 0x2B1B and <= 0x2B1C or 0x2B50 or 0x2B55
        or >= 0x2E80 and <= 0x303E           // CJK radicals, punctuation
        or >= 0x3041 and <= 0x33FF           // Hiragana, Katakana, Bopomofo, CJK compatibility
        or >= 0x3400 and <= 0x4DBF           // CJK extension A
        or >= 0x4E00 and <= 0x9FFF           // CJK unified ideographs
        or >= 0xA000 and <= 0xA4CF           // Yi
        or >= 0xA960 and <= 0xA97F           // Hangul Jamo extended A
        or >= 0xAC00 and <= 0xD7A3           // Hangul syllables
        or >= 0xF900 and <= 0xFAFF           // CJK compatibility ideographs
        or >= 0xFE10 and <= 0xFE19 or >= 0xFE30 and <= 0xFE6F
        or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 // fullwidth forms
        or >= 0x16FE0 and <= 0x18AFF or >= 0x1B000 and <= 0x1B2FF // Tangut, Kana supplement
        or >= 0x1F004 and <= 0x1F004 or 0x1F0CF or 0x1F18E or >= 0x1F191 and <= 0x1F19A
        or >= 0x1F200 and <= 0x1F251
        or >= 0x1F300 and <= 0x1F64F           // emoji: symbols & pictographs, emoticons
        or >= 0x1F680 and <= 0x1F6FF           // transport & map
        or >= 0x1F7E0 and <= 0x1F7EB
        or >= 0x1F900 and <= 0x1F9FF or >= 0x1FA70 and <= 0x1FAFF
        or >= 0x20000 and <= 0x2FFFD or >= 0x30000 and <= 0x3FFFD; // CJK extensions B+
}
