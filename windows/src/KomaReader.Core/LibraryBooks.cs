using System.Text;

namespace KomaReader.Core;

/// <summary>A book in the library: its file and its synced record, if it has one yet.</summary>
public sealed class LibraryBook(ScannedBook file, string bookId, BookRecord? record)
{
    public ScannedBook File { get; } = file;
    public string BookId { get; } = bookId;

    /// <summary>The library the book belongs to (set by the app), so All Libraries can send each change to the right one.</summary>
    public object? Owner { get; set; }

    /// <summary>In All Libraries, the library's name, put before the book's folder so each library's folders stay apart.</summary>
    public string? FolderPrefix { get; set; }

    /// <summary>The folder the library files the book under: its folder in the library, after the library's name in All Libraries.</summary>
    public string FolderPath => FolderPrefix is not { } prefix ? File.Folder : File.Folder.Length == 0 ? prefix : $"{prefix}/{File.Folder}";
    BookRecord? current = record;

    /// <summary>The synced record. Setting it (every change does) clears the values read from it.</summary>
    public BookRecord? Record
    {
        get => current;
        set { current = value; state = null; }
    }

    /// <summary>
    /// The record's values the library reads over and over (status, flags, tags), read from its
    /// JSON once per record rather than on every access: sorting, counting and filtering
    /// thousands of books otherwise parses the same JSON many times over.
    /// </summary>
    sealed record State((string Device, Progress Progress)? Latest, bool Favorite, bool Bookmarked, bool HasPageBookmarks,
        IReadOnlyList<string> Tags, int? Rating);

    State? state;

    State Read()
    {
        if (state is { } cached) return cached;
        var r = current;
        var flags = r?.Flags;
        var made = new State(r?.LatestProgress, flags?.Favorite == true, flags?.Bookmarked == true,
            r?.PageBookmarks?.Pages.Count > 0, (IReadOnlyList<string>?)r?.Tags?.Value ?? Array.Empty<string>(), r?.Rating?.Value);
        state = made;
        return made;
    }

    /// <summary>What the library shows under the cover: the file name, as on the iPad.</summary>
    public string Title => File.Title;

    public (string Device, Progress Progress)? Latest => Read().Latest;

    public bool IsFinished => Latest?.Progress.Finished == true;

    /// <summary>Opened and not finished.</summary>
    public bool IsInProgress => Latest is { Progress.Finished: false };

    /// <summary>How far through the book, 0 to 1.</summary>
    public double Fraction => Latest is { } l && l.Progress.PageCount > 1
        ? l.Progress.Finished ? 1 : Math.Clamp((double)l.Progress.Page / (l.Progress.PageCount - 1), 0, 1)
        : 0;

    public bool IsFavorite => Read().Favorite;

    public bool IsBookmarked => Read().Bookmarked;

    public bool HasBookmarks => IsBookmarked || Read().HasPageBookmarks;

    public IReadOnlyList<string> Tags => Read().Tags;

    public int? Rating => Read().Rating;

    /// <summary>
    /// The file name rules books are read with (settings.json › fileNames), the same for every
    /// book. Set by the app when the shared settings load.
    /// </summary>
    public static FileNameRules NameRules { get; set; } = FileNameRules.Standard;

    (BookRecord? Record, FileNameRules Rules, BookInfo Info)? info;

    /// <summary>
    /// What the library files the book under, as the iPad works it out: the user's edits, else
    /// the online match, else what the file name says (the iPad also reads ComicInfo.xml,
    /// which this PC doesn't yet).
    /// </summary>
    public BookInfo Info
    {
        get
        {
            if (info is { } cached && ReferenceEquals(cached.Record, Record) && ReferenceEquals(cached.Rules, NameRules)) return cached.Info;
            var made = BookInfo.Make(File.Title, File.Folder, Record, NameRules);
            info = (Record, NameRules, made);
            return made;
        }
    }

    /// <summary>The series name (the title when nothing names one).</summary>
    public string Series => Info.Series;

    public string? Number => Info.Number;

    public IReadOnlyList<string> Authors => Info.Authors;

    /// <summary>All the authors, comma-separated, or null.</summary>
    public string? Author => Info.Authors.Count == 0 ? null : string.Join(", ", Info.Authors);

    public string? Publisher => Info.Publisher;

    public int? Year => Info.Year;

    /// <summary>"Series 3", or the title when the book has no number.</summary>
    public string DisplayTitle => Number is { Length: > 0 } n ? $"{Series} {n}" : Title;

    /// <summary>The book's status as the iPad files it.</summary>
    public string Status => IsFinished ? "read" : Latest is not null ? "reading" : "unread";

    /// <summary>When it was finished, if it is Read.</summary>
    public DateTimeOffset? FinishedAt => IsFinished ? LastReadAt : null;

    public int? PageCount => Latest?.Progress.PageCount;

    public DateTimeOffset? LastReadAt => Latest?.Progress.UpdatedAt;

    public string IndexLetter => IndexKey.Of(Title);
}

/// <summary>A book's data as the library shows it (the iPad's <c>Book.info</c>).</summary>
public sealed class BookInfo
{
    public string Series { get; init; } = "";
    public string? Number { get; init; }
    public string? Title { get; init; }
    public IReadOnlyList<string> Authors { get; init; } = [];
    public IReadOnlyList<string> Creators { get; init; } = [];
    public string? Publisher { get; init; }
    public string? Imprint { get; init; }
    public int? Year { get; init; }
    public int? Month { get; init; }
    public int? Day { get; init; }
    public string? Language { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> OnlineTags { get; init; } = [];

    public static BookInfo Make(string title, string folder, BookRecord? record, FileNameRules rules)
    {
        var name = FileNameReader.Read(title, folder, rules);
        var online = record?.Online?.Values;
        var mine = record?.Metadata;
        static string? Text(params string?[] values) =>
            values.Select(v => v?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        static List<string>? List(params List<string>?[] values) => values.FirstOrDefault(v => v is { Count: > 0 });
        var writers = List(mine?.Writers, online?.Writers, name.Writers);
        var pencillers = List(mine?.Pencillers, online?.Pencillers);
        var authors = writers is { Count: > 0 } ? writers : pencillers ?? [];
        var creators = new List<string>();
        foreach (var list in new[] { writers, pencillers, List(mine?.Inkers, online?.Inkers), List(mine?.Colorists, online?.Colorists),
                     List(mine?.Letterers, online?.Letterers), List(mine?.CoverArtists, online?.CoverArtists),
                     List(mine?.Editors, online?.Editors), List(mine?.Translators, online?.Translators) })
            if (list is not null) creators.AddRange(list);
        return new BookInfo
        {
            Series = Text(mine?.Series, online?.Series, name.Series) ?? title,
            Number = Text(mine?.Number, online?.Number, name.Number),
            Title = Text(mine?.Title, online?.Title),
            Authors = authors.Select(a => a.Trim()).Where(a => a.Length > 0).ToList(),
            Creators = creators,
            Publisher = Text(mine?.Publisher, online?.Publisher, name.Publisher),
            Imprint = Text(mine?.Imprint, online?.Imprint),
            Year = mine?.Year ?? online?.Year ?? name.Year,
            Month = mine?.Month ?? online?.Month,
            Day = mine?.Day ?? online?.Day,
            Language = Text(mine?.Language, online?.Language),
            Genres = List(mine?.Genres, online?.Genres) ?? [],
            OnlineTags = online?.Tags ?? [],
        };
    }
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
