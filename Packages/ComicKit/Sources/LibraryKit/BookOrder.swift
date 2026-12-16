import ComicCore

/// A book's sort keys for series and volume order, made once per book.
///
/// Sorting by comparing strings in natural order makes two `NaturalSortKey`s for every
/// comparison, and sorting thousands of books makes tens of thousands of comparisons: in a
/// big library that was most of the time it took to group books into series, authors and
/// publishers. Sorting with these keys makes each key once.
public struct BookOrderKeys: Sendable {
    /// The series as it is grouped: case is ignored.
    let seriesName: String
    let series: NaturalSortKey
    let number: NaturalSortKey?
    let title: NaturalSortKey

    /// `keys` keeps the keys for the next sort.
    public init(_ book: Book, keys: NaturalSortKeys? = nil) {
        func key(_ text: String) -> NaturalSortKey { keys.map { $0(text) } ?? NaturalSortKey(text) }
        seriesName = book.series.lowercased()
        series = key(book.series)
        number = book.number.map(key)
        title = key(book.title)
    }

    /// Volume order: by number when both have one, else by title.
    public static func readingOrder(_ a: BookOrderKeys, _ b: BookOrderKeys) -> Bool {
        if let x = a.number, let y = b.number, x != y { return x < y }
        return a.title < b.title
    }

    /// By series, then volume order within a series.
    public static func bySeries(_ a: BookOrderKeys, _ b: BookOrderKeys) -> Bool {
        if a.seriesName != b.seriesName { return a.series < b.series }
        return readingOrder(a, b)
    }
}

public extension Collection where Element == Book {
    /// The books in volume order (see `BookOrderKeys.readingOrder`).
    func sortedInReadingOrder(keys: NaturalSortKeys? = nil) -> [Book] {
        sortedByKeys(BookOrderKeys.readingOrder, keys: keys)
    }

    /// The books by series, then in volume order (see `BookOrderKeys.bySeries`).
    func sortedBySeries(keys: NaturalSortKeys? = nil) -> [Book] {
        sortedByKeys(BookOrderKeys.bySeries, keys: keys)
    }

    /// Sorts by keys made once per book. Indices are sorted rather than the books themselves,
    /// which are big values.
    private func sortedByKeys(_ order: (BookOrderKeys, BookOrderKeys) -> Bool, keys cache: NaturalSortKeys?) -> [Book] {
        let books = Array(self)
        guard books.count > 1 else { return books }
        let keys = books.map { BookOrderKeys($0, keys: cache) }
        return books.indices.sorted { order(keys[$0], keys[$1]) }.map { books[$0] }
    }
}
