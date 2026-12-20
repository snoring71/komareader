using System.Globalization;

namespace KomaReader.Core;

/// <summary>A series, author, publisher or folder and its books, as a tile in the library.</summary>
public sealed class BookGroup(string kind, string name, IReadOnlyList<LibraryBook> books)
{
    /// <summary>"series", "author", "publisher" or "folder".</summary>
    public string Kind { get; } = kind;
    /// <summary>The name shown ("" for books with no author or publisher); a folder's path for folders.</summary>
    public string Name { get; } = name;
    /// <summary>The books, in reading order; for a folder, every book under it.</summary>
    public IReadOnlyList<LibraryBook> Books { get; } = books;

    /// <summary>The library section that shows the group's books, such as "series:ARIA".</summary>
    public string Section => Kind + ":" + Name;

    public string DisplayName => Kind switch
    {
        "folder" => Name.Contains('/') ? Name[(Name.LastIndexOf('/') + 1)..] : Name,
        "author" when Name.Length == 0 => "Unknown Author",
        "publisher" when Name.Length == 0 => "Unknown Publisher",
        _ => Name.Length == 0 ? "Unknown" : Name,
    };

    /// <summary>The book whose cover stands for the group: the first in reading order.</summary>
    public LibraryBook? Cover => Books.Count > 0 ? Books[0] : null;

    /// <summary>The average rating of the rated books, as the iPad shows it under a series.</summary>
    public double? AverageRating
    {
        get
        {
            var rated = Books.Select(b => b.Rating).OfType<int>().Where(r => r > 0).ToList();
            return rated.Count == 0 ? null : rated.Average();
        }
    }
}

/// <summary>
/// Series, authors, publishers and folders, worked out from the books the same way as the
/// iPad's catalog (SeriesGroup.groups, FolderInfo.tree).
/// </summary>
public static class LibraryCatalog
{
    /// <summary>A series' volumes in reading order: by number, then by title.</summary>
    public static List<LibraryBook> InReadingOrder(IEnumerable<LibraryBook> books) =>
        books.OrderBy(b => double.TryParse(b.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.MaxValue)
            .ThenBy(b => b.Title, NaturalSortKey.Comparer).ToList();

    static List<BookGroup> Groups(string kind, IEnumerable<LibraryBook> books, Func<LibraryBook, IEnumerable<string>> names)
    {
        var members = new Dictionary<string, (string Name, List<LibraryBook> Books)>();
        foreach (var book in books)
        {
            var any = false;
            foreach (var raw in names(book))
            {
                var name = raw.Trim();
                if (name.Length == 0) continue;
                any = true;
                Add(name);
            }
            if (!any && kind != "series") Add("");

            void Add(string name)
            {
                var key = name.ToLowerInvariant();
                if (!members.TryGetValue(key, out var entry)) members[key] = entry = (name, new List<LibraryBook>());
                if (!entry.Books.Contains(book)) entry.Books.Add(book);
            }
        }
        return members.Values
            .Select(m => new BookGroup(kind, m.Name, InReadingOrder(m.Books)))
            // Unknown last, the rest by name.
            .OrderBy(g => g.Name.Length == 0 ? 1 : 0)
            .ThenBy(g => g.Name, NaturalSortKey.Comparer)
            .ToList();
    }

    public static List<BookGroup> Series(IEnumerable<LibraryBook> books) =>
        Groups("series", books, b => new[] { b.Series });

    public static List<BookGroup> Authors(IEnumerable<LibraryBook> books) => Groups("author", books, b => b.Authors);

    public static List<BookGroup> Publishers(IEnumerable<LibraryBook> books) =>
        Groups("publisher", books, b => b.Publisher is { } p ? new[] { p } : Array.Empty<string>());

    /// <summary>The books of one group, such as "series:ARIA", "author:" (none) or "folder:Manga/ARIA".</summary>
    public static List<LibraryBook> BooksOf(IEnumerable<LibraryBook> books, string section)
    {
        var colon = section.IndexOf(':');
        if (colon < 0) return [];
        var kind = section[..colon];
        var name = section[(colon + 1)..];
        IEnumerable<LibraryBook> found = kind switch
        {
            "series" => books.Where(b => string.Equals(b.Series, name, StringComparison.OrdinalIgnoreCase)),
            "author" => name.Length == 0
                ? books.Where(b => b.Authors.Count == 0)
                : books.Where(b => b.Authors.Any(a => string.Equals(a.Trim(), name, StringComparison.OrdinalIgnoreCase))),
            "publisher" => name.Length == 0
                ? books.Where(b => string.IsNullOrWhiteSpace(b.Publisher))
                : books.Where(b => string.Equals(b.Publisher?.Trim(), name, StringComparison.OrdinalIgnoreCase)),
            "folder" => books.Where(b => b.File.Folder == name),
            _ => [],
        };
        return InReadingOrder(found);
    }

    /// <summary>
    /// The folders right inside <paramref name="path"/> ("" for the top of the library), each
    /// with every book under it, sorted by name.
    /// </summary>
    public static List<BookGroup> Subfolders(IEnumerable<LibraryBook> books, string path)
    {
        var prefix = path.Length == 0 ? "" : path + "/";
        var folders = new Dictionary<string, List<LibraryBook>>(StringComparer.Ordinal);
        foreach (var book in books)
        {
            var folder = book.File.Folder;
            if (folder.Length == 0 || !folder.StartsWith(prefix, StringComparison.Ordinal) || folder.Length == prefix.Length) continue;
            var rest = folder[prefix.Length..];
            var slash = rest.IndexOf('/');
            var child = prefix + (slash < 0 ? rest : rest[..slash]);
            if (!folders.TryGetValue(child, out var list)) folders[child] = list = [];
            list.Add(book);
        }
        return folders
            .Select(f => new BookGroup("folder", f.Key, f.Value.OrderBy(b => b.File.RelativePath, NaturalSortKey.Comparer).ToList()))
            .OrderBy(g => g.DisplayName, NaturalSortKey.Comparer)
            .ToList();
    }
}

