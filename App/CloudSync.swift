import ComicCore
import Foundation
import Observation

/// Watches the app's own iCloud Drive folder (`iCloud Drive/Comic Reader`) with a metadata
/// query, for the open library's data and `settings.json`:
///
/// - Starts the download of everything other devices wrote (records, tags, lists, covers):
///   iPadOS does not fetch files in an app's iCloud folder by itself (#137).
/// - Reports files that changed or arrived, so the app applies them while it is open (#138).
/// - Counts what is still uploading or downloading, and the last error, for Settings (#139).
///
/// Comics in the app's own `Books` folder and other libraries' data are left alone.
@MainActor
@Observable
final class CloudSync {
    enum Status: Equatable {
        /// Not syncing, and why.
        case off(String)
        /// Waiting for the first list of files from iCloud.
        case starting
        case syncing
        case upToDate
    }

    /// What changed in the library's data folder since the last report.
    struct Changes {
        var bookIds: Set<String> = []
        var coverIds: Set<String> = []
        var tags = false
        var lists = false
        var settings = false

        var isEmpty: Bool { bookIds.isEmpty && coverIds.isEmpty && !tags && !lists && !settings }
    }

    private(set) var status: Status = .off("No library is open.")
    private(set) var uploading = 0
    private(set) var downloading = 0
    /// When something last arrived from another device.
    private(set) var lastReceived: Date?
    private(set) var lastError: String?

    var isOn: Bool {
        if case .off = status { return false }
        return true
    }

    var offReason: String? {
        if case .off(let reason) = status { return reason }
        return nil
    }

    /// Told about files that changed or arrived (not this device's own writes).
    @ObservationIgnored var onChanges: ((Changes) -> Void)?

    @ObservationIgnored private var query: NSMetadataQuery?
    @ObservationIgnored private var observers: [NSObjectProtocol] = []
    @ObservationIgnored private var libraryId: String?
    /// Every file of ours the query has listed, by path inside the data folder.
    @ObservationIgnored private var items: [String: ItemState] = [:]
    /// When each file's download was last asked for, so it is not asked again on every update.
    @ObservationIgnored private var requested: [String: Date] = [:]
    @ObservationIgnored private var gathered = false

    private struct ItemState {
        var isCurrent: Bool
        var isUploaded: Bool
        var changed: Date?
        var error: String?
    }

    /// Why sync is off when the app has no iCloud folder.
    static func reasonOff() -> String {
        if Bundle.main.object(forInfoDictionaryKey: "NSUbiquitousContainers") == nil {
            return "This build has no iCloud (made with FREE_ACCOUNT=1). Your data stays on this iPad."
        }
        if FileManager.default.ubiquityIdentityToken == nil {
            return "Sign in to iCloud and turn on iCloud Drive in the Settings app to sync."
        }
        return "iCloud Drive is off for Comic Reader. Turn it on in Settings › your name › iCloud › Drive."
    }

