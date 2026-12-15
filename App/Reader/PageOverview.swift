import ComicCore
import SwiftUI

/// Every page of the book at once, filling the screen (#165): the pages laid out as the
/// two-page layout pairs them, with page numbers and file names. Tap a page to go to it;
/// touch and hold one to bookmark, hide or join it, or show it on its own. Zoom in and out
/// with the buttons or a pinch. The Bookmarks tab shows only the bookmarked pages.
struct PageOverview: View {
    let state: ReaderState
    @Environment(\.dismiss) private var dismiss
    @Environment(\.displayScale) private var displayScale
    @State private var tab: Tab = .overview
    @AppStorage("reader.overviewZoom") private var zoom = 1
    @State private var pinch: CGFloat = 1

    private enum Tab: Hashable { case overview, bookmarks }

    /// The width of one spread's card at each zoom level.
    private static let cardWidths: [CGFloat] = [190, 270, 380, 540]

    private var cardWidth: CGFloat { Self.cardWidths[min(max(zoom, 0), Self.cardWidths.count - 1)] }
    /// Pages in a card are this tall, which fits two pages of a usual shape side by side.
    private var pageHeight: CGFloat { (cardWidth * 0.66).rounded() }

    /// One card: a screen of the two-page layout, or a hidden page on its own.
    private struct Card: Identifiable {
        let pages: [Int]
        var hidden = false
        var id: Int { pages.first ?? 0 }
    }

    private var cards: [Card] {
        var result = state.twoPageScreens.map { Card(pages: $0) }
        for page in state.pageTable.hidden where page < state.pageCount {
            result.append(Card(pages: [page], hidden: true))
        }
        return result.sorted { $0.id < $1.id }
    }

    /// The card holding the page on screen in the reader.
    private var currentCard: Int? {
        let page = state.currentPage
        return cards.first { $0.pages.contains(page) }?.id
    }

