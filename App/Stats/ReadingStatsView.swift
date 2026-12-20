import Charts
import ComicCore
import SwiftUI

/// The reading goals (#181), synced with the other settings ("readingGoals" group). 0 is off.
enum ReadingGoals {
    static let yearlyBooksKey = "stats.yearlyBooksGoal"
    static let dailyMinutesKey = "stats.dailyMinutesGoal"
}

/// What the heatmap and the daily chart count.
enum StatsMetric: String, CaseIterable, Identifiable {
    case pages, time
    var id: Self { self }
    var label: String { self == .pages ? "Pages" : "Time" }
    func value(_ day: ReadingStats.Day) -> Int { self == .pages ? day.pages : day.minutes }
    func text(_ value: Int) -> String { self == .pages ? "\(value) pages" : StatsFormat.minutes(value * 60) }
}

enum StatsFormat {
    /// "45 min", "2 h 5 min".
    static func minutes(_ seconds: Int) -> String {
        let minutes = seconds / 60
        if seconds > 0, minutes == 0 { return "<1 min" }
        if minutes < 60 { return "\(minutes) min" }
        return minutes % 60 == 0 ? "\(minutes / 60) h" : "\(minutes / 60) h \(minutes % 60) min"
    }

    /// Whole hours for big totals ("12 h"), minutes below an hour.
    static func hours(_ seconds: Int) -> String {
        seconds < 3600 ? minutes(seconds) : "\(Int((Double(seconds) / 3600).rounded())) h"
    }

    static func number(_ value: Int) -> String { value.formatted(.number) }

    static func days(_ count: Int) -> String { count == 1 ? "1 day" : "\(count) days" }

    static func books(_ count: Int) -> String { count == 1 ? "1 book" : "\(count) books" }

    static func hour(_ hour: Int) -> String {
        let date = Calendar.current.date(from: DateComponents(hour: hour)) ?? Date()
        return date.formatted(.dateTime.hour())
    }
}

/// Reading history and stats (#181), from the library's top bar: every library, every device.
struct ReadingStatsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    enum Tab: String, CaseIterable, Identifiable {
        case overview = "Overview", history = "History", review = "Year"
        var id: Self { self }
    }

    @State private var tab: Tab = .overview
    @State private var stats: ReadingStats?
    @State private var goalsShown = false

    var body: some View {
        let history = model.readingHistory
        NavigationStack {
            Group {
                if history.isLoaded, let stats {
                    if stats.isEmpty {
                        ContentUnavailableView {
                            Label("No Reading Yet", systemImage: "chart.bar.xaxis")
                        } description: {
                            Text("Your reading time, pages, streaks and finished books show here once you have read a little. Every library and every device counts.")
                        }
                    } else {
                        switch tab {
                        case .overview: StatsOverview(stats: stats)
                        case .history: StatsHistoryList(stats: stats)
                        case .review: YearReviewTab(stats: stats)
                        }
                    }
                } else {
                    ProgressView()
                }
            }
            .background(Color.themeGrouped)
            .navigationTitle("Reading Stats")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .principal) {
                    Picker("Show", selection: $tab) {
                        ForEach(Tab.allCases) { Text($0.rawValue).tag($0) }
                    }
                    .pickerStyle(.segmented)
                    .frame(maxWidth: 360)
                    .accessibilityIdentifier("stats-tabs")
                }
                ToolbarItem(placement: .topBarLeading) {
                    Button("Goals", systemImage: "target") { goalsShown = true }
                        .accessibilityIdentifier("stats-goals")
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                        .accessibilityIdentifier("stats-done")
                }
            }
        }
        .onAppear { history.loadIfNeeded() }
        // Worked out again each time the stats open, with each book's authors as they are now.
        .task(id: history.revision) {
            guard history.isLoaded else { return }
            let sessions = history.sessions
            let authors = await model.historyAuthors(sessions)
            guard !Task.isCancelled else { return }
            stats = ReadingStats(sessions: sessions, authors: authors)
        }
        .sheet(isPresented: $goalsShown) {
            ReadingGoalsView()
                .appStyle()
        }
    }
}

// MARK: - Overview

struct StatsOverview: View {
    let stats: ReadingStats
    @Environment(AppModel.self) private var model
    @AppStorage(ReadingGoals.yearlyBooksKey) private var yearlyGoal = 0
    @AppStorage(ReadingGoals.dailyMinutesKey) private var dailyGoal = 0
    @State private var metric: StatsMetric = .pages
    @State private var year: Int
    @State private var selectedDay: Date?

