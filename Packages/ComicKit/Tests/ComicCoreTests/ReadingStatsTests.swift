@testable import ComicCore
import Foundation
import Testing

/// Reading history files and the stats worked out from them (#181).
@Suite struct ReadingStatsTests {
    private static var calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        calendar.firstWeekday = 1
        return calendar
    }()

    private func date(_ year: Int, _ month: Int, _ day: Int, _ hour: Int = 12) -> Date {
        Self.calendar.date(from: DateComponents(year: year, month: month, day: day, hour: hour))!
    }

    private func session(_ start: Date, minutes: Int = 10, pages: Int = 20, book: String = "A", series: String? = "Saga",
                         finished: Bool = false, device: String = "ipad-1") -> ReadingSession {
        ReadingSession(libraryId: "L", bookId: book, title: "\(book).cbz", series: series, number: "1", start: start,
                       end: start.addingTimeInterval(Double(minutes * 60)), seconds: minutes * 60, pages: pages,
                       finished: finished, device: device)
    }

    private func tempDir() -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("history-\(UUID().uuidString)", isDirectory: true)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        return url
    }

    @Test func daysAndTotals() {
        let stats = ReadingStats(sessions: [
            session(date(2026, 12, 14, 9), minutes: 10, pages: 30),
            session(date(2026, 12, 14, 21), minutes: 20, pages: 40, book: "B", finished: true),
            session(date(2026, 12, 15), minutes: 5, pages: 8),
        ], calendar: Self.calendar, now: date(2026, 12, 15, 18))
        #expect(stats.day(date(2026, 12, 14)).pages == 70)
        #expect(stats.day(date(2026, 12, 14)).minutes == 30)
        #expect(stats.day(date(2026, 12, 14)).finished == 1)
        #expect(stats.today.pages == 8)
        let all = stats.allTime
        #expect(all.books == 2)
        #expect(all.daysRead == 2)
        #expect(all.finished == 1)
        #expect(all.longestSession == 20 * 60)
        #expect(stats.lastDays(3).map(\.pages) == [0, 70, 8])
    }

    @Test func streaks() {
        let sessions = [1, 2, 3, 6, 7, 8, 9, 14].map { session(date(2026, 12, $0)) }
        // Today is the 15th: the streak ending yesterday is still going.
        var stats = ReadingStats(sessions: sessions, calendar: Self.calendar, now: date(2026, 12, 15))
        #expect(stats.longestStreak?.days == 4)
        #expect(stats.currentStreak?.days == 1)
        stats = ReadingStats(sessions: sessions, calendar: Self.calendar, now: date(2026, 12, 16))
        #expect(stats.currentStreak == nil)
        // A run across New Year counts only its days inside the year.
        let newYear = ReadingStats(sessions: [30, 31].map { session(date(2025, 12, $0)) } + [1, 2, 3].map { session(date(2026, 1, $0)) },
                                   calendar: Self.calendar, now: date(2026, 2, 1))
        #expect(newYear.longestStreak?.days == 5)
        #expect(newYear.longestStreak(in: newYear.interval(year: 2026)) == 3)
        #expect(newYear.longestStreak(in: newYear.interval(year: 2025)) == 2)
        // A few seconds without a page doesn't keep a streak.
        let glance = ReadingStats(sessions: [session(date(2026, 12, 1), minutes: 0, pages: 0)], calendar: Self.calendar)
        #expect(glance.streaks.isEmpty)
    }

    @Test func monthsAndBreakdowns() {
        let stats = ReadingStats(sessions: [
            session(date(2026, 1, 5, 8), minutes: 30, finished: true),
            session(date(2026, 1, 20, 22), minutes: 10, book: "B", series: "Bone", finished: true),
            session(date(2026, 3, 3, 22), minutes: 60, book: "C", series: "Bone", finished: true, device: "iphone-2"),
            session(date(2025, 3, 2, 22), minutes: 60, book: "D", finished: true),
        ], calendar: Self.calendar, now: date(2026, 6, 1))
        #expect(stats.finishedPerMonth(year: 2026) == [2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0])
        #expect(stats.years == [2026, 2025])
        let year = stats.interval(year: 2026)
        let series = stats.topSeries(in: year)
        #expect(series.map(\.name) == ["Bone", "Saga"])
        #expect(series.first?.books == 2)
        #expect(stats.hours(in: year)[22] == 70 * 60)
        #expect(stats.devices(in: year).first?.device == "iphone-2")
        // 5 January 2026 is a Monday: index 1 with Sunday first.
        #expect(stats.weekdays(in: year)[1] == 30 * 60)
        let review = stats.review(year: 2026)
        #expect(review.totals.finished == 3)
        #expect(review.bestMonth == 3)
        #expect(review.finished.map(\.bookId) == ["A", "B", "C"])
        #expect(review.bestHour == 22)
    }

    @Test func authorsFollowTheBookNow() {
        var a = session(date(2026, 3, 1), minutes: 30, book: "A")
        a.authors = nil
        var b = session(date(2026, 3, 2), minutes: 20, book: "B")
        b.authors = ["Mira Okada", "Theo Lind"]
        let c = session(date(2026, 3, 3), minutes: 5, book: "C")
        let sessions = [a, b, c]
        // Read with no author: Unknown.
        var stats = ReadingStats(sessions: sessions, calendar: Self.calendar, now: date(2026, 6, 1))
        var top = stats.topAuthors(in: stats.interval(year: 2026))
        #expect(top.map(\.name) == [ReadingStats.unknownAuthor, "Mira Okada", "Theo Lind"])
        #expect(top.first?.books == 2)
        #expect(stats.review(year: 2026).topAuthor?.name == "Mira Okada")
        // An author added to A since: A counts for her now, and Unknown has only C.
        stats = ReadingStats(sessions: sessions, authors: ["L/A": ["mira okada "]], calendar: Self.calendar, now: date(2026, 6, 1))
        top = stats.topAuthors(in: stats.interval(year: 2026))
        #expect(top.first?.seconds == 50 * 60)
        #expect(top.first?.books == 2)
        #expect(top.last?.name == ReadingStats.unknownAuthor)
        #expect(top.last?.seconds == 5 * 60)
    }

    @Test func heatmap() {
        let stats = ReadingStats(sessions: [session(date(2026, 1, 1), pages: 5), session(date(2026, 7, 4), pages: 50)],
                                 calendar: Self.calendar, now: date(2026, 12, 31))
        let weeks = stats.heatmapWeeks(year: 2026)
        // 1 January 2026 is a Thursday: four empty cells before it.
        #expect(weeks.first?.prefix(4).allSatisfy { $0 == nil } == true)
        #expect(weeks.first?[4]?.pages == 5)
        #expect(weeks.flatMap { $0 }.compactMap { $0 }.count == 365)
        #expect(weeks.allSatisfy { $0.count == 7 })
        let limits = stats.heatmapLevels(year: 2026) { $0.pages }
        #expect(ReadingStats.level(0, limits: limits) == 0)
        #expect(ReadingStats.level(5, limits: limits) == 1)
        #expect(ReadingStats.level(50, limits: limits) == 4)
    }

    @Test func storeKeepsEachDeviceApart() throws {
        let root = tempDir()
        let store = ReadingHistoryStore(dataRoot: root)
        var first = session(date(2026, 12, 1), minutes: 5)
        try store.save(first, device: "ipad-1", deviceName: "Zach's iPad")
        // Saved again as it goes on: replaces the first copy.
        first.seconds = 600
        first.end = first.start.addingTimeInterval(600)
        try store.save(first, device: "ipad-1", deviceName: "Zach's iPad")
        try store.save(session(date(2026, 11, 30)), device: "ipad-1", deviceName: nil)
        try store.save(session(date(2026, 12, 2)), device: "iphone-2", deviceName: "iPhone")

        #expect(FileManager.default.fileExists(atPath: root.appendingPathComponent("History/ipad-1/2026-12.json").path))
        #expect(FileManager.default.fileExists(atPath: root.appendingPathComponent("History/ipad-1/2026-11.json").path))
        let loaded = store.load()
        #expect(loaded.sessions.count == 3)
        #expect(loaded.sessions.first { $0.id == first.id }?.seconds == 600)
        #expect(Set(loaded.sessions.map(\.device)) == ["ipad-1", "iphone-2"])
        #expect(loaded.deviceNames["ipad-1"] == "Zach's iPad")
    }

    @Test func deletedSessionsLeaveEveryDevice() throws {
        let root = tempDir()
        let store = ReadingHistoryStore(dataRoot: root)
        let mine = session(date(2026, 12, 1)), theirs = session(date(2026, 11, 2)), kept = session(date(2026, 12, 3))
        try store.save(mine, device: "ipad-1", deviceName: nil)
        try store.save(kept, device: "ipad-1", deviceName: nil)
        try store.save(theirs, device: "iphone-2", deviceName: nil)
        // Deleted on the iPad, the iPhone's session too, without touching the iPhone's file.
        try store.delete([mine.id, theirs.id], device: "ipad-1", deviceName: nil, at: date(2026, 12, 16))
        #expect(store.load().sessions.map(\.id) == [kept.id])
        let iphoneFile = root.appendingPathComponent("History/iphone-2/2026-11.json")
        let data = try Data(contentsOf: iphoneFile)
        #expect(try RecordCoding.decoder().decode(ReadingHistoryFile.self, from: data).sessions.count == 1)
        // A merge keeps both copies' deletions.
        let a = ReadingHistoryFile(device: "d", deviceName: nil, deleted: ["x"])
        let b = ReadingHistoryFile(device: "d", deviceName: nil, deleted: ["y"])
        #expect(a.merged(with: b).deleted == ["x", "y"])
    }

    @Test func backupCarriesHistory() throws {
        let root = tempDir()
        _ = try RecordStore.open(dataRoot: root, folderName: "Comics")
        let store = ReadingHistoryStore(dataRoot: root)
        let before = session(date(2026, 12, 1))
        try store.save(before, device: "ipad-1", deviceName: nil)
        let folder = tempDir().appendingPathComponent("Backup", isDirectory: true)
        try DataBackup.make(dataRoot: root, into: folder, settings: nil, automatic: false, device: "iPad")
        #expect(FileManager.default.fileExists(atPath: folder.appendingPathComponent("History/ipad-1/2026-12.json").path))

        // Lost, and one more read since: the restore brings the old one back and keeps the new.
        try FileManager.default.removeItem(at: root.appendingPathComponent("History"))
        let after = session(date(2026, 12, 3))
        try store.save(after, device: "ipad-1", deviceName: nil)
        _ = try DataBackup.restore(from: folder, into: root)
        #expect(Set(store.load().sessions.map(\.id)) == [before.id, after.id])
    }
}
