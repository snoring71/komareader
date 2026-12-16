import ComicCore
import Foundation
@testable import LibraryKit
import Testing

/// Online lookup (#173, #174). The answers below follow each service's documented shape; they
/// are not recorded from the live services.
@Suite struct LookupTests {
    func json(_ text: String) -> LookupJSON { LookupJSON(data: Data(text.utf8)) }

    @Test func aniListKeepsNativeTitlesAndNames() throws {
        let media = json("""
        { "id": 30395, "siteUrl": "https://anilist.co/manga/30395", "format": "MANGA", "countryOfOrigin": "JP",
          "volumes": 12, "status": "FINISHED",
          "title": { "romaji": "ARIA", "english": "Aria", "native": "ARIA" }, "synonyms": ["アリア"],
          "startDate": { "year": 2002, "month": 1, "day": null },
          "genres": ["Slice of Life", "Sci-Fi"], "description": "Akari arrives in Neo-Venezia.<br><br>~!Spoiler!~",
          "coverImage": { "large": "https://s4.anilist.co/file/x.jpg" },
          "staff": { "edges": [
            { "role": "Story & Art", "node": { "name": { "full": "Kozue Amano", "native": "天野こずえ" } } },
            { "role": "Translator (English)", "node": { "name": { "full": "Someone", "native": null } } } ] } }
        """)
        let japanese = try #require(AniListSource.result(media, style: .japanese))
        #expect(japanese.title == "ARIA")
        #expect(japanese.values.writers == ["天野こずえ"])
        #expect(japanese.values.pencillers == ["天野こずえ"])
        #expect(japanese.values.count == 12)
        #expect(japanese.values.rightToLeft == true)
        #expect(japanese.values.summary == "Akari arrives in Neo-Venezia.\n\nSpoiler")
        #expect(japanese.otherTitles.contains("アリア"))
        // The writer's romaji name, family name first, is the author reading for a kanji name.
        #expect(japanese.values.authorReading == "あまのこずえ")
        #expect(japanese.values.seriesReading == nil, "ARIA has no kanji to read")

        let romaji = try #require(AniListSource.result(media, style: .romaji))
        #expect(romaji.values.writers == ["Kozue Amano"])
    }

    @Test func mangaBakaPicksTitlesByLanguage() throws {
        let answer = json("""
        { "status": 200, "data": [ {
          "id": 1995, "state": "active", "type": "manga", "original_language": "ja",
          "titles": [
            { "language": "ja", "title": "葬送のフリーレン", "is_primary": false },
            { "language": "ja-Latn", "title": "Sousou no Frieren", "is_primary": true },
            { "language": "en", "title": "Frieren: Beyond Journey's End", "is_primary": false } ],
          "authors": ["Yamada Kanehito"], "artists": ["Abe Tsukasa"],
          "publishers": [ { "name": "Shogakukan", "type": "Original" }, { "name": "VIZ Media", "type": "English" } ],
          "genres": ["fantasy", "slice_of_life"],
          "tags_v2": [ { "id": 1, "name": "Adventure", "is_genre": true }, { "id": 2, "name": "Fantasy", "is_genre": true },
                       { "id": 3, "name": "Elves", "is_genre": false } ],
          "final_volume": null, "description": "An elf mage.",
          "published": { "start_date": "2020-04-28" },
          "cover": { "raw": { "url": "https://cdn.mangabaka.org/raw.jpg" } },
          "source": { "anilist": { "id": 118586 }, "manga_updates": { "id": "3qzxncc" } } } ],
          "pagination": { "next": null } }
        """)
        let items = MangaBakaSource.items(answer)
        #expect(items.count == 1)
        let japanese = try #require(MangaBakaSource.result(items[0], style: .japanese))
        #expect(japanese.title == "葬送のフリーレン")
        #expect(japanese.values.publisher == "Shogakukan")
        #expect(japanese.values.genres == ["Fantasy", "Slice of Life", "Adventure"])
        #expect(japanese.values.year == 2020)
        #expect(japanese.links[LookupSource.aniList] == "118586")
        // The romaji title gives the kanji title's reading, where it converts.
        let reading = japanese.values.seriesReading
        #expect(reading == nil || reading!.hasPrefix("そうそうの"), "\(reading ?? "nil")")
        #expect(japanese.links[LookupSource.mangaUpdates] == "3qzxncc")
        #expect(japanese.coverURL?.absoluteString == "https://cdn.mangabaka.org/raw.jpg")
        #expect(try #require(MangaBakaSource.result(items[0], style: .romaji)).title == "Sousou no Frieren")
        let english = try #require(MangaBakaSource.result(items[0], style: .english))
        #expect(english.title == "Frieren: Beyond Journey's End")
        #expect(english.values.publisher == "VIZ Media")
    }