    init(stats: ReadingStats) {
        self.stats = stats
        _year = State(initialValue: stats.currentYear)
    }

    private var yearInterval: DateInterval { stats.interval(year: year) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                tiles
                controls
                StatsCard("\(String(year)) at a Glance", subtitle: yearSummary) {
                    HeatmapView(stats: stats, year: year, metric: metric, selected: $selectedDay)
                    if let selectedDay { DayDetail(stats: stats, date: selectedDay) }
                }
                .accessibilityIdentifier("stats-heatmap")
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 340), spacing: 16, alignment: .top)], spacing: 16) {
                    StatsCard("Last 30 Days", subtitle: lastDaysSummary) { DailyChart(stats: stats, metric: metric) }
                    StatsCard("Books Finished in \(String(year))", subtitle: finishedSummary) { FinishedChart(stats: stats, year: year) }
                    StatsCard("Time of Day", subtitle: hourSummary) { HourChart(hours: stats.hours(in: yearInterval)) }
                    StatsCard("Day of the Week") { WeekdayChart(values: stats.weekdays(in: yearInterval), symbols: stats.weekdaySymbols) }
                    StatsCard("Most Read Series", subtitle: String(year)) {
                        ShareList(shares: stats.topSeries(in: yearInterval, limit: 5), showsBooks: true)
                    }
                    StatsCard("Most Read Authors", subtitle: String(year)) {
                        ShareList(shares: stats.topAuthors(in: yearInterval, limit: 5), showsBooks: true)
                    }
                    StatsCard("All Time") { TotalsGrid(totals: stats.allTime, since: stats.sessions.first?.start) }
                    let devices = stats.devices(in: DateInterval(start: .distantPast, end: .distantFuture))
                    if devices.count > 1 {
                        StatsCard("Devices", subtitle: "All time") { DeviceList(devices: devices) }
                    }
                }
            }
            .padding()
            .frame(maxWidth: 1100)
            .frame(maxWidth: .infinity)
        }
        .accessibilityIdentifier("stats-overview")
    }

    // MARK: Tiles

    private var tiles: some View {
        let today = stats.today
        let thisYear = stats.totals(in: stats.interval(year: stats.currentYear))
        let lastWeek = stats.lastDays(7)
        let week = lastWeek.reduce(0) { $0 + $1.seconds }
        let weekPages = lastWeek.reduce(0) { $0 + $1.pages }
        return LazyVGrid(columns: [GridItem(.adaptive(minimum: 160), spacing: 12)], spacing: 12) {
            StatTile(title: "Today", value: StatsFormat.minutes(today.seconds),
                     detail: dailyGoal > 0 ? "Goal \(dailyGoal) min · \(today.pages) pages" : "\(today.pages) pages",
                     symbol: "clock", progress: dailyGoal > 0 ? Double(today.minutes) / Double(dailyGoal) : nil)
                .accessibilityIdentifier("stats-today")
            StatTile(title: "Streak", value: StatsFormat.days(stats.currentStreak?.days ?? 0),
                     detail: "Longest \(StatsFormat.days(stats.longestStreak?.days ?? 0))",
                     symbol: "flame", symbolColor: .orange)
                .accessibilityIdentifier("stats-streak")
            StatTile(title: "Finished in \(String(stats.currentYear))", value: StatsFormat.books(thisYear.finished),
                     detail: yearlyGoal > 0 ? "Goal \(yearlyGoal) · \(goalPace(thisYear.finished))" : "\(StatsFormat.number(thisYear.pages)) pages",
                     symbol: "checkmark.seal",
                     progress: yearlyGoal > 0 ? Double(thisYear.finished) / Double(yearlyGoal) : nil)
                .accessibilityIdentifier("stats-year")
            StatTile(title: "Last 7 Days", value: StatsFormat.minutes(week),
                     detail: "\(StatsFormat.number(weekPages)) pages",
                     symbol: "calendar")
        }
    }

    /// Ahead of or behind where the yearly goal would be by today.
    private func goalPace(_ finished: Int) -> String {
        let calendar = stats.calendar
        let day = calendar.ordinality(of: .day, in: .year, for: stats.now) ?? 1
        let length = calendar.range(of: .day, in: .year, for: stats.now)?.count ?? 365
        let expected = Int((Double(yearlyGoal) * Double(day) / Double(length)).rounded())
        if finished >= yearlyGoal { return "Done!" }
        if finished == expected { return "On track" }
        return finished > expected ? "\(finished - expected) ahead" : "\(expected - finished) behind"
    }

    private var controls: some View {
        HStack {
            Menu {
                Picker("Year", selection: $year) {
                    ForEach(stats.years, id: \.self) { Text(String($0)).tag($0) }
                }
            } label: {
                Label(String(year), systemImage: "calendar")
                    .font(.headline)
            }
            .accessibilityIdentifier("stats-year-menu")
            .onChange(of: year) { selectedDay = nil }
            Spacer()
            Picker("Count", selection: $metric) {
                ForEach(StatsMetric.allCases) { Text($0.label).tag($0) }
            }
            .pickerStyle(.segmented)
            .frame(maxWidth: 200)
            .accessibilityIdentifier("stats-metric")
        }
        .tint(.primary)
    }

    private var yearSummary: String {
        let totals = stats.totals(in: yearInterval)
        return "\(StatsFormat.number(totals.pages)) pages · \(StatsFormat.hours(totals.seconds)) · \(StatsFormat.days(totals.daysRead)) read"
    }

    private var lastDaysSummary: String {
        let days = stats.lastDays(30).filter(\.isReadingDay)
        guard !days.isEmpty else { return "No reading" }
        let average = days.reduce(0) { $0 + metric.value($1) } / days.count
        return "Average \(metric.text(average)) a reading day"
    }

    private var finishedSummary: String {
        let total = stats.finishedPerMonth(year: year).reduce(0, +)
        return yearlyGoal > 0 && year == stats.currentYear ? "\(total) of \(yearlyGoal)" : StatsFormat.books(total)
    }

    private var hourSummary: String? {
        let hours = stats.hours(in: yearInterval)
        guard let best = hours.indices.max(by: { hours[$0] < hours[$1] }), hours[best] > 0 else { return nil }
        return "Most often around \(StatsFormat.hour(best))"
    }
}

