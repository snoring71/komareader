using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KomaReader.Core;

/// <summary>
/// An online source of book data, the same as the iPad's <c>LookupSource</c> (#173). Each can be
/// turned on or off and put in order in Settings › Online Lookup.
/// </summary>
public sealed record LookupSource(string Id, string Name, bool IsSeries, string About, string Credit, string Website)
{
    public static readonly LookupSource MangaBaka = new("mangabaka", "MangaBaka", true,
        "Manga series, with titles in Japanese, romaji and English.",
        "Data from MangaBaka (mangabaka.org) and the sources it credits, for personal, non-commercial use.", "https://mangabaka.org");
    public static readonly LookupSource AniList = new("anilist", "AniList", true,
        "Manga series, with Japanese titles and creator names.", "Data from AniList (anilist.co).", "https://anilist.co");
    public static readonly LookupSource MangaUpdates = new("mangaupdates", "MangaUpdates", true,
        "Manga series, with original publishers and genres.", "Data from MangaUpdates (mangaupdates.com).", "https://www.mangaupdates.com");
    public static readonly LookupSource GoogleBooks = new("googlebooks", "Google Books", false,
        "Single volumes in any language, found by title or ISBN.", "Data from Google Books.", "https://books.google.com");

    public static readonly LookupSource[] All = [MangaBaka, AniList, MangaUpdates, GoogleBooks];

    public static LookupSource? From(string? id) => All.FirstOrDefault(s => s.Id == id);
}

/// <summary>How titles and names are written when a source has them in several forms: "japanese", "romaji" or "english".</summary>
public static class NameStyle
{
    public const string Japanese = "japanese", Romaji = "romaji", English = "english";
    public static readonly (string Id, string Title)[] All = [(Japanese, "Japanese (日本語)"), (Romaji, "Romaji"), (English, "English")];
}

/// <summary>
/// The lookup preferences, kept on the device like the iPad's (UserDefaults "onlineLookup"),
/// in the same JSON shape.
/// </summary>
public sealed class LookupSettings
{
    public List<(LookupSource Source, bool IsOn)> Sources { get; }
    public string NameStyle { get; set; }
    public bool WriteComicInfo { get; set; }
    public bool MatchNewVolumes { get; set; }

    public LookupSettings(IEnumerable<(LookupSource, bool)> sources, string nameStyle, bool writeComicInfo = false, bool matchNewVolumes = true)
    {
        // Every source exactly once, so sources added later show up (switched off).
        var seen = new HashSet<string>();
        Sources = sources.Where(s => seen.Add(s.Item1.Id)).ToList();
        foreach (var source in LookupSource.All)
            if (!seen.Contains(source.Id)) Sources.Add((source, false));
        NameStyle = Core.NameStyle.All.Any(s => s.Id == nameStyle) ? nameStyle : Core.NameStyle.Japanese;
        WriteComicInfo = writeComicInfo;
        MatchNewVolumes = matchNewVolumes;
    }

    public static LookupSettings Standard => new(
        [(LookupSource.MangaBaka, true), (LookupSource.AniList, true), (LookupSource.MangaUpdates, true), (LookupSource.GoogleBooks, false)],
        Core.NameStyle.Japanese);

    public List<LookupSource> Enabled => Sources.Where(s => s.IsOn).Select(s => s.Source).ToList();

    public static LookupSettings From(string? json)
    {
        if (string.IsNullOrEmpty(json)) return Standard;
        var root = LookupJson.Parse(json);
        if (root.IsNull) return Standard;
        var entries = root["sources"].Array
            .Select(e => (Source: LookupSource.From(e["source"].String), On: e["isOn"].Bool ?? false))
            .Where(e => e.Source is not null)
            .Select(e => (e.Source!, e.On));
        return new LookupSettings(entries, root["nameStyle"].String ?? Core.NameStyle.Japanese,
            root["writeComicInfo"].Bool ?? false, root["matchNewVolumes"].Bool ?? true);
    }

    public string ToJson()
    {
        var sources = new JsonArray(Sources.Select(s => (JsonNode?)new JsonObject { ["source"] = s.Source.Id, ["isOn"] = s.IsOn }).ToArray());
        return new JsonObject
        {
            ["sources"] = sources,
            ["nameStyle"] = NameStyle,
            ["writeComicInfo"] = WriteComicInfo,
            ["matchNewVolumes"] = MatchNewVolumes,
        }.ToJsonString();
    }
}

