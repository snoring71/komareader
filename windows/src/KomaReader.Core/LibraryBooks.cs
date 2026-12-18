using System.Text;

namespace KomaReader.Core;

/// <summary>A book in the library: its file and its synced record, if it has one yet.</summary>
public sealed class LibraryBook(ScannedBook file, string bookId, BookRecord? record)
{
    public ScannedBook File { get; } = file;
    public string BookId { get; } = bookId;
    public BookRecord? Record { get; set; } = record;

    /// <summary>What the library shows under the cover: the file name, as on the iPad.</summary>
    public string Title => File.Title;

    public (string Device, Progress Progress)? Latest => Record?.LatestProgress;

    public bool IsFinished => Latest?.Progress.Finished == true;

    /// <summary>Opened and not finished.</summary>
    public bool IsInProgress => Latest is { Progress.Finished: false };

    /// <summary>How far through the book, 0 to 1.</summary>
    public double Fraction => Latest is { } l && l.Progress.PageCount > 1
        ? l.Progress.Finished ? 1 : Math.Clamp((double)l.Progress.Page / (l.Progress.PageCount - 1), 0, 1)
        : 0;

    public bool IsFavorite => Record?.Flags?.Favorite == true;

    public bool IsBookmarked => Record?.Flags?.Bookmarked == true;

    public bool HasBookmarks => IsBookmarked || Record?.PageBookmarks?.Pages.Count > 0;

    public IReadOnlyList<string> Tags => (IReadOnlyList<string>?)Record?.Tags?.Value ?? Array.Empty<string>();

    public int? Rating => Record?.Rating?.Value;

    public string? Series => Record?.Metadata?.Series ?? Record?.Online?.Values?.Series;

    public string? Author => Record?.Metadata?.Writers?.FirstOrDefault() ?? Record?.Online?.Values?.Writers?.FirstOrDefault();

    public string? Publisher => Record?.Metadata?.Publisher ?? Record?.Online?.Values?.Publisher;

    public int? PageCount => Latest?.Progress.PageCount;

    public DateTimeOffset? LastReadAt => Latest?.Progress.UpdatedAt;

    public string IndexLetter => IndexKey.Of(Title);
}

public static class LibraryBooks
{
    /// <summary>
    /// Pairs the books found in the folder with their records by path. A book with no record yet
    /// gets the id worked out from its path, so the record this PC writes later matches the one
    /// another device would write.
    /// </summary>
    public static List<LibraryBook> Join(IEnumerable<ScannedBook> files, IEnumerable<BookRecord> records)
    {
        var byPath = new Dictionary<string, BookRecord>();
        foreach (var record in records)
        {
            if (record.IsRemoved) continue;
            var key = record.File.Path.Normalize(NormalizationForm.FormC);
            // Several records for one path (sizes disagree): prefer the worked-out id.
            if (!byPath.TryGetValue(key, out var existing) || record.BookId == StableId.Book(key)) byPath[key] = record;
            else if (existing.BookId != StableId.Book(key) && string.CompareOrdinal(record.BookId, existing.BookId) < 0) byPath[key] = record;
        }
        return files.Select(file => byPath.TryGetValue(file.RelativePath, out var record)
                ? new LibraryBook(file, record.BookId, record)
                : new LibraryBook(file, StableId.Book(file.RelativePath), null))
            .NaturallySorted(b => b.Title);
    }

    /// <summary>A record for <paramref name="book"/> to write this PC's changes into.</summary>
    public static BookRecord RecordFor(LibraryBook book) =>
        book.Record?.Clone() ?? new BookRecord(book.BookId, new FileInfo
        {
            Path = book.File.RelativePath, Size = book.File.Size, Modified = book.File.Modified,
        });
}
