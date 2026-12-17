import Foundation

/// Reads and writes one library's open data folder:
///
///     Libraries/<libraryId>/
///       library.json
///       tags.json
///       books/<bookId>.json
///       covers/<bookId>.jpg
///       covers/<bookId>.custom.jpg
///
/// All writes are atomic and go through NSFileCoordinator, and records are merged with
/// whatever is already on disk (and any iCloud conflict versions) so no device's edits are lost.
public final class RecordStore: @unchecked Sendable {
    public let root: URL
    public let info: LibraryInfo
    public var booksDirectory: URL { root.appendingPathComponent("books", isDirectory: true) }
    public var coversDirectory: URL { root.appendingPathComponent("covers", isDirectory: true) }

    private let fileManager = FileManager()

    public init(root: URL, info: LibraryInfo) throws {
        self.root = root
        self.info = info
        try fileManager.createDirectory(at: booksDirectory, withIntermediateDirectories: true)
        try fileManager.createDirectory(at: coversDirectory, withIntermediateDirectories: true)
    }

    /// Finds the data folder for a library folder name under `dataRoot/Libraries`, or creates one.
    ///
    /// A new library gets an id worked out from the folder name (`StableID`), so two devices that
    /// pick the same folder before iCloud has synced end up in the same data folder. If several
    /// data folders do claim the same folder name, every device keeps the same one (the one with
    /// the worked-out id, else the lowest id) and merges the others into it. The others are left
    /// in place, so a device still writing to one loses nothing; merging again is harmless.
    ///
    /// `sourceKey` (#148) identifies a library that is not a Files folder (see
    /// `LibraryInfo.sourceKey`); it takes the folder name's place in matching and in the id.
    public static func open(dataRoot: URL, folderName: String, sourceKey: String? = nil) throws -> RecordStore {
        let matchKey = sourceKey ?? folderName
        let libraries = dataRoot.appendingPathComponent("Libraries", isDirectory: true)
        let fm = FileManager()
        try fm.createDirectory(at: libraries, withIntermediateDirectories: true)
        let decoder = RecordCoding.decoder()
        let candidates = (try? fm.contentsOfDirectory(at: libraries, includingPropertiesForKeys: nil)) ?? []
        var matches: [(dir: URL, info: LibraryInfo)] = []
        for dir in candidates {
            let infoURL = dir.appendingPathComponent("library.json")
            if let data = Self.coordinatedRead(infoURL),
               let info = try? decoder.decode(LibraryInfo.self, from: data),
               info.matchKey == matchKey {
                matches.append((dir, info))
            }
        }

        let preferredId = StableID.library(folderName: matchKey)
        guard !matches.isEmpty else {
            let info = LibraryInfo(libraryId: preferredId, folderName: folderName, sourceKey: sourceKey)
            let dir = libraries.appendingPathComponent(info.libraryId, isDirectory: true)
            let store = try RecordStore(root: dir, info: info)
            let infoURL = dir.appendingPathComponent("library.json")
            // Another device may have made this same folder already, its file not listed yet.
            if Self.coordinatedRead(infoURL) == nil {
                try Self.coordinatedWrite(try RecordCoding.encoder().encode(info), to: infoURL)
            }
            try store.writeSchemaDoc(into: dataRoot)
            return store
        }

        matches.sort { a, b in
            let aPreferred = a.info.libraryId == preferredId, bPreferred = b.info.libraryId == preferredId
            if aPreferred != bPreferred { return aPreferred }
            return a.info.libraryId < b.info.libraryId
        }
        let store = try RecordStore(root: matches[0].dir, info: matches[0].info)
        for other in matches.dropFirst() where other.dir.standardizedFileURL != store.root.standardizedFileURL {
            try? store.absorb(libraryAt: other.dir)
        }
        return store
    }

    /// Copies every library kept under `source` (a data root, holding `Libraries/`) into
    /// `dataRoot`, merging with what is already there. Used to carry data kept on the device
    /// (builds without iCloud) into iCloud once iCloud is turned on. Safe to run more than once.
    public static func importLibraries(from source: URL, into dataRoot: URL) throws {
        let libraries = source.appendingPathComponent("Libraries", isDirectory: true)
        let dirs = (try? FileManager().contentsOfDirectory(at: libraries, includingPropertiesForKeys: nil)) ?? []
        let decoder = RecordCoding.decoder()
        for dir in dirs {
            guard let data = Self.coordinatedRead(dir.appendingPathComponent("library.json")),
                  let info = try? decoder.decode(LibraryInfo.self, from: data) else { continue }
            let store = try open(dataRoot: dataRoot, folderName: info.folderName, sourceKey: info.sourceKey)
            try store.absorb(libraryAt: dir)
        }
    }

