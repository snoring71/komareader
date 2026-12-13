import ComicCore
import Foundation
@testable import LibraryKit
import Testing

@Suite struct RemoteTests {
    @Test func webDAVListingIsRead() throws {
        let xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <d:multistatus xmlns:d="DAV:">
          <d:response><d:href>/dav/Comics/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>
          <d:response><d:href>/dav/Comics/Saga%20Vol%201.cbz</d:href><d:propstat><d:prop><d:resourcetype/>
            <d:getcontentlength>12345</d:getcontentlength><d:getlastmodified>Tue, 08 Dec 2026 10:00:00 GMT</d:getlastmodified></d:prop></d:propstat></d:response>
          <d:response><d:href>http://nas.local/dav/Comics/%E3%82%A2%E3%83%AA%E3%82%A2/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>
        </d:multistatus>
        """
        let items = try WebDAVClient.parse(Data(xml.utf8), folderURL: URL(string: "http://nas.local/dav/Comics/")!)
        #expect(items.count == 2)
        #expect(items[0] == RemoteItem(name: "Saga Vol 1.cbz", isDirectory: false, size: 12345, modified: items[0].modified))
        #expect(items[0].modified != nil)
        #expect(items[1].name == "アリア")
        #expect(items[1].isDirectory)
    }

    @Test func webDAVPathsAreEncoded() {
        let client = WebDAVClient(baseURL: URL(string: "https://nas.local/dav/Comics")!, user: "", password: "")
        #expect(client.url(for: "", directory: true).absoluteString == "https://nas.local/dav/Comics/")
        #expect(client.url(for: "Saga/Saga #1.cbz", directory: false).absoluteString == "https://nas.local/dav/Comics/Saga/Saga%20%231.cbz")
        client.close()
    }

    @Test func remoteFoldersBecomeBooks() {
        let mirror = URL(fileURLWithPath: "/tmp/mirror")
        var books: [ScannedBook] = []
        let pages = [RemoteItem(name: "001.jpg", isDirectory: false, size: 1, modified: nil),
                     RemoteItem(name: "002.jpg", isDirectory: false, size: 1, modified: nil)]
        #expect(RemoteScanner.visit(path: "Art Book", items: pages, mirror: mirror, into: &books).isEmpty)
        #expect(books.first?.format == .folder)
        #expect(books.first?.isDownloaded == false)
        let root = [RemoteItem(name: "Saga", isDirectory: true, size: nil, modified: nil),
                    RemoteItem(name: "One.cbr", isDirectory: false, size: 5, modified: nil),
                    RemoteItem(name: ".hidden.cbz", isDirectory: false, size: 5, modified: nil)]
        books = []
        #expect(RemoteScanner.visit(path: "", items: root, mirror: mirror, into: &books) == ["Saga"])
        #expect(books.map(\.relativePath) == ["One.cbr"])
    }

    @Test func smbTimeoutsSayTheComputerWasNotReached() {
        let timeout = NSError(domain: NSPOSIXErrorDomain, code: 60)
        let message = SMBFileClient.explain(timeout, host: "192.168.1.1", share: "Comics")
        #expect(message.hasPrefix("Couldn't reach 192.168.1.1."))
        #expect(SMBFileClient.explain(SMBFileClient.TimedOut(), host: "pc", share: "Comics").hasPrefix("Couldn't reach pc."))
    }
}
