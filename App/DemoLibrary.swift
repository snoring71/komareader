import ComicCore
import UIKit

/// A generated sample library used for UI tests and screenshots (launch with `-demo`).
/// Add `-demoCount 10000` for that many extra small books, to test the grid at scale.
enum DemoLibrary {
    static let dataRoot = FileManager.default.temporaryDirectory.appendingPathComponent("DemoData", isDirectory: true)

    static func make(extraBooks: Int = 0) -> URL {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("DemoLibrary", isDirectory: true)
        try? FileManager.default.removeItem(at: root)
        try? FileManager.default.removeItem(at: dataRoot)
        let series: [(String, Int, UIColor)] = [
            ("Starfall", 4, .systemIndigo), ("Harbor Lights", 3, .systemTeal),
            ("Night Market", 3, .systemOrange), ("Paper Moon", 2, .systemPink),
        ]
        for (name, volumes, color) in series {
            for volume in 1...volumes {
                let folder = root.appendingPathComponent(name).appendingPathComponent("\(name) \(volume)")
                try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                if let xml = comicInfo(series: name, volume: volume, of: volumes) {
                    try? Data(xml.utf8).write(to: folder.appendingPathComponent("ComicInfo.xml"))
                }
                for page in 1...8 {
                    let wide = page == 6
                    let image = render(title: page == 1 ? "\(name)\nVol. \(volume)" : "\(page)", color: color, wide: wide, cover: page == 1)
                    try? image.jpegData(compressionQuality: 0.8)?.write(to: folder.appendingPathComponent(String(format: "%03d.jpg", page)))
                }
            }
        }
        makeMany(extraBooks, in: root.appendingPathComponent("More", isDirectory: true))
        seedOtherDevices(folderName: root.lastPathComponent)
        seedHistory(folderName: root.lastPathComponent)
        return root
    }

    /// ComicInfo.xml for some demo series, so Book Info, the authors and the editor have data (#75).
    private static func comicInfo(series: String, volume: Int, of count: Int) -> String? {
        switch series {
        case "Starfall":
            return """
            <ComicInfo><Series>Starfall</Series><Number>\(volume)</Number><Count>\(count)</Count>
            <Writer>Mira Okada</Writer><Penciller>Theo Lind</Penciller><Publisher>Lantern Press</Publisher>
            <Year>\(2018 + volume)</Year><Month>3</Month><Genre>Science Fiction, Adventure</Genre>
            <Summary>A courier crosses a falling city to deliver one last letter.</Summary><LanguageISO>en</LanguageISO></ComicInfo>
            """
        case "Paper Moon":
            return """
            <ComicInfo><Series>Paper Moon</Series><Number>\(volume)</Number><Writer>Aoi Mori</Writer>
            <Publisher>Kumo Books</Publisher><Year>2021</Year><Manga>YesAndRightToLeft</Manga><LanguageISO>ja</LanguageISO></ComicInfo>
            """
        default:
            return nil
        }
    }

    /// Small two-page books, ten to a series, written from a few pre-rendered pages.
    private static func makeMany(_ count: Int, in folder: URL) {
        guard count > 0 else { return }
        let colors: [UIColor] = [.systemRed, .systemGreen, .systemBlue, .systemPurple, .systemBrown, .systemMint]
        let pages = colors.map { color in
            (render(title: "Demo", color: color, wide: false, cover: true).jpegData(compressionQuality: 0.6) ?? Data(),
             render(title: "2", color: color, wide: false, cover: false).jpegData(compressionQuality: 0.6) ?? Data())
        }
        for index in 0..<count {
            let series = index / 10 + 1
            let book = folder.appendingPathComponent("Series \(series)").appendingPathComponent("Series \(series) \(index % 10 + 1)")
            try? FileManager.default.createDirectory(at: book, withIntermediateDirectories: true)
            let (cover, page) = pages[series % pages.count]
            try? cover.write(to: book.appendingPathComponent("001.jpg"))
            try? page.write(to: book.appendingPathComponent("002.jpg"))
        }
    }

    /// Positions from "other devices" for Harbor Lights 1: the iPhone opened it last at page 3,
    /// but the Mac had read on to page 6, so the reader offers to jump there.
    private static func seedOtherDevices(folderName: String) {
        guard let store = try? RecordStore.open(dataRoot: dataRoot, folderName: folderName) else { return }
        let path = "Harbor Lights/Harbor Lights 1"
        var record = BookRecord(bookId: StableID.book(path: path), file: .init(path: path, size: nil, modified: nil))
        record.progress["mac-demo"] = .init(page: 5, pageCount: 8, finished: false, updatedAt: Date().addingTimeInterval(-86_400))
        record.progress["iphone-demo"] = .init(page: 2, pageCount: 8, finished: false, updatedAt: Date().addingTimeInterval(-3_600))
        try? store.write(record)
        // A couple of tags, so the sidebar's Tags section shows.
        for (path, tags) in [("Starfall/Starfall 1", ["Sci-Fi", "Favorites of 2026"]), ("Starfall/Starfall 2", ["Sci-Fi"]), ("Paper Moon/Paper Moon 1", ["Slice of Life"])] {
            var tagged = BookRecord(bookId: StableID.book(path: path), file: .init(path: path, size: nil, modified: nil))
            tagged.tags = .init(value: tags)
            try? store.write(tagged)
        }
    }