    @Test func mangaUpdatesReadsAuthorsAndVolumes() throws {
        let record = json("""
        { "series_id": 55099564912, "title": "Aria", "url": "https://www.mangaupdates.com/series/abc/aria",
          "associated": [ { "title": "アリア" }, { "title": "ARIA The Masterpiece" } ],
          "description": "In the 24th century...", "type": "Manga", "year": "2002",
          "genres": [ { "genre": "Drama" }, { "genre": "Sci-fi" } ],
          "authors": [ { "name": "AMANO Kozue", "type": "Author" }, { "name": "AMANO Kozue", "type": "Artist" } ],
          "publishers": [ { "publisher_name": "Mag Garden", "type": "Original" }, { "publisher_name": "Tokyopop", "type": "English" } ],
          "status": "12 Volumes (Complete)",
          "image": { "url": { "original": "https://cdn.mangaupdates.com/image/i1.jpg" } } }
        """)
        let result = try #require(MangaUpdatesSource.result(record, style: .japanese, hitTitle: nil))
        #expect(result.sourceId == "55099564912")
        #expect(result.title == "アリア")
        #expect(result.values.writers == ["AMANO Kozue"])
        #expect(result.values.pencillers == ["AMANO Kozue"])
        #expect(result.values.publisher == "Mag Garden")
        #expect(result.values.count == 12)
        #expect(result.values.year == 2002)
        #expect(try #require(MangaUpdatesSource.result(record, style: .english, hitTitle: nil)).values.publisher == "Tokyopop")
    }

    @Test func googleBooksSplitsTheVolumeNumber() throws {
        let item = json("""
        { "id": "abc", "volumeInfo": { "title": "ARIA 7", "authors": ["天野こずえ"], "publisher": "マッグガーデン",
          "publishedDate": "2005-01-10", "language": "ja", "infoLink": "http://books.google.com/x",
          "industryIdentifiers": [ { "type": "ISBN_10", "identifier": "4861271106" }, { "type": "ISBN_13", "identifier": "9784861271106" } ],
          "imageLinks": { "thumbnail": "http://books.google.com/t.jpg" } } }
        """)
        let result = try #require(GoogleBooksSource.result(item))
        #expect(result.values.series == "ARIA")
        #expect(result.number == "7")
        #expect(result.values.isbn == "9784861271106")
        #expect(result.values.day == 10)
        #expect(result.coverURL?.scheme == "https")
    }

    @Test func textHelpers() {
        #expect(LookupText.volumeNumber("第07巻") == "7")
        #expect(LookupText.volumeNumber("７") == "7")
        #expect(LookupText.volumeNumber("第十二巻") == "12")
        #expect(LookupText.volumeNumber("上") == "1")
        #expect(LookupText.personName("天野こずえ 著") == "天野こずえ")
        #expect(LookupText.personName("Amano, Kozue") == "Kozue Amano")
        #expect(LookupText.personName("森絵都") == "森絵都")
        #expect(LookupText.role(of: "あずまきよひこ 作画") == .penciller)
        #expect(LookupText.role(of: "原作: 山田") == .writer)
        #expect(LookupText.halfwidth("ＡＲＩＡ　アリア") == "ARIA アリア")
        #expect(LookupText.hasJapanese("葬送のフリーレン"))
        #expect(!LookupText.hasJapanese("Frieren"))
        #expect(LookupText.plain("a<br>b &amp; c") == "a\nb & c")
    }

    @Test func seriesMatchFillsEveryVolumeAndPairsVolumes() throws {
        var seriesValues = BookData()
        seriesValues.series = "ARIA"
        seriesValues.writers = ["天野こずえ"]
        seriesValues.publisher = "Mag Garden"
        seriesValues.year = 2002
        seriesValues.count = 12
        let series = LookupResult(source: .aniList, sourceId: "30395", url: "https://anilist.co/manga/30395",
                                  scope: .series, title: "ARIA", values: seriesValues)
        func volume(_ number: String, year: Int, isbn: String) -> LookupResult {
            var values = BookData()
            values.series = "ARIA"
            values.number = number
            values.year = year
            values.isbn = isbn
            values.publisher = "マッグガーデン"
            return LookupResult(source: .googleBooks, sourceId: "v\(number)", url: nil, scope: .volume, title: "ARIA \(number)", values: values)
        }
        let volumes = [volume("1", year: 2002, isbn: "490192601X"), volume("7", year: 2005, isbn: "9784861271106")]
        let books = [LookupMatcher.BookRef(id: "a", number: "01"), LookupMatcher.BookRef(id: "b", number: "7"),
                     LookupMatcher.BookRef(id: "c", number: "3")]
        let matches = LookupMatcher.matches(books: books, series: series, volumes: volumes, seriesName: "ARIA")
        #expect(matches.count == 3)
        #expect(matches["a"]?.values.isbn == "490192601X")
        #expect(matches["a"]?.values.year == 2002)
        #expect(matches["b"]?.values.year == 2005)
        // The volume's own publisher wins; the series' year is not a volume's date.
        #expect(matches["b"]?.values.publisher == "マッグガーデン")
        #expect(matches["c"]?.values.year == nil)
        #expect(matches["c"]?.values.count == 12)
        #expect(matches["c"]?.source == .aniList)

        // Volumes only: the books keep the series name they were matched under.
        let volumeOnly = LookupMatcher.matches(books: books, series: nil, volumes: volumes, seriesName: "ARIA (Blade)")
        #expect(volumeOnly.count == 2)
        #expect(volumeOnly["b"]?.values.series == "ARIA (Blade)")
        #expect(volumeOnly["b"]?.source == .googleBooks)
    }

