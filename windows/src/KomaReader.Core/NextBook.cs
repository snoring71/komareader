namespace KomaReader.Core;

/// <summary>
/// Where a book was opened from: the books of that grid or reading list, in the order shown.
/// The same as the iPad's ReadingContext. <paramref name="ListName"/> is set for a reading list only.
/// </summary>
public sealed record ReadingContext(string? ListName, IReadOnlyList<LibraryBook> Books);

/// <summary>What the reader offers after the last page.</summary>
/// <param name="Heading">"Next in Holiday", "Next in Starfall" or "Up Next".</param>
public sealed record NextBook(LibraryBook Book, string Heading)
{
    /// <summary>
    /// The book after <paramref name="current"/> where it was opened from: the next one in that
    /// grid or reading list, whatever series it is in, else (opened from anywhere else) the next
    /// volume of its own series. Null after the last one. The same as the iPad's nextBook(after:).
    /// </summary>
    /// <param name="library">The library's books as they are now; books that have left it are skipped.</param>
    public static NextBook? After(LibraryBook current, ReadingContext? context, IReadOnlyCollection<LibraryBook> library)
    {
        if (context is not null && IndexOf(context.Books, current) is var at and >= 0)
        {
            foreach (var candidate in context.Books.Skip(at + 1))
            {
                if (IsSame(candidate, current)) continue;
                // Books are replaced when the library reloads, so the copy it has now.
                if (library.FirstOrDefault(b => IsSame(b, candidate)) is { } next)
                    return new NextBook(next, HeadingFor(next, current, context.ListName));
            }
            return null;
        }
        var series = LibraryCatalog.InReadingOrder(library.Where(b => InSameSeries(b, current)));
        var index = IndexOf(series, current);
        return index >= 0 && index + 1 < series.Count
            ? new NextBook(series[index + 1], HeadingFor(series[index + 1], current, null))
            : null;
    }

    static string HeadingFor(LibraryBook next, LibraryBook current, string? listName) =>
        listName is not null ? $"Next in {listName}"
        : next.Series.Length > 0 && InSameSeries(next, current) ? $"Next in {next.Series}"
        : "Up Next";

    static bool InSameSeries(LibraryBook a, LibraryBook b) => string.Equals(a.Series, b.Series, StringComparison.OrdinalIgnoreCase);

    /// <summary>The same book of the same library: All Libraries can show one book from two of them.</summary>
    static bool IsSame(LibraryBook a, LibraryBook b) => a.BookId == b.BookId && ReferenceEquals(a.Owner, b.Owner);

    static int IndexOf(IReadOnlyList<LibraryBook> books, LibraryBook book)
    {
        for (var i = 0; i < books.Count; i++)
            if (IsSame(books[i], book)) return i;
        return -1;
    }
}
