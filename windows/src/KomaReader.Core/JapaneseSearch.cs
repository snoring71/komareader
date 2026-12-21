using System.Collections.Concurrent;
using System.Text;

namespace KomaReader.Core;

/// <summary>
/// A searchable string prepared once, as the iPad's <c>SearchKey</c> (#106): case, width and Latin
/// accents are ignored, hiragana and katakana are the same, and Japanese text can also be found
/// by its reading in kana (あおいはな finds 青い花) or in romaji (aoihana, toukyou, tokyo).
///
/// Readings of kanji come from <see cref="Reader"/>, which the Windows app sets to the system's
/// Japanese dictionary (the one behind the IME). They are a guess, one common reading per word,
/// as on the iPad. Kana are read as written, so kana titles work without it.
/// </summary>
public sealed class SearchKey
{
    /// <summary>The text as <see cref="LibraryFilter.Fold"/> leaves it.</summary>
    public string Folded { get; }
    /// <summary>The reading in hiragana, spaces removed, as written (なは) and as spoken (なわ).</summary>
    public IReadOnlyList<string> Readings { get; }
    /// <summary>The same readings in romaji, as <see cref="FoldRomaji"/> leaves them.</summary>
    public IReadOnlyList<string> Romaji { get; }

    /// <summary>Splits text into words with their readings in hiragana (null where it has none). Set by the app.</summary>
    public static Func<string, IReadOnlyList<(string Text, string? Reading)>>? Reader
    {
        get => reader;
        set { reader = value; cache.Clear(); }
    }
    static Func<string, IReadOnlyList<(string Text, string? Reading)>>? reader;

    /// <summary>
    /// Whether <see cref="Reader"/> may be asked now. The app says no on its UI thread, so a
    /// search never waits on the dictionary: a key made without it is not kept, and the
    /// background warm-up fills in the readings.
    /// </summary>
    public static Func<bool>? CanReadNow { get; set; }

    static readonly ConcurrentDictionary<string, SearchKey> cache = new();

    /// <summary>A key for the text, made once and kept: readings cost a dictionary lookup per word.</summary>
    public static SearchKey For(string text)
    {
        if (cache.TryGetValue(text, out var key)) return key;
        key = new SearchKey(text);
        // A key made while the dictionary failed is not kept, so the next search tries again.
        if (!key.readerFailed) cache[text] = key;
        return key;
    }

    /// <summary>The last error from <see cref="Reader"/>, for the log.</summary>
    public static Exception? LastReaderError { get; private set; }

    [ThreadStatic] static bool failedNow;
    readonly bool readerFailed;

    SearchKey(string text)
    {
        failedNow = false;
        Folded = LibraryFilter.Fold(text);
        if (!HasJapanese(text))
        {
            Readings = [];
            Romaji = [];
            return;
        }
        var reading = ReadingOf(text);
        readerFailed = failedNow;
        Readings = new[] { reading.Written, reading.Spoken }.Where(r => r.Length > 0).Distinct().ToList();
        Romaji = new[] { reading.WrittenRomaji, reading.SpokenRomaji }.Select(FoldRomaji).Where(r => r.Length > 0).Distinct().ToList();
    }

    // MARK: Folding

    /// <summary>Hiragana as compared: spaces and punctuation removed, and づ/ず, ぢ/じ made one.</summary>
    public static string FoldReading(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in LibraryFilter.Fold(text).EnumerateRunes())
        {
            if (rune.Value == 0x3065) builder.Append('ず');
            else if (rune.Value == 0x3062) builder.Append('じ');
            else if (Rune.IsLetterOrDigit(rune) || rune.Value == 0x30FC) builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    /// <summary>
    /// Romaji as compared: lower case, letters and digits only, long vowels written once (tōkyō,
    /// toukyou and tookyoo are all tokyo), and the Kunrei spellings si, ti, tu, zi, di, du as
    /// Hepburn shi, chi, tsu, ji, ji, zu.
    /// </summary>
    public static string FoldRomaji(string text)
    {
        var letters = LibraryFilter.Fold(text).Where(c => c < 128 && char.IsLetterOrDigit(c)).ToList();
        var spelled = new StringBuilder();
        var i = 0;
        while (i < letters.Count)
        {
            var c = letters[i];
            char? next = i + 1 < letters.Count ? letters[i + 1] : null;
            var previous = spelled.Length > 0 ? spelled[^1] : (char?)null;
            var startsSyllable = previous is null || "aiueon".Contains(previous.Value) || previous == c;
            if (startsSyllable && next is { } n)
            {
                var replaced = (c, n) switch
                {
                    ('s', 'i') => "shi",
                    ('t', 'i') => "chi",
                    ('t', 'u') => "tsu",
                    ('z', 'i') or ('d', 'i') => "ji",
                    ('d', 'u') => "zu",
                    _ => null,
                };
                if (replaced is not null) { spelled.Append(replaced); i += 2; continue; }
            }
            spelled.Append(c);
            i++;
        }
        var result = new StringBuilder(spelled.Length);
        foreach (var c in spelled.ToString())
        {
            if (result.Length > 0 && "aiueo".Contains(c))
            {
                var last = result[^1];
                if (c == last || c == 'u' && last == 'o') continue;
            }
            result.Append(c);
        }
        return result.ToString();
    }

    // MARK: Readings

    public static bool HasJapanese(string text) => text.EnumerateRunes().Any(IsJapanese);

    static bool IsJapanese(Rune r) => r.Value is 0x3005 or (>= 0x3041 and <= 0x309F) or (>= 0x30A0 and <= 0x30FF)
        or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF66 and <= 0xFF9F);

