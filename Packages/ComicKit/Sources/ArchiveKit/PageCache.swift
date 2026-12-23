import Foundation

/// Keeps the folder of unpacked books from growing without end. Every archive opened is unpacked
/// into its own folder there, and iOS only empties it when the device is nearly full.
public enum PageCache {
    /// Room for roughly the last 15 to 25 volumes, so going back to a recent one opens at once.
    public static let defaultLimit: Int64 = 2 * 1024 * 1024 * 1024

    private static let lock = NSLock()
    /// How many open books use each folder, by its name (made from the file's name, size and date).
    nonisolated(unsafe) private static var inUse: [String: Int] = [:]
    private static let trashPrefix = "trash-"

    /// Held by an open book: its folder is never removed while this lives.
    final class Use: Sendable {
        private let name: String

        init(_ name: String) {
            self.name = name
            PageCache.lock.withLock { PageCache.inUse[name, default: 0] += 1 }
        }

        deinit {
            PageCache.lock.withLock {
                let left = (PageCache.inUse[name] ?? 1) - 1
                PageCache.inUse[name] = left > 0 ? left : nil
            }
        }
    }

    /// Removes the books opened longest ago until the rest fit in `limit` bytes. Open books always
    /// stay. Reads the size of every unpacked page, so call it off the main thread.
    public static func trim(_ root: URL, limit: Int64 = defaultLimit) {
        let fm = FileManager.default
        let folders = (try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.contentModificationDateKey])) ?? []
        var books: [(url: URL, date: Date, size: Int64)] = []
        for folder in folders {
            if folder.lastPathComponent.hasPrefix(trashPrefix) {
                // Left from a trim that was cut short.
                try? fm.removeItem(at: folder)
                continue
            }
            let date = (try? folder.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
            books.append((folder, date, size(of: folder)))
        }
        var total = books.reduce(Int64(0)) { $0 + $1.size }
        for book in books.sorted(by: { $0.date < $1.date }) {
            if total <= limit { break }
            // Moved aside while no book can be opened from it, then deleted, which takes longer.
            let trash = root.appendingPathComponent(trashPrefix + UUID().uuidString, isDirectory: true)
            let moved = lock.withLock { () -> Bool in
                guard inUse[book.url.lastPathComponent] == nil else { return false }
                return (try? fm.moveItem(at: book.url, to: trash)) != nil
            }
            guard moved else { continue }
            try? fm.removeItem(at: trash)
            total -= book.size
        }
    }

    private static func size(of folder: URL) -> Int64 {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.fileSizeKey])) ?? []
        return files.reduce(Int64(0)) { $0 + Int64((try? $1.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? 0) }
    }
}
