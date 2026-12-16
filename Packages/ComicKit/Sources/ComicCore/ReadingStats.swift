import Foundation

/// Totals worked out from reading sessions (#181): per day, streaks, months, years, and the
/// breakdowns the stats screen shows. Days are the calendar's days, where the session started.
public struct ReadingStats: Sendable {
    /// One day's reading.
    public struct Day: Equatable, Sendable {
        public var date: Date
        public var seconds = 0
        public var pages = 0
        public var sessions = 0
        public var finished = 0

        public init(date: Date) { self.date = date }

        public var minutes: Int { seconds / 60 }
        /// Counts toward a streak.
        public var isReadingDay: Bool { sessions > 0 && (pages > 0 || seconds >= 60) }
    }

    /// What was read in a stretch of time.
    public struct Totals: Equatable, Sendable {
        public var seconds = 0
        public var pages = 0
        public var sessions = 0
        public var finished = 0
        /// Different books opened.
        public var books = 0
        public var daysRead = 0
        public var longestSession = 0

        public init() {}

        /// Pages an hour, when there was enough reading to say.
        public var pagesPerHour: Double? {
            seconds >= 300 ? Double(pages) / (Double(seconds) / 3600) : nil
        }
        public var averageSession: Int { sessions == 0 ? 0 : seconds / sessions }
    }

    /// One book's or one series' share.
    public struct Share: Identifiable, Equatable, Sendable {
        /// The series name, or the book's key.
        public var id: String
        public var name: String
        public var seconds = 0
        public var pages = 0
        public var books = 0
        public var finished = 0
        /// The newest session, for its cover and title.
        public var latest: ReadingSession
    }

    /// A streak of days in a row.
    public struct Streak: Equatable, Sendable {
        public var start: Date
        public var end: Date
        public var days: Int
    }

    public let sessions: [ReadingSession]
    /// The authors of each book now (by `ReadingSession.bookKey`), where known.
    public let authors: [String: [String]]
    public let calendar: Calendar
    public let now: Date
    /// Reading per day, by the start of the day.
    public let days: [Date: Day]
    /// Every streak, oldest first.
    public let streaks: [Streak]

    /// The name the stats give books with no author.
    public static let unknownAuthor = "Unknown"
    /// Its share's id, which no author's name can have.
    public static let unknownAuthorKey = "\u{0}unknown"

    public init(sessions: [ReadingSession], authors: [String: [String]] = [:], calendar: Calendar = .current, now: Date = Date()) {
        self.sessions = sessions.sorted { $0.start < $1.start }
        self.authors = authors
        self.calendar = calendar
        self.now = now
        var days: [Date: Day] = [:]
        for session in self.sessions {
            let date = calendar.startOfDay(for: session.start)
            var day = days[date] ?? Day(date: date)
            day.seconds += session.seconds
            day.pages += session.pages
            day.sessions += 1
            if session.finished { day.finished += 1 }
            days[date] = day
        }
        self.days = days
        var streaks: [Streak] = []
        for date in days.values.filter(\.isReadingDay).map(\.date).sorted() {
            if var last = streaks.last, let next = calendar.date(byAdding: .day, value: 1, to: last.end),
               calendar.isDate(next, inSameDayAs: date) {
                last.end = date
                last.days += 1
                streaks[streaks.count - 1] = last
            } else {
                streaks.append(Streak(start: date, end: date, days: 1))
            }
        }
        self.streaks = streaks
    }

    public var isEmpty: Bool { sessions.isEmpty }

    public func day(_ date: Date) -> Day {
        let start = calendar.startOfDay(for: date)
        return days[start] ?? Day(date: start)
    }

    public var today: Day { day(now) }

    // MARK: Streaks

    /// The streak still going: it ends today, or yesterday when today has no reading yet.
    public var currentStreak: Streak? {
        guard let last = streaks.last else { return nil }
        let today = calendar.startOfDay(for: now)
        guard let yesterday = calendar.date(byAdding: .day, value: -1, to: today) else { return nil }
        return last.end >= yesterday ? last : nil
    }

