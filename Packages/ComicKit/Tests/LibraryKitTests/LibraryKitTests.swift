import ArchiveKit
import ComicCore
import CoreGraphics
import Foundation
import GRDB
@testable import LibraryKit
import Testing

@Suite struct LibraryKitTests {
    func makeLibrary() throws -> URL {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let fm = FileManager.default
        try fm.createDirectory(at: root.appendingPathComponent("ARIA"), withIntermediateDirectories: true)
        try fm.createDirectory(at: root.appendingPathComponent("Scans/Issue 1"), withIntermediateDirectories: true)
        try Data([1, 2, 3]).write(to: root.appendingPathComponent("ARIA/ARIA 第10巻.cbr"))
        try Data([1, 2]).write(to: root.appendingPathComponent("ARIA/ARIA 第02巻.cbz"))
        try Data([1]).write(to: root.appendingPathComponent("Scans/Issue 1/001.jpg"))
        try Data([1]).write(to: root.appendingPathComponent("Scans/Issue 1/002.jpg"))
        try Data("x".utf8).write(to: root.appendingPathComponent("notes.txt"))
        // A cloud-only placeholder in the old style.
        let plist = try PropertyListSerialization.data(fromPropertyList: ["NSURLFileSizeKey": 4096], format: .binary, options: 0)
        try plist.write(to: root.appendingPathComponent("ARIA/.ARIA 第03巻.cbz.icloud"))
        return root
    }

    @Test func scanFindsBooksFoldersAndPlaceholders() throws {
        let books = LibraryScanner.scan(root: try makeLibrary())
        #expect(books.map(\.relativePath) == ["ARIA/ARIA 第02巻.cbz", "ARIA/ARIA 第03巻.cbz", "ARIA/ARIA 第10巻.cbr", "Scans/Issue 1"])
        let placeholder = try #require(books.first { $0.title == "ARIA 第03巻" })
        #expect(!placeholder.isDownloaded)
        #expect(placeholder.size == 4096)
        #expect(placeholder.url.lastPathComponent == "ARIA 第03巻.cbz")
        #expect(books.last?.format == .folder)
        #expect(books.first?.folder == "ARIA")
    }

    /// A rescan that finds nothing new writes nothing: every rescan used to rewrite every row.
    @Test func unchangedRescanWritesNoRows() throws {
        let index = try LibraryIndex()
        let modified = Date(timeIntervalSince1970: 1_700_000_000.123456)
        let book = ScannedBook(url: URL(fileURLWithPath: "/lib/Saga 1.cbz"), relativePath: "Saga 1.cbz", format: .zip, size: 9, modified: modified, isDownloaded: true)
        var record = BookRecord(bookId: StableID.book(path: "Saga 1.cbz"), file: .init(path: "Saga 1.cbz", size: 9, modified: modified))
        record.progress["ipad-x"] = .init(page: 3, pageCount: 20, finished: false, updatedAt: Date(timeIntervalSince1970: 1_700_000_100.987654))
        _ = try index.apply(scan: [book], records: [record])
        let before = try index.db.read { $0.totalChangesCount }
        let again = try index.apply(scan: [book], records: [record])
        #expect(try index.db.read { $0.totalChangesCount } == before)
        #expect(again.first?.currentPage == 3)
        // A real change is still written.
        var downloaded = book
        downloaded.isDownloaded = false
        #expect(try index.apply(scan: [downloaded], records: [record]).first?.isDownloaded == false)
    }

    @Test func indexKeepsIdsAcrossRescansAndMoves() throws {
        let index = try LibraryIndex()
        let book = ScannedBook(url: URL(fileURLWithPath: "/lib/a/Saga 1.cbz"), relativePath: "a/Saga 1.cbz", format: .zip, size: 99, modified: nil, isDownloaded: true)
        let first = try index.apply(scan: [book], records: [])
        let id = try #require(first.first?.id)

        // Rescan: same id.
        #expect(try index.apply(scan: [book], records: []).first?.id == id)

        // Gone: kept but marked missing.
        let gone = try index.apply(scan: [], records: [])
        #expect(gone.first?.isMissing == true)

        // Reappears elsewhere with the same name and size: treated as a move.
        var moved = book
        moved.relativePath = "b/Saga 1.cbz"
        let after = try index.apply(scan: [moved], records: [])
        #expect(after.count == 1)
        #expect(after.first?.id == id)
        #expect(after.first?.relativePath == "b/Saga 1.cbz")
    }

