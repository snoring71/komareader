using System.Text;
using System.Text.Json.Nodes;
using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

/// <summary>Online lookup and backups, with the same answers as the iPad's LookupTests (each service's documented shape).</summary>
public class LookupTests
{
    static LookupJson Json(string text) => LookupJson.Parse(text);

    [Fact]
    public void AniListKeepsNativeTitlesAndNames()
    {
        var media = Json("""
            { "id": 30395, "siteUrl": "https://anilist.co/manga/30395", "format": "MANGA", "countryOfOrigin": "JP",
              "volumes": 12, "status": "FINISHED",
              "title": { "romaji": "ARIA", "english": "Aria", "native": "ARIA" }, "synonyms": ["アリア"],
              "startDate": { "year": 2002, "month": 1, "day": null },
              "genres": ["Slice of Life", "Sci-Fi"], "description": "Akari arrives in Neo-Venezia.<br><br>~!Spoiler!~",
              "coverImage": { "large": "https://s4.anilist.co/file/x.jpg" },
              "staff": { "edges": [
                { "role": "Story & Art", "node": { "name": { "full": "Kozue Amano", "native": "天野こずえ" } } },
                { "role": "Translator (English)", "node": { "name": { "full": "Someone", "native": null } } } ] } }
            """);
        var japanese = AniListSource.Result(media, NameStyle.Japanese)!;
        Assert.Equal("ARIA", japanese.Title);
        Assert.Equal(["天野こずえ"], japanese.Values.Writers!);
        Assert.Equal(["天野こずえ"], japanese.Values.Pencillers!);
        Assert.Equal(12, japanese.Values.Count);
        Assert.True(japanese.Values.RightToLeft);
        Assert.Equal("Akari arrives in Neo-Venezia.\n\nSpoiler", japanese.Values.Summary);
        Assert.Contains("アリア", japanese.OtherTitles);
        Assert.Equal(["Kozue Amano"], AniListSource.Result(media, NameStyle.Romaji)!.Values.Writers!);
    }

    [Fact]
    public void MangaBakaPicksTitlesByLanguage()
    {
        var answer = Json("""
            { "status": 200, "data": [ {
              "id": 1995, "state": "active", "type": "manga", "original_language": "ja",
              "titles": [
                { "language": "ja", "title": "葬送のフリーレン", "is_primary": false },
                { "language": "ja-Latn", "title": "Sousou no Frieren", "is_primary": true },
                { "language": "en", "title": "Frieren: Beyond Journey's End", "is_primary": false } ],
              "authors": ["Yamada Kanehito"], "artists": ["Abe Tsukasa"],
              "publishers": [ { "name": "Shogakukan", "type": "Original" }, { "name": "VIZ Media", "type": "English" } ],
              "genres": ["fantasy", "slice_of_life"],
              "tags_v2": [ { "id": 1, "name": "Adventure", "is_genre": true }, { "id": 2, "name": "Fantasy", "is_genre": true },
                           { "id": 3, "name": "Elves", "is_genre": false } ],
              "final_volume": null, "description": "An elf mage.",
              "published": { "start_date": "2020-04-28" },
              "cover": { "raw": { "url": "https://cdn.mangabaka.org/raw.jpg" } },
              "source": { "anilist": { "id": 118586 }, "manga_updates": { "id": "3qzxncc" } } } ],
              "pagination": { "next": null } }
            """);
        var items = MangaBakaSource.Items(answer);
        Assert.Single(items);
        var japanese = MangaBakaSource.Result(items[0], NameStyle.Japanese)!;
        Assert.Equal("葬送のフリーレン", japanese.Title);
        Assert.Equal("Shogakukan", japanese.Values.Publisher);
        Assert.Equal(["Fantasy", "Slice of Life", "Adventure"], japanese.Values.Genres!);
        Assert.Equal(2020, japanese.Values.Year);
        Assert.Equal("118586", japanese.Links["anilist"]);
        Assert.Equal("3qzxncc", japanese.Links["mangaupdates"]);
        Assert.Equal("https://cdn.mangabaka.org/raw.jpg", japanese.CoverUrl);
        Assert.Equal("Sousou no Frieren", MangaBakaSource.Result(items[0], NameStyle.Romaji)!.Title);
        var english = MangaBakaSource.Result(items[0], NameStyle.English)!;
        Assert.Equal("Frieren: Beyond Journey's End", english.Title);
        Assert.Equal("VIZ Media", english.Values.Publisher);
    }

