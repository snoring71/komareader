import ComicCore
import LibraryKit
import SwiftUI

enum SidebarItem: Hashable {
    case all, continueReading, series, folders, downloaded, unread, reading, read, favorites, bookmarked, missing
    /// Browse by author and by publisher (#78).
    case authors, publishers
    /// The books directly in a folder (subfolders are shown above them).
    case folder(String)
    case seriesNamed(String)
    case tag(String)
    /// One author's or publisher's books (#78). An empty name is the books with none.
    case author(String)
    case publisher(String)
    /// A reading list, by its id (#83).
    case readingList(String)
    /// A smart list, by its id (#82).
    case smartList(String)
    /// The next volume of each series in progress (#85).
    case upNext

    /// Reading list names by id, kept up to date by the model, so a list's row and title can
    /// show its current name while the item itself (and pins of it) keep only the id.
    nonisolated(unsafe) static var listNames: [String: String] = [:]

    /// A string for saving the item between launches.
    var storageKey: String {
        switch self {
        case .folder(let path): return "folder:" + path
        case .seriesNamed(let name): return "series:" + name
        case .tag(let name): return "tag:" + name
        case .author(let name): return "author:" + name
        case .publisher(let name): return "publisher:" + name
        case .readingList(let id): return "list:" + id
        case .smartList(let id): return "smart:" + id
        default: return "\(self)"
        }
    }

    init?(storageKey key: String) {
        if key.hasPrefix("folder:") {
            self = .folder(String(key.dropFirst("folder:".count)))
        } else if key.hasPrefix("series:") {
            self = .seriesNamed(String(key.dropFirst("series:".count)))
        } else if key.hasPrefix("tag:") {
            self = .tag(String(key.dropFirst("tag:".count)))
        } else if key.hasPrefix("author:") {
            self = .author(String(key.dropFirst("author:".count)))
        } else if key.hasPrefix("publisher:") {
            self = .publisher(String(key.dropFirst("publisher:".count)))
        } else if key.hasPrefix("list:") {
            self = .readingList(String(key.dropFirst("list:".count)))
        } else if key.hasPrefix("smart:") {
            self = .smartList(String(key.dropFirst("smart:".count)))
        } else if let item = Self.plain.first(where: { "\($0)" == key }) {
            self = item
        } else {
            return nil
        }
    }

    /// Folders and series can be pinned to the sidebar (#72).
    var isPinnable: Bool {
        switch self {
        case .folder, .seriesNamed, .author, .publisher, .readingList, .smartList: return true
        default: return false
        }
    }

    private static let plain: [SidebarItem] = [.all, .continueReading, .series, .folders, .downloaded, .unread, .reading, .read, .favorites, .bookmarked, .missing, .authors, .publishers, .upNext]

    var title: String {
        switch self {
        case .all: return "All Books"
        case .continueReading: return "Continue Reading"
        case .series: return "Series"
        case .folders: return "Folders"
        case .downloaded: return "Downloaded"
        case .favorites: return "Favorites"
        case .bookmarked: return "Bookmarked"
        case .seriesNamed(let name): return name
        case .unread: return "Unread"
        case .reading: return "Reading"
        case .read: return "Read"
        case .missing: return "Missing Files"
        case .folder(let path): return (path as NSString).lastPathComponent
        case .tag(let name): return name
        case .authors: return "Authors"
        case .publishers: return "Publishers"
        case .author(let name): return name.isEmpty ? "Unknown Author" : name
        case .publisher(let name): return name.isEmpty ? "Unknown Publisher" : name
        case .readingList(let id): return Self.listNames[id] ?? "Reading List"
        case .smartList(let id): return Self.listNames[id] ?? "Smart List"
        case .upNext: return "Up Next"
        }
    }

    var systemImage: String {
        switch self {
        case .all: return "books.vertical"
        case .continueReading: return "book"
        case .series: return "square.stack"
        case .folders: return "folder"
        case .downloaded: return "arrow.down.circle"
        case .favorites: return "heart"
        case .bookmarked: return "bookmark"
        case .seriesNamed: return "square.stack"
        case .unread: return "circle"
        case .reading: return "circle.lefthalf.filled"
        case .read: return "checkmark.circle"
        case .missing: return "questionmark.folder"
        case .folder: return "folder"
        case .tag: return "tag"
        case .authors, .author: return "person.2"
        case .publishers, .publisher: return "building.columns"
        case .readingList: return "list.number"
        case .smartList: return "line.3.horizontal.decrease.circle"
        case .upNext: return "forward.end"
        }
    }

