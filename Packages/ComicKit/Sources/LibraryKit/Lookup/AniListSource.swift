import ComicCore
import Foundation

/// AniList's public GraphQL API (no key). Series only; keeps the native Japanese titles and
/// creator names (#173).
public struct AniListSource: LookupProvider {
    public let source = LookupSource.aniList
    let http: LookupHTTP

    public init(http: LookupHTTP = .shared) { self.http = http }
    static let endpoint = URL(string: "https://graphql.anilist.co")!

    static let fields = """
    id siteUrl format countryOfOrigin volumes status
    title { romaji english native } synonyms
    startDate { year month day }
    genres description(asHtml: false)
    coverImage { large }
    staff(perPage: 12, sort: [RELEVANCE, ROLE]) { edges { role node { name { full native } } } }
    """

    public func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult] {
        let graphQL = "query ($search: String) { Page(perPage: 12) { media(search: $search, type: MANGA, sort: SEARCH_MATCH) { \(Self.fields) } } }"
        let json = try await http.json(post: Self.endpoint, body: ["query": graphQL, "variables": ["search": query.text]], source: source.name)
        return json["data"]["Page"]["media"].array.compactMap { Self.result($0, style: style) }
    }

    /// One series by its AniList id, for filling in Japanese names on another source's match.
    public func series(id: String, style: NameStyle) async throws -> LookupResult? {
        guard let number = Int(id) else { return nil }
        let graphQL = "query ($id: Int) { Media(id: $id, type: MANGA) { \(Self.fields) } }"
        let json = try await http.json(post: Self.endpoint, body: ["query": graphQL, "variables": ["id": number]], source: source.name)
        return Self.result(json["data"]["Media"], style: style)
    }

    static func result(_ media: LookupJSON, style: NameStyle) -> LookupResult? {
        guard let id = media["id"].string else { return nil }
        let title = media["title"]
        let native = title["native"].string, romaji = title["romaji"].string, english = title["english"].string
        let chosen: String?
        switch style {
        case .japanese: chosen = native ?? romaji ?? english
        case .romaji: chosen = romaji ?? english ?? native
        case .english: chosen = english ?? romaji ?? native
        }
        guard let name = chosen else { return nil }
        let others = ([native, romaji, english].compactMap { $0 } + media["synonyms"].strings)
            .filter { $0 != name }
            .reduce(into: [String]()) { list, item in if !list.contains(item) { list.append(item) } }

        var values = BookData()
        values.series = name
        // The romaji title is the series' reading, for sorting a kanji title.
        if SortReading.hasKanji(name), let romaji {
            values.seriesReading = SortReading.kana(fromRomaji: romaji)
        }
        for edge in media["staff"]["edges"].array {
            let role = edge["role"].string ?? ""
            let person = edge["node"]["name"]
            let full = person["full"].string, nativeName = person["native"].string
            let shown = style == .japanese ? (nativeName ?? full) : (full ?? nativeName)
            guard let shown else { continue }
            // "Story & Art", "Story", "Original Creator", "Art"; translators and letterers of
            // English editions are left out.
            let lower = role.lowercased()
            if lower.contains("story") || lower.contains("original creator") || lower.contains("original story") {
                // The first writer's reading, from the romaji name, for sorting by author.
                if values.writers == nil, SortReading.hasKanji(shown), let full {
                    values.authorReading = SortReading.kana(fromWesternOrderName: full)
                }
                values.writers = (values.writers ?? []) + [shown]
            }
            if lower.contains("art") && !lower.contains("assistant") {
                values.pencillers = (values.pencillers ?? []) + [shown]
            }
        }
        values.writers = values.writers.map(Self.unique)
        values.pencillers = values.pencillers.map(Self.unique)
        values.genres = media["genres"].strings.isEmpty ? nil : media["genres"].strings
        values.summary = LookupText.plain(media["description"].string)
        if let count = media["volumes"].int, count > 0 { values.count = count }
        values.web = media["siteUrl"].string
        if media["countryOfOrigin"].string == "JP" {
            values.language = "ja"
            values.rightToLeft = true
        }

        var result = LookupResult(
            source: .aniList, sourceId: id, url: media["siteUrl"].string, scope: .series, title: name,
            otherTitles: others, coverURL: media["coverImage"]["large"].string.flatMap(URL.init(string:)),
            values: values
        )
        // Shown in the list, though a series' start is not a volume's date.
        result.values.year = media["startDate"]["year"].int
        return result
    }

    static func unique(_ names: [String]) -> [String] {
        names.reduce(into: [String]()) { list, name in if !list.contains(name) { list.append(name) } }
    }
}