    [Fact]
    public void MangaUpdatesReadsAuthorsAndVolumes()
    {
        var record = Json("""
            { "series_id": 55099564912, "title": "Aria", "url": "https://www.mangaupdates.com/series/abc/aria",
              "associated": [ { "title": "アリア" }, { "title": "ARIA The Masterpiece" } ],
              "description": "In the 24th century...", "type": "Manga", "year": "2002",
              "genres": [ { "genre": "Drama" }, { "genre": "Sci-fi" } ],
              "authors": [ { "name": "AMANO Kozue", "type": "Author" }, { "name": "AMANO Kozue", "type": "Artist" } ],
              "publishers": [ { "publisher_name": "Mag Garden", "type": "Original" }, { "publisher_name": "Tokyopop", "type": "English" } ],
              "status": "12 Volumes (Complete)",
              "image": { "url": { "original": "https://cdn.mangaupdates.com/image/i1.jpg" } } }
            """);
        var result = MangaUpdatesSource.Result(record, NameStyle.Japanese, null)!;
        Assert.Equal("55099564912", result.SourceId);
        Assert.Equal("アリア", result.Title);
        Assert.Equal(["AMANO Kozue"], result.Values.Writers!);
        Assert.Equal(["AMANO Kozue"], result.Values.Pencillers!);
        Assert.Equal("Mag Garden", result.Values.Publisher);
        Assert.Equal(12, result.Values.Count);
        Assert.Equal(2002, result.Values.Year);
        Assert.Equal("Tokyopop", MangaUpdatesSource.Result(record, NameStyle.English, null)!.Values.Publisher);
    }

    [Fact]
    public void GoogleBooksSplitsTheVolumeNumber()
    {
        var item = Json("""
            { "id": "abc", "volumeInfo": { "title": "ARIA 7", "authors": ["天野こずえ"], "publisher": "マッグガーデン",
              "publishedDate": "2005-01-10", "language": "ja", "infoLink": "http://books.google.com/x",
              "industryIdentifiers": [ { "type": "ISBN_10", "identifier": "4861271106" }, { "type": "ISBN_13", "identifier": "9784861271106" } ],
              "imageLinks": { "thumbnail": "http://books.google.com/t.jpg" } } }
            """);
        var result = GoogleBooksSource.Result(item)!;
        Assert.Equal("ARIA", result.Values.Series);
        Assert.Equal("7", result.Number);
        Assert.Equal("9784861271106", result.Values.Isbn);
        Assert.Equal(10, result.Values.Day);
        Assert.StartsWith("https://", result.CoverUrl);
    }

    [Fact]
    public void TextHelpers()
    {
        Assert.Equal("7", LookupText.VolumeNumber("第07巻"));
        Assert.Equal("7", LookupText.VolumeNumber("７"));
        Assert.Equal("12", LookupText.VolumeNumber("第十二巻"));
        Assert.Equal("1", LookupText.VolumeNumber("上"));
        Assert.Equal("ARIA アリア", LookupText.Halfwidth("ＡＲＩＡ　アリア"));
        Assert.True(LookupText.HasJapanese("葬送のフリーレン"));
        Assert.False(LookupText.HasJapanese("Frieren"));
        Assert.Equal("a\nb & c", LookupText.Plain("a<br>b &amp; c"));
        Assert.Equal("9784861271106", LookupText.Isbn("978-4-86127-110-6"));
        Assert.Equal(1.0, LookupText.Similarity("ARIA", "aria"));
    }

    [Fact]
    public void SeriesMatchFillsEveryVolumeAndPairsVolumes()
    {
        var series = new LookupResult
        {
            Source = LookupSource.AniList, SourceId = "30395", Url = "https://anilist.co/manga/30395", Title = "ARIA",
            Values = new OnlineValues { Series = "ARIA", Writers = ["天野こずえ"], Publisher = "Mag Garden", Year = 2002, Count = 12 },
        };
        LookupResult Volume(string number, int year, string isbn) => new()
        {
            Source = LookupSource.GoogleBooks, SourceId = "v" + number, Title = "ARIA " + number,
            Values = new OnlineValues { Series = "ARIA", Number = number, Year = year, Isbn = isbn, Publisher = "マッグガーデン" },
        };
        var volumes = new[] { Volume("1", 2002, "490192601X"), Volume("7", 2005, "9784861271106") };
        var books = new[] { new LookupMatcher.BookRef("a", "01"), new LookupMatcher.BookRef("b", "7"), new LookupMatcher.BookRef("c", "3") };
        var matches = LookupMatcher.Matches(books, series, volumes, "ARIA");
        Assert.Equal(3, matches.Count);
        Assert.Equal("490192601X", matches["a"].Values.Isbn);
        Assert.Equal(2002, matches["a"].Values.Year);
        Assert.Equal(2005, matches["b"].Values.Year);
        Assert.Equal("マッグガーデン", matches["b"].Values.Publisher);
        Assert.Null(matches["c"].Values.Year);
        Assert.Equal(12, matches["c"].Values.Count);
        Assert.Equal(LookupSource.AniList, matches["c"].Source);

        var volumeOnly = LookupMatcher.Matches(books, null, volumes, "ARIA (Blade)");
        Assert.Equal(2, volumeOnly.Count);
        Assert.Equal("ARIA (Blade)", volumeOnly["b"].Values.Series);
        Assert.Equal(LookupSource.GoogleBooks, volumeOnly["b"].Source);
    }

