import ArchiveKit
import ComicCore
import Foundation
import LibraryKit
import Observation
import SwiftUI
import UIKit

/// App-wide state: the library folder, the indexed books, covers and the open book.
@MainActor
@Observable
final class AppModel {
    enum Phase: Equatable { case starting, needsFolder, ready }

    var phase: Phase = .starting
    var libraryName = ""
    var books: [Book] = [] {
        didSet { booksDidChange(from: oldValue) }
    }
    /// Facts about the library that only change when books are added, removed, renamed or
    /// retitled (not on every page turn or download), worked out once instead of on every redraw.
    private(set) var catalog = Catalog()
    var thumbnails: [String: URL] = [:]
    var downloading: Set<String> = []
    /// How far along each download is, 0…1, where it can be told (#83).
    var downloadProgress: [String: Double] = [:]
    /// Books waiting their turn to download: a download of many books fetches one at a time.
    var queuedDownloads: [String] = []
    @ObservationIgnored private var downloadQueueTask: Task<Void, Never>?
    var isScanning = false
    var errorMessage: String? {
        didSet { if let errorMessage { ActivityLog.note("error shown: \(errorMessage)") } }
    }
    /// The search history box is open (#109); the Resume button fades out so it doesn't cover it.
    var searchHistoryShown = false

    var openBook: OpenBook? {
        didSet {
            let reading = openBook != nil
            if let openBook {
                if openBook.book.id != oldValue?.book.id {
                    let book = openBook.book
                    ActivityLog.note("reader open: \(book.relativePath) (\(book.format), \(openBook.source.pageCount) pages, at page \((book.currentPage ?? 0) + 1))")
                }
            } else if oldValue != nil {
                ActivityLog.note("reader closed")
            }
            guard reading != (oldValue != nil) else { return }
            // Making covers competes with decoding pages for the processor and the disk.
            Task { [covers] in await covers?.setPaused(reading) }
            for part in parts.values { Task { await part.covers.setPaused(reading) } }
            if !reading {
                applyReadingProgress()
                flushFileMetadata()
                let waiting = readerClosedWaiters
                readerClosedWaiters = []
                waiting.forEach { $0.resume() }
            }
        }
    }
    /// Background work waiting for the reader to close (see `waitForReaderToClose`).
    @ObservationIgnored private var readerClosedWaiters: [CheckedContinuation<Void, Never>] = []

    /// Returns once no book is open. Waiting here, rather than checking every few seconds,
    /// lets the app sleep while a book is read.
    func waitForReaderToClose() async {
        guard openBook != nil else { return }
        await withCheckedContinuation { readerClosedWaiters.append($0) }
    }
    /// The open book with its latest position. It is kept out of `books` until the reader
    /// closes: changing `books` redraws the library behind the reader, and doing that on
    /// every page turn made page turns and the close button slow in a big library.
    @ObservationIgnored private var readingBook: Book?
    /// A reading direction changed in the reader, put into `books` when the reader closes.
    @ObservationIgnored private var directionAfterReading: (id: String, direction: String?)?
    /// Page bookmarks changed in the reader, put into `books` when the reader closes.
    @ObservationIgnored private var bookmarksAfterReading: (id: String, pages: [Int])?
    var selection: SidebarItem? = .all {
        didSet {
            guard selection != oldValue else { return }
            ActivityLog.note("sidebar: \(selection.map { "\($0)" } ?? "none")")
            // Each sidebar item starts at the top of its own stack.
            if !libraryPath.isEmpty { libraryPath = [] }
            LibraryPosition.save(selection: selection, path: libraryPath)
        }
    }
    /// Folders and series opened from the sidebar item, in order.
    var libraryPath: [SidebarItem] = [] {
        didSet { if libraryPath != oldValue { LibraryPosition.save(selection: selection, path: libraryPath) } }
    }
    /// Where each library view was scrolled to, for this session (#105).
    @ObservationIgnored let scrollMemory = ScrollMemory()
    /// Counts for the sidebar and the tags in use, worked out when `books` changes rather
    /// than on every sidebar redraw.
    private(set) var summary = Summary()
    /// The library's synced tag list (`tags.json`), which keeps tags that have no books.
    @ObservationIgnored private var tagList = TagList()
    /// The library's reading and smart lists (`lists.json`, #82, #83).
    private(set) var lists = LibraryLists() {
        didSet {
            SidebarItem.listNames = Dictionary(lists.lists.values.map { ($0.id, $0.name) }, uniquingKeysWith: { a, _ in a })
            if lists.shown(.smart) != oldValue.shown(.smart) { updateSmartCountsSoon() }
        }
    }
    /// The books Add to Reading List… is adding (#83).
    var listPicker: ListPickerRequest?
    /// Where the open book was opened from, so its last page can offer what comes next: the
    /// grid's books in order, and the reading list's name when it is one (#83). Nil for a
    /// book opened elsewhere (Continue Reading, Resume), which falls back to its series.
    @ObservationIgnored var readingContext: ReadingContext?
    /// The smart list editor (#82): a new list from the filter bar or a search, or an existing one.
    var smartEditor: SmartEditorRequest?
    /// How many books each smart list holds, worked out off the main thread (#82).
    private(set) var smartCounts: [String: Int] = [:]
    @ObservationIgnored private var smartCountTask: Task<Void, Never>?
    /// For every series in progress, its next volume to read, by when the series was last read (#85).
    private(set) var upNext: [String] = []
    /// Folders and series pinned to the sidebar on this device, in the order they were pinned
    /// (#72). Saved as `SidebarItem.storageKey`s.
    var pinned: [SidebarItem] = AppModel.loadPinned() {
        didSet { UserDefaults.standard.set(pinned.map(\.storageKey), forKey: AppModel.pinnedKey) }
    }
    /// The book whose Book Info sheet is showing in the library.
    var bookInfo: BookRef?
    /// Reading stats, from the top bar (#181).
    var statsShown = false
    /// The books whose tags are being edited from the library: one from its long-press menu, or
    /// the selection in Select mode (#64).
    var tagEditor: TagEditorRequest?
    /// The book whose cover editor is showing, opened from the library's long-press menu.
    var coverEditor: CoverEditorRequest?
    @ObservationIgnored private var metadataTask: Task<Void, Never>?
    @ObservationIgnored private var pendingMetadata: [String: BookData] = [:]
    /// How file names are read (Settings › File Names, #77), kept on this device. A change
    /// works out every book's data again.
    var fileNameRules: FileNameRules = AppModel.loadFileNameRules() {
        didSet {
            guard fileNameRules != oldValue else { return }
            if let data = try? JSONEncoder().encode(fileNameRules) { UserDefaults.standard.set(data, forKey: Self.fileNameRulesKey) }
            applyFileNameRulesSoon()
        }
    }
    @ObservationIgnored private var rulesTask: Task<Void, Never>?
    /// The book data editor, from Book Info, Select mode or a series (#76).
    var dataEditor: DataEditorRequest?
    /// Online lookup, from Book Info, Select mode or a series (#173, #174).
    var lookupRequest: LookupRequest?
    /// Settings › Online Lookup (#173), kept on this device.
    var lookupSettings: LookupSettings = AppModel.loadLookupSettings() {
        didSet {
            guard lookupSettings != oldValue else { return }
            if let data = try? JSONEncoder().encode(lookupSettings) { UserDefaults.standard.set(data, forKey: Self.lookupSettingsKey) }
        }
    }
    @ObservationIgnored private var metadataFlushTask: Task<Void, Never>?
    /// Bumped when a book's cover changes, so the grid reloads its thumbnail.
    var coverRevision: [String: Int] = [:]
    let coverPolicy = CoverPolicy()
    let readerDefaults = ReaderDefaults()

    struct Catalog {
        /// Position of each book when sorted by title.
        var titleRank: [String: Int] = [:]
        /// The letter each book is filed under in the index.
        var indexKey: [String: String] = [:]
        var series: [SeriesGroup] = []
        /// Books by author and by publisher (#78), "Unknown" last.
        var authors: [SeriesGroup] = []
        var publishers: [SeriesGroup] = []
        /// Every folder that holds books, by path. The library folder itself is "".
        var folders: [String: FolderInfo] = [:]
        /// Where each book is in `books`.
        var position: [String: Int] = [:]
        /// Readings typed in Edit Info or read from a file, by the name they read: series, first
        /// authors, and titles (`BookData.titleReading`).
        var readings: [String: String] = [:]
    }

    struct Summary: Equatable {
        var counts: [SidebarItem: Int] = [:]
        var tags: [TagCount] = []
    }

    struct TagCount: Hashable, Identifiable {
        let name: String
        let count: Int
        var id: String { name.lowercased() }
    }

    /// A book by id, without searching all of `books`.
    func book(id: String) -> Book? {
        guard let i = catalog.position[id], i < books.count, books[i].id == id else {
            return books.first { $0.id == id }
        }
        return books[i]
    }

    /// Bumped on every change to `books`, so a view can keep work it did on them (the grid's
    /// filtered and sorted list) until they change.
    private(set) var booksVersion = 0

    private func booksDidChange(from old: [Book]) {
        booksVersion &+= 1
        updateSummary()
        // Read once: each read of an observed property is tracked, which adds up in the loops
        // and sorts below.
        let books = self.books
        // What changed: the catalog is rebuilt only for a change to what it is made of, and
        // search keys are looked for only when some text could be new. A favorite, a rating or
        // reading progress changes neither, and both passes cost something in a big library.
        var structural = old.count != books.count
        var textChanged = structural
        if !structural {
            for (a, b) in zip(old, books) {
                if a.id != b.id || a.title != b.title || a.series != b.series || a.number != b.number || a.isMissing != b.isMissing
                    || a.relativePath != b.relativePath || a.author != b.author || a.publisher != b.publisher
                    || a.info.titleReading != b.info.titleReading || a.info.seriesReading != b.info.seriesReading
                    || a.info.authorReading != b.info.authorReading {
                    structural = true
                    textChanged = true
                    break
                }
                if !textChanged, a.tags != b.tags { textChanged = true }
            }
        }
        defer {
            if textChanged { updateSearchKeys() }
            updateUpNext()
            updateSmartCountsSoon()
        }
        guard structural else { return }
        rebuildCatalog()
        updateAutoReadings()
    }

    /// Title order, index letters, series, authors, publishers and folders: worked out on
    /// structural changes to `books`, and again when new readings for kanji names are ready.
    private func rebuildCatalog() {
        // Read once: each read of an observed property is tracked.
        let books = self.books
        var catalog = Catalog()
        for book in books {
            if let reading = book.info.seriesReading { catalog.readings[book.series] = reading }
            if let reading = book.info.authorReading, let author = book.authors.first { catalog.readings[author] = reading }
        }
        for book in books {
            if let reading = book.info.titleReading { catalog.readings[book.title] = reading }
        }
        let readings = catalog.readings
        let auto = autoReadings
        func sortedAs(_ text: String) -> String { readings[text] ?? auto[text] ?? text }
        /// A title sorts by its own reading, else by its series' reading where it starts with the
        /// series, else by the dictionary's reading.
        func sortTitle(_ book: Book) -> String {
            if let reading = readings[book.title] { return reading }
            if let reading = readings[book.series], book.title.hasPrefix(book.series) {
                return reading + book.title.dropFirst(book.series.count)
            }
            return auto[book.title] ?? book.title
        }
        // Title keys made once per book, and the books' indices sorted rather than the books.
        // Two books with the same title (rare) go by path.
        let titleNames = books.map(sortTitle)
        let titleKeys = titleNames.map { sortKeys($0) }
        let byTitle = books.indices.sorted { a, b in
            if titleKeys[a] == titleKeys[b] { return books[a].relativePath.naturalLess(than: books[b].relativePath) }
            return titleKeys[a] < titleKeys[b]
        }
        catalog.titleRank.reserveCapacity(books.count)
        catalog.indexKey.reserveCapacity(books.count)
        for (rank, i) in byTitle.enumerated() {
            let book = books[i]
            catalog.titleRank[book.id] = rank
            catalog.indexKey[book.id] = IndexKey.of(titleNames[i])
        }
        catalog.series = SeriesGroup.groups(from: books, keys: sortKeys, sortName: sortedAs)
        catalog.authors = SeriesGroup.groups(from: books, keys: sortKeys, sortName: sortedAs) { $0.authors }
        catalog.publishers = SeriesGroup.groups(from: books, keys: sortKeys, sortName: sortedAs) { $0.publisher.map { [$0] } ?? [] }
        catalog.folders = FolderInfo.tree(from: books, titleRank: catalog.titleRank, keys: sortKeys, sortName: sortedAs)
        for (i, book) in books.enumerated() { catalog.position[book.id] = i }
        self.catalog = catalog
    }

    /// Natural-order sort keys for titles, series, volume numbers and folder names, kept
    /// across library changes: the catalog is rebuilt on every structural change (a new book,
    /// file metadata read in the background), and making the keys was most of that work.
    @ObservationIgnored private let sortKeys = NaturalSortKeys()

    /// A name as it sorts and files in the letter index: its reading from Edit Info or the
    /// file, else the dictionary's reading if it has kanji (once worked out), else itself.
    func sortName(_ text: String) -> String {
        catalog.readings[text] ?? autoReadings[text] ?? text
    }

    /// The dictionary's reading of a name with kanji, for Edit Info to show as its guess; empty
    /// when it has none (yet).
    func guessedReading(_ text: String) -> String {
        guard let reading = autoReadings[text], reading != text else { return "" }
        return reading
    }

    /// The dictionary's readings (`SortReading`) of every name with kanji in it, by name. Made
    /// off the main thread and saved, so the library opens in reading order rather than
    /// reordering a moment after launch.
    @ObservationIgnored private var autoReadings: [String: String] = AppModel.loadAutoReadings()
    @ObservationIgnored private var autoReadingsInProgress: Set<String> = []

    nonisolated private static var autoReadingsURL: URL { URL.cachesDirectory.appendingPathComponent("SortReadings.json") }

    nonisolated private static func loadAutoReadings() -> [String: String] {
        guard let data = try? Data(contentsOf: autoReadingsURL),
              let readings = try? JSONDecoder().decode([String: String].self, from: data) else { return [:] }
        return readings
    }

    private func updateAutoReadings() {
        var missing: Set<String> = []
        func add(_ text: String) {
            if autoReadings[text] == nil, !autoReadingsInProgress.contains(text), SortReading.hasKanji(text) { missing.insert(text) }
        }
        for book in books {
            add(book.title)
            add(book.series)
            book.authors.forEach(add)
            if let publisher = book.publisher { add(publisher) }
            for part in book.folder.split(separator: "/") { add(String(part)) }
        }
        guard !missing.isEmpty else { return }
        autoReadingsInProgress.formUnion(missing)
        let strings = Array(missing)
        Task { [weak self] in
            let made = await Task.detached(priority: .utility) {
                Dictionary(uniqueKeysWithValues: strings.map { ($0, SortReading.of($0)) })
            }.value
            guard let self else { return }
            self.autoReadings.merge(made) { _, new in new }
            self.autoReadingsInProgress.subtract(strings)
            // The grids keep their sorted lists until the books' version changes.
            self.booksVersion &+= 1
            self.rebuildCatalog()
            let all = self.autoReadings
            let url = AppModel.autoReadingsURL
            Task.detached(priority: .background) {
                if let data = try? JSONEncoder().encode(all) { try? data.write(to: url, options: .atomic) }
            }
        }
    }

    /// Search keys (#106) for every title, folder, series and tag, made off the main thread
    /// because reading Japanese text with the dictionary takes a moment per string. Kept by
    /// text across library changes, so only new strings are ever read.
    @ObservationIgnored private var searchKeys: [String: SearchKey] = [:]
    @ObservationIgnored private var searchKeysInProgress: Set<String> = []
    /// Bumped when new search keys are ready, so a search on screen runs again with them.
    private(set) var searchKeysRevision = 0

    /// The search key for a string shown in the library. Until its full key is ready, a plain
    /// one (no readings) stands in.
    func searchKey(_ text: String) -> SearchKey {
        searchKeys[text] ?? SearchKey(plain: text)
    }

    private func updateSearchKeys() {
        var missing: Set<String> = []
        func add(_ text: String) {
            if !text.isEmpty, searchKeys[text] == nil, !searchKeysInProgress.contains(text) { missing.insert(text) }
        }
        for book in books {
            add(book.title)
            add(book.folder)
            add(book.series)
            book.tags.forEach(add)
            // Plain words find authors and publishers too (#81).
            book.authors.forEach(add)
            if let publisher = book.publisher { add(publisher) }
        }
        for folder in catalog.folders.values { add(folder.name) }
        for group in catalog.series { add(group.name) }
        for group in catalog.authors { add(group.name) }
        for group in catalog.publishers { add(group.name) }
        guard !missing.isEmpty else { return }
        searchKeysInProgress.formUnion(missing)
        let strings = Array(missing)
        Task { [weak self] in
            let keys = await Task.detached(priority: .utility) {
                Dictionary(uniqueKeysWithValues: strings.map { ($0, SearchKey($0)) })
            }.value
            guard let self else { return }
            self.searchKeys.merge(keys) { _, new in new }
            self.searchKeysInProgress.subtract(strings)
            self.searchKeysRevision += 1
        }
    }

    /// One pass over the books. Assigned only when something changed, so the sidebar does
    /// not redraw on every change to `books`.
    private func updateSummary() {
        var counts: [SidebarItem: Int] = [:]
        var tagCounts: [String: (name: String, count: Int)] = [:]
        for book in books {
            if book.isMissing {
                counts[.missing, default: 0] += 1
                continue
            }
            counts[.all, default: 0] += 1
            if book.isDownloaded { counts[.downloaded, default: 0] += 1 }
            if book.favorite { counts[.favorites, default: 0] += 1 }
            if book.hasBookmarks { counts[.bookmarked, default: 0] += 1 }
            switch book.status {
            case .unread: counts[.unread, default: 0] += 1
            case .reading: counts[.reading, default: 0] += 1
            case .read: counts[.read, default: 0] += 1
            }
            for tag in book.tags {
                let key = tag.lowercased()
                tagCounts[key, default: (name: tag, count: 0)].count += 1
            }
        }
        counts[.continueReading] = counts[.reading]
        counts[.upNext] = upNext.count
        // Tags in the list with no books left are kept, with a count of 0.
        for name in tagList.names where tagCounts[name.lowercased()] == nil {
            tagCounts[name.lowercased()] = (name, 0)
        }
        let tags = tagCounts.values.map { TagCount(name: $0.name, count: $0.count) }.naturallySorted(by: \.name)
        let summary = Summary(counts: counts, tags: tags)
        if summary != self.summary { self.summary = summary }
    }

