using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// Reading, writing and merging the JSON files in the shared data folder (docs/SCHEMA.md).
///
/// Files are handled as <see cref="JsonObject"/>s rather than fixed classes, so keys this
/// version does not know (written by a newer iPad app) are kept when the file is written back.
/// Typed views over the groups are in <see cref="BookRecord"/> and friends.
/// </summary>
public static class SyncJson
{
    static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        // Like the iPad app's encoder: "/" and non-ASCII text written as they are.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonSerializerOptions ValueOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new SyncDateConverter() },
    };

    /// <summary>Parses a file's bytes. Returns null for anything that is not a JSON object.</summary>
    public static JsonObject? Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonNode.Parse(utf8, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonObject? Parse(string text) => Parse(Encoding.UTF8.GetBytes(text));

    /// <summary>Pretty-printed UTF-8 with keys sorted, as the iPad app writes them.</summary>
    public static byte[] Serialize(JsonNode node)
    {
        return JsonSerializer.SerializeToUtf8Bytes(Sorted(node), WriteOptions);
    }

    static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sorted).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    // MARK: Dates

    /// <summary>ISO 8601 in UTC with milliseconds, e.g. 2026-10-02T18:11:04.120Z.</summary>
    public static string FormatDate(DateTimeOffset date) =>
        date.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>Reads an ISO 8601 date with or without fractions of a second.</summary>
    public static DateTimeOffset? ParseDate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;
    }

    /// <summary>The <c>updatedAt</c> of a group, or null when it has none.</summary>
    public static DateTimeOffset? UpdatedAt(JsonNode? group) =>
        group is JsonObject obj && obj["updatedAt"] is JsonValue value && value.TryGetValue<string>(out var text)
            ? ParseDate(text)
            : null;

    /// <summary>
    /// The merge rule used everywhere in the format: <paramref name="theirs"/> replaces
    /// <paramref name="mine"/> only when its <c>updatedAt</c> is strictly later. Ties keep mine.
    /// </summary>
    public static bool TheirsIsNewer(JsonNode? mine, JsonNode? theirs)
    {
        if (theirs is null) return false;
        if (mine is null) return true;
        return (UpdatedAt(theirs) ?? DateTimeOffset.MinValue) > (UpdatedAt(mine) ?? DateTimeOffset.MinValue);
    }

    /// <summary>
    /// Merges two maps of dated entries (tags, lists, settings groups, progress by device):
    /// every key from both, and for a key in both, the later <c>updatedAt</c>. Ties keep mine.
    /// </summary>
    public static JsonObject MergeEntries(JsonObject? mine, JsonObject? theirs)
    {
        var result = (JsonObject?)mine?.DeepClone() ?? new JsonObject();
        if (theirs is null) return result;
        foreach (var (key, value) in theirs)
        {
            if (result.TryGetPropertyValue(key, out var existing) && !TheirsIsNewer(existing, value)) continue;
            result[key] = value?.DeepClone();
        }
        return result;
    }

    /// <summary>The larger of two files' <c>schema</c> numbers.</summary>
    internal static int Schema(JsonObject obj) =>
        obj["schema"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 1;

    public static bool DeepEquals(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(a, b);

    // MARK: Typed views

    /// <summary>Reads a group as a typed value. Unknown keys go to the value's <c>Extra</c>.</summary>
    public static T? Get<T>(JsonObject obj, string key) where T : class =>
        obj[key] is JsonObject group ? group.Deserialize<T>(ValueOptions) : null;

    /// <summary>Writes a typed value as a group, or removes the group for null.</summary>
    public static void Set<T>(JsonObject obj, string key, T? value) where T : class
    {
        if (value is null) obj.Remove(key);
        else obj[key] = JsonSerializer.SerializeToNode(value, ValueOptions);
    }
}

/// <summary>Dates as the format writes them (see <see cref="SyncJson.FormatDate"/>).</summary>
public sealed class SyncDateConverter : System.Text.Json.Serialization.JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        SyncJson.ParseDate(reader.GetString()) ?? throw new JsonException("Bad date");

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(SyncJson.FormatDate(value));
}
