using System.Text;
using System.Text.Json.Nodes;
using KomaReader.Core;

namespace KomaReader.Core.Tests;

public sealed class RecordStoreTests : IDisposable
{
    readonly string dataRoot = Path.Combine(Path.GetTempPath(), "komareader-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dataRoot, recursive: true); } catch (IOException) { }
    }

    static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
    static DateTimeOffset At(int seconds) => T0.AddSeconds(seconds);

    static BookRecord Book(string path, string? id = null, long? size = 100) =>
        new(id ?? StableId.Book(path), new Core.FileInfo { Path = path, Size = size });

    [Fact]
    public void NewLibraryUsesWorkedOutId()
    {
        var store = RecordStore.Open(dataRoot, "Comics", now: T0);
        Assert.Equal("20E7415A-EB37-81FE-87FB-C83F1AF87C00", store.Info.LibraryId);
        Assert.True(File.Exists(Path.Combine(store.Root, "library.json")));
        // Opening again finds the same folder.
        Assert.Equal(store.Root, RecordStore.Open(dataRoot, "Comics").Root);
    }

    [Fact]
    public void DuplicateLibrariesFoldIntoTheWorkedOutOne()
    {
        // A library made earlier with a random id, holding a favorite.
        var oldDir = Path.Combine(dataRoot, "Libraries", "00000000-0000-0000-0000-000000000001");
        var old = new RecordStore(oldDir, new LibraryInfo { LibraryId = "00000000-0000-0000-0000-000000000001", FolderName = "Comics", CreatedAt = T0 });
        AtomicFile.Write(Path.Combine(oldDir, "library.json"), old.Info.Serialize());
        var book = Book("Saga/Saga 001.cbz");
        book.Flags = new Flags { Favorite = true, UpdatedAt = At(10) };
        old.Write(book);
        old.WriteCover([1, 2, 3], book.BookId);

        var preferredDir = Path.Combine(dataRoot, "Libraries", StableId.Library("Comics"));
        var preferred = new RecordStore(preferredDir, new LibraryInfo { LibraryId = StableId.Library("Comics"), FolderName = "Comics", CreatedAt = T0 });
        AtomicFile.Write(Path.Combine(preferredDir, "library.json"), preferred.Info.Serialize());

        var store = RecordStore.Open(dataRoot, "Comics");
        Assert.Equal(StableId.Library("Comics"), store.Info.LibraryId);
        Assert.True(store.Read(book.BookId)?.Flags?.Favorite);
        Assert.NotNull(store.ExistingCoverPath(book.BookId));
    }