    struct OpenBook: Identifiable {
        let book: Book
        let source: BookSource
        /// A newer position from another device, offered when the reader opens.
        var handOff: HandOff?
        /// The book's own reader settings.
        var options: ReaderOptions
        /// The book's cover, shown first if Show Cover First is on, and from the page bar.
        var intro: CoverIntro?
        /// Bookmarked pages, from the synced record (newer than the library's copy).
        var bookmarks: [Int]?
        /// The book's page table (#165).
        var pageTable: BookRecord.PageTable?
        var id: String { book.id }
    }

    struct BookRef: Identifiable, Hashable { let id: String }

    struct TagEditorRequest: Identifiable {
        let ids: Set<String>
        let id = UUID()
    }

    /// One change from the tag editor, applied to every book it is editing.
    enum TagEdit {
        /// Adds the tag to every book that lacks it.
        case add(String)
        /// Takes the tag off every book.
        case remove(String)
        /// Takes every tag off the books ("No Tags"). The tags stay in the library's tag list.
        case clear
    }

    struct ListPickerRequest: Identifiable {
        let ids: [String]
        let id = UUID()
    }

    struct SmartEditorRequest: Identifiable {
        /// Nil for a new list.
        var listId: String?
        var filter: LibraryFilter
        let id = UUID()
    }

    struct ReadingContext {
        var listName: String?
        var ids: [String]
    }

    /// What the reader's last page offers (#83).
    struct NextBook {
        let book: Book
        /// "Next in Holiday", "Next in Starfall" or "Up Next".
        let heading: String
    }

    struct DataEditorRequest: Identifiable {
        let ids: Set<String>
        /// Edit Series… shows only the fields a whole series shares.
        var seriesName: String?
        let id = UUID()
    }

    struct LookupRequest: Identifiable {
        let ids: Set<String>
        /// Set when a whole series is looked up from its long-press menu.
        var seriesName: String?
        let id = UUID()
    }

    struct CoverEditorRequest: Identifiable {
        let book: Book
        let initialEdit: BookRecord.CoverEdit?
        var id: String { book.id }
    }

    struct HandOff: Equatable {
        let deviceName: String
        let page: Int
        /// The other device read the book to the end: the reader offers to close it instead.
        var finished = false
    }

    struct LiveHandOff: Equatable {
        let bookId: String
        let handOff: HandOff
    }

    @ObservationIgnored private(set) var libraryURL: URL?
    @ObservationIgnored private var store: RecordStore?
    /// The server of a network library (#153, #155); nil for folders on the device or in Files.
    @ObservationIgnored private(set) var remote: RemoteFileClient?
    @ObservationIgnored private var index: LibraryIndex?
    @ObservationIgnored private var covers: CoverService?
    /// All Libraries (#158): each library's folder, store, index and covers, by library id.
    /// Empty when one library is open, where `store`, `index` and `covers` are used instead.
    @ObservationIgnored private var parts: [String: LibraryPart] = [:]
    /// Every library's books in All Libraries, including those of libraries hidden from it;
    /// `books` holds the ones shown.
    @ObservationIgnored private var allLibraryBooks: [Book] = []
    /// All Libraries: which library each reading or smart list is saved in, and each book's
    /// folder in its own library (All Libraries puts the library's name in front).
    @ObservationIgnored private var listOwners: [String: String] = [:]
    @ObservationIgnored private var ownFolders: [String: String] = [:]
    /// Bumped when libraries are shown or hidden in All Libraries, so views redraw.
    private(set) var hiddenFromAllRevision = 0
    @ObservationIgnored private var watcher: FolderWatcher?
    @ObservationIgnored private var rescanTask: Task<Void, Never>?
    /// Rescans running now. A rescan reads the index and the records in the background, so a
    /// change that lands meanwhile (a record arriving from another device, Mark as Read) is
    /// missing from what it returns. Those are noted here and put back on its result:
    /// otherwise a book just shown as Read flipped back to its old page until the next sync.
    @ObservationIgnored private var scansRunning = 0
    @ObservationIgnored private var syncedDuringScan: [String: BookRecord] = [:]
    @ObservationIgnored private var changedDuringScan: Set<String> = []
    @ObservationIgnored private var progressTasks: [String: Task<Void, Never>] = [:]
    @ObservationIgnored let deviceId = DeviceIdentity.current(platformPrefix: "ipad")
    /// Fetches and watches the library's data in iCloud (#137, #138, #139).
    let cloudSync = CloudSync()
    /// Shares Book Defaults, file-name rules and appearance between devices (#140).
    @ObservationIgnored let settingsSync = SettingsSync()
    /// Backups of the app's data (#167).
    let backups = AppBackup()
    /// Reading sessions on every device, from every library, for the stats (#181).
    let readingHistory = ReadingHistory(deviceId: DeviceIdentity.current(platformPrefix: "ipad"))
    /// Records, covers and lists that arrived from other devices, applied together (#138).
    @ObservationIgnored private var pendingSync = CloudSync.Changes()
    @ObservationIgnored private var pendingSyncTask: Task<Void, Never>?
    /// A further-on position for the open book that arrived from another device while reading.
    var liveHandOff: LiveHandOff?
    /// Hand-offs already offered for the open book, so one is not offered twice.
    @ObservationIgnored private var offeredHandOffs: Set<String> = []
    @ObservationIgnored private var identityObserver: NSObjectProtocol?

    static let isDemo = ProcessInfo.processInfo.arguments.contains("-demo")

    private var cacheRoot: URL { URL.cachesDirectory }
    /// Unpacked pages are stored by page number, so the folder is renamed whenever the page
    /// order rules change; folders from earlier versions are removed at launch.
    private static let pageCacheName = "Pages-3"
    private static let oldPageCacheNames = ["Pages", "Pages-2"]

    // MARK: Startup

    func start() async {
        watchWindowsClosing()
        guard phase == .starting else { return }
        watchSync()
        if Self.isDemo {
            let extra = UserDefaults.standard.integer(forKey: "demoCount")
            let demo = await Task.detached { DemoLibrary.make(extraBooks: extra) }.value
            await openLibrary(at: demo, folderName: demo.lastPathComponent, sourceKey: nil)
        } else if LibraryList.currentId == LibraryEntry.allId, libraries.count > 1 {
            await openAllLibraries()
        } else if let entry = libraries.first(where: { $0.id == LibraryList.currentId }) ?? libraries.first {
            await open(entry)
        } else {
            phase = .needsFolder
        }
    }

    // MARK: Libraries (#148)

    /// The libraries on this device, in the order the user sees them.
    private(set) var libraries: [LibraryEntry] = LibraryList.load() {
        didSet { LibraryList.save(libraries) }
    }
    /// The library open now.
    private(set) var currentLibraryId: String?
    /// Libraries, opened from the sidebar's library menu.
    var librariesShown = false
    /// Books being copied in (#151), for the progress pill.
    var importStatus: ImportStatus?
    /// Files opened in the app from elsewhere, waiting for the user to add them (#151).
    var pendingOpenURLs: [URL] = []
    var importPrompt = false
    /// The Import Books picker and the Upload over Wi-Fi screen (#151, #152).
    var importerShown = false
    var wifiUploadShown = false
    /// OPDS catalogues (#154): the browser sheet and the downloads it started.
    var catalogsShown = false
    let catalogDownloads = CatalogDownloads()

    var currentLibrary: LibraryEntry? { libraries.first { $0.id == currentLibraryId } }

    /// Whether books can be taken off the device and fetched again: not in a library kept on
    /// the device (#150), where the device copy is the only one.
    var canRemoveDownloads: Bool {
        if case .onDevice = currentLibrary?.source { return false }
        return true
    }

    /// Where a book that is not on the device is (Book Info).
    var elsewhereName: String { currentLibrary?.source.isNetwork == true ? "on the server" : "in iCloud" }

    /// `canRemoveDownloads` for one book, which in All Libraries depends on its library (#158).
    func canRemoveDownload(of book: Book) -> Bool {
        guard isAllLibraries else { return canRemoveDownloads }
        if case .onDevice = part(of: book.id)?.part.entry.source { return false }
        return true
    }

    /// `elsewhereName` for one book.
    func elsewhereName(of book: Book) -> String {
        guard isAllLibraries else { return elsewhereName }
        return part(of: book.id)?.part.entry.source.isNetwork == true ? "on the server" : "in iCloud"
    }

    /// The user picked a folder in the system folder picker: adds it as a library and opens it.
    func choose(folder url: URL) async {
        await addFilesLibrary(url)
    }

    /// Adds a folder picked in Files (#149) and opens it. A folder already in the list opens.
    func addFilesLibrary(_ url: URL) async {
        let accessing = url.startAccessingSecurityScopedResource()
        do {
            let bookmark = try url.bookmarkData(options: [], includingResourceValuesForKeys: nil, relativeTo: nil)
            let name = url.lastPathComponent
            if let existing = libraries.first(where: { entry in
                guard case .files(let data) = entry.source else { return false }
                return resolve(bookmark: data)?.standardizedFileURL == url.standardizedFileURL
            }) {
                await switchLibrary(to: existing.id)
                return
            }
            // Another Files folder with this name already has the name's data: this one gets
            // its own, keyed by its parent folder too.
            let clash = libraries.contains { $0.sourceKey == nil && $0.folderName == name }
            let key = clash ? "files:\(url.deletingLastPathComponent().lastPathComponent)/\(name)" : nil
            // The library this device had before keeps its settings (first library only).
            let entry = LibraryEntry(name: name, source: .files(bookmark: bookmark), folderName: name, sourceKey: key,
                                     settingsSuffix: libraries.isEmpty ? "" : nil)
            libraries.append(entry)
            await switchLibrary(to: entry.id)
        } catch {
            if accessing { url.stopAccessingSecurityScopedResource() }
            errorMessage = "Could not add the folder: \(error.localizedDescription)"
        }
    }

    /// Adds a library kept inside the app (#150), shown in Files under On My iPad › Comic Reader.
    func addDeviceLibrary(named requested: String) async {
        var name = requested.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        if name.isEmpty || name.hasPrefix(".") { name = "Comics" }
        let taken = Set(libraries.compactMap { entry -> String? in
            if case .onDevice(let folder) = entry.source { return folder.lowercased() }
            return nil
        })
        var folder = name, n = 2
        while taken.contains(folder.lowercased()) { folder = "\(name) \(n)"; n += 1 }
        let url = LibraryList.onDeviceRoot.appendingPathComponent(folder, isDirectory: true)
        do {
            try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        } catch {
            errorMessage = "Could not make the library: \(error.localizedDescription)"
            return
        }
        let entry = LibraryEntry(name: folder, source: .onDevice(folder: folder), folderName: folder, sourceKey: "device:\(folder)",
                                 settingsSuffix: libraries.isEmpty ? "" : nil)
        libraries.append(entry)
        await switchLibrary(to: entry.id)
    }

