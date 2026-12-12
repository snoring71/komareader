import Foundation
@testable import LibraryKit
import Testing

@Suite struct OPDSTests {
    let base = URL(string: "https://komga.local/opds/v1.2/catalog")!

    @Test func feedsAreRead() throws {
        let xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom" xmlns:pse="http://vaemendis.net/opds-pse/ns">
          <title>Saga</title>
          <link rel="search" type="application/opensearchdescription+xml" href="/opds/v1.2/search"/>
          <link rel="next" type="application/atom+xml;profile=opds-catalog" href="/opds/v1.2/series/1?page=1"/>
          <entry>
            <title>Series</title><id>series</id>
            <link rel="subsection" type="application/atom+xml;profile=opds-catalog;kind=navigation" href="/opds/v1.2/series"/>
          </entry>
          <entry>
            <title>Saga #001</title><id>book-1</id>
            <author><name>Brian K. Vaughan</name></author>
            <link rel="http://opds-spec.org/image/thumbnail" type="image/jpeg" href="/opds/v1.2/books/1/thumbnail"/>
            <link rel="http://opds-spec.org/acquisition" type="application/pdf" href="/opds/v1.2/books/1/file/Saga 001.pdf"/>
            <link rel="http://opds-spec.org/acquisition" type="application/vnd.comicbook+zip" href="/opds/v1.2/books/1/file"/>
            <link rel="http://vaemendis.net/opds-pse/stream" type="image/jpeg" pse:count="44" href="/opds/v1.2/books/1/pages/{pageNumber}"/>
          </entry>
        </feed>
        """
        let feed = try OPDSParser.parse(Data(xml.utf8), baseURL: base)
        #expect(feed.title == "Saga")
        #expect(feed.entries.count == 2)
        #expect(feed.nextURL?.absoluteString == "https://komga.local/opds/v1.2/series/1?page=1")
        #expect(feed.entries[0].navigationURL?.absoluteString == "https://komga.local/opds/v1.2/series")
        let book = feed.entries[1]
        #expect(book.navigationURL == nil)
        #expect(book.author == "Brian K. Vaughan")
        #expect(book.acquisition?.type == "application/vnd.comicbook+zip")
        #expect(book.fileName == "Saga #001.cbz")
        #expect(book.thumbnailURL?.absoluteString == "https://komga.local/opds/v1.2/books/1/thumbnail")
    }

    @Test func searchTemplatesAreFilled() {
        let xml = """
        <OpenSearchDescription xmlns="http://a9.com/-/spec/opensearch/1.1/">
          <Url type="application/atom+xml;profile=opds-catalog" template="/opds/v1.2/search?search={searchTerms}&amp;page={startPage?}"/>
        </OpenSearchDescription>
        """
        let template = OPDSParser.openSearchTemplate(Data(xml.utf8), baseURL: base)
        #expect(template == "https://komga.local/opds/v1.2/search?search={searchTerms}&page={startPage?}")
        #expect(OPDSParser.searchURL(template: template!, terms: "ARIA 1")?.absoluteString == "https://komga.local/opds/v1.2/search?search=ARIA%201&page=")
    }
}