    public var longestStreak: Streak? {
        streaks.max { $0.days != $1.days ? $0.days < $1.days : $0.end < $1.end }
    }

    /// The longest run of days in a row inside `interval`.
    public func longestStreak(in interval: DateInterval) -> Int {
        var best = 0
        for streak in streaks where streak.end >= interval.start && streak.start < interval.end {
            let start = max(streak.start, calendar.startOfDay(for: interval.start))
            let end = min(streak.end, interval.end.addingTimeInterval(-1))
            let days = (calendar.dateComponents([.day], from: start, to: calendar.startOfDay(for: end)).day ?? 0) + 1
            best = max(best, days)
        }
        return best
    }

    // MARK: Totals

    public func sessions(in interval: DateInterval) -> [ReadingSession] {
        sessions.filter { $0.start >= interval.start && $0.start < interval.end }
    }

    public func totals(in interval: DateInterval) -> Totals {
        Self.totals(of: sessions(in: interval), calendar: calendar)
    }

    public var allTime: Totals { Self.totals(of: sessions, calendar: calendar) }

    static func totals(of sessions: [ReadingSession], calendar: Calendar) -> Totals {
        var totals = Totals()
        var books = Set<String>()
        var days = Set<Date>()
        for session in sessions {
            totals.seconds += session.seconds
            totals.pages += session.pages
            totals.sessions += 1
            if session.finished { totals.finished += 1 }
            totals.longestSession = max(totals.longestSession, session.seconds)
            books.insert(session.bookKey)
            days.insert(calendar.startOfDay(for: session.start))
        }
        totals.books = books.count
        totals.daysRead = days.count
        return totals
    }

    /// The day `count - 1` days before today through today, oldest first.
    public func lastDays(_ count: Int) -> [Day] {
        let today = calendar.startOfDay(for: now)
        return (0..<max(0, count)).reversed().compactMap { back in
            calendar.date(byAdding: .day, value: -back, to: today).map { day($0) }
        }
    }

    // MARK: Calendar periods