    /// Adds a WebDAV (#153) or SMB (#155) library after checking that its folder can be listed.
    /// Returns an error message, or nil once the library is added and opening.
    func addNetworkLibrary(name: String, source: LibrarySource, password: String) async -> String? {
        let entryId = UUID().uuidString
        let client: RemoteFileClient
        let key: String
        let folderName: String
        switch source {
        case .webdav(let text, let user):
            guard let url = URL(string: text), let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme), url.host() != nil else {
                return "Enter the folder's address, starting with https:// or http://."
            }
            client = WebDAVClient(baseURL: url, user: user, password: password)
            key = "webdav://\(url.host() ?? "")\(url.port.map { ":\($0)" } ?? "")\(url.path(percentEncoded: false))"
            folderName = url.lastPathComponent.isEmpty || url.lastPathComponent == "/" ? (url.host() ?? "WebDAV") : url.lastPathComponent
        case .komga(let text, _), .kavita(let text):
            guard let url = URL(string: text), let scheme = url.scheme?.lowercased(), ["http", "https"].contains(scheme), let host = url.host() else {
                return "Enter the server's address, starting with https:// or http://."
            }
            guard !password.isEmpty else { return "Enter the API key or password." }
            client = Self.serverClient(source, password: password)!
            let kind = if case .komga = source { "komga" } else { "kavita" }
            key = "\(kind)://\(host)\(url.port.map { ":\($0)" } ?? "")\(url.path(percentEncoded: false))"
            folderName = kind == "komga" ? "Komga" : "Kavita"
        case .smb(let host, let share, let folder, let user):
            guard !host.isEmpty, !share.isEmpty else { return "Enter the server and the share's name." }
            client = SMBFileClient(host: host, share: share, folder: folder, user: user, password: password)
            let path = [share, folder].filter { !$0.isEmpty }.joined(separator: "/")
            key = "smb://\(host)/\(path)"
            folderName = (path as NSString).lastPathComponent
        default:
            return nil
        }
        do {
            _ = try await client.list("")
        } catch {
            client.close()
            return error.localizedDescription
        }
        client.close()
        if let existing = libraries.first(where: { $0.sourceKey == key }) {
            Keychain.setPassword(password, for: existing.id)
            await switchLibrary(to: existing.id)
            return nil
        }
        var entry = LibraryEntry(name: name.isEmpty ? folderName : name, source: source, folderName: folderName, sourceKey: key,
                                 settingsSuffix: libraries.isEmpty ? "" : nil)
        entry.id = entryId
        if entry.settingsSuffix.hasPrefix(".") { entry.settingsSuffix = ".\(entryId)" }
        Keychain.setPassword(password, for: entry.id)
        libraries.append(entry)
        await switchLibrary(to: entry.id)
        return nil
    }

    /// The client for a network library, with its password from the Keychain.
    private func client(for entry: LibraryEntry) -> RemoteFileClient? {
        let password = Keychain.password(for: entry.id) ?? ""
        switch entry.source {
        case .webdav(let text, let user):
            return URL(string: text).map { WebDAVClient(baseURL: $0, user: user, password: password) }
        case .smb(let host, let share, let folder, let user):
            return SMBFileClient(host: host, share: share, folder: folder, user: user, password: password)
        case .komga, .kavita:
            return Self.serverClient(entry.source, password: password)
        default:
            return nil
        }
    }

    /// A Komga (#156) or Kavita (#157) client.
    private static func serverClient(_ source: LibrarySource, password: String) -> RemoteFileClient? {
        switch source {
        case .komga(let text, let user):
            return URL(string: text).map { KomgaClient(baseURL: $0, user: user, password: password) }
        case .kavita(let text):
            return URL(string: text).map { KavitaClient(baseURL: $0, apiKey: password) }
        default:
            return nil
        }
    }

    /// Where a network library keeps the books it has downloaded.
    private static func mirrorFolder(for entry: LibraryEntry) -> URL {
        var url = URL.applicationSupportDirectory.appendingPathComponent("Network Libraries/\(entry.id)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        // Downloads can be fetched again, so they stay out of device backups.
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? url.setResourceValues(values)
        return url
    }

    /// Uses "iCloud Drive/Comic Reader/Books" when the user does not have a library folder yet.
    func useAppFolder() async {
        let root = await Task.detached { LibraryLocation.appDataRoot().url }.value
        let books = root.appendingPathComponent("Books", isDirectory: true)
        try? FileManager.default.createDirectory(at: books, withIntermediateDirectories: true)
        await addFilesLibrary(books)
    }

    func renameLibrary(_ id: String, to name: String) {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, let i = libraries.firstIndex(where: { $0.id == id }) else { return }
        libraries[i].name = name
        if id == currentLibraryId { libraryName = name }
    }

    func moveLibraries(from offsets: IndexSet, to destination: Int) {
        libraries.move(fromOffsets: offsets, toOffset: destination)
    }

    /// Takes a library off this device's list. Its books are not touched, and its synced data
    /// (progress, covers) stays in iCloud, so adding it again brings everything back. A library
    /// kept on the device keeps its folder in Files for the same reason.
    func removeLibrary(_ id: String) async {
        guard let entry = libraries.first(where: { $0.id == id }) else { return }
        libraries.removeAll { $0.id == id }
        clearSettings(of: entry)
        if entry.source.isNetwork {
            Keychain.delete(entry.id)
            let mirror = URL.applicationSupportDirectory.appendingPathComponent("Network Libraries/\(entry.id)", isDirectory: true)
            if id != currentLibraryId, !isAllLibraries { try? FileManager.default.removeItem(at: mirror) } else { removedMirror = mirror }
        }
        if isAllLibraries {
            // All Libraries shows the rest, or the one left on its own.
            let next = libraries.count > 1 ? LibraryEntry.allId : libraries.first?.id
            closeLibrary()
            currentLibraryId = nil
            if let next { await switchLibrary(to: next) } else { phase = .needsFolder }
            if let removedMirror { try? FileManager.default.removeItem(at: removedMirror) }
            removedMirror = nil
            if next == nil {
                LibraryList.currentId = nil
                LibraryLocation.clear()
            }
            return
        }
        guard id == currentLibraryId else { return }
        if let next = libraries.first {
            currentLibraryId = nil
            await switchLibrary(to: next.id)
            if let removedMirror { try? FileManager.default.removeItem(at: removedMirror) }
            removedMirror = nil
        } else {
            closeLibrary()
            if let removedMirror { try? FileManager.default.removeItem(at: removedMirror) }
            removedMirror = nil
            currentLibraryId = nil
            LibraryList.currentId = nil
            LibraryLocation.clear()
            phase = .needsFolder
        }
    }

    /// A removed network library's downloads, deleted once it has closed.
    @ObservationIgnored private var removedMirror: URL?

    /// Bumped whenever a library closes. Work started for a library (its opening, a rescan,
    /// cover and metadata callbacks) checks it after each wait and drops its results if another
    /// library has opened meanwhile: a rescan of a big library still running when the user
    /// switched used to put the old library's books back.
    @ObservationIgnored private var libraryGeneration = 0

    /// Per-device settings of a removed library, so adding the folder again starts fresh.
    private func clearSettings(of entry: LibraryEntry) {
        guard !entry.settingsSuffix.isEmpty else { return }
        let defaults = UserDefaults.standard
        for key in defaults.dictionaryRepresentation().keys where key.hasSuffix(entry.settingsSuffix) {
            defaults.removeObject(forKey: key)
        }
    }

    /// Closes the open library and opens another.
    func switchLibrary(to id: String) async {
        let all = id == LibraryEntry.allId
        guard all ? libraries.count > 1 : libraries.contains(where: { $0.id == id }) else { return }
        if id == currentLibraryId, phase == .ready { return }
        if phase == .ready {
            // The library screen stays up (and Settings with it), empty with a spinner,
            // until the other library's books are read.
            closeLibrary()
            isScanning = true
        } else {
            phase = .starting
        }
        if all {
            await openAllLibraries()
        } else if let entry = libraries.first(where: { $0.id == id }) {
            await open(entry)
        }
        isScanning = false
    }

    /// Stops everything the open library was doing and forgets its books.
    private func closeLibrary() {
        libraryGeneration += 1
        flushProgress()
        LibraryPosition.flush()
        openBook = nil
        watcher?.stop()
        watcher = nil
        cloudSync.stop()
        rescanTask?.cancel()
        downloadQueueTask?.cancel()
        downloadQueueTask = nil
        queuedDownloads = []
        metadataTask?.cancel()
        metadataTask = nil
        pendingSyncTask?.cancel()
        pendingSyncTask = nil
        pendingSync = CloudSync.Changes()
        if let covers { Task { await covers.setPaused(true) } }
        covers = nil
        remote?.close()
        remote = nil
        for part in parts.values {
            Task { await part.covers.setPaused(true) }
            part.remote?.close()
        }
        parts = [:]
        allLibraryBooks = []
        listOwners = [:]
        ownFolders = [:]
        store = nil
        index = nil
        libraryURL = nil
        books = []
        thumbnails = [:]
        coverRevision = [:]
        tagList = TagList()
        lists = LibraryLists()
        LibraryPosition.isSuspended = true
        selection = .all
        libraryPath = []
        LibraryPosition.isSuspended = false
        scrollMemory.clear()
        isScanning = false
    }

    private func resolve(bookmark: Data) -> URL? {
        var stale = false
        return try? URL(resolvingBookmarkData: bookmark, options: [], relativeTo: nil, bookmarkDataIsStale: &stale)
    }

    /// Opens a library from the list: finds its folder, then reads it like any library.
    private func open(_ entry: LibraryEntry) async {
        ActivityLog.note("open library \(entry.id)")
        currentLibraryId = entry.id
        LibraryList.currentId = entry.id
        LibraryScope.suffix = entry.settingsSuffix
        pinned = Self.loadPinned()
        let url: URL
        switch entry.source {
        case .files(let bookmark):
            var stale = false
            guard let resolved = try? URL(resolvingBookmarkData: bookmark, options: [], relativeTo: nil, bookmarkDataIsStale: &stale) else {
                errorMessage = "“\(entry.name)” can't be found. If it's on a drive or in another app, connect it and try again, or choose the folder again in Settings › Libraries."
                phase = .needsFolder
                return
            }
            _ = resolved.startAccessingSecurityScopedResource()
            if stale, let fresh = try? resolved.bookmarkData(options: [], includingResourceValuesForKeys: nil, relativeTo: nil),
               let i = libraries.firstIndex(where: { $0.id == entry.id }) {
                libraries[i].source = .files(bookmark: fresh)
            }
            url = resolved
        case .onDevice(let folder):
            url = LibraryList.onDeviceRoot.appendingPathComponent(folder, isDirectory: true)
            try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        case .webdav, .smb, .komga, .kavita:
            remote = client(for: entry)
            url = Self.mirrorFolder(for: entry)
        }
        let generation = libraryGeneration
        await openLibrary(at: url, folderName: entry.folderName, sourceKey: entry.sourceKey)
        guard generation == libraryGeneration, currentLibraryId == entry.id else { return }
        libraryName = entry.name
    }

    private func openLibrary(at url: URL, folderName: String, sourceKey: String?) async {
        let generation = libraryGeneration
        do {
            let isDemo = Self.isDemo
            let (store, index, dataRoot, isCloud) = try await Task.detached { () throws -> (RecordStore, LibraryIndex, URL, Bool) in
                let location: (url: URL, isCloud: Bool) = isDemo ? (DemoLibrary.dataRoot, false) : LibraryLocation.appDataRoot()
                let dataRoot = location.url, isCloud = location.isCloud
                let store = try RecordStore.open(dataRoot: dataRoot, folderName: folderName, sourceKey: sourceKey)
                let index = try LibraryIndex(url: URL.applicationSupportDirectory
                    .appendingPathComponent("Index", isDirectory: true)
                    .appendingPathComponent("\(store.info.libraryId).sqlite"))
                return (store, index, dataRoot, isCloud)
            }.value
            guard generation == libraryGeneration else { return }
            self.libraryURL = url
            self.libraryName = folderName
            self.store = store
            self.index = index
            readingHistory.attach(dataRoot: dataRoot)
            let covers = CoverService(store: store, thumbnailDirectory: cacheRoot.appendingPathComponent("Thumbnails/\(store.info.libraryId)", isDirectory: true))
            await covers.setHandler { [weak self] id, url in
                Task { @MainActor in
                    guard self?.libraryGeneration == generation else { return }
                    self?.noteCoverReady(id, url)
                }
            }
            await covers.setMetadataHandler { [weak self] id, metadata in
                Task { @MainActor in
                    guard self?.libraryGeneration == generation else { return }
                    self?.noteFileMetadata([id: metadata])
                }
            }
            await covers.setAllowsCloudDownloads(coverPolicy.allowsCloudDownloads)
            if let remote { await Self.setFetcher(of: covers, remote: remote) }
            coverPolicy.onChange = { [weak covers] allowed in
                Task { await covers?.setAllowsCloudDownloads(allowed) }
            }
            guard generation == libraryGeneration else { return }
            self.covers = covers
            // The cached book list and the covers already made, read in one go off the main
            // thread, so the library shows with its covers before the rescan finishes.
            let (cached, thumbs, tagList, lists) = await Task.detached(priority: .userInitiated) {
                ((try? index.allBooks()) ?? [], covers.existingThumbnails(), store.readTagList(), store.readLists())
            }.value
            guard generation == libraryGeneration else {
                await covers.setPaused(true)
                return
            }
            self.tagList = tagList
            self.lists = lists
            self.thumbnails = thumbs
            self.books = cached
            restorePosition()
            self.phase = .ready
            let caches = cacheRoot, oldNames = Self.oldPageCacheNames
            let pages = caches.appendingPathComponent(Self.pageCacheName, isDirectory: true)
            Task.detached(priority: .utility) {
                for name in oldNames {
                    try? FileManager.default.removeItem(at: caches.appendingPathComponent(name, isDirectory: true))
                }
                PageCache.trim(pages)
            }
            watcher = FolderWatcher(url: url) { [weak self] changed in
                Task { @MainActor in self?.folderChanged(at: changed) }
            }
            if isDemo {
                cloudSync.stop()
            } else {
                cloudSync.start(libraryId: store.info.libraryId, isCloud: isCloud)
                settingsSync.attach(dataRoot: dataRoot, isCloud: isCloud)
                let sync = settingsSync
                backups.backUpIfDue(settings: { try? sync.exportData() }, device: DeviceKind.name)
            }
            await rescan()
        } catch {
            guard generation == libraryGeneration else { return }
            errorMessage = "Could not open the library: \(error.localizedDescription)"
            phase = .needsFolder
        }
    }

    /// Reopens the sidebar item and the folders or series the user had open last time.
    private func restorePosition() {
        guard let saved = LibraryPosition.restore() else { return }
        guard exists(saved.selection) else { return }
        selection = saved.selection
        libraryPath = Array(saved.path.prefix { exists($0) })
        // The book that was at the top of the grid, which the grid scrolls to as it appears.
        if let anchor = saved.anchor {
            scrollMemory.set(.init(id: anchor.bookId, index: nil), for: anchor.list)
        }
    }

    /// Whether a saved sidebar item still has something to show.
    private func exists(_ item: SidebarItem) -> Bool {
        switch item {
        case .folder(let path): return catalog.folders[path] != nil
        case .seriesNamed(let name): return catalog.series.contains { $0.name.caseInsensitiveCompare(name) == .orderedSame }
        case .tag(let name): return summary.tags.contains { $0.id == name.lowercased() }
        case .author(let name): return catalog.authors.contains { $0.name.caseInsensitiveCompare(name) == .orderedSame }
        case .publisher(let name): return catalog.publishers.contains { $0.name.caseInsensitiveCompare(name) == .orderedSame }
        case .readingList(let id), .smartList(let id): return lists.list(id) != nil
        case .missing: return summary.counts[.missing] != nil
        default: return true
        }
    }

    /// Covers made since the grid last heard, put into `thumbnails` a few times a second.
    /// Every cell on screen reads `thumbnails`, so changing it once per finished cover redrew
    /// the whole visible library for each one while a big library's covers were being made.
    @ObservationIgnored private var readyCovers: [String: URL] = [:]
    @ObservationIgnored private var readyCoversTask: Task<Void, Never>?

    private func noteCoverReady(_ id: String, _ url: URL) {
        readyCovers[id] = url
        guard readyCoversTask == nil else { return }
        readyCoversTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(300))
            guard let self else { return }
            self.readyCoversTask = nil
            let ready = self.readyCovers
            self.readyCovers = [:]
            var thumbs = self.thumbnails
            var revisions = self.coverRevision
            for (id, url) in ready {
                thumbs[id] = url
                revisions[id, default: 0] += 1
            }
            self.thumbnails = thumbs
            self.coverRevision = revisions
        }
    }

    // MARK: Folders

    /// A book's cover image right now, read from disk if it is not in memory (long-press preview).
    func coverNow(for id: String) -> UIImage? {
        guard let url = thumbnails[id] else { return nil }
        return CoverMemoryCache.shared.imageNow(for: url, revision: coverRevision[id] ?? 0)
    }

    func isPinned(_ item: SidebarItem) -> Bool { pinned.contains(item) }

    func setPinned(_ item: SidebarItem, _ isPinned: Bool) {
        if isPinned {
            if !pinned.contains(item) { pinned.append(item) }
        } else {
            pinned.removeAll { $0 == item }
            // All Libraries shows each library's pins too, so unpinning there unpins it in the
            // library it came from (#158).
            if isAllLibraries { unpinInLibraries(item) }
        }
    }

    /// Whether a pinned item still has something to show: a folder or series can go away.
    func pinStillExists(_ item: SidebarItem) -> Bool { exists(item) }

    /// Per library (#148).
    private static var pinnedKey: String { LibraryScope.key("pinnedItems") }

    /// The pinned items, starting from the folders pinned before series could be (the old
    /// `pinnedFolders` list, kept as it was in case an older build runs again).
    private static func loadPinned() -> [SidebarItem] {
        let defaults = UserDefaults.standard
        if let keys = defaults.stringArray(forKey: pinnedKey) {
            return keys.compactMap(SidebarItem.init(storageKey:)).filter(\.isPinnable)
        }
        guard LibraryScope.suffix.isEmpty else { return [] }
        let folders = (defaults.stringArray(forKey: "pinnedFolders") ?? []).map(SidebarItem.folder)
        defaults.set(folders.map(\.storageKey), forKey: pinnedKey)
        return folders
    }

    // MARK: Scanning

    /// A change reported inside the library folder. Changes to books we already know (their
    /// download state flipping while covers are made, for example) need no rescan; new or
    /// moved files and folders do.
    private func folderChanged(at url: URL?) {
        if let url, let libraryURL {
            let root = libraryURL.standardizedFileURL.path
            var path = url.standardizedFileURL.path
            if path.hasPrefix(root + "/") {
                path = String(path.dropFirst(root.count + 1))
                // Hidden ".Name.cbz.icloud" placeholders stand for "Name.cbz".
                let name = (path as NSString).lastPathComponent
                if name.hasPrefix("."), name.hasSuffix(".icloud") {
                    let real = String(name.dropFirst().dropLast(".icloud".count))
                    path = ((path as NSString).deletingLastPathComponent as NSString).appendingPathComponent(real)
                }
                let known = isKnownBookPath(path)
                if known, FileManager.default.fileExists(atPath: url.path) || CloudFiles.isInCloud(url) { return }
            }
        }
        rescanSoon(delay: .seconds(2))
    }

    /// The paths of the books that are not missing, for `isKnownBookPath`, kept until the
    /// books change: iCloud reports each file again and again as it downloads.
    @ObservationIgnored private var knownPaths: (version: Int, paths: Set<String>)?

    /// Whether `path` is a book's file, or inside a book that is a folder of images.
    private func isKnownBookPath(_ path: String) -> Bool {
        if knownPaths?.version != booksVersion {
            knownPaths = (booksVersion, Set(books.lazy.filter { !$0.isMissing }.map(\.relativePath)))
        }
        guard let paths = knownPaths?.paths else { return false }
        var candidate = Substring(path)
        while true {
            if paths.contains(String(candidate)) { return true }
            guard let slash = candidate.lastIndex(of: "/") else { return false }
            candidate = candidate[..<slash]
        }
    }

    func rescanSoon(delay: Duration = .milliseconds(600)) {
        guard phase == .ready else { return }
        rescanTask?.cancel()
        rescanTask = Task {
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled else { return }
            await rescan(showProgress: false)
        }
    }

    /// Rescans the library folder. `showProgress` shows the spinner (for a rescan the user asked for).
    func rescan(showProgress: Bool = true) async {
        guard let libraryURL, let store, let index else { return }
        ActivityLog.note("rescan \(libraryName)")
        defer { ActivityLog.note("rescan done, \(books.count) books") }
        let generation = libraryGeneration
        // A USB drive unplugged, or another app's folder signed out (#149): keep the books as
        // they were rather than marking every one missing.
        // A network library lists its server first (#153, #155); if the server can't be
        // reached the books stay as they were.
        var listed: [ScannedBook]?
        var serverProgress: [String: ServerProgress] = [:]
        if let remote {
            if showProgress { isScanning = true }
            do {
                listed = try await RemoteScanner.scan(client: remote, mirror: libraryURL)
                if let server = remote as? ComicServerClient { serverProgress = await server.serverProgress() }
            } catch {
                guard generation == libraryGeneration else { return }
                if showProgress {
                    isScanning = false
                    errorMessage = "Couldn't reach “\(libraryName)”: \(error.localizedDescription)"
                }
                return
            }
            // Another library opened meanwhile.
            guard generation == libraryGeneration else { return }
        }
        let reachable = await Task.detached(operation: { FileManager.default.fileExists(atPath: libraryURL.path) }).value
        guard generation == libraryGeneration else { return }
        guard reachable else {
            if showProgress { errorMessage = "“\(libraryName)” can't be reached right now. If it's on a drive or in another app, connect it, then pull down in the sidebar to look again." }
            return
        }
        if showProgress { isScanning = true }
        defer { if showProgress, generation == libraryGeneration { isScanning = false } }
        let covers = covers
        let known = thumbnails
        let rules = fileNameRules
        scansRunning += 1
        defer {
            scansRunning -= 1
            if scansRunning == 0 {
                syncedDuringScan = [:]
                changedDuringScan = []
            }
        }
        do {
            let (scannedBooks, staleCovers, found, tagList, lists) = try await Task.detached(priority: .userInitiated) { () throws -> ([Book], [String], [String: URL], TagList, LibraryLists) in
                let scanned = listed ?? LibraryScanner.scan(root: libraryURL)
                var records = store.consolidatedRecords()
                if !serverProgress.isEmpty {
                    records = Self.applying(serverProgress, to: records, in: store, scanned: scanned)
                }
                // Covers edited on another device since this device made its thumbnail.
                let stale = records.compactMap { record -> String? in
                    covers?.thumbnailIsStale(bookId: record.bookId, record: record) == true ? record.bookId : nil
                }
                let books = try index.apply(scan: scanned, records: records, rules: rules)
                    .naturallySorted(by: \.relativePath)
                // Thumbnails already on disk, looked up here rather than on the main thread.
                var found: [String: URL] = [:]
                for book in books where known[book.id] == nil {
                    if let thumb = covers?.existingThumbnail(bookId: book.id) { found[book.id] = thumb }
                }
                return (books, stale, found, store.readTagList(), store.readLists())
            }.value
            // Another library opened while this one was being scanned: drop the results.
            guard generation == libraryGeneration else { return }
            // Lists made, changed or deleted on another device.
            if lists != self.lists { self.lists = lists }
            // Assigning redraws everything that shows books, so only do it when something changed.
            // Tags created, renamed or deleted on another device.
            if tagList != self.tagList {
                self.tagList = tagList
                updateSummary()
            }
            var updated = scannedBooks
            keepChangesMadeDuringScan(&updated, rules: rules)
            if updated != books { books = updated }
            matchNewVolumes()
            for id in staleCovers { await covers?.invalidate(bookId: id) }
            if !found.isEmpty || !staleCovers.isEmpty {
                // One assignment, made after the awaits above so covers finished meanwhile are kept.
                var thumbs = thumbnails
                thumbs.merge(found) { current, _ in current }
                for id in staleCovers { thumbs[id] = nil }
                thumbnails = thumbs
            }
            // Queue covers for everything else in the background; on-screen books go first.
            for book in books where thumbnails[book.id] == nil && !book.isMissing {
                requestCover(for: book, urgent: false)
            }
            readFileMetadata()
        } catch {
            errorMessage = "Could not scan the library: \(error.localizedDescription)"
        }
    }

    /// Puts back on a rescan's result what changed while it ran (see `scansRunning`): this
    /// device's own reading changes and finished downloads as they are in `books`, then records that arrived from
    /// other devices (applied by date, so they don't undo a newer change made here).
    private func keepChangesMadeDuringScan(_ updated: inout [Book], rules: FileNameRules) {
        guard !changedDuringScan.isEmpty || !syncedDuringScan.isEmpty else { return }
        let current = Dictionary(books.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
        for i in updated.indices {
            let id = updated[i].id
            if changedDuringScan.contains(id), let now = current[id] {
                updated[i].currentPage = now.currentPage
                updated[i].pageCount = now.pageCount
                updated[i].finished = now.finished
                updated[i].lastReadAt = now.lastReadAt
                // A download that finished while the scan listed the folder: the scan saw
                // the file still in iCloud, and the cloud badge stayed until another tap.
                if now.isDownloaded { updated[i].isDownloaded = true }
            }
            if let record = syncedDuringScan[id], !record.isRemoved {
                LibraryIndex.applyRecord(record, to: &updated[i])
                updated[i].refreshInfo(rules: rules)
            }
        }
    }

    /// Progress read on the server's own reader or another app (#156, #157) that is newer
    /// than any progress in the book's record: kept as the "server" device's progress, so it
    /// syncs and wins like any other device's.
    nonisolated private static func applying(_ progress: [String: ServerProgress], to records: [BookRecord], in store: RecordStore,
                                             scanned: [ScannedBook]) -> [BookRecord] {
        var result = records
        var indexByPath: [String: Int] = [:]
        for (i, record) in records.enumerated() where indexByPath[record.file.path] == nil { indexByPath[record.file.path] = i }
        let scannedByPath = Dictionary(scanned.map { ($0.relativePath, $0) }, uniquingKeysWith: { a, _ in a })
        for (path, server) in progress {
            let existing = indexByPath[path].map { result[$0] }
            if let date = existing?.progressDate, date >= server.updatedAt { continue }
            if let reset = existing?.progressReset?.updatedAt, reset >= server.updatedAt { continue }
            let entry = BookRecord.Progress(page: server.page, pageCount: server.pageCount, finished: server.finished, updatedAt: server.updatedAt)
            let book = scannedByPath[path]
            var record = existing ?? BookRecord(bookId: StableID.book(path: path), file: .init(path: path, size: book?.size, modified: book?.modified))
            guard record.progress["server"] != entry else { continue }
            record.progress["server"] = entry
            try? store.write(record)
            if let i = indexByPath[path] { result[i] = record } else { indexByPath[path] = result.count; result.append(record) }
        }
        return result
    }

    // MARK: Books

    func fileURL(for book: Book) -> URL? {
        let root = isAllLibraries ? part(of: book.id)?.part.url : libraryURL
        return root.map { book.relativePath.isEmpty ? $0 : $0.appendingPathComponent(book.relativePath) }
    }

    func requestCover(for book: Book, urgent: Bool) {
        guard thumbnails[book.id] == nil, let url = fileURL(for: book), let covers = coversFor(book.id) else { return }
        let ownBook = own(book)
        Task { await covers.request(ownBook, fileURL: url, urgent: urgent) }
    }

    func download(_ book: Book) async {
        // A second tap while it downloads does not start it again.
        guard let url = fileURL(for: book), !downloading.contains(book.id) else { return }
        downloading.insert(book.id)
        let id = book.id
        defer {
            downloading.remove(id)
            downloadProgress[id] = nil
        }
        do {
            let progress: @Sendable (Double) -> Void = { [weak self] fraction in
                Task { @MainActor in
                    guard let self, self.downloading.contains(id) else { return }
                    // Whole percents only, so the reader isn't redrawn on every byte.
                    let rounded = (fraction * 100).rounded() / 100
                    if self.downloadProgress[id] != rounded { self.downloadProgress[id] = rounded }
                }
            }
            if let remote = remoteFor(book.id) {
                try await RemoteMirror.download(client: remote, path: book.relativePath, format: book.format, to: url, progress: progress)
            } else {
                try await CloudFiles.download(url, expectedSize: book.size, progress: progress)
            }
            updateBook(book.id) { $0.isDownloaded = true }
            if downloadQueueTask == nil { readFileMetadata() }
        } catch {
            errorMessage = "Could not download \(book.title): \(error.localizedDescription)"
        }
    }

    /// A tap on a book in the library. A book only in iCloud is downloaded and the library
    /// stays as it is; the next tap opens it. A tap while it downloads does nothing.
    /// `tile`: the cover that was tapped, for the book to open from (#127).
    func activate(_ book: Book, from tile: ShelfFlight.Tile? = nil) async {
        if downloading.contains(book.id) || queuedDownloads.contains(book.id) { return }
        if !book.isDownloaded {
            await download(book)
        } else {
            await open(book, from: tile)
        }
    }

    /// Downloads several books, one after another.
    func download(_ ids: Set<String>) {
        let queued = Set(queuedDownloads)
        let wanted = books.filter { ids.contains($0.id) && !$0.isDownloaded && !$0.isMissing && !downloading.contains($0.id) && !queued.contains($0.id) }
        guard !wanted.isEmpty else { return }
        queuedDownloads += wanted.map(\.id)
        guard downloadQueueTask == nil else { return }
        downloadQueueTask = Task { [weak self] in
            while let self, !self.queuedDownloads.isEmpty {
                let next = self.queuedDownloads.removeFirst()
                if let book = self.book(id: next), !book.isDownloaded {
                    await self.download(book)
                }
            }
            self?.downloadQueueTask = nil
            self?.readFileMetadata()
        }
    }

    /// Removes several books from this iPad (they stay in iCloud).
    func removeDownloads(_ ids: Set<String>) {
        queuedDownloads.removeAll { ids.contains($0) }
        let targets = books.filter { ids.contains($0.id) && $0.isDownloaded && !$0.isMissing && canRemoveDownload(of: $0) }
            .compactMap { book in fileURL(for: book).map { (book.id, $0, remoteFor(book.id) != nil) } }
        guard !targets.isEmpty else { return }
        Task {
            let removed = await Task.detached(priority: .userInitiated) { () -> Set<String> in
                var removed: Set<String> = []
                for (id, url, isNetwork) in targets {
                    if isNetwork {
                        if (try? RemoteMirror.remove(url)) != nil { removed.insert(id) }
                    } else if CloudFiles.isInCloud(url), (try? CloudFiles.evict(url)) != nil {
                        removed.insert(id)
                    }
                }
                return removed
            }.value
            updateBooks(removed) { $0.isDownloaded = false }
            if removed.count < targets.count {
                errorMessage = "Some books could not be removed from this \(DeviceKind.name)."
            }
        }
    }

    func removeDownload(_ book: Book) {
        guard let url = fileURL(for: book) else { return }
        do {
            if remoteFor(book.id) != nil { try RemoteMirror.remove(url) } else { try CloudFiles.evict(url) }
            updateBook(book.id) { $0.isDownloaded = false }
        } catch {
            errorMessage = "Could not remove \(book.title) from this \(DeviceKind.name): \(error.localizedDescription)"
        }
    }

    /// Opens a book's pages, downloading it first if it is only in iCloud. `quiet` (reopening
    /// the reader after iOS ended the app, #66) neither downloads nor shows an error.
    func source(for book: Book, quiet: Bool = false) async -> BookSource? {
        guard let url = fileURL(for: book) else { return nil }
        if !book.isDownloaded || !CloudFiles.isDownloaded(url) {
            if quiet { return nil }
            await download(book)
            guard CloudFiles.isDownloaded(url) else { return nil }
        }
        do {
            let cache = cacheRoot.appendingPathComponent(Self.pageCacheName, isDirectory: true)
            return try await BookSourceFactory.open(url: url, format: book.format, cacheDirectory: cache)
        } catch {
            if !quiet { errorMessage = "Could not open \(book.title): \(error.localizedDescription)" }
            return nil
        }
    }

    @ObservationIgnored private var sceneObserver: NSObjectProtocol?

    /// When the app's last window closes but the app keeps running, the reader closes (its
    /// page already saved) and the next window reopens it from `ReaderRestore`, like a relaunch.
    private func watchWindowsClosing() {
        guard sceneObserver == nil else { return }
        sceneObserver = NotificationCenter.default.addObserver(forName: UIScene.didDisconnectNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                let left = UIApplication.shared.connectedScenes.count
                guard let self, left == 0, self.openBook != nil else { return }
                self.flushProgress()
                self.openBook = nil
            }
        }
    }

    /// Reopens the reader on the book that was open when iOS ended the app (#66). The page
    /// comes from the saved progress, as on any open. A book that is gone, missing or only in
    /// iCloud is skipped quietly, leaving the library.
    func restoreReader(bookId: String) async {
        guard !Self.isDemo, openBook == nil, let book = self.book(id: bookId), !book.isMissing, book.isDownloaded else { return }
        await open(book, restoring: true)
    }

    /// `restoring`: reopened after iOS ended the app, so no cover intro and no error messages.
    /// `tile`: the cover in the library it opens from, if any (#127).
    func open(_ book: Book, restoring: Bool = false, from tile: ShelfFlight.Tile? = nil) async {
        ActivityLog.note("opening \(book.relativePath)\(restoring ? " (restoring)" : "")")
        guard let source = await source(for: book, quiet: restoring) else { return }
        // iCloud has a newer copy of the book's record than this device (another device read
        // it since): give it a moment to arrive, so the book opens where it was left, and a
        // book finished elsewhere opens as Read rather than at this device's old page. If it
        // takes longer, the reader offers it when it comes (`offerLiveHandOff`).
        if let store = storeFor(book.id) {
            let id = ownId(book.id)
            await store.awaitCurrentCopy(bookId: id, timeout: .milliseconds(1500))
        }
        var current = self.book(id: book.id) ?? book
        let record = await record(for: book.id)
        // The newest position wins on open, even if it arrived from another device since the
        // last scan; so does a reset made on another device (a first open again).
        if let record {
            var synced = current
            LibraryIndex.applyProgress(record, to: &synced)
            if synced.currentPage != current.currentPage || synced.pageCount != current.pageCount
                || synced.finished != current.finished || synced.lastReadAt != current.lastReadAt {
                updateBook(book.id) {
                    $0.currentPage = synced.currentPage
                    $0.pageCount = synced.pageCount
                    $0.finished = synced.finished
                    $0.lastReadAt = synced.lastReadAt
                }
                current = self.book(id: book.id) ?? current
            }
        }
        // Where the reader will start, to compare with other devices.
        let start = ReaderState.startPage(for: current, pageCount: source.pageCount)
        var handOff: HandOff?
        if let other = record?.handOff(for: deviceId, openingAt: start), other.progress.page < source.pageCount {
            handOff = HandOff(deviceName: DeviceIdentity.displayName(for: other.device), page: other.progress.page)
        }
        // Hand-offs that arrive while this book is open (#138) start afresh, less this one.
        liveHandOff = nil
        offeredHandOffs = []
        if let other = record?.handOff(for: deviceId, openingAt: start) {
            offeredHandOffs.insert("\(book.id)|\(other.device)|\(other.progress.page)")
        }
        bookInfo = nil
        var options = record?.effectiveReaderOptions ?? ReaderOptions(updatedAt: .distantPast)
        if record == nil, let direction = current.direction { options.direction = ReaderOptions.Direction(rawValue: direction) }
        // Right-to-left manga by its ComicInfo.xml, when the book has no direction of its own (#75).
        if options.direction == nil, current.info.rightToLeft == true { options.direction = .rightToLeft }
        let intro = restoring ? nil : await coverIntro(for: current)
        // The cover flies in at full size (#127). Reading it takes a moment, unless it is still
        // in iCloud: then the thumbnail goes, and the full size fades in when it comes.
        if tile != nil, let intro, let url = intro.fullSizeURL, intro.fullSize == nil {
            let reading = Task { await CoverIntro.loadFullSize(url: url, key: intro.fullSizeKey) }
            var done = false
            Task { _ = await reading.value; done = true }
            for _ in 0..<15 where !done { try? await Task.sleep(for: .milliseconds(10)) }
        }
        // Something else may have opened in the meantime.
        if restoring, openBook != nil { return }
        let opening = OpenBook(book: current, source: source, handOff: handOff, options: options, intro: intro,
                               bookmarks: record?.pageBookmarks?.pages, pageTable: record?.pageTable)
        let flight = ShelfFlight.shared
        // A second tap while the first one's cover was already in the air.
        if flight.isFlying { return }
        // The next book, opened from a last page, still closes to the library's tiles.
        if openBook == nil { flight.forgetTile() }
        if let tile, openBook == nil, await flight.lift(from: tile, intro: intro, rightToLeft: (options.direction ?? readerDefaults.direction) == .rightToLeft) {
            // The cover hides the library now: the reader takes its place beneath it.
            await flight.land { openBook = opening }
        } else {
            openBook = opening
        }
        keepVolumesReady(around: current)
    }

    /// Average cover colours, so a book opened again gets its background at once.
    private let coverColors = NSCache<NSString, UIColor>()

    /// The cover intro for a book, from its library thumbnail (already on disk, so it is quick).
    private func coverIntro(for book: Book) async -> CoverIntro? {
        guard let thumbnailURL = thumbnails[book.id] else { return nil }
        let key = "\(book.id)|\(coverRevision[book.id] ?? 0)" as NSString
        let knownColor = coverColors.object(forKey: key)
        let store = storeFor(book.id), bookId = ownId(book.id)
        let loaded = await Task.detached(priority: .userInitiated) { () -> (image: UIImage, color: UIColor, fullSize: URL?)? in
            guard let data = try? Data(contentsOf: thumbnailURL), let decoded = UIImage(data: data) else { return nil }
            let image = decoded.preparingForDisplay() ?? decoded
            let color = knownColor ?? image.cgImage.flatMap { PageFilter.averageColor(of: $0) } ?? UIColor(white: 0.2, alpha: 1)
            return (image, color, store?.existingCoverURL(bookId: bookId))
        }.value
        guard let loaded else { return nil }
        coverColors.setObject(loaded.color, forKey: key)
        let firstOpen = book.lastReadAt == nil && (book.currentPage ?? 0) == 0 && !book.finished
        return CoverIntro(image: loaded.image, color: loaded.color, fullSizeURL: loaded.fullSize, fullSizeKey: key as String, waits: firstOpen)
    }

    /// The book's synced record, read fresh from the data folder.
    func record(for bookId: String) async -> BookRecord? {
        guard let store = storeFor(bookId) else { return nil }
        let id = ownId(bookId)
        return await Task.detached(priority: .userInitiated) { store.read(bookId: id) }.value
    }

    /// The book opened most recently, for the Resume button.
    var lastBook: Book? {
        books.filter { !$0.isMissing && $0.lastReadAt != nil }.max { ($0.lastReadAt ?? .distantPast) < ($1.lastReadAt ?? .distantPast) }
    }

    /// Recently read books, newest first.
    func recentBooks(limit: Int) -> [Book] {
        Array(books.filter { !$0.isMissing && $0.lastReadAt != nil }
            .sorted { ($0.lastReadAt ?? .distantPast) > ($1.lastReadAt ?? .distantPast) }
            .prefix(limit))
    }

    /// Marks several books as read, or resets them as unread (see `resetProgress`), with one
    /// change to `books`.
    func setFinished(_ ids: Set<String>, _ finished: Bool) {
        guard finished else {
            resetProgress(ids)
            return
        }
        let now = Date()
        let changed = updateBooks(ids) { book in
            let pageCount = book.pageCount ?? 1
            book.currentPage = finished ? max(0, pageCount - 1) : 0
            book.pageCount = pageCount
            book.finished = finished
            book.lastReadAt = now
        }
        let deviceId = deviceId
        updateRecords(changed) { record, book in
            record.file = .init(path: book.relativePath, size: book.size, modified: book.modified, fingerprint: record.file.fingerprint)
            record.setProgress(device: deviceId, page: book.currentPage ?? 0, pageCount: book.pageCount ?? 1, finished: finished, at: now)
        }
    }

    /// Sets the reading direction of several books.
    func setDirection(_ ids: Set<String>, _ direction: ReaderOptions.Direction) {
        let changed = updateBooks(ids) { $0.direction = direction.rawValue }
        let now = Date()
        updateRecords(changed) { record, _ in
            var options = record.effectiveReaderOptions
            options.direction = direction
            options.updatedAt = now
            record.readerOptions = options
            // Older versions only read `readerSettings`.
            record.readerSettings = .init(direction: direction, layout: .auto, updatedAt: now)
        }
    }

    /// Mark as Read, or Mark as Unread (which resets the book as if it had never been opened).
    func setFinished(_ book: Book, _ finished: Bool) {
        if finished {
            let pageCount = book.pageCount ?? 1
            saveProgress(bookId: book.id, page: max(0, pageCount - 1), pageCount: pageCount, finished: true, immediately: true)
        } else {
            resetProgress(book)
        }
    }

    /// Reading, from Book Info: a Read book goes back to Reading on the page it was on; an
    /// unread one counts as started on page 1.
    func markReading(_ book: Book) {
        guard book.status != .reading else { return }
        let pageCount = book.pageCount ?? 1
        let page = book.finished ? min(book.currentPage ?? 0, max(0, pageCount - 2)) : (book.currentPage ?? 0)
        saveProgress(bookId: book.id, page: page, pageCount: pageCount, finished: false, immediately: true, keepFinished: false)
    }

    /// Mark as Unread: resets reading progress as if the book had never been opened: no
    /// progress bar, status Unread, out of Continue Reading. This is the only way a book goes
    /// back to unread. Every device's position goes (see
    /// `BookRecord.progressReset`); the book's reader settings stay.
    func resetProgress(_ book: Book) {
        resetProgress([book.id])
    }

    /// Resets several books at once (Select mode), with one change to `books`.
    func resetProgress(_ ids: Set<String>) {
        for id in ids {
            progressTasks[id]?.cancel()
            progressTasks[id] = nil
            pendingProgress[id] = nil
        }
        if let reading = readingBook, ids.contains(reading.id) { readingBook = nil }
        let changed = updateBooks(ids) { book in
            book.currentPage = nil
            book.finished = false
            book.lastReadAt = nil
        }
        let now = Date()
        updateRecords(changed) { record, _ in record.resetProgress(at: now) }
    }

    /// Called on every page turn. The index updates at once; the synced record is written
    /// after a short pause so fast page flipping does not hammer iCloud. A finished book stays
    /// finished when its pages are turned back, unless `keepFinished` is false.
    func saveProgress(bookId: String, page: Int, pageCount: Int, finished: Bool? = nil, immediately: Bool = false, keepFinished: Bool = true) {
        let wasFinished = keepFinished && ((readingBook?.id == bookId ? readingBook : nil) ?? self.book(id: bookId))?.finished == true
        let isFinished = (finished ?? (page >= pageCount - 1)) || wasFinished
        let now = Date()
        let change: (inout Book) -> Void = {
            $0.currentPage = page
            $0.pageCount = pageCount
            $0.finished = isFinished
            $0.lastReadAt = now
        }
        let whileReading = !immediately && openBook?.id == bookId
        if whileReading, var reading = readingBook ?? self.book(id: bookId) {
            change(&reading)
            if let pending = bookmarksAfterReading, pending.id == bookId { reading.pageBookmarks = pending.pages }
            readingBook = reading
        } else {
            if readingBook?.id == bookId { readingBook = nil }
            updateBook(bookId, change)
        }
        guard let store = storeFor(bookId), let found = (whileReading ? readingBook : nil) ?? self.book(id: bookId) else { return }
        // In All Libraries the book's own library knows it by its own id.
        let book = own(found), ownBookId = book.id
        let deviceId = deviceId
        let index = whileReading ? indexFor(bookId) : nil
        // Returns the device that had finished the book, unknown to this one (the position is
        // then saved as finished: see `BookRecord.setProgress`), else nil.
        let write: @Sendable () -> String? = {
            try? index?.save(book)
            var record = store.read(bookId: ownBookId) ?? BookRecord(bookId: ownBookId, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
            record.file = .init(path: book.relativePath, size: book.size, modified: book.modified, fingerprint: record.file.fingerprint)
            let finishedElsewhere = record.setProgress(device: deviceId, page: page, pageCount: pageCount, finished: isFinished,
                                                       readAgain: !keepFinished, at: now)
            try? store.write(record)
            guard finishedElsewhere else { return nil }
            return record.currentProgress.filter { $0.key != deviceId && $0.value.finished }
                .max { $0.value.updatedAt < $1.value.updatedAt }?.key ?? ""
        }
        progressTasks[bookId]?.cancel()
        let token = UUID()
        let server = remoteFor(bookId) as? ComicServerClient, serverPath = book.relativePath
        pendingProgress[bookId] = immediately ? nil : (token, write)
        progressTasks[bookId] = Task.detached(priority: .utility) { [weak self] in
            if !immediately {
                try? await Task.sleep(for: .seconds(1))
                if Task.isCancelled { return }
            }
            let finishedBy = write()
            // Komga or Kavita hear about it too (#156, #157).
            await server?.pushProgress(path: serverPath, page: page, pageCount: pageCount, finished: isFinished || finishedBy != nil)
            // Written: nothing left for flushProgress (unless a newer write took its place).
            await MainActor.run {
                if self?.pendingProgress[bookId]?.token == token { self?.pendingProgress[bookId] = nil }
                if let finishedBy { self?.showFinishedElsewhere(bookId, by: finishedBy) }
            }
        }
    }

    /// Progress writes still waiting out `saveProgress`'s pause, so `flushProgress` can make them
    /// at once.
    @ObservationIgnored private var pendingProgress: [String: (token: UUID, write: @Sendable () -> String?)] = [:]

    /// Another device finished the book while this one still had it as Reading: it shows as
    /// Read here too, on the page it is on, and an open reader says so.
    private func showFinishedElsewhere(_ bookId: String, by device: String) {
        let wasShown = (readingBook?.id == bookId ? readingBook : nil)?.finished ?? self.book(id: bookId)?.finished ?? false
        updateBook(bookId) { $0.finished = true }
        guard !wasShown, openBook?.id == bookId, !device.isEmpty else { return }
        let key = "\(bookId)|\(device)|finished"
        guard !offeredHandOffs.contains(key) else { return }
        offeredHandOffs.insert(key)
        liveHandOff = LiveHandOff(bookId: bookId,
                                  handOff: HandOff(deviceName: DeviceIdentity.displayName(for: device), page: 0, finished: true))
    }

    /// Writes waiting progress now, when the app leaves the foreground, so the page is on disk
    /// before iOS can end the app (#66).
    func flushProgress() {
        guard !pendingProgress.isEmpty else { return }
        let writes = pendingProgress.values.map(\.write)
        for id in pendingProgress.keys { progressTasks[id]?.cancel() }
        pendingProgress = [:]
        for write in writes { _ = write() }
    }

    /// Sets a book's reading direction from Book Info (the reader saves its settings itself).
    func saveDirection(bookId: String, rightToLeft: Bool) {
        let direction: ReaderOptions.Direction = rightToLeft ? .rightToLeft : .leftToRight
        updateBook(bookId) { $0.direction = direction.rawValue }
        Task {
            var options = await record(for: bookId)?.effectiveReaderOptions ?? ReaderOptions()
            options.direction = direction
            options.updatedAt = Date()
            saveReaderOptions(bookId: bookId, options: options)
        }
    }

    /// Clears a book's own reader settings (#53), so it follows Book Defaults again. Written
    /// as an empty settings group with a new date, so it syncs and wins over older settings on
    /// other devices. Progress, favorite, bookmark, tags, cover and metadata stay.
    func resetReaderOptions(bookId: String) {
        saveReaderOptions(bookId: bookId, options: ReaderOptions(updatedAt: Date()))
    }

    /// The direction a book reads in: its own, else the default for books.
    func direction(of book: Book) -> ReaderOptions.Direction {
        let own = directionAfterReading?.id == book.id ? directionAfterReading?.direction : book.direction
        if let own = own.flatMap(ReaderOptions.Direction.init(rawValue:)) { return own }
        // A file that says it is right-to-left manga reads that way unless the book has its own (#75).
        return book.info.rightToLeft == true ? .rightToLeft : readerDefaults.direction
    }

    /// Saves a book's own reader settings to its synced record.
    func saveReaderOptions(bookId: String, options: ReaderOptions) {
        let newDirection = options.direction?.rawValue
        if openBook?.id == bookId {
            // Changing `books` redraws the whole library behind the reader, which in a big
            // library held up the main thread long enough to drop taps in the reader's
            // settings. The library learns the direction when the reader closes.
            directionAfterReading = (bookId, newDirection)
        } else {
            updateBook(bookId) { $0.direction = newDirection }
        }
        guard let book = self.book(id: bookId) else { return }
        // Older versions only read `readerSettings`, so keep its direction current too.
        let direction = options.direction ?? readerDefaults.direction
        updateRecord(book) { record in
            record.readerOptions = options
            record.readerSettings = .init(direction: direction, layout: .auto, updatedAt: options.updatedAt)
        }
    }

    // MARK: Favorite and Bookmarked

    /// Saves a book's bookmarked pages (from the reader) to its record and the index. The
    /// library's copy of the row catches up when the reader closes.
    func savePageBookmarks(bookId: String, pages: [Int]) {
        if openBook?.id == bookId {
            bookmarksAfterReading = (bookId, pages)
            if readingBook?.id == bookId { readingBook?.pageBookmarks = pages }
            try? indexFor(bookId)?.setPageBookmarks(pages, bookId: ownId(bookId))
        } else {
            updateBook(bookId) { $0.pageBookmarks = pages }
        }
        guard let book = self.book(id: bookId) else { return }
        let now = Date()
        updateRecord(book) { record in record.pageBookmarks = .init(pages: pages, updatedAt: now) }
    }

    /// Saves a book's page table (#165) to its record. Only the reader shows it, so the
    /// library's rows don't change.
    func savePageTable(bookId: String, table: BookRecord.PageTable) {
        guard let book = self.book(id: bookId) ?? readingBook.flatMap({ $0.id == bookId ? $0 : nil }) else { return }
        updateRecord(book) { record in record.pageTable = table }
    }

    func setFavorite(_ book: Book, _ favorite: Bool) {
        setFlags(book) { $0.favorite = favorite }
    }

    func setBookmarked(_ book: Book, _ bookmarked: Bool) {
        setFlags(book) { $0.bookmarked = bookmarked }
    }

    func setFavorite(_ ids: Set<String>, _ favorite: Bool) {
        setFlags(ids) { $0.favorite = favorite }
    }

    func setBookmarked(_ ids: Set<String>, _ bookmarked: Bool) {
        setFlags(ids) { $0.bookmarked = bookmarked }
    }

    private func setFlags(_ ids: Set<String>, _ change: @escaping @Sendable (inout BookRecord.Flags) -> Void) {
        let changed = updateBooks(ids) { book in
            var flags = BookRecord.Flags(favorite: book.favorite, bookmarked: book.bookmarked)
            change(&flags)
            book.favorite = flags.favorite
            book.bookmarked = flags.bookmarked
        }
        let now = Date()
        updateRecords(changed) { record, book in
            var flags = record.flags ?? .init(favorite: book.favorite, bookmarked: book.bookmarked)
            change(&flags)
            flags.updatedAt = now
            record.flags = flags
        }
    }

    private func setFlags(_ book: Book, _ change: @escaping @Sendable (inout BookRecord.Flags) -> Void) {
        var flags = BookRecord.Flags(favorite: book.favorite, bookmarked: book.bookmarked)
        change(&flags)
        let result = flags
        updateBook(book.id) {
            $0.favorite = result.favorite
            $0.bookmarked = result.bookmarked
        }
        updateRecord(book) { record in
            var flags = record.flags ?? .init(favorite: book.favorite, bookmarked: book.bookmarked)
            change(&flags)
            flags.updatedAt = Date()
            record.flags = flags
        }
    }

    // MARK: Ratings

    /// Sets (or with nil, removes) the star rating of one or many books (#84).
    func setRating(_ ids: Set<String>, _ value: Int?) {
        let changed = updateBooks(ids) { $0.rating = value }
        let now = Date()
        updateRecords(changed) { record, _ in record.rating = .init(value: value, updatedAt: now) }
    }

    /// The average of a group's rated books, or nil if none is rated.
    func averageRating(of group: SeriesGroup) -> Double? {
        let ratings = group.books.compactMap { book(id: $0.id)?.rating }
        guard !ratings.isEmpty else { return nil }
        return Double(ratings.reduce(0, +)) / Double(ratings.count)
    }

    // MARK: Reading lists

    var readingLists: [LibraryLists.Entry] { lists.shown(.reading) }

    /// A reading list's books in the list's order, missing ones included (they show dimmed).
    func listBooks(_ id: String) -> [Book] {
        (lists.list(id)?.bookIds ?? []).compactMap { book(id: $0) }
    }

    /// Makes a reading list, with books in it if given, and returns its id.
    @discardableResult
    func newReadingList(named name: String, with bookIds: [String] = []) -> String? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let entry = LibraryLists.Entry(name: trimmed, kind: .reading, bookIds: bookIds, position: lists.nextPosition(.reading))
        changeLists { $0.put(entry) }
        return entry.id
    }

    func addToReadingList(_ id: String, bookIds: [String]) {
        changeLists { $0.add(bookIds, to: id) }
    }

    /// Replaces a reading list's books, for reordering and removing (#83).
    func setListBooks(_ id: String, _ bookIds: [String]) {
        changeLists { lists in
            guard var entry = lists.list(id) else { return }
            entry.bookIds = bookIds
            lists.put(entry)
        }
    }

    func renameList(_ id: String, to name: String) {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        changeLists { lists in
            guard var entry = lists.list(id) else { return }
            entry.name = trimmed
            lists.put(entry)
        }
    }

    func moveList(_ id: String, by offset: Int) {
        changeLists { $0.move(id, by: offset) }
    }

    func deleteList(_ id: String) {
        changeLists { $0.delete(id) }
        setPinned(.readingList(id), false)
        setPinned(.smartList(id), false)
        if selection == .readingList(id) || selection == .smartList(id) { selection = .all }
    }

    /// Changes the lists here at once and in the synced `lists.json` in the background.
    func changeLists(_ change: @escaping @Sendable (inout LibraryLists) -> Void) {
        var updated = lists
        change(&updated)
        if isAllLibraries {
            lists = saveListsInAll(before: lists, after: updated)
            return
        }
        lists = updated
        guard let store else { return }
        Task.detached(priority: .utility) { _ = try? store.updateLists(change) }
    }

    /// The book after `bookId` where it was opened from: the next one in that grid or reading
    /// list, whatever series it is in, else the next volume of its own series (#83).
    func nextBook(after bookId: String) -> NextBook? {
        guard let current = self.book(id: bookId) else { return nil }
        if let context = readingContext, let at = context.ids.firstIndex(of: bookId) {
            guard let next = context.ids[(at + 1)...].lazy.compactMap({ self.book(id: $0) })
                .first(where: { !$0.isMissing && $0.id != bookId }) else { return nil }
            return NextBook(book: next, heading: heading(for: next, after: current, listName: context.listName))
        }
        let key = current.series.lowercased()
        guard let group = catalog.series.first(where: { $0.name.lowercased() == key }),
              let at = group.books.firstIndex(where: { $0.id == bookId }),
              let next = group.books[(at + 1)...].first(where: { !$0.isMissing }) else { return nil }
        return NextBook(book: next, heading: heading(for: next, after: current, listName: nil))
    }

    private func heading(for next: Book, after current: Book, listName: String?) -> String {
        if let listName { return "Next in \(listName)" }
        if !next.series.isEmpty, next.series.caseInsensitiveCompare(current.series) == .orderedSame {
            return "Next in \(next.series)"
        }
        return "Up Next"
    }

    /// The book Read Now is waiting on while it downloads; Not Now clears it (#83).
    @ObservationIgnored private var nextToOpen: String?

    /// Not Now on the last page: a download already started carries on, but the book no
    /// longer opens by itself when it is in.
    func cancelNextInReader() {
        nextToOpen = nil
    }

    /// Read Now on the reader's last page (#83): opens `book` in the reader in place of the
    /// finished one, downloading it first if it is only in iCloud. The reader stays open.
    func readNextInReader(_ book: Book) async {
        var book = self.book(id: book.id) ?? book
        nextToOpen = book.id
        if !book.isDownloaded {
            if downloading.contains(book.id) || queuedDownloads.contains(book.id) {
                // Already on its way (asked for earlier, then Not Now): wait for it.
                while downloading.contains(book.id) || queuedDownloads.contains(book.id) {
                    try? await Task.sleep(for: .milliseconds(300))
                }
            } else {
                await download(book)
            }
            guard let fresh = self.book(id: book.id), fresh.isDownloaded else { return }
            book = fresh
        }
        // Not Now while it downloaded, or the reader closed: the download is kept, but the
        // book waits for Read Now.
        guard nextToOpen == book.id, openBook != nil else { return }
        nextToOpen = nil
        // The finished book's progress goes into the library before the next one takes over.
        applyReadingProgress()
        await open(book)
    }

    // MARK: Filters and smart lists

    /// Plain words of a search or filter, matched like the library's search (#106): titles,
    /// folders, series, tags, authors and publishers (#81).
    func textMatcher(_ text: String?) -> (Book) -> Bool {
        guard let text, !text.trimmingCharacters(in: .whitespaces).isEmpty else { return { _ in true } }
        let query = SearchQuery(text)
        return { [self] book in
            query.matches(searchKey(book.title)) || query.matches(searchKey(book.folder))
                || query.matches(searchKey(book.series)) || book.tags.contains { query.matches(self.searchKey($0)) }
                || book.authors.contains { query.matches(self.searchKey($0)) }
                || (book.publisher.map { query.matches(self.searchKey($0)) } ?? false)
        }
    }

    var smartLists: [LibraryLists.Entry] { lists.shown(.smart) }

    /// A smart list's books, in its own sort if it has one (else `fallback`), cut to its limit.
    func smartListBooks(_ id: String, fallback: (sort: LibraryGridView.SortOrder, ascending: Bool)) -> [Book] {
        guard let list = lists.list(id), let filter = list.filter else { return [] }
        let now = Date()
        let text = textMatcher(filter.text)
        let matching = books.filter { !$0.isMissing && filter.matches($0, now: now, matchesText: text) }
        let sort = list.sort.flatMap(LibraryGridView.SortOrder.init(rawValue:)) ?? fallback.sort
        let ascending = list.sort == nil ? fallback.ascending : (list.ascending ?? sort.ascendingByDefault)
        let sorted = LibraryGridView.sorted(matching, by: sort, ascending: ascending, model: self)
        if let limit = list.limit, limit > 0 { return Array(sorted.prefix(limit)) }
        return sorted
    }

    /// Saves a smart list from the editor: a new one at the end of the section, or changes.
    func saveSmartList(id: String?, name: String, filter: LibraryFilter, sort: String?, ascending: Bool?, limit: Int?) {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        let existing = id.flatMap { lists.list($0) }
        var entry = existing ?? LibraryLists.Entry(name: trimmed, kind: .smart, position: lists.nextPosition(.smart))
        entry.name = trimmed
        entry.filter = filter
        entry.sort = sort
        entry.ascending = ascending
        entry.limit = limit
        let saved = entry
        changeLists { $0.put(saved) }
        if existing == nil { selection = .smartList(saved.id) }
    }

    /// Counts for the Smart Lists section, after a short pause, off the main thread.
    private func updateSmartCountsSoon() {
        let smart = lists.shown(.smart)
        guard !smart.isEmpty else {
            if !smartCounts.isEmpty { smartCounts = [:] }
            return
        }
        smartCountTask?.cancel()
        let books = books, keys = searchKeys
        smartCountTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            guard !Task.isCancelled else { return }
            let counts = await Task.detached(priority: .utility) { () -> [String: Int] in
                let now = Date()
                var counts: [String: Int] = [:]
                for list in smart {
                    guard let filter = list.filter else { continue }
                    let query = filter.text.map(SearchQuery.init)
                    func key(_ text: String) -> SearchKey { keys[text] ?? SearchKey(plain: text) }
                    let text: (Book) -> Bool = { book in
                        guard let query else { return true }
                        return query.matches(key(book.title)) || query.matches(key(book.folder)) || query.matches(key(book.series))
                            || book.tags.contains { query.matches(key($0)) } || book.authors.contains { query.matches(key($0)) }
                            || (book.publisher.map { query.matches(key($0)) } ?? false)
                    }
                    let count = books.lazy.filter { !$0.isMissing && filter.matches($0, now: now, matchesText: text) }.count
                    counts[list.id] = list.limit.map { min($0, count) } ?? count
                }
                return counts
            }.value
            guard let self, !Task.isCancelled, counts != self.smartCounts else { return }
            self.smartCounts = counts
        }
    }

    // MARK: Up Next

    private static let notInterestedKey = "upNextNotInterested"

    /// Series hidden from Up Next, by lower-cased name, with when; a series read again after
    /// that comes back (#85). Kept on this device.
    private var notInterested: [String: Date] {
        get { (UserDefaults.standard.dictionary(forKey: Self.notInterestedKey) as? [String: Date]) ?? [:] }
        set { UserDefaults.standard.set(newValue, forKey: Self.notInterestedKey) }
    }

    func hideFromUpNext(series: String) {
        var hidden = notInterested
        hidden[series.lowercased()] = Date()
        notInterested = hidden
        updateUpNext()
    }

    /// For each series with a volume Read or Reading: the volume part-way through (the one read
    /// last, if several), else the first unread volume after the last one read. Ordered by when
    /// the series was last read.
    private func updateUpNext() {
        let hidden = notInterested
        var found: [(id: String, last: Date)] = []
        for group in catalog.series where group.books.count > 1 {
            let members = group.books.compactMap { book(id: $0.id) }
            var lastRead: Date?
            var reading: Book?
            var lastFinished = -1
            for (i, book) in members.enumerated() {
                if let date = book.lastReadAt, date > (lastRead ?? .distantPast) { lastRead = date }
                switch book.status {
                case .reading:
                    if (book.lastReadAt ?? .distantPast) >= (reading?.lastReadAt ?? .distantPast) { reading = book }
                case .read: lastFinished = i
                case .unread: break
                }
            }
            guard reading != nil || lastFinished >= 0, let last = lastRead ?? (lastFinished >= 0 ? .distantPast : nil) else { continue }
            if let hiddenAt = hidden[group.name.lowercased()], last <= hiddenAt { continue }
            let next = reading ?? members[(lastFinished + 1)...].first { $0.status == .unread && !$0.isMissing }
            if let next { found.append((next.id, last)) }
        }
        let ids = found.sorted { $0.last > $1.last }.map(\.id)
        if ids != upNext {
            upNext = ids
            updateSummary()
        }
    }

    // MARK: Tags

    /// Applies one tag editor change to many books in one batched update (one `books` change and
    /// one background record pass), never one `setTags` call per book. Tags a book loses stay in
    /// the library's tag list, as they do from the single-book editor.
    func editTags(_ ids: Set<String>, _ edit: TagEdit) {
        func same(_ a: String, _ b: String) -> Bool { a.caseInsensitiveCompare(b) == .orderedSame }
        var changes: [String: [String]] = [:]
        var added: String?
        var lost: [String: String] = [:] // lowercased -> spelling, tags some book loses
        switch edit {
        case .add(let typed):
            let tag = typed.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !tag.isEmpty else { return }
            // An existing tag typed in another case is used as it is spelled already.
            let name = summary.tags.first { same($0.name, tag) }?.name
                ?? tagList.names.first { same($0, tag) } ?? tag
            added = name
            for id in ids {
                guard let book = self.book(id: id), !book.tags.contains(where: { same($0, name) }) else { continue }
                changes[id] = Self.cleaned(book.tags + [name])
            }
        case .remove(let tag):
            for id in ids {
                guard let book = self.book(id: id), let old = book.tags.first(where: { same($0, tag) }) else { continue }
                lost[old.lowercased()] = old
                changes[id] = book.tags.filter { !same($0, tag) }
            }
        case .clear:
            for id in ids {
                guard let book = self.book(id: id), !book.tags.isEmpty else { continue }
                for tag in book.tags { lost[tag.lowercased()] = tag }
                changes[id] = []
            }
        }
        // In All Libraries a library's tag list may lack a tag another library has (#158).
        let addToList = added.flatMap { tagList.contains($0) && !isAllLibraries ? nil : $0 }
        let keep = lost.values.filter { tagList.tags[TagList.key($0)] == nil }
        if addToList != nil || !keep.isEmpty {
            let libraries = isAllLibraries ? Set(changes.keys.compactMap { part(of: $0)?.part.entry.id }) : nil
            changeTagList(in: libraries) { list in
                let now = Date()
                for tag in keep { list.keep(tag, at: now) }
                if let addToList { list.add(addToList, at: now) }
            }
        }
        setTags(changes)
    }

    /// Renames a tag on every book that has it, or merges it into another tag of that name.
    func renameTag(_ old: String, to new: String) {
        let name = new.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        var changes: [String: [String]] = [:]
        for book in books where book.tags.contains(where: { $0.caseInsensitiveCompare(old) == .orderedSame }) {
            changes[book.id] = Self.cleaned(book.tags.map { $0.caseInsensitiveCompare(old) == .orderedSame ? name : $0 })
        }
        changeTagList { list in
            let now = Date()
            list.remove(old, at: now)
            list.add(name, at: now)
        }
        setTags(changes)
        if selection == .tag(old) { selection = .tag(name) }
    }

    /// Takes a tag off every book.
    func deleteTag(_ tag: String) {
        var changes: [String: [String]] = [:]
        for book in books where book.tags.contains(where: { $0.caseInsensitiveCompare(tag) == .orderedSame }) {
            changes[book.id] = book.tags.filter { $0.caseInsensitiveCompare(tag) != .orderedSame }
        }
        changeTagList { $0.remove(tag) }
        setTags(changes)
        if case .tag(let name) = selection, name.caseInsensitiveCompare(tag) == .orderedSame { selection = .all }
    }

    /// Changes the tag list here at once and in the synced `tags.json` in the background.
    /// In All Libraries `libraries` picks which libraries' lists change (nil: every library's).
    private func changeTagList(in libraries: Set<String>? = nil, _ change: @escaping @Sendable (inout TagList) -> Void) {
        change(&tagList)
        updateSummary()
        if isAllLibraries {
            let stores = parts.values.filter { libraries?.contains($0.entry.id) ?? true }.map(\.store)
            Task.detached(priority: .utility) {
                for store in stores { _ = try? store.updateTagList(change) }
            }
            return
        }
        guard let store else { return }
        Task.detached(priority: .utility) { _ = try? store.updateTagList(change) }
    }

    /// Trims, drops empty tags and duplicates (ignoring case), keeping the first spelling.
    private static func cleaned(_ tags: [String]) -> [String] {
        var seen: Set<String> = []
        return tags.compactMap { tag in
            let trimmed = tag.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, seen.insert(trimmed.lowercased()).inserted else { return nil }
            return trimmed
        }
    }

    /// Applies new tags to many books in one change to `books`, one index transaction and one
    /// background pass over the records.
    private func setTags(_ changes: [String: [String]]) {
        guard !changes.isEmpty else { return }
        var updated = books
        var changed: [Book] = []
        for (id, tags) in changes {
            guard let i = catalog.position[id], i < updated.count, updated[i].id == id, updated[i].tags != tags else { continue }
            updated[i].tags = tags
            changed.append(updated[i])
        }
        guard !changed.isEmpty else { return }
        books = updated
        if var reading = readingBook, let tags = changes[reading.id] {
            reading.tags = tags
            readingBook = reading
        }
        let indexes = indexGroups(changed), stores = storeGroups(changed), now = Date()
        Task.detached(priority: .utility) {
            for (index, books) in indexes { try? index.save(books) }
            for (store, books) in stores {
                for book in books {
                    var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                    record.tags = .init(value: book.tags, updatedAt: now)
                    try? store.write(record)
                }
            }
        }
    }

    // MARK: Covers

    /// Saves an edited cover: the recipe in the record and the rendered JPEG next to it, so other
    /// devices show it without the book. The rendered image is already rotated and cropped.
    func saveCover(_ shown: Book, edit: BookRecord.CoverEdit, rendered: CGImage) async {
        guard let store = storeFor(shown.id) else { return }
        let book = own(shown)
        if edit.isDefault {
            await resetCover(shown)
            return
        }
        do {
            try await Task.detached(priority: .userInitiated) {
                guard let full = ImageDecoder.jpegData(rendered, quality: 0.9) else { throw ArchiveError(message: "Could not encode the cover") }
                let scaled = try ImageDecoder.downsample(data: full, maxPixelSize: CoverService.sharedCoverHeight)
                guard let jpeg = ImageDecoder.jpegData(scaled, quality: 0.85) else { throw ArchiveError(message: "Could not encode the cover") }
                try store.writeCover(jpeg, bookId: book.id, custom: true)
                var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                record.cover = edit
                try store.write(record)
            }.value
            await refreshCover(shown)
        } catch {
            errorMessage = "Could not save the cover: \(error.localizedDescription)"
        }
    }

    /// Goes back to the default cover (the first page).
    func resetCover(_ shown: Book) async {
        guard let store = storeFor(shown.id) else { return }
        let book = own(shown)
        do {
            try await Task.detached(priority: .userInitiated) {
                try store.deleteCover(bookId: book.id, custom: true)
                var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                guard record.cover != nil else { return }
                // A default recipe, newer than the old edit, so other devices drop it too.
                record.cover = BookRecord.CoverEdit(page: 0)
                try store.write(record)
            }.value
            await refreshCover(shown)
        } catch {
            errorMessage = "Could not reset the cover: \(error.localizedDescription)"
        }
    }

    /// Throws away every cover this book has (an edit, the shared default cover, this device's
    /// thumbnail) and makes it again from the first page, as for a book just added. The record
    /// gets a fresh default recipe, so other devices see the newer date and rebuild theirs too.
    func regenerateCover(_ shown: Book) async {
        guard let store = storeFor(shown.id) else { return }
        let book = own(shown)
        do {
            try await Task.detached(priority: .userInitiated) {
                try store.deleteCover(bookId: book.id, custom: true)
                try store.deleteCover(bookId: book.id, custom: false)
                var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                record.cover = BookRecord.CoverEdit(page: 0)
                try store.write(record)
            }.value
            await refreshCover(shown)
        } catch {
            errorMessage = "Could not regenerate the cover: \(error.localizedDescription)"
        }
    }

    /// Regenerates the covers of several books (see `regenerateCover`).
    func regenerateCovers(_ ids: Set<String>) async {
        let targets = books.filter { ids.contains($0.id) && !$0.isMissing }
        guard !targets.isEmpty else { return }
        let groups = storeGroups(targets)
        await Task.detached(priority: .userInitiated) {
            let now = Date()
            for (store, book) in groups.flatMap({ group in group.books.map { (group.store, $0) } }) {
                try? store.deleteCover(bookId: book.id, custom: true)
                try? store.deleteCover(bookId: book.id, custom: false)
                var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                record.cover = BookRecord.CoverEdit(page: 0, updatedAt: now)
                try? store.write(record)
            }
        }.value
        for book in targets { await coversFor(book.id)?.invalidate(bookId: ownId(book.id)) }
        // One change each to the thumbnails and revisions, not one per book.
        var thumbs = thumbnails
        var revisions = coverRevision
        for book in targets {
            thumbs[book.id] = nil
            readyCovers[book.id] = nil
            revisions[book.id, default: 0] += 1
        }
        thumbnails = thumbs
        coverRevision = revisions
        for book in targets { requestCover(for: book, urgent: false) }
    }

    /// Opens the cover editor from the library. The editor downloads a book that is only in
    /// iCloud while it shows its spinner.
    func editCover(_ book: Book) async {
        let edit = await record(for: book.id)?.cover
        coverEditor = CoverEditorRequest(book: book, initialEdit: edit)
    }

    // MARK: Deleting missing books

    /// Deletes missing books from the library: their index rows, thumbnails, shared covers and
    /// synced data. Their records are replaced by a note that they were removed, so other
    /// devices drop them too. Books whose files are still there are left alone.
    func deleteFromLibrary(_ ids: Set<String>) {
        let targets = books.filter { ids.contains($0.id) && $0.isMissing }
        guard !targets.isEmpty else { return }
        let targetIds = Set(targets.map(\.id))
        // One transaction now, so a rescan that starts next cannot bring the rows back.
        for (index, owned) in indexGroups(targets) { try? index.delete(ids: owned.map(\.id)) }
        books.removeAll { targetIds.contains($0.id) }
        allLibraryBooks.removeAll { targetIds.contains($0.id) }
        var thumbs = thumbnails
        for id in targetIds { thumbs[id] = nil }
        thumbnails = thumbs
        let removals = targets.compactMap { book in storeFor(book.id).map { (store: $0, covers: coversFor(book.id), book: own(book)) } }
        Task.detached(priority: .utility) {
            let now = Date()
            for (store, covers, book) in removals {
                await covers?.invalidate(bookId: book.id)
                try? store.markRemoved(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified), at: now)
            }
        }
    }

    // MARK: File metadata

    /// Reads the metadata (ComicInfo.xml, #75) of books on this iPad that have not had it read
    /// yet, one book at a time in the background. Never downloads anything; books in iCloud get
    /// theirs when a cover is made or they are downloaded. Waits while a book is open.
    func readFileMetadata() {
        // All Libraries leaves this to each library's own scan.
        guard metadataTask == nil, !isAllLibraries else { return }
        let todo = books.filter { !$0.isMissing && $0.isDownloaded && !$0.metadataRead }
            .compactMap { book in fileURL(for: book).map { (id: book.id, url: $0, format: book.format) } }
        guard !todo.isEmpty else { return }
        metadataTask = Task { [weak self] in
            for item in todo {
                // Stay out of the way of the reader.
                await self?.waitForReaderToClose()
                guard self != nil, !Task.isCancelled else { break }
                let metadata = await Task.detached(priority: .utility) { () -> BookData? in
                    // A book removed from the iPad meanwhile is left for later.
                    guard CloudFiles.isDownloaded(item.url) else { return nil }
                    return MetadataReader.read(url: item.url, format: item.format) ?? BookData()
                }.value
                if let metadata { self?.noteFileMetadata([item.id: metadata]) }
            }
            self?.metadataTask = nil
        }
    }

    /// Collects metadata as it is read and puts it into `books` every few seconds, since each
    /// change to `books` redraws the library (and a new series name regroups it).
    private func noteFileMetadata(_ items: [String: BookData]) {
        pendingMetadata.merge(items) { _, new in new }
        guard metadataFlushTask == nil else { return }
        metadataFlushTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(6))
            self?.metadataFlushTask = nil
            self?.flushFileMetadata()
        }
    }

    private func flushFileMetadata() {
        // While a book is open the library waits; this runs again when the reader closes.
        guard openBook == nil, !pendingMetadata.isEmpty else { return }
        let items = pendingMetadata
        pendingMetadata = [:]
        let index = index, rules = fileNameRules
        Task.detached(priority: .utility) { try? index?.saveFileData(items, rules: rules) }
        updateBooks(Set(items.keys), save: false) { book in
            guard let data = items[book.id] else { return }
            book.fileData = data.isEmpty ? nil : data
            book.metadataRead = true
            book.refreshInfo(rules: rules)
        }
        // A file's own data can put a book in a matched series.
        matchNewVolumes()
    }

    // MARK: Book data

    /// Changes the user's own data (#76) on one or many books, with one change to `books` and
    /// one background pass over the records. `change` sets only the fields the user changed;
    /// a field set to nil (or an empty list) goes back to what the file says.
    func editBookData(_ ids: Set<String>, _ change: (inout BookData) -> Void) {
        let rules = fileNameRules
        let changed = updateBooks(ids) { book in
            var data = book.userData ?? BookData()
            change(&data)
            // Cleaned the way the record keeps it, so the library shows what syncs.
            let cleaned = BookRecord.Metadata(data).values
            book.userData = cleaned.isEmpty ? nil : cleaned
            book.refreshInfo(rules: rules)
        }
        let now = Date()
        updateRecords(changed) { record, book in
            record.metadata = .init(book.userData ?? BookData(), updatedAt: now)
        }
    }

    // MARK: Online lookup (#173, #174, #175)

    /// Puts online matches on books, with one change to `books` and one pass over the records,
    /// then writes ComicInfo.xml into their CBZ files if that is turned on.
    func applyOnlineMatches(_ matches: [String: BookRecord.Online]) {
        let rules = fileNameRules
        let changed = updateBooks(Set(matches.keys)) { book in
            book.online = matches[book.id]
            book.refreshInfo(rules: rules)
        }
        updateRecords(changed) { record, book in
            record.online = book.online
        }
        if lookupSettings.writeComicInfo { writeComicInfo(changed) }
    }

    /// Gives books new to a matched series the series' match (Settings › Online Lookup ›
    /// Match New Volumes, #174), worked out off the main thread.
    func matchNewVolumes() {
        guard lookupSettings.matchNewVolumes,
              books.contains(where: { $0.online?.isMatched == true }),
              books.contains(where: { $0.online == nil && !$0.isMissing }) else { return }
        let current = books, rules = fileNameRules, generation = libraryGeneration
        Task { [weak self] in
            let found = await Task.detached(priority: .utility) {
                LookupMatcher.inheritedMatches(current, rules: rules)
            }.value
            guard let self, !found.isEmpty, generation == self.libraryGeneration else { return }
            // Only books still unmatched: one may have been matched meanwhile.
            let still = found.filter { id, _ in self.book(id: id).map { $0.online == nil } ?? false }
            if !still.isEmpty { self.applyOnlineMatches(still) }
        }
    }

    /// Takes the online match off books; they show the file's data again.
    func removeOnlineMatch(_ ids: Set<String>) {
        let rules = fileNameRules
        let now = Date()
        let changed = updateBooks(ids) { book in
            book.online = .removed(at: now)
            book.refreshInfo(rules: rules)
        }
        updateRecords(changed) { record, book in
            record.online = book.online
        }
    }

    /// The books (not missing) the library files under a series.
    func bookIds(inSeries name: String) -> Set<String> {
        Set(books.filter { !$0.isMissing && $0.series.caseInsensitiveCompare(name) == .orderedSame }.map(\.id))
    }

    /// Whether ComicInfo.xml can be written into a book's file: a CBZ on this device, in a
    /// folder library (not a network server).
    func canWriteComicInfo(_ book: Book) -> Bool {
        book.format == .zip && !book.isMissing && book.isDownloaded && remoteFor(book.id) == nil
    }

    /// Writes each book's data, as the library shows it, into its CBZ file as ComicInfo.xml
    /// (#175), one file at a time in the background. Books that cannot be written are skipped.
    func writeComicInfo(_ targets: [Book]) {
        let items = targets.filter(canWriteComicInfo).compactMap { book in
            fileURL(for: book).map { (id: book.id, url: $0, xml: book.info.comicInfoXML(), title: book.title) }
        }
        guard !items.isEmpty else { return }
        Task.detached(priority: .utility) { [weak self] in
            var written: [String: BookData] = [:]
            var failed: [String] = []
            for item in items {
                do {
                    try ZipComicInfoWriter.write(item.xml, intoZipAt: item.url)
                    if let data = BookData.comicInfo(item.xml) { written[item.id] = data }
                } catch {
                    failed.append(item.title)
                }
            }
            let done = written, missed = failed
            await MainActor.run {
                guard let self else { return }
                // The files now say what was written.
                if !done.isEmpty { self.noteFileMetadata(done) }
                if !missed.isEmpty {
                    self.errorMessage = "Could not save ComicInfo.xml into \(missed.prefix(3).joined(separator: ", "))\(missed.count > 3 ? " and \(missed.count - 3) more" : "")."
                }
            }
        }
    }

    private static let lookupSettingsKey = "onlineLookup"

    private static func loadLookupSettings() -> LookupSettings {
        guard let data = UserDefaults.standard.data(forKey: lookupSettingsKey),
              let settings = try? JSONDecoder().decode(LookupSettings.self, from: data) else { return .standard }
        return settings
    }

    /// Distinct values already in the library, for the editor's suggestions.
    func knownValues(_ field: (Book) -> [String]) -> [String] {
        var seen: [String: String] = [:]
        for book in books where !book.isMissing {
            for value in field(book) where !value.isEmpty { seen[value.lowercased()] = seen[value.lowercased()] ?? value }
        }
        return Array(seen.values).naturallySorted()
    }

    private static let fileNameRulesKey = "fileNameRules"

    private static func loadFileNameRules() -> FileNameRules {
        guard let data = UserDefaults.standard.data(forKey: fileNameRulesKey),
              let rules = try? JSONDecoder().decode(FileNameRules.self, from: data) else { return .standard }
        return rules
    }

    /// Works out every book's data again with the new file name rules, off the main thread,
    /// after a short pause so a few quick changes run it once.
    private func applyFileNameRulesSoon() {
        rulesTask?.cancel()
        rulesTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(500))
            guard let self, !Task.isCancelled else { return }
            let rules = self.fileNameRules
            let current = self.books
            let updated = await Task.detached(priority: .userInitiated) { () -> [String: Book] in
                var result: [String: Book] = [:]
                for var book in current {
                    let before = book
                    book.refreshInfo(rules: rules)
                    if book != before { result[book.id] = book }
                }
                return result
            }.value
            guard !Task.isCancelled, rules == self.fileNameRules else { return }
            self.updateBooks(Set(updated.keys)) { book in
                if let new = updated[book.id] { book.copyInfo(from: new) }
            }
        }
    }

    /// The cover saved for a book (edited or default), for the Book Info sheet.
    func sharedCoverURL(for book: Book) -> URL? {
        storeFor(book.id)?.existingCoverURL(bookId: ownId(book.id))
    }

    private func refreshCover(_ book: Book) async {
        await coversFor(book.id)?.invalidate(bookId: ownId(book.id))
        thumbnails[book.id] = nil
        readyCovers[book.id] = nil
        coverRevision[book.id, default: 0] += 1
        requestCover(for: book, urgent: true)
    }

    /// Reads the record, applies `change`, and writes it back (merged with what is on disk).
    private func updateRecord(_ shown: Book, _ change: @escaping @Sendable (inout BookRecord) -> Void) {
        guard let store = storeFor(shown.id) else { return }
        let book = own(shown)
        Task.detached(priority: .utility) {
            var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
            change(&record)
            try? store.write(record)
        }
    }

    /// Puts the position reached in the reader into `books`, once, when the reader closes.
    /// All in one change to `books`: each change redraws the library and works out its counts
    /// again, and this runs as the reader closes.
    private func applyReadingProgress() {
        let direction = directionAfterReading, bookmarks = bookmarksAfterReading, reading = readingBook
        directionAfterReading = nil
        bookmarksAfterReading = nil
        readingBook = nil
        let ids = Set([direction?.id, bookmarks?.id, reading?.id].compactMap { $0 })
        guard !ids.isEmpty else { return }
        updateBooks(ids) { book in
            if let direction, direction.id == book.id { book.direction = direction.direction }
            if let bookmarks, bookmarks.id == book.id { book.pageBookmarks = bookmarks.pages }
            if let reading, reading.id == book.id {
                book.currentPage = reading.currentPage
                book.pageCount = reading.pageCount
                book.finished = reading.finished
                book.lastReadAt = reading.lastReadAt
            }
        }
        // Read to the end and closed: finished volumes can go (#168). Not when the next book
        // is opening in its place (it does this itself), since openBook is set again then.
        if let reading, reading.finished, openBook == nil { readerClosedForVolumes(reading) }
    }

    /// Changes several books with one assignment to `books` (each assignment redraws the
    /// library) and one index transaction. Returns the changed books.
    @discardableResult
    private func updateBooks(_ ids: Set<String>, save: Bool = true, _ change: (inout Book) -> Void) -> [Book] {
        guard !ids.isEmpty else { return [] }
        if scansRunning > 0 { changedDuringScan.formUnion(ids) }
        var all = books
        var changed: [Book] = []
        for i in all.indices where ids.contains(all[i].id) {
            change(&all[i])
            changed.append(all[i])
            if readingBook?.id == all[i].id { change(&readingBook!) }
        }
        guard !changed.isEmpty else { return [] }
        books = all
        if save {
            let groups = indexGroups(changed)
            Task.detached(priority: .utility) {
                for (index, saved) in groups { try? index.save(saved) }
            }
        }
        return changed
    }

    /// Reads each book's record, applies `change`, and writes it back, all in one background pass.
    private func updateRecords(_ books: [Book], _ change: @escaping @Sendable (inout BookRecord, Book) -> Void) {
        let groups = storeGroups(books)
        guard !groups.isEmpty else { return }
        Task.detached(priority: .utility) {
            for (store, books) in groups {
                for book in books {
                    var record = store.read(bookId: book.id) ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
                    change(&record, book)
                    try? store.write(record)
                }
            }
        }
    }

    private func updateBook(_ id: String, _ change: (inout Book) -> Void) {
        guard let i = catalog.position[id].flatMap({ $0 < books.count && books[$0].id == id ? $0 : nil })
                ?? books.firstIndex(where: { $0.id == id }) else { return }
        if scansRunning > 0 { changedDuringScan.insert(id) }
        change(&books[i])
        if readingBook?.id == id { change(&readingBook!) }
        // Saved off the main thread (a database write can wait on the disk), in order.
        guard let index = indexFor(id) else { return }
        let saved = own(books[i])
        Self.indexWrites.async { try? index.save(saved) }
    }

    /// Single-book index saves from `updateBook`, one after another so a later change to a
    /// book is never overwritten by an earlier one.
    private static let indexWrites = DispatchQueue(label: "IndexWrites", qos: .utility)
}