/// A rounded panel with a title.
struct StatsCard<Content: View>: View {
    let title: String
    var subtitle: String?
    @ViewBuilder var content: Content

    init(_ title: String, subtitle: String? = nil, @ViewBuilder content: () -> Content) {
        self.title = title
        self.subtitle = subtitle
        self.content = content()
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.headline)
                if let subtitle {
                    Text(subtitle).font(.subheadline).foregroundStyle(.secondary)
                }
            }
            content
        }
        .padding()
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.themeSurface, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
    }
}

struct StatTile: View {
    let title: String
    let value: String
    let detail: String
    let symbol: String
    var symbolColor: Color = .primary
    /// 0-1 (or more) toward a goal; nil for none.
    var progress: Double?

    var body: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 4) {
                Label(title, systemImage: symbol)
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(.secondary)
                    .labelStyle(TileLabelStyle(color: symbolColor))
                Text(value)
                    .font(.title2.weight(.bold))
                    .minimumScaleFactor(0.7)
                    .lineLimit(1)
                Text(detail)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
            Spacer(minLength: 0)
            if let progress {
                GoalRing(progress: progress)
                    .frame(width: 40, height: 40)
            }
        }
        .padding()
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.themeSurface, in: RoundedRectangle(cornerRadius: 16, style: .continuous))
        .accessibilityElement(children: .combine)
    }

    private struct TileLabelStyle: LabelStyle {
        let color: Color
        func makeBody(configuration: Configuration) -> some View {
            HStack(spacing: 4) {
                configuration.icon.foregroundStyle(color)
                configuration.title
            }
        }
    }
}

struct GoalRing: View {
    let progress: Double

    var body: some View {
        ZStack {
            Circle().stroke(Color.themeFill, lineWidth: 6)
            Circle()
                .trim(from: 0, to: min(1, max(0, progress)))
                .stroke(Color.themeAccent, style: StrokeStyle(lineWidth: 6, lineCap: .round))
                .rotationEffect(.degrees(-90))
            if progress >= 1 {
                Image(systemName: "checkmark").font(.caption.weight(.bold))
            }
        }
    }
}

// MARK: - Heatmap

/// The year as a grid of days, one column a week, shaded by how much was read.
struct HeatmapView: View {
    let stats: ReadingStats
    let year: Int
    let metric: StatsMetric
    @Binding var selected: Date?
    @State private var width: CGFloat = 700

