import Foundation

/// Download and remove-from-device for iCloud Drive files, and files in other companies'
/// Files folders that work the same way (#149). Removing only drops the local copy;
/// the file in iCloud is untouched.
public enum CloudFiles {
    public static func isDownloaded(_ url: URL) -> Bool {
        var url = url
        url.removeAllCachedResourceValues()
        let values = try? url.resourceValues(forKeys: [.isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey])
        return LibraryScanner.isLocal(values) && FileManager.default.fileExists(atPath: url.path)
    }

    public static func isInCloud(_ url: URL) -> Bool {
        (try? url.resourceValues(forKeys: [.isUbiquitousItemKey]))?.isUbiquitousItem == true
    }

    public static func startDownload(_ url: URL) throws {
        try FileManager.default.startDownloadingUbiquitousItem(at: url)
    }

    /// Starts the download if needed and waits until the file is on the device.
    /// `progress` is told how far along it is (0…1) when that can be seen: from the space
    /// the file takes on the device against `expectedSize`.
    public static func download(_ url: URL, expectedSize: Int64? = nil, timeout: TimeInterval = 600,
                                progress: (@Sendable (Double) -> Void)? = nil) async throws {
        if isDownloaded(url) { return }
        do {
            try startDownload(url)
        } catch {
            // Some other companies' Files folders (#149) don't take download requests; a
            // coordinated read makes their file provider fetch the file instead.
            try await coordinatedFetch(url)
            if FileManager.default.fileExists(atPath: url.path) { return }
            throw error
        }
        let deadline = Date().addingTimeInterval(timeout)
        while !isDownloaded(url) {
            try Task.checkCancellation()
            if Date() > deadline { throw CocoaError(.ubiquitousFileUnavailable) }
            var check = url
            check.removeAllCachedResourceValues()
            let values = try? check.resourceValues(forKeys: [.ubiquitousItemDownloadingErrorKey, .totalFileAllocatedSizeKey])
            if let error = values?.ubiquitousItemDownloadingError {
                throw error
            }
            if let progress, let expectedSize, expectedSize > 0, let allocated = values?.totalFileAllocatedSize, allocated > 0 {
                progress(min(0.99, Double(allocated) / Double(expectedSize)))
            }
            try await Task.sleep(for: .milliseconds(400))
        }
    }

    /// Reads the file through NSFileCoordinator, which has its file provider put it on the device.
    static func coordinatedFetch(_ url: URL) async throws {
        try await Task.detached(priority: .userInitiated) {
            var coordinationError: NSError?
            var readError: Error?
            NSFileCoordinator().coordinate(readingItemAt: url, options: [], error: &coordinationError) { _ in
                // Opening the file is enough; nothing needs to be read here.
                if !FileManager.default.isReadableFile(atPath: url.path) { readError = CocoaError(.fileReadNoPermission) }
            }
            if let coordinationError { throw coordinationError }
            if let readError { throw readError }
        }.value
    }

    public static func evict(_ url: URL) throws {
        guard isInCloud(url) else { return }
        try FileManager.default.evictUbiquitousItem(at: url)
    }
}
