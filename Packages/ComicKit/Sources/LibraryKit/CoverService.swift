import ArchiveKit
import ComicCore
import CoreGraphics
import Foundation

/// Makes covers. The shared cover (about 1200 px tall) goes into the synced data folder so
/// every device and app can show it without the book; small grid thumbnails stay local.
///
/// A book that only exists in iCloud is downloaded for its cover and then evicted again, so
/// the user never sees it appear on the device.
public actor CoverService {
    public static let sharedCoverHeight: CGFloat = 1200
    public static let thumbnailHeight: CGFloat = 420

    private let store: RecordStore
    private let thumbnailDirectory: URL
    private let maxConcurrent: Int
    private struct Job { var book: Book; var fileURL: URL; var needsCloud: Bool }
    /// Books on the device, or with a shared cover already: cheap, so they go first.
    private var pendingLocal: [String] = []
    /// Books that have to be fetched from iCloud: one at a time, with a pause in between.
    private var pendingCloud: [String] = []
    private var jobs: [String: Job] = [:]
    private var running: Set<String> = []
    private var cloudRunning = 0
    private var nextCloudStart = Date.distantPast
    private var wakeTask: Task<Void, Never>?
    private var failed: Set<String> = []
    private var onCoverReady: (@Sendable (String, URL) -> Void)?
    private var onMetadata: (@Sendable (String, BookData) -> Void)?
    /// When false, books that are not on the device wait (for Wi-Fi, a charger, and so on).
    public private(set) var allowsCloudDownloads = true
    /// Pause between two books fetched from iCloud, so a big library does not saturate the network.
    public var cloudPause: TimeInterval

    public init(store: RecordStore, thumbnailDirectory: URL, maxConcurrent: Int = 2, cloudPause: TimeInterval = 2) {
        self.store = store
        self.thumbnailDirectory = thumbnailDirectory
        self.maxConcurrent = maxConcurrent
        self.cloudPause = cloudPause
        try? FileManager.default.createDirectory(at: thumbnailDirectory, withIntermediateDirectories: true)
    }

    public func setHandler(_ handler: @escaping @Sendable (String, URL) -> Void) {
        onCoverReady = handler
    }

    /// Called with a book's file metadata when a cover job had the file at hand anyway
    /// (it read the first page) and the book's metadata had not been read yet.
    public func setMetadataHandler(_ handler: @escaping @Sendable (String, BookData) -> Void) {
        onMetadata = handler
    }

    /// How a book that is not on the device is fetched for its cover, and let go of again.
    /// Nil for iCloud and Files folders (download, then evict); network libraries (#153, #155)
    /// download into their mirror folder and delete the copy.
    public struct Fetcher: Sendable {
        public var fetch: @Sendable (Book, URL) async throws -> Void
        public var discard: @Sendable (URL) -> Void
        /// A cover image from the server itself (Komga, Kavita), used instead of the book's first page.
        public var cover: (@Sendable (Book) async throws -> Data)?
        public init(fetch: @escaping @Sendable (Book, URL) async throws -> Void, discard: @escaping @Sendable (URL) -> Void,
                    cover: (@Sendable (Book) async throws -> Data)? = nil) {
            self.fetch = fetch
            self.discard = discard
            self.cover = cover
        }
    }
    private var fetcher: Fetcher?

    public func setFetcher(_ fetcher: Fetcher?) {
        self.fetcher = fetcher
    }

    public func setAllowsCloudDownloads(_ allowed: Bool) {
        guard allowed != allowsCloudDownloads else { return }
        allowsCloudDownloads = allowed
        pump()
    }

    /// While paused, no new cover is started (covers already being made finish). The app pauses
    /// while a book is open, so making covers never competes with turning pages.
    public private(set) var isPaused = false

    public func setPaused(_ paused: Bool) {
        guard paused != isPaused else { return }
        isPaused = paused
        pump()
    }

    /// Books still waiting to be fetched from iCloud for their covers.
    public var waitingForCloud: Int { pendingCloud.count }

    public nonisolated func thumbnailURL(bookId: String) -> URL {
        thumbnailDirectory.appendingPathComponent("\(bookId).jpg")
    }

    /// The local thumbnail if it exists already.
    public nonisolated func existingThumbnail(bookId: String) -> URL? {
        let url = thumbnailURL(bookId: bookId)
        return FileManager.default.fileExists(atPath: url.path) ? url : nil
    }

    /// Every thumbnail already made, by book id, from one listing of the thumbnail folder
    /// (much quicker at launch than checking each book's file in turn).
    public nonisolated func existingThumbnails() -> [String: URL] {
        let files = (try? FileManager.default.contentsOfDirectory(at: thumbnailDirectory, includingPropertiesForKeys: nil)) ?? []
        var found: [String: URL] = [:]
        found.reserveCapacity(files.count)
        for url in files where url.pathExtension == "jpg" {
            found[url.deletingPathExtension().lastPathComponent] = url
        }
        return found
    }

    /// Queues cover work. `urgent` books (on screen now) jump to the front.
    public func request(_ book: Book, fileURL: URL, urgent: Bool) {
        guard !book.isMissing, !failed.contains(book.id), !running.contains(book.id) else { return }
        if let thumbnail = existingThumbnail(bookId: book.id) {
            // Made already, but the app has not heard about it yet: say so, rather than
            // leaving the cell on its placeholder until the next rescan.
            onCoverReady?(book.id, thumbnail)
            return
        }
        let needsCloud: Bool
        if let job = jobs[book.id] {
            // Waiting to download the whole book, but another device's cover has arrived since
            // (#137): it moves to the quick queue, whether or not it is on screen.
            let coverArrived = job.needsCloud && store.existingCoverURL(bookId: book.id) != nil
            needsCloud = job.needsCloud && !coverArrived
            // Already queued: only move it up if it is on screen now.
            guard urgent || coverArrived else { return }
            if coverArrived { pendingCloud.removeAll { $0 == book.id } }
        } else {
            // A server with covers of its own (#156, #157) is quick, like a local book.
            needsCloud = !book.isDownloaded && store.existingCoverURL(bookId: book.id) == nil && fetcher?.cover == nil
        }
        // Only a book queued already can be in a queue: searching them for every new book made
        // queueing a whole library's covers take time that grew with the square of its size.
        let queued = jobs[book.id] != nil
        jobs[book.id] = Job(book: book, fileURL: fileURL, needsCloud: needsCloud)
        if needsCloud {
            if queued { pendingCloud.removeAll { $0 == book.id } }
            if urgent { pendingCloud.insert(book.id, at: 0) } else { pendingCloud.append(book.id) }
        } else {
            if queued { pendingLocal.removeAll { $0 == book.id } }
            if urgent { pendingLocal.insert(book.id, at: 0) } else { pendingLocal.append(book.id) }
        }
        pump()
    }

    /// Whether the book's thumbnail no longer shows its cover, so it should be made again: the
    /// cover was edited (or reset) after the thumbnail was made, or the edited cover file
    /// (`.custom.jpg`) is not the one the thumbnail was made from. iCloud can deliver another
    /// device's edited cover before or after its record, and a newer edit can replace an older
    /// one while this device still has the old file, so the record's date alone misses some edits.
    /// A thumbnail made before the app noted its source only gets the date test.
    public nonisolated func thumbnailIsStale(bookId: String, record: BookRecord?) -> Bool {
        guard let thumb = existingThumbnail(bookId: bookId) else { return false }
        let made = (try? thumb.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
        if let edited = record?.cover?.updatedAt, edited > made { return true }
        guard let source = Self.readSource(of: thumb),
              let custom = Self.stamp(of: store.coverURL(bookId: bookId, custom: true)) else { return false }
        return custom != source
    }

    /// Notes on the thumbnail which shared cover file it was made from (see `thumbnailIsStale`).
    private static func noteSource(of thumbURL: URL, store: RecordStore, bookId: String) {
        let source = stamp(of: store.coverURL(bookId: bookId, custom: true))
            ?? stamp(of: store.coverURL(bookId: bookId, custom: false)) ?? "none"
        thumbURL.withUnsafeFileSystemRepresentation { path in
            guard let path else { return }
            _ = source.withCString { setxattr(path, sourceAttribute, $0, strlen($0), 0, 0) }
        }
    }

    private static let sourceAttribute = "com.komareader.cover-source"

    private static func readSource(of thumbURL: URL) -> String? {
        thumbURL.withUnsafeFileSystemRepresentation { path -> String? in
            guard let path else { return nil }
            let size = getxattr(path, sourceAttribute, nil, 0, 0, 0)
            guard size > 0 else { return nil }
            var buffer = [UInt8](repeating: 0, count: size)
            guard getxattr(path, sourceAttribute, &buffer, size, 0, 0) == size else { return nil }
            return String(decoding: buffer, as: UTF8.self)
        }
    }

    /// A cover file's name, size and date, or nil if there is none.
    private static func stamp(of url: URL) -> String? {
        guard let values = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey]),
              let date = values.contentModificationDate else { return nil }
        return "\(url.lastPathComponent)|\(values.fileSize ?? 0)|\(date.timeIntervalSince1970)"
    }

    /// Removes the local thumbnail so it is rebuilt (for example after a cover edit).
    public func invalidate(bookId: String) {
        try? FileManager.default.removeItem(at: thumbnailURL(bookId: bookId))
        failed.remove(bookId)
    }

    private func pump() {
        guard !isPaused else { return }
        while running.count < maxConcurrent, !pendingLocal.isEmpty {
            start(pendingLocal.removeFirst(), cloud: false)
        }
        guard allowsCloudDownloads, cloudRunning == 0, running.count < maxConcurrent, !pendingCloud.isEmpty else { return }
        let wait = nextCloudStart.timeIntervalSinceNow
        if wait > 0 {
            guard wakeTask == nil else { return }
            wakeTask = Task { [weak self] in
                try? await Task.sleep(for: .seconds(wait))
                await self?.wake()
            }
            return
        }
        start(pendingCloud.removeFirst(), cloud: true)
    }

    private func wake() {
        wakeTask = nil
        pump()
    }

    private func start(_ id: String, cloud: Bool) {
        guard let job = jobs.removeValue(forKey: id) else { return }
        running.insert(id)
        if cloud { cloudRunning += 1 }
        Task.detached(priority: .utility) { [store, thumbnailDirectory, fetcher] in
            let (result, metadata) = await Self.makeCover(book: job.book, fileURL: job.fileURL, store: store, thumbnailDirectory: thumbnailDirectory, fetcher: fetcher)
            await self.finish(id: id, thumbnail: result, metadata: metadata, cloud: cloud)
        }
    }

    private func finish(id: String, thumbnail: URL?, metadata: BookData?, cloud: Bool) {
        if let metadata { onMetadata?(id, metadata) }
        running.remove(id)
        if cloud {
            cloudRunning -= 1
            nextCloudStart = Date().addingTimeInterval(cloudPause)
        }
        if let thumbnail { onCoverReady?(id, thumbnail) } else { failed.insert(id) }
        pump()
    }

    private static func makeCover(book: Book, fileURL: URL, store: RecordStore, thumbnailDirectory: URL, fetcher: Fetcher?) async -> (URL?, BookData?) {
        let thumbURL = thumbnailDirectory.appendingPathComponent("\(book.id).jpg")
        ActivityLog.note("cover for \(book.relativePath)")
        do {
            // 1. A cover made by another device (or the Windows app) is already synced.
            if let shared = store.existingCoverURL(bookId: book.id) {
                // Made on another device and maybe still in iCloud only: fetch the cover (small)
                // rather than fall back to downloading the whole book (#137).
                try await CloudFiles.download(shared, timeout: 120)
                try writeThumbnail(from: try ImageDecoder.downsample(url: shared, maxPixelSize: thumbnailHeight), to: thumbURL)
                noteSource(of: thumbURL, store: store, bookId: book.id)
                return (thumbURL, nil)
            }
            // 2. Otherwise read the first page, fetching the book from iCloud if needed.
            if let fetcher, let cover = fetcher.cover, !(book.isDownloaded && FileManager.default.fileExists(atPath: fileURL.path)) {
                let data = try await cover(book)
                let image = try ImageDecoder.downsample(data: data, maxPixelSize: sharedCoverHeight)
                guard let jpeg = try coverJPEG(image) else { return (nil, nil) }
                try store.writeCover(jpeg, bookId: book.id)
                try writeThumbnail(from: try ImageDecoder.downsample(data: jpeg, maxPixelSize: thumbnailHeight), to: thumbURL)
                noteSource(of: thumbURL, store: store, bookId: book.id)
                return (thumbURL, nil)
            }
            if let fetcher {
                let wasDownloaded = book.isDownloaded && FileManager.default.fileExists(atPath: fileURL.path)
                if !wasDownloaded { try await fetcher.fetch(book, fileURL) }
                defer { if !wasDownloaded { fetcher.discard(fileURL) } }
                return try await coverFromFile(book: book, fileURL: fileURL, store: store, thumbURL: thumbURL)
            }
            let wasDownloaded = CloudFiles.isDownloaded(fileURL)
            if !wasDownloaded { try await CloudFiles.download(fileURL) }
            defer { if !wasDownloaded { try? CloudFiles.evict(fileURL) } }
            return try await coverFromFile(book: book, fileURL: fileURL, store: store, thumbURL: thumbURL)
        } catch {
            return (nil, nil)
        }
    }

    /// Makes the shared cover and the thumbnail from a book that is on the device.
    private static func coverFromFile(book: Book, fileURL: URL, store: RecordStore, thumbURL: URL) async throws -> (URL?, BookData?) {
        do {
            // Decoded larger than the cover, so the margin check still sees a one-pixel white edge.
            // While the file is here (a book in iCloud is removed again below), read its metadata
            // too, in the same pass over the archive where it can.
            let (page, metadata) = try await BookSourceFactory.firstPage(url: fileURL, format: book.format, maxPixelSize: analysisHeight,
                                                                         wantsMetadata: !book.metadataRead)
            guard let jpeg = try coverJPEG(page) else { return (nil, metadata) }
            try store.writeCover(jpeg, bookId: book.id)
            let shown = autoCrop(page, book: book, store: store) ?? jpeg
            try writeThumbnail(from: try ImageDecoder.downsample(data: shown, maxPixelSize: thumbnailHeight), to: thumbURL)
            noteSource(of: thumbURL, store: store, bookId: book.id)
            return (thumbURL, metadata)
        } catch {
            return (nil, nil)
        }
    }

    /// Trims plain white, black or grey margins from a cover made for the first time (or
    /// regenerated). The trim is saved like a cover edit: a recipe in the record and a rendered
    /// `.custom.jpg`, so it syncs, shows its handles in Edit Cover, and Reset undoes it. Books
    /// whose record already has a real edit are left alone. Returns the trimmed cover's JPEG.
    private static func autoCrop(_ page: CGImage, book: Book, store: RecordStore) -> Data? {
        var record = store.read(bookId: book.id)
            ?? BookRecord(bookId: book.id, file: .init(path: book.relativePath, size: book.size, modified: book.modified))
        if let edit = record.cover, !edit.isDefault { return nil }
        // Another device's edited cover is already here (its record may still be on its way).
        if FileManager.default.fileExists(atPath: store.coverURL(bookId: book.id, custom: true).path) { return nil }
        guard let crop = ImageAnalysis.marginCrop(of: page),
              let trimmed = CoverRenderer.crop(page, to: crop),
              let jpeg = try? coverJPEG(trimmed) else { return nil }
        do {
            try store.writeCover(jpeg, bookId: book.id, custom: true)
            // Dated as old as can be, so any cover the user edits or resets on any device wins
            // the merge over a trim a device worked out by itself, whenever it did.
            record.cover = BookRecord.CoverEdit(page: 0, crop: crop, updatedAt: BookRecord.CoverEdit.automaticDate)
            try store.write(record)
            return jpeg
        } catch {
            try? store.deleteCover(bookId: book.id, custom: true)
            return nil
        }
    }

    /// The first page is read at up to this size for the margin check, then scaled to the cover.
    static let analysisHeight: CGFloat = 2400

    /// `image` as a cover JPEG, no larger than `sharedCoverHeight`.
    private static func coverJPEG(_ image: CGImage) throws -> Data? {
        guard CGFloat(max(image.width, image.height)) > sharedCoverHeight else { return ImageDecoder.jpegData(image, quality: 0.85) }
        guard let full = ImageDecoder.jpegData(image, quality: 0.92) else { return nil }
        return ImageDecoder.jpegData(try ImageDecoder.downsample(data: full, maxPixelSize: sharedCoverHeight), quality: 0.85)
    }

    private static func writeThumbnail(from image: CGImage, to url: URL) throws {
        guard let data = ImageDecoder.jpegData(image, quality: 0.8) else { throw ArchiveError(message: "Could not encode thumbnail") }
        try data.write(to: url, options: .atomic)
    }
}
