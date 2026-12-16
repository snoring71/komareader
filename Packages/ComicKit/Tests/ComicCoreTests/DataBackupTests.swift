@testable import ComicCore
import Foundation
import Testing

/// Backing up the data folder and restoring it (#167).
@Suite struct DataBackupTests {
    private func tempDir() -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("backup-\(UUID().uuidString)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    @Test func backUpAndRestore() throws {
        let root = tempDir()
        let store = try RecordStore.open(dataRoot: root, folderName: "Comics")
        var record = BookRecord(bookId: "A", file: .init(path: "a.cbz", size: 1, modified: nil))
        record.tags = .init(value: ["Before"], updatedAt: Date(timeIntervalSince1970: 10))
        record.cover = .init(page: 2, updatedAt: Date(timeIntervalSince1970: 10))
        try store.write(record)
        try store.writeCover(Data([1, 2, 3]), bookId: "A", custom: true)
        try store.writeCover(Data([9]), bookId: "A", custom: false)

        let folder = tempDir().appendingPathComponent("Backup 1", isDirectory: true)
        let manifest = try DataBackup.make(dataRoot: root, into: folder, settings: Data("{}".utf8), automatic: false, device: "iPad")
        #expect(manifest.bookCount == 1)
        #expect(DataBackup.manifest(in: folder)?.libraries.first?.folderName == "Comics")
        #expect(DataBackup.settings(in: folder) == Data("{}".utf8))
        let copied = folder.appendingPathComponent("Libraries/\(store.info.libraryId)/covers")
        #expect(FileManager.default.fileExists(atPath: copied.appendingPathComponent("A.custom.jpg").path))
        #expect(!FileManager.default.fileExists(atPath: copied.appendingPathComponent("A.jpg").path))

        // Changed after the backup, then restored.
        var changed = try #require(store.read(bookId: "A"))
        changed.tags = .init(value: ["After"], updatedAt: Date(timeIntervalSince1970: 20))
        changed.cover = .init(page: 0, updatedAt: Date(timeIntervalSince1970: 20))
        try store.write(changed)
        try store.deleteCover(bookId: "A", custom: true)

        let result = try DataBackup.restore(from: folder, into: root, at: Date(timeIntervalSince1970: 30))
        #expect(result.changed == 1)
        let restored = try #require(store.read(bookId: "A"))
        #expect(restored.tags?.value == ["Before"])
        #expect(restored.cover?.page == 2)
        #expect((try? Data(contentsOf: store.coverURL(bookId: "A", custom: true))) == Data([1, 2, 3]))
    }
}
