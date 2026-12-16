import Foundation

/// A dated copy of the app's own data, and putting it back (#167).
///
///     <backup folder>/
///       backup.json                  what is in it (see `Manifest`)
///       settings.json                the settings, as `SyncedSettings`
///       Libraries/<libraryId>/       library.json, tags.json, lists.json,
///                                    books/<bookId>.json, covers/<bookId>.custom.jpg
///       History/<deviceId>/<yyyy-MM>.json   reading history (#181)
///
/// Covers the app made itself (`covers/<bookId>.jpg`) are left out: they are made again from
/// the books, and they are most of the data folder's size.
public enum DataBackup {
    public struct Manifest: Codable, Equatable, Sendable {
        public var schema: Int
        public var createdAt: Date
        /// Made by the weekly backup, rather than by Back Up Now.
        public var automatic: Bool
        /// The device's name, as people know it.
        public var device: String
        public var libraries: [Library]

        public struct Library: Codable, Equatable, Sendable {
            public var libraryId: String
            public var folderName: String
            public var books: Int
        }

        public init(createdAt: Date, automatic: Bool, device: String, libraries: [Library] = []) {
            self.schema = 1
            self.createdAt = createdAt
            self.automatic = automatic
            self.device = device
            self.libraries = libraries
        }

        public var bookCount: Int { libraries.reduce(0) { $0 + $1.books } }
    }

    public static let manifestName = "backup.json"
    public static let settingsName = "settings.json"

    /// Copies the data under `dataRoot` into a new folder `folder` (which must not exist yet),
    /// with `settings` beside it. Records still in iCloud only are downloaded as they are read.
    /// Returns the manifest written.
    @discardableResult
    public static func make(dataRoot: URL, into folder: URL, settings: Data?, createdAt: Date = Date(),
                            automatic: Bool, device: String) throws -> Manifest {
        let fm = FileManager()
        let staging = folder.deletingLastPathComponent().appendingPathComponent(".\(folder.lastPathComponent).partial", isDirectory: true)
        try? fm.removeItem(at: staging)
        try fm.createDirectory(at: staging, withIntermediateDirectories: true)
        var manifest = Manifest(createdAt: createdAt, automatic: automatic, device: device)
        let decoder = RecordCoding.decoder()
        let libraries = dataRoot.appendingPathComponent("Libraries", isDirectory: true)
        let dirs = ((try? fm.contentsOfDirectory(at: libraries, includingPropertiesForKeys: nil)) ?? [])
            .filter { !$0.lastPathComponent.hasPrefix(".") }
        do {
            for dir in dirs {
                guard let infoData = RecordStore.coordinatedRead(dir.appendingPathComponent("library.json")),
                      let info = try? decoder.decode(LibraryInfo.self, from: infoData) else { continue }
                let target = staging.appendingPathComponent("Libraries/\(dir.lastPathComponent)", isDirectory: true)
                try fm.createDirectory(at: target.appendingPathComponent("books"), withIntermediateDirectories: true)
                try fm.createDirectory(at: target.appendingPathComponent("covers"), withIntermediateDirectories: true)
                try infoData.write(to: target.appendingPathComponent("library.json"))
                for name in ["tags.json", "lists.json"] {
                    if let data = RecordStore.coordinatedRead(dir.appendingPathComponent(name)) {
                        try data.write(to: target.appendingPathComponent(name))
                    }
                }
                var books = 0
                for url in RecordStore.itemURLs(in: dir.appendingPathComponent("books")) where url.pathExtension == "json" {
                    guard let data = RecordStore.coordinatedRead(url) else { continue }
                    try data.write(to: target.appendingPathComponent("books/\(url.lastPathComponent)"))
                    books += 1
                }
                for url in RecordStore.itemURLs(in: dir.appendingPathComponent("covers")) where url.lastPathComponent.hasSuffix(".custom.jpg") {
                    guard let data = RecordStore.coordinatedRead(url) else { continue }
                    try data.write(to: target.appendingPathComponent("covers/\(url.lastPathComponent)"))
                }
                manifest.libraries.append(.init(libraryId: info.libraryId, folderName: info.folderName, books: books))
            }
            try ReadingHistoryStore(dataRoot: dataRoot).copy(into: staging)
            if let settings { try settings.write(to: staging.appendingPathComponent(settingsName)) }
            try RecordCoding.encoder().encode(manifest).write(to: staging.appendingPathComponent(manifestName))
            try fm.moveItem(at: staging, to: folder)
        } catch {
            try? fm.removeItem(at: staging)
            throw error
        }
        return manifest
    }

