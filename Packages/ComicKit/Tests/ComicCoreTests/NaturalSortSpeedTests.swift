@testable import ComicCore
import Foundation
import Testing

/// The ASCII fast path of `NaturalSortKey` must give exactly the keys the general path gives,
/// since page order (and so synced page numbers) depends on them. Also prints how long making
/// keys for a big library takes, for comparison in CI logs.
@Suite struct NaturalSortSpeedTests {
    /// A fixed pseudo-random sequence, so a failure can be reproduced.
    struct Generator: RandomNumberGenerator {
        var state: UInt64
        mutating func next() -> UInt64 {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return state
        }
    }

    @Test func asciiFastPathMatchesGeneralPath() {
        var samples = ["", "0", "00", "000", "007", "a0", "a00b", "0a", "Page 10.JPG", "_01.jpg", "-cover.jpg",
                       "file99999999999999999999998", "ABC def/GHI", "~!@#$%^&*()_+`-=[]{}|;':\",./<>?",
                       "\t\n\r", "\u{7F}", "Vol.001 (2020) [Scan]", "One Piece v012 c1050.cbz"]
        var random = Generator(state: 42)
        for _ in 0..<5_000 {
            let length = Int.random(in: 0...24, using: &random)
            samples.append(String((0..<length).map { _ in Character(Unicode.Scalar(UInt8.random(in: 0...127, using: &random))) }))
        }
        for sample in samples {
            let fast = NaturalSortKey.asciiParts(sample)
            #expect(fast != nil, "\(sample.debugDescription) is ASCII")
            #expect(fast == NaturalSortKey.parts(sample), "\(sample.debugDescription)")
        }
        // Anything else goes the general way.
        for sample in ["café", "ARIA 第07巻", "ｱﾘｱ", "Ａ", "ß"] {
            #expect(NaturalSortKey.asciiParts(sample) == nil)
        }
    }

    @Test func cachedKeysSortTheSame() {
        let names = Self.titles(count: 2_000)
        let keys = NaturalSortKeys()
        #expect(names.naturallySorted(by: { $0 }, keys: keys) == names.naturallySorted())
        #expect(names.naturallySorted(by: { $0 }, keys: keys) == names.naturallySorted())
    }

    /// Titles like a big manga library's: about half Japanese.
    static func titles(count: Int) -> [String] {
        let japanese = ["ARIA", "進撃の巨人", "よつばと！", "ワンパンマン", "ちはやふる", "鋼の錬金術師", "ヒストリエ", "宝石の国"]
        let english = ["One Piece", "Saga", "The Walking Dead", "Berserk Deluxe Edition", "Monster", "Blame!"]
        return (0..<count).map { i in
            i % 2 == 0 ? "\(japanese[i % japanese.count]) 第\(String(format: "%02d", i / 16 + 1))巻"
                : "\(english[i % english.count]) v\(String(format: "%03d", i / 12 + 1))"
        }
    }

    @Test func timeKeysForABigLibrary() {
        let titles = Self.titles(count: 4_600)
        let paths = titles.map { "Manga/\($0)/\($0).cbz" }
        let clock = ContinuousClock()
        let general = clock.measure { for text in titles + paths { _ = NaturalSortKey.parts(text) } }
        let current = clock.measure { for text in titles + paths { _ = NaturalSortKey(text) } }
        let keys = NaturalSortKeys()
        for text in titles { _ = keys(text) }
        let cached = clock.measure { for text in titles { _ = keys(text) } }
        print("PERF natural keys, 4,600 titles + paths: general path \(general), with ASCII fast path \(current); 4,600 cached titles \(cached)")
    }
}
