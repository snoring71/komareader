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
        let readerDefaults: LookupJSON = .object(["direction": .string("rightToLeft"), "contrast": .number(0.25), "pages": .number(2),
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