    [Fact]
    public void SettingsKeepEverySourceOnce()
    {
        var settings = LookupSettings.From("""{"sources":[{"source":"googlebooks","isOn":true},{"source":"ndl","isOn":true},{"source":"googlebooks","isOn":false}],"nameStyle":"romaji"}""");
        Assert.Equal((LookupSource.GoogleBooks, true), settings.Sources[0]);
        Assert.Equal(LookupSource.All.Length, settings.Sources.Count);
        Assert.Equal([LookupSource.GoogleBooks], settings.Enabled);
        Assert.Equal(NameStyle.Romaji, settings.NameStyle);
        Assert.False(settings.WriteComicInfo);
        Assert.Equal(settings.ToJson(), LookupSettings.From(settings.ToJson()).ToJson());
    }

    [Fact]
    public void NewVolumesInheritTheSeriesMatch()
    {
        var match = new Online
        {
            Source = "mangabaka", Id = "42", Url = "https://mangabaka.org/42",
            Values = new OnlineValues { Series = "アリア", Writers = ["天野こずえ"], Isbn = "123", Year = 2002 },
        };
        var removed = new Online { UpdatedAt = DateTimeOffset.UtcNow };
        var books = new (string, string, string, Online?)[]
        {
            ("1", "ARIA 第01巻", "", match), ("2", "ARIA 第02巻", "", match), ("3", "ARIA 第03巻", "", null),
            ("4", "Saga 001", "", null), ("5", "Yotsuba 01", "", match), ("6", "Yotsuba 02", "", removed), ("7", "Yotsuba 03", "", null),
        };
        var found = LookupMatcher.InheritedMatches(books, FileNameRules.Standard, DateTimeOffset.UtcNow);
        Assert.Equal(["3"], found.Keys);
        Assert.Equal("42", found["3"].Id);
        Assert.Equal("アリア", found["3"].Values!.Series);
        Assert.Null(found["3"].Values!.Isbn);
        Assert.Null(found["3"].Values!.Year);
    }
}

public class BackupTests
{
    static string Temp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "koma-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static BookRecord Record(string json) => BookRecord.Parse(Encoding.UTF8.GetBytes(json))!;

    [Fact]
    public void RestoringTakesTheBackupsGroupsAndKeepsNewerProgress()
    {
        var current = Record("""
            { "schema": 1, "bookId": "b1", "file": { "relativePath": "a.cbz", "size": 1 },
              "tags": { "value": ["new"], "updatedAt": "2026-12-10T00:00:00.000Z" },
              "rating": { "value": 4, "updatedAt": "2026-12-10T00:00:00.000Z" },
              "progress": { "pc": { "page": 30, "pageCount": 100, "finished": false, "updatedAt": "2026-12-12T00:00:00.000Z" } } }
            """);
        var backup = Record("""
            { "schema": 1, "bookId": "b1", "file": { "relativePath": "old.cbz", "size": 1 },
              "tags": { "value": ["old"], "updatedAt": "2026-12-01T00:00:00.000Z" },
              "progress": { "pc": { "page": 10, "pageCount": 100, "finished": false, "updatedAt": "2026-12-01T00:00:00.000Z" },
                            "ipad": { "page": 5, "pageCount": 100, "finished": false, "updatedAt": "2026-12-01T00:00:00.000Z" } } }
            """);
        var now = DateTimeOffset.Parse("2026-12-19T00:00:00Z");
        var restored = DataBackup.Restoring(current, backup, now);
        Assert.Equal("old", restored.Json["tags"]!["value"]![0]!.GetValue<string>());
        Assert.Equal("2026-12-19T00:00:00.000Z", restored.Json["tags"]!["updatedAt"]!.GetValue<string>());
        // No rating in the backup: cleared, dated now.
        Assert.Null(restored.Json["rating"]!["value"]);
        Assert.Equal(30, restored.Json["progress"]!["pc"]!["page"]!.GetValue<int>());
        Assert.Equal(5, restored.Json["progress"]!["ipad"]!["page"]!.GetValue<int>());
        Assert.Equal("a.cbz", restored.Json["file"]!["relativePath"]!.GetValue<string>());
    }

