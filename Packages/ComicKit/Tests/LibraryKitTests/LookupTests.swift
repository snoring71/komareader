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

    static let ndlAnswer = """
    <?xml version="1.0" encoding="UTF-8"?>
    <rss xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcndl="http://ndl.go.jp/dcndl/terms/"
         xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" version="2.0">
    <channel><title>ARIA</title>
    <item><title>ARIA 7</title><link>https://ndlsearch.ndl.go.jp/books/R100000002-I000007</link>
      <dc:title>ARIA</dc:title><dcndl:titleTranscription>アリア</dcndl:titleTranscription><dcndl:volume>7</dcndl:volume>
      <dc:creator>天野こずえ 著</dc:creator><dc:publisher>マッグガーデン</dc:publisher>
      <dcterms:issued xsi:type="dcterms:W3CDTF">2005.1</dcterms:issued>
      <dc:identifier xsi:type="dcndl:ISBN">9784861271106</dc:identifier><dcndl:seriesTitle>Blade comics</dcndl:seriesTitle></item>
    <item><title>ARIA 1</title><link>https://ndlsearch.ndl.go.jp/books/R100000002-I000001</link>
      <dc:title>ARIA</dc:title><dcndl:volume>第1巻</dcndl:volume>
      <dc:creator>天野, こずえ, 1974-</dc:creator><dc:publisher>マッグガーデン</dc:publisher>
      <dcterms:issued>2002.3</dcterms:issued><dc:identifier xsi:type="dcndl:ISBN">4-901926-01-X</dc:identifier>
      <dcndl:seriesTitle>Blade comics</dcndl:seriesTitle></item>
    <item><title>ARIA 1 完全版</title><link>https://ndlsearch.ndl.go.jp/books/R100000002-I999001</link>
      <dc:title>ARIA</dc:title><dcndl:volume>1</dcndl:volume><dc:creator>天野こずえ 著</dc:creator>
      <dc:publisher>マッグガーデン</dc:publisher><dcterms:issued>2013.10</dcterms:issued>
      <dcndl:seriesTitle>Blade comics. The masterpiece</dcndl:seriesTitle></item>
    <item><title>ARIAのすべて</title><link>https://ndlsearch.ndl.go.jp/books/R100000002-I555</link>
      <dc:title>ARIAのすべて</dc:title><dc:publisher>マッグガーデン</dc:publisher></item>
    </channel></rss>
    """

    @Test func ndlRecordsAreReadAndGroupedByEdition() throws {
        let records = NDLRecord.parse(Data(Self.ndlAnswer.utf8))
        #expect(records.count == 4)
        let seven = try #require(records[0].result)
        #expect(seven.values.series == "ARIA")
        #expect(seven.number == "7")
        #expect(seven.values.writers == ["天野こずえ"])
        #expect(seven.values.isbn == "9784861271106")
        #expect(seven.values.year == 2005 && seven.values.month == 1)
        #expect(records[1].volume == "1")
        #expect(records[1].isbn == "490192601X")
        #expect(try #require(records[1].result).values.writers == ["天野こずえ"])

        // The Blade comics edition has volumes 1 and 7; the masterpiece edition only 1.
        let volumes = NDLSource.bestEdition(records, series: "ARIA")
        #expect(volumes.map(\.number) == ["1", "7"])
        #expect(volumes[0].values.isbn == "490192601X")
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
        let volumes = NDLSource.bestEdition(NDLRecord.parse(Data(Self.ndlAnswer.utf8)), series: "ARIA")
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
        #expect(volumeOnly["b"]?.source == .ndl)
    }

    @Test func settingsKeepEverySourceOnce() throws {
        let data = Data(#"{"sources":[{"source":"ndl","isOn":true},{"source":"future","isOn":true},{"source":"ndl","isOn":false}],"nameStyle":"romaji"}"#.utf8)
        let settings = try JSONDecoder().decode(LookupSettings.self, from: data)
        #expect(settings.sources.first == LookupSettings.Entry(.ndl, isOn: true))
        #expect(settings.sources.count == LookupSource.allCases.count)
        #expect(settings.enabled == [.ndl])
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
        book.online = BookRecord.Online(source: "ndl", id: "x", url: nil, values: online)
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
}