    @Test func indexStoresTagsFromRecords() throws {
        let index = try LibraryIndex()
        let book = ScannedBook(url: URL(fileURLWithPath: "/lib/Saga 1.cbz"), relativePath: "Saga 1.cbz", format: .zip, size: 9, modified: nil, isDownloaded: true)
        var first = try #require(try index.apply(scan: [book], records: []).first)
        #expect(first.tags.isEmpty)

        var record = BookRecord(bookId: first.id, file: .init(path: "Saga 1.cbz", size: 9, modified: nil))
        record.tags = .init(value: ["Sci-Fi", "To Read"])
        let tagged = try #require(try index.apply(scan: [book], records: [record]).first)
        #expect(tagged.tags == ["Sci-Fi", "To Read"])
        #expect(try index.book(id: first.id)?.tags == ["Sci-Fi", "To Read"])

        first.tags = ["Space"]
        try index.save(first)
        #expect(try index.allBooks().first?.tags == ["Space"])
    }

    @Test func indexAdoptsIdsAndProgressFromSyncedRecords() throws {
        let index = try LibraryIndex()
        var record = BookRecord(bookId: "FROM-IPAD", file: .init(path: "x.cbz", size: 5, modified: nil))
        record.progress["other"] = .init(page: 7, pageCount: 20, finished: false, updatedAt: Date())
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/x.cbz"), relativePath: "x.cbz", format: .zip, size: 5, modified: nil, isDownloaded: false)
        let books = try index.apply(scan: [scanned], records: [record])
        #expect(books.first?.id == "FROM-IPAD")
        #expect(books.first?.currentPage == 7)
        #expect(books.first?.status == .reading)
    }

    @Test func newBooksGetTheIdOtherDevicesWorkOut() throws {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/x.cbz"), relativePath: "x.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        #expect(try index.apply(scan: [scanned], records: []).first?.id == StableID.book(path: "x.cbz"))
    }

    @Test func indexSwitchesToASyncedIdThatArrivesLater() throws {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/x.cbz"), relativePath: "x.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        let localId = try #require(try index.apply(scan: [scanned], records: []).first?.id)

        // Another device's record for the same file, under an id it made before stable ids.
        var record = BookRecord(bookId: "FROM-WINDOWS", file: .init(path: "x.cbz", size: 5, modified: nil))
        record.progress["win"] = .init(page: 3, pageCount: 10, finished: false, updatedAt: Date())
        let books = try index.apply(scan: [scanned], records: [record])
        #expect(books.map(\.id) == ["FROM-WINDOWS"])
        #expect(books.first?.currentPage == 3)
        #expect(try index.book(id: localId) == nil)

        // Stays put on the next scan.
        #expect(try index.apply(scan: [scanned], records: [record]).map(\.id) == ["FROM-WINDOWS"])
    }