    /// Some months of reading on two other devices, so the stats screen has something to show
    /// (#181). The same every run: the numbers come from a fixed sequence, not chance.
    private static func seedHistory(folderName: String) {
        guard let store = try? RecordStore.open(dataRoot: dataRoot, folderName: folderName) else { return }
        let history = ReadingHistoryStore(dataRoot: dataRoot)
        let books: [(series: String, volume: Int)] = [
            ("Starfall", 1), ("Starfall", 2), ("Starfall", 3), ("Harbor Lights", 1), ("Harbor Lights", 2),
            ("Night Market", 1), ("Night Market", 2), ("Paper Moon", 1),
        ]
        let calendar = Calendar.current
        let today = calendar.startOfDay(for: Date())
        var seed: UInt64 = 181
        func next(_ range: Int) -> Int {
            seed = seed &* 6364136223846793005 &+ 1442695040888963407
            return Int((seed >> 33) % UInt64(max(1, range)))
        }
        var files: [URL: ReadingHistoryFile] = [:]
        var bookIndex = 0
        // From about seven months ago up to yesterday, so today starts empty.
        for back in stride(from: 210, through: 1, by: -1) {
            // Gaps now and then, and a run of days in a row toward the end for a streak.
            if back > 9, next(10) < 4 { continue }
            guard let day = calendar.date(byAdding: .day, value: -back, to: today) else { continue }
            let sessions = 1 + next(2)
            for part in 0..<sessions {
                let book = books[bookIndex % books.count]
                let hour = part == 0 ? 20 + next(3) : 7 + next(4)
                guard let start = calendar.date(bySettingHour: hour, minute: next(60), second: 0, of: day) else { continue }
                let minutes = 8 + next(40)
                let pages = min(8, 2 + minutes / 6)
                let finished = next(3) == 0
                if finished { bookIndex += 1 }
                let device = back % 3 == 0 ? "mac-demo" : "iphone-demo"
                let path = "\(book.series)/\(book.series) \(book.volume)"
                let session = ReadingSession(id: "demo-\(back)-\(part)", libraryId: store.info.libraryId,
                                             bookId: StableID.book(path: path), title: "\(book.series) \(book.volume)",
                                             series: book.series, number: String(book.volume), start: start,
                                             end: start.addingTimeInterval(Double(minutes * 60)), seconds: minutes * 60,
                                             pages: pages, fromPage: 0, toPage: pages - 1, pageCount: 8, finished: finished)
                let url = history.fileURL(device: device, for: start)
                var file = files[url] ?? ReadingHistoryFile(device: device, deviceName: device == "mac-demo" ? "Mac" : "iPhone")
                file.upsert(session)
                files[url] = file
            }
        }
        let encoder = RecordCoding.encoder()
        for (url, file) in files {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? encoder.encode(file).write(to: url, options: .atomic)
        }
    }

    private static func render(title: String, color: UIColor, wide: Bool, cover: Bool) -> UIImage {
        let size = CGSize(width: wide ? 1600 : 800, height: 1200)
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        return UIGraphicsImageRenderer(size: size, format: format).image { ctx in
            (cover ? color : UIColor(white: 0.97, alpha: 1)).setFill()
            ctx.fill(CGRect(origin: .zero, size: size))
            if !cover {
                // Simple panel grid.
                color.withAlphaComponent(0.25).setFill()
                let inset: CGFloat = 40, gap: CGFloat = 24
                let w = (size.width - inset * 2 - gap) / 2, h = (size.height - inset * 2 - gap * 2) / 3
                for row in 0..<3 {
                    for col in 0..<2 where !(row == 1 && col == 1) {
                        let rect = CGRect(x: inset + CGFloat(col) * (w + gap), y: inset + CGFloat(row) * (h + gap),
                                          width: row == 1 ? w * 2 + gap : w, height: h)
                        UIBezierPath(roundedRect: rect, cornerRadius: 12).fill()
                    }
                }
            }
            let style = NSMutableParagraphStyle()
            style.alignment = .center
            let attributes: [NSAttributedString.Key: Any] = [
                .font: UIFont.systemFont(ofSize: cover ? 110 : 160, weight: .heavy),
                .foregroundColor: cover ? UIColor.white : color,
                .paragraphStyle: style,
            ]
            let text = NSAttributedString(string: title, attributes: attributes)
            let bounds = text.boundingRect(with: size, options: [.usesLineFragmentOrigin], context: nil)
            text.draw(in: CGRect(x: 0, y: (size.height - bounds.height) / 2, width: size.width, height: bounds.height))
        }
    }
}