    var body: some View {
        // Read here so the grid redraws when the table changes (the pairs follow it).
        _ = state.pageTable
        return ScrollViewReader { proxy in
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: cardWidth, maximum: cardWidth * 1.25), spacing: 18)], spacing: 18) {
                    switch tab {
                    case .overview:
                        ForEach(cards) { card in
                            cardView(card).id(card.id)
                        }
                    case .bookmarks:
                        ForEach(state.bookmarks, id: \.self) { page in
                            cardView(Card(pages: [page])).id(page)
                        }
                    }
                }
                .padding(.horizontal, 24)
                .padding(.top, 72)
                .padding(.bottom, 96)
                .animation(.easeInOut(duration: 0.25), value: zoom)
                .overlay {
                    if tab == .bookmarks && state.bookmarks.isEmpty {
                        ContentUnavailableView("No Bookmarks", systemImage: "bookmark",
                                               description: Text("Touch and hold a page and choose Bookmark, or use the bookmark button while reading."))
                            .padding(.top, 120)
                    }
                }
            }
            .scrollIndicators(.visible)
            .simultaneousGesture(
                MagnifyGesture()
                    .onChanged { pinch = $0.magnification }
                    .onEnded { value in
                        if value.magnification > 1.25 { zoom = min(zoom + 1, Self.cardWidths.count - 1) }
                        if value.magnification < 0.8 { zoom = max(zoom - 1, 0) }
                        pinch = 1
                    }
            )
            .overlay(alignment: .top) { header }
            .overlay(alignment: .bottomLeading) { zoomBar(proxy) }
            .overlay(alignment: .bottomTrailing) { shiftButton }
            .onAppear {
                guard let current = currentCard else { return }
                DispatchQueue.main.async { proxy.scrollTo(current, anchor: .center) }
            }
        }
        .background(Color(uiColor: .systemGroupedBackground).ignoresSafeArea())
        .accessibilityIdentifier("page-overview")
    }

    // MARK: Cards

    private func cardView(_ card: Card) -> some View {
        // Pages sit as they do in the book: in manga the first page is on the right.
        let pages = state.rightToLeft ? Array(card.pages.reversed()) : card.pages
        let isCurrent = tab == .overview && card.id == currentCard
        return HStack(alignment: .top, spacing: 0) {
            ForEach(pages, id: \.self) { page in
                pageView(page, alone: pages.count == 1)
            }
        }
        .padding(8)
        .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color(uiColor: .secondarySystemGroupedBackground)))
        .overlay {
            if isCurrent {
                RoundedRectangle(cornerRadius: 10, style: .continuous).strokeBorder(Color.primary, lineWidth: 2)
            }
        }
        .opacity(card.hidden ? 0.45 : 1)
    }

    private func pageView(_ page: Int, alone: Bool) -> some View {
        let table = state.pageTable
        let hidden = table.hidden.contains(page)
        let bookmarked = state.bookmarks.contains(page)
        return VStack(spacing: 3) {
            OverviewPicture(state: state, page: page, pixels: pageHeight * displayScale)
                .frame(maxWidth: alone ? pageHeight * 0.72 : .infinity)
                .frame(height: pageHeight)
                .overlay(alignment: .topTrailing) {
                    if bookmarked {
                        Image(systemName: "bookmark.fill")
                            .font(.system(size: 18))
                            .foregroundStyle(.orange)
                            .shadow(color: .black.opacity(0.3), radius: 1, y: 1)
                            .padding(.trailing, 6)
                            .offset(y: -2)
                            .accessibilityLabel("Bookmarked")
                    }
                }
                .overlay {
                    if hidden {
                        Image(systemName: "eye.slash")
                            .font(.title2.weight(.semibold))
                            .padding(10)
                            .background(.regularMaterial, in: Circle())
                    }
                }
            HStack(spacing: 4) {
                Text("\(page + 1)").font(.footnote.weight(.bold).monospacedDigit())
                if table.joined.contains(page) {
                    Image(systemName: "link").font(.caption2.weight(.semibold))
                        .accessibilityLabel("Joined with the next page")
                }
                if table.alone.contains(page) {
                    Image(systemName: "rectangle.portrait").font(.caption2.weight(.semibold))
                        .accessibilityLabel("On its own")
                }
            }
            if zoom > 0, let name = state.pageName(page) {
                Text(name)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
        }
        .frame(maxWidth: .infinity)
        .contentShape(Rectangle())
        .onTapGesture {
            state.jump(toPage: page)
            dismiss()
        }
        .contextMenu { menu(for: page) }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .accessibilityIdentifier("page-overview-page-\(page)")
    }

    @ViewBuilder
    private func menu(for page: Int) -> some View {
        let table = state.pageTable
        let hidden = table.hidden.contains(page)
        Button("Go to Page \(page + 1)", systemImage: "arrow.right") {
            state.jump(toPage: page)
            dismiss()
        }
        .disabled(hidden)
        Button(state.bookmarks.contains(page) ? "Remove Bookmark" : "Bookmark",
               systemImage: state.bookmarks.contains(page) ? "bookmark.slash" : "bookmark") {
            state.toggleBookmark(page: page)
        }
        Divider()
        Button(hidden ? "Show Page" : "Hide Page", systemImage: hidden ? "eye" : "eye.slash") {
            state.changePageTable { $0.toggle(\.hidden, page) }
        }
        if !hidden {
            Button(table.joined.contains(page) ? "Unjoin from Next Page" : "Join with Next Page", systemImage: "link") {
                state.changePageTable { $0.toggle(\.joined, page) }
            }
            .disabled(page == state.pageCount - 1)
            Button(table.alone.contains(page) ? "Pair Again" : "Show on Its Own", systemImage: "rectangle.portrait") {
                state.changePageTable { $0.toggle(\.alone, page) }
            }
        }
    }

    // MARK: Controls

    private var header: some View {
        ZStack {
            Picker("Show", selection: $tab) {
                Text("Overview").tag(Tab.overview)
                Text("Bookmarks (\(state.bookmarks.count))").tag(Tab.bookmarks)
            }
            .pickerStyle(.segmented)
            .frame(width: 300)
            .padding(6)
            .glassEffect(in: .capsule)
            .accessibilityIdentifier("page-overview-tabs")
            HStack {
                Spacer()
                Button { dismiss() } label: {
                    Image(systemName: "xmark").font(.body.weight(.semibold)).frame(width: 28, height: 28)
                }
                .buttonStyle(.glass)
                .buttonBorderShape(.circle)
                .accessibilityLabel("Close")
                .accessibilityIdentifier("page-overview-close")
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
    }

    private func zoomBar(_ proxy: ScrollViewProxy) -> some View {
        HStack(spacing: 4) {
            Button { zoom = max(zoom - 1, 0) } label: { barIcon("minus.magnifyingglass") }
                .disabled(zoom == 0)
                .accessibilityLabel("Zoom Out")
            Button { zoom = min(zoom + 1, Self.cardWidths.count - 1) } label: { barIcon("plus.magnifyingglass") }
                .disabled(zoom == Self.cardWidths.count - 1)
                .accessibilityLabel("Zoom In")
            Button {
                tab = .overview
                if let current = currentCard { withAnimation { proxy.scrollTo(current, anchor: .center) } }
            } label: { barIcon("scope") }
                .accessibilityLabel("Show Current Page")
            Button {
                if let first = tab == .overview ? cards.first?.id : state.bookmarks.first {
                    withAnimation { proxy.scrollTo(first, anchor: .top) }
                }
            } label: { barIcon("arrow.up.to.line") }
                .accessibilityLabel("Scroll to Top")
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .glassEffect(in: .capsule)
        .padding(.leading, 20)
        .padding(.bottom, 16)
    }

    private func barIcon(_ name: String) -> some View {
        Image(systemName: name)
            .font(.title3)
            .frame(width: 40, height: 36)
            .contentShape(Rectangle())
    }

    /// Shift Pairs by One: the page after the cover stands alone, and every pair moves on.
    private var shiftButton: some View {
        let on = state.pageTable.shift
        let button = Button {
            state.changePageTable { $0.shift.toggle() }
        } label: {
            Label("Shift Pairs by One", systemImage: "rectangle.split.2x1")
                .font(.subheadline.weight(.medium))
                .foregroundStyle(on ? Color.onAccent : Color.primary)
        }
        .accessibilityValue(on ? "On" : "Off")
        .accessibilityIdentifier("page-overview-shift")
        return Group {
            // Lit while on, like Select Text.
            if on { button.buttonStyle(.glassProminent) } else { button.buttonStyle(.glass) }
        }
        .padding(.trailing, 20)
        .padding(.bottom, 16)
    }
}

/// One page in the overview, loaded at the size it is shown.
private struct OverviewPicture: View {
    let state: ReaderState
    let page: Int
    let pixels: CGFloat
    @State private var image: UIImage?

    var body: some View {
        Group {
            if let image {
                Image(uiImage: image).resizable().scaledToFit()
                    .shadow(color: .black.opacity(0.12), radius: 1.5, y: 1)
            } else {
                Color.primary.opacity(0.05)
            }
        }
        .task(id: Int(pixels)) {
            if let loaded = await state.overviewImage(for: page, pixels: pixels) { image = loaded }
        }
    }
}
