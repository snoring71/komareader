import ComicCore
import Foundation
import Observation

/// Reading history and stats (#181): records reading sessions as books are read, and keeps
/// every device's sessions, from every library, for the stats screen.
///
/// Sessions are saved to `History/<deviceId>/<yyyy-MM>.json` in the app's data folder (iCloud
/// Drive when it is on), one folder per device, so devices never write the same file.
@MainActor
@Observable
final class ReadingHistory {
    /// Every device's sessions, oldest first. Loaded when the stats screen first asks.
    private(set) var sessions: [ReadingSession] = []
    /// Device names, by device id, as each device wrote them.
    private(set) var deviceNames: [String: String] = [:]
    private(set) var isLoaded = false
    /// Bumped when sessions change, so views work their stats out again.
    private(set) var revision = 0

    @ObservationIgnored private var store: ReadingHistoryStore?
    @ObservationIgnored private let deviceId: String
    @ObservationIgnored private let deviceName = DeviceKind.name
    /// The session going on now, if a book is open and being read.
    @ObservationIgnored private var live: Live?
    @ObservationIgnored private var loadTask: Task<Void, Never>?
    /// Saves are made one after another, off the main thread.
    @ObservationIgnored private var saveQueue: Task<Void, Never>?
    /// A live session is saved every few minutes too, so a crash loses little.
    @ObservationIgnored private var checkpointTask: Task<Void, Never>?
    /// Books finished since the app started, so coming back to one in the same reader (after
    /// leaving the app) doesn't count finishing it twice.
    @ObservationIgnored private var finishedHere: Set<String> = []

    init(deviceId: String) {
        self.deviceId = deviceId
    }

    /// Uses the history under `dataRoot` (the app's data folder). Called when a library opens.
    func attach(dataRoot: URL) {
        let root = ReadingHistoryStore(dataRoot: dataRoot).root
        guard store?.root.standardizedFileURL != root.standardizedFileURL else { return }
        store = ReadingHistoryStore(dataRoot: dataRoot)
        if isLoaded { reload() }
    }

    /// Reads every device's history again (on first use, and when another device's arrives).
    func reload() {
        guard let store else { return }
        loadTask?.cancel()
        loadTask = Task { [weak self] in
            // After any save still under way, so it is in what is read.
            await self?.saveQueue?.value
            let loaded = await Task.detached(priority: .userInitiated) { store.load() }.value
            guard let self, !Task.isCancelled else { return }
            var sessions = loaded.sessions
            // The session going on now shows too.
            if let current = self.live?.session(now: Date(), device: self.deviceId),
               !sessions.contains(where: { $0.id == current.id }) {
                sessions.append(current)
            }
            self.sessions = sessions
            self.deviceNames = loaded.deviceNames
            self.deviceNames[self.deviceId] = self.deviceName
            self.isLoaded = true
            self.revision += 1
        }
    }

    /// The app's data folder the history is in, for covers from any library.
    var dataRoot: URL? { store?.root.deletingLastPathComponent() }

    func loadIfNeeded() {
        if !isLoaded, loadTask == nil { reload() }
    }

    /// The name of the device that read a session.
    func deviceName(for id: String) -> String {
        if id == deviceId { return "This \(deviceName)" }
        return deviceNames[id] ?? DeviceIdentity.displayName(for: id).capitalizedFirst
    }

    // MARK: Recording

    /// What the tracker needs to know about the book on screen.
    struct BookRef: Equatable {
        /// The book's library data folder id and its id there.
        var libraryId: String
        var bookId: String
        var title: String
        var series: String?
        var number: String?
        var authors: [String] = []
        var pageCount: Int
        /// It was Read when the reader opened it (or when Read Again was declined).
        var wasFinished: Bool
    }

    private struct Live {
        var id = UUID().uuidString
        var book: BookRef
        var start: Date
        var lastEvent: Date
        var seconds: TimeInterval = 0
        var pages: Set<Int> = []
        var fromPage: Int
        var toPage: Int
        var finished = false
        var screens = 1

        func session(now: Date, device: String) -> ReadingSession {
            let idle = min(max(0, now.timeIntervalSince(lastEvent)), ReadingSession.idleLimit)
            return ReadingSession(id: id, libraryId: book.libraryId, bookId: book.bookId, title: book.title,
                                  series: book.series, number: book.number,
                                  authors: book.authors.isEmpty ? nil : book.authors, start: start, end: now,
                                  seconds: Int((seconds + idle).rounded()), pages: pages.count,
                                  fromPage: fromPage, toPage: toPage, pageCount: book.pageCount,
                                  finished: finished, device: device)
        }

