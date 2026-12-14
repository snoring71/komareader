import ComicCore
import Foundation

/// Google Books' public volumes API (no key, a shared daily quota). Single volumes in any
/// language, by title or ISBN (#173).
public struct GoogleBooksSource: VolumeLookupProvider {
    public let source = LookupSource.googleBooks
    let http: LookupHTTP

    public init(http: LookupHTTP = .shared) { self.http = http }
    static let endpoint = URL(string: "https://www.googleapis.com/books/v1/volumes")!

    public func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult] {
        let q: String
        if let isbn = LookupText.isbn(query.isbn) {
            q = "isbn:\(isbn)"
        } else {
            q = "intitle:" + query.text + (query.number.map { " \($0)" } ?? "") + (query.author.map { " inauthor:\($0)" } ?? "")
        }
        return try await fetch(q, style: style, count: 20)
    }

    public func volumes(of series: String, author: String?, style: NameStyle) async throws -> [LookupResult] {
        let q = "intitle:" + series + (author.map { " inauthor:\($0)" } ?? "")
        let all = try await fetch(q, style: style, count: 40)
        let wanted = LookupText.key(series)
        var byVolume: [String: LookupResult] = [:]
        for result in all {
            guard let number = result.number, let title = result.values.series,
                  LookupText.key(title).hasPrefix(wanted) else { continue }
            if byVolume[number] == nil || (byVolume[number]?.values.isbn == nil && result.values.isbn != nil) {
                byVolume[number] = result
            }
        }
        return byVolume.values.sorted { (Double($0.number ?? "") ?? 0) < (Double($1.number ?? "") ?? 0) }
    }

    func fetch(_ q: String, style: NameStyle, count: Int) async throws -> [LookupResult] {
        var components = URLComponents(url: Self.endpoint, resolvingAgainstBaseURL: false)!
        var items = [URLQueryItem(name: "q", value: q), URLQueryItem(name: "maxResults", value: String(count)),
                     URLQueryItem(name: "printType", value: "books")]
        if style == .japanese { items.append(URLQueryItem(name: "langRestrict", value: "ja")) }
        components.queryItems = items
        let json = try await http.json(components.url!, source: source.name)
        return json["items"].array.compactMap(Self.result)
    }

    static func result(_ item: LookupJSON) -> LookupResult? {
        guard let id = item["id"].string else { return nil }
        let info = item["volumeInfo"]
        guard let fullTitle = info["title"].string else { return nil }
        // "ARIA 7", "ARIA(7)", "ARIA 第7巻": the series and the number.
        var series = fullTitle
        var number: String?
        let ascii = LookupText.halfwidth(fullTitle)
        if let range = ascii.range(of: "[\\s(（第]*[0-9]+[)）巻]*\\s*$", options: .regularExpression) {
            number = LookupText.volumeNumber(String(ascii[range]))
            series = String(ascii[..<range.lowerBound]).trimmingCharacters(in: .whitespaces)
            if series.isEmpty { series = fullTitle }
        }
        var values = BookData()
        values.series = series
        values.number = number
        values.title = info["subtitle"].string
        let authors = info["authors"].strings
        values.writers = authors.isEmpty ? nil : authors
        values.publisher = info["publisher"].string
        if let date = LookupText.date(info["publishedDate"].string) {
            values.year = date.year
            values.month = date.month
            values.day = date.day
        }
        values.summary = LookupText.plain(info["description"].string)
        let identifiers = info["industryIdentifiers"].array
        let isbn13 = identifiers.first(where: { $0["type"].string == "ISBN_13" })
        let isbn10 = identifiers.first(where: { $0["type"].string == "ISBN_10" })
        values.isbn = (isbn13 ?? isbn10)?["identifier"].string
        values.language = info["language"].string
        let categories = info["categories"].strings
        values.genres = categories.isEmpty ? nil : categories
        values.web = info["infoLink"].string
        let cover = (info["imageLinks"]["thumbnail"].string ?? info["imageLinks"]["smallThumbnail"].string)?
            .replacingOccurrences(of: "http://", with: "https://")
        return LookupResult(
            source: .googleBooks, sourceId: id, url: values.web, scope: .volume,
            title: fullTitle, coverURL: cover.flatMap(URL.init(string:)), values: values
        )
    }
}
