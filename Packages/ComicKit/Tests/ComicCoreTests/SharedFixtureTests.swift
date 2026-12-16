@testable import ComicCore
import Foundation
import Testing

/// The test cases in docs/fixtures, which the Windows app's C# tests check too, so both apps
/// work out the same ids, page order and merges.
@Suite struct SharedFixtureTests {
    private static let fixtures = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent() // ComicCoreTests
        .deletingLastPathComponent() // Tests
        .deletingLastPathComponent() // ComicKit
        .deletingLastPathComponent() // Packages
        .deletingLastPathComponent() // repo
        .appendingPathComponent("docs/fixtures", isDirectory: true)

    private func json(_ name: String) throws -> Any {
        try JSONSerialization.jsonObject(with: Data(contentsOf: Self.fixtures.appendingPathComponent(name)))
    }

    private func decode<T: Decodable>(_ type: T.Type, _ value: Any) throws -> T {
        try RecordCoding.decoder().decode(type, from: JSONSerialization.data(withJSONObject: value))
    }

    @Test func stableIds() throws {
        let items = try #require(try json("stable-ids.json") as? [[String: String]])
        for item in items {
            let name = item["name"]!
            let id = item["kind"] == "library" ? StableID.library(folderName: name) : StableID.book(path: name)
            #expect(id == item["id"], "\(name)")
        }
    }

    @Test func naturalOrder() throws {
        let lists = try #require(try json("natural-sort.json") as? [String: [String]])
        for (list, expected) in lists {
            for shift in 0..<expected.count {
                let input = Array((expected[shift...] + expected[..<shift]).reversed())
                let sorted = list == "pages" ? PageOrder.sorted(input) : input.naturallySorted()
                #expect(sorted == expected, "\(list)")
            }
        }
    }

    @Test func recordMerges() throws {
        let cases = try #require(try json("record-merge.json") as? [[String: Any]])
        for item in cases {
            let a = try decode(BookRecord.self, item["a"]!)
            let b = try decode(BookRecord.self, item["b"]!)
            let expected = try decode(BookRecord.self, item["merged"]!)
            let merged = a.merged(with: b)
            #expect(merged == expected, "\(item["name"]!)")
            if let removed = item["mergedIsRemoved"] as? Bool { #expect(merged.isRemoved == removed) }
        }
    }

    @Test func keyedMerges() throws {
        let cases = try #require(try json("keyed-merge.json") as? [String: [String: Any]])
        let tags = cases["tags"]!
        #expect(try decode(TagList.self, tags["a"]!).merged(with: decode(TagList.self, tags["b"]!))
                == decode(TagList.self, tags["merged"]!))
        let settings = cases["settings"]!
        #expect(try decode(SyncedSettings.self, settings["a"]!).merged(with: decode(SyncedSettings.self, settings["b"]!))
                == decode(SyncedSettings.self, settings["merged"]!))
    }
}
