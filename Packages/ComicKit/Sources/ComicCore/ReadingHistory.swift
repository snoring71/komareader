import Foundation

/// One stretch of reading one book on one device (#181): from opening the book (or coming
/// back to the app with it open) to closing it (or leaving the app).
///
/// Sessions are kept apart from the book records, per device, so they cover every library
/// and stay readable after a book or its library is gone (see `ReadingHistoryStore`).
public struct ReadingSession: Codable, Equatable, Hashable, Sendable, Identifiable {
    public var id: String
    /// The book's library data folder id and its id there (`Libraries/<libraryId>/books/<bookId>.json`).
    public var libraryId: String
    public var bookId: String
    /// What the book was called when it was read, for when it can no longer be looked up.
    public var title: String
    public var series: String?
    public var number: String?
    /// The book's authors when it was read. The stats prefer the book's authors now, where
    /// the library can still be looked at, so an author added later counts.
    public var authors: [String]?
    public var start: Date
    public var end: Date
    /// Time spent reading, in seconds. A long pause on one page counts for at most
    /// `ReadingSession.idleLimit`, so a reader left open does not count as hours of reading.
    public var seconds: Int
    /// How many of the book's pages were on screen (each counted once).
    public var pages: Int
    /// Zero-based first page on screen at the start and the end.
    public var fromPage: Int
    public var toPage: Int
    public var pageCount: Int
    /// The book was finished in this session: its last page reached while it was not Read yet.
    public var finished: Bool
    /// The device that read it: the history file's device id. Not written in the session.
    public var device: String = ""

    /// The longest a pause on one page counts as reading.
    public static let idleLimit: TimeInterval = 5 * 60

    public init(id: String = UUID().uuidString, libraryId: String, bookId: String, title: String, series: String? = nil,
                number: String? = nil, authors: [String]? = nil, start: Date, end: Date, seconds: Int, pages: Int, fromPage: Int = 0,
                toPage: Int = 0, pageCount: Int = 0, finished: Bool = false, device: String = "") {
        self.id = id
        self.libraryId = libraryId
        self.bookId = bookId
        self.title = title
        self.series = series
        self.number = number
        self.authors = authors
        self.start = start
        self.end = end
        self.seconds = max(0, seconds)
        self.pages = max(0, pages)
        self.fromPage = fromPage
        self.toPage = toPage
        self.pageCount = pageCount
        self.finished = finished
        self.device = device
    }

    private enum CodingKeys: String, CodingKey {
        case id, libraryId, bookId, title, series, number, authors, start, end, seconds, pages, fromPage, toPage, pageCount, finished
    }

    /// The book, across libraries.
    public var bookKey: String { libraryId + "/" + bookId }

    /// The series name to group under: the series, else the title.
    public var seriesName: String {
        if let series, !series.trimmingCharacters(in: .whitespaces).isEmpty { return series }
        return title
    }

    /// The title to show: the series and number when it has them.
    public var displayTitle: String {
        guard let series, !series.isEmpty, let number, !number.isEmpty else { return title }
        return "\(series) \(number)"
    }
}

/// One device's history for one month: `History/<deviceId>/<yyyy-MM>.json`. Only that device
/// writes it, so two devices never change the same file.
public struct ReadingHistoryFile: Codable, Equatable, Sendable {
    public var schema: Int
    public var device: String
    /// The device's name, as people know it ("Zach's iPad").
    public var deviceName: String?
    public var sessions: [ReadingSession]
    /// Ids of sessions deleted on this device, from any device's files. A device never edits
    /// another's file, so a deletion is noted here and every device leaves those sessions out.
    public var deleted: [String]?

    public init(device: String, deviceName: String?, sessions: [ReadingSession] = [], deleted: [String]? = nil) {
        self.schema = 1
        self.device = device
        self.deviceName = deviceName
        self.sessions = sessions
        self.deleted = deleted
    }

    /// Puts `session` in, replacing the one with its id.
    public mutating func upsert(_ session: ReadingSession) {
        if let i = sessions.firstIndex(where: { $0.id == session.id }) {
            sessions[i] = session
        } else {
            sessions.append(session)
            sessions.sort { $0.start < $1.start }
        }
    }

    /// Both copies' sessions; for one in both, the one that went on longer.
    public func merged(with other: ReadingHistoryFile) -> ReadingHistoryFile {
        var result = self
        result.deviceName = deviceName ?? other.deviceName
        let allDeleted = Set(self.deleted ?? []).union(other.deleted ?? [])
        result.deleted = allDeleted.isEmpty ? nil : allDeleted.sorted()
        for session in other.sessions {
            if let mine = result.sessions.first(where: { $0.id == session.id }), mine.end >= session.end { continue }
            result.upsert(session)
        }
        return result
    }
}

/// Reads and writes `History/` under the app's data folder (#181).
public final class ReadingHistoryStore: @unchecked Sendable {
    public static let folderName = "History"

    public let root: URL

    public init(dataRoot: URL) {
        root = dataRoot.appendingPathComponent(Self.folderName, isDirectory: true)
    }