    @Test func indexWorksOutSeriesAndCopiesFlags() throws {
        let index = try LibraryIndex()
        let aria = ScannedBook(url: URL(fileURLWithPath: "/lib/ARIA 第02巻.cbz"), relativePath: "ARIA 第02巻.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        let other = ScannedBook(url: URL(fileURLWithPath: "/lib/x 3.cbz"), relativePath: "x 3.cbz", format: .zip, size: 6, modified: nil, isDownloaded: true)
        var record = BookRecord(bookId: StableID.book(path: "x 3.cbz"), file: .init(path: "x 3.cbz", size: 6, modified: nil))
        record.flags = .init(favorite: true, bookmarked: true)
        record.metadata = .init(series: "Real Name", number: "3")
        let books = try index.apply(scan: [aria, other], records: [record])
        let first = try #require(books.first { $0.relativePath == aria.relativePath })
        #expect(first.series == "ARIA")
        #expect(first.number == "2")
        #expect(!first.favorite)
        let second = try #require(books.first { $0.relativePath == other.relativePath })
        #expect(second.series == "Real Name")
        #expect(second.favorite && second.bookmarked)
    }

    /// A folder book with one small page, on the device.
    func makeFolderBook(in root: URL, name: String) throws -> URL {
        let folder = root.appendingPathComponent(name, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let context = try #require(CGContext(data: nil, width: 20, height: 30, bitsPerComponent: 8, bytesPerRow: 0,
                                             space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(red: 0.2, green: 0.4, blue: 0.9, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 20, height: 30))
        let image = try #require(context.makeImage())
        let jpeg = try #require(ImageDecoder.jpegData(image))
        try jpeg.write(to: folder.appendingPathComponent("001.jpg"))
        return folder
    }

    func waitFor(_ condition: () async -> Bool) async -> Bool {
        for _ in 0..<100 {
            if await condition() { return true }
            try? await Task.sleep(for: .milliseconds(50))
        }
        return false
    }

    @Test func coverJobsForICloudBooksWaitUntilAllowed() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let store = try RecordStore.open(dataRoot: root.appendingPathComponent("Data"), folderName: "Lib")
        let covers = CoverService(store: store, thumbnailDirectory: root.appendingPathComponent("Thumbs"), cloudPause: 0)
        let local = try makeFolderBook(in: root, name: "Local 1")
        let cloud = try makeFolderBook(in: root, name: "Cloud 1")
        func book(_ id: String, _ downloaded: Bool) -> Book {
            Book(id: id, relativePath: id, title: id, folder: "", format: .folder, size: nil, modified: nil,
                 isDownloaded: downloaded, isMissing: false, addedAt: Date(), pageCount: nil, currentPage: nil,
                 finished: false, lastReadAt: nil, direction: nil, favorite: false, bookmarked: false, series: id, number: nil)
        }
        await covers.setAllowsCloudDownloads(false)
        await covers.request(book("L", true), fileURL: local, urgent: false)
        await covers.request(book("C", false), fileURL: cloud, urgent: false)
        #expect(await waitFor { covers.existingThumbnail(bookId: "L") != nil })
        #expect(await covers.waitingForCloud == 1)
        #expect(covers.existingThumbnail(bookId: "C") == nil)

        await covers.setAllowsCloudDownloads(true)
        #expect(await waitFor { covers.existingThumbnail(bookId: "C") != nil })
        #expect(await covers.waitingForCloud == 0)
        #expect(store.existingCoverURL(bookId: "C") != nil)
    }

    /// Zach, 2026-12-20: a cover edited on the PC often only showed on the iPad after a restart.
    /// The edited cover file can arrive after the record (or replace an older edit), so a
    /// thumbnail made in between is newer than the edit but shows the old cover.
    @Test func anEditedCoverArrivingAfterItsRecordMakesTheThumbnailStale() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let store = try RecordStore.open(dataRoot: root.appendingPathComponent("Data"), folderName: "Lib")
        let covers = CoverService(store: store, thumbnailDirectory: root.appendingPathComponent("Thumbs"), cloudPause: 0)
        let folder = try makeFolderBook(in: root, name: "Edited 1")
        let book = Book(id: "E", relativePath: "E", title: "E", folder: "", format: .folder, size: nil, modified: nil,
                        isDownloaded: true, isMissing: false, addedAt: Date(), pageCount: nil, currentPage: nil,
                        finished: false, lastReadAt: nil, direction: nil, favorite: false, bookmarked: false, series: "E", number: nil)
        // The other device's record (with its edit) is here, its cover file not yet.
        var record = BookRecord(bookId: "E", file: .init(path: "E", size: nil, modified: nil))
        record.cover = BookRecord.CoverEdit(page: 1, updatedAt: Date().addingTimeInterval(-60))
        try store.write(record)
        await covers.request(book, fileURL: folder, urgent: true)
        #expect(await waitFor { covers.existingThumbnail(bookId: "E") != nil })
        #expect(!covers.thumbnailIsStale(bookId: "E", record: store.read(bookId: "E")))

        // Then the edited cover arrives.
        try Data(repeating: 1, count: 10).write(to: store.coverURL(bookId: "E", custom: true))
        #expect(covers.thumbnailIsStale(bookId: "E", record: store.read(bookId: "E")))