    func includes(_ book: Book) -> Bool {
        switch self {
        case .all: return !book.isMissing
        case .continueReading: return !book.isMissing && book.status == .reading
        case .series, .folders: return !book.isMissing
        case .downloaded: return !book.isMissing && book.isDownloaded
        case .favorites: return !book.isMissing && book.favorite
        case .bookmarked: return !book.isMissing && book.hasBookmarks
        case .seriesNamed(let name): return !book.isMissing && book.series.caseInsensitiveCompare(name) == .orderedSame
        case .unread: return !book.isMissing && book.status == .unread
        case .reading: return !book.isMissing && book.status == .reading
        case .read: return !book.isMissing && book.status == .read
        case .missing: return book.isMissing
        case .folder(let path): return !book.isMissing && book.folder == path
        case .tag(let name): return !book.isMissing && book.tags.contains { $0.caseInsensitiveCompare(name) == .orderedSame }
        case .authors, .publishers: return !book.isMissing
        case .author(let name):
            guard !book.isMissing else { return false }
            return name.isEmpty ? book.authors.isEmpty : book.authors.contains { $0.caseInsensitiveCompare(name) == .orderedSame }
        case .publisher(let name):
            guard !book.isMissing else { return false }
            return name.isEmpty ? book.publisher == nil : book.publisher?.caseInsensitiveCompare(name) == .orderedSame
        // These lists' books come from the model (`listBooks`, `smartListBooks`, `upNext`).
        case .readingList, .smartList, .upNext: return false
        }
    }
}

/// A folder that holds books, for the folder browser.
struct FolderInfo: Hashable, Identifiable {
    let path: String
    let name: String
    /// Books in the folder and its subfolders.
    var count = 0
    /// Books directly in the folder.
    var directCount = 0
    /// Subfolder paths, in natural order.
    var children: [String] = []
    /// The first book by title in the folder or below, whose cover stands for the folder.
    var coverBookId: String?
    fileprivate var coverRank = Int.max
    var id: String { path }

    /// All folders in one pass over the books (a big library has hundreds of folders).
    static func tree(from books: [Book], titleRank: [String: Int], keys: NaturalSortKeys? = nil, sortName: (String) -> String = { $0 }) -> [String: FolderInfo] {
        var folders: [String: FolderInfo] = ["": FolderInfo(path: "", name: "")]
        for book in books where !book.isMissing && !book.folder.isEmpty {
            let rank = titleRank[book.id] ?? .max
            let parts = book.folder.split(separator: "/")
            var parent = ""
            for (i, part) in parts.enumerated() {
                let path = parent.isEmpty ? String(part) : parent + "/" + part
                if folders[path] == nil {
                    folders[path] = FolderInfo(path: path, name: String(part))
                    folders[parent]?.children.append(path)
                }
                folders[path]!.count += 1
                if i == parts.count - 1 { folders[path]!.directCount += 1 }
                if rank < folders[path]!.coverRank {
                    folders[path]!.coverRank = rank
                    folders[path]!.coverBookId = book.id
                }
                parent = path
            }
        }
        for key in Array(folders.keys) where folders[key]!.children.count > 1 {
            // By the folder's own name (the last part of its path), as it sorts.
            let children = folders[key]!.children
            if let keys {
                folders[key]!.children = children.naturallySorted(by: { sortName($0.split(separator: "/").last.map(String.init) ?? $0) }, keys: keys)
            } else {
                folders[key]!.children = children.naturallySorted(by: { sortName($0.split(separator: "/").last.map(String.init) ?? $0) })
            }
        }
        return folders
    }
}

/// Books grouped by series, for the Series view. Series are matched ignoring case.
struct SeriesGroup: Identifiable, Hashable {
    let name: String
    let books: [Book]
    var id: String { name.lowercased() }

