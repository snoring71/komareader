using KomaReader.Core;
using Xunit;

namespace KomaReader.Core.Tests;

public class NextBookTests
{
    static LibraryBook Book(string relative, object? owner = null) =>
        new(new ScannedBook("C:/Comics/" + relative, relative, BookFormat.Zip, 10, null), relative, null) { Owner = owner };

    static readonly LibraryBook Aria1 = Book("A/ARIA 第01巻.cbz");
    static readonly LibraryBook Aria2 = Book("B/ARIA 第02巻.cbz");
    static readonly LibraryBook Aria10 = Book("A/ARIA 第10巻.cbz");
    static readonly LibraryBook Saga1 = Book("A/Saga 第01巻.cbz");
    static readonly LibraryBook[] Library = [Aria10, Saga1, Aria2, Aria1];

    [Fact]
    public void FollowsTheGridItWasOpenedFrom()
    {
        var grid = new ReadingContext(null, [Aria10, Aria2, Saga1]);
        var next = NextBook.After(Aria10, grid, Library);
        Assert.Same(Aria2, next!.Book);
        Assert.Equal("Next in ARIA", next.Heading);
        // On to another series.
        next = NextBook.After(Aria2, grid, Library);
        Assert.Same(Saga1, next!.Book);
        Assert.Equal("Up Next", next.Heading);
        // Nothing after the last one, even with more volumes in the series.
        Assert.Null(NextBook.After(Saga1, grid, Library));
    }

    [Fact]
    public void NamesTheReadingList()
    {
        var next = NextBook.After(Aria1, new ReadingContext("Holiday", [Aria1, Saga1]), Library);
        Assert.Same(Saga1, next!.Book);
        Assert.Equal("Next in Holiday", next.Heading);
    }

    [Fact]
    public void FollowsTheSeriesAcrossFoldersOtherwise()
    {
        Assert.Same(Aria2, NextBook.After(Aria1, null, Library)!.Book);
        var next = NextBook.After(Aria2, null, Library);
        Assert.Same(Aria10, next!.Book);
        Assert.Equal("Next in ARIA", next.Heading);
        Assert.Null(NextBook.After(Aria10, null, Library));
        // A grid the book isn't in says nothing about what comes next.
        Assert.Same(Aria2, NextBook.After(Aria1, new ReadingContext(null, [Saga1]), Library)!.Book);
    }

    [Fact]
    public void SkipsBooksThatLeftAndReturnsTheCurrentCopy()
    {
        var grid = new ReadingContext(null, [Aria1, Aria2, Saga1]);
        var reloaded = Book("A/Saga 第01巻.cbz");
        Assert.Same(reloaded, NextBook.After(Aria1, grid, [Aria1, reloaded])!.Book);
    }

    [Fact]
    public void KeepsTheSameBookInTwoLibrariesApart()
    {
        object pc = new(), nas = new();
        LibraryBook a = Book("ARIA 第01巻.cbz", pc), b = Book("ARIA 第01巻.cbz", nas), last = Book("Saga 第01巻.cbz", nas);
        var grid = new ReadingContext(null, [a, b, last]);
        Assert.Same(b, NextBook.After(a, grid, [a, b, last])!.Book);
        Assert.Same(last, NextBook.After(b, grid, [a, b, last])!.Book);
    }
}