        // Made again from it: up to date, until a newer edited cover replaces it.
        let jpeg = try #require(ImageDecoder.jpegData(try ImageDecoder.downsample(url: folder.appendingPathComponent("001.jpg"), maxPixelSize: 30)))
        try jpeg.write(to: store.coverURL(bookId: "E", custom: true))
        await covers.invalidate(bookId: "E")
        await covers.request(book, fileURL: folder, urgent: true)
        #expect(await waitFor { covers.existingThumbnail(bookId: "E") != nil })
        #expect(!covers.thumbnailIsStale(bookId: "E", record: store.read(bookId: "E")))
        try (jpeg + Data([0])).write(to: store.coverURL(bookId: "E", custom: true))
        #expect(covers.thumbnailIsStale(bookId: "E", record: store.read(bookId: "E")))
    }

    @Test func newCoversLoseTheirPlainSideMargins() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let store = try RecordStore.open(dataRoot: root.appendingPathComponent("Data"), folderName: "Lib")
        let covers = CoverService(store: store, thumbnailDirectory: root.appendingPathComponent("Thumbs"), cloudPause: 0)
        let folder = root.appendingPathComponent("Margins 1", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // 200 × 300, white bands of 20 px on each side.
        let context = try #require(CGContext(data: nil, width: 200, height: 300, bitsPerComponent: 8, bytesPerRow: 0,
                                             space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue))
        context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 200, height: 300))
        context.setFillColor(CGColor(red: 0.8, green: 0.2, blue: 0.3, alpha: 1))
        context.fill(CGRect(x: 20, y: 0, width: 160, height: 300))
        let page = try #require(context.makeImage())
        let jpeg = try #require(ImageDecoder.jpegData(page, quality: 1))
        try jpeg.write(to: folder.appendingPathComponent("001.jpg"))
        let book = Book(id: "M", relativePath: "M", title: "M", folder: "", format: .folder, size: nil, modified: nil,
                        isDownloaded: true, isMissing: false, addedAt: Date(), pageCount: nil, currentPage: nil,
                        finished: false, lastReadAt: nil, direction: nil, favorite: false, bookmarked: false, series: "M", number: nil)
        await covers.request(book, fileURL: folder, urgent: true)
        #expect(await waitFor { covers.existingThumbnail(bookId: "M") != nil })
        let edit = try #require(store.read(bookId: "M")?.cover)
        #expect(edit.page == 0 && edit.rotation == 0)
        #expect(abs(edit.crop[0] - 0.105) < 0.02)
        #expect(abs(edit.crop[2] - 0.79) < 0.03)
        #expect(FileManager.default.fileExists(atPath: store.coverURL(bookId: "M", custom: true).path))
        #expect(FileManager.default.fileExists(atPath: store.coverURL(bookId: "M").path))
    }

    @Test func scanLeavesOutEpubs() throws {
        let root = try makeLibrary()
        try Data([1]).write(to: root.appendingPathComponent("ARIA/Novel.epub"))
        let plist = try PropertyListSerialization.data(fromPropertyList: ["NSURLFileSizeKey": 10], format: .binary, options: 0)
        try plist.write(to: root.appendingPathComponent("ARIA/.Other.epub.icloud"))
        let books = LibraryScanner.scan(root: root)
        #expect(!books.contains { $0.format == .epub })
        #expect(books.count == 4)
    }

    @Test func indexDropsEpubsInsteadOfMarkingThemMissing() throws {
        let index = try LibraryIndex()
        let comic = ScannedBook(url: URL(fileURLWithPath: "/lib/a.cbz"), relativePath: "a.cbz", format: .zip, size: 1, modified: nil, isDownloaded: true)
        let epub = ScannedBook(url: URL(fileURLWithPath: "/lib/b.epub"), relativePath: "b.epub", format: .epub, size: 2, modified: nil, isDownloaded: true)
        // As an older version indexed it.
        try index.apply(scan: [comic, epub], records: [])
        #expect(try index.allBooks().map(\.relativePath) == ["a.cbz"])

        // This version's scan no longer lists it: the row goes, it is not shown as missing.
        let books = try index.apply(scan: [comic], records: [])
        #expect(books.map(\.relativePath) == ["a.cbz"])
        #expect(!books.contains { $0.isMissing })
    }

    @Test func indexDropsMissingBooksRemovedOnAnyDevice() throws {
        let index = try LibraryIndex()
        let a = ScannedBook(url: URL(fileURLWithPath: "/lib/a.cbz"), relativePath: "a.cbz", format: .zip, size: 1, modified: nil, isDownloaded: true)
        let b = ScannedBook(url: URL(fileURLWithPath: "/lib/b.cbz"), relativePath: "b.cbz", format: .zip, size: 2, modified: nil, isDownloaded: true)
        let ids = try index.apply(scan: [a, b], records: []).map(\.id)
        #expect(try index.apply(scan: [], records: []).allSatisfy(\.isMissing))

        // Deleted here.
        try index.delete(ids: [ids[0]])
        // Deleted on another device: its record says so.
        var record = BookRecord(bookId: ids[1], file: .init(path: "b.cbz", size: 2, modified: nil))
        record.removed = .init()
        #expect(try index.apply(scan: [], records: [record]).isEmpty)

        // The file comes back: a fresh book.
        let back = try index.apply(scan: [b], records: [record])
        #expect(back.count == 1)
        #expect(back.first?.isMissing == false)
        #expect(back.first?.currentPage == nil)
    }

    @Test func indexOpensAfterAnyBranchsV3() throws {
        // A device that ran another build's "v3" (tags only) still gets the metadata columns.
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".sqlite")
        do {
            let queue = try DatabaseQueue(path: url.path)
            var migrator = DatabaseMigrator()
            migrator.registerMigration("v1") { db in
                try db.create(table: "book") { t in
                    t.primaryKey("id", .text)
                    t.column("relativePath", .text).notNull()
                    t.column("title", .text).notNull()
                    t.column("folder", .text).notNull()
                    t.column("format", .text).notNull()
                    t.column("size", .integer)
                    t.column("modified", .datetime)
                    t.column("isDownloaded", .boolean).notNull()
                    t.column("isMissing", .boolean).notNull().defaults(to: false)
                    t.column("addedAt", .datetime).notNull()
                    t.column("pageCount", .integer)
                    t.column("currentPage", .integer)
                    t.column("finished", .boolean).notNull().defaults(to: false)
                    t.column("lastReadAt", .datetime)
                    t.column("direction", .text)
                }
            }
            migrator.registerMigration("v2") { db in
                try db.alter(table: "book") { t in
                    t.add(column: "favorite", .boolean).notNull().defaults(to: false)
                    t.add(column: "bookmarked", .boolean).notNull().defaults(to: false)
                    t.add(column: "series", .text).notNull().defaults(to: "")
                    t.add(column: "number", .text)
                }
            }
            migrator.registerMigration("v3") { db in
                try db.alter(table: "book") { t in t.add(column: "tags", .text).notNull().defaults(to: "[]") }
            }
            try migrator.migrate(queue)
        }
        let index = try LibraryIndex(url: url)
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/a.cbz"), relativePath: "a.cbz", format: .zip, size: 1, modified: nil, isDownloaded: true)
        let id = try #require(try index.apply(scan: [scanned], records: []).first?.id)
        var written = BookData()
        written.writers = ["W"]
        try index.saveFileData([id: written])
        #expect(try index.book(id: id)?.author == "W")
        let columns = try index.db.read { db in try db.columns(in: "book").map(\.name) }
        #expect(columns.contains("tags"))
    }

    @Test func indexKeepsFileMetadataUntilTheFileChanges() throws {
        let index = try LibraryIndex()
        var book = ScannedBook(url: URL(fileURLWithPath: "/lib/a.cbz"), relativePath: "a.cbz", format: .zip, size: 1, modified: Date(timeIntervalSince1970: 1_000.123456), isDownloaded: true)
        let id = try #require(try index.apply(scan: [book], records: []).first?.id)
        #expect(try index.book(id: id)?.metadataRead == false)

        var data = BookData()
        data.title = "T"
        data.writers = ["W", "X"]
        data.publisher = "P"
        data.series = "From File"
        try index.saveFileData([id: data])
        let saved = try #require(try index.apply(scan: [book], records: []).first)
        #expect(saved.metadataRead)
        #expect(saved.author == "W, X" && saved.publisher == "P" && saved.metadataTitle == "T")
        #expect(saved.authors == ["W", "X"])
        // The file's series wins over the one worked out from the file name.
        #expect(saved.series == "From File")

        book.modified = Date(timeIntervalSince1970: 5_000)
        #expect(try index.apply(scan: [book], records: []).first?.metadataRead == false)
    }

    @Test func indexShowsResetBooksAsNeverOpened() throws {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/r.cbz"), relativePath: "r.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        var record = BookRecord(bookId: StableID.book(path: "r.cbz"), file: .init(path: "r.cbz", size: 5, modified: nil))
        let t0 = Date(timeIntervalSince1970: 1_000)
        record.progress["other"] = .init(page: 19, pageCount: 20, finished: true, updatedAt: t0)
        let read = try #require(try index.apply(scan: [scanned], records: [record]).first)
        #expect(read.status == .read)

        // Marked unread on another device; its older entry comes back in a merge.
        var reset = record
        reset.resetProgress(at: t0.addingTimeInterval(5))
        let merged = reset.merged(with: record)
        let book = try #require(try index.apply(scan: [scanned], records: [merged]).first)
        #expect(book.status == .unread)
        #expect(book.progressFraction == nil)
        #expect(book.lastReadAt == nil)
        // And it stays that way on the next scan.
        #expect(try index.apply(scan: [scanned], records: [merged]).first?.status == .unread)
    }

    @Test func indexTakesAFinishThatAStalePositionCameAfter() throws {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/s.cbz"), relativePath: "s.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        let t0 = Date(timeIntervalSince1970: 1_000)
        var phone = BookRecord(bookId: StableID.book(path: "s.cbz"), file: .init(path: "s.cbz", size: 5, modified: nil))
        phone.progress["iphone"] = .init(page: 15, pageCount: 20, finished: false, updatedAt: t0)
        var ipad = phone
        ipad.setProgress(device: "ipad", page: 19, pageCount: 20, finished: true, at: t0.addingTimeInterval(100))
        // The phone reopens at its old page (this row has its date), then the iPad's copy arrives.
        phone.setProgress(device: "iphone", page: 15, pageCount: 20, finished: false, at: t0.addingTimeInterval(200))
        #expect(try index.apply(scan: [scanned], records: [phone]).first?.status == .reading)
        let book = try #require(try index.apply(scan: [scanned], records: [phone.merged(with: ipad)]).first)
        #expect(book.status == .read)
        #expect(book.currentPage == 19)
        #expect(try index.apply(scan: [scanned], records: [phone.merged(with: ipad)]).first?.status == .read)
    }

    @Test func indexStoresPageBookmarks() throws {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/p.cbz"), relativePath: "p.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        let first = try #require(try index.apply(scan: [scanned], records: []).first)
        #expect(first.pageBookmarks.isEmpty)
        #expect(!first.hasBookmarks)

        try index.setPageBookmarks([4, 11], bookId: first.id)
        let stored = try #require(try index.book(id: first.id))
        #expect(stored.pageBookmarks == [4, 11])
        #expect(stored.hasBookmarks)

        var record = BookRecord(bookId: first.id, file: .init(path: "p.cbz", size: 5, modified: nil))
        record.pageBookmarks = .init(pages: [2])
        #expect(try index.apply(scan: [scanned], records: [record]).first?.pageBookmarks == [2])
    }

    /// A database that already ran every other branch's updates (v3, v4, tags) still opens
    /// and gets the page bookmarks column.
    @Test func pageBookmarksMigrationRunsAfterOtherBranches() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".sqlite")
        do {
            let first = try LibraryIndex(url: url)
            try first.db.write { db in
                try db.execute(sql: "DELETE FROM grdb_migrations WHERE identifier = 'page-bookmarks-54'")
            }
        }
        // Reopening runs the migration again over a table that already has the column.
        let index = try LibraryIndex(url: url)
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/m.cbz"), relativePath: "m.cbz", format: .zip, size: 5, modified: nil, isDownloaded: true)
        #expect(try index.apply(scan: [scanned], records: []).count == 1)
    }
}

