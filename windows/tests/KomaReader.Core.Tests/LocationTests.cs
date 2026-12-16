using KomaReader.Core;

namespace KomaReader.Core.Tests;

public sealed class LocationTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "komareader-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    string Touch(params string[] parts)
    {
        var path = Path.Combine([root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void FindsTheDataFolderByWhatIsInIt()
    {
        var drive = Path.Combine(root, "iCloudDrive");
        Touch("iCloudDrive", "iCloud~com~plastic-software~Booklover", "Saga", "Saga 001.cbz");
        var data = Path.Combine(drive, "iCloud~com~zach~comicreader");
        RecordStore.Open(data, "Documents");
        Assert.Equal([data], DataRootLocator.Candidates(drive));
    }

    [Fact]
    public void MatchesALibraryByItsBooksWhenTheNameDiffers()
    {
        var data = Path.Combine(root, "data");
        // The iPad picked Booklover's iCloud folder, which it names "Documents".
        var ipad = RecordStore.Open(data, "Documents");
        foreach (var path in new[] { "Saga/Saga 001.cbz", "Saga/Saga 002.cbz", "ARIA/ARIA 第07巻.rar" })
            ipad.Write(new BookRecord(StableId.Book(path), new Core.FileInfo { Path = path }));
        // Another library with the PC folder's own name but none of its books.
        RecordStore.Open(data, "Other").Write(new BookRecord(StableId.Book("x.cbz"), new Core.FileInfo { Path = "x.cbz" }));

        var folder = Path.Combine(root, "iCloud~com~plastic-software~Booklover");
        Touch("iCloud~com~plastic-software~Booklover", "Saga", "Saga 001.cbz");
        Touch("iCloud~com~plastic-software~Booklover", "Saga", "Saga 002.cbz");
        Touch("iCloud~com~plastic-software~Booklover", "ARIA", "ARIA 第07巻.rar");

        var match = LibraryMatcher.Match(data, folder);
        Assert.Equal("Documents", match?.FolderName);
        Assert.Equal(ipad.Root, RecordStore.Open(data, match!.FolderName, match.SourceKey).Root);
    }

    [Fact]
    public void NoMatchMeansANewLibrary()
    {
        var data = Path.Combine(root, "data");
        RecordStore.Open(data, "Comics").Write(new BookRecord(StableId.Book("a.cbz"), new Core.FileInfo { Path = "a.cbz" }));
        Touch("Elsewhere", "b.cbz");
        Assert.Null(LibraryMatcher.Match(data, Path.Combine(root, "Elsewhere")));
    }
}