/// <summary>What to look for.</summary>
public sealed record LookupQuery(string Text, string? Number = null, string? Isbn = null, string? Author = null);

/// <summary>One series or volume a source found.</summary>
public sealed class LookupResult
{
    public required LookupSource Source { get; init; }
    public required string SourceId { get; set; }
    public string? Url { get; init; }
    public bool IsSeries => Source.IsSeries;
    /// <summary>The title in the chosen style.</summary>
    public required string Title { get; init; }
    /// <summary>The other titles it is known by.</summary>
    public List<string> OtherTitles { get; init; } = [];
    public string? CoverUrl { get; init; }
    /// <summary>The data it gives, in the chosen style.</summary>
    public OnlineValues Values { get; set; } = new();
    /// <summary>Ids at other sources (AniList for Japanese names).</summary>
    public Dictionary<string, string> Links { get; init; } = [];

    public string Key => Source.Id + ":" + SourceId;
    public string? Number => Values.Number;

    /// <summary>One line under the title: authors, year, publisher, volumes.</summary>
    public string Detail
    {
        get
        {
            var parts = new List<string>();
            var people = Values.Writers is { Count: > 0 } w ? w : Values.Pencillers ?? [];
            if (people.Count > 0) parts.Add(string.Join(", ", people.Take(3)));
            if (Values.Year is { } year) parts.Add(year.ToString(CultureInfo.InvariantCulture));
            if (Values.Publisher is { } publisher) parts.Add(publisher);
            if (IsSeries && Values.Count is { } count) parts.Add($"{count} vol.");
            if (!IsSeries && Values.Number is { } number) parts.Add($"Vol. {number}");
            return string.Join(" · ", parts);
        }
    }

    public LookupResult With(OnlineValues values) => new()
    {
        Source = Source, SourceId = SourceId, Url = Url, Title = Title, OtherTitles = OtherTitles,
        CoverUrl = CoverUrl, Values = values, Links = Links,
    };
}

public sealed class LookupException(string message) : Exception(message);

/// <summary>
/// The network side of online lookups, as on the iPad: one request at a time per service, spaced
/// so the app stays well inside each service's limits, with one retry when a service says to wait.
/// </summary>
public sealed class LookupHttp
{
    public static readonly LookupHttp Shared = new();

    readonly HttpClient client;
    readonly Dictionary<string, DateTimeOffset> lastRequest = [];
    readonly SemaphoreSlim gate = new(1, 1);

    public LookupHttp(HttpMessageHandler? handler = null)
    {
        client = handler is null ? new HttpClient() : new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ComicReader/1.0 (Windows; komareader)");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ja");
        client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("en", 0.8));
    }

    /// <summary>The least time between two requests to one host. MangaBaka allows 30 searches a minute; AniList 90 (30 while degraded).</summary>
    static double Spacing(string host) => host switch
    {
        "api.mangabaka.org" => 2.1,
        "graphql.anilist.co" => 2.1,
        "api.mangaupdates.com" => 1.0,
        _ => 0.5,
    };

    async Task<TimeSpan> Claim(string host, double extra = 0)
    {
        await gate.WaitAsync();
        try
        {
            var last = lastRequest.GetValueOrDefault(host, DateTimeOffset.MinValue);
            var at = last == DateTimeOffset.MinValue ? DateTimeOffset.UtcNow : last.AddSeconds(Spacing(host) + extra);
            var wait = at - DateTimeOffset.UtcNow;
            // Claim the slot before waiting, so requests queued behind this one wait their turn.
            lastRequest[host] = DateTimeOffset.UtcNow + (wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
            return wait;
        }
        finally { gate.Release(); }
    }

    public async Task<string> Text(Func<HttpRequestMessage> request, string source, CancellationToken cancel)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var message = request();
            var host = message.RequestUri?.Host ?? "";
            var wait = await Claim(host);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancel);
            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(message, cancel);
            }
            catch (HttpRequestException)
            {
                throw new LookupException($"Could not reach {source}. Check the internet connection.");
            }
            catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new LookupException($"{source} took too long to answer.");
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var retryAfter = response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 10;
                    if (attempt > 0 || retryAfter > 30) throw new LookupException($"{source} asked the app to slow down. Try again in a minute.");
                    await gate.WaitAsync(cancel);
                    lastRequest[host] = DateTimeOffset.UtcNow.AddSeconds(retryAfter);
                    gate.Release();
                    continue;
                }
                // A search with no hits is an empty answer, not a failure.
                if (response.StatusCode == HttpStatusCode.NotFound) return "";
                if (!response.IsSuccessStatusCode) throw new LookupException($"{source} sent an answer the app could not read.");
                return await response.Content.ReadAsStringAsync(cancel);
            }
        }
        throw new LookupException($"{source} asked the app to slow down. Try again in a minute.");
    }

    public async Task<LookupJson> Json(Func<HttpRequestMessage> request, string source, CancellationToken cancel)
    {
        var text = await Text(request, source, cancel);
        if (text.Length == 0) return new LookupJson(null);
        var json = LookupJson.Parse(text);
        if (json.IsNull) throw new LookupException($"{source} sent an answer the app could not read.");
        return json;
    }

    public Task<LookupJson> Get(string url, string source, CancellationToken cancel) =>
        Json(() => new HttpRequestMessage(HttpMethod.Get, url), source, cancel);

    public Task<LookupJson> Post(string url, JsonObject body, string source, CancellationToken cancel) =>
        Json(() =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return message;
        }, source, cancel);

    /// <summary>A cover image's bytes, or null.</summary>
    public async Task<byte[]?> Bytes(string url, CancellationToken cancel)
    {
        try { return await client.GetByteArrayAsync(url, cancel); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
    }
}

