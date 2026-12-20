using System.Globalization;
using System.Text.Json;

namespace KomaReader.Core;

/// <summary>Helpers for an online match's values.</summary>
public static class OnlineValuesExtensions
{
    public static OnlineValues Copy(this OnlineValues values) =>
        JsonSerializer.Deserialize<OnlineValues>(JsonSerializer.SerializeToUtf8Bytes(values, SyncJson.ValueOptions), SyncJson.ValueOptions) ?? new();

    public static bool IsEmpty(this OnlineValues values) =>
        JsonSerializer.Serialize(values, SyncJson.ValueOptions) == "{}";

    static string? Text(string? a, string? b) => !string.IsNullOrWhiteSpace(a) ? a.Trim() : !string.IsNullOrWhiteSpace(b) ? b.Trim() : null;
    static List<string>? List(List<string>? a, List<string>? b) => a is { Count: > 0 } ? a : b is { Count: > 0 } ? b : null;

    /// <summary>This data's values where it has them, <paramref name="b"/>'s elsewhere (the iPad's <c>overlaid(on:)</c>).</summary>
    public static OnlineValues Overlaid(this OnlineValues a, OnlineValues b)
    {
        var r = new OnlineValues
        {
            Title = Text(a.Title, b.Title), Series = Text(a.Series, b.Series), Number = Text(a.Number, b.Number),
            Volume = Text(a.Volume, b.Volume), Count = a.Count ?? b.Count, Summary = Text(a.Summary, b.Summary),
            Year = a.Year ?? b.Year,
            Writers = List(a.Writers, b.Writers), Pencillers = List(a.Pencillers, b.Pencillers), Inkers = List(a.Inkers, b.Inkers),
            Colorists = List(a.Colorists, b.Colorists), Letterers = List(a.Letterers, b.Letterers),
            CoverArtists = List(a.CoverArtists, b.CoverArtists), Editors = List(a.Editors, b.Editors),
            Translators = List(a.Translators, b.Translators),
            Publisher = Text(a.Publisher, b.Publisher), Imprint = Text(a.Imprint, b.Imprint),
            Genres = List(a.Genres, b.Genres), Tags = List(a.Tags, b.Tags), Language = Text(a.Language, b.Language),
            AgeRating = Text(a.AgeRating, b.AgeRating), Isbn = Text(a.Isbn, b.Isbn), Web = Text(a.Web, b.Web),
            RightToLeft = a.RightToLeft ?? b.RightToLeft,
        };
        // A date is taken whole, so a month from one place never sits with a year from another.
        if (a.Year is null && b.Year is not null) { r.Month = b.Month; r.Day = b.Day; }
        else { r.Month = a.Month; r.Day = a.Day; }
        // Sort readings (iPad's seriesReading and friends) ride along in Extra.
        if (a.Extra is not null || b.Extra is not null)
        {
            r.Extra = new Dictionary<string, JsonElement>(b.Extra ?? []);
            foreach (var (k, v) in a.Extra ?? []) r.Extra[k] = v;
        }
        return r;
    }

    /// <summary>All the creators' names, each once.</summary>
    public static List<string> CreatorNames(this OnlineValues v) =>
        Lookup.Unique(new[] { v.Writers, v.Pencillers, v.Inkers, v.Colorists, v.Letterers, v.CoverArtists, v.Editors, v.Translators }
            .Where(l => l is not null).SelectMany(l => l!));
}

/// <summary>
/// Turns a confirmed match into each book's data (#174), as the iPad's <c>LookupMatcher</c>: a
/// series match fills the fields a whole series shares on every volume, and volumes found by a
/// volume source are paired with the books by their numbers.
/// </summary>
public static class LookupMatcher
{
    public sealed record BookRef(string Id, string? Number);

    public sealed record Match(LookupSource Source, string SourceId, string? Url, OnlineValues Values)
    {
        public Online Online(DateTimeOffset date) => new() { Source = Source.Id, Id = SourceId, Url = Url, Values = Values, UpdatedAt = date };
    }

    static readonly string[] VolumeOnlyReadings = ["titleReading"];

    /// <summary>The part of a series result every volume shares: no title, number, date or ISBN.</summary>
    public static OnlineValues SeriesValues(OnlineValues values)
    {
        var shared = values.Copy();
        shared.Title = null;
        shared.Number = null;
        shared.Volume = null;
        shared.Year = null;
        shared.Month = null;
        shared.Day = null;
        shared.Isbn = null;
        if (shared.Extra is not null)
            foreach (var key in VolumeOnlyReadings) shared.Extra.Remove(key);
        return shared;
    }