    public func interval(year: Int) -> DateInterval {
        let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)) ?? now
        let end = calendar.date(byAdding: .year, value: 1, to: start) ?? now
        return DateInterval(start: start, end: end)
    }

    public func interval(year: Int, month: Int) -> DateInterval {
        let start = calendar.date(from: DateComponents(year: year, month: month, day: 1)) ?? now
        let end = calendar.date(byAdding: .month, value: 1, to: start) ?? now
        return DateInterval(start: start, end: end)
    }

    public var currentYear: Int { calendar.component(.year, from: now) }

    /// Years with any reading, newest first, always including this one.
    public var years: [Int] {
        var years = Set(sessions.map { calendar.component(.year, from: $0.start) })
        years.insert(currentYear)
        return years.sorted(by: >)
    }

    /// Books finished in each month of `year` (12 values).
    public func finishedPerMonth(year: Int) -> [Int] {
        var counts = Array(repeating: 0, count: 12)
        for session in sessions(in: interval(year: year)) where session.finished {
            counts[calendar.component(.month, from: session.start) - 1] += 1
        }
        return counts
    }

    /// Totals for each month of `year` (12 values).
    public func months(year: Int) -> [Totals] {
        (1...12).map { totals(in: interval(year: year, month: $0)) }
    }

    /// The sessions in which books were finished, newest first.
    public func finishedBooks(in interval: DateInterval) -> [ReadingSession] {
        sessions(in: interval).filter(\.finished).reversed()
    }

    // MARK: When

    /// Seconds read by the hour the session started (24 values, midnight first).
    public func hours(in interval: DateInterval) -> [Int] {
        var hours = Array(repeating: 0, count: 24)
        for session in sessions(in: interval) {
            hours[calendar.component(.hour, from: session.start)] += session.seconds
        }
        return hours
    }

    /// Seconds read on each day of the week (7 values, in the calendar's order starting from
    /// its first weekday).
    public func weekdays(in interval: DateInterval) -> [Int] {
        var weekdays = Array(repeating: 0, count: 7)
        for session in sessions(in: interval) {
            let weekday = calendar.component(.weekday, from: session.start)
            weekdays[(weekday - calendar.firstWeekday + 7) % 7] += session.seconds
        }
        return weekdays
    }

    /// Short weekday names in the order `weekdays` uses.
    public var weekdaySymbols: [String] {
        let symbols = calendar.shortWeekdaySymbols
        return (0..<7).map { symbols[(calendar.firstWeekday - 1 + $0) % 7] }
    }

    // MARK: What

    /// The series read most (by time), most first.
    public func topSeries(in interval: DateInterval, limit: Int = 10) -> [Share] {
        Self.shares(sessions(in: interval), limit: limit) { $0.seriesName.lowercased() } name: { $0.seriesName }
    }

    /// The books read most (by time), most first.
    public func topBooks(in interval: DateInterval, limit: Int = 10) -> [Share] {
        Self.shares(sessions(in: interval), limit: limit) { $0.bookKey } name: { $0.displayTitle }
    }

    /// A session's book's authors: as the library has them now, else as they were when it was
    /// read. Empty when neither knows.
    public func authors(of session: ReadingSession) -> [String] {
        let names = authors[session.bookKey] ?? session.authors ?? []
        var seen = Set<String>()
        return names.compactMap { name in
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            return !trimmed.isEmpty && seen.insert(trimmed.lowercased()).inserted ? trimmed : nil
        }
    }

    /// The authors read most (by time), most first. A book by two authors counts in full for
    /// each; books with no author are under `unknownAuthor`.
    public func topAuthors(in interval: DateInterval, limit: Int = 10) -> [Share] {
        var credited: [(key: String, name: String, session: ReadingSession)] = []
        for session in sessions(in: interval) {
            let names = authors(of: session)
            if names.isEmpty {
                credited.append((Self.unknownAuthorKey, Self.unknownAuthor, session))
            } else {
                for name in names { credited.append((name.lowercased(), name, session)) }
            }
        }
        var shares: [String: Share] = [:]
        var books: [String: Set<String>] = [:]
        for (key, name, session) in credited {
            var share = shares[key] ?? Share(id: key, name: name, latest: session)
            share.seconds += session.seconds
            share.pages += session.pages
            if session.finished { share.finished += 1 }
            // The spelling of the newest book read.
            if session.start >= share.latest.start { share.latest = session; share.name = name }
            books[key, default: []].insert(session.bookKey)
            share.books = books[key]?.count ?? 0
            shares[key] = share
        }
        return Array(shares.values.sorted { $0.seconds != $1.seconds ? $0.seconds > $1.seconds : $0.name < $1.name }.prefix(limit))
    }

    /// One device's reading.
    public struct DeviceShare: Identifiable, Equatable, Sendable {
        public var device: String
        public var seconds = 0
        public var pages = 0
        public var id: String { device }
    }

    /// Time and pages per device, most first.
    public func devices(in interval: DateInterval) -> [DeviceShare] {
        var result: [String: DeviceShare] = [:]
        for session in sessions(in: interval) {
            var share = result[session.device] ?? DeviceShare(device: session.device)
            share.seconds += session.seconds
            share.pages += session.pages
            result[session.device] = share
        }
        return result.values.sorted { $0.seconds != $1.seconds ? $0.seconds > $1.seconds : $0.device < $1.device }
    }

    private static func shares(_ sessions: [ReadingSession], limit: Int, key: (ReadingSession) -> String,
                               name: (ReadingSession) -> String) -> [Share] {
        var shares: [String: Share] = [:]
        var books: [String: Set<String>] = [:]
        for session in sessions {
            let id = key(session)
            var share = shares[id] ?? Share(id: id, name: name(session), latest: session)
            share.seconds += session.seconds
            share.pages += session.pages
            if session.finished { share.finished += 1 }
            if session.start >= share.latest.start { share.latest = session; share.name = name(session) }
            books[id, default: []].insert(session.bookKey)
            share.books = books[id]?.count ?? 0
            shares[id] = share
        }
        return Array(shares.values.sorted { $0.seconds != $1.seconds ? $0.seconds > $1.seconds : $0.name < $1.name }.prefix(limit))
    }

    // MARK: Year in review

    public struct YearReview: Equatable, Sendable {
        public var year: Int
        public var totals: Totals
        public var longestStreak: Int
        /// The month (1-12) with the most reading time, if any.
        public var bestMonth: Int?
        /// The day with the most pages.
        public var bestDay: Day?
        public var topSeries: [Share]
        /// The author read most, leaving out books with no author.
        public var topAuthor: Share?
        /// Books finished, in the order they were finished.
        public var finished: [ReadingSession]
        /// The weekday index (into `weekdaySymbols`) with the most reading.
        public var bestWeekday: Int?
        /// The hour (0-23) when most reading starts.
        public var bestHour: Int?
    }

    public func review(year: Int) -> YearReview {
        let range = interval(year: year)
        let months = months(year: year)
        let bestMonth = months.indices.max { months[$0].seconds < months[$1].seconds }.flatMap { months[$0].seconds > 0 ? $0 + 1 : nil }
        let bestDay = days.values.filter { range.contains($0.date) && $0.pages > 0 }
            .max { $0.pages != $1.pages ? $0.pages < $1.pages : $0.date > $1.date }
        let weekdays = weekdays(in: range), hours = hours(in: range)
        let bestWeekday = weekdays.indices.max { weekdays[$0] < weekdays[$1] }.flatMap { weekdays[$0] > 0 ? $0 : nil }
        let bestHour = hours.indices.max { hours[$0] < hours[$1] }.flatMap { hours[$0] > 0 ? $0 : nil }
        return YearReview(year: year, totals: totals(in: range), longestStreak: longestStreak(in: range),
                          bestMonth: bestMonth, bestDay: bestDay, topSeries: topSeries(in: range, limit: 3),
                          topAuthor: topAuthors(in: range, limit: 2).first { $0.id != Self.unknownAuthorKey },
                          finished: Array(finishedBooks(in: range).reversed()), bestWeekday: bestWeekday, bestHour: bestHour)
    }

    // MARK: Heatmap

    /// The weeks of `year` as columns of 7 days (the calendar's first weekday on top), padded
    /// with nil before 1 January and after 31 December.
    public func heatmapWeeks(year: Int) -> [[Day?]] {
        let range = interval(year: year)
        guard let lastDay = calendar.date(byAdding: .day, value: -1, to: range.end) else { return [] }
        let first = calendar.startOfDay(for: range.start)
        let lead = (calendar.component(.weekday, from: first) - calendar.firstWeekday + 7) % 7
        var cells: [Day?] = Array(repeating: nil, count: lead)
        var date = first
        while date <= lastDay {
            cells.append(day(date))
            guard let next = calendar.date(byAdding: .day, value: 1, to: date) else { break }
            date = next
        }
        while cells.count % 7 != 0 { cells.append(nil) }
        return stride(from: 0, to: cells.count, by: 7).map { Array(cells[$0..<$0 + 7]) }
    }

    /// Three limits for the heatmap's four shades: a day at or under the first gets the
    /// lightest shade, over the last the darkest. From the year's reading days, so a light reader's
    /// map is not all pale.
    public func heatmapLevels(year: Int, value: (Day) -> Int) -> [Int] {
        let range = interval(year: year)
        let values = days.values.filter { range.contains($0.date) }.map(value).filter { $0 > 0 }.sorted()
        guard !values.isEmpty else { return [1, 2, 3] }
        func at(_ fraction: Double) -> Int { values[min(values.count - 1, Int(Double(values.count - 1) * fraction))] }
        var levels = [at(0.25), at(0.5), at(0.75)]
        for i in 1..<levels.count where levels[i] <= levels[i - 1] { levels[i] = levels[i - 1] + 1 }
        return levels
    }

    /// The shade of a day: 0 (none) to 4 (most), from `heatmapLevels`.
    public static func level(_ value: Int, limits: [Int]) -> Int {
        guard value > 0 else { return 0 }
        return 1 + limits.filter { value > $0 }.count
    }
}
