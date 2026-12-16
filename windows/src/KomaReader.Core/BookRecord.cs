using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// One book's synced data, <c>books/&lt;bookId&gt;.json</c> (docs/SCHEMA.md). Wraps the file's
/// JSON so that groups and keys this version does not know survive a read and write.
/// </summary>
public sealed class BookRecord
{
    public const int CurrentSchema = 1;

    /// <summary>Keys that are not dated groups merged by newest <c>updatedAt</c>.</summary>
    static readonly HashSet<string> SpecialKeys = ["schema", "bookId", "file", "progress"];

    public JsonObject Json { get; }

    public BookRecord(JsonObject json) => Json = json;

    public BookRecord(string bookId, FileInfo file)
    {
        Json = new JsonObject { ["schema"] = CurrentSchema, ["bookId"] = bookId };
        File = file;
        Json["progress"] = new JsonObject();
    }

    /// <summary>Parses a record. Returns null for files that are not records.</summary>
    public static BookRecord? Parse(ReadOnlySpan<byte> utf8)
    {
        var json = SyncJson.Parse(utf8);
        if (json?["bookId"] is not JsonValue id || !id.TryGetValue<string>(out _)) return null;
        if (json["file"] is not JsonObject) return null;
        return new BookRecord(json);
    }

    public byte[] Serialize() => SyncJson.Serialize(Json);

    public BookRecord Clone() => new((JsonObject)Json.DeepClone());

    public int Schema => SyncJson.Schema(Json);

    public string BookId => Json["bookId"]!.GetValue<string>();

    public FileInfo File
    {
        get => SyncJson.Get<FileInfo>(Json, "file")!;
        set => SyncJson.Set(Json, "file", value);
    }

    // MARK: Groups

    public Metadata? Metadata { get => SyncJson.Get<Metadata>(Json, "metadata"); set => SyncJson.Set(Json, "metadata", value); }
    public TagsGroup? Tags { get => SyncJson.Get<TagsGroup>(Json, "tags"); set => SyncJson.Set(Json, "tags", value); }
    public CoverEdit? Cover { get => SyncJson.Get<CoverEdit>(Json, "cover"); set => SyncJson.Set(Json, "cover", value); }
    public Flags? Flags { get => SyncJson.Get<Flags>(Json, "flags"); set => SyncJson.Set(Json, "flags", value); }
    public ReaderSettings? ReaderSettings { get => SyncJson.Get<ReaderSettings>(Json, "readerSettings"); set => SyncJson.Set(Json, "readerSettings", value); }
    public ReaderOptions? ReaderOptions { get => SyncJson.Get<ReaderOptions>(Json, "readerOptions"); set => SyncJson.Set(Json, "readerOptions", value); }
    public Dated? ProgressReset { get => SyncJson.Get<Dated>(Json, "progressReset"); set => SyncJson.Set(Json, "progressReset", value); }
    public PageBookmarks? PageBookmarks { get => SyncJson.Get<PageBookmarks>(Json, "pageBookmarks"); set => SyncJson.Set(Json, "pageBookmarks", value); }
    public Dated? Removed { get => SyncJson.Get<Dated>(Json, "removed"); set => SyncJson.Set(Json, "removed", value); }
    public Rating? Rating { get => SyncJson.Get<Rating>(Json, "rating"); set => SyncJson.Set(Json, "rating", value); }
    public Online? Online { get => SyncJson.Get<Online>(Json, "online"); set => SyncJson.Set(Json, "online", value); }
    public PageTable? PageTable { get => SyncJson.Get<PageTable>(Json, "pageTable"); set => SyncJson.Set(Json, "pageTable", value); }

    // MARK: Progress

    /// <summary>Reading position per device id, as stored (including entries before a reset).</summary>
    public IReadOnlyDictionary<string, Progress> Progress
    {
        get
        {
            var result = new Dictionary<string, Progress>();
            if (Json["progress"] is not JsonObject map) return result;
            foreach (var (device, value) in map)
            {
                if (value is JsonObject obj && obj.Deserialize<Progress>(SyncJson.ValueOptions) is { } progress)
                    result[device] = progress;
            }
            return result;
        }
    }

    /// <summary>Saves this device's position.</summary>
    public void SetProgress(string deviceId, Progress progress)
    {
        if (Json["progress"] is not JsonObject map) Json["progress"] = map = new JsonObject();
        map[deviceId] = JsonSerializer.SerializeToNode(progress, SyncJson.ValueOptions);
    }

