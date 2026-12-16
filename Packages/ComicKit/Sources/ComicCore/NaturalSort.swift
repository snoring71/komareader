import Foundation

/// The order used for pages inside a book and for titles in the library.
///
/// It matches what Windows Explorer, Finder and other comic readers do:
///
/// - Runs of digits compare as numbers, so "Page 2" comes before "Page 10".
/// - Punctuation and spaces come before digits, and digits before letters, so "_01.jpg"
///   comes before "01.jpg", which comes before "a.jpg".
/// - Case, full-width forms and accents are ignored, and katakana sorts with hiragana
///   ("ア" next to "あ"), so Japanese titles run in kana order.
///
/// The rules do not depend on the device's language, so every device (and the Windows app)
/// puts the pages of a book in the same order and a synced page number means the same page.
public struct NaturalSortKey: Comparable, Sendable {
    enum Part: Equatable, Sendable {
        case symbol(UInt32)
        /// Digits without leading zeros.
        case number(String)
        case letter(UInt32)

        var rank: Int {
            switch self {
            case .symbol: return 0
            case .number: return 1
            case .letter: return 2
            }
        }

        static func < (a: Part, b: Part) -> Bool {
            switch (a, b) {
            case let (.symbol(x), .symbol(y)), let (.letter(x), .letter(y)):
                return x < y
            case let (.number(x), .number(y)):
                return x.utf8.count != y.utf8.count ? x.utf8.count < y.utf8.count : x < y
            default:
                return a.rank < b.rank
            }
        }
    }

    private let parts: [Part]
    private let original: String

    public init(_ string: String) {
        original = string
        if let parts = Self.asciiParts(string) {
            self.parts = parts
            return
        }
        self.parts = Self.parts(string)
    }

    /// The parts of a plain ASCII string, worked out without Foundation's `folding`, which is
    /// most of the cost of a key: file names and most titles are ASCII, and sorting a big
    /// library makes thousands of keys. Gives exactly what `parts(_:)` gives for the same
    /// string (folding ASCII only lowers the case of A to Z); nil for any other string.
    static func asciiParts(_ string: String) -> [Part]? {
        var parts: [Part] = []
        parts.reserveCapacity(string.utf8.count)
        var digitStart = -1
        var allASCII = true
        let read: Void? = string.utf8.withContiguousStorageIfAvailable { bytes in
            func flush(_ end: Int) {
                guard digitStart >= 0 else { return }
                var start = digitStart
                while start < end - 1, bytes[start] == 0x30 { start += 1 }
                // A run of zeros is "0", as in `parts(_:)`.
                parts.append(.number(String(decoding: bytes[start..<end], as: UTF8.self)))
                digitStart = -1
            }
            for i in bytes.indices {
                let byte = bytes[i]
                guard byte < 0x80 else { allASCII = false; return }
                if byte >= 0x30, byte <= 0x39 {
                    if digitStart < 0 { digitStart = i }
                    continue
                }
                flush(i)
                switch byte {
                case 0x41...0x5A: parts.append(.letter(UInt32(byte) + 0x20))
                case 0x61...0x7A: parts.append(.letter(UInt32(byte)))
                default: parts.append(.symbol(UInt32(byte)))
                }
            }
            flush(bytes.count)
        }
        guard read != nil, allASCII else { return nil }
        return parts
    }

    /// The parts of any string: folded for case, width and accents, then split into runs.
    static func parts(_ string: String) -> [Part] {
        let folded = string.folding(options: [.caseInsensitive, .widthInsensitive, .diacriticInsensitive], locale: nil)
        var parts: [Part] = []
        var digits = ""
        func flush() {
            guard !digits.isEmpty else { return }
            let trimmed = String(digits.drop { $0 == "0" })
            parts.append(.number(trimmed.isEmpty ? "0" : trimmed))
            digits = ""
        }
        for scalar in folded.unicodeScalars {
            if scalar.value >= 0x30, scalar.value <= 0x39 {
                digits.unicodeScalars.append(scalar)
                continue
            }
            flush()
            if scalar.properties.isAlphabetic || scalar.properties.numericType != nil {
                // Katakana to hiragana, the same way upper case is folded to lower case.
                let isKatakana = scalar.value >= 0x30A1 && scalar.value <= 0x30F6
                parts.append(.letter(isKatakana ? scalar.value - 0x60 : scalar.value))
            } else {
                parts.append(.symbol(scalar.value))
            }
        }
        flush()
        return parts
    }

    public static func < (a: NaturalSortKey, b: NaturalSortKey) -> Bool {
        for (x, y) in zip(a.parts, b.parts) where x != y {
            return x < y
        }
        if a.parts.count != b.parts.count { return a.parts.count < b.parts.count }
        // The same apart from case, width or leading zeros: fall back to the exact text,
        // so the order never depends on the order the names arrived in.
        return a.original.unicodeScalars.lexicographicallyPrecedes(b.original.unicodeScalars)
    }

    public static func == (a: NaturalSortKey, b: NaturalSortKey) -> Bool {
        a.original == b.original
    }
}

public extension String {
    /// See `NaturalSortKey`. To sort many strings, use `naturallySorted()` or keep the keys.
    func naturalLess(than other: String) -> Bool {
        NaturalSortKey(self) < NaturalSortKey(other)
    }
}

public extension Sequence where Element == String {
    func naturallySorted() -> [String] { naturallySorted(by: { $0 }) }
}

/// Sort keys kept by their text, for names that are sorted again and again: the library's
/// titles, series and folders are sorted whenever the library changes, and most of them are
/// the same as last time. Safe to use from any thread.
public final class NaturalSortKeys: @unchecked Sendable {
    private var keys: [String: NaturalSortKey] = [:]
    private let lock = NSLock()

    public init() {}

    /// The key for `string`, made the first time it is asked for.
    public func callAsFunction(_ string: String) -> NaturalSortKey {
        if let key = lock.withLock({ keys[string] }) { return key }
        let key = NaturalSortKey(string)
        lock.withLock { keys[string] = key }
        return key
    }

    /// Forgets every key (another library opened).
    public func removeAll() {
        lock.withLock { keys.removeAll() }
    }
}

public extension Sequence {
    /// Sorts by a name in natural order, working out each element's sort key only once.
    func naturallySorted(by name: (Element) -> String) -> [Element] {
        map { (NaturalSortKey(name($0)), $0) }
            .sorted { $0.0 < $1.0 }
            .map(\.1)
    }

    /// The same, with keys from (and kept in) `keys`.
    func naturallySorted(by name: (Element) -> String, keys: NaturalSortKeys) -> [Element] {
        map { (keys(name($0)), $0) }
            .sorted { $0.0 < $1.0 }
            .map(\.1)
    }
}

public enum PageOrder {
    /// Entry paths of an archive in reading order: folder by folder, each in natural order.
    /// Paths are compared one folder name at a time, so "a/2.jpg" comes before "a b/1.jpg".
    public static func sorted(_ paths: [String]) -> [String] {
        paths.map { path in (path.split(separator: "/").map { NaturalSortKey(String($0)) }, path) }
            .sorted { a, b in
                for (x, y) in zip(a.0, b.0) where x != y { return x < y }
                if a.0.count != b.0.count { return a.0.count < b.0.count }
                return a.1 < b.1
            }
            .map(\.1)
    }
}