    private let spacing: CGFloat = 3
    private let labelWidth: CGFloat = 30

    var body: some View {
        let weeks = stats.heatmapWeeks(year: year)
        let limits = stats.heatmapLevels(year: year) { metric.value($0) }
        let cell = max(9, min(22, (width - labelWidth) / CGFloat(max(1, weeks.count)) - spacing))
        VStack(alignment: .leading, spacing: 8) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(alignment: .top, spacing: spacing) {
                    weekdayLabels(cell: cell)
                    ForEach(weeks.indices, id: \.self) { index in
                        VStack(spacing: spacing) {
                            monthLabel(weeks[index], first: index == 0)
                                .frame(width: cell, height: 14, alignment: .leading)
                            ForEach(0..<7, id: \.self) { row in
                                cellView(weeks[index][row], limits: limits, size: cell)
                            }
                        }
                    }
                }
            }
            .defaultScrollAnchor(year == stats.currentYear ? UnitPoint.trailing : UnitPoint.leading)
            HStack(spacing: 4) {
                Spacer()
                Text("Less").font(.caption2).foregroundStyle(.secondary)
                ForEach(0..<5, id: \.self) { level in
                    RoundedRectangle(cornerRadius: 2.5, style: .continuous)
                        .fill(HeatmapCell.color(level))
                        .frame(width: 11, height: 11)
                }
                Text("More").font(.caption2).foregroundStyle(.secondary)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
    }

    private func cellView(_ day: ReadingStats.Day?, limits: [Int], size: CGFloat) -> HeatmapCell {
        let level = day.map { ReadingStats.level(metric.value($0), limits: limits) } ?? 0
        let isFuture = (day?.date ?? .distantPast) > stats.now
        let isSelected = day != nil && day?.date == selected
        return HeatmapCell(day: day, level: level, isFuture: isFuture, isSelected: isSelected, metric: metric, size: size) { tapped in
            selected = selected == tapped.date ? nil : tapped.date
        }
    }

    private func weekdayLabels(cell: CGFloat) -> some View {
        let symbols = stats.weekdaySymbols
        return VStack(alignment: .leading, spacing: spacing) {
            Color.clear.frame(height: 14)
            ForEach(0..<7, id: \.self) { row in
                Text(row % 2 == 1 ? symbols[row] : "")
                    .font(.system(size: min(11, cell)))
                    .foregroundStyle(.secondary)
                    .frame(width: labelWidth - spacing, height: cell, alignment: .leading)
            }
        }
    }

    /// The month's name over the week its first day falls in.
    private func monthLabel(_ week: [ReadingStats.Day?], first: Bool) -> some View {
        let calendar = stats.calendar
        let starts = week.compactMap { $0 }.first { calendar.component(.day, from: $0.date) == 1 }
        let shown = starts ?? (first ? week.compactMap { $0 }.first : nil)
        return Text(shown.map { $0.date.formatted(.dateTime.month(.abbreviated)) } ?? "")
            .font(.caption2)
            .foregroundStyle(.secondary)
            .fixedSize()
    }
}

struct HeatmapCell: View {
    let day: ReadingStats.Day?
    let level: Int
    let isFuture: Bool
    let isSelected: Bool
    let metric: StatsMetric
    let size: CGFloat
    let onTap: (ReadingStats.Day) -> Void

    static func color(_ level: Int) -> Color {
        switch level {
        case 0: Color.themeFill
        case 1: Color.themeAccent.opacity(0.22)
        case 2: Color.themeAccent.opacity(0.42)
        case 3: Color.themeAccent.opacity(0.66)
        default: Color.themeAccent.opacity(0.9)
        }
    }

    var body: some View {
        if let day {
            RoundedRectangle(cornerRadius: size / 4.5, style: .continuous)
                .fill(isFuture ? Color.themeFill.opacity(0.5) : Self.color(level))
                .overlay {
                    if isSelected {
                        RoundedRectangle(cornerRadius: size / 4.5, style: .continuous)
                            .strokeBorder(Color.ink, lineWidth: 2)
                    }
                }
                .frame(width: size, height: size)
                .contentShape(Rectangle())
                .onTapGesture { if !isFuture { onTap(day) } }
                .accessibilityLabel("\(day.date.formatted(date: .abbreviated, time: .omitted)): \(metric.text(metric.value(day)))")
                .accessibilityAddTraits(.isButton)
        } else {
            Color.clear.frame(width: size, height: size)
        }
    }
}

