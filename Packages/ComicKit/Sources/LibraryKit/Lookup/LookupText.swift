import ComicCore
import Foundation

/// Text clean-up shared by the lookup sources (#173).
public enum LookupText {
    /// True when the text has kana or kanji in it.
    public static func hasJapanese(_ text: String) -> Bool {
        text.unicodeScalars.contains { scalar in
            switch scalar.value {
            case 0x3040...0x30FF, 0x31F0...0x31FF, 0x3400...0x4DBF, 0x4E00...0x9FFF, 0xF900...0xFAFF, 0xFF66...0xFF9F: return true
            default: return false
            }
        }
    }

    /// True when the text is in Latin letters (and digits and punctuation) only.
    public static func isLatin(_ text: String) -> Bool {
        !text.unicodeScalars.contains { scalar in
            scalar.properties.isAlphabetic && !(scalar.value < 0x250 || (0x1E00...0x1EFF).contains(scalar.value))
        }
    }

    /// Text without HTML tags, BBCode and runs of blank lines; `<br>` becomes a line break.
    public static func plain(_ text: String?) -> String? {
        guard var text, !text.isEmpty else { return nil }
        text = text.replacingOccurrences(of: "<br\\s*/?>", with: "\n", options: [.regularExpression, .caseInsensitive])
        text = text.replacingOccurrences(of: "</p>", with: "\n\n", options: .caseInsensitive)
        text = text.replacingOccurrences(of: "<[^>]+>", with: "", options: .regularExpression)
        text = text.replacingOccurrences(of: "\\[/?[a-zA-Z]+(=[^\\]]*)?\\]", with: "", options: .regularExpression)
        // Markdown spoilers and emphasis AniList uses.
        text = text.replacingOccurrences(of: "~!|!~|__", with: "", options: .regularExpression)
        let entities = ["&amp;": "&", "&lt;": "<", "&gt;": ">", "&quot;": "\"", "&#039;": "'", "&#39;": "'", "&apos;": "'", "&nbsp;": " ", "&mdash;": "—", "&ndash;": "–", "&hellip;": "…"]
        for (entity, value) in entities { text = text.replacingOccurrences(of: entity, with: value) }
        text = text.replacingOccurrences(of: "\r", with: "")
        text = text.replacingOccurrences(of: "\n[ \t]+", with: "\n", options: .regularExpression)
        text = text.replacingOccurrences(of: "\n{3,}", with: "\n\n", options: .regularExpression)
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }

    /// The first volume number in a text such as "7", "第7巻", "７", "Vol. 07" or "上":
    /// as written without leading zeros.
    public static func volumeNumber(_ text: String?) -> String? {
        guard let text else { return nil }
        let ascii = halfwidth(text)
        switch ascii.trimmingCharacters(in: .whitespaces) {
        case "上": return "1"
        case "中": return "2"
        case "下": return "2"
        default: break
        }
        guard let range = ascii.range(of: "[0-9]+(\\.[0-9]+)?", options: .regularExpression) else {
            return kanjiNumber(ascii).map(String.init)
        }
        return BookData.trimNumber(String(ascii[range]))
    }

    /// 一 to 九十九, as found in 第三巻.
    static func kanjiNumber(_ text: String) -> Int? {
        let digits: [Character: Int] = ["一": 1, "二": 2, "三": 3, "四": 4, "五": 5, "六": 6, "七": 7, "八": 8, "九": 9]
        guard let start = text.firstIndex(where: { digits[$0] != nil || $0 == "十" }) else { return nil }
        var total = 0, current = 0, found = false
        for character in text[start...] {
            if let digit = digits[character] {
                current = digit
                found = true
            } else if character == "十" {
                total += max(current, 1) * 10
                current = 0
                found = true
            } else {
                break
            }
        }
        return found ? total + current : nil
    }

    /// Full-width digits, letters and punctuation (and the ideographic space) as ASCII. Kana
    /// stay as they are.
    public static func halfwidth(_ text: String) -> String {
        var scalars = String.UnicodeScalarView()
        for scalar in text.unicodeScalars {
            switch scalar.value {
            case 0xFF01...0xFF5E: scalars.append(Unicode.Scalar(scalar.value - 0xFEE0)!)
            case 0x3000: scalars.append(" ")
            default: scalars.append(scalar)
            }
        }
        return String(scalars)
    }

