using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KomaReader.Core;

/// <summary>
/// The file name patterns the reader tries, in the user's order, each of which can be turned
/// off. The same as the iPad's <c>FileNameRules</c>; synced in settings.json › fileNames ›
/// fileNameRules.
/// </summary>
public sealed class FileNameRules
{
    public static readonly string[] Kinds = ["leadingAuthor", "japaneseVolume", "westernVolume", "trailingNumber", "yearPublisher", "folderName"];

    public List<(string Kind, bool IsOn)> Rules { get; }

    public FileNameRules(IEnumerable<(string Kind, bool IsOn)> rules)
    {
        // Every kind exactly once, so rules added in a later version show up switched on.
        var seen = new HashSet<string>();
        Rules = rules.Where(r => Kinds.Contains(r.Kind) && seen.Add(r.Kind)).ToList();
        foreach (var kind in Kinds)
            if (!seen.Contains(kind)) Rules.Add((kind, true));
    }

    public static FileNameRules Standard { get; } = new(Kinds.Select(k => (k, true)));

    public bool IsOn(string kind) => Rules.FirstOrDefault(r => r.Kind == kind).IsOn;

    /// <summary>Reads <c>{"rules":[{"kind":"…","isOn":true}]}</c>; the standard rules for anything else.</summary>
    public static FileNameRules From(JsonNode? json)
    {
        if (json?["rules"] is not JsonArray array) return Standard;
        var rules = new List<(string, bool)>();
        foreach (var item in array)
        {
            if (item?["kind"]?.GetValueKind() != System.Text.Json.JsonValueKind.String) continue;
            var on = item["isOn"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : true;
            rules.Add((item["kind"]!.GetValue<string>(), on));
        }
        return new FileNameRules(rules);
    }
}

/// <summary>What a file name says: series, number, authors, year, publisher, volume count.</summary>
public sealed class NameData
{
    public string? Series { get; set; }
    public string? Number { get; set; }
    public List<string>? Writers { get; set; }
    public int? Year { get; set; }
    public string? Publisher { get; set; }
    public int? Count { get; set; }
}

/// <summary>
/// Works out what it can from a book's file name, the same way as the iPad's
/// <c>FileNameReader</c>: "ARIA 第02巻" is ARIA volume 2, "[天野こずえ] ARIA 第02巻" adds the
/// author, "Saga 001 (2012) (Digital)" is Saga number 1 from 2012. Both apps must agree, so a
/// book groups into the same series on every device.
/// </summary>
public static class FileNameReader
{
    const string Number = @"(\d+(?:\.\d+)?)";
    static readonly Regex Leading = new(@"^\s*(?:\([^)]*\)\s*)*\[([^\]]+)\]", RegexOptions.Compiled);
    static readonly Regex YearRx = new(@"\(((?:19|20)\d{2})\)(?:\s*\(([^)]*)\))?", RegexOptions.Compiled);
    static readonly Regex Brackets = new(@"\[[^\]]*\]|\([^)]*\)|【[^】]*】|\{[^}]*\}", RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    static readonly Regex Complete = new(@"全\s*(\d+)\s*巻", RegexOptions.Compiled);
    static readonly Regex Japanese = new(@"第?\s*" + Number + @"\s*[巻話集]", RegexOptions.Compiled);
    static readonly Regex Western = new(@"(?i)(?:\bvol(?:ume)?\.?|\bv(?=\d)|\bbook|\bissue|\bno\.|#|\bch(?:apter)?\.?|\bpart)\s*" + Number, RegexOptions.Compiled);
    static readonly Regex Trailing = new(@"(?:^|[\s\-.,])" + Number + @"\s*$", RegexOptions.Compiled);

    static readonly string[] ReleaseNotes =
    [
        "digital", "digital-empire", "c2c", "f", "fixed", "hq", "hd", "lq", "color", "colour", "colored",
        "raw", "raws", "complete", "web", "webrip", "repack", "batch", "omnibus", "english", "eng", "jp", "jpn",
        "japanese", "chinese", "完", "完結", "re", "v2", "dc", "marvel-scans",
    ];

    public static NameData Read(string title, string folder = "", FileNameRules? rules = null)
    {
        rules ??= FileNameRules.Standard;
        var info = new NameData();
        var name = HalfwidthAscii(title);

        if (rules.IsOn("leadingAuthor") && LeadingAuthor(name) is { } found)
        {
            info.Writers = found.Authors;
            name = found.Remainder;
        }
        if (rules.IsOn("yearPublisher"))
        {
            var (year, publisher) = YearAndPublisher(name);
            info.Year = year;
            info.Publisher = publisher;
        }
        name = Brackets.Replace(name, " ");
        name = name.Replace('_', ' ');
        name = Spaces.Replace(name, " ").Trim();

        if (rules.IsOn("japaneseVolume") && Complete.Match(name) is { Success: true } complete)
        {
            info.Count = int.TryParse(complete.Groups[1].Value, out var c) ? c : null;
            name = name.Remove(complete.Index, complete.Length).Trim();
        }

        var matched = false;
        foreach (var (kind, isOn) in rules.Rules)
        {
            if (!isOn) continue;
            var regex = kind switch { "japaneseVolume" => Japanese, "westernVolume" => Western, "trailingNumber" => Trailing, _ => null };
            if (regex is null) continue;
            var match = regex.Match(name);
            if (!match.Success) continue;
            var series = Clean(name[..match.Index]);
            var number = TrimNumber(match.Groups[1].Value);
            if (series.Length == 0)
            {
                // A lone four-digit number is more likely a title such as "1984" than a volume.
                if (kind == "trailingNumber" && (int.TryParse(number, out var n) ? n : 0) >= 1000) continue;
                // Only a volume marker ("第07巻"): the folder may name the series.
                if (!rules.IsOn("folderName") || FolderSeries(folder, rules, info) is not { } fromFolder) continue;
                info.Series = fromFolder;
            }
            else
            {
                info.Series = series;
            }
            info.Number = number;
            matched = true;
            break;
        }
        if (!matched)
        {
            var cleaned = Clean(name);
            if (cleaned.Length == 0 && rules.IsOn("folderName") && FolderSeries(folder, rules, info) is { } fromFolder)
                info.Series = fromFolder;
            else
                info.Series = cleaned.Length == 0 ? title : cleaned;
        }
        // The folder can also give the author when the file name does not.
        if (info.Writers is null && rules.IsOn("folderName") && rules.IsOn("leadingAuthor") && folder.Length > 0
            && LeadingAuthor(HalfwidthAscii(LastComponent(folder))) is { } fromFolderName)
            info.Writers = fromFolderName.Authors;
        return info;
    }

    static string LastComponent(string folder) => folder.TrimEnd('/').Split('/').Last();

    static string? FolderSeries(string folder, FileNameRules rules, NameData info)
    {
        var last = LastComponent(folder);
        if (last.Length == 0) return null;
        var name = HalfwidthAscii(last);
        if (rules.IsOn("leadingAuthor") && LeadingAuthor(name) is { } found)
        {
            info.Writers ??= found.Authors;
            name = found.Remainder;
        }
        name = Brackets.Replace(name, " ");
        name = Clean(Spaces.Replace(name.Replace('_', ' '), " "));
        return name.Length == 0 ? null : name;
    }

    static (List<string> Authors, string Remainder)? LeadingAuthor(string name)
    {
        var match = Leading.Match(name);
        if (!match.Success) return null;
        var rest = name[(match.Index + match.Length)..].Trim();
        // A name that is all brackets ("[Group] [Title]") keeps its brackets.
        if (rest.Length == 0 || rest.StartsWith('[')) return null;
        var authors = match.Groups[1].Value.Split(['×', '✕', '&', '＆', '/', '／'])
            .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        return authors.Count == 0 ? null : (authors, rest);
    }

    static (int?, string?) YearAndPublisher(string name)
    {
        var match = YearRx.Match(name);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var year)) return (null, null);
        string? publisher = null;
        if (match.Groups[2].Success)
        {
            var text = match.Groups[2].Value.Trim();
            var lowered = text.ToLowerInvariant();
            var isNote = ReleaseNotes.Any(n => lowered == n || lowered.StartsWith(n + " ") || lowered.StartsWith(n + "-"))
                || lowered.Contains("scan") || lowered.Contains("rip") || text.Any(char.IsDigit);
            if (!isNote && text.Length > 0) publisher = text;
        }
        return (year, publisher);
    }

    /// <summary>"007" is "7"; "0.5" stays.</summary>
    public static string TrimNumber(string number)
    {
        var result = number;
        while (result.Length > 1 && result[0] == '0' && char.IsDigit(result[1])) result = result[1..];
        return result;
    }

    /// <summary>Full-width letters, digits and punctuation as plain ASCII. Kana is left alone.</summary>
    public static string HalfwidthAscii(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\uFF01' and <= '\uFF5E') builder.Append((char)(c - 0xFEE0));
            else if (c == '\u3000') builder.Append(' ');
            else builder.Append(c);
        }
        return builder.ToString();
    }

    static string Clean(string text) => text.Trim(' ', '-', '–', '—', '_', '.', ',', ':', '#', '\t', '\u3000');
}
