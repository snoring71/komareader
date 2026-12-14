import Foundation

/// A page as the reader shows it: a whole image, or one half of an image that holds two pages.
public struct DisplayPage: Hashable, Sendable, CustomStringConvertible {
    public enum Part: String, Hashable, Sendable { case whole, left, right }

    /// The image's index in the book.
    public let page: Int
    public let part: Part

    public init(page: Int, part: Part = .whole) {
        self.page = page
        self.part = part
    }

    public var isHalf: Bool { part != .whole }

    public var description: String {
        switch part {
        case .whole: return "\(page)"
        case .left: return "\(page)L"
        case .right: return "\(page)R"
        }
    }
}

/// Where an image sits in a printed two-page spread: a left page, a right page, or both
/// (an image that holds a whole spread).
public enum PageSide: String, Sendable { case left, right, both }

/// Decides which pages share the screen in two-page mode.
public enum SpreadLayout {
    /// Groups page indices into screens, in reading order.
    /// In two-page mode the cover stands alone, wide pages (already spreads) stand alone,
    /// and other pages pair up.
    public static func spreads(pageCount: Int, twoPage: Bool, isWide: (Int) -> Bool) -> [[Int]] {
        let pages = (0..<max(0, pageCount)).map { DisplayPage(page: $0) }
        return spreads(pages, twoPage: twoPage, isWide: isWide).map { $0.map(\.page) }
    }

    /// The pages in reading order. An image for which `split` is true becomes two pages: its
    /// left half first in left-to-right books, its right half first in right-to-left ones.
    public static func displayPages(pageCount: Int, rightToLeft: Bool, split: (Int) -> Bool) -> [DisplayPage] {
        var result: [DisplayPage] = []
        result.reserveCapacity(pageCount)
        for page in 0..<max(0, pageCount) {
            if split(page) {
                result.append(DisplayPage(page: page, part: rightToLeft ? .right : .left))
                result.append(DisplayPage(page: page, part: rightToLeft ? .left : .right))
            } else {
                result.append(DisplayPage(page: page))
            }
        }
        return result
    }

    /// Groups display pages into screens, in reading order. In two-page mode the first page
    /// stands alone, the two halves of a split image share a screen (so the spread reads as
    /// it was drawn), unsplit wide images stand alone, and other pages pair up.
    ///
    /// The page table (#165) adds to that: an image in `joined` shares a screen with the next
    /// page in any layout (two pages that make one drawing), and an image in `alone` stands on
    /// its own in two-page mode, so the pairs after it move on by one.
    public static func spreads(_ pages: [DisplayPage], twoPage: Bool, isWide: (Int) -> Bool,
                               joined: Set<Int> = [], alone: Set<Int> = []) -> [[DisplayPage]] {
        guard !pages.isEmpty else { return [] }
        func joinsNext(_ i: Int) -> Bool {
            i + 1 < pages.count && !pages[i].isHalf && !pages[i + 1].isHalf && joined.contains(pages[i].page)
        }
        guard twoPage else {
            var result: [[DisplayPage]] = []
            var index = 0
            while index < pages.count {
                if joinsNext(index) {
                    result.append([pages[index], pages[index + 1]])
                    index += 2
                } else {
                    result.append([pages[index]])
                    index += 1
                }
            }
            return result
        }
        func halvesStart(at i: Int) -> Bool {
            i + 1 < pages.count && pages[i].isHalf && pages[i + 1].isHalf && pages[i].page == pages[i + 1].page
        }
        func pairable(_ i: Int) -> Bool {
            i < pages.count && !pages[i].isHalf && !isWide(pages[i].page) && !alone.contains(pages[i].page)
        }
        var result: [[DisplayPage]] = []
        var index = 0
        if joinsNext(0) {
            result.append([pages[0], pages[1]])
            index = 2
        } else if halvesStart(at: 0) {
            result.append([pages[0], pages[1]])
            index = 2
        } else {
            result.append([pages[0]])
            index = 1
        }
        while index < pages.count {
            if joinsNext(index) {
                result.append([pages[index], pages[index + 1]])
                index += 2
            } else if halvesStart(at: index) {
                result.append([pages[index], pages[index + 1]])
                index += 2
            } else if pairable(index) && pairable(index + 1) && !joinsNext(index + 1) {
                // (A page joined with the one after it goes with that one, not this one.)
                result.append([pages[index], pages[index + 1]])
                index += 2
            } else {
                result.append([pages[index]])
                index += 1
            }
        }
        return result
    }

    /// The side each image sits on, as the two-page layout shows it: pairs put the first
    /// page in reading order on the left (on the right in right-to-left books), the cover
    /// sits on the right (left), wide images hold both sides, and any other page left on its
    /// own sits where the first page of a pair would.
    /// With a page table (#165), hidden images are left out of the pairs (they keep the first
    /// side), and joined and lone pages pair as the reader shows them.
    public static func pageSides(pageCount: Int, rightToLeft: Bool, isWide: (Int) -> Bool,
                                 hidden: Set<Int> = [], joined: Set<Int> = [], alone: Set<Int> = []) -> [PageSide] {
        let first: PageSide = rightToLeft ? .right : .left
        let second: PageSide = rightToLeft ? .left : .right
        var sides = [PageSide](repeating: first, count: max(0, pageCount))
        let shown = (0..<max(0, pageCount)).filter { !hidden.contains($0) }.map { DisplayPage(page: $0) }
        let pairs = spreads(shown, twoPage: true, isWide: isWide, joined: joined, alone: alone).map { $0.map(\.page) }
        for (index, spread) in pairs.enumerated() {
            if spread.count == 2 {
                sides[spread[0]] = first
                sides[spread[1]] = second
            } else if let page = spread.first {
                sides[page] = isWide(page) ? .both : (index == 0 ? second : first)
            }
        }
        return sides
    }

    /// The screen that shows `page`.
    public static func spreadIndex(containing page: Int, in spreads: [[Int]]) -> Int {
        spreads.firstIndex { $0.contains(page) } ?? max(0, min(page, spreads.count - 1))
    }

    /// The first screen that shows any part of image `page`.
    public static func spreadIndex(containing page: Int, in spreads: [[DisplayPage]]) -> Int {
        if let found = spreads.firstIndex(where: { $0.contains { $0.page == page } }) { return found }
        // Past the end, or not laid out yet: the nearest screen before it.
        let before = spreads.lastIndex { ($0.first?.page ?? 0) < page }
        return max(0, min(before ?? 0, spreads.count - 1))
    }
}