/// What was read on one day, under the heatmap.
struct DayDetail: View {
    let stats: ReadingStats
    let date: Date

    var body: some View {
        let day = stats.day(date)
        let end = stats.calendar.date(byAdding: .day, value: 1, to: day.date) ?? day.date
        let sessions = stats.sessions(in: DateInterval(start: day.date, end: end))
        VStack(alignment: .leading, spacing: 6) {
            Divider()
            Text(day.date.formatted(date: .complete, time: .omitted)).font(.subheadline.weight(.semibold))
            if sessions.isEmpty {
                Text("No reading").font(.subheadline).foregroundStyle(.secondary)
            } else {
                Text("\(StatsFormat.minutes(day.seconds)) · \(day.pages) pages\(day.finished > 0 ? " · \(StatsFormat.books(day.finished)) finished" : "")")
                    .font(.subheadline).foregroundStyle(.secondary)
                ForEach(BookDay.group(sessions)) { book in
                    HStack {
                        Image(systemName: book.finished ? "checkmark.circle.fill" : "book")
                            .foregroundStyle(.secondary)
                        Text(book.title).lineLimit(1)
                        Spacer()
                        Text("\(StatsFormat.minutes(book.seconds)) · \(book.pages) p.")
                            .foregroundStyle(.secondary)
                            .monospacedDigit()
                    }
                    .font(.subheadline)
                }
            }
        }
        .accessibilityIdentifier("stats-day-detail")
    }

    struct BookDay: Identifiable {
        var id: String
        var title: String
        var seconds = 0
        var pages = 0
        var finished = false

        static func group(_ sessions: [ReadingSession]) -> [BookDay] {
            var order: [String] = []
            var books: [String: BookDay] = [:]
            for session in sessions {
                if books[session.bookKey] == nil { order.append(session.bookKey) }
                var book = books[session.bookKey] ?? BookDay(id: session.bookKey, title: session.displayTitle)
                book.seconds += session.seconds
                book.pages += session.pages
                book.finished = book.finished || session.finished
                books[session.bookKey] = book
            }
            return order.compactMap { books[$0] }
        }
    }
}

// MARK: - Charts

struct DailyChart: View {
    let stats: ReadingStats
    let metric: StatsMetric

    var body: some View {
        let days = stats.lastDays(30)
        let reading = days.filter(\.isReadingDay)
        let average = reading.isEmpty ? 0 : reading.reduce(0) { $0 + metric.value($1) } / reading.count
        Chart {
            ForEach(days, id: \.date) { day in
                BarMark(x: .value("Day", day.date, unit: .day), y: .value(metric.label, metric.value(day)))
                    .foregroundStyle(Color.themeAccent)
                    .cornerRadius(2)
            }
            if average > 0 {
                RuleMark(y: .value("Average", average))
                    .foregroundStyle(Color.inkSecondary)
                    .lineStyle(StrokeStyle(lineWidth: 1, dash: [4, 3]))
            }
        }
        .chartXAxis {
            AxisMarks(values: .stride(by: .day, count: 7)) { _ in
                AxisGridLine()
                AxisValueLabel(format: .dateTime.month(.abbreviated).day())
            }
        }
        .chartYAxisLabel(metric == .pages ? "pages" : "minutes")
        .frame(height: 180)
    }
}

struct FinishedChart: View {
    let stats: ReadingStats
    let year: Int

    var body: some View {
        let counts = stats.finishedPerMonth(year: year)
        let symbols = stats.calendar.shortMonthSymbols
        Chart {
            ForEach(0..<12, id: \.self) { month in
                BarMark(x: .value("Month", symbols[month]), y: .value("Books", counts[month]))
                    .foregroundStyle(Color.themeAccent)
                    .cornerRadius(2)
                    .annotation(position: .top) {
                        if counts[month] > 0 {
                            Text("\(counts[month])").font(.caption2).foregroundStyle(.secondary)
                        }
                    }
            }
        }
        .chartXScale(domain: symbols)
        .chartYAxis {
            AxisMarks { _ in
                AxisGridLine()
                AxisValueLabel()
            }
        }
        .frame(height: 180)
    }
}

struct HourChart: View {
    let hours: [Int]

