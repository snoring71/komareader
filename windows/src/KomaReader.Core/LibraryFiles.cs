using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// A data file that holds a map of dated entries merged one entry at a time, newest
/// <c>updatedAt</c> wins: <c>tags.json</c> ("tags"), <c>lists.json</c> ("lists") and
/// <c>settings.json</c> ("groups"). Keys and entries this version does not know are kept.
/// </summary>
public abstract class KeyedFile<TSelf> where TSelf : KeyedFile<TSelf>
{
    public JsonObject Json { get; }

    protected abstract string MapKey { get; }

    protected KeyedFile(JsonObject? json)
    {
        Json = json ?? new JsonObject { ["schema"] = 1 };
        if (Json[MapKey] is not JsonObject) Json[MapKey] = new JsonObject();
    }

    protected abstract TSelf Make(JsonObject json);

    public JsonObject Entries => (JsonObject)Json[MapKey]!;

    public byte[] Serialize() => SyncJson.Serialize(Json);

    /// <summary>Every entry from both copies; for one in both, the later date. Ties keep this copy.</summary>
    public TSelf Merged(TSelf other)
    {
        var result = (JsonObject)Json.DeepClone();
        result["schema"] = Math.Max(SyncJson.Schema(Json), SyncJson.Schema(other.Json));
        result[MapKey] = SyncJson.MergeEntries(Entries, other.Entries);
        return Make(result);
    }

    public bool SameAs(TSelf other) => SyncJson.DeepEquals(Json, other.Json);
}

/// <summary><c>tags.json</c>: the library's tags, keyed by lower-cased name.</summary>
public sealed class TagList(JsonObject? json = null) : KeyedFile<TagList>(json)
{
    public sealed class Entry : SyncGroup
    {
        public string Name { get; set; } = "";
        public bool Deleted { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    protected override string MapKey => "tags";
    protected override TagList Make(JsonObject json) => new(json);

    public static TagList? Parse(ReadOnlySpan<byte> utf8) => SyncJson.Parse(utf8) is { } json ? new TagList(json) : null;

    public static string Key(string name) => name.ToLowerInvariant();

    public Entry? this[string name] => Entries[Key(name)] is JsonObject obj ? obj.Deserialize<Entry>(SyncJson.ValueOptions) : null;

    /// <summary>The tags that have not been deleted, in the user's spelling.</summary>
    public IEnumerable<string> Names => Entries.Select(e => e.Value?.Deserialize<Entry>(SyncJson.ValueOptions))
        .Where(e => e is { Deleted: false }).Select(e => e!.Name);

    public bool Contains(string name) => this[name] is { Deleted: false };

    /// <summary>Adds a tag, or brings back a deleted one.</summary>
    public void Add(string name, DateTimeOffset date) => Put(name, new Entry { Name = name, UpdatedAt = date });

    /// <summary>Adds a tag only if the list has never had it, not even as deleted.</summary>
    public void Keep(string name, DateTimeOffset date)
    {
        if (this[name] is null) Add(name, date);
    }

    public void Remove(string name, DateTimeOffset date) =>
        Put(name, new Entry { Name = this[name]?.Name ?? name, Deleted = true, UpdatedAt = date });

    void Put(string name, Entry entry) => Entries[Key(name)] = JsonSerializer.SerializeToNode(entry, SyncJson.ValueOptions);
}

/// <summary><c>lists.json</c>: reading lists and smart lists, keyed by id.</summary>
public sealed class LibraryLists(JsonObject? json = null) : KeyedFile<LibraryLists>(json)
{
    public sealed class Entry : SyncGroup
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary><c>reading</c> or <c>smart</c>.</summary>
        public string Kind { get; set; } = "reading";
        public List<string>? BookIds { get; set; }
        /// <summary>A smart list's filter, kept as JSON (see docs/SCHEMA.md, lists.json).</summary>
        public JsonObject? Filter { get; set; }
        public string? Sort { get; set; }
        public bool? Ascending { get; set; }
        public int? Limit { get; set; }
        public double Position { get; set; }
        public bool Deleted { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
    }