// MARK: - Sync (#137, #138, #139, #140)

extension AppModel {
    /// Hooks up iCloud change reports, settings arriving from other devices, and iCloud
    /// account changes. Called once at launch.
    fileprivate func watchSync() {
        cloudSync.onChanges = { [weak self] changes in self?.noteSyncChanges(changes) }
        settingsSync.onApplied = { [weak self] groups in self?.settingsArrived(groups) }
        identityObserver = NotificationCenter.default.addObserver(forName: .NSUbiquityIdentityDidChange, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.iCloudAccountChanged() }
        }
    }

    /// Sync Now, from Settings: asks iCloud again for anything not up to date, reads the
    /// shared settings, and rescans.
    func syncNow() {
        cloudSync.syncNow()
        settingsSync.pull()
        Task { await self.rescan() }
    }

    /// The app went to the background or came back: the iCloud watch pauses meanwhile.
    func setSyncActive(_ active: Bool) {
        cloudSync.setActive(active)
    }

    /// Signed out of iCloud, or into another account: the data folder moved (to the device, or
    /// to the other account's iCloud), so the library is opened again on the right one.
    private func iCloudAccountChanged() {
        reopenLibrary()
    }

    /// Opens the library (or All Libraries) again from its data folder, as after a restore.
    func reopenLibrary() {
        if phase == .ready, isAllLibraries {
            closeLibrary()
            isScanning = true
            Task {
                await self.openAllLibraries()
                self.isScanning = false
            }
            return
        }
        guard phase == .ready, libraryURL != nil, !Self.isDemo, let entry = currentLibrary else { return }
        closeLibrary()
        isScanning = true
        Task {
            await self.open(entry)
            self.isScanning = false
        }
    }

    private func settingsArrived(_ groups: Set<String>) {
        if groups.contains("bookDefaults") { readerDefaults.reload() }
        if groups.contains("fileNames") {
            let rules = Self.loadFileNameRules()
            if rules != fileNameRules { fileNameRules = rules }
        }
        // Library appearance and the reading switches are read by the views from
        // UserDefaults (@AppStorage), so they update by themselves.
    }

    /// Collects what arrived and applies it a moment later, so a first sync of thousands of
    /// records redraws the library a few times rather than once per file.
    private func noteSyncChanges(_ changes: CloudSync.Changes) {
        pendingSync.bookIds.formUnion(changes.bookIds)
        pendingSync.coverIds.formUnion(changes.coverIds)
        pendingSync.tags = pendingSync.tags || changes.tags
        pendingSync.lists = pendingSync.lists || changes.lists
        if changes.settings { settingsSync.pull() }
        // Another device's reading history (#181), for the stats if they have been looked at.
        if changes.history, readingHistory.isLoaded { readingHistory.reload() }
        guard pendingSyncTask == nil else { return }
        pendingSyncTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(500))
            guard let self else { return }
            self.pendingSyncTask = nil
            let changes = self.pendingSync
            self.pendingSync = CloudSync.Changes()
            await self.applySyncChanges(changes)
        }
    }

    private func applySyncChanges(_ changes: CloudSync.Changes) async {
        guard phase == .ready, let store else { return }
        let ids = changes.bookIds
        let (records, tagList, lists) = await Task.detached(priority: .utility) { () -> ([String: BookRecord], TagList?, LibraryLists?) in
            var records: [String: BookRecord] = [:]
            for id in ids {
                if let record = store.read(bookId: id) { records[id] = record }
            }
            return (records, changes.tags ? store.readTagList() : nil, changes.lists ? store.readLists() : nil)
        }.value

        if let lists, lists != self.lists { self.lists = lists }
        if let tagList, tagList != self.tagList {
            self.tagList = tagList
            updateSummary()
        }

        if !records.isEmpty {
            let known = Set(books.map(\.id))
            // A book deleted on another device, or one this device knows under another id:
            // the rescan sorts those out.
            if records.values.contains(where: { $0.isRemoved || !known.contains($0.bookId) }) { rescanSoon() }
            applyRecords(records)
            offerLiveHandOff(records)
        }

        // A cover edited on another device: its record and its .custom.jpg arrive separately,
        // in either order, so either one arriving is a reason to look at the thumbnail.
        let coverIds = changes.coverIds.union(records.values.filter { $0.cover != nil && thumbnails[$0.bookId] != nil }.map(\.bookId))
        if !coverIds.isEmpty { await syncedCoversChanged(coverIds) }
    }

    /// Puts other devices' progress, flags, tags, ratings and edits into the library. The open
    /// book's own position is left to the reader (see `offerLiveHandOff`).
    private func applyRecords(_ records: [String: BookRecord]) {
        if scansRunning > 0 { syncedDuringScan.merge(records) { _, new in new } }
        let rules = fileNameRules
        var all = books
        var changed: [Book] = []
        for i in all.indices {
            guard let record = records[all[i].id], !record.isRemoved else { continue }
            var book = all[i]
            LibraryIndex.applyRecord(record, to: &book)
            book.refreshInfo(rules: rules)
            guard book != all[i] else { continue }
            all[i] = book
            changed.append(book)
        }
        guard !changed.isEmpty else { return }
        books = all
        let index = index
        Task.detached(priority: .utility) { try? index?.save(changed) }
    }

    /// While a book is open, another device reading further on it offers a jump there, once
    /// per device and page.
    private func offerLiveHandOff(_ records: [String: BookRecord]) {
        guard let reading = readingBook ?? openBook?.book, let record = records[reading.id] else { return }
        // Finished on another device while this one still has it as Reading (its copy of the
        // record was behind): say so, and offer to close it. The book stays Read either way.
        if !reading.finished, let latest = record.latestProgress, latest.device != deviceId, latest.progress.finished {
            let key = "\(reading.id)|\(latest.device)|finished"
            guard !offeredHandOffs.contains(key) else { return }
            offeredHandOffs.insert(key)
            liveHandOff = LiveHandOff(bookId: reading.id,
                                      handOff: HandOff(deviceName: DeviceIdentity.displayName(for: latest.device),
                                                       page: latest.progress.page, finished: true))
            return
        }
        guard let other = record.handOff(for: deviceId, openingAt: reading.currentPage ?? 0),
              other.progress.page < (reading.pageCount ?? .max) else { return }
        let key = "\(reading.id)|\(other.device)|\(other.progress.page)"
        guard !offeredHandOffs.contains(key) else { return }
        offeredHandOffs.insert(key)
        liveHandOff = LiveHandOff(bookId: reading.id,
                                  handOff: HandOff(deviceName: DeviceIdentity.displayName(for: other.device), page: other.progress.page))
    }

    /// Covers made or edited on another device arrived: show each one whose thumbnail here is
    /// older (or that has none yet). The records are read in one background pass: a first
    /// sync brings thousands of covers.
    private func syncedCoversChanged(_ ids: Set<String>) async {
        guard let store else { return }
        var withThumbnail: [(id: String, thumb: URL)] = []
        for id in ids {
            guard let book = self.book(id: id), !book.isMissing else { continue }
            guard let thumb = thumbnails[id] else {
                // A cover that failed before (its download timed out, say) gets another go.
                await covers?.invalidate(bookId: id)
                requestCover(for: book, urgent: false)
                continue
            }
            withThumbnail.append((id, thumb))
        }
        guard !withThumbnail.isEmpty else { return }
        let items = withThumbnail
        // Only a cover edited (or reset) since this device made its thumbnail, or whose edited
        // cover file has changed since, needs a new one: the same test a rescan makes. The plain
        // cover's date is no guide: copying covers into iCloud, or another device's copy of the
        // same first page arriving, gives it a new date, and that made every thumbnail in the
        // library get made again.
        guard let covers else { return }
        let newer = await Task.detached(priority: .utility) { () -> [String] in
            items.compactMap { item in
                covers.thumbnailIsStale(bookId: item.id, record: store.read(bookId: item.id)) ? item.id : nil
            }
        }.value
        for id in newer {
            if let book = self.book(id: id) { await refreshCover(book) }
        }
    }
}