    /// Starts watching the data of the library `libraryId`. Call again for another library.
    func start(libraryId: String, isCloud: Bool) {
        stop()
        guard isCloud else {
            status = .off(Self.reasonOff())
            return
        }
        self.libraryId = libraryId
        status = .starting
        let query = NSMetadataQuery()
        query.searchScopes = [NSMetadataQueryUbiquitousDocumentsScope]
        query.predicate = NSPredicate(format: "%K LIKE '*'", NSMetadataItemFSNameKey)
        query.notificationBatchingInterval = 1
        let center = NotificationCenter.default
        observers = [
            center.addObserver(forName: .NSMetadataQueryDidFinishGathering, object: query, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.gatherAll() }
            },
            center.addObserver(forName: .NSMetadataQueryDidUpdate, object: query, queue: .main) { [weak self] note in
                let changed = (note.userInfo?[NSMetadataQueryUpdateChangedItemsKey] as? [NSMetadataItem] ?? [])
                    + (note.userInfo?[NSMetadataQueryUpdateAddedItemsKey] as? [NSMetadataItem] ?? [])
                let removed = note.userInfo?[NSMetadataQueryUpdateRemovedItemsKey] as? [NSMetadataItem] ?? []
                MainActor.assumeIsolated { self?.update(changed: changed, removed: removed) }
            },
        ]
        self.query = query
        query.start()
    }

    func stop() {
        query?.stop()
        query = nil
        for observer in observers { NotificationCenter.default.removeObserver(observer) }
        observers = []
        items = [:]
        requested = [:]
        gathered = false
        uploading = 0
        downloading = 0
        lastError = nil
    }

    /// Pauses updates while the app is in the background, as Apple asks.
    func setActive(_ active: Bool) {
        guard let query else { return }
        if active { query.enableUpdates() } else { query.disableUpdates() }
    }

    /// Sync Now: asks again for every file that is not up to date, and goes over the whole list.
    func syncNow() {
        requested = [:]
        if gathered { gatherAll() }
    }

    // MARK: Query results

    private func gatherAll() {
        guard let query else { return }
        query.disableUpdates()
        defer { query.enableUpdates() }
        let first = !gathered
        gathered = true
        var changes = Changes()
        var toDownload: [URL] = []
        for case let item as NSMetadataItem in query.results {
            note(item, changes: &changes, toDownload: &toDownload, report: !first)
        }
        finish(changes, toDownload: toDownload)
    }

    private func update(changed: [NSMetadataItem], removed: [NSMetadataItem]) {
        guard gathered else { return }
        var changes = Changes()
        var toDownload: [URL] = []
        for item in changed { note(item, changes: &changes, toDownload: &toDownload, report: true) }
        for item in removed {
            guard let url = item.value(forAttribute: NSMetadataItemURLKey) as? URL, let path = relativePath(of: url) else { continue }
            items[path] = nil
            requested[path] = nil
        }
        finish(changes, toDownload: toDownload)
    }

    private func finish(_ changes: Changes, toDownload: [URL]) {
        if !toDownload.isEmpty {
            Task.detached(priority: .utility) {
                let fm = FileManager()
                for url in toDownload { try? fm.startDownloadingUbiquitousItem(at: url) }
            }
        }
        var up = 0, down = 0
        var error: String?
        for state in items.values {
            if !state.isUploaded { up += 1 }
            if !state.isCurrent { down += 1 }
            if error == nil, let message = state.error { error = message }
        }
        if uploading != up { uploading = up }
        if downloading != down { downloading = down }
        if lastError != error { lastError = error }
        let newStatus: Status = up + down > 0 ? .syncing : .upToDate
        if status != newStatus { status = newStatus }
        if !changes.isEmpty {
            lastReceived = Date()
            onChanges?(changes)
        }
    }

    /// Records one item's state; asks for its download if it is not up to date, and adds it
    /// to `changes` if it arrived or changed (and `report` is set).
    private func note(_ item: NSMetadataItem, changes: inout Changes, toDownload: inout [URL], report: Bool) {
        guard let url = item.value(forAttribute: NSMetadataItemURLKey) as? URL,
              let path = relativePath(of: url), let kind = kind(of: path) else { return }
        let downloadStatus = item.value(forAttribute: NSMetadataUbiquitousItemDownloadingStatusKey) as? String
        let isCurrent = downloadStatus == NSMetadataUbiquitousItemDownloadingStatusCurrent
        let isUploaded = (item.value(forAttribute: NSMetadataUbiquitousItemIsUploadedKey) as? Bool) ?? true
        let hasConflicts = (item.value(forAttribute: NSMetadataUbiquitousItemHasUnresolvedConflictsKey) as? Bool) ?? false
        let changed = item.value(forAttribute: NSMetadataItemFSContentChangeDateKey) as? Date
        let uploadError = item.value(forAttribute: NSMetadataUbiquitousItemUploadingErrorKey) as? NSError
        let downloadError = item.value(forAttribute: NSMetadataUbiquitousItemDownloadingErrorKey) as? NSError
        let previous = items[path]
        items[path] = ItemState(isCurrent: isCurrent, isUploaded: isUploaded, changed: changed,
                                error: (uploadError ?? downloadError)?.localizedDescription)

        if !isCurrent {
            if let asked = requested[path], Date().timeIntervalSince(asked) < 120 { return }
            requested[path] = Date()
            toDownload.append(url)
            return
        }
        requested[path] = nil
        // Arrived, or changed since the last look. A file this device has just written is still
        // waiting to upload: the app already has that change.
        let arrived = previous.map { !$0.isCurrent || $0.changed != changed } ?? true
        guard report, hasConflicts || (arrived && isUploaded) else { return }
        switch kind {
        case .record(let id): changes.bookIds.insert(id)
        case .cover(let id): changes.coverIds.insert(id)
        case .tags: changes.tags = true
        case .lists: changes.lists = true
        case .settings: changes.settings = true
        }
    }

    private enum Kind {
        case record(String), cover(String), tags, lists, settings
    }

    /// The path inside the data folder (`Libraries/<id>/books/<bookId>.json`), from the part
    /// after the container's `Documents` folder.
    private func relativePath(of url: URL) -> String? {
        let parts = url.standardizedFileURL.pathComponents
        guard let documents = parts.lastIndex(of: "Documents"), documents + 1 < parts.count else { return nil }
        return parts[(documents + 1)...].joined(separator: "/")
    }

    private func kind(of path: String) -> Kind? {
        let parts = path.split(separator: "/").map(String.init)
        if parts == [SyncedSettings.fileName] { return .settings }
        guard parts.count >= 3, parts[0] == "Libraries", parts[1] == libraryId else { return nil }
        switch (parts.count, parts[2]) {
        case (3, "tags.json"): return .tags
        case (3, "lists.json"): return .lists
        case (4, "books") where parts[3].hasSuffix(".json"):
            return .record(String(parts[3].dropLast(".json".count)))
        case (4, "covers") where parts[3].hasSuffix(".jpg"):
            var name = String(parts[3].dropLast(".jpg".count))
            if name.hasSuffix(".custom") { name = String(name.dropLast(".custom".count)) }
            return .cover(name)
        default: return nil
        }
    }
}
