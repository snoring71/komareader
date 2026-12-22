using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace KomaReader.Core;

/// <summary>
/// The order used for pages inside a book and for titles in the library, the same as the iPad
/// app's <c>NaturalSortKey</c> (docs/SCHEMA.md): a synced page number must mean the same page
/// on every device.
///
/// - Runs of ASCII digits compare as numbers, so "Page 2" comes before "Page 10".
/// - Punctuation and spaces come before digits, and digits before letters.
/// - Case, full-width forms and accents are ignored, and katakana sorts with hiragana.
/// - Names that are the same apart from those fall back to their exact text, compared by
///   Unicode scalar, so the order never depends on the order the names arrived in.
/// </summary>
public sealed class NaturalSortKey : IComparable<NaturalSortKey>
{
    enum Kind { Symbol = 0, Number = 1, Letter = 2 }

    readonly record struct Part(Kind Kind, int Scalar, string? Digits)
    {
        public int CompareTo(Part other)
        {
            if (Kind != other.Kind) return Kind.CompareTo(other.Kind);
            if (Kind == Kind.Number)
            {
                return Digits!.Length != other.Digits!.Length
                    ? Digits.Length.CompareTo(other.Digits.Length)
                    : string.CompareOrdinal(Digits, other.Digits);
            }
            return Scalar.CompareTo(other.Scalar);
        }
    }

    readonly Part[] parts;

    public string Original { get; }

    public NaturalSortKey(string text)
    {
        Original = text;
        var list = new List<Part>();
        var digits = new StringBuilder();
        void Flush()
        {
            if (digits.Length == 0) return;
            var trimmed = digits.ToString().TrimStart('0');
            list.Add(new Part(Kind.Number, 0, trimmed.Length == 0 ? "0" : trimmed));
            digits.Clear();
        }
        foreach (var rune in Fold(text).EnumerateRunes())
        {
            var value = rune.Value;
            if (value is >= 0x30 and <= 0x39)
            {
                digits.Append((char)value);
                continue;
            }
            Flush();
            if (IsLetterLike(rune))
            {
                // Katakana to hiragana, the same way upper case is folded to lower case.
                var isKatakana = value is >= 0x30A1 and <= 0x30F6;
                list.Add(new Part(Kind.Letter, isKatakana ? value - 0x60 : value, null));
            }
            else
            {
                list.Add(new Part(Kind.Symbol, value, null));
            }
        }
        Flush();
        parts = list.ToArray();
    }

    /// <summary>
    /// Case, width and diacritic folding as Foundation does it: full-width and half-width forms
    /// become their usual forms, accents and other combining marks are dropped, and letters
    /// become lower case. Foundation keeps the kana voicing marks, so "が" stays apart from "か"
    /// (checked by docs/fixtures/natural-sort.json in both apps).
    /// </summary>
    public static string Fold(string text)
    {
        var widened = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            // Half-width and full-width forms, and the ideographic space.
            if (rune.Value is >= 0xFF00 and <= 0xFFEF or 0x3000)
                widened.Append(rune.ToString().Normalize(NormalizationForm.FormKC));
            else
                widened.Append(rune.ToString());
        }
        var decomposed = widened.ToString().Normalize(NormalizationForm.FormD);
        var stripped = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark && rune.Value is not (0x3099 or 0x309A)) continue;
            stripped.Append(Rune.ToLowerInvariant(rune).ToString());
        }
        return stripped.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Swift's <c>isAlphabetic || numericType != nil</c>, as near as .NET allows.</summary>
    static bool IsLetterLike(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber
            or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.OtherNumber
            or UnicodeCategory.SpacingCombiningMark => true,
        _ => false,
    };

    public int CompareTo(NaturalSortKey? other)
    {
        if (other is null) return 1;
        var count = Math.Min(parts.Length, other.parts.Length);
        for (var i = 0; i < count; i++)
        {
            if (parts[i] == other.parts[i]) continue;
            return parts[i].CompareTo(other.parts[i]);
        }
        if (parts.Length != other.parts.Length) return parts.Length.CompareTo(other.parts.Length);
        return CompareScalars(Original, other.Original);
    }

    /// <summary>Compares two strings by Unicode scalar values (not UTF-16 code units).</summary>
    internal static int CompareScalars(string a, string b)
    {
        var x = a.EnumerateRunes().GetEnumerator();
        var y = b.EnumerateRunes().GetEnumerator();
        while (true)
        {
            var hasX = x.MoveNext();
            var hasY = y.MoveNext();
            if (!hasX || !hasY) return hasX.CompareTo(hasY);
            var c = x.Current.Value.CompareTo(y.Current.Value);
            if (c != 0) return c;
        }
    }

    public static IComparer<string> Comparer { get; } = Comparer<string>.Create(
        (a, b) => For(a).CompareTo(For(b)));

    static readonly ConcurrentDictionary<string, NaturalSortKey> kept = new();
    /// <summary>Far more names than a library has; past it the kept keys are dropped and made again.</summary>
    const int KeptLimit = 50_000;

    /// <summary>
    /// The name's key, made once and kept. A sort compares each name many times, and making two
    /// keys per comparison was nearly all of the time a big library took to sort.
    /// </summary>
    public static NaturalSortKey For(string text)
    {
        if (kept.TryGetValue(text, out var key)) return key;
        if (kept.Count >= KeptLimit) kept.Clear();
        return kept[text] = new NaturalSortKey(text);
    }
}

public static class NaturalSort
{
    /// <summary>Sorts by a name in natural order, working out each element's key once.</summary>
    public static List<T> NaturallySorted<T>(this IEnumerable<T> items, Func<T, string> name) =>
        items.Select(item => (Key: new NaturalSortKey(name(item)), Item: item))
            .OrderBy(p => p.Key)
            .Select(p => p.Item)
            .ToList();

    public static List<string> NaturallySorted(this IEnumerable<string> names) => names.NaturallySorted(n => n);
}

public static class PageOrder
{
    /// <summary>
    /// Entry paths of an archive in reading order: folder by folder, each in natural order.
    /// Paths are compared one folder name at a time, so "a/2.jpg" comes before "a b/1.jpg".
    /// </summary>
    public static List<string> Sorted(IEnumerable<string> paths)
    {
        var keyed = paths.Select(path => (Keys: path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => new NaturalSortKey(p)).ToArray(), Path: path)).ToList();
        keyed.Sort((a, b) =>
        {
            var count = Math.Min(a.Keys.Length, b.Keys.Length);
            for (var i = 0; i < count; i++)
            {
                if (a.Keys[i].Original == b.Keys[i].Original) continue;
                var c = a.Keys[i].CompareTo(b.Keys[i]);
                if (c != 0) return c;
            }
            if (a.Keys.Length != b.Keys.Length) return a.Keys.Length.CompareTo(b.Keys.Length);
            return string.CompareOrdinal(a.Path, b.Path);
        });
        return keyed.Select(k => k.Path).ToList();
    }
}
