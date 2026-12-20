using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// A filter over the library, the same value as the iPad's <c>LibraryFilter</c>: the Filter
/// panel's choices, a typed search with field prefixes (<c>author:天野 year:2010-2015</c>) and a
/// smart list's rules (lists.json) are all one of these, so a filter made on one device works on
/// the others.
/// </summary>
public sealed class LibraryFilter
{
    public static class Fields
    {
        public const string Title = "title", Series = "series", Author = "author", Publisher = "publisher", Tag = "tag",
            Genre = "genre", Folder = "folder", Language = "language", Format = "format", Status = "status",
            Favorite = "favorite", Bookmarked = "bookmarked", Downloaded = "downloaded", Year = "year", Rating = "rating",
            Pages = "pages", Added = "added", LastRead = "lastRead", Finished = "finished";

        public static string Kind(string field) => field switch
        {
            Title or Series or Author or Publisher or Folder or Language => "text",
            Tag or Genre => "list",
            Format or Status => "choice",
            Favorite or Bookmarked or Downloaded => "flag",
            Year or Rating or Pages => "number",
            _ => "date",
        };

        public static string TitleOf(string field) => field switch
        {
            Title => "Title", Series => "Series", Author => "Author", Publisher => "Publisher", Tag => "Tag", Genre => "Genre",
            Folder => "Folder", Language => "Language", Format => "Format", Status => "Status", Favorite => "Favorite",
            Bookmarked => "Bookmarked", Downloaded => "Downloaded", Year => "Release Year", Rating => "Rating", Pages => "Pages",
            Added => "Date Added", LastRead => "Last Read", Finished => "Date Finished", _ => field,
        };
    }

    public static class Ops
    {
        public const string Contains = "contains", Is = "is", IsNot = "isNot", BeginsWith = "beginsWith", IsAnyOf = "isAnyOf",
            IsAllOf = "isAllOf", IsNoneOf = "isNoneOf", IsTrue = "isTrue", IsFalse = "isFalse", AtLeast = "atLeast", AtMost = "atMost",
            Between = "between", InLast = "inLast", NotInLast = "notInLast", IsSet = "isSet", IsNotSet = "isNotSet";

        public static string TitleOf(string op) => op switch
        {
            Contains => "contains", Is => "is", IsNot => "is not", BeginsWith => "begins with", IsAnyOf => "is any of",
            IsAllOf => "is all of", IsNoneOf => "is none of", IsTrue => "is yes", IsFalse => "is no", AtLeast => "is at least",
            AtMost => "is at most", Between => "is between", InLast => "in the last", NotInLast => "not in the last",
            IsSet => "is set", IsNotSet => "is not set", _ => op,
        };

        /// <summary>How many values the comparison takes: 0, 1, 2 or any number (-1).</summary>
        public static int ValueCount(string op) => op switch
        {
            IsTrue or IsFalse or IsSet or IsNotSet => 0,
            Between => 2,
            IsAnyOf or IsAllOf or IsNoneOf => -1,
            _ => 1,
        };
    }

    public sealed class Rule(string field, string op, List<string>? values = null, string? id = null)
    {
        public string Id { get; set; } = id ?? Guid.NewGuid().ToString().ToUpperInvariant();
        public string Field { get; set; } = field;
        public string Op { get; set; } = op;
        public List<string> Values { get; set; } = values ?? [];

        public Rule Clone() => new(Field, Op, [.. Values], Id);

