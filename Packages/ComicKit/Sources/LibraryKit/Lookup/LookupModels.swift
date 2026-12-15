import ComicCore
import Foundation

/// An online source of book data (#173). Each can be turned on or off and put in order in
/// Settings › Online Lookup.
public enum LookupSource: String, CaseIterable, Codable, Sendable, Identifiable {
    case mangaBaka = "mangabaka"
    case aniList = "anilist"
    case mangaUpdates = "mangaupdates"
    case ndl
    case googleBooks = "googlebooks"

    public var id: String { rawValue }

    /// Whether a source describes a whole series or single volumes.
    public enum Scope: String, Sendable { case series, volume }

    public var name: String {
        switch self {
        case .mangaBaka: return "MangaBaka"
        case .aniList: return "AniList"
        case .mangaUpdates: return "MangaUpdates"
        case .ndl: return "National Diet Library"
        case .googleBooks: return "Google Books"
        }
    }

    public var scope: Scope {
        switch self {
        case .mangaBaka, .aniList, .mangaUpdates: return .series
        case .ndl, .googleBooks: return .volume
        }
    }

    /// One line for Settings.
    public var about: String {
        switch self {
        case .mangaBaka: return "Manga series, with titles in Japanese, romaji and English."
        case .aniList: return "Manga series, with Japanese titles and creator names."
        case .mangaUpdates: return "Manga series, with original publishers and genres."
        case .ndl: return "Every book published in Japan, volume by volume, in Japanese."
        case .googleBooks: return "Single volumes in any language, found by title or ISBN."
        }
    }

    /// True for sources whose data is in Japanese, or that keep the Japanese titles and names.
    public var hasJapanese: Bool {
        switch self {
        case .mangaBaka, .aniList, .ndl: return true
        case .mangaUpdates, .googleBooks: return false
        }
    }

    /// The credit each source asks apps to show.
    public var credit: String {
        switch self {
        case .mangaBaka: return "Data from MangaBaka (mangabaka.org) and the sources it credits, for personal, non-commercial use."
        case .aniList: return "Data from AniList (anilist.co)."
        case .mangaUpdates: return "Data from MangaUpdates (mangaupdates.com)."
        case .ndl: return "Data from the National Diet Library Search API (国立国会図書館サーチ)."
        case .googleBooks: return "Data from Google Books."
        }
    }

    public var website: URL {
        switch self {
        case .mangaBaka: return URL(string: "https://mangabaka.org")!
        case .aniList: return URL(string: "https://anilist.co")!
        case .mangaUpdates: return URL(string: "https://www.mangaupdates.com")!
        case .ndl: return URL(string: "https://ndlsearch.ndl.go.jp")!
        case .googleBooks: return URL(string: "https://books.google.com")!
        }
    }
}

/// How titles and names are written when a source has them in several forms.
public enum NameStyle: String, CaseIterable, Codable, Sendable, Identifiable {
    /// 原題: the title and names as published in Japan.
    case japanese
    case romaji
    case english

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .japanese: return "Japanese (日本語)"
        case .romaji: return "Romaji"
        case .english: return "English"
        }
    }
}

/// The lookup preferences, kept on the device.
public struct LookupSettings: Codable, Equatable, Sendable {
    /// Every source in the user's order, each on or off.
    public var sources: [Entry]
    public var nameStyle: NameStyle
    /// Write the book's data as ComicInfo.xml inside CBZ files after a lookup (#175). Off by
    /// default, because the app otherwise never changes comic files.
    public var writeComicInfo: Bool

    public struct Entry: Codable, Equatable, Hashable, Sendable, Identifiable {
        public var source: LookupSource
        public var isOn: Bool
        public var id: LookupSource { source }
        public init(_ source: LookupSource, isOn: Bool) {
            self.source = source
            self.isOn = isOn
        }
    }

    public init(sources: [Entry], nameStyle: NameStyle, writeComicInfo: Bool) {
        // Every source exactly once, so sources added later show up (switched off).
        var seen: Set<LookupSource> = []
        var list = sources.filter { seen.insert($0.source).inserted }
        for source in LookupSource.allCases where !seen.contains(source) { list.append(Entry(source, isOn: false)) }
        self.sources = list
        self.nameStyle = nameStyle
        self.writeComicInfo = writeComicInfo
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let entries = (try? c.decode([LossyEntry].self, forKey: .sources))?.compactMap(\.entry) ?? []
        self.init(
            sources: entries,
            nameStyle: (try? c.decode(NameStyle.self, forKey: .nameStyle)) ?? .japanese,
            writeComicInfo: (try? c.decode(Bool.self, forKey: .writeComicInfo)) ?? false
        )
    }