    var body: some View {
        Chart {
            ForEach(0..<24, id: \.self) { hour in
                BarMark(x: .value("Hour", hour), y: .value("Minutes", hours[hour] / 60))
                    .foregroundStyle(Color.themeAccent)
                    .cornerRadius(1.5)
            }
        }
        .chartXAxis {
            AxisMarks(values: [0, 6, 12, 18]) { value in
                AxisGridLine()
                AxisValueLabel { Text(StatsFormat.hour(value.as(Int.self) ?? 0)) }
            }
        }
        .chartYAxisLabel("minutes")
        .frame(height: 160)
    }
}

struct WeekdayChart: View {
    let values: [Int]
    let symbols: [String]

    var body: some View {
        Chart {
            ForEach(0..<7, id: \.self) { index in
                BarMark(x: .value("Day", symbols[index]), y: .value("Minutes", values[index] / 60))
                    .foregroundStyle(Color.themeAccent)
                    .cornerRadius(2)
            }
        }
        .chartXScale(domain: symbols)
        .chartYAxisLabel("minutes")
        .frame(height: 160)
    }
}

// MARK: - Lists

/// A history book's cover, from any library.
struct HistoryCover: View {
    let session: ReadingSession
    var width: CGFloat = 36
    @Environment(AppModel.self) private var model

    var body: some View {
        CoverImage(url: AppModel.historyCover(libraryId: session.libraryId, bookId: session.bookId, dataRoot: model.readingHistory.dataRoot),
                   title: "")
            .frame(width: width)
    }
}

struct ShareList: View {
    let shares: [ReadingStats.Share]
    let showsBooks: Bool

    var body: some View {
        if shares.isEmpty {
            Text("Nothing yet").foregroundStyle(.secondary).font(.subheadline)
        } else {
            VStack(spacing: 10) {
                ForEach(Array(shares.enumerated()), id: \.element.id) { rank, share in
                    HStack(spacing: 12) {
                        Text("\(rank + 1)")
                            .font(.subheadline.weight(.semibold).monospacedDigit())
                            .foregroundStyle(.secondary)
                            .frame(width: 18)
                        HistoryCover(session: share.latest, width: 34)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(share.name).font(.subheadline.weight(.medium)).lineLimit(1)
                            Text(detail(share)).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                        Spacer(minLength: 0)
                    }
                }
            }
        }
    }

    private func detail(_ share: ReadingStats.Share) -> String {
        var parts = [StatsFormat.minutes(share.seconds), "\(StatsFormat.number(share.pages)) pages"]
        if showsBooks { parts.insert(StatsFormat.books(share.books), at: 0) }
        if share.finished > 0 { parts.append(showsBooks ? "\(share.finished) finished" : "finished") }
        return parts.joined(separator: " · ")
    }
}

struct TotalsGrid: View {
    let totals: ReadingStats.Totals
    let since: Date?

    var body: some View {
        Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 8) {
            row("Reading time", StatsFormat.minutes(totals.seconds))
            row("Pages", StatsFormat.number(totals.pages))
            row("Books finished", StatsFormat.number(totals.finished))
            row("Books opened", StatsFormat.number(totals.books))
            row("Days read", StatsFormat.number(totals.daysRead))
            row("Sessions", StatsFormat.number(totals.sessions))
            row("Average session", StatsFormat.minutes(totals.averageSession))
            row("Longest session", StatsFormat.minutes(totals.longestSession))
            if let speed = totals.pagesPerHour {
                row("Reading speed", "\(Int(speed.rounded())) pages an hour")
            }
            if let since {
                row("Since", since.formatted(date: .abbreviated, time: .omitted))
            }
        }
        .font(.subheadline)
    }

    private func row(_ label: String, _ value: String) -> some View {
        GridRow {
            Text(label).foregroundStyle(.secondary)
            Text(value).monospacedDigit()
        }
    }
}

struct DeviceList: View {
    let devices: [ReadingStats.DeviceShare]
    @Environment(AppModel.self) private var model

    var body: some View {
        let most = max(1, devices.first?.seconds ?? 1)
        VStack(alignment: .leading, spacing: 10) {
            ForEach(devices) { entry in
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(model.readingHistory.deviceName(for: entry.device)).font(.subheadline.weight(.medium))
                        Spacer()
                        Text("\(StatsFormat.minutes(entry.seconds)) · \(StatsFormat.number(entry.pages)) pages")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    GeometryReader { geo in
                        Capsule().fill(Color.themeFill)
                            .overlay(alignment: .leading) {
                                Capsule().fill(Color.themeAccent)
                                    .frame(width: geo.size.width * CGFloat(entry.seconds) / CGFloat(most))
                            }
                    }
                    .frame(height: 6)
                }
            }
        }
    }
}

