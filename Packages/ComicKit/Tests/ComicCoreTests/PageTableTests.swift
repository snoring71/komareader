@testable import ComicCore
import Foundation
import Testing

/// The page table (#165): hidden, joined and lone pages in the layout, and the record group.
@Suite struct PageTableTests {
    private func pages(_ count: Int, hidden: Set<Int> = []) -> [DisplayPage] {
        (0..<count).filter { !hidden.contains($0) }.map { DisplayPage(page: $0) }
    }

    private func layout(_ pages: [DisplayPage], twoPage: Bool = true, joined: Set<Int> = [], alone: Set<Int> = []) -> [[Int]] {
        SpreadLayout.spreads(pages, twoPage: twoPage, isWide: { _ in false }, joined: joined, alone: alone).map { $0.map(\.page) }
    }

    @Test func aPageOnItsOwnShiftsThePairsAfterIt() {
        #expect(layout(pages(7)) == [[0], [1, 2], [3, 4], [5, 6]])
        #expect(layout(pages(7), alone: [3]) == [[0], [1, 2], [3], [4, 5], [6]])
        #expect(layout(pages(6), alone: [1]) == [[0], [1], [2, 3], [4, 5]])
    }

    @Test func hiddenPagesAreLeftOut() {
        #expect(layout(pages(6, hidden: [2])) == [[0], [1, 3], [4, 5]])
    }

    @Test func joinedPagesShareAScreenInAnyLayout() {
        #expect(layout(pages(5), twoPage: false, joined: [2]) == [[0], [1], [2, 3], [4]])
        #expect(layout(pages(6), joined: [2]) == [[0], [1], [2, 3], [4, 5]])
        #expect(layout(pages(3), joined: [0]) == [[0, 1], [2]])
    }

    @Test func sidesFollowTheTable() {
        let sides = SpreadLayout.pageSides(pageCount: 5, rightToLeft: false, isWide: { _ in false }, alone: [1])
        #expect(sides == [.right, .left, .left, .right, .left])
    }

    @Test func tableMergesAndRoundTrips() throws {
        var older = BookRecord(bookId: "b", file: .init(path: "b.cbz", size: 1, modified: nil))
        older.pageTable = .init(hidden: [3], updatedAt: Date(timeIntervalSince1970: 10))
        var newer = older
        newer.pageTable = .init(joined: [5, 5, 4], shift: true, updatedAt: Date(timeIntervalSince1970: 20))
        let merged = older.merged(with: newer)
        #expect(merged.pageTable?.joined == [4, 5])
        #expect(merged.pageTable?.shift == true)
        let data = try RecordCoding.encoder().encode(merged)
        #expect(try RecordCoding.decoder().decode(BookRecord.self, from: data) == merged)
        var table = BookRecord.PageTable()
        table.toggle(\.hidden, 2)
        #expect(table.hidden == [2])
        table.toggle(\.hidden, 2)
        #expect(table.isEmpty)
    }
}
