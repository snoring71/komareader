@testable import ComicCore
import Foundation
import Testing

/// settings.json (#140): groups merge one at a time, newest wins, and the file round-trips.
@Suite struct SyncedSettingsTests {
    private func tempRoot() -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    @Test func groupsMergeNewestFirst() {
        let old = Date(timeIntervalSince1970: 10), new = Date(timeIntervalSince1970: 20)
        let a = SyncedSettings(groups: [
            "libraryAppearance": .init(values: ["library.coverShape": .string("manga")], updatedAt: new),
            "reading": .init(values: ["showCoverIntro": .bool(true)], updatedAt: old),
        ])
        let b = SyncedSettings(groups: [
            "libraryAppearance": .init(values: ["library.coverShape": .string("comic")], updatedAt: old),
            "reading": .init(values: ["showCoverIntro": .bool(false)], updatedAt: new),
            "future": .init(values: ["x": .number(1)], updatedAt: old),
        ])
        for merged in [a.merged(with: b), b.merged(with: a)] {
            #expect(merged.groups["libraryAppearance"]?.values["library.coverShape"] == .string("manga"))
            #expect(merged.groups["reading"]?.values["showCoverIntro"] == .bool(false))
            // A group this version does not know is kept.
            #expect(merged.groups["future"] != nil)
        }
    }

    @Test func fileRoundTripsAndMerges() throws {
        let root = tempRoot()
        #expect(SyncedSettings.read(dataRoot: root) == nil)
        let readerDefaults: JSONValue = .object(["direction": .string("rightToLeft"), "contrast": .number(0.25), "pages": .number(2),
                                                 "looks": .array([.null, .bool(true)])])
        try SyncedSettings.write(groups: ["bookDefaults": .init(values: ["readerDefaults": readerDefaults], updatedAt: Date(timeIntervalSince1970: 100))], dataRoot: root)
        try SyncedSettings.write(groups: ["reading": .init(values: ["reader.pageTurnSound": .bool(true)], updatedAt: Date(timeIntervalSince1970: 50))], dataRoot: root)
        // An older copy of a group does not replace a newer one.
        try SyncedSettings.write(groups: ["bookDefaults": .init(values: [:], updatedAt: Date(timeIntervalSince1970: 1))], dataRoot: root)

        let read = try #require(SyncedSettings.read(dataRoot: root))
        #expect(read.groups["bookDefaults"]?.values["readerDefaults"] == readerDefaults)
        #expect(read.groups["reading"]?.values["reader.pageTurnSound"] == .bool(true))
        // Whole numbers are written as integers.
        let text = try String(contentsOf: root.appendingPathComponent("settings.json"), encoding: .utf8)
        #expect(text.contains("\"pages\" : 2"))
        #expect(!text.contains("2.0"))
    }
}

/// Restoring a book's record from a backup (#167).
@Suite struct RestoreTests {
    @Test func restoreTakesTheBackupAndKeepsNewerProgress() {
        let then = Date(timeIntervalSince1970: 100), later = Date(timeIntervalSince1970: 200), now = Date(timeIntervalSince1970: 300)
        var backup = BookRecord(bookId: "b", file: .init(path: "b.cbz", size: 1, modified: nil))
        backup.tags = .init(value: ["Kept"], updatedAt: then)
        backup.progress["ipad-1"] = .init(page: 3, pageCount: 20, finished: false, updatedAt: then)
        var current = backup
        current.tags = .init(value: ["Changed"], updatedAt: later)
        current.rating = .init(value: 4, updatedAt: later)
        current.progress["ipad-1"] = .init(page: 9, pageCount: 20, finished: false, updatedAt: later)

        let restored = current.restoring(backup, at: now)
        #expect(restored.tags?.value == ["Kept"])
        #expect(restored.tags?.updatedAt == now)
        // Not rated in the backup: the rating is taken off, and the removal is new.
        #expect(restored.rating?.value == nil)
        #expect(restored.rating?.updatedAt == now)
        #expect(restored.progress["ipad-1"]?.page == 9)
        // Wins the merge with the copy from before the restore.
        #expect(current.merged(with: restored).tags?.value == ["Kept"])
        // Nothing to change: nothing is written anew.
        #expect(backup.restoring(backup, at: now) == backup)
    }
}
