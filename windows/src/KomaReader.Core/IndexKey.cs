using System.Text;

namespace KomaReader.Core;

/// <summary>
/// The letter a name is filed under in the library's index: A to Z; for Japanese, its first
/// kana (あ, い, う… with が under か and ゃ under や); 漢 for a kanji whose reading is not known
/// yet; and # for the rest. Mirrors the iPad app's <c>IndexKey</c>.
/// </summary>
public static class IndexKey
{
    static readonly Dictionary<int, int> SmallToLargeKana = new()
    {
        [0x3041] = 0x3042, [0x3043] = 0x3044, [0x3045] = 0x3046, [0x3047] = 0x3048, [0x3049] = 0x304A,
        [0x3063] = 0x3064, [0x3083] = 0x3084, [0x3085] = 0x3086, [0x3087] = 0x3088, [0x308E] = 0x308F,
        [0x3095] = 0x304B, [0x3096] = 0x3051, [0x3090] = 0x3044, [0x3091] = 0x3048,
    };

    public static string Of(string title)
    {
        Rune? first = null;
        foreach (var rune in title.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune)) { first = rune; break; }
        }
        if (first is not { } r) return "#";

        // Full-width / half-width to standard form, then decompose to strip accents & voicing marks.
        var str = r.ToString();
        if (r.Value is >= 0xFF00 and <= 0xFFEF) str = str.Normalize(NormalizationForm.FormKC);
        var decomposed = str.Normalize(NormalizationForm.FormD);
        var enumerator = decomposed.EnumerateRunes();
        if (!enumerator.MoveNext()) return "#";
        var value = enumerator.Current.Value;

        if (value is >= 0x61 and <= 0x7A) value -= 0x20;
        if (value is >= 0x41 and <= 0x5A) return ((char)value).ToString();

        if (value is >= 0x30A1 and <= 0x30F6) value -= 0x60; // katakana to hiragana
        if (value is >= 0x3041 and <= 0x3096)
        {
            var large = SmallToLargeKana.GetValueOrDefault(value, value);
            return new Rune(large).ToString();
        }
        if (IsKanji(r.Value)) return "漢";
        return "#";
    }

    static bool IsKanji(int v) =>
        v is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x2FA1F);
}
