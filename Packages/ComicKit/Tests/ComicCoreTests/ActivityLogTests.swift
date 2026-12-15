@testable import ComicCore
import Foundation
import Testing

@Suite struct ActivityLogTests {
    /// Lines reach the file with the time and memory use, and a full log keeps its newer half.
    @Test func writesAndTrims() throws {
        let file = FileManager.default.temporaryDirectory
            .appendingPathComponent("activity-\(UUID().uuidString)", isDirectory: true)
            .appendingPathComponent("activity.log")
        ActivityLog.start(file: file, limit: 4_000)
        defer { ActivityLogWriter.shared = nil; ActivityLog.crashDescriptor = -1 }
        #expect(ActivityLog.crashDescriptor >= 0)
        #expect(ActivityLog.memoryFootprint() > 0)
        for n in 0..<200 { ActivityLog.note("line \(n)") }
        ActivityLog.flush()
        let text = try String(contentsOf: file, encoding: .utf8)
        let lines = text.split(separator: "\n")
        #expect(text.utf8.count <= 4_000)
        #expect(lines.last?.hasSuffix(" line 199") == true)
        #expect(lines.first.map { !$0.hasSuffix(" line 0") } == true)
        #expect(lines.last?.contains("MB ") == true)
    }
}