        /// Worth keeping: some reading, not a glance at a book opened by mistake.
        func isWorthKeeping(_ session: ReadingSession) -> Bool {
            session.finished || session.seconds >= 15 || (screens > 1 && session.seconds >= 3)
        }
    }

    /// The reader shows `pages` of `book`: starts a session, or adds to the one going on.
    /// `finished` is the reader's own sense of it: the last screen of the book is showing.
    /// `resumed`: back in the app on the page left before, whose pages were counted then.
    func noteReading(_ book: BookRef, pages: [Int], finished: Bool, resumed: Bool = false, now: Date = Date()) {
        var book = book
        let key = book.libraryId + "/" + book.bookId
        if finishedHere.contains(key) { book.wasFinished = true }
        if finished, !book.wasFinished { finishedHere.insert(key) }
        if var live, live.book.libraryId == book.libraryId, live.book.bookId == book.bookId {
            live.seconds += min(max(0, now.timeIntervalSince(live.lastEvent)), ReadingSession.idleLimit)
            live.lastEvent = now
            if let first = pages.first, first != live.toPage { live.screens += 1 }
            live.pages.formUnion(pages)
            live.toPage = pages.first ?? live.toPage
            if book.pageCount > 0 { live.book.pageCount = book.pageCount }
            if finished, !live.book.wasFinished { live.finished = true }
            self.live = live
        } else {
            endReading(now: now)
            var started = Live(book: book, start: now, lastEvent: now, fromPage: pages.first ?? 0, toPage: pages.first ?? 0)
            started.pages = resumed ? [] : Set(pages)
            if finished, !book.wasFinished { started.finished = true }
            live = started
            startCheckpoints()
        }
    }

    /// The book is being read again (Reset reading progress? Yes): finishing it counts again.
    func noteReadingAgain() {
        guard let book = live?.book else { return }
        live?.book.wasFinished = false
        finishedHere.remove(book.libraryId + "/" + book.bookId)
    }

    /// The reader of this book closed. Only its own session ends: with Read Now on the last
    /// page, the next book's reader can appear before the last one has gone.
    func endReading(libraryId: String, bookId: String) {
        guard let book = live?.book, book.libraryId == libraryId, book.bookId == bookId else { return }
        endReading()
    }

    /// The reader closed, or the app left the foreground: the session ends and is saved.
    func endReading(now: Date = Date()) {
        checkpointTask?.cancel()
        checkpointTask = nil
        guard let live else { return }
        self.live = nil
        let session = live.session(now: now, device: deviceId)
        // A glance at a book opened by mistake isn't kept. (A checkpoint only saves a session
        // already worth keeping, and it only grows from there.)
        guard live.isWorthKeeping(session) else { return }
        save(session)
    }

    private func startCheckpoints() {
        checkpointTask?.cancel()
        checkpointTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(180))
                guard !Task.isCancelled, let self, let live = self.live else { return }
                let session = live.session(now: Date(), device: self.deviceId)
                if live.isWorthKeeping(session) { self.save(session, quietly: true) }
            }
        }
    }

    /// Deletes sessions from the history (#181): they leave the stats on every device.
    func delete(_ ids: Set<String>) {
        guard !ids.isEmpty else { return }
        sessions.removeAll { ids.contains($0.id) }
        revision += 1
        guard let store else { return }
        let deviceId = deviceId, deviceName = deviceName, list = Array(ids)
        let previous = saveQueue
        saveQueue = Task.detached(priority: .utility) {
            await previous?.value
            do {
                try store.delete(list, device: deviceId, deviceName: deviceName)
            } catch {
                ActivityLog.note("reading history deletion not saved: \(error.localizedDescription)")
            }
        }
    }

    private func save(_ session: ReadingSession, quietly: Bool = false) {
        if isLoaded {
            if let i = sessions.firstIndex(where: { $0.id == session.id }) {
                sessions[i] = session
            } else {
                sessions.append(session)
            }
            if !quietly { revision += 1 }
        }
        guard let store else { return }
        let deviceId = deviceId, deviceName = deviceName
        let previous = saveQueue
        saveQueue = Task.detached(priority: .utility) {
            await previous?.value
            do {
                try store.save(session, device: deviceId, deviceName: deviceName)
            } catch {
                ActivityLog.note("reading history not saved: \(error.localizedDescription)")
            }
        }
    }
}

private extension String {
    var capitalizedFirst: String { prefix(1).uppercased() + dropFirst() }
}