    /// `keys` keeps the sort keys made, for the next time the library changes. `sortName` gives
    /// each name as it sorts (its reading, for kanji).
    static func groups(from books: [Book], keys: NaturalSortKeys = NaturalSortKeys(), sortName: (String) -> String = { $0 }) -> [SeriesGroup] {
        let grouped = Dictionary(grouping: books.filter { !$0.isMissing }) { $0.series.lowercased() }
        return grouped.values.compactMap { members -> SeriesGroup? in
            let sorted = members.sortedInReadingOrder(keys: keys)
            guard let first = sorted.first else { return nil }
            return SeriesGroup(name: first.series, books: sorted)
        }
        .naturallySorted(by: { sortName($0.name) }, keys: keys)
    }

    /// Books grouped by author (a book with several is under each) or by publisher, for the
    /// Authors and Publishers views (#78). Books with none are in a last group named "".
    static func groups(from books: [Book], keys: NaturalSortKeys = NaturalSortKeys(), sortName: (String) -> String = { $0 }, by names: (Book) -> [String]) -> [SeriesGroup] {
        var grouped: [String: [Book]] = [:]
        var spelling: [String: String] = [:]
        for book in books where !book.isMissing {
            let keys = names(book)
            if keys.isEmpty {
                grouped["", default: []].append(book)
                continue
            }
            for name in keys {
                let key = name.lowercased()
                grouped[key, default: []].append(book)
                if spelling[key] == nil { spelling[key] = name }
            }
        }
        let unknown = grouped.removeValue(forKey: "")
        var result = grouped.map { key, members in
            SeriesGroup(name: spelling[key] ?? key, books: members.sortedBySeries(keys: keys))
        }
        .naturallySorted(by: { sortName($0.name) }, keys: keys)
        if let unknown { result.append(SeriesGroup(name: "", books: unknown.sortedBySeries(keys: keys))) }
        return result
    }

    /// By series, then volume order within a series. For two books; to sort many, use
    /// `sortedBySeries()`, which makes each book's sort keys only once.
    static func bySeries(_ a: Book, _ b: Book) -> Bool {
        BookOrderKeys.bySeries(BookOrderKeys(a), BookOrderKeys(b))
    }

    /// Volume order: by number when both have one, else by title. For two books; to sort
    /// many, use `sortedInReadingOrder()`.
    static func readingOrder(_ a: Book, _ b: Book) -> Bool {
        BookOrderKeys.readingOrder(BookOrderKeys(a), BookOrderKeys(b))
    }
}

/// The letter a name is filed under in the library's index: A to Z; for Japanese, its first
/// kana (あ, い, う… with が under か and ゃ under や), so a big Japanese library has a letter for
/// each kana rather than ten rows of hundreds of books; 漢 for a kanji whose reading is not known
/// yet; and # for the rest. Pass the name as it sorts (`AppModel.sortName`), so a kanji title is
/// filed under the kana of its reading.
enum IndexKey {
    static func of(_ title: String) -> String {
        guard let first = title.unicodeScalars.first(where: { !CharacterSet.whitespacesAndNewlines.contains($0) }) else { return "#" }
        // Width folded (Ａ is A, ｶ is カ), then accents and voicing marks dropped (É is E, が is か).
        let folded = String(first).folding(options: [.caseInsensitive, .widthInsensitive], locale: nil)
        guard var value = folded.decomposedStringWithCanonicalMapping.unicodeScalars.first?.value else { return "#" }
        if (0x61...0x7A).contains(value) || (0x41...0x5A).contains(value) {
            return String(Character(Unicode.Scalar(value)!)).uppercased()
        }
        if (0x30A1...0x30F6).contains(value) { value -= 0x60 } // katakana to hiragana
        if (0x3041...0x3096).contains(value) {
            let small: [UInt32: UInt32] = [
                0x3041: 0x3042, 0x3043: 0x3044, 0x3045: 0x3046, 0x3047: 0x3048, 0x3049: 0x304A, 0x3063: 0x3064,
                0x3083: 0x3084, 0x3085: 0x3086, 0x3087: 0x3088, 0x308E: 0x308F, 0x3095: 0x304B, 0x3096: 0x3051,
                0x3090: 0x3044, 0x3091: 0x3048, // ゐ and ゑ under い and え
            ]
            let large = small[value] ?? value
            return Unicode.Scalar(large).map { String(Character($0)) } ?? "#"
        }
        if SortReading.hasKanji(String(first)) { return "漢" }
        return "#"
    }
}