/// <summary>One source's search and fetch.</summary>
public interface ILookupProvider
{
    LookupSource Source { get; }
    /// <summary>Series or volumes matching the query, best first.</summary>
    Task<List<LookupResult>> Search(LookupQuery query, string style, CancellationToken cancel);
    /// <summary>The result with everything the source has on it (search results can be shorter).</summary>
    Task<LookupResult> Details(LookupResult result, string style, CancellationToken cancel) => Task.FromResult(result);
}

/// <summary>Every volume of a series, for volume sources (#174).</summary>
public interface IVolumeLookupProvider : ILookupProvider
{
    Task<List<LookupResult>> Volumes(string series, string? author, string style, CancellationToken cancel);
}

public static class Lookup
{
    public static ILookupProvider Provider(LookupSource source, LookupHttp? http = null)
    {
        http ??= LookupHttp.Shared;
        return source.Id switch
        {
            "mangabaka" => new MangaBakaSource(http),
            "anilist" => new AniListSource(http),
            "mangaupdates" => new MangaUpdatesSource(http),
            _ => new GoogleBooksSource(http),
        };
    }

    internal static List<string>? NonEmpty(List<string> list) => list.Count == 0 ? null : list;

    internal static List<string> Unique(IEnumerable<string> items)
    {
        var list = new List<string>();
        foreach (var item in items) if (!list.Contains(item)) list.Add(item);
        return list;
    }
}

