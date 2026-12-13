import ComicCore
import Foundation

/// A file or folder on a network source (WebDAV #153, SMB #155).
public struct RemoteItem: Sendable, Hashable {
    public var name: String
    public var isDirectory: Bool
    public var size: Int64?
    public var modified: Date?

    public init(name: String, isDirectory: Bool, size: Int64?, modified: Date?) {
        self.name = name
        self.isDirectory = isDirectory
        self.size = size
        self.modified = modified
    }
}

/// What a network library needs from its server: list a folder, fetch a file. Paths are
/// relative to the library's folder on the server, "/" separated, "" for the folder itself.
public protocol RemoteFileClient: Sendable {
    func list(_ path: String) async throws -> [RemoteItem]
    /// Writes the file at `path` to `destination` (replacing it), telling `progress` 0…1.
    func download(_ path: String, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws
    /// Ends the connection when the library closes.
    func close()
}

public enum RemoteError: LocalizedError, Sendable {
    case http(Int)
    case badResponse
    case notConnected(String)

    public var errorDescription: String? {
        switch self {
        case .http(401), .http(403): "The server didn't accept the user name or password."
        case .http(404): "The folder wasn't found on the server."
        case .http(let code): "The server answered \(code) (\(HTTPURLResponse.localizedString(forStatusCode: code)))."
        case .badResponse: "The server's answer couldn't be read."
        case .notConnected(let reason): reason
        }
    }
}

/// A network library keeps the books it has downloaded in a folder on the device that mirrors
/// the server's layout, so the rest of the app reads them like any local book. A book is
/// "downloaded" when its mirror copy exists (with the server's size).
public enum RemoteMirror {
    /// Marks a folder-of-images book whose pages have all been fetched.
    static let completeMarker = ".komareader-complete"

    public static func isDownloaded(_ url: URL, format: BookFormat, size: Int64?) -> Bool {
        let fm = FileManager.default
        if format == .folder {
            return fm.fileExists(atPath: url.appendingPathComponent(completeMarker).path)
        }
        guard let values = try? url.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey]), values.isRegularFile == true else { return false }
        if let size, let local = values.fileSize { return Int64(local) == size }
        return true
    }

    /// Fetches a book into its mirror location: a file through a temporary copy, so a broken
    /// download never looks finished; a folder of images page by page.
    public static func download(client: RemoteFileClient, path: String, format: BookFormat, to url: URL,
                                progress: (@Sendable (Double) -> Void)?) async throws {
        let fm = FileManager.default
        try fm.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        if format == .folder {
            try fm.createDirectory(at: url, withIntermediateDirectories: true)
            let pages = try await client.list(path).filter { !$0.isDirectory && (PageFilter.isPage(path: $0.name) || BookData.isComicInfo(path: $0.name)) }
            for (i, page) in pages.enumerated() {
                try Task.checkCancellation()
                let target = url.appendingPathComponent(page.name)
                if let size = page.size, let local = (try? target.resourceValues(forKeys: [.fileSizeKey]))?.fileSize, Int64(local) == size { continue }
                try await client.download(path.isEmpty ? page.name : "\(path)/\(page.name)", to: target, progress: nil)
                progress?(Double(i + 1) / Double(max(1, pages.count)))
            }
            fm.createFile(atPath: url.appendingPathComponent(completeMarker).path, contents: nil)
            return
        }
        let temp = url.deletingLastPathComponent().appendingPathComponent(".download-\(UUID().uuidString)")
        defer { try? fm.removeItem(at: temp) }
        try await client.download(path, to: temp, progress: progress)
        if fm.fileExists(atPath: url.path) { try fm.removeItem(at: url) }
        try fm.moveItem(at: temp, to: url)
    }

    /// Frees a downloaded book's space on the device.
    public static func remove(_ url: URL) throws {
        if FileManager.default.fileExists(atPath: url.path) { try FileManager.default.removeItem(at: url) }
    }
}

/// Lists every book in a network library, folder by folder, a few folders at a time.
public enum RemoteScanner {
    public static func scan(client: RemoteFileClient, mirror: URL, maxConcurrent: Int = 6) async throws -> [ScannedBook] {
        var books: [ScannedBook] = []
        // The library's own folder must answer: if it doesn't, the server is offline and the
        // books are left as they were.
        var pending: [(path: String, items: [RemoteItem])] = [("", try await client.list(""))]
        while !pending.isEmpty {
            var next: [String] = []
            for (path, items) in pending {
                next += visit(path: path, items: items, mirror: mirror, into: &books)
            }
            pending = []
            var index = 0
            while index < next.count {
                try Task.checkCancellation()
                let wave = next[index..<min(next.count, index + maxConcurrent)]
                index += wave.count
                let listed = await withTaskGroup(of: (String, [RemoteItem]?).self) { group in
                    for path in wave {
                        group.addTask { (path, try? await client.list(path)) }
                    }
                    var results: [(String, [RemoteItem])] = []
                    for await (path, items) in group { if let items { results.append((path, items)) } }
                    return results
                }
                pending += listed.map { (path: $0.0, items: $0.1) }
            }
        }
        return books.naturallySorted(by: \.relativePath)
    }

    /// Adds a folder's books; returns its subfolders to list next.
    static func visit(path: String, items: [RemoteItem], mirror: URL, into books: inout [ScannedBook]) -> [String] {
        var subfolders: [String] = []
        var images = 0, others = 0
        var newest: Date?
        func join(_ name: String) -> String { path.isEmpty ? name : "\(path)/\(name)" }
        for item in items where !item.name.hasPrefix(".") {
            if item.isDirectory {
                subfolders.append(join(item.name))
                continue
            }
            let ext = (item.name as NSString).pathExtension
            if let format = BookFormat.from(pathExtension: ext) {
                guard format.isEnabled else { continue }
                let relative = join(item.name)
                let url = mirror.appendingPathComponent(relative)
                books.append(ScannedBook(url: url, relativePath: relative, format: format, size: item.size, modified: item.modified,
                                         isDownloaded: RemoteMirror.isDownloaded(url, format: format, size: item.size)))
            } else if PageFilter.isPage(path: item.name) {
                images += 1
                if let m = item.modified, newest.map({ m > $0 }) ?? true { newest = m }
            } else if BookData.isComicInfo(path: item.name) {
            } else {
                others += 1
            }
        }
        if !path.isEmpty, subfolders.isEmpty, images > 0, others == 0 {
            let url = mirror.appendingPathComponent(path, isDirectory: true)
            books.append(ScannedBook(url: url, relativePath: path, format: .folder, size: nil, modified: newest,
                                     isDownloaded: RemoteMirror.isDownloaded(url, format: .folder, size: nil)))
            return []
        }
        return subfolders
    }
}