    /// An entry from a later version, with a source this one does not know, is skipped.
    private struct LossyEntry: Decodable {
        let entry: Entry?
        init(from decoder: Decoder) throws { entry = try? Entry(from: decoder) }
    }

    public static let standard = LookupSettings(
        sources: [
            Entry(.mangaBaka, isOn: true),
            Entry(.aniList, isOn: true),
            Entry(.ndl, isOn: true),
            Entry(.mangaUpdates, isOn: true),
            Entry(.googleBooks, isOn: false),
        ],
        nameStyle: .japanese,
        writeComicInfo: false
    )

    public var enabled: [LookupSource] { sources.filter(\.isOn).map(\.source) }
}

/// What to look for.
public struct LookupQuery: Equatable, Sendable {
    public var text: String
    /// The volume wanted, for volume sources.
    public var number: String?
    public var isbn: String?
    public var author: String?

    public init(text: String, number: String? = nil, isbn: String? = nil, author: String? = nil) {
        self.text = text
        self.number = number
        self.isbn = isbn
        self.author = author
    }
}

/// One series or volume a source found.
public struct LookupResult: Identifiable, Hashable, Sendable {
    public var source: LookupSource
    public var sourceId: String
    public var url: String?
    public var scope: LookupSource.Scope
    /// The title in the chosen style.
    public var title: String
    /// The other titles it is known by (shown under the title, and searched by).
    public var otherTitles: [String]
    public var coverURL: URL?
    /// The data it gives, in the chosen style. Series results leave out the volume's own
    /// fields (title, number, date, ISBN).
    public var values: BookData
    /// Ids at other sources, for filling in Japanese names from AniList.
    public var links: [LookupSource: String]
    /// The volume's number, for volume results.
    public var number: String? { values.number }

    public var id: String { "\(source.rawValue):\(sourceId)" }

    public init(source: LookupSource, sourceId: String, url: String?, scope: LookupSource.Scope, title: String,
                otherTitles: [String] = [], coverURL: URL? = nil, values: BookData, links: [LookupSource: String] = [:]) {
        self.source = source
        self.sourceId = sourceId
        self.url = url
        self.scope = scope
        self.title = title
        self.otherTitles = otherTitles
        self.coverURL = coverURL
        self.values = values
        self.links = links
    }

    /// One line under the title: authors, year, publisher, volumes.
    public var detail: String {
        var parts: [String] = []
        let people = values.authors.isEmpty ? (values.pencillers ?? []) : values.authors
        if !people.isEmpty { parts.append(people.prefix(3).joined(separator: ", ")) }
        if let year = values.year { parts.append(String(year)) }
        if let publisher = values.publisher { parts.append(publisher) }
        if scope == .series, let count = values.count { parts.append("\(count) vol.") }
        if scope == .volume, let number = values.number { parts.append("Vol. \(number)") }
        return parts.joined(separator: " · ")
    }

    /// The record group a book matched to this result keeps.
    public func online(values: BookData, at date: Date = Date()) -> BookRecord.Online {
        BookRecord.Online(source: source.rawValue, id: sourceId, url: url, values: values, updatedAt: date)
    }
}

public enum LookupError: LocalizedError, Equatable {
    case badResponse(String)
    case rateLimited(String)
    case offline
    /// The National Diet Library is searched in Japanese only.
    case japaneseOnly

    public var errorDescription: String? {
        switch self {
        case .japaneseOnly: return "Searches Japanese titles and ISBNs only. Type the title in Japanese to search here."
        case .badResponse(let source): return "\(source) sent an answer the app could not read."
        case .rateLimited(let source): return "\(source) asked the app to slow down. Try again in a minute."
        case .offline: return "You are offline."
        }
    }
}

/// One source's search and fetch.
public protocol LookupProvider: Sendable {
    var source: LookupSource { get }
    /// Series or volumes matching the query, best first.
    func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult]
    /// The result with everything the source has on it (search results can be shorter).
    func details(_ result: LookupResult, style: NameStyle) async throws -> LookupResult
}

public extension LookupProvider {
    func details(_ result: LookupResult, style: NameStyle) async throws -> LookupResult { result }
}

/// Every volume of a series, for volume sources (#174).
public protocol VolumeLookupProvider: LookupProvider {
    func volumes(of series: String, author: String?, style: NameStyle) async throws -> [LookupResult]
}

public enum Lookup {
    public static func provider(for source: LookupSource, http: LookupHTTP = .shared) -> LookupProvider {
        switch source {
        case .mangaBaka: return MangaBakaSource(http: http)
        case .aniList: return AniListSource(http: http)
        case .mangaUpdates: return MangaUpdatesSource(http: http)
        case .ndl: return NDLSource(http: http)
        case .googleBooks: return GoogleBooksSource(http: http)
        }
    }
}