// MARK: - History

/// Every session, newest first, by day.
struct StatsHistoryList: View {
    let stats: ReadingStats
    @Environment(AppModel.self) private var model
    /// Shown a few hundred at a time: a long history is thousands of sessions.
    @State private var limit = 300

    var body: some View {
        let shown = Array(stats.sessions.reversed().prefix(limit))
        let days = Dictionary(grouping: shown) { stats.calendar.startOfDay(for: $0.start) }
        let manyDevices = Set(stats.sessions.map(\.device)).count > 1
        ThemedListView {
            ForEach(days.keys.sorted(by: >), id: \.self) { date in
                let day = stats.day(date)
                Section {
                    ForEach(days[date] ?? []) { session in
                        HistoryRow(session: session, deviceName: manyDevices ? model.readingHistory.deviceName(for: session.device) : nil)
                            .swipeActions(edge: .trailing, allowsFullSwipe: true) {
                                Button("Delete", systemImage: "trash", role: .destructive) {
                                    model.readingHistory.delete([session.id])
                                }
                                .accessibilityIdentifier("history-delete")
                            }
                            .contextMenu {
                                Button("Delete", systemImage: "trash", role: .destructive) {
                                    model.readingHistory.delete([session.id])
                                }
                            }
                    }
                } header: {
                    HStack {
                        Text(date.formatted(.dateTime.weekday(.wide).month(.wide).day().year()))
                        Spacer()
                        Text("\(StatsFormat.minutes(day.seconds)) · \(day.pages) pages")
                    }
                }
            }
            if stats.sessions.count > limit {
                Button("Show More") { limit += 300 }
                    .frame(maxWidth: .infinity)
            }
        }
        .listStyle(.insetGrouped)
        .accessibilityIdentifier("stats-history")
    }
}

struct HistoryRow: View {
    let session: ReadingSession
    let deviceName: String?

    var body: some View {
        HStack(spacing: 12) {
            HistoryCover(session: session, width: 40)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    Text(session.displayTitle).font(.body.weight(.medium)).lineLimit(1)
                    if session.finished {
                        Label("Finished", systemImage: "checkmark.circle.fill")
                            .labelStyle(.iconOnly)
                            .foregroundStyle(.primary)
                    }
                }
                Text(detail).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                if let deviceName {
                    Text(deviceName).font(.caption).foregroundStyle(.tertiary)
                }
            }
        }
    }

    private var detail: String {
        var parts = [session.start.formatted(date: .omitted, time: .shortened), StatsFormat.minutes(session.seconds)]
        parts.append(session.pages == 1 ? "1 page" : "\(session.pages) pages")
        if session.pageCount > 0 {
            parts.append("p. \(session.fromPage + 1)–\(session.toPage + 1) of \(session.pageCount)")
        }
        return parts.joined(separator: " · ")
    }
}

// MARK: - Goals

struct ReadingGoalsView: View {
    @Environment(\.dismiss) private var dismiss
    @AppStorage(ReadingGoals.yearlyBooksKey) private var yearlyGoal = 0
    @AppStorage(ReadingGoals.dailyMinutesKey) private var dailyGoal = 0

    var body: some View {
        NavigationStack {
            ThemedForm {
                Section {
                    Stepper(value: $yearlyGoal, in: 0...2000, step: yearlyGoal >= 100 ? 10 : 1) {
                        LabeledContent("Books This Year", value: yearlyGoal == 0 ? "Off" : "\(yearlyGoal)")
                    }
                    .accessibilityIdentifier("goal-yearly")
                } footer: {
                    Text("Books finished in the reader count toward it. Books marked as read by hand don't.")
                }
                Section {
                    Stepper(value: $dailyGoal, in: 0...600, step: 5) {
                        LabeledContent("Minutes a Day", value: dailyGoal == 0 ? "Off" : "\(dailyGoal) min")
                    }
                    .accessibilityIdentifier("goal-daily")
                }
            }
            .navigationTitle("Reading Goals")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
        .presentationDetents([.medium, .large])
    }
}

/// The top bar's button for the stats.
struct ReadingStatsButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("Reading Stats", systemImage: "chart.bar.xaxis") { model.statsShown = true }
            .accessibilityIdentifier("reading-stats")
    }
}