    static bool IsKana(char c) => c is (>= '\u3041' and <= '\u309F') or (>= '\u30A0' and <= '\u30FF');

    internal readonly record struct Reading(string Written, string Spoken, string WrittenRomaji, string SpokenRomaji);

    /// <summary>The text read word by word: kana as written, kanji words by the dictionary, anything else as it is.</summary>
    internal static Reading ReadingOf(string text)
    {
        var words = Words(text);
        StringBuilder written = new(), spoken = new(), writtenRomaji = new(), spokenRomaji = new();
        foreach (var (word, yomi) in words)
        {
            var folded = LibraryFilter.Fold(word);
            string kana;
            if (!HasJapanese(folded)) kana = folded;
            else if (folded.All(IsKana)) kana = folded;
            else if (yomi is { Length: > 0 } y && LibraryFilter.Fold(y) is var fy && fy.All(c => IsKana(c) || char.IsWhiteSpace(c))) kana = fy;
            else kana = folded;
            var romaji = HasJapanese(kana) ? ToRomaji(kana) : kana;
            written.Append(kana);
            writtenRomaji.Append(romaji);
            // A particle on its own: は, を and へ are said わ, お and え.
            switch (kana)
            {
                case "は": spoken.Append('わ'); spokenRomaji.Append("wa"); break;
                case "を": spoken.Append('お'); spokenRomaji.Append('o'); break;
                case "へ": spoken.Append('え'); spokenRomaji.Append('e'); break;
                default: spoken.Append(kana); spokenRomaji.Append(romaji); break;
            }
        }
        return new Reading(FoldReading(written.ToString()), FoldReading(spoken.ToString()), writtenRomaji.ToString(), spokenRomaji.ToString());
    }

    static IReadOnlyList<(string Text, string? Reading)> Words(string text)
    {
        if (Reader is { } reader && CanReadNow?.Invoke() == false)
        {
            // Not now (the UI thread): the words without readings, made again later.
            failedNow = true;
        }
        else if (Reader is { } r)
        {
            try
            {
                var words = r(text);
                if (words.Count > 0) return words;
            }
            catch (Exception e)
            {
                // No Japanese dictionary here: kana still work.
                LastReaderError = e;
                failedNow = true;
            }
        }
        // Without a dictionary: runs of kana, and everything else, as words.
        var result = new List<(string, string?)>();
        var current = new StringBuilder();
        bool? kanaRun = null;
        foreach (var c in text)
        {
            var isKana = IsKana(c);
            if (kanaRun is { } k && k != isKana) { result.Add((current.ToString(), null)); current.Clear(); }
            kanaRun = isKana;
            current.Append(c);
        }
        if (current.Length > 0) result.Add((current.ToString(), null));
        return result;
    }

    // MARK: Kana to romaji (Hepburn)

    static readonly Dictionary<string, string> Syllables = BuildSyllables();