    /// The manifest of the backup in `folder`, or nil if it isn't one.
    public static func manifest(in folder: URL) -> Manifest? {
        guard let data = RecordStore.coordinatedRead(folder.appendingPathComponent(manifestName)) else { return nil }
        return try? RecordCoding.decoder().decode(Manifest.self, from: data)
    }

    /// The backup's settings file, if it has one.
    public static func settings(in folder: URL) -> Data? {
        RecordStore.coordinatedRead(folder.appendingPathComponent(settingsName))
    }

    /// What a restore changed.
    public struct RestoreResult: Equatable, Sendable {
        public var libraries = 0
        public var books = 0
        public var changed = 0
    }

    /// Puts the backup in `folder` back into `dataRoot`. Each book's data takes the backup's
    /// values dated `date` (see `BookRecord.restoring`), so the restore wins on every device;
    /// reading progress reached since the backup is kept. Books added since the backup are
    /// left as they are. Tag and list files are replaced by the backup's. Reading history is
    /// merged: sessions since the backup are kept.
    public static func restore(from folder: URL, into dataRoot: URL, at date: Date = Date()) throws -> RestoreResult {
        let fm = FileManager()
        let decoder = RecordCoding.decoder()
        var result = RestoreResult()
        try ReadingHistoryStore(dataRoot: dataRoot).restore(from: folder)
        let libraries = folder.appendingPathComponent("Libraries", isDirectory: true)
        let dirs = (try? fm.contentsOfDirectory(at: libraries, includingPropertiesForKeys: nil)) ?? []
        for dir in dirs {
            guard let infoData = try? Data(contentsOf: dir.appendingPathComponent("library.json")),
                  let info = try? decoder.decode(LibraryInfo.self, from: infoData) else { continue }
            let store = try RecordStore.open(dataRoot: dataRoot, folderName: info.folderName, sourceKey: info.sourceKey)
            result.libraries += 1
            for name in ["tags.json", "lists.json"] {
                let url = dir.appendingPathComponent(name)
                if let data = try? Data(contentsOf: url) {
                    try RecordStore.coordinatedWrite(data, to: store.root.appendingPathComponent(name))
                }
            }
            let books = dir.appendingPathComponent("books", isDirectory: true)
            let covers = dir.appendingPathComponent("covers", isDirectory: true)
            for url in (try? fm.contentsOfDirectory(at: books, includingPropertiesForKeys: nil)) ?? [] where url.pathExtension == "json" {
                guard let data = try? Data(contentsOf: url), let backup = try? decoder.decode(BookRecord.self, from: data) else { continue }
                result.books += 1
                let current = store.read(bookId: backup.bookId)
                let restored = current?.restoring(backup, at: date) ?? backup
                if restored != current {
                    try RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(restored), to: store.recordURL(bookId: backup.bookId))
                    result.changed += 1
                }
                // The edited cover goes with the cover edit.
                guard restored.cover != current?.cover else { continue }
                let custom = covers.appendingPathComponent("\(backup.bookId).custom.jpg")
                if let jpeg = try? Data(contentsOf: custom) {
                    try store.writeCover(jpeg, bookId: backup.bookId, custom: true)
                } else {
                    try store.deleteCover(bookId: backup.bookId, custom: true)
                }
            }
        }
        return result
    }
}