    /// Merges another data folder's records and covers into this one, leaving it as it was.
    /// Throws if anything in it could not be read or written.
    func absorb(libraryAt other: URL) throws {
        let decoder = RecordCoding.decoder()
        var complete = true
        let books = other.appendingPathComponent("books", isDirectory: true)
        // Books whose cover edit came from the other folder: its edited cover image goes with it.
        var theirCoverWon = Set<String>()
        for url in Self.itemURLs(in: books) where url.pathExtension == "json" {
            guard let data = Self.coordinatedRead(url),
                  let record = try? decoder.decode(BookRecord.self, from: data) else { complete = false; continue }
            // One read of this folder's copy, and a write only if the merge changed it: a first
            // import into iCloud goes over thousands of records.
            let existing = read(bookId: record.bookId)
            do {
                var merged = record
                if let existing {
                    merged = record.merged(with: existing)
                    merged.file = record.file
                    if merged != existing {
                        try Self.coordinatedWrite(try RecordCoding.encoder().encode(merged), to: recordURL(bookId: record.bookId))
                    }
                } else {
                    try Self.coordinatedWrite(data, to: recordURL(bookId: record.bookId))
                }
                if let theirs = record.cover, merged.cover == theirs, existing?.cover != theirs { theirCoverWon.insert(record.bookId) }
            } catch { complete = false }
        }
        let covers = other.appendingPathComponent("covers", isDirectory: true)
        for id in theirCoverWon {
            // Their edit is the default cover (a reset): no edited image should stay.
            let theirCustom = covers.appendingPathComponent("\(id).custom.jpg")
            let theirPlaceholder = covers.appendingPathComponent(".\(id).custom.jpg.icloud")
            if !fileManager.fileExists(atPath: theirCustom.path), !fileManager.fileExists(atPath: theirPlaceholder.path) {
                try? deleteCover(bookId: id, custom: true)
            }
        }
        for url in Self.itemURLs(in: covers) where url.pathExtension == "jpg" {
            let target = coversDirectory.appendingPathComponent(url.lastPathComponent)
            let name = url.lastPathComponent
            let wins = name.hasSuffix(".custom.jpg") && theirCoverWon.contains(String(name.dropLast(".custom.jpg".count)))
            if fileManager.fileExists(atPath: target.path), !wins { continue }
            guard let data = Self.coordinatedRead(url) else { complete = false; continue }
            do { try Self.coordinatedWrite(data, to: target) } catch { complete = false }
        }
        if !complete { throw CocoaError(.fileReadUnknown) }
    }

    // MARK: Records

    public func recordURL(bookId: String) -> URL {
        booksDirectory.appendingPathComponent("\(bookId).json")
    }

    public func read(bookId: String) -> BookRecord? {
        let url = recordURL(bookId: bookId)
        resolveConflicts(at: url)
        guard let data = Self.coordinatedRead(url) else { return nil }
        return try? RecordCoding.decoder().decode(BookRecord.self, from: data)
    }

    /// True while iCloud holds a newer copy of the record than the one on this device. Asks
    /// iCloud for it then.
    public func isWaitingForNewerCopy(bookId: String) -> Bool {
        var url = recordURL(bookId: bookId)
        url.removeAllCachedResourceValues()
        guard let values = try? url.resourceValues(forKeys: [.isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey]),
              values.isUbiquitousItem == true, let status = values.ubiquitousItemDownloadingStatus,
              status != .current else { return false }
        try? fileManager.startDownloadingUbiquitousItem(at: url)
        return true
    }

    /// Waits, up to `timeout`, for a newer copy of the record that iCloud holds to arrive, so
    /// a book opens where another device left it rather than where this device's old copy
    /// says. Returns at once when the copy here is current (or the library isn't in iCloud).
    public func awaitCurrentCopy(bookId: String, timeout: Duration) async {
        let clock = ContinuousClock(), deadline = clock.now + timeout
        while isWaitingForNewerCopy(bookId: bookId), clock.now < deadline {
            try? await Task.sleep(for: .milliseconds(150))
            if Task.isCancelled { return }
        }
    }

    /// Merges `record` with the copy on disk and writes the result. Returns what was written.
    @discardableResult
    public func write(_ record: BookRecord) throws -> BookRecord {
        var merged = record
        if let existing = read(bookId: record.bookId) {
            merged = record.merged(with: existing)
            merged.file = record.file
            // Nothing new: skip the write so iCloud has nothing to upload.
            if merged == existing { return existing }
        }
        try Self.coordinatedWrite(try RecordCoding.encoder().encode(merged), to: recordURL(bookId: record.bookId))
        return merged
    }