    static Dictionary<string, string> BuildSyllables()
    {
        var map = new Dictionary<string, string>();
        void Row(string kana, params string[] latin)
        {
            for (var i = 0; i < kana.Length && i < latin.Length; i++)
                if (latin[i].Length > 0) map[kana[i].ToString()] = latin[i];
        }
        Row("あいうえお", "a", "i", "u", "e", "o");
        Row("ぁぃぅぇぉ", "a", "i", "u", "e", "o");
        Row("かきくけこ", "ka", "ki", "ku", "ke", "ko");
        Row("がぎぐげご", "ga", "gi", "gu", "ge", "go");
        Row("さしすせそ", "sa", "shi", "su", "se", "so");
        Row("ざじずぜぞ", "za", "ji", "zu", "ze", "zo");
        Row("たちつてと", "ta", "chi", "tsu", "te", "to");
        Row("だぢづでど", "da", "ji", "zu", "de", "do");
        Row("なにぬねの", "na", "ni", "nu", "ne", "no");
        Row("はひふへほ", "ha", "hi", "fu", "he", "ho");
        Row("ばびぶべぼ", "ba", "bi", "bu", "be", "bo");
        Row("ぱぴぷぺぽ", "pa", "pi", "pu", "pe", "po");
        Row("まみむめも", "ma", "mi", "mu", "me", "mo");
        Row("やゆよ", "ya", "yu", "yo");
        Row("ゃゅょ", "ya", "yu", "yo");
        Row("らりるれろ", "ra", "ri", "ru", "re", "ro");
        Row("わゐゑを", "wa", "i", "e", "o");
        Row("ゎ", "wa");
        Row("ん", "n");
        Row("ゔ", "vu");
        // Two kana read as one syllable: きゃ, しゅ, ちょ…
        var ys = new[] { ("ゃ", "a"), ("ゅ", "u"), ("ょ", "o") };
        foreach (var (stem, onset) in new[]
        {
            ("き", "ky"), ("ぎ", "gy"), ("し", "sh"), ("じ", "j"), ("ち", "ch"), ("ぢ", "j"), ("に", "ny"),
            ("ひ", "hy"), ("び", "by"), ("ぴ", "py"), ("み", "my"), ("り", "ry"),
        })
            foreach (var (small, vowel) in ys) map[stem + small] = onset + vowel;
        // Small vowels after a kana, as in katakana loan words: ファ, ティ, ウィ, ヴァ, ジェ…
        foreach (var (pair, latin) in new[]
        {
            ("ふぁ", "fa"), ("ふぃ", "fi"), ("ふぇ", "fe"), ("ふぉ", "fo"), ("てぃ", "ti"), ("でぃ", "di"), ("とぅ", "tu"), ("どぅ", "du"),
            ("うぃ", "wi"), ("うぇ", "we"), ("うぉ", "wo"), ("ゔぁ", "va"), ("ゔぃ", "vi"), ("ゔぇ", "ve"), ("ゔぉ", "vo"),
            ("しぇ", "she"), ("じぇ", "je"), ("ちぇ", "che"), ("つぁ", "tsa"), ("つぇ", "tse"), ("つぉ", "tso"),
        })
            map[pair] = latin;
        return map;
    }

    /// <summary>Hiragana (or katakana) in Hepburn romaji: とうきょう is toukyou, らーめん is raamen, がっこう is gakkou.</summary>
    public static string ToRomaji(string kana)
    {
        var text = LibraryFilter.Fold(kana);
        var result = new StringBuilder(text.Length * 2);
        var doubleNext = false;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is 'っ' or 'ッ') { doubleNext = true; i++; continue; }
            if (c == 'ー')
            {
                // A long vowel: the vowel before it again.
                var last = result.Length > 0 ? result[^1] : '\0';
                if ("aiueo".Contains(last)) result.Append(last);
                i++;
                continue;
            }
            string? latin = null;
            var used = 1;
            if (i + 1 < text.Length && Syllables.TryGetValue(text.Substring(i, 2), out var pair)) { latin = pair; used = 2; }
            else if (Syllables.TryGetValue(c.ToString(), out var single)) latin = single;
            if (latin is null)
            {
                if (doubleNext) doubleNext = false;
                result.Append(c);
                i++;
                continue;
            }
            if (doubleNext)
            {
                result.Append(latin.StartsWith("ch", StringComparison.Ordinal) ? 't' : latin[0]);
                doubleNext = false;
            }
            result.Append(latin);
            i += used;
        }
        return result.ToString();
    }
}

/// <summary>One search word, prepared once per search, as the iPad's <c>SearchQuery</c>.</summary>
public sealed class SearchQuery
{
    public string Folded { get; }
    readonly string? reading;
    readonly string? romaji;

    public SearchQuery(string text)
    {
        text = text.Trim();
        Folded = LibraryFilter.Fold(text);
        if (SearchKey.HasJapanese(text))
        {
            var r = SearchKey.ReadingOf(text).Written;
            reading = r.Length == 0 ? null : r;
        }
        else if (Folded.Any(char.IsLetter))
        {
            var r = SearchKey.FoldRomaji(text);
            romaji = r.Length == 0 ? null : r;
        }
    }

    public bool IsEmpty => Folded.Length == 0;

    public bool Matches(SearchKey key) =>
        key.Folded.Contains(Folded, StringComparison.Ordinal)
        || reading is not null && key.Readings.Any(r => r.Contains(reading, StringComparison.Ordinal))
        || romaji is not null && key.Romaji.Any(r => r.Contains(romaji, StringComparison.Ordinal));

    /// <summary>Whether every word of the search finds something in the text.</summary>
    public static Func<string, bool> AllWords(string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new SearchQuery(w)).Where(q => !q.IsEmpty).ToList();
        if (words.Count == 0) return _ => true;
        return text =>
        {
            var key = SearchKey.For(text);
            return words.All(w => w.Matches(key));
        };
    }
}
