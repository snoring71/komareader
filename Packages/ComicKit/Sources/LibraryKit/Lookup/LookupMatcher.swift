import ComicCore
import Foundation

/// Turns a confirmed match into each book's data (#174): a series match fills the fields a
/// whole series shares on every volume, and volumes found by a volume source are paired with
/// the books by their numbers.
public enum LookupMatcher {
    /// A book being matched: its id and its volume number as the library has it.
    public struct BookRef: Hashable, Sendable {
        public var id: String
        public var number: String?
        public init(id: String, number: String?) {
            self.id = id
            self.number = number
        }
    }

    /// What a book gets from a match.
    public struct Match: Equatable, Sendable {
        public var source: LookupSource
        public var sourceId: String
        public var url: String?
        public var values: BookData

        public init(source: LookupSource, sourceId: String, url: String?, values: BookData) {
            self.source = source
            self.sourceId = sourceId
            self.url = url
            self.values = values
        }

        public func online(at date: Date = Date()) -> BookRecord.Online {
            BookRecord.Online(source: source.rawValue, id: sourceId, url: url, values: values, updatedAt: date)
        }
    }

    /// The part of a series result every volume shares: no title, number, date or ISBN.
    public static func seriesValues(_ values: BookData) -> BookData {
        var shared = values
        shared.title = nil
        shared.number = nil
        shared.volume = nil
        shared.year = nil
        shared.month = nil
        shared.day = nil
        shared.isbn = nil
        shared.titleReading = nil
        return shared
    }

    /// Volumes paired with books by number ("07" and "7" are the same). A book with no number
    /// is volume 1 when the series has one book.
    public static func pair(_ books: [BookRef], with volumes: [LookupResult]) -> [String: LookupResult] {
        var byNumber: [String: LookupResult] = [:]
        for volume in volumes {
            guard let number = volume.number.flatMap(normalized) else { continue }
            if byNumber[number] == nil { byNumber[number] = volume }
        }
        var result: [String: LookupResult] = [:]
        for book in books {
            let number = book.number.flatMap(normalized) ?? (books.count == 1 ? "1" : nil)
            if let number, let volume = byNumber[number] { result[book.id] = volume }
        }
        return result
    }

    static func normalized(_ number: String) -> String? {
        guard let found = LookupText.volumeNumber(number) else { return nil }
        if let value = Double(found), value == value.rounded() { return String(Int(value)) }
        return found
    }

    /// Each book's data from a series match and the volumes paired with the books. `seriesName`
    /// is used when there is no series match, so every volume keeps one series name.
    public static func matches(books: [BookRef], series: LookupResult?, volumes: [LookupResult], seriesName: String?) -> [String: Match] {
        let paired = pair(books, with: volumes)
        let shared = series.map { seriesValues($0.values) }
        var result: [String: Match] = [:]
        for book in books {
            let volume = paired[book.id]
            guard series != nil || volume != nil else { continue }
            var values = combine(series: shared, volume: volume?.values)
            if series == nil, let seriesName { values.series = seriesName }
            if let series {
                result[book.id] = Match(source: series.source, sourceId: series.sourceId, url: series.url, values: values)
            } else if let volume {
                result[book.id] = Match(source: volume.source, sourceId: volume.sourceId, url: volume.url, values: values)
            }
        }
        return result
    }

    /// A series' shared data on top of a volume's own, except that the volume's publisher (the
    /// imprint that printed it) wins.
    public static func combine(series: BookData?, volume: BookData?) -> BookData {
        guard let series else { return volume ?? BookData() }
        guard let volume else { return series }
        var combined = series.overlaid(on: volume)
        combined.publisher = volume.publisher ?? series.publisher
        // The series' link, so every volume points at one page.
        combined.web = series.web ?? volume.web
        return combined
    }

    /// Japanese names for a series match from AniList, when the match has none (MangaBaka and
    /// MangaUpdates give creators in romaji).
    public static func withNames(from aniList: LookupResult, on values: BookData) -> BookData {
        var result = values
        if let writers = aniList.values.writers, !writers.isEmpty { result.writers = writers }
        if let pencillers = aniList.values.pencillers, !pencillers.isEmpty { result.pencillers = pencillers }
        if let reading = aniList.values.authorReading { result.authorReading = reading }
        if result.seriesReading == nil { result.seriesReading = aniList.values.seriesReading }
        return result
    }

    /// New volumes of series that are already matched (#174): a book that was never matched
    /// gets the series' match when the other books of its series (as its file and file name
    /// name it) all share one match. Only what a whole series shares is copied. A book whose
    /// match was removed is left alone.
    public static func inheritedMatches(_ books: [Book], rules: FileNameRules, at date: Date = Date()) -> [String: BookRecord.Online] {
        var groups: [String: [Book]] = [:]
        for book in books where !book.isMissing {
            let key = LookupText.key(book.fileInfo(rules: rules).series ?? book.title)
            guard !key.isEmpty else { continue }
            groups[key, default: []].append(book)
        }
        var result: [String: BookRecord.Online] = [:]
        for group in groups.values {
            let new = group.filter { $0.online == nil }
            let matched = group.compactMap { book in book.online.flatMap { $0.isMatched ? $0 : nil } }
            guard !new.isEmpty, !matched.isEmpty else { continue }
            // Books matched to different series, or a series with removed matches: leave it.
            guard Set(matched.map { "\($0.source ?? "")|\($0.id ?? "")" }).count == 1,
                  matched.count == group.count - new.count,
                  let latest = matched.max(by: { $0.updatedAt < $1.updatedAt }) else { continue }
            let shared = seriesValues(latest.values ?? BookData())
            guard !shared.isEmpty else { continue }
            for book in new {
                result[book.id] = BookRecord.Online(source: latest.source, id: latest.id, url: latest.url, values: shared, updatedAt: date)
            }
        }
        return result
    }

    /// AniList's genres for a match that has none.
    public static func withGenres(from aniList: LookupResult, on values: BookData) -> BookData {
        var result = values
        if result.genres?.isEmpty ?? true, let genres = aniList.values.genres, !genres.isEmpty { result.genres = genres }
        return result
    }

    /// The best of a search's results for a title, by how close its titles are.
    public static func rank(_ results: [LookupResult], for text: String) -> [LookupResult] {
        func score(_ result: LookupResult) -> Double {
            ([result.title] + result.otherTitles).map { LookupText.similarity($0, text) }.max() ?? 0
        }
        // A stable sort: a source's own order breaks ties.
        return results.enumerated()
            .sorted { a, b in
                let x = score(a.element), y = score(b.element)
                return x != y ? x > y : a.offset < b.offset
            }
            .map(\.element)
    }
}