    /// Every record in the folder. Records still in iCloud only (written by another device and
    /// not downloaded yet) are skipped, and their download is started here: iPadOS does not
    /// fetch files in an app's iCloud folder by itself (#137). They are read once they arrive
    /// (see the app's CloudSync, or the next rescan).
    ///
    /// Every rescan (each return to the app, and changes in the library folder) reads them all,
    /// so records whose file has the same size and date as last time come from memory instead
    /// of being read and decoded again: thousands of small file reads per rescan became a
    /// directory listing.
    public func allRecords() -> [BookRecord] {
        let decoder = RecordCoding.decoder()
        let keys: [URLResourceKey] = [.contentModificationDateKey, .fileSizeKey, .isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey]
        let urls = (try? fileManager.contentsOfDirectory(at: booksDirectory, includingPropertiesForKeys: keys)) ?? []
        let known = recordCache.withLock { $0 }
        var seen: [String: CachedRecord] = [:]
        seen.reserveCapacity(urls.count)
        var toDownload: [URL] = []
        let records = urls.compactMap { url -> BookRecord? in
            // An older-style placeholder (".<id>.json.icloud") for a record still in iCloud.
            if url.pathExtension == "icloud" {
                toDownload.append(url)
                return nil
            }
            guard url.pathExtension == "json" else { return nil }
            let name = url.lastPathComponent
            let values = try? url.resourceValues(forKeys: Set(keys))
            let modified = values?.contentModificationDate, size = values?.fileSize
            if values?.isUbiquitousItem == true, let status = values?.ubiquitousItemDownloadingStatus, status != .current {
                // A newer copy is waiting in iCloud: ask for it, and use what is here meanwhile.
                toDownload.append(url)
                if status == .notDownloaded {
                    if let cached = known[name] { seen[name] = cached }
                    return known[name]?.record
                }
            }
            if let modified, let size, let cached = known[name], cached.modified == modified, cached.size == size {
                seen[name] = cached
                return cached.record
            }
            guard let data = try? Data(contentsOf: url), let record = try? decoder.decode(BookRecord.self, from: data) else { return nil }
            if let modified, let size { seen[name] = CachedRecord(modified: modified, size: size, record: record) }
            return record
        }
        recordCache.withLock { $0 = seen }
        if !toDownload.isEmpty { Self.startDownloads(toDownload) }
        return records
    }

    /// Asks iCloud for files still only in iCloud (by their real name or an older-style
    /// `.name.icloud` placeholder). Returns at once; the files arrive later.
    public static func startDownloads(_ urls: [URL]) {
        let fm = FileManager()
        for url in urls {
            var target = url
            let name = url.lastPathComponent
            if name.hasPrefix("."), url.pathExtension == "icloud" {
                target = url.deletingLastPathComponent().appendingPathComponent(String(name.dropFirst().dropLast(".icloud".count)))
            }
            try? fm.startDownloadingUbiquitousItem(at: target)
        }
    }

    private struct CachedRecord {
        let modified: Date
        let size: Int
        let record: BookRecord
    }

    /// Records as `allRecords` last read them, by file name.
    private let recordCache = RecordStoreLocked<[String: CachedRecord]>([:])

    /// Every record, after folding together records that describe the same file under
    /// different ids. That happens when two devices first saw a book before iCloud synced. The
    /// id that stays is the one worked out from the path (`StableID`), else the lowest, so every
    /// device keeps the same one. Records whose file sizes disagree are left alone: one of them
    /// may be a path left behind by a move.
    public func consolidatedRecords() -> [BookRecord] {
        let records = allRecords()
        let groups = Dictionary(grouping: records) { $0.file.path.precomposedStringWithCanonicalMapping }
        var result: [BookRecord] = []
        for (path, group) in groups {
            guard group.count > 1 else { result += group; continue }
            let preferredId = StableID.book(path: path)
            let sorted = group.sorted { a, b in
                if (a.bookId == preferredId) != (b.bookId == preferredId) { return a.bookId == preferredId }
                return a.bookId < b.bookId
            }
            let keeper = sorted[0]
            var merged = keeper
            var folded: [BookRecord] = []
            for other in sorted.dropFirst() {
                if let a = keeper.file.size, let b = other.file.size, a != b {
                    result.append(other)
                    continue
                }
                merged = merged.merged(with: other)
                folded.append(other)
            }
            guard !folded.isEmpty, let written = try? write(merged) else {
                result += [keeper] + folded
                continue
            }
            for other in folded { removeRecord(other.bookId, keepCoverFor: keeper.bookId) }
            result.append(written)
        }
        return result
    }