// MARK: - All Libraries (#158)

/// One library's parts while All Libraries is open.
struct LibraryPart {
    let entry: LibraryEntry
    let url: URL
    let store: RecordStore
    let index: LibraryIndex
    let covers: CoverService
    let remote: RemoteFileClient?
}

extension AppModel {
    /// Whether All Libraries is open rather than one library.
    var isAllLibraries: Bool { currentLibraryId == LibraryEntry.allId }

    /// Libraries hidden from All Libraries with the sidebar's Libraries section.
    var hiddenFromAll: Set<String> {
        get {
            _ = hiddenFromAllRevision
            return Set(UserDefaults.standard.stringArray(forKey: Self.hiddenFromAllKey) ?? [])
        }
        set {
            UserDefaults.standard.set(Array(newValue).sorted(), forKey: Self.hiddenFromAllKey)
            hiddenFromAllRevision += 1
            showAllLibraryBooks()
        }
    }

    private static let hiddenFromAllKey = "libraries.allHidden"

    /// Shows or hides one library's books in All Libraries.
    func setShownInAll(_ id: String, _ shown: Bool) {
        var hidden = hiddenFromAll
        if shown { hidden.remove(id) } else { hidden.insert(id) }
        // At least one library stays shown.
        guard hidden.count < libraries.count else { return }
        hiddenFromAll = hidden
    }

