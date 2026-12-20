using KomaReader.Core;
using Windows.Globalization;

namespace KomaReader.App;

/// <summary>
/// Readings of Japanese words for search, from Windows' own Japanese dictionary (the one the IME
/// uses), as the iPad uses its system tokenizer: 青い花 is あおいはな, so "aoihana" finds it.
/// </summary>
static class JapaneseReadings
{
    // The analyzer reads at most 100 characters at a time.
    const int MaxChunk = 100;

    public static void Install() => SearchKey.Reader = Read;

    static IReadOnlyList<(string Text, string? Reading)> Read(string text)
    {
        var words = new List<(string, string?)>();
        for (var start = 0; start < text.Length; start += MaxChunk)
        {
            var chunk = text.Substring(start, Math.Min(MaxChunk, text.Length - start));
            foreach (var word in JapanesePhoneticAnalyzer.GetWords(chunk))
                words.Add((word.DisplayText, word.YomiText));
        }
        return words;
    }

    /// <summary>Makes the books' search keys in the background, so the first search is quick.</summary>
    public static void Warm(IEnumerable<string> texts)
    {
        var list = texts.Where(SearchKey.HasJapanese).ToList();
        if (list.Count == 0) return;
        _ = Task.Run(() =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            foreach (var text in list)
            {
                try { SearchKey.For(text); }
                catch (Exception) { return; }
            }
            Log.Info($"Search readings for {list.Count} books made in {timer.ElapsedMilliseconds} ms");
        });
    }
}