    /// Deletes a folded-away record and its covers, moving a custom cover over if the kept
    /// record has none.
    private func removeRecord(_ bookId: String, keepCoverFor keeperId: String) {
        let custom = coverURL(bookId: bookId, custom: true)
        let keeperCustom = coverURL(bookId: keeperId, custom: true)
        if fileManager.fileExists(atPath: custom.path), !fileManager.fileExists(atPath: keeperCustom.path),
           let data = Self.coordinatedRead(custom) {
            try? Self.coordinatedWrite(data, to: keeperCustom)
        }
        for url in [recordURL(bookId: bookId), coverURL(bookId: bookId), custom] where fileManager.fileExists(atPath: url.path) {
            try? Self.coordinatedDelete(url)
        }
    }

    /// Deletes a book from the library for good (after its file went missing): its covers go,
    /// and its record is replaced, not merged, by one that only says it was removed, so other
    /// devices drop the book too. See `BookRecord.isRemoved`.
    public func markRemoved(bookId: String, file: BookRecord.FileInfo, at date: Date = Date()) throws {
        for custom in [true, false] { try deleteCover(bookId: bookId, custom: custom) }
        var record = BookRecord(bookId: bookId, file: file)
        record.removed = .init(updatedAt: date)
        // An older conflict version merged in later keeps the removal: its dates are older.
        try Self.coordinatedWrite(try RecordCoding.encoder().encode(record), to: recordURL(bookId: bookId))
    }

    // MARK: Covers

    public func coverURL(bookId: String, custom: Bool = false) -> URL {
        coversDirectory.appendingPathComponent(custom ? "\(bookId).custom.jpg" : "\(bookId).jpg")
    }

    /// The cover to show: the user's edited cover if there is one, else the default cover.
    /// It may still be in iCloud only (made by another device); see `CloudFiles.download`.
    public func existingCoverURL(bookId: String) -> URL? {
        for custom in [true, false] {
            let url = coverURL(bookId: bookId, custom: custom)
            if fileManager.fileExists(atPath: url.path) { return url }
            // An older-style placeholder for a cover still in iCloud.
            let placeholder = coversDirectory.appendingPathComponent(".\(url.lastPathComponent).icloud")
            if fileManager.fileExists(atPath: placeholder.path) { return url }
        }
        return nil
    }

    public func writeCover(_ jpeg: Data, bookId: String, custom: Bool = false) throws {
        try Self.coordinatedWrite(jpeg, to: coverURL(bookId: bookId, custom: custom))
    }

    /// Removes a cover file if it exists (used to go back to the default cover).
    public func deleteCover(bookId: String, custom: Bool) throws {
        let url = coverURL(bookId: bookId, custom: custom)
        guard fileManager.fileExists(atPath: url.path) else { return }
        try Self.coordinatedDelete(url)
    }

    // MARK: Tags

    public var tagListURL: URL { root.appendingPathComponent("tags.json") }

    /// The library's tag list, with any iCloud conflict versions folded in.
    public func readTagList() -> TagList {
        let decoder = RecordCoding.decoder()
        var list = Self.coordinatedRead(tagListURL).flatMap { try? decoder.decode(TagList.self, from: $0) } ?? TagList()
        if let conflicts = NSFileVersion.unresolvedConflictVersionsOfItem(at: tagListURL), !conflicts.isEmpty {
            for version in conflicts {
                if let data = try? Data(contentsOf: version.url), let other = try? decoder.decode(TagList.self, from: data) {
                    list = list.merged(with: other)
                }
            }
            if (try? Self.coordinatedWrite(try RecordCoding.encoder().encode(list), to: tagListURL)) != nil {
                for version in conflicts { version.isResolved = true }
                try? NSFileVersion.removeOtherVersionsOfItem(at: tagListURL)
            }
        }
        return list
    }

    /// Reads the list, applies `change` and writes it back. Changes touch only their own tags,
    /// each with a new date, so edits from other devices are kept.
    @discardableResult
    public func updateTagList(_ change: (inout TagList) -> Void) throws -> TagList {
        var list = readTagList()
        change(&list)
        try Self.coordinatedWrite(try RecordCoding.encoder().encode(list), to: tagListURL)
        return list
    }

    // MARK: Lists

    public var listsURL: URL { root.appendingPathComponent("lists.json") }

