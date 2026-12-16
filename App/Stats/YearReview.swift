import ComicCore
import SwiftUI

/// The year in review (#181): a card with the year's reading, to look at or share as a picture.
struct YearReviewTab: View {
    let stats: ReadingStats
    @Environment(AppModel.self) private var model
    @State private var year: Int
    @State private var covers: [UIImage] = []
    @State private var picture: Image?

    init(stats: ReadingStats) {
        self.stats = stats
        // Early in a year with little read yet, last year's is the one to look back on.
        let current = stats.currentYear
        let thisYear = stats.totals(in: stats.interval(year: current))
        let month = stats.calendar.component(.month, from: stats.now)
        let lastYear = stats.totals(in: stats.interval(year: current - 1))
        _year = State(initialValue: month <= 1 && thisYear.finished == 0 && lastYear.sessions > 0 ? current - 1 : current)
    }

    var body: some View {
        let review = stats.review(year: year)
        ScrollView {
            VStack(spacing: 20) {
                HStack {
                    Menu {
                        Picker("Year", selection: $year) {
                            ForEach(stats.years, id: \.self) { Text(String($0)).tag($0) }
                        }
                    } label: {
                        Label(String(year), systemImage: "calendar").font(.headline)
                    }
                    .accessibilityIdentifier("review-year-menu")
                    Spacer()
                    if let picture {
                        ShareLink(item: picture, preview: SharePreview("\(String(year)) in Reading", image: picture)) {
                            Label("Share", systemImage: "square.and.arrow.up")
                        }
                        .accessibilityIdentifier("review-share")
                    }
                }
                .tint(.primary)
                .frame(maxWidth: YearReviewCard.size.width)
                YearReviewCard(review: review, symbols: stats.weekdaySymbols, covers: covers)
                    .clipShape(RoundedRectangle(cornerRadius: 24, style: .continuous))
                    .shadow(color: .black.opacity(0.2), radius: 16, y: 8)
                    .accessibilityIdentifier("review-card")
            }
            .padding()
            .frame(maxWidth: .infinity)
        }
        .task(id: year) {
            picture = nil
            let finished = review.finished
            let dataRoot = model.readingHistory.dataRoot
            // The latest finished books first, one cover each.
            var seen = Set<String>()
            let wanted = finished.reversed().filter { seen.insert($0.bookKey).inserted }.prefix(YearReviewCard.coverCount)
            let urls = wanted.compactMap { AppModel.historyCover(libraryId: $0.libraryId, bookId: $0.bookId, dataRoot: dataRoot) }
            let loaded = await Task.detached(priority: .userInitiated) {
                urls.compactMap { url -> UIImage? in
                    UIImage(contentsOfFile: url.path)?.preparingThumbnail(of: CGSize(width: 200, height: 290))
                }
            }.value
            guard !Task.isCancelled else { return }
            covers = loaded
            picture = render(review: review, covers: loaded)
        }
    }

    private func render(review: ReadingStats.YearReview, covers: [UIImage]) -> Image? {
        let renderer = ImageRenderer(content: YearReviewCard(review: review, symbols: stats.weekdaySymbols, covers: covers)
            .environment(\.colorScheme, .dark))
        renderer.scale = 3
        return renderer.uiImage.map { Image(uiImage: $0) }
    }
}

/// The card itself: always light text on dark, the same on screen and in the picture.
struct YearReviewCard: View {
    let review: ReadingStats.YearReview
    let symbols: [String]
    let covers: [UIImage]

    static let size = CGSize(width: 360, height: 600)
    static let coverCount = 10

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            VStack(alignment: .leading, spacing: 2) {
                Text("MY YEAR IN READING")
                    .font(.caption.weight(.bold))
                    .tracking(1.5)
                    .foregroundStyle(.white.opacity(0.6))
                Text(String(review.year))
                    .font(.system(size: 64, weight: .black, design: .rounded))
                    .foregroundStyle(.white)
            }
            Grid(alignment: .leading, horizontalSpacing: 24, verticalSpacing: 14) {
                GridRow {
                    big("\(review.totals.finished)", review.totals.finished == 1 ? "book finished" : "books finished")
                    big(StatsFormat.number(review.totals.pages), "pages")
                }
                GridRow {
                    big(StatsFormat.hours(review.totals.seconds), "of reading")
                    big(StatsFormat.days(review.longestStreak), "longest streak")
                }
            }
            if !covers.isEmpty {
                coverStrip
            }
            VStack(alignment: .leading, spacing: 7) {
                if let top = review.topSeries.first {
                    fact("star.fill", "Most read", "\(top.name) · \(StatsFormat.hours(top.seconds))")
                }
                if let author = review.topAuthor {
                    fact("person.fill", "Top author", "\(author.name) · \(StatsFormat.hours(author.seconds))")
                }
                if let month = review.bestMonth {
                    fact("calendar", "Best month", Calendar.current.monthSymbols[month - 1])
                }
                if let day = review.bestDay {
                    fact("bolt.fill", "Biggest day", "\(day.date.formatted(.dateTime.month(.abbreviated).day())) · \(day.pages) pages")
                }
                if let weekday = review.bestWeekday, let hour = review.bestHour {
                    fact("clock.fill", "Favorite time", "\(symbols[weekday])s, around \(StatsFormat.hour(hour))")
                }
                fact("books.vertical.fill", "Days read", "\(review.totals.daysRead) of \(daysInYear)")
            }
            Spacer(minLength: 0)
            HStack {
                Spacer()
                Text("Comic Reader")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.white.opacity(0.45))
            }
        }
        .padding(24)
        .frame(width: Self.size.width, height: Self.size.height, alignment: .topLeading)
        .background {
            LinearGradient(colors: [Color(white: 0.16), Color(white: 0.04)], startPoint: .topLeading, endPoint: .bottomTrailing)
        }
        .environment(\.colorScheme, .dark)
    }

    private var daysInYear: Int {
        let calendar = Calendar.current
        let date = calendar.date(from: DateComponents(year: review.year, month: 6, day: 1)) ?? Date()
        return calendar.range(of: .day, in: .year, for: date)?.count ?? 365
    }

    private func big(_ value: String, _ label: String) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(value)
                .font(.system(size: 30, weight: .bold, design: .rounded))
                .foregroundStyle(.white)
                .minimumScaleFactor(0.6)
                .lineLimit(1)
            Text(label)
                .font(.caption)
                .foregroundStyle(.white.opacity(0.6))
        }
    }

    private func fact(_ symbol: String, _ label: String, _ value: String) -> some View {
        HStack(spacing: 8) {
            Image(systemName: symbol)
                .font(.caption)
                .foregroundStyle(.white.opacity(0.6))
                .frame(width: 16)
            Text(label)
                .font(.footnote)
                .foregroundStyle(.white.opacity(0.6))
            Text(value)
                .font(.footnote.weight(.semibold))
                .foregroundStyle(.white)
                .lineLimit(1)
        }
    }

    /// The year's finished books, overlapping like a fanned stack.
    private var coverStrip: some View {
        HStack(spacing: -18) {
            ForEach(covers.indices, id: \.self) { index in
                Image(uiImage: covers[index])
                    .resizable()
                    .aspectRatio(0.7, contentMode: .fill)
                    .frame(width: 50, height: 71)
                    .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
                    .shadow(color: .black.opacity(0.5), radius: 4, x: 2)
                    .zIndex(Double(covers.count - index))
            }
        }
        .padding(.leading, 2)
    }
}
