using KomaReader.Core;

namespace KomaReader.Core.Tests;

public sealed class LayoutAndScanTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "komareader-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    static string Show(List<List<DisplayPage>> spreads) => string.Join(" ", spreads.Select(s => string.Join("+", s)));

    [Fact]
    public void TwoPageSpreads()
    {
        var pages = SpreadLayout.DisplayPages(7, rightToLeft: false, split: _ => false);
        // Cover alone, wide page 3 alone, the rest in pairs.
        Assert.Equal("0 1+2 3 4+5 6", Show(SpreadLayout.Spreads(pages, true, p => p == 3)));
        Assert.Equal("0 1 2 3 4 5 6", Show(SpreadLayout.Spreads(pages, false, p => p == 3)));
        // A lone page moves the pairs after it on by one; a joined page shares a screen in any layout.
        Assert.Equal("0 1 2+3 4+5 6", Show(SpreadLayout.Spreads(pages, true, _ => false, alone: new HashSet<int> { 1 })));
        Assert.Equal("0 1 2+3 4 5 6", Show(SpreadLayout.Spreads(pages, false, _ => false, joined: new HashSet<int> { 2 })));
    }

    [Fact]
    public void PageSidesFollowTheTwoPageLayout()
    {
        // Cover on the right, pairs left+right, wide page 3 both, page 4 alone on the first side.
        var sides = SpreadLayout.PageSides(6, rightToLeft: false, p => p == 3);
        Assert.Equal([PageSide.Right, PageSide.Left, PageSide.Right, PageSide.Both, PageSide.Left, PageSide.Right], sides);
        var rtl = SpreadLayout.PageSides(3, rightToLeft: true, _ => false);
        Assert.Equal([PageSide.Left, PageSide.Right, PageSide.Left], rtl);
    }

    [Fact]
    public void CropOfAWideImageKeepsTheMiddle()
    {
        var crop = new PageCrop { Left = [0.1, 0.05, 0.85, 0.9], Right = PageCrop.Mirror([0.1, 0.05, 0.85, 0.9]) };
        Assert.Equal([0.05, 0.05, 0.9, 0.9], crop.RectFor(PageSide.Both).Select(v => Math.Round(v, 6)));
        Assert.Equal([0.05, 0.05, 0.85, 0.9], crop.Right.Select(v => Math.Round(v, 6)));
        Assert.False(crop.IsNone);
    }

    [Fact]
    public void SplitHalvesShareAScreen()
    {
        var pages = SpreadLayout.DisplayPages(4, rightToLeft: true, split: p => p == 2);
        Assert.Equal("0 1 2R+2L 3", Show(SpreadLayout.Spreads(pages, true, p => p == 2)));
    }

    [Fact]
    public void ShiftMakesThePageAfterTheCoverStandAlone()
    {
        var table = SpreadLayout.Table(new PageTable { Hidden = [1], Shift = true }, 6);
        Assert.Equal([2], table.Alone.Order());
        Assert.Equal([1], table.Hidden.Order());
    }

    [Fact]
    public void ScansArchivesAndImageFolders()
    {
        void Touch(string rel) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); }
        Touch("Saga/Saga 001.cbz");
        Touch("Saga/Saga 002.CBR");
        Touch("Scans/Vol 1/001.jpg");
        Touch("Scans/Vol 1/002.png");
        Touch("Other/notes.txt");
        Touch(".hidden/x.cbz");
        Touch("__MACOSX/._a.jpg");
        var books = LibraryScanner.Scan(root).Select(b => (b.RelativePath, b.Format)).Order().ToList();
        Assert.Equal([("Saga/Saga 001.cbz", BookFormat.Zip), ("Saga/Saga 002.CBR", BookFormat.Rar), ("Scans/Vol 1", BookFormat.Folder)], books);
        Assert.True(LibraryScanner.IsPage("a/01.JPG"));
        Assert.False(LibraryScanner.IsPage("__MACOSX/01.jpg"));
    }

    [Fact]
    public void BooksMatchRecordsByPath()
    {
        var file = new ScannedBook("C:/L/Saga/Saga 001.cbz", "Saga/Saga 001.cbz", BookFormat.Zip, 1, null);
        var other = new ScannedBook("C:/L/Saga/Saga 002.cbz", "Saga/Saga 002.cbz", BookFormat.Zip, 1, null);
        var record = new BookRecord("00000000-0000-0000-0000-000000000001", new Core.FileInfo { Path = "Saga/Saga 001.cbz" })
        {
            Metadata = new Metadata { Series = "Saga", Number = "1", UpdatedAt = DateTimeOffset.UnixEpoch },
        };
        var books = LibraryBooks.Join([other, file], [record]);
        Assert.Equal(["Saga 001", "Saga 002"], books.Select(b => b.Title));
        Assert.Equal(record.BookId, books[0].BookId);
        Assert.Equal(StableId.Book("Saga/Saga 002.cbz"), books[1].BookId);
    }

    [Fact]
    public void IndexKeyGroupsLatinKanaKanjiAndSymbols()
    {
        Assert.Equal("A", IndexKey.Of("aria"));
        Assert.Equal("E", IndexKey.Of("Éclair"));
        Assert.Equal("か", IndexKey.Of("がっこう"));
        Assert.Equal("あ", IndexKey.Of("アイウエオ"));
        Assert.Equal("や", IndexKey.Of("ゃ"));
        Assert.Equal("漢", IndexKey.Of("進撃の巨人"));
        Assert.Equal("#", IndexKey.Of("20th Century Boys"));
        Assert.Equal("#", IndexKey.Of("「おかえり、パパ」"));
    }
}