    protected override string MapKey => "lists";
    protected override LibraryLists Make(JsonObject json) => new(json);

    public static LibraryLists? Parse(ReadOnlySpan<byte> utf8) => SyncJson.Parse(utf8) is { } json ? new LibraryLists(json) : null;

    /// <summary>Lists not deleted, in sidebar order.</summary>
    public List<Entry> Shown => Entries.Select(e => e.Value?.Deserialize<Entry>(SyncJson.ValueOptions))
        .Where(e => e is { Deleted: false }).Select(e => e!)
        .OrderBy(e => e.Position).ThenBy(e => e.Name, NaturalSortKey.Comparer).ToList();

    public void Put(Entry entry) => Entries[entry.Id] = JsonSerializer.SerializeToNode(entry, SyncJson.ValueOptions);

    /// <summary>Moves a list up (-1) or down (1) among the lists of its kind, as the iPad's LibraryLists.move.</summary>
    public void Move(string id, int offset, DateTimeOffset date)
    {
        var shown = Shown;
        if (shown.FirstOrDefault(e => e.Id == id) is not { } entry) return;
        var order = shown.Where(e => e.Kind == entry.Kind).ToList();
        var from = order.FindIndex(e => e.Id == id);
        var to = from + offset;
        if (to < 0 || to >= order.Count) return;
        (order[from], order[to]) = (order[to], order[from]);
        // Whole numbers again, so positions never run out of room.
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i].Position == i + 1) continue;
            order[i].Position = i + 1;
            order[i].UpdatedAt = date;
            Put(order[i]);
        }
    }
}

/// <summary>
/// <c>settings.json</c> at the data root: settings that follow the user to every device, in
/// groups (<c>bookDefaults</c>, <c>fileNames</c>, <c>libraryAppearance</c>, <c>reading</c>).
/// Each group is changed and merged as a whole.
/// </summary>
public sealed class SyncedSettings(JsonObject? json = null) : KeyedFile<SyncedSettings>(json)
{
    public const string FileName = "settings.json";

    protected override string MapKey => "groups";
    protected override SyncedSettings Make(JsonObject json) => new(json);

    public static SyncedSettings? Parse(ReadOnlySpan<byte> utf8) => SyncJson.Parse(utf8) is { } json ? new SyncedSettings(json) : null;

    /// <summary>A group's values by setting name, or null when the group was never set.</summary>
    public JsonObject? Values(string group) => Entries[group]?["values"] as JsonObject;

    /// <summary>Replaces a whole group, dated <paramref name="date"/>.</summary>
    public void SetGroup(string group, JsonObject values, DateTimeOffset date) =>
        Entries[group] = new JsonObject { ["values"] = values.DeepClone(), ["updatedAt"] = SyncJson.FormatDate(date) };
}

/// <summary><c>library.json</c>: which library folder (or source) a data folder belongs to.</summary>
public sealed class LibraryInfo : SyncGroup
{
    public int Schema { get; set; } = 1;
    public string LibraryId { get; set; } = "";
    /// <summary>Name of the library folder the user picked, e.g. "Comics".</summary>
    public string FolderName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>For libraries that are not a picked folder: <c>device:&lt;name&gt;</c>, <c>webdav://…</c>.</summary>
    public string? SourceKey { get; set; }

    /// <summary>What a device matches its own library against.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string MatchKey => SourceKey ?? FolderName;

    public static LibraryInfo? Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var info = JsonSerializer.Deserialize<LibraryInfo>(utf8, SyncJson.ValueOptions);
            return info is { LibraryId.Length: > 0 } ? info : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public byte[] Serialize() => SyncJson.Serialize(JsonSerializer.SerializeToNode(this, SyncJson.ValueOptions)!);
}