    @Test func settingsKeepEverySourceOnce() throws {
        let data = Data(#"{"sources":[{"source":"googlebooks","isOn":true},{"source":"ndl","isOn":true},{"source":"googlebooks","isOn":false}],"nameStyle":"romaji"}"#.utf8)
        let settings = try JSONDecoder().decode(LookupSettings.self, from: data)
        #expect(settings.sources.first == LookupSettings.Entry(.googleBooks, isOn: true))
        #expect(settings.sources.count == LookupSource.allCases.count)
        #expect(settings.enabled == [.googleBooks])
        #expect(settings.nameStyle == .romaji)
        #expect(settings.writeComicInfo == false)
    }

    @Test func onlineMatchSitsBetweenEditsAndFile() {
        var book = Book(id: "1", relativePath: "ARIA 第07巻.cbz", title: "ARIA 第07巻", folder: "", format: .zip,
                        size: nil, modified: nil, isDownloaded: true, isMissing: false, addedAt: Date(),
                        pageCount: nil, currentPage: nil, finished: false, lastReadAt: nil, direction: nil,
                        favorite: false, bookmarked: false, series: "", number: nil)
        var file = BookData()
        file.publisher = "File Publisher"
        file.summary = "From the file"
        book.fileData = file
        var online = BookData()
        online.publisher = "マッグガーデン"
        online.writers = ["天野こずえ"]
        book.online = BookRecord.Online(source: "googlebooks", id: "x", url: nil, values: online)
        var user = BookData()
        user.writers = ["Kozue Amano"]
        book.userData = user
        book.refreshInfo(rules: .standard)
        #expect(book.info.publisher == "マッグガーデン")
        #expect(book.info.summary == "From the file")
        #expect(book.info.writers == ["Kozue Amano"])
        #expect(book.series == "ARIA")
        #expect(book.number == "7")
        #expect(book.baseInfo(rules: .standard).writers == ["天野こずえ"])

        book.online = .removed()
        book.refreshInfo(rules: .standard)
        #expect(book.info.publisher == "File Publisher")
    }

    @Test func newVolumesInheritTheSeriesMatch() {
        func book(_ id: String, _ title: String, online: BookRecord.Online? = nil) -> Book {
            var book = Book(id: id, relativePath: title + ".cbz", title: title, folder: "", format: .zip,
                            size: nil, modified: nil, isDownloaded: true, isMissing: false, addedAt: Date(),
                            pageCount: nil, currentPage: nil, finished: false, lastReadAt: nil, direction: nil,
                            favorite: false, bookmarked: false, series: "", number: nil)
            book.online = online
            book.refreshInfo(rules: .standard)
            return book
        }
        var values = BookData()
        values.series = "アリア"
        values.writers = ["天野こずえ"]
        values.isbn = "123"
        values.year = 2002
        let match = BookRecord.Online(source: "mangabaka", id: "42", url: "https://mangabaka.org/42", values: values)
        let books = [
            book("1", "ARIA 第01巻", online: match),
            book("2", "ARIA 第02巻", online: match),
            book("3", "ARIA 第03巻"),
            book("4", "Saga 001"),
            book("5", "Yotsuba 01", online: match),
            book("6", "Yotsuba 02", online: .removed()),
            book("7", "Yotsuba 03"),
        ]
        let found = LookupMatcher.inheritedMatches(books, rules: .standard)
        #expect(Set(found.keys) == ["3"])
        #expect(found["3"]?.id == "42")
        #expect(found["3"]?.values?.series == "アリア")
        #expect(found["3"]?.values?.writers == ["天野こずえ"])
        // The volume's own data is not copied.
        #expect(found["3"]?.values?.isbn == nil)
        #expect(found["3"]?.values?.year == nil)
    }
}