    /// The library a book is in, for Book Info in All Libraries.
    func libraryName(of book: Book) -> String? {
        part(of: book.id)?.part.entry.name
    }

    /// Separates a library's id from a book's own id in All Libraries' book ids. Neither
    /// contains it (library ids are UUIDs, book ids StableIDs).
    private static let partSeparator = "::"

    fileprivate static func allId(_ libraryId: String, _ bookId: String) -> String {
        libraryId + partSeparator + bookId
    }

    /// The library a book of All Libraries is in, and the book's id there. Nil when one
    /// library is open.
    fileprivate func part(of id: String) -> (part: LibraryPart, ownId: String)? {
        guard isAllLibraries, let range = id.range(of: Self.partSeparator),
              let part = parts[String(id[..<range.lowerBound])] else { return nil }
        return (part, String(id[range.upperBound...]))
    }

    /// The book's id in its own library.
    fileprivate func ownId(_ id: String) -> String { part(of: id)?.ownId ?? id }

    /// The book as its own library knows it (its own id), for its index and record.
    fileprivate func own(_ book: Book) -> Book {
        guard let found = part(of: book.id) else { return book }
        var own = book
        own.id = found.ownId
        own.folder = ownFolders[book.id] ?? book.folder
        return own
    }

    fileprivate func storeFor(_ id: String) -> RecordStore? { isAllLibraries ? part(of: id)?.part.store : store }
    fileprivate func indexFor(_ id: String) -> LibraryIndex? { isAllLibraries ? part(of: id)?.part.index : index }
    fileprivate func coversFor(_ id: String) -> CoverService? { isAllLibraries ? part(of: id)?.part.covers : covers }
    fileprivate func remoteFor(_ id: String) -> RemoteFileClient? { isAllLibraries ? part(of: id)?.part.remote : remote }