    /// The library's reading and smart lists (#82, #83), with any iCloud conflict versions folded in.
    public func readLists() -> LibraryLists {
        let decoder = RecordCoding.decoder()
        var lists = Self.coordinatedRead(listsURL).flatMap { try? decoder.decode(LibraryLists.self, from: $0) } ?? LibraryLists()
        if let conflicts = NSFileVersion.unresolvedConflictVersionsOfItem(at: listsURL), !conflicts.isEmpty {
            for version in conflicts {
                if let data = try? Data(contentsOf: version.url), let other = try? decoder.decode(LibraryLists.self, from: data) {
                    lists = lists.merged(with: other)
                }
            }
            if (try? Self.coordinatedWrite(try RecordCoding.encoder().encode(lists), to: listsURL)) != nil {
                for version in conflicts { version.isResolved = true }
                try? NSFileVersion.removeOtherVersionsOfItem(at: listsURL)
            }
        }
        return lists
    }

    /// Reads the lists, applies `change` and writes them back. Changes touch only their own
    /// lists, each with a new date, so edits from other devices are kept.
    @discardableResult
    public func updateLists(_ change: (inout LibraryLists) -> Void) throws -> LibraryLists {
        var lists = readLists()
        change(&lists)
        try Self.coordinatedWrite(try RecordCoding.encoder().encode(lists), to: listsURL)
        return lists
    }

    // MARK: File coordination

    static func coordinatedRead(_ url: URL) -> Data? {
        var result: Data?
        var error: NSError?
        NSFileCoordinator(filePresenter: nil).coordinate(readingItemAt: url, options: [], error: &error) { url in
            result = try? Data(contentsOf: url)
        }
        return result
    }

    static func coordinatedWrite(_ data: Data, to url: URL) throws {
        var coordinationError: NSError?
        var writeError: Error?
        NSFileCoordinator(filePresenter: nil).coordinate(writingItemAt: url, options: .forReplacing, error: &coordinationError) { url in
            do { try data.write(to: url, options: .atomic) } catch { writeError = error }
        }
        if let error = coordinationError ?? writeError { throw error }
    }

    static func coordinatedDelete(_ url: URL) throws {
        var coordinationError: NSError?
        var deleteError: Error?
        NSFileCoordinator(filePresenter: nil).coordinate(writingItemAt: url, options: .forDeleting, error: &coordinationError) { url in
            do { try FileManager().removeItem(at: url) } catch { deleteError = error }
        }
        if let error = coordinationError ?? deleteError { throw error }
    }

    /// Files in a folder, including ones still in iCloud only (listed as hidden `.name.icloud`
    /// placeholders), by their real names. A coordinated read downloads those.
    static func itemURLs(in directory: URL) -> [URL] {
        let urls = (try? FileManager().contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? []
        return urls.map { url in
            let name = url.lastPathComponent
            guard name.hasPrefix("."), url.pathExtension == "icloud" else { return url }
            let real = String(name.dropFirst().dropLast(".icloud".count))
            return directory.appendingPathComponent(real)
        }
    }

    /// Folds any iCloud conflict versions of a record into the current file, then clears them.
    private func resolveConflicts(at url: URL) {
        guard let conflicts = NSFileVersion.unresolvedConflictVersionsOfItem(at: url), !conflicts.isEmpty,
              let currentData = Self.coordinatedRead(url) else { return }
        let decoder = RecordCoding.decoder()
        guard var current = try? decoder.decode(BookRecord.self, from: currentData) else { return }
        for version in conflicts {
            if let data = try? Data(contentsOf: version.url),
               let other = try? decoder.decode(BookRecord.self, from: data) {
                current = current.merged(with: other)
            }
        }
        do {
            try Self.coordinatedWrite(try RecordCoding.encoder().encode(current), to: url)
            for version in conflicts { version.isResolved = true }
            try NSFileVersion.removeOtherVersionsOfItem(at: url)
        } catch {
            // Leave conflicts in place; we will try again on the next read.
        }
    }

    private func writeSchemaDoc(into dataRoot: URL) throws {
        let url = dataRoot.appendingPathComponent("SCHEMA.md")
        let data = Data(SchemaDoc.markdown.utf8)
        // Rewritten when the format gains something (settings.json, #140).
        guard Self.coordinatedRead(url) != data else { return }
        try Self.coordinatedWrite(data, to: url)
    }
}

/// A value behind a lock, for `RecordStore`'s record cache (the store is used from many tasks).
private final class RecordStoreLocked<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var value: Value

    init(_ value: Value) { self.value = value }

    func withLock<Result>(_ body: (inout Value) -> Result) -> Result {
        lock.lock()
        defer { lock.unlock() }
        return body(&value)
    }
}