    static string? Normalized(string number)
    {
        if (LookupText.VolumeNumber(number) is not { } found) return null;
        if (double.TryParse(found, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value == Math.Round(value))
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        return found;
    }

    /// <summary>Volumes paired with books by number ("07" and "7" are the same). A book with no number is volume 1 when the series has one book.</summary>
    public static Dictionary<string, LookupResult> Pair(IReadOnlyList<BookRef> books, IEnumerable<LookupResult> volumes)
    {
        var byNumber = new Dictionary<string, LookupResult>();
        foreach (var volume in volumes)
            if (volume.Number is { } n && Normalized(n) is { } key) byNumber.TryAdd(key, volume);
        var result = new Dictionary<string, LookupResult>();
        foreach (var book in books)
        {
            var number = (book.Number is { } n ? Normalized(n) : null) ?? (books.Count == 1 ? "1" : null);
            if (number is not null && byNumber.TryGetValue(number, out var volume)) result[book.Id] = volume;
        }
        return result;
    }

    /// <summary>Each book's data from a series match and the volumes paired with the books.</summary>
    public static Dictionary<string, Match> Matches(IReadOnlyList<BookRef> books, LookupResult? series, IReadOnlyList<LookupResult> volumes, string? seriesName)
    {
        var paired = Pair(books, volumes);
        var shared = series is null ? null : SeriesValues(series.Values);
        var result = new Dictionary<string, Match>();
        foreach (var book in books)
        {
            paired.TryGetValue(book.Id, out var volume);
            if (series is null && volume is null) continue;
            var values = Combine(shared, volume?.Values);
            if (series is null && seriesName is not null) values.Series = seriesName;
            if (series is not null) result[book.Id] = new Match(series.Source, series.SourceId, series.Url, values);
            else if (volume is not null) result[book.Id] = new Match(volume.Source, volume.SourceId, volume.Url, values);
        }
        return result;
    }

    /// <summary>A series' shared data on top of a volume's own, except that the volume's publisher (the imprint that printed it) wins.</summary>
    public static OnlineValues Combine(OnlineValues? series, OnlineValues? volume)
    {
        if (series is null) return volume?.Copy() ?? new OnlineValues();
        if (volume is null) return series.Copy();
        var combined = series.Overlaid(volume);
        combined.Publisher = volume.Publisher ?? series.Publisher;
        // The series' link, so every volume points at one page.
        combined.Web = series.Web ?? volume.Web;
        return combined;
    }

    /// <summary>Japanese names for a series match from AniList, when the match has none.</summary>
    public static OnlineValues WithNames(LookupResult aniList, OnlineValues values)
    {
        var result = values.Copy();
        if (aniList.Values.Writers is { Count: > 0 } w) result.Writers = w;
        if (aniList.Values.Pencillers is { Count: > 0 } p) result.Pencillers = p;
        return result;
    }

    /// <summary>AniList's genres for a match that has none.</summary>
    public static OnlineValues WithGenres(LookupResult aniList, OnlineValues values)
    {
        var result = values.Copy();
        if ((result.Genres is null || result.Genres.Count == 0) && aniList.Values.Genres is { Count: > 0 } g) result.Genres = g;
        return result;
    }

    /// <summary>The best of a search's results for a title, by how close its titles are. A stable sort: a source's own order breaks ties.</summary>
    public static List<LookupResult> Rank(IEnumerable<LookupResult> results, string text)
    {
        double Score(LookupResult r) => new[] { r.Title }.Concat(r.OtherTitles).Select(t => LookupText.Similarity(t, text)).DefaultIfEmpty(0).Max();
        return results.Select((r, i) => (r, i, s: Score(r))).OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.r).ToList();
    }

    /// <summary>
    /// New volumes of series that are already matched (#174): a book that was never matched gets
    /// the series' match when the other books of its series (as its file name names it) all share
    /// one match. Only what a whole series shares is copied. A book whose match was removed is left alone.
    /// </summary>
    public static Dictionary<string, Online> InheritedMatches(IEnumerable<(string Id, string Title, string Folder, Online? Online)> books, FileNameRules rules, DateTimeOffset date)
    {
        var groups = new Dictionary<string, List<(string Id, string Title, string Folder, Online? Online)>>();
        foreach (var book in books)
        {
            var key = LookupText.Key(FileNameReader.Read(book.Title, book.Folder, rules).Series ?? book.Title);
            if (key.Length == 0) continue;
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(book);
        }
        var result = new Dictionary<string, Online>();
        foreach (var group in groups.Values)
        {
            var fresh = group.Where(b => b.Online is null).ToList();
            var matched = group.Where(b => b.Online is { IsMatched: true }).Select(b => b.Online!).ToList();
            if (fresh.Count == 0 || matched.Count == 0) continue;
            // Books matched to different series, or a series with removed matches: leave it.
            if (matched.Select(o => $"{o.Source}|{o.Id}").Distinct().Count() != 1 || matched.Count != group.Count - fresh.Count) continue;
            var latest = matched.MaxBy(o => o.UpdatedAt)!;
            var shared = SeriesValues(latest.Values ?? new OnlineValues());
            if (shared.IsEmpty()) continue;
            foreach (var book in fresh)
                result[book.Id] = new Online { Source = latest.Source, Id = latest.Id, Url = latest.Url, Values = shared.Copy(), UpdatedAt = date };
        }
        return result;
    }
}
