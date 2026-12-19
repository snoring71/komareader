using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class LibraryCatalogTests
{
    static LibraryBook Book(string relative) =>
        new(new ScannedBook("C:/Comics/" + relative, relative, BookFormat.Zip, 10, null), relative, null);

    readonly List<LibraryBook> books =
    [
        Book("Manga/ARIA/[天野こずえ] ARIA 第02巻.cbz"),
        Book("Manga/ARIA/[天野こずえ] ARIA 第01巻.cbz"),
        Book("Manga/Yotsuba/[あずまきよひこ] よつばと! 第01巻.cbz"),
        Book("Saga 001.cbz"),
    ];

    [Fact]
    public void SeriesGroupInReadingOrder()
    {
        var series = LibraryCatalog.Series(books);
        var aria = series.Single(g => g.Name == "ARIA");
        Assert.Equal(2, aria.Books.Count);
        Assert.Equal("1", aria.Cover!.Number?.TrimStart('0'));
        Assert.Equal("series:ARIA", aria.Section);
        Assert.Equal(2, LibraryCatalog.BooksOf(books, "series:aria").Count);
    }

    [Fact]
    public void AuthorsIncludeUnknown()
    {
        var authors = LibraryCatalog.Authors(books);
        Assert.Contains(authors, g => g.Name == "天野こずえ" && g.Books.Count == 2);
        Assert.Equal("", authors[^1].Name);
        Assert.Equal("Unknown Author", authors[^1].DisplayName);
        Assert.Single(LibraryCatalog.BooksOf(books, "author:"));
    }

    [Fact]
    public void FoldersNest()
    {
        var top = LibraryCatalog.Subfolders(books, "");
        Assert.Equal(new[] { "Manga" }, top.Select(g => g.Name));
        Assert.Equal(3, top[0].Books.Count);
        var manga = LibraryCatalog.Subfolders(books, "Manga");
        Assert.Equal(new[] { "ARIA", "Yotsuba" }, manga.Select(g => g.DisplayName));
        Assert.Equal(2, LibraryCatalog.BooksOf(books, "folder:Manga/ARIA").Count);
    }
}