    [Fact]
    public void WritesMergeWithDiskAndSkipWhenNothingChanged()
    {
        var store = RecordStore.Open(dataRoot, "Comics");
        var ipad = Book("a.cbz");
        ipad.SetProgress("ipad-1", new Progress { Page = 5, PageCount = 10, UpdatedAt = At(10) });
        store.Write(ipad);

        var pc = Book("a.cbz");
        pc.SetProgress("windows-1", new Progress { Page = 2, PageCount = 10, UpdatedAt = At(20) });
        var merged = store.Write(pc);
        Assert.Equal(2, merged.Progress.Count);
        Assert.Equal("windows-1", merged.LatestProgress?.Device);

        var path = store.RecordPath(pc.BookId);
        var before = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, before.AddMinutes(-5));
        store.Write(pc);
        Assert.Equal(before.AddMinutes(-5), File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void UnknownKeysSurviveTypedEdits()
    {
        var store = RecordStore.Open(dataRoot, "Comics");
        var id = StableId.Book("a.cbz");
        File.WriteAllText(store.RecordPath(id), $$"""
            { "schema": 1, "bookId": "{{id}}", "file": { "path": "a.cbz", "hash": "x" },
              "readerOptions": { "fit": "width", "futureOption": 7, "updatedAt": "2026-12-01T00:00:01.000Z" },
              "futureGroup": { "a": 1, "updatedAt": "2026-12-01T00:00:01.000Z" },
              "progress": {} }
            """);
        var record = store.Read(id)!;
        var options = record.ReaderOptions!;
        options.Direction = "rtl";
        options.UpdatedAt = At(30);
        record.ReaderOptions = options;
        store.Write(record);

        var json = SyncJson.Parse(File.ReadAllBytes(store.RecordPath(id)))!;
        Assert.Equal(7, json["readerOptions"]!["futureOption"]!.GetValue<int>());
        Assert.Equal("rtl", json["readerOptions"]!["direction"]!.GetValue<string>());
        Assert.Equal("width", json["readerOptions"]!["fit"]!.GetValue<string>());
        Assert.Equal(1, json["futureGroup"]!["a"]!.GetValue<int>());
        Assert.Equal("x", json["file"]!["hash"]!.GetValue<string>());
        Assert.Equal("2026-12-01T00:00:30.000Z", json["readerOptions"]!["updatedAt"]!.GetValue<string>());
    }

    [Fact]
    public void ConflictCopiesAreFoldedIn()
    {
        var store = RecordStore.Open(dataRoot, "Comics");
        var mine = Book("a.cbz");
        mine.Flags = new Flags { Favorite = true, UpdatedAt = At(10) };
        store.Write(mine);
        var theirs = Book("a.cbz");
        theirs.Tags = new TagsGroup { Value = ["sci-fi"], UpdatedAt = At(20) };
        var copy = Path.Combine(store.BooksDirectory, $"{mine.BookId} 2.json");
        File.WriteAllBytes(copy, theirs.Serialize());

        var records = store.AllRecords();
        var record = Assert.Single(records);
        Assert.True(record.Flags?.Favorite);
        Assert.Equal(["sci-fi"], record.Tags?.Value);
        Assert.False(File.Exists(copy));

        store.UpdateTagList(t => t.Add("Sci-Fi", At(1)));
        var tagCopy = new TagList();
        tagCopy.Add("Old", At(2));
        File.WriteAllBytes(Path.Combine(store.Root, "tags (1).json"), tagCopy.Serialize());
        var tags = store.ReadTagList();
        Assert.Equal(["Old", "Sci-Fi"], tags.Names.Order());
        Assert.Empty(RecordStore.ConflictCopies(store.TagListPath));
    }

    [Fact]
    public void RecordsForTheSameFileAreConsolidated()
    {
        var store = RecordStore.Open(dataRoot, "Comics");
        var random = Book("a.cbz", id: "00000000-0000-0000-0000-0000000000AA");
        random.Flags = new Flags { Favorite = true, UpdatedAt = At(10) };
        store.Write(random);
        store.WriteCover([9], random.BookId, custom: true);
        var worked = Book("a.cbz");
        worked.SetProgress("ipad-1", new Progress { Page = 3, PageCount = 9, UpdatedAt = At(5) });
        store.Write(worked);
        // Same path, different size: left alone.
        store.Write(Book("a.cbz", id: "00000000-0000-0000-0000-0000000000BB", size: 5));

        var records = store.ConsolidatedRecords();
        Assert.Equal(2, records.Count);
        var kept = records.Single(r => r.BookId == worked.BookId);
        Assert.True(kept.Flags?.Favorite);
        Assert.Equal(3, kept.LatestProgress?.Progress.Page);
        Assert.False(File.Exists(store.RecordPath(random.BookId)));
        Assert.True(File.Exists(store.CoverPath(worked.BookId, custom: true)));
    }

    [Fact]
    public void RecordCacheNoticesChanges()
    {
        var store = RecordStore.Open(dataRoot, "Comics");
        store.Write(Book("a.cbz"));
        Assert.Single(store.AllRecords());
        var other = Book("a.cbz");
        other.Rating = new Rating { Value = 5, UpdatedAt = At(1) };
        // Another device's write arrives (a different size, so the cache sees it).
        File.WriteAllBytes(store.RecordPath(other.BookId), other.Serialize());
        Assert.Equal(5, store.AllRecords().Single().Rating?.Value);
    }

    [Fact]
    public void RemovalAndReset()
    {
        var record = Book("a.cbz");
        record.SetProgress("ipad-1", new Progress { Page = 4, PageCount = 9, UpdatedAt = At(10) });
        record.ResetProgress(At(20));
        Assert.Null(record.LatestProgress);
        Assert.True(record.WasReset(At(5)));
        record.Removed = new Dated { UpdatedAt = At(30) };
        Assert.True(record.IsRemoved);
        record.Flags = new Flags { Favorite = true, UpdatedAt = At(40) };
        Assert.False(record.IsRemoved);
    }

    [Fact]
    public void HandOffOffersFurthestOtherDevice()
    {
        var record = Book("a.cbz");
        record.SetProgress("ipad-1", new Progress { Page = 12, PageCount = 30, UpdatedAt = At(10) });
        record.SetProgress("iphone-1", new Progress { Page = 8, PageCount = 30, UpdatedAt = At(20) });
        record.SetProgress("windows-1", new Progress { Page = 3, PageCount = 30, UpdatedAt = At(30) });
        Assert.Equal("ipad-1", record.HandOff("windows-1", 3)?.Device);
        Assert.Null(record.HandOff("windows-1", 12));
    }

    [Fact]
    public void StalePositionDoesNotUndoAnotherDevicesFinish()
    {
        var phone = Book("s.cbz");
        phone.SetProgress("iphone-1", new Progress { Page = 15, PageCount = 20, UpdatedAt = At(10) });
        var ipad = BookRecord.Parse(Encoding.UTF8.GetBytes(phone.Json.ToJsonString()))!;
        Assert.False(ipad.SetProgress("ipad-1", 19, 20, finished: true, At(20)));
        // The phone reopens at its old page before the iPad's copy arrives.
        Assert.False(phone.SetProgress("iphone-1", 15, 20, finished: false, At(30)));
        foreach (var merged in new[] { phone.Merged(ipad), ipad.Merged(phone) })
        {
            Assert.Equal("ipad-1", merged.LatestProgress?.Device);
            Assert.True(merged.LatestProgress?.Progress.Finished);
            Assert.Equal(At(30), merged.ProgressDate);
        }
        // Reading on once the finish is there keeps the book finished.
        var later = phone.Merged(ipad);
        Assert.True(later.SetProgress("iphone-1", 16, 20, finished: false, At(40)));
        Assert.True(later.LatestProgress?.Progress.Finished);
        // Reading again on purpose wins.
        Assert.False(later.SetProgress("windows-1", 2, 20, finished: false, At(50), readAgain: true));
        Assert.Equal("windows-1", later.LatestProgress?.Device);
        Assert.False(later.LatestProgress?.Progress.Finished);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var changes = new SyncedSettings();
        changes.SetGroup("reading", new JsonObject { ["showCoverIntro"] = true }, At(10));
        RecordStore.WriteSettings(dataRoot, changes);
        var read = RecordStore.ReadSettings(dataRoot)!;
        Assert.True(read.Values("reading")!["showCoverIntro"]!.GetValue<bool>());
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dataRoot, "settings.json")));
        Assert.Contains("\"updatedAt\": \"2026-12-01T00:00:10.000Z\"", text);
    }

    [Fact]
    public void MetadataAlwaysWritesWriters()
    {
        var record = Book("a.cbz");
        record.Metadata = new Metadata { Series = "Saga", Year = 2012, UpdatedAt = At(1) };
        var json = record.Json["metadata"]!.AsObject();
        Assert.Equal("[]", json["writers"]!.ToJsonString());
        Assert.Equal("Saga", json["series"]!.GetValue<string>());
        Assert.False(json.ContainsKey("title"));
        Assert.Equal("Saga", record.Metadata!.Series);
    }

    [Fact]
    public void DeviceIdIsKept()
    {
        var file = Path.Combine(dataRoot, "device-id");
        var id = DeviceIdentity.Current(file);
        Assert.StartsWith("windows-", id);
        Assert.Equal(id, DeviceIdentity.Current(file));
        Assert.Equal("Windows", DeviceIdentity.DisplayName(id));
    }
}
