using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// One stretch of reading one book on one device, the same as the iPad's <c>ReadingSession</c>
/// (docs/SCHEMA.md, History/): from opening the book (or coming back to its window) to closing
/// it (or leaving it). Kept apart from the book records, per device, so the stats cover every
/// library and every device.
/// </summary>
public sealed class ReadingSession
{
    /// <summary>The longest a pause on one page counts as reading.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);

    public string Id { get; set; } = Guid.NewGuid().ToString().ToUpperInvariant();
    /// <summary>The book's library data folder id and its id there.</summary>
    public string LibraryId { get; set; } = "";
    public string BookId { get; set; } = "";
    /// <summary>What the book was called when it was read.</summary>
    public string Title { get; set; } = "";
    public string? Series { get; set; }
    public string? Number { get; set; }
    public List<string>? Authors { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    /// <summary>Time spent reading, in seconds (a long pause on one page counts for at most <see cref="IdleLimit"/>).</summary>
    public int Seconds { get; set; }
    /// <summary>How many of the book's pages were on screen (each counted once).</summary>
    public int Pages { get; set; }
    public int FromPage { get; set; }
    public int ToPage { get; set; }
    public int PageCount { get; set; }
    /// <summary>The book was finished in this session.</summary>
    public bool Finished { get; set; }
    /// <summary>The device that read it: its history file's folder. Not written in the session.</summary>
    public string Device { get; set; } = "";

    /// <summary>The book, across libraries.</summary>
    public string BookKey => LibraryId + "/" + BookId;

    /// <summary>The series name to group under: the series, else the title.</summary>
    public string SeriesName => string.IsNullOrWhiteSpace(Series) ? Title : Series!;

    /// <summary>The title to show: the series and number when it has them.</summary>
    public string DisplayTitle => string.IsNullOrEmpty(Series) || string.IsNullOrEmpty(Number) ? Title : $"{Series} {Number}";

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id,
            ["libraryId"] = LibraryId,
            ["bookId"] = BookId,
            ["title"] = Title,
            ["start"] = SyncJson.FormatDate(Start),
            ["end"] = SyncJson.FormatDate(End),
            ["seconds"] = Math.Max(0, Seconds),
            ["pages"] = Math.Max(0, Pages),
            ["fromPage"] = FromPage,
            ["toPage"] = ToPage,
            ["pageCount"] = PageCount,
            ["finished"] = Finished,
        };
        if (Series is not null) json["series"] = Series;
        if (Number is not null) json["number"] = Number;
        if (Authors is { Count: > 0 }) json["authors"] = new JsonArray(Authors.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray());
        return json;
    }

    public static ReadingSession? FromJson(JsonNode? node)
    {
        if (node is not JsonObject json) return null;
        static string? Text(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;
        static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? (int)d : 0;
        if (Text(json["id"]) is not { } id || SyncJson.ParseDate(Text(json["start"])) is not { } start) return null;
        return new ReadingSession
        {
            Id = id,
            LibraryId = Text(json["libraryId"]) ?? "",
            BookId = Text(json["bookId"]) ?? "",
            Title = Text(json["title"]) ?? "",
            Series = Text(json["series"]),
            Number = Text(json["number"]),
            Authors = (json["authors"] as JsonArray)?.Select(Text).OfType<string>().ToList(),
            Start = start,
            End = SyncJson.ParseDate(Text(json["end"])) ?? start,
            Seconds = Math.Max(0, Int(json["seconds"])),
            Pages = Math.Max(0, Int(json["pages"])),
            FromPage = Int(json["fromPage"]),
            ToPage = Int(json["toPage"]),
            PageCount = Int(json["pageCount"]),
            Finished = json["finished"] is JsonValue f && f.TryGetValue<bool>(out var b) && b,
        };
    }
}

/// <summary>
/// Reads and writes <c>History/&lt;deviceId&gt;/&lt;yyyy-MM&gt;.json</c> under the data folder,
/// the same files as the iPad's <c>ReadingHistoryStore</c>. Each device writes only its own
/// folder, so two devices never change the same file.
/// </summary>
public sealed class ReadingHistoryStore(string dataRoot)
{
    public const string FolderName = "History";

    public string Root { get; } = Path.Combine(dataRoot, FolderName);