@Suite struct FilterMatchingTests {
    func book(_ title: String) throws -> Book {
        let index = try LibraryIndex()
        let scanned = ScannedBook(url: URL(fileURLWithPath: "/lib/\(title).cbz"), relativePath: "\(title).cbz", format: .zip, size: 10, modified: nil, isDownloaded: true)
        return try #require(try index.apply(scan: [scanned], records: []).first)
    }

    @Test func rulesMatchBooks() throws {
        var aria = try book("[天野こずえ] ARIA 第07巻")
        aria.rating = 4
        aria.tags = ["To Read"]
        aria.favorite = true
        let now = Date()
        func passes(_ rule: LibraryFilter.Rule) -> Bool { rule.matches(aria, now: now) }
        #expect(passes(.init(.author, .contains, ["こずえ"])))
        // Katakana and hiragana count as the same.
        #expect(passes(.init(.author, .contains, ["コズエ"])))
        #expect(passes(.init(.series, .is, ["aria"])))
        #expect(!passes(.init(.series, .isNot, ["ARIA"])))
        #expect(passes(.init(.tag, .isAnyOf, ["to read", "other"])))
        #expect(!passes(.init(.tag, .isAllOf, ["to read", "other"])))
        #expect(passes(.init(.status, .isAnyOf, ["unread"])))
        #expect(passes(.init(.favorite, .isTrue)))
        #expect(passes(.init(.rating, .between, ["3", "5"])))
        #expect(!passes(.init(.rating, .atMost, ["0"])))
        #expect(passes(.init(.added, .inLast, ["1"])))
        #expect(passes(.init(.lastRead, .isNotSet)))
        #expect(passes(.init(.format, .isAnyOf, ["zip"])))

        let any = LibraryFilter(match: .any, rules: [.init(.favorite, .isFalse), .init(.rating, .atLeast, ["4"])])
        #expect(any.matches(aria, matchesText: { _ in true }))
        let all = LibraryFilter(match: .all, rules: [.init(.favorite, .isFalse), .init(.rating, .atLeast, ["4"])])
        #expect(!all.matches(aria, matchesText: { _ in true }))
        // Plain words are the caller's to match.
        #expect(!LibraryFilter(text: "zzz").matches(aria, matchesText: { _ in false }))
    }
}