    /// The month file a session goes in, by its start (UTC months, the same on every device).
    public func fileURL(device: String, for date: Date) -> URL {
        root.appendingPathComponent(device, isDirectory: true)
            .appendingPathComponent("\(Self.monthName(date)).json")
    }

    static func monthName(_ date: Date) -> String {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        let parts = calendar.dateComponents([.year, .month], from: date)
        return String(format: "%04d-%02d", parts.year ?? 0, parts.month ?? 0)
    }

    /// Saves `session` into this device's file for its month, replacing an earlier copy of it.
    public func save(_ session: ReadingSession, device: String, deviceName: String?) throws {
        let url = fileURL(device: device, for: session.start)
        try FileManager().createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        var file = read(url) ?? ReadingHistoryFile(device: device, deviceName: deviceName)
        file.device = device
        if let deviceName { file.deviceName = deviceName }
        var stored = session
        stored.device = device
        file.upsert(stored)
        try RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(file), to: url)
    }

    /// Notes sessions as deleted, in this device's file for the month of `date`. Every device
    /// then leaves them out of the history and the stats.
    public func delete(_ ids: [String], device: String, deviceName: String?, at date: Date = Date()) throws {
        guard !ids.isEmpty else { return }
        let url = fileURL(device: device, for: date)
        try FileManager().createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        var file = read(url) ?? ReadingHistoryFile(device: device, deviceName: deviceName)
        file.device = device
        if let deviceName { file.deviceName = deviceName }
        file.deleted = Array(Set(file.deleted ?? []).union(ids)).sorted()
        try RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(file), to: url)
    }

    /// Every device's history, oldest session first, each session's `device` filled in.
    /// Deleted sessions are left out.
    public func load() -> (sessions: [ReadingSession], deviceNames: [String: String]) {
        var sessions: [ReadingSession] = []
        var names: [String: String] = [:]
        var deleted = Set<String>()
        for file in readAll() {
            deleted.formUnion(file.deleted ?? [])
            if let name = file.deviceName { names[file.device] = name }
            for var session in file.sessions {
                session.device = file.device
                sessions.append(session)
            }
        }
        // A session saved twice (a file and a copy of it) counts once.
        var seen = Set<String>()
        sessions = sessions.sorted { $0.start < $1.start }.filter { !deleted.contains($0.id) && seen.insert($0.id).inserted }
        return (sessions, names)
    }

    /// Every history file, with its device id.
    public func readAll() -> [ReadingHistoryFile] {
        var files: [ReadingHistoryFile] = []
        for dir in Self.folders(in: root) {
            for url in RecordStore.itemURLs(in: dir) where url.pathExtension == "json" {
                guard var file = read(url) else { continue }
                // The folder says whose it is.
                file.device = dir.lastPathComponent
                files.append(file)
            }
        }
        return files
    }

    /// Copies the history into `folder/History` (for a backup).
    public func copy(into folder: URL) throws {
        let fm = FileManager()
        for dir in Self.folders(in: root) {
            let target = folder.appendingPathComponent(Self.folderName, isDirectory: true)
                .appendingPathComponent(dir.lastPathComponent, isDirectory: true)
            for url in RecordStore.itemURLs(in: dir) where url.pathExtension == "json" {
                guard let data = RecordStore.coordinatedRead(url) else { continue }
                try fm.createDirectory(at: target, withIntermediateDirectories: true)
                try data.write(to: target.appendingPathComponent(url.lastPathComponent))
            }
        }
    }

    /// Merges the history in `folder/History` (a backup's) into this one. Returns how many
    /// files changed.
    @discardableResult
    public func restore(from folder: URL) throws -> Int {
        let fm = FileManager()
        let source = folder.appendingPathComponent(Self.folderName, isDirectory: true)
        var changed = 0
        for dir in Self.folders(in: source) {
            for url in (try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: nil)) ?? [] where url.pathExtension == "json" {
                guard let data = try? Data(contentsOf: url),
                      let backup = try? RecordCoding.decoder().decode(ReadingHistoryFile.self, from: data) else { continue }
                let target = root.appendingPathComponent(dir.lastPathComponent, isDirectory: true)
                    .appendingPathComponent(url.lastPathComponent)
                let current = read(target)
                let merged = current?.merged(with: backup) ?? backup
                guard merged != current else { continue }
                try fm.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
                try RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(merged), to: target)
                changed += 1
            }
        }
        return changed
    }

    private func read(_ url: URL) -> ReadingHistoryFile? {
        guard let data = RecordStore.coordinatedRead(url) else { return nil }
        return try? RecordCoding.decoder().decode(ReadingHistoryFile.self, from: data)
    }

    private static func folders(in url: URL) -> [URL] {
        let urls = (try? FileManager().contentsOfDirectory(at: url, includingPropertiesForKeys: [.isDirectoryKey])) ?? []
        return urls.filter {
            !$0.lastPathComponent.hasPrefix(".") && ((try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false)
        }
    }
}