        /// <summary>The chip's words: "Unread, Read", "Favorite", "★ 4+", "Release Year 2010–2015", "Author: 天野".</summary>
        public string Summary
        {
            get
            {
                var list = string.Join(", ", Values);
                switch (Field)
                {
                    case Fields.Status:
                        var names = string.Join(", ", Values.Select(Capitalized));
                        return Op == Ops.IsNoneOf ? $"Not {names}" : names;
                    case Fields.Favorite: return Op == Ops.IsTrue ? "Favorite" : "Not Favorite";
                    case Fields.Bookmarked: return Op == Ops.IsTrue ? "Bookmarked" : "Not Bookmarked";
                    case Fields.Downloaded: return Op == Ops.IsTrue ? "Downloaded" : "In iCloud";
                    case Fields.Rating when Op == Ops.AtMost && Values.FirstOrDefault() == "0": return "Not Rated";
                    case Fields.Rating when Op == Ops.AtLeast && Values.Count > 0: return $"★ {Values[0]}+";
                    case Fields.Format:
                        var formats = string.Join(", ", Values.Select(v => Enum.GetValues<BookFormat>()
                            .Where(f => FormatName(f) == v).Select(FormatDisplayName).FirstOrDefault() ?? v.ToUpperInvariant()));
                        return Op == Ops.IsNoneOf ? $"Not {formats}" : formats;
                    case Fields.Tag when Op == Ops.IsAnyOf && Values.Count == 1: return $"Tag: {list}";
                }
                var title = Fields.TitleOf(Field);
                return Op switch
                {
                    Ops.Between when Values.Count == 2 => $"{title} {Values[0]}–{Values[1]}",
                    Ops.InLast or Ops.NotInLast => $"{title} {Ops.TitleOf(Op)} {Values.FirstOrDefault() ?? "30"} days",
                    Ops.IsSet or Ops.IsNotSet or Ops.IsTrue or Ops.IsFalse => $"{title} {Ops.TitleOf(Op)}",
                    Ops.Contains => $"{title}: {list}",
                    _ => $"{title} {Ops.TitleOf(Op)} {list}",
                };
            }
        }

        static string Capitalized(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

        /// <summary>Whether a book passes this rule.</summary>
        public bool Matches(LibraryBook book, DateTimeOffset now, bool isDownloaded = true)
        {
            switch (Fields.Kind(Field))
            {
                case "text":
                    var text = Field switch
                    {
                        Fields.Title => book.Info.Title is { } t ? new[] { book.Title, t } : [book.Title],
                        Fields.Series => [book.Series],
                        Fields.Author => book.Info.Creators.ToArray(),
                        Fields.Publisher => new[] { book.Publisher, book.Info.Imprint }.OfType<string>().ToArray(),
                        Fields.Folder => [book.File.Folder],
                        Fields.Language => book.Info.Language is { } l ? [l] : [],
                        _ => Array.Empty<string>(),
                    };
                    return MatchText(text);
                case "list":
                    var have = Field == Fields.Tag ? book.Tags.Concat(book.Info.OnlineTags) : book.Info.Genres;
                    return MatchList(have.Select(Fold).ToList());
                case "choice":
                    var value = Field == Fields.Format ? FormatName(book.File.Format) : book.Status;
                    var hit = Values.Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)
                        || Field == Fields.Format && string.Equals(v, FormatDisplayName(book.File.Format), StringComparison.OrdinalIgnoreCase));
                    return Op == Ops.IsNoneOf ? !hit : hit;
                case "flag":
                    var flag = Field switch
                    {
                        Fields.Favorite => book.IsFavorite,
                        Fields.Bookmarked => book.HasBookmarks,
                        _ => isDownloaded,
                    };
                    return Op == Ops.IsFalse ? !flag : flag;
                case "number":
                    int? number = Field switch
                    {
                        Fields.Year => book.Year,
                        Fields.Rating => book.Rating,
                        _ => book.PageCount,
                    };
                    var numbers = Values.Select(v => int.TryParse(v.Trim(), out var n) ? (int?)n : null).OfType<int>().ToList();
                    // "Rating is at most 0" means not rated.
                    if (Field == Fields.Rating && Op == Ops.AtMost && numbers.FirstOrDefault(-1) == 0) return number is null;
                    if (number is not { } v2 || numbers.Count == 0) return false;
                    var first = numbers[0];
                    return Op switch
                    {
                        Ops.AtLeast => v2 >= first,
                        Ops.AtMost => v2 <= first,
                        Ops.Between => v2 >= first && v2 <= (numbers.Count > 1 ? numbers[1] : first),
                        _ => v2 == first,
                    };
                default:
                    DateTimeOffset? date = Field switch
                    {
                        Fields.Added => book.File.Modified,
                        Fields.LastRead => book.LastReadAt,
                        _ => book.FinishedAt,
                    };
                    switch (Op)
                    {
                        case Ops.IsSet: return date is not null;
                        case Ops.IsNotSet: return date is null;
                        default:
                            var days = int.TryParse(Values.FirstOrDefault(), out var d) ? d : 30;
                            var recent = date is { } when && when >= now.AddDays(-days);
                            return Op == Ops.NotInLast ? !recent : recent;
                    }
            }
        }