/// Series, author and publisher order (`BookOrderKeys`): the same order as comparing the
/// strings directly, which it replaced, and how much faster it is on a big library.
@Suite struct BookOrderTests {
    static func books(count: Int) -> [Book] {
        let series = ["ARIA", "進撃の巨人", "よつばと！", "One Piece", "Saga", "The Walking Dead", "monster", "Monster"]
        return (0..<count).map { i in
            let name = series[i % series.count]
            let number = i % 7 == 0 ? nil : "\(i / series.count % 40 + 1)"
            let title = "\(name) \(number.map { "v\($0)" } ?? "Extra \(i)")"
            return Book(id: "b\(i)", relativePath: "\(name)/\(title).cbz", title: title, folder: name, format: .zip, size: nil, modified: nil,
                        isDownloaded: true, isMissing: false, addedAt: Date(), pageCount: nil, currentPage: nil,
                        finished: false, lastReadAt: nil, direction: nil, favorite: false, bookmarked: false,
                        series: name, number: number)
        }
    }

    /// The comparisons as they were, making keys for each comparison.
    static func oldReadingOrder(_ a: Book, _ b: Book) -> Bool {
        if let x = a.number, let y = b.number, x != y { return x.naturalLess(than: y) }
        return a.title.naturalLess(than: b.title)
    }