    /// Books grouped by the index they are saved in, each with its own id.
    fileprivate func indexGroups(_ books: [Book]) -> [(index: LibraryIndex, books: [Book])] {
        guard isAllLibraries else { return index.map { [($0, books)] } ?? [] }
        var grouped: [String: [Book]] = [:]
        for book in books {
            guard let found = part(of: book.id) else { continue }
            grouped[found.part.entry.id, default: []].append(own(book))
        }
        return grouped.compactMap { id, books in parts[id].map { ($0.index, books) } }
    }

    /// Books grouped by the store their records are in, each with its own id.
    fileprivate func storeGroups(_ books: [Book]) -> [(store: RecordStore, books: [Book])] {
        guard isAllLibraries else { return store.map { [($0, books)] } ?? [] }
        var grouped: [String: [Book]] = [:]
        for book in books {
            guard let found = part(of: book.id) else { continue }
            grouped[found.part.entry.id, default: []].append(own(book))
        }
        return grouped.compactMap { id, books in parts[id].map { ($0.store, books) } }
    }

    /// A network library's book is downloaded for its cover and deleted again; Komga and
    /// Kavita have covers of their own.
    fileprivate static func setFetcher(of covers: CoverService, remote: RemoteFileClient) async {
        await covers.setFetcher(.init(fetch: { book, url in
            try await RemoteMirror.download(client: remote, path: book.relativePath, format: book.format, to: url, progress: nil)
        }, discard: { url in try? RemoteMirror.remove(url) }, cover: (remote as? ComicServerClient).map { server in
            { book in try await server.cover(path: book.relativePath) }
        }))
    }