    [Fact]
    public void BackUpAndRestoreRoundTrip()
    {
        var data = Temp();
        var store = RecordStore.Open(data, "Comics");
        var record = Record("""
            { "schema": 1, "bookId": "b1", "file": { "relativePath": "a.cbz", "size": 1 },
              "tags": { "value": ["keep"], "updatedAt": "2026-12-01T00:00:00.000Z" } }
            """);
        AtomicFile.Write(store.RecordPath("b1"), record.Serialize());
        store.WriteCover([1, 2, 3], "b1", custom: true);
        File.WriteAllText(Path.Combine(data, "settings.json"), """{"schema":1,"groups":{}}""");
        var history = new ReadingHistoryStore(data);
        history.Save(new ReadingSession { BookId = "b1", Title = "A", Start = DateTimeOffset.Parse("2026-12-01T00:00:00Z"), End = DateTimeOffset.Parse("2026-12-01T00:10:00Z"), Seconds = 600 }, "pc", "PC");

        var backups = Temp();
        var folder = Path.Combine(backups, "Backup 1");
        var manifest = DataBackup.Make(data, folder, DateTimeOffset.UtcNow, false, "Windows PC");
        Assert.Equal(1, manifest.BookCount);
        Assert.Equal(1, DataBackup.ReadManifest(folder)!.BookCount);
        Assert.True(File.Exists(Path.Combine(folder, "Libraries", store.Info.LibraryId, "covers", "b1.custom.jpg")));
        Assert.True(Directory.EnumerateFiles(Path.Combine(folder, "History", "pc")).Any());

        // Change the tags, delete the cover, then restore.
        var changed = store.Read("b1")!;
        changed.Json["tags"] = new JsonObject { ["value"] = new JsonArray("changed"), ["updatedAt"] = "2026-12-15T00:00:00.000Z", };
        changed.Json["cover"] = new JsonObject { ["page"] = 3, ["crop"] = new JsonArray(0, 0, 1, 1), ["rotation"] = 0, ["updatedAt"] = "2026-12-15T00:00:00.000Z" };
        AtomicFile.Write(store.RecordPath("b1"), changed.Serialize());
        store.DeleteCover("b1", custom: true);
        var result = DataBackup.Restore(folder, data, DateTimeOffset.UtcNow);
        Assert.Equal(1, result.Changed);
        Assert.Equal("keep", store.Read("b1")!.Json["tags"]!["value"]![0]!.GetValue<string>());
        Assert.True(File.Exists(store.CoverPath("b1", custom: true)));
    }

    [Fact]
    public void ZipBackupRoundTrip()
    {
        var data = Temp();
        var store = RecordStore.Open(data, "Comics");
        AtomicFile.Write(store.RecordPath("b1"), Record("""{ "schema": 1, "bookId": "b1", "file": { "relativePath": "a.cbz", "size": 1 }, "rating": { "value": 5, "updatedAt": "2026-12-01T00:00:00.000Z" } }""").Serialize());
        var zip = Path.Combine(Temp(), "Backups", "Backup 1.zip");
        var scratch = Temp();
        DataBackup.MakeZip(data, zip, scratch, DateTimeOffset.UtcNow, true, "Windows PC");
        Assert.True(File.Exists(zip));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
        var manifest = DataBackup.ReadManifest(zip)!;
        Assert.True(manifest.Automatic);
        Assert.Equal(1, manifest.BookCount);
        var folder = DataBackup.Unpack(zip, scratch)!;
        Assert.NotNull(DataBackup.ReadManifest(folder));
    }

    [Fact]
    public void ImportSettingsDatesGroupsNow()
    {
        var data = Temp();
        var file = Encoding.UTF8.GetBytes("""{"schema":1,"groups":{"fileNames":{"values":{"fileNameRules":{"rules":[]}},"updatedAt":"2020-01-01T00:00:00.000Z"}}}""");
        var taken = DataBackup.ImportSettings(data, file, DateTimeOffset.Parse("2026-12-19T00:00:00Z"));
        Assert.Equal(["fileNames"], taken);
        var settings = RecordStore.ReadSettings(data)!;
        Assert.NotNull(settings.Values("fileNames"));
        Assert.Equal("2026-12-19T00:00:00.000Z", settings.Entries["fileNames"]!["updatedAt"]!.GetValue<string>());
    }
}
