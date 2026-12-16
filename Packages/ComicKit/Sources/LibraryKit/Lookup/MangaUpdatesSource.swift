import ComicCore
import Foundation

/// MangaUpdates' public API (no key for reading). Series only, with authors, the original
/// publisher, genres and the series' other titles (#173).
public struct MangaUpdatesSource: LookupProvider {
    public let source = LookupSource.mangaUpdates
    let http: LookupHTTP

    public init(http: LookupHTTP = .shared) { self.http = http }
    static let base = URL(string: "https://api.mangaupdates.com/v1/")!

    public func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult] {
        let json = try await http.json(post: Self.base.appendingPathComponent("series/search"),
                                       body: ["search": query.text, "perpage": 12], source: source.name)
        return json["results"].array.compactMap { hit in
            Self.result(hit["record"], style: style, hitTitle: hit["hit_title"].string)
        }
    }

    public func details(_ result: LookupResult, style: NameStyle) async throws -> LookupResult {
        let json = try await http.json(Self.base.appendingPathComponent("series/\(result.sourceId)"), source: source.name)
        return Self.result(json, style: style, hitTitle: nil) ?? result
    }

    static func result(_ record: LookupJSON, style: NameStyle, hitTitle: String?) -> LookupResult? {
        guard let id = record["series_id"].string, let main = record["title"].string else { return nil }
        let associated = record["associated"].array.compactMap { $0["title"].string }
        let japanese = associated.first(where: LookupText.hasJapanese)
        let name: String
        switch style {
        case .japanese: name = japanese ?? main
        case .romaji, .english: name = main
        }
        let others = ([main] + associated + [hitTitle].compactMap { $0 })
            .filter { $0 != name }
            .reduce(into: [String]()) { list, title in if !list.contains(title) { list.append(title) } }

        var values = BookData()
        values.series = name
        for author in record["authors"].array {
            guard let person = author["name"].string else { continue }
            switch (author["type"].string ?? "").lowercased() {
            case "artist": values.pencillers = (values.pencillers ?? []) + [person]
            default: values.writers = (values.writers ?? []) + [person]
            }
        }
        values.summary = LookupText.plain(record["description"].string)
        let publishers = record["publishers"].array
        let original = publishers.first { ($0["type"].string ?? "").lowercased() == "original" }
        let english = publishers.first { ($0["type"].string ?? "").lowercased() == "english" }
        values.publisher = ((style == .english ? english ?? original : original ?? english) ?? publishers.first)?["publisher_name"].string
        let genres = record["genres"].array.compactMap { $0["genre"].string }
        values.genres = genres.isEmpty ? nil : genres
        // "14 Volumes (Complete)".
        if let status = record["status"].string, status.lowercased().contains("volume"),
           let count = Int(LookupText.volumeNumber(status) ?? ""), count > 0 {
            values.count = count
        }
        values.web = record["url"].string
        if (record["type"].string ?? "").lowercased() == "manga" {
            values.rightToLeft = true
            values.language = "ja"
        }
        values.year = record["year"].int

        let image = record["image"]["url"]
        return LookupResult(
            source: .mangaUpdates, sourceId: id, url: record["url"].string, scope: .series, title: name,
            otherTitles: others, coverURL: (image["original"].string ?? image["thumb"].string).flatMap(URL.init(string:)),
            values: values
        )
    }
}
