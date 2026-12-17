using System.Text.Json.Nodes;
using KomaReader.Core;

namespace KomaReader.Core.Tests;

/// <summary>
/// The test cases in docs/fixtures, which the iPad app's Swift tests check too, so both apps
/// work out the same ids, page order and merges.
/// </summary>
public class SharedFixtureTests
{
    static JsonNode Fixture(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))!;

    [Fact]
    public void StableIds()
    {
        foreach (var item in Fixture("stable-ids.json").AsArray())
        {
            var name = item!["name"]!.GetValue<string>();
            var id = item["kind"]!.GetValue<string>() == "library" ? StableId.Library(name) : StableId.Book(name);
            Assert.Equal(item["id"]!.GetValue<string>(), id);
        }
    }

    [Theory]
    [InlineData("titles")]
    [InlineData("pages")]
    public void NaturalOrder(string list)
    {
        var expected = Fixture("natural-sort.json")[list]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        // Every rotation and the reverse, so the result cannot depend on the input order.
        for (var shift = 0; shift < expected.Count; shift++)
        {
            var input = expected.Skip(shift).Concat(expected.Take(shift)).Reverse().ToList();
            var sorted = list == "pages" ? PageOrder.Sorted(input) : input.NaturallySorted();
            Assert.Equal(expected, sorted);
        }
    }

    [Fact]
    public void RecordMerges()
    {
        foreach (var item in Fixture("record-merge.json").AsArray())
        {
            var a = new BookRecord((JsonObject)item!["a"]!.DeepClone());
            var b = new BookRecord((JsonObject)item["b"]!.DeepClone());
            var merged = a.Merged(b);
            Assert.True(JsonNode.DeepEquals(item["merged"], merged.Json),
                $"{item["name"]}: got {merged.Json.ToJsonString()}");
            if (item["mergedIsRemoved"] is JsonNode removed) Assert.Equal(removed.GetValue<bool>(), merged.IsRemoved);
        }
    }

    [Fact]
    public void TagListMerge()
    {
        var c = Fixture("keyed-merge.json")["tags"]!;
        var merged = new TagList((JsonObject)c["a"]!.DeepClone()).Merged(new TagList((JsonObject)c["b"]!.DeepClone()));
        Assert.True(JsonNode.DeepEquals(c["merged"], merged.Json), merged.Json.ToJsonString());
    }

    [Fact]
    public void SettingsMerge()
    {
        var c = Fixture("keyed-merge.json")["settings"]!;
        var merged = new SyncedSettings((JsonObject)c["a"]!.DeepClone()).Merged(new SyncedSettings((JsonObject)c["b"]!.DeepClone()));
        Assert.True(JsonNode.DeepEquals(c["merged"], merged.Json), merged.Json.ToJsonString());
    }
}
