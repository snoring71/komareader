@testable import ComicCore
import Foundation
import Testing

/// Kept sort keys (`NaturalSortKeys`) sort the same as fresh ones. Also prints how long making
/// keys for a big library takes, for comparison in CI logs.
@Suite struct NaturalSortSpeedTests {
    @Test func keptKeysSortTheSame() {
        let names = Self.titles(count: 2_000).shuffled()
        let keys = NaturalSortKeys()
        #expect(names.naturallySorted(by: { $0 }, keys: keys) == names.naturallySorted())
        #expect(names.naturallySorted(by: { $0 }, keys: keys) == names.naturallySorted())
    }

    /// Titles like a big manga library's: about half Japanese.
    static func titles(count: Int) -> [String] {
        let japanese = ["ARIA", "進撃の巨人", "よつばと！", "ワンパンマン", "ちはやふる", "鋼の錬金術師", "ヒストリエ", "宝石の国"]
        let english = ["One Piece", "Saga", "The Walking Dead", "Berserk Deluxe Edition", "Monster", "Blame!"]
        return (0..<count).map { i in
            i % 2 == 0 ? "\(japanese[i / 2 % japanese.count]) 第\(String(format: "%02d", i / 16 + 1))巻"
                : "\(english[i % english.count]) v\(String(format: "%03d", i / 12 + 1))"
        }
    }

    @Test func timeKeysForABigLibrary() {
        let titles = Self.titles(count: 4_600)
        let clock = ContinuousClock()
        let fresh = clock.measure { for text in titles { _ = NaturalSortKey(text) } }
        let keys = NaturalSortKeys()
        for text in titles { _ = keys(text) }
        let kept = clock.measure { for text in titles { _ = keys(text) } }
        print("PERF natural keys for 4,600 titles: made \(fresh), kept \(kept)")
    }
}
