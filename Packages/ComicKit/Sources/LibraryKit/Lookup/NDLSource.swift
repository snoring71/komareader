import ComicCore
import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

/// National Diet Library Search (国立国会図書館サーチ) OpenSearch API: every book published in
/// Japan, volume by volume, in Japanese, from the NDL's own catalogue (#173, #174). No key is
/// needed for personal, non-commercial use; a public release must register with the NDL.
public struct NDLSource: VolumeLookupProvider {
    public let source = LookupSource.ndl
    let http: LookupHTTP

    public init(http: LookupHTTP = .shared) { self.http = http }
    static let endpoint = URL(string: "https://ndlsearch.ndl.go.jp/api/opensearch")!

    public func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult] {
        var items: [URLQueryItem]
        if let isbn = LookupText.isbn(query.isbn) {
            items = [URLQueryItem(name: "isbn", value: isbn)]
        } else {
            // The catalogue has Japanese titles only: a romaji or English search finds nothing
            // and only spends the NDL's patience.
            guard LookupText.hasJapanese(query.text) else { throw LookupError.japaneseOnly }
            items = [URLQueryItem(name: "title", value: query.text)]
            if let author = query.author { items.append(URLQueryItem(name: "creator", value: author)) }
        }
        let records = try await fetch(items, count: 40)
        var results = records.compactMap(\.result)
        if let number = query.number {
            // The volume asked for first.
            results.sort { a, b in (a.number == number ? 0 : 1) < (b.number == number ? 0 : 1) }
        }
        return results
    }

    public func volumes(of series: String, author: String?, style: NameStyle) async throws -> [LookupResult] {
        var items = [URLQueryItem(name: "title", value: series)]
        if let author { items.append(URLQueryItem(name: "creator", value: author)) }
        let records = try await fetch(items, count: 100)
        return Self.bestEdition(records, series: series)
    }

    func fetch(_ items: [URLQueryItem], count: Int) async throws -> [NDLRecord] {
        var components = URLComponents(url: Self.endpoint, resolvingAgainstBaseURL: false)!
        // The NDL's own catalogue only, so each book is listed once.
        components.queryItems = items + [URLQueryItem(name: "dpid", value: "iss-ndl-opac"), URLQueryItem(name: "cnt", value: String(count))]
        let data = try await http.data(for: URLRequest(url: components.url!), source: source.name)
        return NDLRecord.parse(data)
    }

    /// One result per volume, from the edition (publisher and label) that has the most of the
    /// series' volumes; in it, the earliest printing of each volume.
    static func bestEdition(_ records: [NDLRecord], series: String) -> [LookupResult] {
        let wanted = LookupText.key(series)
        let matching = records.filter { record in
            guard record.volume != nil, let title = record.title else { return false }
            let key = LookupText.key(title)
            return key == wanted || key.hasPrefix(wanted) && key.count <= wanted.count + 4
        }
        let editions = Dictionary(grouping: matching) { "\($0.publisher ?? "")|\($0.seriesTitle ?? "")" }
        guard let best = editions.values.max(by: { a, b in
            Set(a.compactMap(\.volume)).count < Set(b.compactMap(\.volume)).count
        }) else { return [] }
        var byVolume: [String: NDLRecord] = [:]
        for record in best {
            guard let volume = record.volume else { continue }
            if let existing = byVolume[volume], (existing.issued ?? "9999") <= (record.issued ?? "9999") { continue }
            byVolume[volume] = record
        }
        return byVolume.values.compactMap(\.result).sorted { a, b in
            (Double(a.number ?? "") ?? 0) < (Double(b.number ?? "") ?? 0)
        }
    }
}

/// One `<item>` of an NDL OpenSearch answer.
struct NDLRecord: Equatable {
    var link: String?
    var title: String?
    var volume: String?
    var volumeTitle: String?
    var creators: [String] = []
    var publisher: String?
    var issued: String?
    var isbn: String?
    var seriesTitle: String?

    var result: LookupResult? {
        guard let title else { return nil }
        var values = BookData()
        values.series = title
        values.number = volume
        values.title = volumeTitle
        for credit in creators {
            guard let name = LookupText.personName(credit) else { continue }
            let path = LookupText.role(of: credit).keyPath
            if !(values[keyPath: path] ?? []).contains(name) { values[keyPath: path] = (values[keyPath: path] ?? []) + [name] }
        }
        values.publisher = publisher
        if let date = LookupText.date(issued) {
            values.year = date.year
            values.month = date.month
            values.day = date.day
        }
        values.isbn = isbn
        values.web = link
        values.language = "ja"
        let shown = volume.map { "\(title) \($0)" } ?? title
        return LookupResult(
            source: .ndl, sourceId: link.map { ($0 as NSString).lastPathComponent } ?? (isbn ?? shown),
            url: link, scope: .volume, title: shown, otherTitles: [volumeTitle].compactMap { $0 },
            coverURL: isbn.flatMap { URL(string: "https://ndlsearch.ndl.go.jp/thumbnail/\($0).jpg") },
            values: values
        )
    }

    static func parse(_ data: Data) -> [NDLRecord] {
        let reader = Reader()
        let parser = XMLParser(data: data)
        parser.delegate = reader
        parser.parse()
        return reader.records
    }

    private final class Reader: NSObject, XMLParserDelegate {
        var records: [NDLRecord] = []
        private var current: NDLRecord?
        private var text = ""
        private var isISBN = false

        func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?, qualifiedName: String?, attributes: [String: String] = [:]) {
            if name == "item" { current = NDLRecord() }
            text = ""
            if name == "dc:identifier" {
                isISBN = (attributes["xsi:type"] ?? "").uppercased().contains("ISBN")
            }
        }

        func parser(_ parser: XMLParser, foundCharacters string: String) { text += string }

        func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
            let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
            text = ""
            guard var record = current else { return }
            if name == "item" {
                records.append(record)
                current = nil
                return
            }
            guard !value.isEmpty else { return }
            switch name {
            case "link": record.link = record.link ?? value
            case "dc:title": record.title = record.title ?? value
            case "dcndl:volume": record.volume = record.volume ?? LookupText.volumeNumber(value)
            case "dcndl:volumeTitle": record.volumeTitle = record.volumeTitle ?? value
            case "dc:creator": record.creators.append(value)
            case "dc:publisher": record.publisher = record.publisher ?? value
            case "dcterms:issued": record.issued = record.issued ?? value
            case "dcndl:seriesTitle": record.seriesTitle = record.seriesTitle ?? value
            case "dc:identifier" where isISBN: record.isbn = record.isbn ?? LookupText.isbn(value)
            default: break
            }
            current = record
        }
    }
}