    /// <summary>The month file a session goes in, by its start (UTC months, the same on every device).</summary>
    public string FilePath(string device, DateTimeOffset date) =>
        Path.Combine(Root, device, date.ToUniversalTime().ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) + ".json");

    /// <summary>Saves <paramref name="session"/> into this device's file for its month, replacing an earlier copy of it.</summary>
    public void Save(ReadingSession session, string device, string? deviceName)
    {
        var path = FilePath(device, session.Start);
        SyncedFile.Update(path, data =>
        {
            var file = (data is null ? null : SyncJson.Parse(data)) ?? NewFile(device, deviceName);
            file["device"] = device;
            if (deviceName is not null) file["deviceName"] = deviceName;
            var sessions = file["sessions"] as JsonArray ?? [];
            var list = sessions.Select(n => n?.DeepClone()).OfType<JsonObject>().ToList();
            var stored = session.ToJson();
            var index = list.FindIndex(s => s["id"]?.GetValueKind() == JsonValueKind.String && s["id"]!.GetValue<string>() == session.Id);
            if (index >= 0)
            {
                // Keep keys a newer app may have added.
                foreach (var (key, value) in stored) list[index][key] = value?.DeepClone();
            }
            else
            {
                list.Add(stored);
                list = list.OrderBy(s => SyncJson.ParseDate(s["start"]?.GetValueKind() == JsonValueKind.String ? s["start"]!.GetValue<string>() : null) ?? DateTimeOffset.MinValue).ToList();
            }
            file["sessions"] = new JsonArray(list.Cast<JsonNode?>().ToArray());
            return SyncJson.Serialize(file);
        });
    }

    /// <summary>Notes sessions as deleted, in this device's file for the month of <paramref name="date"/>. Every device then leaves them out.</summary>
    public void Delete(IEnumerable<string> ids, string device, string? deviceName, DateTimeOffset date)
    {
        var wanted = ids.ToList();
        if (wanted.Count == 0) return;
        var path = FilePath(device, date);
        SyncedFile.Update(path, data =>
        {
            var file = (data is null ? null : SyncJson.Parse(data)) ?? NewFile(device, deviceName);
            file["device"] = device;
            if (deviceName is not null) file["deviceName"] = deviceName;
            var deleted = (file["deleted"] as JsonArray)?.Where(n => n?.GetValueKind() == JsonValueKind.String)
                .Select(n => n!.GetValue<string>()).ToHashSet() ?? [];
            deleted.UnionWith(wanted);
            file["deleted"] = new JsonArray(deleted.Order(StringComparer.Ordinal).Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
            return SyncJson.Serialize(file);
        });
    }

    /// <summary>Every device's sessions, oldest first, each with its device filled in; deleted ones left out. Also each device's name.</summary>
    public (List<ReadingSession> Sessions, Dictionary<string, string> DeviceNames) Load()
    {
        var sessions = new List<ReadingSession>();
        var names = new Dictionary<string, string>();
        var deleted = new HashSet<string>();
        if (!Directory.Exists(Root)) return (sessions, names);
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var device = Path.GetFileName(dir);
            if (device.StartsWith('.')) continue;
            foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
            {
                // Cloud-only files would be fetched one at a time; they arrive later and are read then.
                if (CloudFiles.IsCloudOnly(path) || ReadFile(path) is not { } file) continue;
                if (file["deviceName"]?.GetValueKind() == JsonValueKind.String) names[device] = file["deviceName"]!.GetValue<string>();
                if (file["deleted"] is JsonArray gone)
                    foreach (var id in gone) if (id?.GetValueKind() == JsonValueKind.String) deleted.Add(id.GetValue<string>());
                if (file["sessions"] is not JsonArray list) continue;
                foreach (var node in list)
                {
                    if (ReadingSession.FromJson(node) is not { } session) continue;
                    session.Device = device;
                    sessions.Add(session);
                }
            }
        }
        // A session saved twice (a file and a copy of it) counts once.
        var seen = new HashSet<string>();
        sessions = sessions.OrderBy(s => s.Start).Where(s => !deleted.Contains(s.Id) && seen.Add(s.Id)).ToList();
        return (sessions, names);
    }

    static JsonObject NewFile(string device, string? deviceName)
    {
        var file = new JsonObject { ["schema"] = 1, ["device"] = device, ["sessions"] = new JsonArray() };
        if (deviceName is not null) file["deviceName"] = deviceName;
        return file;
    }

    static JsonObject? ReadFile(string path) => SyncedFile.Read(path) is { } data ? SyncJson.Parse(data) : null;
}