    /// The folder a library's books are in (or its downloads, for a network library), without
    /// opening it. Nil when a Files folder can't be found.
    fileprivate func folderURL(for entry: LibraryEntry) -> URL? {
        switch entry.source {
        case .files(let bookmark):
            var stale = false
            guard let url = try? URL(resolvingBookmarkData: bookmark, options: [], relativeTo: nil, bookmarkDataIsStale: &stale) else { return nil }
            _ = url.startAccessingSecurityScopedResource()
            return url
        case .onDevice(let folder):
            let url = LibraryList.onDeviceRoot.appendingPathComponent(folder, isDirectory: true)
            try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
            return url
        case .webdav, .smb, .komga, .kavita:
            return Self.mirrorFolder(for: entry)
        }
    }

    /// Opens every library's index, records and covers, and shows their books together. Each
    /// library shows its books as its last scan left them: opening one on its own rescans it.
    /// Reading, progress, favorites, ratings and edits go to the book's own library.
    fileprivate func openAllLibraries() async {
        currentLibraryId = LibraryEntry.allId
        LibraryList.currentId = LibraryEntry.allId
        LibraryScope.suffix = LibraryEntry.allSuffix
        pinned = Self.loadPinned()
        libraryName = "All Libraries"
        let generation = libraryGeneration
        var opened: [LibraryPart] = []
        var loaded: [Book] = []
        var thumbs: [String: URL] = [:]
        var unavailable: [String] = []
        var folders: [String: String] = [:]
        var allTags = TagList()
        var allLists = LibraryLists()
        var owners: [String: String] = [:]
        func abandon() async {
            for part in opened {
                await part.covers.setPaused(true)
                part.remote?.close()
            }
        }
        let dataRoot = await Task.detached { LibraryLocation.appDataRoot().url }.value
        for entry in libraries {
            guard let url = folderURL(for: entry) else {
                unavailable.append(entry.name)
                continue
            }
            let folderName = entry.folderName, sourceKey = entry.sourceKey
            let pair = try? await Task.detached { () throws -> (RecordStore, LibraryIndex) in
                let store = try RecordStore.open(dataRoot: dataRoot, folderName: folderName, sourceKey: sourceKey)
                let index = try LibraryIndex(url: URL.applicationSupportDirectory
                    .appendingPathComponent("Index", isDirectory: true)
                    .appendingPathComponent("\(store.info.libraryId).sqlite"))
                return (store, index)
            }.value
            guard let pair else {
                unavailable.append(entry.name)
                continue
            }
            let (store, index) = pair
            guard generation == libraryGeneration else { return await abandon() }
            let remote = entry.source.isNetwork ? client(for: entry) : nil
            let covers = CoverService(store: store, thumbnailDirectory: URL.cachesDirectory.appendingPathComponent("Thumbnails/\(store.info.libraryId)", isDirectory: true))
            let libraryId = entry.id
            await covers.setHandler { [weak self] id, url in
                Task { @MainActor in
                    guard self?.libraryGeneration == generation else { return }
                    self?.noteCoverReady(Self.allId(libraryId, id), url)
                }
            }
            await covers.setAllowsCloudDownloads(coverPolicy.allowsCloudDownloads)
            if let remote { await Self.setFetcher(of: covers, remote: remote) }
            opened.append(LibraryPart(entry: entry, url: url, store: store, index: index, covers: covers, remote: remote))
            let (books, existing, tags, lists) = await Task.detached(priority: .userInitiated) {
                ((try? index.allBooks()) ?? [], covers.existingThumbnails(), store.readTagList(), store.readLists())
            }.value
            guard generation == libraryGeneration else { return await abandon() }
            // Each library is a top-level folder, named after it.
            let prefix = Self.folderPrefix(of: entry)
            for var book in books {
                book.id = Self.allId(libraryId, book.id)
                folders[book.id] = book.folder
                book.folder = book.folder.isEmpty ? prefix : prefix + "/" + book.folder
                loaded.append(book)
            }
            for (id, url) in existing { thumbs[Self.allId(libraryId, id)] = url }
            allTags = allTags.merged(with: tags)
            for (id, list) in lists.lists where owners[id] == nil {
                var shown = list
                shown.bookIds = list.bookIds?.map { Self.allId(libraryId, $0) }
                allLists.lists[id] = shown
                owners[id] = libraryId
            }
        }
        parts = Dictionary(uniqueKeysWithValues: opened.map { ($0.entry.id, $0) })
        readingHistory.attach(dataRoot: dataRoot)
        let allCovers = opened.map(\.covers)
        coverPolicy.onChange = { allowed in
            for covers in allCovers { Task { await covers.setAllowsCloudDownloads(allowed) } }
        }
        thumbnails = thumbs
        ownFolders = folders
        listOwners = owners
        tagList = allTags
        lists = allLists
        pinned = mergedPins()
        allLibraryBooks = loaded
        let hidden = hiddenFromAll
        books = loaded.filter { book in !hidden.contains(where: { book.id.hasPrefix($0 + Self.partSeparator) }) }
        restorePosition()
        phase = .ready
        if !unavailable.isEmpty {
            errorMessage = "Not shown in All Libraries, because it can't be opened right now: \(unavailable.joined(separator: ", "))."
        }
    }

    /// Shows the books of the libraries not hidden, keeping changes made to the ones shown.
    fileprivate func showAllLibraryBooks() {
        guard isAllLibraries else { return }
        let shown = Dictionary(books.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
        allLibraryBooks = allLibraryBooks.map { shown[$0.id] ?? $0 }
        let hidden = hiddenFromAll
        books = allLibraryBooks.filter { book in !hidden.contains(where: { book.id.hasPrefix($0 + Self.partSeparator) }) }
    }
}

// MARK: - All Libraries' tags, lists, pins and folders (#158)

extension AppModel {
    /// The top-level folder a library's books are under in All Libraries.
    fileprivate static func folderPrefix(of entry: LibraryEntry) -> String {
        entry.name.replacingOccurrences(of: "/", with: "-")
    }

    /// All Libraries' own pins, then each library's, with folders under the library's folder.
    fileprivate func mergedPins() -> [SidebarItem] {
        var items = pinned
        for entry in libraries {
            let keys = UserDefaults.standard.stringArray(forKey: "pinnedItems" + entry.settingsSuffix) ?? []
            for item in keys.compactMap(SidebarItem.init(storageKey:)).filter(\.isPinnable) {
                let shown = Self.inAll(item, of: entry)
                if !items.contains(shown) { items.append(shown) }
            }
        }
        return items
    }

    /// A library's sidebar item as All Libraries has it.
    private static func inAll(_ item: SidebarItem, of entry: LibraryEntry) -> SidebarItem {
        guard case .folder(let path) = item else { return item }
        let prefix = folderPrefix(of: entry)
        return .folder(path.isEmpty ? prefix : prefix + "/" + path)
    }

    /// Takes an item unpinned in All Libraries off the pins of every library that has it.
    fileprivate func unpinInLibraries(_ item: SidebarItem) {
        let defaults = UserDefaults.standard
        for entry in libraries {
            let key = "pinnedItems" + entry.settingsSuffix
            guard let keys = defaults.stringArray(forKey: key) else { continue }
            let kept = keys.filter { key in
                guard let pinned = SidebarItem(storageKey: key) else { return true }
                return Self.inAll(pinned, of: entry) != item
            }
            if kept != keys { defaults.set(kept, forKey: key) }
        }
    }

    /// Saves the lists that `after` changed to the libraries they belong to, and returns the
    /// lists to show. A new list goes to the library of its first book, else the first library
    /// shown. A reading list keeps only books of its own library.
    fileprivate func saveListsInAll(before: LibraryLists, after: LibraryLists) -> LibraryLists {
        var shown = after
        var writes: [String: [LibraryLists.Entry]] = [:]
        var dropped = false
        for (id, entry) in after.lists where before.lists[id] != entry {
            let firstBook = entry.bookIds?.lazy.compactMap { self.part(of: $0)?.part.entry.id }.first
            let fallback = libraries.first { !hiddenFromAll.contains($0.id) && parts[$0.id] != nil }?.id
            guard let owner = listOwners[id] ?? firstBook ?? fallback else { continue }
            listOwners[id] = owner
            var kept = entry
            kept.bookIds = entry.bookIds?.filter { part(of: $0)?.part.entry.id == owner }
            if kept.bookIds?.count != entry.bookIds?.count {
                dropped = true
                shown.lists[id] = kept
            }
            var own = kept
            own.bookIds = kept.bookIds?.map { ownId($0) }
            writes[owner, default: []].append(own)
        }
        if dropped {
            errorMessage = "A reading list belongs to one library, so books from other libraries weren't added to it."
        }
        let targets = writes.compactMap { id, entries in parts[id].map { (store: $0.store, entries: entries) } }
        Task.detached(priority: .utility) {
            for (store, entries) in targets {
                _ = try? store.updateLists { lists in
                    for entry in entries { lists.lists[entry.id] = entry }
                }
            }
        }
        return shown
    }
}


// MARK: - Backups (#167) and next volumes (#168)

extension AppModel {
    /// Backs up now, from Settings › Backups.
    func backUpNow() async {
        await backups.backUp(settings: try? settingsSync.exportData(), device: DeviceKind.name)
    }

    /// Restores a backup: first a backup of how things are now (so the restore can be undone),
    /// then the backup's data and settings, then the library opens again to show them.
    func restoreBackup(from folder: URL) async -> Bool {
        flushProgress()
        guard await backups.backUp(settings: try? settingsSync.exportData(), device: DeviceKind.name) else { return false }
        guard await backups.restoreData(from: folder) != nil else { return false }
        if let settings = await Task.detached(priority: .userInitiated, operation: { DataBackup.settings(in: folder) }).value {
            _ = try? settingsSync.importData(settings)
        }
        reopenLibrary()
        return true
    }

    /// Settings › Downloads: how many of the next volumes to keep downloaded (0 is off).
    static let nextVolumesKey = "downloads.nextVolumes"
    /// Settings › Downloads: take finished volumes of the series off the device.
    static let removeFinishedKey = "downloads.removeFinished"

    /// While a book is read (#168): downloads the next volumes of its series that are only in
    /// iCloud or on the server, and, if asked, takes finished volumes of the series off the
    /// device (they stay in iCloud or on the server). Libraries kept on the device have nothing
    /// to download or remove.
    func keepVolumesReady(around book: Book) {
        let defaults = UserDefaults.standard
        let count = defaults.object(forKey: Self.nextVolumesKey) as? Int ?? 1
        let removeFinished = defaults.bool(forKey: Self.removeFinishedKey)
        guard count > 0 || removeFinished, canRemoveDownload(of: book) else { return }
        guard let series = seriesVolumes(of: book), let at = series.firstIndex(where: { $0.id == book.id }) else { return }
        if count > 0 {
            let next = series[(at + 1)...].filter { !$0.isMissing }.prefix(count)
            let wanted = Set(next.filter { !$0.isDownloaded }.map(\.id))
            if !wanted.isEmpty { download(wanted) }
        }
        if removeFinished { removeFinishedVolumes(in: series, keeping: book.id) }
    }

    /// The volumes of `book`'s series in order, as they are now. The catalog's series groups
    /// are only rebuilt when the library's shape changes, so their copies of each book can
    /// have an old Read mark or download state: each is looked up again.
    private func seriesVolumes(of book: Book) -> [Book]? {
        let key = book.series.lowercased()
        guard !key.isEmpty, let group = catalog.series.first(where: { $0.name.lowercased() == key }) else { return nil }
        return group.books.map { self.book(id: $0.id) ?? $0 }
    }

    /// When the reader closes on a Read book (#168): with Remove Finished Volumes on, the
    /// series' Read volumes come off the device straight away, this one included.
    func readerClosedForVolumes(_ book: Book) {
        guard UserDefaults.standard.bool(forKey: Self.removeFinishedKey), canRemoveDownload(of: book),
              let fresh = self.book(id: book.id), fresh.finished, let series = seriesVolumes(of: fresh) else { return }
        removeFinishedVolumes(in: series, keeping: nil)
    }

    /// Takes the Read volumes in `series` off the device, except `keeping` and the open book.
    private func removeFinishedVolumes(in series: [Book], keeping: String?) {
        let done = series.filter { other in
            guard other.id != keeping, other.id != openBook?.id, other.finished, other.isDownloaded, !other.isMissing,
                  canRemoveDownload(of: other) else { return false }
            // Only copies that can be fetched again: from iCloud, or from the server.
            if remoteFor(other.id) != nil { return true }
            return fileURL(for: other).map(CloudFiles.isInCloud) == true
        }
        if !done.isEmpty { removeDownloads(Set(done.map(\.id))) }
    }
}

// MARK: - Reading history (#181)

extension AppModel {
    /// A book as the reading history knows it: its library's data folder id and its own id
    /// there, the same in one library or All Libraries.
    func historyBook(_ book: Book, pageCount: Int, wasFinished: Bool) -> ReadingHistory.BookRef? {
        guard let libraryId = storeFor(book.id)?.info.libraryId else { return nil }
        let info = (books.first { $0.id == book.id } ?? book).info
        return ReadingHistory.BookRef(libraryId: libraryId, bookId: ownId(book.id), title: book.title,
                                      series: info.series, number: info.number, authors: info.authors, pageCount: pageCount,
                                      wasFinished: wasFinished)
    }

    /// The authors of the history's books as their libraries have them now (by
    /// `ReadingSession.bookKey`), so an author added after the book was read counts (#181).
    /// From each library's index on this device: open ones as they are, others read from disk.
    func historyAuthors(_ sessions: [ReadingSession]) async -> [String: [String]] {
        var wanted: [String: Set<String>] = [:]
        for session in sessions { wanted[session.libraryId, default: []].insert(session.bookId) }
        var open: [String: LibraryIndex] = [:]
        if let store, let index { open[store.info.libraryId] = index }
        for part in parts.values { open[part.store.info.libraryId] = part.index }
        let jobs = wanted.map { (libraryId: $0.key, ids: Array($0.value), index: open[$0.key]) }
        return await Task.detached(priority: .userInitiated) {
            var result: [String: [String]] = [:]
            for job in jobs {
                var index = job.index
                if index == nil {
                    let url = URL.applicationSupportDirectory.appendingPathComponent("Index/\(job.libraryId).sqlite")
                    if FileManager.default.fileExists(atPath: url.path) { index = try? LibraryIndex(url: url) }
                }
                guard let index, let books = try? index.books(ids: job.ids) else { continue }
                for book in books { result[job.libraryId + "/" + book.id] = book.authors }
            }
            return result
        }.value
    }

    /// The cover of a book in the history, from any library: this device's thumbnail if it
    /// made one, else the cover in the library's data folder.
    nonisolated static func historyCover(libraryId: String, bookId: String, dataRoot: URL?) -> URL? {
        let fm = FileManager.default
        let thumbnail = URL.cachesDirectory.appendingPathComponent("Thumbnails/\(libraryId)/\(bookId).jpg")
        if fm.fileExists(atPath: thumbnail.path) { return thumbnail }
        guard let dataRoot else { return nil }
        let covers = dataRoot.appendingPathComponent("Libraries/\(libraryId)/covers", isDirectory: true)
        for name in ["\(bookId).custom.jpg", "\(bookId).jpg"] {
            let url = covers.appendingPathComponent(name)
            if fm.fileExists(atPath: url.path) { return url }
        }
        return nil
    }
}

extension AppModel {
    /// Tells the reading history what the reader shows (#181). `wasFinished`: the book was
    /// Read when the reader opened it, so reaching its end again doesn't count as finishing.
    /// The reader of `state`'s book closed: its session ends.
    func endReading(_ state: ReaderState) {
        guard let ref = historyBook(state.book, pageCount: state.pageCount, wasFinished: false) else {
            readingHistory.endReading()
            return
        }
        readingHistory.endReading(libraryId: ref.libraryId, bookId: ref.bookId)
    }

    func noteReading(_ state: ReaderState, wasFinished: Bool, resumed: Bool = false) {
        guard let ref = historyBook(state.book, pageCount: state.pageCount, wasFinished: wasFinished) else { return }
        readingHistory.noteReading(ref, pages: state.currentPages, finished: state.isOnLastScreen && state.spreads.count > 1,
                                   resumed: resumed)
    }
}
