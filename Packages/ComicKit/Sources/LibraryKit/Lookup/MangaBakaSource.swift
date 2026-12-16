import ComicCore
import Foundation

/// MangaBaka's public API (no key; free for personal, non-commercial use with credit). Series
/// only, with titles in Japanese, romaji and English and the series' ids at AniList,
/// MangaUpdates and others (#173).
public struct MangaBakaSource: LookupProvider {
    public let source = LookupSource.mangaBaka
    let http: LookupHTTP

    public init(http: LookupHTTP = .shared) { self.http = http }
    static let base = URL(string: "https://api.mangabaka.org/v2/")!

    public func search(_ query: LookupQuery, style: NameStyle) async throws -> [LookupResult] {
        var components = URLComponents(url: Self.base.appendingPathComponent("series/search"), resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "q", value: query.text), URLQueryItem(name: "limit", value: "12")]
        let json = try await http.json(components.url!, source: source.name)
        return Self.items(json).compactMap { Self.result($0, style: style) }
    }

    public func details(_ result: LookupResult, style: NameStyle) async throws -> LookupResult {
        var components = URLComponents(url: Self.base.appendingPathComponent("series/\(result.sourceId)"), resolvingAgainstBaseURL: false)!
        components.queryItems = [URLQueryItem(name: "schema", value: "full")]
        let json = try await http.json(components.url!, source: source.name)
        let item = json["data"].isNull ? json : json["data"]
        // A series merged into another points at it.
        if item["state"].string == "merged", let target = item["merged_with"].string, target != result.sourceId {
            var moved = result
            moved.sourceId = target
            return try await details(moved, style: style)
        }
        return Self.result(item, style: style) ?? result
    }

    /// The list in a search answer: `data` as a list (or `data.results`/`data.series`).
    static func items(_ json: LookupJSON) -> [LookupJSON] {
        for candidate in [json["data"], json["data"]["results"], json["data"]["series"], json["results"]] where !candidate.array.isEmpty {
            return candidate.array
        }
        return []
    }

    static func result(_ item: LookupJSON, style: NameStyle) -> LookupResult? {
        guard let id = item["id"].string else { return nil }
        if item["state"].string == "deleted" { return nil }

        // `titles` lists every title with its language; the older `title`, `native_title` and
        // `romanized_title` fields are read when it is missing.
        var native: [String] = [], romaji: [String] = [], english: [String] = [], other: [String] = []
        var primary: String?
        for entry in item["titles"].array {
            guard let text = entry["title"].string else { continue }
            let language = (entry["language"].string ?? "").lowercased()
            if entry["is_primary"].bool == true { primary = primary ?? text }
            if language.hasPrefix("ja") {
                if LookupText.hasJapanese(text) { native.append(text) } else { romaji.append(text) }
            } else if language.hasPrefix("en") {
                english.append(text)
            } else {
                other.append(text)
            }
        }
        if let text = item["native_title"].string { native.append(text) }
        if let text = item["romanized_title"].string { romaji.append(text) }
        if let text = item["title"].string { primary = primary ?? text }
        for (language, titles) in item["secondary_titles"].object {
            for entry in titles.array {
                guard let text = entry["title"].string ?? entry.string else { continue }
                if language.hasPrefix("en") { english.append(text) } else { other.append(text) }
            }
        }

        let isJapanese = (item["original_language"].string ?? "ja").lowercased().hasPrefix("ja")
        // Most shown titles first: the primary title, if it is of the right kind.
        func first(_ list: [String]) -> String? {
            if let primary, list.contains(primary) { return primary }
            return list.first
        }
        let chosen: String?
        switch style {
        case .japanese: chosen = (isJapanese ? first(native) : nil) ?? primary ?? first(romaji) ?? first(english)
        case .romaji: chosen = first(romaji) ?? primary ?? first(english) ?? first(native)
        case .english: chosen = first(english) ?? primary ?? first(romaji) ?? first(native)
        }
        guard let name = chosen else { return nil }
        let others = (native + romaji + english + other + [primary].compactMap { $0 })
            .filter { $0 != name }
            .reduce(into: [String]()) { list, title in if !list.contains(title) { list.append(title) } }

        var values = BookData()
        values.series = name
        // The romaji title is the series' reading, for sorting a kanji title.
        if SortReading.hasKanji(name), let romanized = first(romaji) {
            values.seriesReading = SortReading.kana(fromRomaji: romanized)
        }
        values.writers = item["authors"].strings.isEmpty ? nil : item["authors"].strings
        values.pencillers = item["artists"].strings.isEmpty ? nil : item["artists"].strings
        values.summary = LookupText.plain(item["description"].string)
        values.publisher = publisher(item["publishers"], japanese: isJapanese && style != .english)
        // Genres are the tags marked `is_genre` (`tags_v2` comes with `schema=full` only); the
        // older `genres` list is read too while the API still sends it.
        let tagged = item["tags_v2"].array.filter { $0["is_genre"].bool == true }.compactMap { $0["name"].string }
        let genres = (item["genres"].strings + tagged).map(Self.genreName)
            .reduce(into: [String]()) { list, name in
                if !list.contains(where: { $0.caseInsensitiveCompare(name) == .orderedSame }) { list.append(name) }
            }
        values.genres = genres.isEmpty ? nil : genres
        if let finalVolume = item["final_volume"].string, let count = Int(LookupText.volumeNumber(finalVolume) ?? ""), count > 0 {
            values.count = count
        }
        values.web = item["canonical_url"].string ?? "https://mangabaka.org/\(id)"
        if isJapanese, item["type"].string == "manga" {
            values.language = "ja"
            values.rightToLeft = true
        }
        if let rating = item["content_rating"].string, rating != "safe" {
            values.ageRating = rating == "erotica" || rating == "pornographic" ? "Adults Only 18+" : "Mature 17+"
        }
        values.year = LookupText.date(item["published"]["start_date"].string)?.year ?? item["year"].int

        var links: [LookupSource: String] = [:]
        if let anilist = item["source"]["anilist"]["id"].string { links[.aniList] = anilist }
        if let mangaUpdates = item["source"]["manga_updates"]["id"].string { links[.mangaUpdates] = mangaUpdates }

        return LookupResult(
            source: .mangaBaka, sourceId: id, url: values.web, scope: .series, title: name, otherTitles: others,
            coverURL: cover(item["cover"]), values: values, links: links
        )
    }

    /// The original (Japanese) publisher, else the English one.
    static func publisher(_ list: LookupJSON, japanese: Bool) -> String? {
        let all = list.array
        let original = all.filter { ($0["type"].string ?? "").lowercased() == "original" }
        let english = all.filter { ($0["type"].string ?? "").lowercased() == "english" }
        let pick = japanese ? (original.first ?? english.first ?? all.first) : (english.first ?? original.first ?? all.first)
        return pick?["name"].string ?? pick?.string
    }

    static func cover(_ cover: LookupJSON) -> URL? {
        let candidates = [cover["x350"]["x1"].string, cover["x350"].string, cover["x250"]["x1"].string, cover["x250"].string,
                          cover["raw"]["url"].string, cover["raw"].string]
        return candidates.compactMap { $0 }.first.flatMap(URL.init(string:))
    }

    /// "slice_of_life" is "Slice of Life".
    static func genreName(_ raw: String) -> String {
        guard raw.contains("_") || raw == raw.lowercased() else { return raw }
        return raw.split(separator: "_").enumerated().map { index, word in
            index > 0 && ["of", "and", "the"].contains(word) ? String(word) : word.prefix(1).uppercased() + word.dropFirst()
        }.joined(separator: " ")
    }
}
