using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class JapaneseSearchTests
{
    [Fact]
    public void KanaAndKatakanaAndRomajiFindKanaTitles()
    {
        Assert.True(Finds("あいうら", "あいうら 1"));
        Assert.True(Finds("アイウラ", "あいうら 1"));
        Assert.True(Finds("aiura", "あいうら 1"));
        Assert.True(Finds("aiura", "アイウラ"));
        Assert.False(Finds("aiuri", "あいうら"));
    }

    [Theory]
    [InlineData("とうきょう", "toukyou")]
    [InlineData("がっこう", "gakkou")]
    [InlineData("らーめん", "raamen")]
    [InlineData("しゃしん", "shashin")]
    [InlineData("まっちゃ", "matcha")]
    [InlineData("ファイト", "faito")]
    public void KanaToRomaji(string kana, string romaji) => Assert.Equal(romaji, SearchKey.ToRomaji(kana));

    [Fact]
    public void RomajiIgnoresLongVowelsAndKunrei()
    {
        Assert.True(Finds("tokyo", "とうきょう"));
        Assert.True(Finds("toukyou", "東京", ("東京", "とうきょう")));
        Assert.True(Finds("futatu", "ふたつ"));
        Assert.True(Finds("ramen", "ラーメン"));
    }

    [Fact]
    public void KanjiFoundByReading()
    {
        Assert.True(Finds("aoihana", "青い花", ("青い", "あおい"), ("花", "はな")));
        Assert.True(Finds("あおいはな", "青い花 3", ("青い", "あおい"), ("花", "はな"), (" ", null), ("3", null)));
        Assert.True(Finds("青い", "青い花"));
    }

    [Fact]
    public void ParticlesAsSpoken()
    {
        Assert.True(Finds("kiminonawa", "君の名は", ("君", "きみ"), ("の", "の"), ("名", "な"), ("は", "は")));
        Assert.True(Finds("kiminonaha", "君の名は", ("君", "きみ"), ("の", "の"), ("名", "な"), ("は", "は")));
    }

    [Fact]
    public void LatinStillWorks()
    {
        Assert.True(Finds("spider man", "The Amazing Spider-Man 12"));
        Assert.True(Finds("cafe", "Café"));
    }

    [Fact]
    public void KeyMadeWhileDictionaryFailedIsMadeAgain()
    {
        lock (gate)
        {
            var calls = 0;
            SearchKey.Reader = t =>
            {
                if (calls++ == 0) throw new InvalidOperationException("not ready");
                return t == "惑星" ? [("惑星", "わくせい")] : [];
            };
            try
            {
                Assert.False(SearchQuery.AllWords("wakusei")("惑星"));
                Assert.True(SearchQuery.AllWords("wakusei")("惑星"));
            }
            finally { SearchKey.Reader = null; }
        }
    }

    [Fact]
    public void SearchOnTheUiThreadDoesNotWaitOnTheDictionary()
    {
        lock (gate)
        {
            var calls = 0;
            var canRead = false;
            SearchKey.Reader = t => { calls++; return t == "青空" ? [("青空", "あおぞら")] : []; };
            SearchKey.CanReadNow = () => canRead;
            try
            {
                // Not now: found by its letters only, and the dictionary isn't asked.
                Assert.False(SearchQuery.AllWords("aozora")("青空"));
                Assert.True(SearchQuery.AllWords("青空")("青空"));
                Assert.Equal(0, calls);
                // Once the readings are made (in the background), they are kept.
                canRead = true;
                Assert.True(SearchKey.For("青空").Readings.Count > 0);
                canRead = false;
                Assert.True(SearchQuery.AllWords("aozora")("青空"));
            }
            finally
            {
                SearchKey.Reader = null;
                SearchKey.CanReadNow = null;
            }
        }
    }

    static readonly object gate = new();

    static bool Finds(string search, string text, params (string Text, string? Reading)[] reader)
    {
        lock (gate)
        {
            var map = reader.ToList();
            SearchKey.Reader = t => t == text ? map : t == search ? map.Where(w => search.Contains(w.Text)).ToList() : [];
            try { return SearchQuery.AllWords(search)(text); }
            finally { SearchKey.Reader = null; }
        }
    }
}