/// <summary>Text clean-up shared by the lookup sources (#173), as on the iPad.</summary>
public static partial class LookupText
{
    /// <summary>True when the text has kana or kanji in it.</summary>
    public static bool HasJapanese(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            if (v is >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x3400 and <= 0x4DBF
                or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFF9F) return true;
        }
        return false;
    }

    static readonly (string, string)[] Entities =
    [
        ("&amp;", "&"), ("&lt;", "<"), ("&gt;", ">"), ("&quot;", "\""), ("&#039;", "'"), ("&#39;", "'"), ("&apos;", "'"),
        ("&nbsp;", " "), ("&mdash;", "—"), ("&ndash;", "–"), ("&hellip;", "…"),
    ];

    /// <summary>Text without HTML tags, BBCode and runs of blank lines; <c>&lt;br&gt;</c> becomes a line break.</summary>
    public static string? Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</p>", "\n\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = Regex.Replace(text, @"\[/?[a-zA-Z]+(=[^\]]*)?\]", "");
        // Markdown spoilers and emphasis AniList uses.
        text = Regex.Replace(text, "~!|!~|__", "");
        foreach (var (entity, value) in Entities) text = text.Replace(entity, value);
        text = text.Replace("\r", "");
        text = Regex.Replace(text, "\n[ \t]+", "\n");
        text = Regex.Replace(text, "\n{3,}", "\n\n");
        text = text.Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>The first volume number in a text such as "7", "第7巻", "７", "Vol. 07" or "上", without leading zeros.</summary>
    public static string? VolumeNumber(string? text)
    {
        if (text is null) return null;
        var ascii = Halfwidth(text);
        switch (ascii.Trim())
        {
            case "上": return "1";
            case "中": return "2";
            case "下": return "2";
        }
        var match = Regex.Match(ascii, @"[0-9]+(\.[0-9]+)?");
        if (!match.Success) return KanjiNumber(ascii)?.ToString(CultureInfo.InvariantCulture);
        return TrimNumber(match.Value);
    }

    static string TrimNumber(string number)
    {
        var i = 0;
        while (number.Length - i > 1 && number[i] == '0' && char.IsDigit(number[i + 1])) i++;
        return number[i..];
    }

    /// <summary>一 to 九十九, as found in 第三巻.</summary>
    static int? KanjiNumber(string text)
    {
        const string digits = "一二三四五六七八九";
        var start = text.IndexOfAny((digits + "十").ToCharArray());
        if (start < 0) return null;
        int total = 0, current = 0;
        var found = false;
        foreach (var c in text[start..])
        {
            var d = digits.IndexOf(c);
            if (d >= 0) { current = d + 1; found = true; }
            else if (c == '十') { total += Math.Max(current, 1) * 10; current = 0; found = true; }
            else break;
        }
        return found ? total + current : null;
    }

    /// <summary>Full-width digits, letters and punctuation (and the ideographic space) as ASCII. Kana stay as they are.</summary>
    public static string Halfwidth(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\uFF01' and <= '\uFF5E') sb.Append((char)(c - 0xFEE0));
            else if (c == '\u3000') sb.Append(' ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>"2008-03-10", "2008.3", "2008" as year, month and day.</summary>
    public static (int Year, int? Month, int? Day)? Date(string? text)
    {
        if (text is null) return null;
        var numbers = Regex.Split(Halfwidth(text), @"\D+").Where(s => s.Length > 0)
            .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();
        if (numbers.Count == 0 || numbers[0] is < 1000 or > 2999) return null;
        int? month = numbers.Count > 1 && numbers[1] is >= 1 and <= 12 ? numbers[1] : null;
        int? day = month is not null && numbers.Count > 2 && numbers[2] is >= 1 and <= 31 ? numbers[2] : null;
        return (numbers[0], month, day);
    }

    /// <summary>An ISBN-10 or ISBN-13 with only its digits (and a final X), or null.</summary>
    public static string? Isbn(string? text)
    {
        if (text is null) return null;
        var cleaned = new string(Halfwidth(text).ToUpperInvariant().Where(c => char.IsAsciiDigit(c) || c == 'X').ToArray());
        return cleaned.Length is 10 or 13 ? cleaned : null;
    }

    /// <summary>For comparing titles: lower case, half-width, no accents, spaces or punctuation.</summary>
    public static string Key(string text)
    {
        var folded = Halfwidth(text).Normalize(NormalizationForm.FormKC).ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>How close a found title is to the one searched for, 0 to 1.</summary>
    public static double Similarity(string a, string b)
    {
        string x = Key(a), y = Key(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;
        if (x.StartsWith(y, StringComparison.Ordinal) || y.StartsWith(x, StringComparison.Ordinal)) return 0.8;
        if (x.Contains(y, StringComparison.Ordinal) || y.Contains(x, StringComparison.Ordinal)) return 0.6;
        var sx = x.ToHashSet();
        var sy = y.ToHashSet();
        var common = sx.Intersect(sy).Count();
        return (double)common / Math.Max(sx.Count, sy.Count) * 0.5;
    }
}

/// <summary>MangaBaka's public API (no key). Series only, with titles in Japanese, romaji and English and ids at AniList and MangaUpdates.</summary>
public sealed class MangaBakaSource(LookupHttp http) : ILookupProvider
{
    public LookupSource Source => LookupSource.MangaBaka;
    const string Base = "https://api.mangabaka.org/v2/";

    public async Task<List<LookupResult>> Search(LookupQuery query, string style, CancellationToken cancel)
    {
        var json = await http.Get($"{Base}series/search?q={Uri.EscapeDataString(query.Text)}&limit=12", Source.Name, cancel);
        return Items(json).Select(i => Result(i, style)).OfType<LookupResult>().ToList();
    }

    public async Task<LookupResult> Details(LookupResult result, string style, CancellationToken cancel)
    {
        var json = await http.Get($"{Base}series/{Uri.EscapeDataString(result.SourceId)}?schema=full", Source.Name, cancel);
        var item = json["data"].IsNull ? json : json["data"];
        // A series merged into another points at it.
        if (item["state"].String == "merged" && item["merged_with"].String is { } target && target != result.SourceId)
        {
            var moved = result.With(result.Values);
            moved.SourceId = target;
            return await Details(moved, style, cancel);
        }
        return Result(item, style) ?? result;
    }

    /// <summary>The list in a search answer: <c>data</c> as a list (or <c>data.results</c>/<c>data.series</c>).</summary>
    public static List<LookupJson> Items(LookupJson json)
    {
        foreach (var candidate in new[] { json["data"], json["data"]["results"], json["data"]["series"], json["results"] })
            if (candidate.Array.Count > 0) return candidate.Array;
        return [];
    }

    public static LookupResult? Result(LookupJson item, string style)
    {
        if (item["id"].String is not { } id) return null;
        if (item["state"].String == "deleted") return null;

        var native = new List<string>();
        var romaji = new List<string>();
        var english = new List<string>();
        var other = new List<string>();
        string? primary = null;
        foreach (var entry in item["titles"].Array)
        {
            if (entry["title"].String is not { } text) continue;
            var language = (entry["language"].String ?? "").ToLowerInvariant();
            if (entry["is_primary"].Bool == true) primary ??= text;
            if (language.StartsWith("ja", StringComparison.Ordinal))
            {
                if (LookupText.HasJapanese(text)) native.Add(text); else romaji.Add(text);
            }
            else if (language.StartsWith("en", StringComparison.Ordinal)) english.Add(text);
            else other.Add(text);
        }
        if (item["native_title"].String is { } nativeTitle) native.Add(nativeTitle);
        if (item["romanized_title"].String is { } romanized) romaji.Add(romanized);
        if (item["title"].String is { } plainTitle) primary ??= plainTitle;
        foreach (var (language, titles) in item["secondary_titles"].Object)
        {
            foreach (var entry in titles.Array)
            {
                if ((entry["title"].String ?? entry.String) is not { } text) continue;
                if (language.StartsWith("en", StringComparison.Ordinal)) english.Add(text); else other.Add(text);
            }
        }

        var isJapanese = (item["original_language"].String ?? "ja").ToLowerInvariant().StartsWith("ja", StringComparison.Ordinal);
        string? First(List<string> list) => primary is not null && list.Contains(primary) ? primary : list.FirstOrDefault();
        var chosen = style switch
        {
            NameStyle.Romaji => First(romaji) ?? primary ?? First(english) ?? First(native),
            NameStyle.English => First(english) ?? primary ?? First(romaji) ?? First(native),
            _ => (isJapanese ? First(native) : null) ?? primary ?? First(romaji) ?? First(english),
        };
        if (chosen is null) return null;
        var others = Lookup.Unique(native.Concat(romaji).Concat(english).Concat(other).Concat(primary is null ? [] : [primary]).Where(t => t != chosen));

        var values = new OnlineValues
        {
            Series = chosen,
            Writers = Lookup.NonEmpty(item["authors"].Strings),
            Pencillers = Lookup.NonEmpty(item["artists"].Strings),
            Summary = LookupText.Plain(item["description"].String),
            Publisher = Publisher(item["publishers"], isJapanese && style != NameStyle.English),
        };
        // Genres are the tags marked is_genre (tags_v2 comes with schema=full only); the older genres list too.
        var tagged = item["tags_v2"].Array.Where(t => t["is_genre"].Bool == true).Select(t => t["name"].String).OfType<string>();
        var genres = new List<string>();
        foreach (var name in item["genres"].Strings.Concat(tagged).Select(GenreName))
            if (!genres.Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase))) genres.Add(name);
        values.Genres = Lookup.NonEmpty(genres);
        if (item["final_volume"].String is { } finalVolume && int.TryParse(LookupText.VolumeNumber(finalVolume), out var count) && count > 0)
            values.Count = count;
        values.Web = item["canonical_url"].String ?? $"https://mangabaka.org/{id}";
        if (isJapanese && item["type"].String == "manga")
        {
            values.Language = "ja";
            values.RightToLeft = true;
        }
        if (item["content_rating"].String is { } rating && rating != "safe")
            values.AgeRating = rating is "erotica" or "pornographic" ? "Adults Only 18+" : "Mature 17+";
        values.Year = LookupText.Date(item["published"]["start_date"].String)?.Year ?? item["year"].Int;

        var links = new Dictionary<string, string>();
        if (item["source"]["anilist"]["id"].String is { } anilist) links[LookupSource.AniList.Id] = anilist;
        if (item["source"]["manga_updates"]["id"].String is { } mu) links[LookupSource.MangaUpdates.Id] = mu;

        return new LookupResult
        {
            Source = LookupSource.MangaBaka, SourceId = id, Url = values.Web, Title = chosen, OtherTitles = others,
            CoverUrl = Cover(item["cover"]), Values = values, Links = links,
        };
    }

    /// <summary>The original (Japanese) publisher, else the English one.</summary>
    static string? Publisher(LookupJson list, bool japanese)
    {
        var all = list.Array;
        var original = all.FirstOrDefault(p => (p["type"].String ?? "").Equals("original", StringComparison.OrdinalIgnoreCase));
        var english = all.FirstOrDefault(p => (p["type"].String ?? "").Equals("english", StringComparison.OrdinalIgnoreCase));
        LookupJson? pick = japanese ? (original.Raw is not null ? original : english.Raw is not null ? english : all.FirstOrDefault())
            : (english.Raw is not null ? english : original.Raw is not null ? original : all.FirstOrDefault());
        return pick is { } p ? p["name"].String ?? p.String : null;
    }

    static string? Cover(LookupJson cover) =>
        new[] { cover["x350"]["x1"].String, cover["x350"].String, cover["x250"]["x1"].String, cover["x250"].String, cover["raw"]["url"].String, cover["raw"].String }
            .FirstOrDefault(u => u is not null);

    /// <summary>"slice_of_life" is "Slice of Life".</summary>
    public static string GenreName(string raw)
    {
        if (!raw.Contains('_') && raw != raw.ToLowerInvariant()) return raw;
        var words = raw.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select((w, i) => i > 0 && w is "of" or "and" or "the" ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }
}

/// <summary>AniList's public GraphQL API (no key). Series only; keeps the native Japanese titles and creator names.</summary>
public sealed class AniListSource(LookupHttp http) : ILookupProvider
{
    public LookupSource Source => LookupSource.AniList;
    const string Endpoint = "https://graphql.anilist.co";

    const string Fields = """
        id siteUrl format countryOfOrigin volumes status
        title { romaji english native } synonyms
        startDate { year month day }
        genres description(asHtml: false)
        coverImage { large }
        staff(perPage: 12, sort: [RELEVANCE, ROLE]) { edges { role node { name { full native } } } }
        """;

    public async Task<List<LookupResult>> Search(LookupQuery query, string style, CancellationToken cancel)
    {
        var graphQL = "query ($search: String) { Page(perPage: 12) { media(search: $search, type: MANGA, sort: SEARCH_MATCH) { " + Fields + " } } }";
        var json = await http.Post(Endpoint, new JsonObject { ["query"] = graphQL, ["variables"] = new JsonObject { ["search"] = query.Text } }, Source.Name, cancel);
        return json["data"]["Page"]["media"].Array.Select(m => Result(m, style)).OfType<LookupResult>().ToList();
    }

    /// <summary>One series by its AniList id, for filling in Japanese names on another source's match.</summary>
    public async Task<LookupResult?> Series(string id, string style, CancellationToken cancel)
    {
        if (!int.TryParse(id, out var number)) return null;
        var graphQL = "query ($id: Int) { Media(id: $id, type: MANGA) { " + Fields + " } }";
        var json = await http.Post(Endpoint, new JsonObject { ["query"] = graphQL, ["variables"] = new JsonObject { ["id"] = number } }, Source.Name, cancel);
        return Result(json["data"]["Media"], style);
    }

    public static LookupResult? Result(LookupJson media, string style)
    {
        if (media["id"].String is not { } id) return null;
        var title = media["title"];
        string? native = title["native"].String, romaji = title["romaji"].String, english = title["english"].String;
        var chosen = style switch
        {
            NameStyle.Romaji => romaji ?? english ?? native,
            NameStyle.English => english ?? romaji ?? native,
            _ => native ?? romaji ?? english,
        };
        if (chosen is null) return null;
        var others = Lookup.Unique(new[] { native, romaji, english }.OfType<string>().Concat(media["synonyms"].Strings).Where(t => t != chosen));

        var values = new OnlineValues { Series = chosen };
        foreach (var edge in media["staff"]["edges"].Array)
        {
            var role = (edge["role"].String ?? "").ToLowerInvariant();
            var person = edge["node"]["name"];
            string? full = person["full"].String, nativeName = person["native"].String;
            var shown = style == NameStyle.Japanese ? nativeName ?? full : full ?? nativeName;
            if (shown is null) continue;
            // "Story & Art", "Story", "Original Creator", "Art"; translators and letterers are left out.
            if (role.Contains("story") || role.Contains("original creator") || role.Contains("original story"))
                (values.Writers ??= []).Add(shown);
            if (role.Contains("art") && !role.Contains("assistant"))
                (values.Pencillers ??= []).Add(shown);
        }
        if (values.Writers is not null) values.Writers = Lookup.Unique(values.Writers);
        if (values.Pencillers is not null) values.Pencillers = Lookup.Unique(values.Pencillers);
        values.Genres = Lookup.NonEmpty(media["genres"].Strings);
        values.Summary = LookupText.Plain(media["description"].String);
        if (media["volumes"].Int is { } count && count > 0) values.Count = count;
        values.Web = media["siteUrl"].String;
        if (media["countryOfOrigin"].String == "JP")
        {
            values.Language = "ja";
            values.RightToLeft = true;
        }
        // Shown in the list, though a series' start is not a volume's date.
        values.Year = media["startDate"]["year"].Int;
        return new LookupResult
        {
            Source = LookupSource.AniList, SourceId = id, Url = media["siteUrl"].String, Title = chosen,
            OtherTitles = others, CoverUrl = media["coverImage"]["large"].String, Values = values,
        };
    }
}

/// <summary>MangaUpdates' public API (no key for reading). Series only, with authors, the original publisher, genres and other titles.</summary>
public sealed class MangaUpdatesSource(LookupHttp http) : ILookupProvider
{
    public LookupSource Source => LookupSource.MangaUpdates;
    const string Base = "https://api.mangaupdates.com/v1/";

    public async Task<List<LookupResult>> Search(LookupQuery query, string style, CancellationToken cancel)
    {
        var json = await http.Post(Base + "series/search", new JsonObject { ["search"] = query.Text, ["perpage"] = 12 }, Source.Name, cancel);
        return json["results"].Array.Select(hit => Result(hit["record"], style, hit["hit_title"].String)).OfType<LookupResult>().ToList();
    }

    public async Task<LookupResult> Details(LookupResult result, string style, CancellationToken cancel)
    {
        var json = await http.Get($"{Base}series/{Uri.EscapeDataString(result.SourceId)}", Source.Name, cancel);
        return Result(json, style, null) ?? result;
    }

    public static LookupResult? Result(LookupJson record, string style, string? hitTitle)
    {
        if (record["series_id"].String is not { } id || record["title"].String is not { } main) return null;
        var associated = record["associated"].Array.Select(a => a["title"].String).OfType<string>().ToList();
        var japanese = associated.FirstOrDefault(LookupText.HasJapanese);
        var name = style == NameStyle.Japanese ? japanese ?? main : main;
        var others = Lookup.Unique(new[] { main }.Concat(associated).Concat(hitTitle is null ? [] : [hitTitle]).Where(t => t != name));

        var values = new OnlineValues { Series = name };
        foreach (var author in record["authors"].Array)
        {
            if (author["name"].String is not { } person) continue;
            if ((author["type"].String ?? "").Equals("artist", StringComparison.OrdinalIgnoreCase)) (values.Pencillers ??= []).Add(person);
            else (values.Writers ??= []).Add(person);
        }
        values.Summary = LookupText.Plain(record["description"].String);
        var publishers = record["publishers"].Array;
        var original = publishers.Where(p => (p["type"].String ?? "").Equals("original", StringComparison.OrdinalIgnoreCase)).Select(p => (LookupJson?)p).FirstOrDefault();
        var english = publishers.Where(p => (p["type"].String ?? "").Equals("english", StringComparison.OrdinalIgnoreCase)).Select(p => (LookupJson?)p).FirstOrDefault();
        var pick = (style == NameStyle.English ? english ?? original : original ?? english) ?? publishers.Select(p => (LookupJson?)p).FirstOrDefault();
        values.Publisher = pick?["publisher_name"].String;
        values.Genres = Lookup.NonEmpty(record["genres"].Array.Select(g => g["genre"].String).OfType<string>().ToList());
        // "14 Volumes (Complete)".
        if (record["status"].String is { } status && status.Contains("volume", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(LookupText.VolumeNumber(status), out var count) && count > 0)
            values.Count = count;
        values.Web = record["url"].String;
        if ((record["type"].String ?? "").Equals("manga", StringComparison.OrdinalIgnoreCase))
        {
            values.RightToLeft = true;
            values.Language = "ja";
        }
        values.Year = record["year"].Int;
        var image = record["image"]["url"];
        return new LookupResult
        {
            Source = LookupSource.MangaUpdates, SourceId = id, Url = record["url"].String, Title = name,
            OtherTitles = others, CoverUrl = image["original"].String ?? image["thumb"].String, Values = values,
        };
    }
}

/// <summary>Google Books' public volumes API (no key, a shared daily quota). Single volumes in any language, by title or ISBN.</summary>
public sealed partial class GoogleBooksSource(LookupHttp http) : IVolumeLookupProvider
{
    public LookupSource Source => LookupSource.GoogleBooks;
    const string Endpoint = "https://www.googleapis.com/books/v1/volumes";

    public Task<List<LookupResult>> Search(LookupQuery query, string style, CancellationToken cancel)
    {
        var q = LookupText.Isbn(query.Isbn) is { } isbn
            ? "isbn:" + isbn
            : "intitle:" + query.Text + (query.Number is { } n ? " " + n : "") + (query.Author is { } a ? " inauthor:" + a : "");
        return Fetch(q, style, 20, cancel);
    }

    public async Task<List<LookupResult>> Volumes(string series, string? author, string style, CancellationToken cancel)
    {
        var all = await Fetch("intitle:" + series + (author is null ? "" : " inauthor:" + author), style, 40, cancel);
        var wanted = LookupText.Key(series);
        var byVolume = new Dictionary<string, LookupResult>();
        foreach (var result in all)
        {
            if (result.Number is not { } number || result.Values.Series is not { } title || !LookupText.Key(title).StartsWith(wanted, StringComparison.Ordinal)) continue;
            if (!byVolume.TryGetValue(number, out var existing) || (existing.Values.Isbn is null && result.Values.Isbn is not null))
                byVolume[number] = result;
        }
        return byVolume.Values.OrderBy(r => double.TryParse(r.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0).ToList();
    }

    async Task<List<LookupResult>> Fetch(string q, string style, int count, CancellationToken cancel)
    {
        var url = $"{Endpoint}?q={Uri.EscapeDataString(q)}&maxResults={count}&printType=books";
        if (style == NameStyle.Japanese) url += "&langRestrict=ja";
        var json = await http.Get(url, Source.Name, cancel);
        return json["items"].Array.Select(Result).OfType<LookupResult>().ToList();
    }

    [GeneratedRegex(@"[\s(（第]*[0-9]+[)）巻]*\s*$")]
    private static partial Regex TrailingNumber();

    public static LookupResult? Result(LookupJson item)
    {
        if (item["id"].String is not { } id) return null;
        var info = item["volumeInfo"];
        if (info["title"].String is not { } fullTitle) return null;
        // "ARIA 7", "ARIA(7)", "ARIA 第7巻": the series and the number.
        var series = fullTitle;
        string? number = null;
        var ascii = LookupText.Halfwidth(fullTitle);
        if (TrailingNumber().Match(ascii) is { Success: true } m)
        {
            number = LookupText.VolumeNumber(m.Value);
            series = ascii[..m.Index].Trim();
            if (series.Length == 0) series = fullTitle;
        }
        var values = new OnlineValues
        {
            Series = series,
            Number = number,
            Title = info["subtitle"].String,
            Writers = Lookup.NonEmpty(info["authors"].Strings),
            Publisher = info["publisher"].String,
            Summary = LookupText.Plain(info["description"].String),
            Language = info["language"].String,
            Genres = Lookup.NonEmpty(info["categories"].Strings),
            Web = info["infoLink"].String,
        };
        if (LookupText.Date(info["publishedDate"].String) is { } date)
        {
            values.Year = date.Year;
            values.Month = date.Month;
            values.Day = date.Day;
        }
        var identifiers = info["industryIdentifiers"].Array;
        var isbn13 = identifiers.Where(i => i["type"].String == "ISBN_13").Select(i => i["identifier"].String).FirstOrDefault();
        var isbn10 = identifiers.Where(i => i["type"].String == "ISBN_10").Select(i => i["identifier"].String).FirstOrDefault();
        values.Isbn = isbn13 ?? isbn10;
        var cover = (info["imageLinks"]["thumbnail"].String ?? info["imageLinks"]["smallThumbnail"].String)?.Replace("http://", "https://");
        return new LookupResult
        {
            Source = LookupSource.GoogleBooks, SourceId = id, Url = values.Web, Title = fullTitle, CoverUrl = cover, Values = values,
        };
    }
}