    static func oldBySeries(_ a: Book, _ b: Book) -> Bool {
        if a.series.caseInsensitiveCompare(b.series) != .orderedSame { return a.series.naturalLess(than: b.series) }
        return oldReadingOrder(a, b)
    }

    @Test func sameOrderAsBefore() {
        let books = Self.books(count: 600).shuffled()
        #expect(books.sortedInReadingOrder().map(\.id) == books.sorted(by: Self.oldReadingOrder).map(\.id))
        #expect(books.sortedBySeries().map(\.id) == books.sorted(by: Self.oldBySeries).map(\.id))
        let keys = NaturalSortKeys()
        #expect(books.sortedBySeries(keys: keys).map(\.id) == books.sorted(by: Self.oldBySeries).map(\.id))
        #expect(books.sortedBySeries(keys: keys).map(\.id) == books.sorted(by: Self.oldBySeries).map(\.id))
    }

    /// Like the Authors view's "Unknown" group in a library whose books mostly have no author.
    @Test func timeSortingABigLibrary() {
        let books = Self.books(count: 4_600).shuffled()
        let clock = ContinuousClock()
        let old = clock.measure { _ = books.sorted(by: Self.oldBySeries) }
        let new = clock.measure { _ = books.sortedBySeries() }
        let keys = NaturalSortKeys()
        _ = books.sortedBySeries(keys: keys)
        let cached = clock.measure { _ = books.sortedBySeries(keys: keys) }
        print("PERF sort 4,600 books by series: before \(old), now \(new), with kept keys \(cached)")
    }
}