    /// <summary>Progress entries that count: those saved after the last reset, if any.</summary>
    public IReadOnlyDictionary<string, Progress> CurrentProgress
    {
        get
        {
            var reset = ProgressReset?.UpdatedAt;
            return Progress.Where(p => reset is null || p.Value.UpdatedAt > reset)
                .ToDictionary(p => p.Key, p => p.Value);
        }
    }

    /// <summary>The newest reading position across all devices, since the last reset.</summary>
    public (string Device, Progress Progress)? LatestProgress
    {
        get
        {
            (string, Progress)? best = null;
            foreach (var (device, progress) in CurrentProgress)
            {
                if (best is null || progress.UpdatedAt > best.Value.Item2.UpdatedAt) best = (device, progress);
            }
            return best;
        }
    }

    /// <summary>
    /// True when the last thing that happened to the book's progress was a reset, newer than
    /// <paramref name="date"/> (when this device last saw the book read).
    /// </summary>
    public bool WasReset(DateTimeOffset? date)
    {
        if (ProgressReset?.UpdatedAt is not { } reset || LatestProgress is not null) return false;
        return reset > (date ?? DateTimeOffset.MinValue);
    }

    /// <summary>Marks the book unread on every device.</summary>
    public void ResetProgress(DateTimeOffset date)
    {
        ProgressReset = new Dated { UpdatedAt = date };
        Json["progress"] = new JsonObject();
    }

    /// <summary>
    /// Another device's position worth offering when this device opens the book at
    /// <paramref name="page"/>: the furthest unfinished position beyond it.
    /// </summary>
    public (string Device, Progress Progress)? HandOff(string deviceId, int page)
    {
        (string, Progress)? best = null;
        foreach (var (device, p) in CurrentProgress)
        {
            if (device == deviceId || p.Finished || p.Page <= page) continue;
            if (best is null || p.Page > best.Value.Item2.Page
                || (p.Page == best.Value.Item2.Page && p.UpdatedAt > best.Value.Item2.UpdatedAt))
                best = (device, p);
        }
        return best;
    }

    /// <summary>
    /// True while the deletion is the newest thing that happened to the book. Anything set
    /// later (reading it, a Favorite) means the book came back.
    /// </summary>
    public bool IsRemoved
    {
        get
        {
            if (Removed?.UpdatedAt is not { } removed) return false;
            foreach (var (key, value) in Json)
            {
                if (SpecialKeys.Contains(key) || key == "removed") continue;
                if (SyncJson.UpdatedAt(value) is { } date && date > removed) return false;
            }
            return LatestProgress is not { } latest || latest.Progress.UpdatedAt <= removed;
        }
    }

    // MARK: Merge

    /// <summary>
    /// Merges two copies of the same book's record (a local edit and another device's copy, or
    /// an iCloud conflict copy). Each dated group keeps whichever side changed it last, ties
    /// keep this copy; progress is merged per device, then entries no newer than
    /// <c>progressReset</c> are dropped.
    /// </summary>
    public BookRecord Merged(BookRecord other)
    {
        var result = (JsonObject)Json.DeepClone();
        result["schema"] = Math.Max(Schema, other.Schema);
        foreach (var (key, theirs) in other.Json)
        {
            if (SpecialKeys.Contains(key)) continue;
            result.TryGetPropertyValue(key, out var mine);
            if (mine is null && theirs is not null) result[key] = theirs.DeepClone();
            else if (mine is JsonObject && theirs is JsonObject && SyncJson.TheirsIsNewer(mine, theirs)) result[key] = theirs.DeepClone();
        }
        if (result["file"] is JsonObject file && file["fingerprint"] is null
            && other.Json["file"]?["fingerprint"] is JsonNode fingerprint)
        {
            file["fingerprint"] = fingerprint.DeepClone();
        }
        var progress = SyncJson.MergeEntries(Json["progress"] as JsonObject, other.Json["progress"] as JsonObject);
        if (SyncJson.UpdatedAt(result["progressReset"]) is { } reset)
        {
            foreach (var device in progress.Where(p => (SyncJson.UpdatedAt(p.Value) ?? DateTimeOffset.MinValue) <= reset)
                         .Select(p => p.Key).ToList())
            {
                progress.Remove(device);
            }
        }
        result["progress"] = progress;
        return new BookRecord(result);
    }

    public bool SameAs(BookRecord other) => SyncJson.DeepEquals(Json, other.Json);
}