    /// A person's name as a library catalogue writes it, made plain: "天野, こずえ, 1974-" is
    /// "天野こずえ"; "Amano, Kozue" is "Kozue Amano"; role marks such as "著" and "作画" go.
    public static func personName(_ raw: String) -> String? {
        var name = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        // Dates of birth and death.
        name = name.replacingOccurrences(of: ",?\\s*[0-9]{3,4}\\s*-\\s*([0-9]{3,4})?\\s*$", with: "", options: .regularExpression)
        // A role at the end: 著, 作, 画, 原作, 作画, 漫画, 絵, 文, 編, 訳, 監修, 原案, キャラクター原案, ほか.
        let roles = "原作|原案|作画|漫画|まんが|マンガ|キャラクター原案|キャラクターデザイン|構成|脚本|監修|著|作|画|絵|文|編|訳|ほか|他"
        name = name.replacingOccurrences(of: "(\\s*\\[(\(roles))\\]|\\s+(\(roles)))+\\s*$", with: "", options: .regularExpression)
        name = name.trimmingCharacters(in: CharacterSet.whitespaces.union(CharacterSet(charactersIn: ",、")))
        let parts = name.components(separatedBy: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        if parts.count == 2 {
            name = hasJapanese(name) ? parts[0] + parts[1] : parts[1] + " " + parts[0]
        }
        return name.isEmpty ? nil : name
    }

    /// The role a catalogue's credit gives: writer for 原作/著/作, penciller for 画/作画/漫画.
    public static func role(of raw: String) -> BookData.Role {
        let text = raw.trimmingCharacters(in: .whitespaces)
        if text.hasSuffix("原作") || text.hasSuffix("原案") || text.hasSuffix("脚本") || text.hasSuffix("構成") { return .writer }
        if text.hasSuffix("作画") || text.hasSuffix("漫画") || text.hasSuffix("まんが") || text.hasSuffix("マンガ") || text.hasSuffix("画") || text.hasSuffix("絵") { return .penciller }
        if text.hasSuffix("訳") { return .translator }
        if text.hasSuffix("編") || text.hasSuffix("監修") { return .editor }
        return .writer
    }

    /// "2008-03-10", "2008.3", "2008" as year, month and day.
    public static func date(_ text: String?) -> (year: Int, month: Int?, day: Int?)? {
        guard let text = text.map(halfwidth) else { return nil }
        let numbers = text.split(whereSeparator: { !$0.isNumber }).compactMap { Int($0) }
        guard let year = numbers.first, (1000...2999).contains(year) else { return nil }
        let month = numbers.count > 1 && (1...12).contains(numbers[1]) ? numbers[1] : nil
        let day = month != nil && numbers.count > 2 && (1...31).contains(numbers[2]) ? numbers[2] : nil
        return (year, month, day)
    }

    /// An ISBN-10 or ISBN-13 with only its digits (and a final X), or nil.
    public static func isbn(_ text: String?) -> String? {
        guard let text else { return nil }
        let cleaned = halfwidth(text).uppercased().filter { $0.isNumber || $0 == "X" }
        return cleaned.count == 10 || cleaned.count == 13 ? cleaned : nil
    }

    /// For comparing titles: lower case, half-width, no spaces or punctuation.
    public static func key(_ text: String) -> String {
        let folded = halfwidth(text).folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: nil)
        return String(folded.unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) }.map(Character.init))
    }

    /// How close a found title is to the one searched for, 0 to 1.
    public static func similarity(_ a: String, _ b: String) -> Double {
        let x = key(a), y = key(b)
        guard !x.isEmpty, !y.isEmpty else { return 0 }
        if x == y { return 1 }
        if x.hasPrefix(y) || y.hasPrefix(x) { return 0.8 }
        if x.contains(y) || y.contains(x) { return 0.6 }
        // Shared characters, for titles that differ in a word or two.
        let common = Set(x).intersection(Set(y)).count
        return Double(common) / Double(max(Set(x).count, Set(y).count)) * 0.5
    }
}
