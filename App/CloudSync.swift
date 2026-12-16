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
/// Reading history (`History/`, #181) is fetched too, for every library's stats. Comics in the
/// app's own `Books` folder and other libraries' data are left alone.
///
/// The query and everything it reports are handled on a background queue (`CloudSyncWatcher`):
/// a big library has tens of thousands of files, and going over them on the main thread while
/// a first upload ran froze the app. Only the totals and the changes come to the main thread,
/// at most once a second.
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
    struct Changes: Sendable {
        var bookIds: Set<String> = []
        var coverIds: Set<String> = []
        var tags = false
        var lists = false
        var settings = false
        /// Reading history (#181), from any device.
        var history = false

        var isEmpty: Bool { bookIds.isEmpty && coverIds.isEmpty && !tags && !lists && !settings && !history }
    }

    /// What the watcher reports.
    struct Report: Sendable {
        var uploading = 0
        var downloading = 0
        var error: String?
        var changes = Changes()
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

    @ObservationIgnored private var watcher: CloudSyncWatcher?

    /// Why sync is off when the app has no iCloud folder.
    static func reasonOff() -> String {
        if Bundle.main.object(forInfoDictionaryKey: "NSUbiquitousContainers") == nil {
            return "This build has no iCloud (made with FREE_ACCOUNT=1). Your data stays on this \(DeviceKind.name)."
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
        status = .starting
        let watcher = CloudSyncWatcher(libraryId: libraryId) { [weak self] report in
            Task { @MainActor in self?.receive(report) }
        }
        self.watcher = watcher
        watcher.start()
    }

    func stop() {
        watcher?.stop()
        watcher = nil
        uploading = 0
        downloading = 0
        lastError = nil
    }

    /// Pauses updates while the app is in the background, as Apple asks.
    func setActive(_ active: Bool) {
        watcher?.setActive(active)
    }

    /// Sync Now: asks again for every file that is not up to date, and goes over the whole list.
    func syncNow() {
        watcher?.syncNow()
    }

    private func receive(_ report: Report) {
        guard watcher != nil else { return }
        if uploading != report.uploading { uploading = report.uploading }
        if downloading != report.downloading { downloading = report.downloading }
        if lastError != report.error { lastError = report.error }
        let newStatus: Status = report.uploading + report.downloading > 0 ? .syncing : .upToDate
        if status != newStatus { status = newStatus }
        if !report.changes.isEmpty {
            lastReceived = Date()
            onChanges?(report.changes)
        }
    }
}

/// The metadata query behind `CloudSync`, run on its own serial queue. Its state is touched
/// only on that queue.
final class CloudSyncWatcher: @unchecked Sendable {
    private let libraryId: String
    private let report: @Sendable (CloudSync.Report) -> Void
    private let queue: OperationQueue = {
        let queue = OperationQueue()
        queue.maxConcurrentOperationCount = 1
        queue.qualityOfService = .utility
        queue.name = "CloudSync"
        return queue
    }()
    private var query: NSMetadataQuery?
    private var observers: [NSObjectProtocol] = []
    /// Every file of ours the query has listed, by path inside the data folder.
    private var items: [String: ItemState] = [:]
    /// When each file's download was last asked for, so it is not asked again on every update.
    private var requested: [String: Date] = [:]
    private var gathered = false
    /// Changes not yet sent. Reports go at most once a second.
    private var pending = CloudSync.Changes()
    private var lastReport = Date.distantPast
    private var reportScheduled = false

    private struct ItemState {
        var isCurrent: Bool
        var isUploaded: Bool
        var changed: Date?
        var error: String?
    }

    init(libraryId: String, report: @escaping @Sendable (CloudSync.Report) -> Void) {
        self.libraryId = libraryId
        self.report = report
    }

    func start() {
        queue.addOperation { [self] in
            let query = NSMetadataQuery()
            query.searchScopes = [NSMetadataQueryUbiquitousDocumentsScope]
            query.predicate = NSPredicate(format: "%K LIKE '*'", NSMetadataItemFSNameKey)
            query.notificationBatchingInterval = 2
            query.operationQueue = queue
            let center = NotificationCenter.default
            observers = [
                center.addObserver(forName: .NSMetadataQueryDidFinishGathering, object: query, queue: queue) { [weak self] _ in
                    self?.gatherAll()
                },
                center.addObserver(forName: .NSMetadataQueryDidUpdate, object: query, queue: queue) { [weak self] note in
                    let changed = (note.userInfo?[NSMetadataQueryUpdateChangedItemsKey] as? [NSMetadataItem] ?? [])
                        + (note.userInfo?[NSMetadataQueryUpdateAddedItemsKey] as? [NSMetadataItem] ?? [])
                    let removed = note.userInfo?[NSMetadataQueryUpdateRemovedItemsKey] as? [NSMetadataItem] ?? []
                    self?.update(changed: changed, removed: removed)
                },
            ]
            self.query = query
            query.start()
        }
    }

    func stop() {
        queue.addOperation { [self] in
            query?.stop()
            query = nil
            for observer in observers { NotificationCenter.default.removeObserver(observer) }
            observers = []
            items = [:]
            requested = [:]
        }
    }

    func setActive(_ active: Bool) {
        queue.addOperation { [self] in
            guard let query else { return }
            if active { query.enableUpdates() } else { query.disableUpdates() }
        }
    }

    func syncNow() {
        queue.addOperation { [self] in
            requested = [:]
            if gathered { gatherAll() }
        }
    }

    // MARK: Query results

    private func gatherAll() {
        guard let query else { return }
        query.disableUpdates()
        defer { query.enableUpdates() }
        let first = !gathered
        gathered = true
        var toDownload: [URL] = []
        for index in 0..<query.resultCount {
            guard let item = query.result(at: index) as? NSMetadataItem else { continue }
            note(item, toDownload: &toDownload, report: !first)
        }
        finish(toDownload: toDownload, now: true)
    }

    private func update(changed: [NSMetadataItem], removed: [NSMetadataItem]) {
        guard gathered, query != nil else { return }
        var toDownload: [URL] = []
        for item in changed { note(item, toDownload: &toDownload, report: true) }
        for item in removed {
            guard let path = item.value(forAttribute: NSMetadataItemPathKey) as? String,
                  let relative = relativePath(of: path) else { continue }
            items[relative] = nil
            requested[relative] = nil
        }
        finish(toDownload: toDownload, now: false)
    }

    private func finish(toDownload: [URL], now: Bool) {
        if !toDownload.isEmpty {
            let fm = FileManager()
            for url in toDownload { try? fm.startDownloadingUbiquitousItem(at: url) }
        }
        guard !reportScheduled else { return }
        let wait = 1 - Date().timeIntervalSince(lastReport)
        if now || wait <= 0 {
            sendReport()
        } else {
            reportScheduled = true
            DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + wait) { [weak self] in
                guard let self else { return }
                self.queue.addOperation { self.sendReport() }
            }
        }
    }

    private func sendReport() {
        reportScheduled = false
        guard query != nil else { return }
        lastReport = Date()
        var result = CloudSync.Report()
        for state in items.values {
            if !state.isUploaded { result.uploading += 1 }
            if !state.isCurrent { result.downloading += 1 }
            if result.error == nil, let message = state.error { result.error = message }
        }
        result.changes = pending
        pending = CloudSync.Changes()
        report(result)
    }

    /// Records one item's state; asks for its download if it is not up to date, and adds it
    /// to the pending changes if it arrived or changed (and `report` is set).
    private func note(_ item: NSMetadataItem, toDownload: inout [URL], report: Bool) {
        // The path first: other files are skipped without reading anything else.
        guard let path = item.value(forAttribute: NSMetadataItemPathKey) as? String,
              let relative = relativePath(of: path), let kind = kind(of: relative) else { return }
        let downloadStatus = item.value(forAttribute: NSMetadataUbiquitousItemDownloadingStatusKey) as? String
        let isCurrent = downloadStatus == NSMetadataUbiquitousItemDownloadingStatusCurrent
        let isUploaded = (item.value(forAttribute: NSMetadataUbiquitousItemIsUploadedKey) as? Bool) ?? true
        let changed = item.value(forAttribute: NSMetadataItemFSContentChangeDateKey) as? Date
        var error: String?
        if !isUploaded {
            error = (item.value(forAttribute: NSMetadataUbiquitousItemUploadingErrorKey) as? NSError)?.localizedDescription
        }
        if !isCurrent, error == nil {
            error = (item.value(forAttribute: NSMetadataUbiquitousItemDownloadingErrorKey) as? NSError)?.localizedDescription
        }
        let previous = items[relative]
        items[relative] = ItemState(isCurrent: isCurrent, isUploaded: isUploaded, changed: changed, error: error)

        if !isCurrent {
            if let asked = requested[relative], Date().timeIntervalSince(asked) < 120 { return }
            requested[relative] = Date()
            toDownload.append(URL(fileURLWithPath: path))
            return
        }
        requested[relative] = nil
        guard report else { return }
        // Arrived, or changed since the last look. A file this device has just written is still
        // waiting to upload: the app already has that change.
        let arrived = previous.map { !$0.isCurrent || $0.changed != changed } ?? true
        let hasConflicts = (item.value(forAttribute: NSMetadataUbiquitousItemHasUnresolvedConflictsKey) as? Bool) ?? false
        guard hasConflicts || (arrived && isUploaded) else { return }
        switch kind {
        case .record(let id): pending.bookIds.insert(id)
        case .cover(let id): pending.coverIds.insert(id)
        case .tags: pending.tags = true
        case .lists: pending.lists = true
        case .settings: pending.settings = true
        case .history: pending.history = true
        }
    }

    private enum Kind {
        case record(String), cover(String), tags, lists, settings, history
    }

    /// The path inside the data folder (`Libraries/<id>/books/<bookId>.json`): the part after
    /// the container's `Documents` folder.
    private func relativePath(of path: String) -> String? {
        guard let range = path.range(of: "/Documents/", options: .backwards) else { return nil }
        return String(path[range.upperBound...])
    }

    private func kind(of path: String) -> Kind? {
        if path == SyncedSettings.fileName { return .settings }
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        // Every device's reading history, whichever library is open (#181).
        if parts.count == 3, parts[0] == "History", parts[2].hasSuffix(".json") { return .history }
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