        bool MatchText(IEnumerable<string> have)
        {
            var wanted = Values.Count > 0 ? Fold(Values[0]) : "";
            if (wanted.Length == 0) return true;
            var folded = have.Select(Fold).ToList();
            return Op switch
            {
                Ops.Is => folded.Contains(wanted),
                Ops.IsNot => !folded.Contains(wanted),
                Ops.BeginsWith => folded.Any(h => h.StartsWith(wanted, StringComparison.Ordinal)),
                _ => folded.Any(h => h.Contains(wanted, StringComparison.Ordinal)),
            };
        }

        bool MatchList(List<string> have)
        {
            var wanted = Values.Select(Fold).Where(v => v.Length > 0).ToList();
            if (wanted.Count == 0) return true;
            return Op switch
            {
                Ops.IsAllOf => wanted.All(have.Contains),
                Ops.IsNoneOf => !wanted.Any(have.Contains),
                _ => wanted.Any(have.Contains),
            };
        }
    }

    /// <summary>"all" or "any".</summary>
    public string Match { get; set; } = "all";
    public List<Rule> Rules { get; set; } = [];
    /// <summary>Plain words, searched in titles, series, authors, publishers, folders and tags.</summary>
    public string? Text { get; set; }

    public bool IsEmpty => Rules.Count == 0 && string.IsNullOrWhiteSpace(Text);

    public LibraryFilter Clone() => new() { Match = Match, Rules = Rules.Select(r => r.Clone()).ToList(), Text = Text };

    /// <summary>The format's name as filters store it (the iPad's raw value): <c>zip</c>, <c>rar</c>, <c>7z</c>…</summary>
    public static string FormatName(BookFormat format) => format == BookFormat.SevenZip ? "7z" : format.ToString().ToLowerInvariant();

    /// <summary>The format's name as people know it: CBZ, CBR, CB7, CBT, PDF, Folder.</summary>
    public static string FormatDisplayName(BookFormat format) => format switch
    {
        BookFormat.Zip => "CBZ",
        BookFormat.Rar => "CBR",
        BookFormat.SevenZip => "CB7",
        BookFormat.Tar => "CBT",
        BookFormat.Pdf => "PDF",
        _ => "Folder",
    };

    /// <summary>Case, width, accents and kana type ignored, as in the iPad's search.</summary>
    public static string Fold(string text)
    {
        var folded = NaturalSortKey.Fold(text);
        var builder = new StringBuilder(folded.Length);
        foreach (var c in folded)
            builder.Append(c is >= '\u30A1' and <= '\u30F6' ? (char)(c - 0x60) : c);
        return builder.ToString();
    }

    /// <summary>The filter bar keeps one rule per field.</summary>
    public Rule? RuleFor(string field) => Rules.FirstOrDefault(r => r.Field == field);

    /// <summary>Sets the field's rule, or removes it when <paramref name="values"/> is empty for a comparison that needs some.</summary>
    public void Set(string field, string op, IEnumerable<string>? values = null)
    {
        var needsValues = Ops.ValueCount(op) != 0;
        var cleaned = (values ?? []).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        var i = Rules.FindIndex(r => r.Field == field);
        if (i >= 0)
        {
            if (needsValues && cleaned.Count == 0) Rules.RemoveAt(i);
            else { Rules[i].Op = op; Rules[i].Values = cleaned; }
        }
        else if (!needsValues || cleaned.Count > 0)
        {
            Rules.Add(new Rule(field, op, cleaned));
        }
    }

    public void Remove(string field) => Rules.RemoveAll(r => r.Field == field);

    /// <summary>Both filters together: every rule of each, and both sets of plain words.</summary>
    public LibraryFilter Combined(LibraryFilter other)
    {
        if (other.IsEmpty) return this;
        if (IsEmpty) return other;
        // Rules from a filter that matches any of them cannot be merged into a list that must all hold.
        if (Match != "all" || other.Match != "all") return this;
        var words = string.Join(" ", new[] { Text, other.Text }.Where(t => !string.IsNullOrEmpty(t)));
        return new LibraryFilter { Match = "all", Rules = [.. Rules, .. other.Rules], Text = words.Length == 0 ? null : words };
    }

    /// <summary>Whether a book passes: its plain words (via <paramref name="matchesText"/>) and its rules.</summary>
    public bool Matches(LibraryBook book, DateTimeOffset now, Func<LibraryBook, bool> matchesText, Func<LibraryBook, bool>? isDownloaded = null)
    {
        if (!string.IsNullOrWhiteSpace(Text) && !matchesText(book)) return false;
        if (Rules.Count == 0) return true;
        // Whether the file is on this PC asks the file system (slow for thousands of books in
        // iCloud), so only when a rule needs it.
        var downloaded = isDownloaded is not null && Rules.Any(r => r.Field == Fields.Downloaded) ? isDownloaded(book) : true;
        return Match == "any"
            ? Rules.Any(r => r.Matches(book, now, downloaded))
            : Rules.All(r => r.Matches(book, now, downloaded));
    }

    // MARK: JSON (lists.json › smart list › filter)

    public JsonObject ToJson()
    {
        var rules = new JsonArray();
        foreach (var rule in Rules)
            rules.Add(new JsonObject
            {
                ["id"] = rule.Id,
                ["field"] = rule.Field,
                ["op"] = rule.Op,
                ["values"] = new JsonArray(rule.Values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
            });
        var json = new JsonObject { ["match"] = Match, ["rules"] = rules };
        if (!string.IsNullOrEmpty(Text)) json["text"] = Text;
        return json;
    }

    public static LibraryFilter FromJson(JsonObject? json)
    {
        var filter = new LibraryFilter();
        if (json is null) return filter;
        filter.Match = json["match"]?.GetValueKind() == JsonValueKind.String ? json["match"]!.GetValue<string>() : "all";
        filter.Text = json["text"]?.GetValueKind() == JsonValueKind.String ? json["text"]!.GetValue<string>() : null;
        if (json["rules"] is JsonArray rules)
        {
            foreach (var node in rules)
            {
                if (node is not JsonObject r || r["field"]?.GetValueKind() != JsonValueKind.String || r["op"]?.GetValueKind() != JsonValueKind.String) continue;
                var values = (r["values"] as JsonArray)?.Where(v => v?.GetValueKind() == JsonValueKind.String)
                    .Select(v => v!.GetValue<string>()).ToList() ?? [];
                var id = r["id"]?.GetValueKind() == JsonValueKind.String ? r["id"]!.GetValue<string>() : null;
                filter.Rules.Add(new Rule(r["field"]!.GetValue<string>(), r["op"]!.GetValue<string>(), values, id));
            }
        }
        return filter;
    }

    // MARK: Typed search

    /// <summary>The prefixes a typed search knows, for the suggestions under the search field.</summary>
    public static readonly string[] Prefixes = ["author:", "publisher:", "series:", "tag:", "genre:", "year:", "rating:", "format:", "status:", "is:", "title:"];

    /// <summary>
    /// Reads a typed search: <c>author:天野 year:2010-2015 rating:&gt;=4 is:favorite status:unread
    /// tag:"to read" format:cbz</c> plus plain words. A value with spaces goes in quotes. Unknown
    /// prefixes are plain words.
    /// </summary>
    public static LibraryFilter Parse(string search)
    {
        var rules = new List<Rule>();
        var words = new List<string>();
        foreach (var token in Tokens(search))
        {
            var colon = token.IndexOf(':');
            if (colon <= 0) { words.Add(token); continue; }
            var key = token[..colon].ToLowerInvariant();
            var value = Unquote(token[(colon + 1)..]);
            if (value.Length == 0 || RuleFor(key, value) is not { } rule) { words.Add(token); continue; }
            rules.Add(rule);
        }
        var text = string.Join(" ", words);
        return new LibraryFilter { Rules = rules, Text = text.Length == 0 ? null : text };
    }

    static Rule? RuleFor(string key, string value)
    {
        switch (key)
        {
            case "author" or "writer" or "by": return new Rule(Fields.Author, Ops.Contains, [value]);
            case "publisher": return new Rule(Fields.Publisher, Ops.Contains, [value]);
            case "series": return new Rule(Fields.Series, Ops.Contains, [value]);
            case "title": return new Rule(Fields.Title, Ops.Contains, [value]);
            case "folder": return new Rule(Fields.Folder, Ops.Contains, [value]);
            case "tag": return new Rule(Fields.Tag, Ops.IsAnyOf, [value]);
            case "genre": return new Rule(Fields.Genre, Ops.IsAnyOf, [value]);
            case "lang" or "language": return new Rule(Fields.Language, Ops.Is, [value]);
            case "format": return new Rule(Fields.Format, Ops.IsAnyOf, [value.ToLowerInvariant()]);
            case "status":
                var status = value.ToLowerInvariant();
                return status is "unread" or "reading" or "read" ? new Rule(Fields.Status, Ops.IsAnyOf, [status]) : null;
            case "is" or "not":
                var flag = value.ToLowerInvariant();
                var negate = key == "not";
                return flag switch
                {
                    "favorite" or "favourite" or "fav" => new Rule(Fields.Favorite, negate ? Ops.IsFalse : Ops.IsTrue),
                    "bookmarked" => new Rule(Fields.Bookmarked, negate ? Ops.IsFalse : Ops.IsTrue),
                    "downloaded" or "local" => new Rule(Fields.Downloaded, negate ? Ops.IsFalse : Ops.IsTrue),
                    "cloud" or "icloud" => new Rule(Fields.Downloaded, negate ? Ops.IsTrue : Ops.IsFalse),
                    "unread" or "reading" or "read" => new Rule(Fields.Status, negate ? Ops.IsNoneOf : Ops.IsAnyOf, [flag]),
                    "rated" => new Rule(Fields.Rating, negate ? Ops.AtMost : Ops.AtLeast, [negate ? "0" : "1"]),
                    _ => null,
                };
            case "year" or "rating" or "pages":
                return NumberRule(key == "year" ? Fields.Year : key == "rating" ? Fields.Rating : Fields.Pages, value);
            default:
                return null;
        }
    }

    /// <summary><c>2010-2015</c>, <c>&gt;=4</c>, <c>&lt;=100</c>, <c>&gt;3</c>, <c>&lt;3</c>, <c>2012</c>.</summary>
    static Rule? NumberRule(string field, string value)
    {
        var text = value.Replace(" ", "");
        var dash = text.IndexOf('-');
        if (dash > 0 && int.TryParse(text[..dash], out var low) && int.TryParse(text[(dash + 1)..], out var high))
            return new Rule(field, Ops.Between, [Math.Min(low, high).ToString(), Math.Max(low, high).ToString()]);
        foreach (var (prefix, op, shift) in new[] { (">=", Ops.AtLeast, 0), ("<=", Ops.AtMost, 0), (">", Ops.AtLeast, 1), ("<", Ops.AtMost, -1) })
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(text[prefix.Length..], out var n))
                return new Rule(field, op, [(n + shift).ToString()]);
        }
        return int.TryParse(text, out var exact) ? new Rule(field, Ops.Is, [exact.ToString()]) : null;
    }

    /// <summary>Splits on spaces, keeping quoted parts ("to read", author:"Kozue Amano") together.</summary>
    public static List<string> Tokens(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c is '"' or '“' or '”')
            {
                quoted = !quoted;
                current.Append('"');
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) tokens.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    static string Unquote(string text) => text.Replace("\"", "").Trim();
}
