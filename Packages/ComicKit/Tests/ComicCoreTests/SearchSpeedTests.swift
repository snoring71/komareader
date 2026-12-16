@testable import ComicCore
import Foundation
import Testing

/// Prints how long one library search takes (the grid filters every book on each pause in
/// typing), for comparison in CI logs.
@Suite struct SearchSpeedTests {
    @Test func timeSearchingABigLibrary() {
        let titles = NaturalSortSpeedTests.titles(count: 4_600)
        // Title, folder and series for each book, as the grid's search reads them.
        let keys = titles.flatMap { [SearchKey($0), SearchKey("Manga/\($0)"), SearchKey(String($0.prefix(6)))] }
        let clock = ContinuousClock()
        for text in ["saga", "巨人", "zzz"] {
            let query = SearchQuery(text)
            var found = 0
            let time = clock.measure { found = keys.filter { query.matches($0) }.count }
            let folded = query.folded
            var bytes = 0
            let utf8 = clock.measure {
                bytes = keys.filter { key in
                    key.folded.utf8.withContiguousStorageIfAvailable { haystack in
                        folded.utf8.withContiguousStorageIfAvailable { needle in
                            Self.contains(haystack, needle)
                        } ?? false
                    } ?? false
                }.count
            }
            print("PERF search \(text.debugDescription) over \(keys.count) keys: \(time) (\(found) found); folded UTF-8 only \(utf8) (\(bytes))")
        }
    }

    static func contains(_ haystack: UnsafeBufferPointer<UInt8>, _ needle: UnsafeBufferPointer<UInt8>) -> Bool {
        guard !needle.isEmpty else { return true }
        guard haystack.count >= needle.count else { return false }
        let first = needle[0]
        for start in 0...(haystack.count - needle.count) where haystack[start] == first {
            var i = 1
            while i < needle.count, haystack[start + i] == needle[i] { i += 1 }
            if i == needle.count { return true }
        }
        return false
    }
}
