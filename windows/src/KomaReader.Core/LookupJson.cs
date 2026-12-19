using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KomaReader.Core;

/// <summary>
/// A forgiving walk through parsed JSON, the same as the iPad's <c>LookupJSON</c>: a missing key
/// or a value of another type reads as null, so a service adding or reshaping a field costs that
/// field, not the whole result.
/// </summary>
public readonly struct LookupJson(JsonNode? raw)
{
    public JsonNode? Raw { get; } = raw;

    public static LookupJson Parse(string text)
    {
        try { return new LookupJson(JsonNode.Parse(text)); }
        catch (JsonException) { return new LookupJson(null); }
    }

    public LookupJson this[string key] => new(Raw is JsonObject o && o.TryGetPropertyValue(key, out var v) ? v : null);

    public LookupJson this[int index] => new(Raw is JsonArray a && index >= 0 && index < a.Count ? a[index] : null);

    public bool IsNull => Raw is null || Raw.GetValueKind() == JsonValueKind.Null;

    public string? String
    {
        get
        {
            if (Raw is not JsonValue v) return null;
            switch (v.GetValueKind())
            {
                case JsonValueKind.String:
                    var text = v.GetValue<string>().Trim();
                    return text.Length == 0 ? null : text;
                case JsonValueKind.Number:
                    return v.TryGetValue<long>(out var l) ? l.ToString(CultureInfo.InvariantCulture)
                        : v.GetValue<double>().ToString(CultureInfo.InvariantCulture);
                default:
                    return null;
            }
        }
    }

    public int? Int
    {
        get
        {
            if (Raw is not JsonValue v) return null;
            if (v.GetValueKind() == JsonValueKind.Number)
                return v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) ? (int)d : null;
            if (v.GetValueKind() == JsonValueKind.String && int.TryParse(v.GetValue<string>().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return n;
            return null;
        }
    }

    public bool? Bool => Raw is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    public List<LookupJson> Array => Raw is JsonArray a ? a.Select(n => new LookupJson(n)).ToList() : [];

    public List<(string Key, LookupJson Value)> Object =>
        Raw is JsonObject o ? o.Select(p => (p.Key, new LookupJson(p.Value))).ToList() : [];

    /// <summary>Strings in an array, or a lone string as a list of one; objects in the array give their <c>name</c> (or <c>title</c>).</summary>
    public List<string> Strings
    {
        get
        {
            if (String is { } one) return [one];
            return Array.Select(j => j.String ?? j["name"].String ?? j["title"].String).OfType<string>().ToList();
        }
    }
}
