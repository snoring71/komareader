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

    /// <summary>Whether the dictionary answers off the UI thread, so keys can be made in the background.</summary>
    static bool worksInBackground;

    public static void Install()
    {
        SearchKey.Reader = Read;
        Log.Info($"Japanese readings on the UI thread: {Check()}");
    }

    /// <summary>How the dictionary reads a test word, for the log.</summary>
    static string Check()
    {
        try
        {
            var words = JapanesePhoneticAnalyzer.GetWords("惑星の旅");
            return string.Join(" ", words.Select(w => $"{w.DisplayText}={w.YomiText}"));
        }
        catch (Exception e)
        {
            return $"failed: {e.GetType().Name} {e.Message}";
        }
    }

    static IReadOnlyList<(string Text, string? Reading)> Read(string text)
    {
        var words = new List<(string, string?)>();
        foreach (var chunk in Chunks(text))
        {
            if (!SearchKey.HasJapanese(chunk))
            {
                words.Add((chunk, null));
                continue;
            }
            foreach (var word in JapanesePhoneticAnalyzer.GetWords(chunk))
                words.Add((word.DisplayText, word.YomiText));
        }
        return words;
    }

    /// <summary>The text in pieces of at most 100 characters, broken at spaces where it can be, each with its space.</summary>
    static IEnumerable<string> Chunks(string text)
    {
        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(MaxChunk, text.Length - start);
            if (start + length < text.Length)
            {
                var space = text.LastIndexOf(' ', start + length - 1, length);
                if (space > start) length = space - start + 1;
                else if (char.IsHighSurrogate(text[start + length - 1])) length--;
            }
            yield return text.Substring(start, length);
            start += length;
        }
    }

    /// <summary>Makes the books' search keys in the background, so the first search is quick.</summary>
    public static void Warm(IEnumerable<string> texts)
    {
        var list = texts.Where(SearchKey.HasJapanese).ToList();
        if (list.Count == 0) return;
        _ = Task.Run(() =>
        {
            if (!worksInBackground)
            {
                var check = Check();
                Log.Info($"Japanese readings in the background: {check}");
                // If the dictionary only answers on the UI thread, keys are made there when searching.
                if (check.StartsWith("failed", StringComparison.Ordinal)) return;
                worksInBackground = true;
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var read = 0;
            foreach (var text in list)
            {
                if (SearchKey.For(text).Readings.Count > 0) read++;
            }
            Log.Info($"Search readings for {list.Count} books made in {timer.ElapsedMilliseconds} ms; {read} have readings"
                + (SearchKey.LastReaderError is { } e ? $"; last error: {e.GetType().Name} {e.Message}" : ""));
        });
    }
}
