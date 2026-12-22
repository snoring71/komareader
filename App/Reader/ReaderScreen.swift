import ArchiveKit
import ComicCore
import LibraryKit
import SwiftUI

/// Full-bleed reader with floating Liquid Glass controls. A tap in the middle hides them.
struct ReaderScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.coverStyle) private var coverStyle
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.scenePhase) private var scenePhase
    @State private var state: ReaderState
    @State private var scrubPage: Double = 0
    @State private var isScrubbing = false
    @State private var scrubThumbnail: UIImage?
    @State private var showInfo = false
    @State private var showCrop = false
    /// The book's cover on its gradient (see `CoverIntro`), if it has one.
    @State private var cover: CoverIntro?
    /// The cover is showing over the pages: when the book opens, or from the page bar.
    @State private var showingCover = false
    /// The cover stays until the reader moves on (a first open, or chosen from the page bar);
    /// otherwise it shows for a moment while the pages load.
    @State private var coverWaits = false
    /// Fading out after a swipe up, before the reader goes away.
    @State private var closing = false
    /// The book is on its way back to its cover in the library (see `ShelfFlight`).
    @State private var goingHome = false
    /// How far up a swipe had moved the cover as it closed the book.
    @State private var coverLift: CGFloat = 0
    /// A newer position from another device, until the reader jumps there or says no.
    @State private var handOff: AppModel.HandOff?
    /// A Read book was turned off its last page: asks whether to start reading it again.
    @State private var askingRestart = false
    /// Asked once per opening, so a No isn't asked again on every page.
    @State private var restartAsked = false
    /// Shows "Copied" on the Select Text bar for a moment after Copy All.
    @State private var copiedText = false
    /// The title and menu bar's height (one row of buttons or two), for the prompts below them.
    @State private var chromeTopHeight: CGFloat = 114
    /// The largest bottom safe area seen (the home indicator's room), kept so the page bar
    /// stays put when the indicator hides and shows with the controls (#170).
    @State private var bottomInsetSeen: CGFloat = ReaderScreen.windowBottomInset()
    /// The controls are in the view (from just before they fade in until they have faded out).
    @State private var chromeMounted = false
    /// The controls are faded in.
    @State private var chromeVisible = false
    /// The menu bar item whose panel is open, if any.
    @State private var openPanel: String?

    init(book: Book, source: BookSource, options: ReaderOptions, defaults: ReaderDefaults,
         handOff: AppModel.HandOff? = nil, intro: CoverIntro? = nil, bookmarks: [Int]? = nil,
         pageTable: BookRecord.PageTable? = nil) {
        _state = State(initialValue: ReaderState(book: book, source: source, options: options, defaults: defaults,
                                                 bookmarks: bookmarks, pageTable: pageTable))
        _handOff = State(initialValue: handOff)
        _cover = State(initialValue: intro)
        _showingCover = State(initialValue: intro != nil && CoverIntro.isEnabled)
        _coverWaits = State(initialValue: intro?.waits ?? false)
    }

    /// The live row for this book (Favorite and Bookmarked can change while reading).
    private var liveBook: Book { model.book(id: state.book.id) ?? state.book }

    var body: some View {
        GeometryReader { geo in
            ZStack {
                Color(uiColor: state.background.uiColor ?? .black).ignoresSafeArea()
                PageViewer(state: state)
                    .ignoresSafeArea()
                // Each overlay has a fixed zIndex: without one, a view leaving a ZStack can drop
                // behind the pages and vanish instead of fading out.
                if showingCover, let cover {
                    CoverIntroView(
                        intro: cover, waits: coverWaits, rightToLeft: state.rightToLeft,
                        onForward: { endIntro() },
                        onToggleChrome: { state.showChrome.toggle() },
                        onClose: { lift in
                            coverLift = lift
                            state.closeRequested = true
                        }
                    )
                    // A book read before: the cover grows gently into the page as it fades.
                    .transition(coverWaits ? .opacity : .opacity.combined(with: .scale(scale: 1.06)))
                    .zIndex(1)
                }
                // The controls only fade (#170): taken away while showing, their glass
                // dematerialized and the page bar moved as it went. They go once faded out.
                if chromeMounted {
                    statusBarScrim
                        .opacity(chromeVisible ? 1 : 0)
                        .transition(.identity)
                        .zIndex(2)
                    chrome(top: Self.reservedTop(geo.safeAreaInsets.top, landscape: geo.size.width > geo.size.height),
                           bottom: max(bottomInsetSeen, geo.safeAreaInsets.bottom))
                        .opacity(chromeVisible ? 1 : 0)
                        .allowsHitTesting(state.showChrome)
                        .transition(.identity)
                        .zIndex(2)
                }
                if state.selectingText && !isScrubbing {
                    textBar
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                        .zIndex(3)
                }
                if askingRestart {
                    restartBanner
                        .transition(.move(edge: .top).combined(with: .opacity))
                        .zIndex(5)
                }
                if state.comparing {
                    CompareView(state: state)
                        .transition(.opacity)
                        .zIndex(6)
                }
                if let handOff {
                    handOffBanner(handOff)
                        .transition(.move(edge: .top).combined(with: .opacity))
                        .zIndex(4)
                }
            }
        }
        // Measured on a layer that ignores the keyboard: a keyboard (ours, or another app's in
        // Split View or Slide Over) shortens the safe area, which made a portrait window measure
        // as landscape and switch to two pages. The controls above still move up for it.
        .background {
            GeometryReader { geo in
                Color.clear
                    .onAppear { state.setLandscape(geo.size.width > geo.size.height) }
                    .onChange(of: geo.safeAreaInsets.bottom) { _, inset in
                        if inset > bottomInsetSeen { bottomInsetSeen = inset }
                    }
                    // Only while the app is in front: iOS resizes a backgrounded app to the
                    // other orientation for its App Switcher snapshots, which flipped the layout.
                    .onChange(of: geo.size) { _, size in
                        if scenePhase == .active { state.setLandscape(size.width > size.height) }
                    }
                    .onChange(of: scenePhase) { _, phase in
                        if phase == .active { state.setLandscape(geo.size.width > geo.size.height) }
                    }
            }
            .ignoresSafeArea(.keyboard)
        }
        .opacity(closing ? 0 : 1)
        .scaleEffect(closing ? 0.96 : 1)
        // Clear behind the reader, so the library shows through as it fades after a swipe up.
        .presentationBackground(.clear)
        .animation(.easeInOut(duration: 0.25), value: state.showChrome)
        .animation(.easeInOut(duration: 0.25), value: handOff)
        // Another device read further on while this book is open (#138).
        .onChange(of: model.liveHandOff) { _, live in
            guard let live, live.bookId == state.book.id else { return }
            model.liveHandOff = nil
            if live.handOff.finished || live.handOff.page > state.currentPage { handOff = live.handOff }
        }
        .animation(.easeInOut(duration: 0.25), value: askingRestart)
        .animation(.easeInOut(duration: 0.2), value: state.selectingText)
        .animation(.easeInOut(duration: 0.2), value: state.comparing)
        .animation(.easeInOut(duration: 0.2), value: state.textStatus)
        .sheet(isPresented: $showInfo) {
            BookInfoView(bookId: state.book.id, source: state.source)
                .appStyle()
                .environment(model)
        }
        .fullScreenCover(isPresented: $state.pageTableShown) {
            PageOverview(state: state)
                .appStyle()
                .environment(model)
        }
        .sheet(isPresented: $showCrop) {
            PageCropView(state: state)
                .appStyle()
                .environment(model)
        }
        // Reading direction changed in Book Info while the book is open.
        .onChange(of: liveBook.direction) { _, direction in
            state.adoptDirection(direction.flatMap(ReaderOptions.Direction.init(rawValue:)))
        }
        // Night modes can follow the system appearance (#118).
        .onAppear { state.darkAppearance = colorScheme == .dark }
        .onChange(of: colorScheme) { _, scheme in state.darkAppearance = scheme == .dark }
        // On a view of its own: one more modifier here was too much for the type checker.
        .background {
            keyCommands
                .modifier(ReadingHistoryTracking(state: state, showingCover: showingCover, closing: closing))
        }
        // The time and battery show with the controls, and go with them (#170).
        .statusBarHidden(!state.showChrome)
        .persistentSystemOverlays(state.showChrome ? .automatic : .hidden)
        .onAppear {
            ShelfFlight.shared.readerAppeared(state)
            let bookId = state.book.id, count = state.pageCount
            let appModel = model
            let handOffPrompt = $handOff
            let restartPrompt = $askingRestart, restartWasAsked = $restartAsked
            let wasFinished = state.book.finished, readerState = state
            let coverShown = $showingCover
            if let cover {
                let style = coverStyle, readerState = state
                state.makeCoverPage = { [weak readerState] in
                    let page = UIHostingController(rootView: AnyView(
                        CoverIntroView(intro: cover, waits: false, rightToLeft: readerState?.rightToLeft ?? false,
                                       onForward: {}, onToggleChrome: {}, onClose: { _ in }, identifier: "reader-cover-page")
                            .environment(\.coverStyle, style)
                    ))
                    page.safeAreaRegions = []
                    page.view.backgroundColor = .clear
                    return page
                }
            }
            // After the last page: the next book where this one was opened from (#83).
            if let next = model.nextBook(after: bookId) {
                let style = coverStyle
                let coverURL = model.thumbnails[next.book.id], revision = model.coverRevision[next.book.id] ?? 0
                state.makeEndPage = { [weak readerState] in
                    let page = UIHostingController(rootView: AnyView(
                        NextBookPage(next: next, finishedId: bookId, coverURL: coverURL, coverRevision: revision,
                                     onBack: { readerState?.leaveEndPage() })
                            .environment(\.coverStyle, style)
                            .environment(appModel)
                    ))
                    page.safeAreaRegions = []
                    page.view.backgroundColor = .clear
                    return page
                }
            }
            state.onOptionsChange = { [weak appModel] options in
                appModel?.saveReaderOptions(bookId: bookId, options: options)
            }
            state.onBookmarksChange = { [weak appModel] pages in
                appModel?.savePageBookmarks(bookId: bookId, pages: pages)
            }
            state.onPageTableChange = { [weak appModel] table in
                appModel?.savePageTable(bookId: bookId, table: table)
            }
            state.onPageChange = { [weak appModel] page, finished in
                appModel?.saveProgress(bookId: bookId, page: page, pageCount: count, finished: finished)
                // Reading history (#181): the reader's own moves count as reading.
                appModel?.noteReading(readerState, wasFinished: wasFinished)
                // Turning the page answers the hand-off question too.
                if handOffPrompt.wrappedValue != nil { handOffPrompt.wrappedValue = nil }
                // A Read book, turned to any page but the last: ask whether to read it again.
                if wasFinished, !restartWasAsked.wrappedValue, !readerState.isOnLastScreen {
                    restartWasAsked.wrappedValue = true
                    restartPrompt.wrappedValue = true
                }
                // Moving to another page (the scrubber, a hand-off jump) moves past the cover
                // too. Only the reader's own moves count: the layout settling as the book opens
                // (page sizes read, the screen's orientation) also renumbers the screens, and
                // ending the cover then made it show for less time on some books than others.
                if coverShown.wrappedValue {
                    withAnimation(.easeOut(duration: 0.55)) { coverShown.wrappedValue = false }
                }
            }
            scrubPage = Double(state.currentPage)
            // Record that the book was opened, so it shows under Continue Reading. Not while
            // the cover shows: opening a book to its cover and closing it doesn't count as
            // reading (see onDisappear).
            if !showingCover {
                model.saveProgress(bookId: bookId, page: state.currentPage, pageCount: count, finished: state.isOnLastScreen && state.spreads.count > 1)
                model.noteReading(state, wasFinished: wasFinished)
            }
            state.prefetch()
        }
        .onDisappear {
            // Last, once the library has the final position.
            defer { ShelfFlight.shared.readerDisappeared(state) }
            state.cancel()
            model.endReading(state)
            // Closing anywhere but the cover counts as reading, even on the first page. From
            // the cover nothing is saved: an unread book stays unread, and a book read before
            // keeps the page it was left on.
            if !showingCover {
                model.saveProgress(bookId: state.book.id, page: state.currentPage, pageCount: state.pageCount,
                                   finished: state.isOnLastScreen && state.spreads.count > 1,
                                   immediately: true)
            }
        }
        .onChange(of: state.currentSpread) { _, _ in
            if !isScrubbing { scrubPage = Double(state.currentPage) }
        }
        // A panel goes with the controls, and doesn't come back with them.
        .onChange(of: state.showChrome) { _, shown in
            if !shown { openPanel = nil }
            fadeChrome(shown)
        }
        .onChange(of: state.closeRequested) { _, requested in
            if requested, !closeToShelf() { fadeOut() }
        }
        // Back from the first page, by a tap or a swipe: the pager has turned to its copy of
        // the cover, and the reader's cover replaces it at once. Fading it in over an
        // identical copy doubled the shadows and darkened the cover for a moment.
        .onChange(of: state.coverRequested) { _, requested in
            guard requested else { return }
            state.coverRequested = false
            var transaction = Transaction()
            transaction.disablesAnimations = true
            withTransaction(transaction) {
                coverWaits = true
                state.showChrome = false
                showingCover = true
            }
        }
        .task {
            // A book read before: show the cover for a moment while the pages load beneath it.
            guard showingCover, !coverWaits else { return }
            try? await Task.sleep(for: .milliseconds(550))
            endIntro()
        }
        .task(id: isScrubbing ? Int(scrubPage) : -1) {
            guard isScrubbing else { scrubThumbnail = nil; return }
            let page = Int(scrubPage)
            try? await Task.sleep(for: .milliseconds(40))
            if Task.isCancelled { return }
            if let image = await state.thumbnail(for: page), !Task.isCancelled { scrubThumbnail = image }
        }
    }

    /// Fades the controls in or out where they stand (#170): put in place unseen, then faded
    /// in; faded out, then taken away without an animation.
    private func fadeChrome(_ shown: Bool) {
        if shown {
            chromeMounted = true
            DispatchQueue.main.async {
                withAnimation(.easeInOut(duration: 0.25)) { chromeVisible = true }
            }
        } else {
            withAnimation(.easeInOut(duration: 0.25)) {
                chromeVisible = false
            } completion: {
                guard !state.showChrome else { return }
                var transaction = Transaction()
                transaction.disablesAnimations = true
                withTransaction(transaction) { chromeMounted = false }
            }
        }
    }

    private func endIntro() {
        guard showingCover else { return }
        withAnimation(.easeOut(duration: 0.55)) { showingCover = false }
    }

    /// Keyboard control (#145), for a Mac or an iPad with a keyboard. Invisible buttons, so the
    /// shortcuts also show in the list an iPad shows while ⌘ is held.
    private var keyCommands: some View {
        let rtl = state.rightToLeft
        return Group {
            // The arrows act like taps on that side of the page, so for manga left goes forward.
            Button(rtl ? "Next Page" : "Previous Page") { keyTurn(left: true) }
                .keyboardShortcut(.leftArrow, modifiers: [])
            Button(rtl ? "Previous Page" : "Next Page") { keyTurn(left: false) }
                .keyboardShortcut(.rightArrow, modifiers: [])
            Button("Next Page") { keyTurn(left: rtl) }
                .keyboardShortcut(.space, modifiers: [])
            Button("Previous Page") { keyTurn(left: !rtl) }
                .keyboardShortcut(.space, modifiers: .shift)
            // Closes an open panel first; with nothing open, the book.
            Button("Close Book") {
                if openPanel != nil { openPanel = nil } else if !closing, !showInfo, !showCrop, !state.pageTableShown { close() }
            }
            .keyboardShortcut(.escape, modifiers: [])
        }
        .opacity(0)
        .frame(width: 0, height: 0)
        .accessibilityHidden(true)
    }

    /// A page turn from the keyboard: the same as a tap on that side of the page. On the
    /// cover, forward opens the book, as a tap does.
    private func keyTurn(left: Bool) {
        // Not behind Book Info or the crop sheet, which keep the keys' responder chain.
        guard !state.comparing, !closing, !showInfo, !showCrop, !state.pageTableShown else { return }
        if showingCover {
            if left == state.rightToLeft { endIntro() }
            return
        }
        state.handleTap(atFraction: left ? 0 : 1)
    }

    /// Back to the cover, from the page bar. It stays until the reader moves on.
    private func showCover() {
        coverWaits = true
        state.showChrome = false
        withAnimation(.easeInOut(duration: 0.4)) { showingCover = true }
    }

    /// The close button and Escape.
    private func close() {
        if !closeToShelf() { dismiss() }
    }

    /// Back onto the cover the book was opened from (#127); false if it wasn't opened from one.
    private func closeToShelf() -> Bool {
        guard !goingHome else { return true }
        let departure: ShelfFlight.Departure
        if let page = state.swipedPage {
            departure = .swipedPage(page)
        } else if showingCover, let cover {
            departure = .cover(cover, rightToLeft: state.rightToLeft, lift: coverLift)
        } else {
            departure = .page
        }
        goingHome = ShelfFlight.shared.close(bookId: state.book.id, cover: model.coverNow(for: state.book.id), from: departure) {
            var transaction = Transaction()
            transaction.disablesAnimations = true
            withTransaction(transaction) { model.openBook = nil }
        }
        return goingHome
    }

    /// After a swipe up, when there is no cover to go back to: the page has flown up; fade the
    /// reader to the library and close.
    private func fadeOut() {
        guard !closing else { return }
        withAnimation(.easeOut(duration: 0.25)) { closing = true }
        Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(250))
            // Already faded: close without the slide-down of the close button.
            var transaction = Transaction()
            transaction.disablesAnimations = true
            withTransaction(transaction) { model.openBook = nil }
        }
    }

    /// Asks whether a Read book is being read again. Yes makes it Reading from this page
    /// (reaching the last page makes it Read again); No leaves it Read.
    private var restartBanner: some View {
        VStack {
            PromptBanner {
                Image(systemName: "arrow.counterclockwise")
                    .font(.body.weight(.semibold))
                Text("Reset reading progress?")
                    .font(.subheadline.weight(.medium))
            } buttons: {
                Button {
                    askingRestart = false
                    model.saveProgress(bookId: state.book.id, page: state.currentPage, pageCount: state.pageCount,
                                       finished: false, keepFinished: false)
                    // Finishing it again counts in the stats (#181).
                    model.readingHistory.noteReadingAgain()
                } label: {
                    // Inverse text on the black or white accent glass (#55).
                    Text("Yes").foregroundStyle(Color.onAccent)
                }
                .buttonStyle(.glassProminent)
                .accessibilityIdentifier("restart-yes")
                Button("No, Keep as Read") { askingRestart = false }
                    .buttonStyle(.glass)
                    .accessibilityIdentifier("restart-no")
            }
            // Below the menu bar while the controls show.
            .padding(.top, bannerTop)
            Spacer()
        }
    }

    /// Where a prompt sits: under the title and menu bar while they show, however many rows
    /// the bar takes (#143).
    private var bannerTop: CGFloat { state.showChrome ? chromeTopHeight + 26 : 70 }

    @ViewBuilder
    private func handOffBanner(_ handOff: AppModel.HandOff) -> some View {
        if handOff.finished { finishedElsewhereBanner(handOff) } else { jumpBanner(handOff) }
    }

    /// The book was read to the end on another device, which this one heard of late (its
    /// copy of the book's record was behind). The book is Read; closing is offered.
    private func finishedElsewhereBanner(_ handOff: AppModel.HandOff) -> some View {
        VStack {
            PromptBanner {
                Image(systemName: "checkmark.circle")
                    .font(.body.weight(.semibold))
                Text("You finished this book on \(handOff.deviceName)")
                    .font(.subheadline.weight(.medium))
            } buttons: {
                Button {
                    self.handOff = nil
                    if !closeToShelf() { fadeOut() }
                } label: {
                    Text("Close Book").foregroundStyle(Color.onAccent)
                }
                .buttonStyle(.glassProminent)
                .accessibilityIdentifier("handoff-close")
                Button("Keep Reading") { self.handOff = nil }
                    .buttonStyle(.glass)
            }
            .padding(.top, bannerTop)
            Spacer()
        }
    }

    private func jumpBanner(_ handOff: AppModel.HandOff) -> some View {
        VStack {
            PromptBanner {
                Image(systemName: "arrow.triangle.2.circlepath")
                    .font(.body.weight(.semibold))
                Text("Jump to page \(handOff.page + 1) from \(handOff.deviceName)?")
                    .font(.subheadline.weight(.medium))
            } buttons: {
                Button {
                    self.handOff = nil
                    state.jump(toPage: handOff.page)
                } label: {
                    // Inverse text on the black or white accent glass (#55).
                    Text("Jump").foregroundStyle(Color.onAccent)
                }
                .buttonStyle(.glassProminent)
                .accessibilityIdentifier("handoff-jump")
                Button("Not Now") { self.handOff = nil }
                    .buttonStyle(.glass)
            }
            // Below the menu bar while the controls show.
            .padding(.top, bannerTop)
            Spacer()
        }
    }

    /// A soft band behind the status bar while it shows (#170), so the time and battery read
    /// over any page: light behind dark text, dark behind light text.
    private var statusBarScrim: some View {
        GeometryReader { geo in
            let band = Color.themeBackground
            LinearGradient(colors: [band.opacity(0.75), band.opacity(0)], startPoint: .top, endPoint: .bottom)
                .frame(height: geo.safeAreaInsets.top + 14)
                .offset(y: -geo.safeAreaInsets.top)
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    /// Room above the controls for the status bar, the same whether it shows or not (#170).
    /// The status bar comes and goes with the controls, and the safe area with it: the
    /// controls laid out in the safe area jumped down and up as they faded. A notch or
    /// Dynamic Island keeps its inset either way; elsewhere the status bar's height is kept.
    static func reservedTop(_ inset: CGFloat, landscape: Bool) -> CGFloat {
        if DeviceKind.isMac || inset >= 40 { return inset }
        // An iPhone hides the status bar in landscape anyway.
        if DeviceKind.isPhone { return landscape ? inset : max(inset, 20) }
        return max(inset, 24)
    }

    /// The window's bottom safe area as the reader opens (the library's, with the home
    /// indicator showing).
    static func windowBottomInset() -> CGFloat {
        let windows = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.flatMap(\.windows)
        return (windows.first { $0.isKeyWindow } ?? windows.first)?.safeAreaInsets.bottom ?? 0
    }

    private func chrome(top: CGFloat, bottom: CGFloat) -> some View {
        GlassEffectContainer(spacing: 16) {
            VStack {
                // Apart enough that the glass of the title and the bar don't run together.
                VStack(spacing: 22) {
                    topBar
                    ReaderMenuBar(items: ReaderBarItem.items(state: state, book: liveBook, model: model) {
                        showCrop = true
                    }, openPanel: $openPanel)
                }
                .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { chromeTopHeight = $0 }
                Spacer()
                if isScrubbing {
                    scrubPreview
                        .transition(.scale(scale: 0.9).combined(with: .opacity))
                }
                bottomBar
            }
            .animation(.easeOut(duration: 0.15), value: isScrubbing)
            .padding(.horizontal, 20)
            .padding(.vertical, 12)
            .padding(.top, top)
            .padding(.bottom, bottom)
            // Laid out from the edges of the screen, so the status bar and the home indicator
            // coming and going with the controls can't move them.
            .ignoresSafeArea(.container, edges: [.top, .bottom])
        }
    }

    private var topBar: some View {
        HStack(spacing: 12) {
            Button {
                close()
            } label: {
                Image(systemName: "xmark").font(.body.weight(.semibold)).frame(width: 28, height: 28)
            }
            .buttonStyle(.glass)
            .buttonBorderShape(.circle)
            .accessibilityLabel("Close")
            .accessibilityIdentifier("reader-close")

            Spacer(minLength: 0)
            Text(state.book.title)
                .font(.headline)
                .lineLimit(1)
                .padding(.horizontal, 16)
                .padding(.vertical, 10)
                .glassEffect(in: .capsule)
            Spacer(minLength: 0)

            // Acts on the page on screen, like Select Text beside it (#92).
            SharePageButton(state: state)

            if PageTextAnalyzer.isSupported {
                // Lit while Select Text is on.
                if state.selectingText {
                    selectTextButton.buttonStyle(.glassProminent).foregroundStyle(Color.onAccent)
                } else {
                    selectTextButton.buttonStyle(.glass)
                }
            }

            Button {
                showInfo = true
            } label: {
                Image(systemName: "info").font(.body.weight(.semibold)).frame(width: 28, height: 28)
            }
            .buttonStyle(.glass)
            .buttonBorderShape(.circle)
            .accessibilityLabel("Book Info")
            .accessibilityIdentifier("reader-info")
        }
    }

    private var selectTextButton: some View {
        Button {
            state.selectingText.toggle()
        } label: {
            Image(systemName: "text.viewfinder").font(.body.weight(.semibold)).frame(width: 28, height: 28)
        }
        .buttonBorderShape(.circle)
        .accessibilityLabel(state.selectingText ? "Stop Selecting Text" : "Select Text")
        .accessibilityIdentifier("reader-select-text")
    }

    /// While Select Text is on: what Live Text found, Copy All, and Done.
    private var textBar: some View {
        VStack {
            Spacer()
            PromptBanner {
                Group {
                    switch state.textStatus {
                    case .idle, .searching:
                        ProgressView().controlSize(.small)
                        Text("Finding text…")
                    case .found:
                        Image(systemName: "text.viewfinder")
                        Text(copiedText ? "Copied" : "Touch and hold text to select it")
                    case .none:
                        Image(systemName: "text.badge.xmark")
                        Text("No text found on this page")
                    case .partial:
                        Image(systemName: "text.badge.xmark")
                        Text(copiedText ? "Copied" : "No text found on one page")
                    case .failed:
                        Image(systemName: "exclamationmark.triangle")
                        Text(copiedText ? "Copied" : "A page couldn’t be read")
                    }
                }
                .font(.subheadline.weight(.medium))
            } buttons: {
                if [ReaderState.TextStatus.failed, .none, .partial].contains(state.textStatus) {
                    Button("Try Again", systemImage: "arrow.clockwise") { state.retryText() }
                        .buttonStyle(.glass)
                        .accessibilityIdentifier("reader-text-retry")
                }
                Button("Copy All", systemImage: "doc.on.doc") {
                    let text = state.currentTranscript()
                    guard !text.isEmpty else { return }
                    UIPasteboard.general.string = text
                    copiedText = true
                    Task {
                        try? await Task.sleep(for: .seconds(1.5))
                        copiedText = false
                    }
                }
                .buttonStyle(.glass)
                .disabled(![ReaderState.TextStatus.found, .partial, .failed].contains(state.textStatus))
                .accessibilityIdentifier("reader-copy-text")
                Button { state.selectingText = false } label: {
                    Text("Done").foregroundStyle(Color.onAccent)
                }
                    .buttonStyle(.glassProminent)
                    .accessibilityIdentifier("reader-text-done")
            }
            // Above the page bar when the controls show.
            .padding(.bottom, state.showChrome ? 88 : 24)
        }
        .animation(.easeInOut(duration: 0.2), value: state.showChrome)
    }

    /// The page under the scrubber, shown while dragging it.
    private var scrubPreview: some View {
        VStack(spacing: 6) {
            Group {
                if let scrubThumbnail {
                    Image(uiImage: scrubThumbnail).resizable().scaledToFit()
                } else {
                    Color.white.opacity(0.08).aspectRatio(2.0 / 3.0, contentMode: .fit)
                        .overlay { ProgressView() }
                }
            }
            .frame(height: 180)
            .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
            Text("Page \(Int(scrubPage) + 1)")
                .font(.caption.monospacedDigit().weight(.semibold))
        }
        .padding(10)
        .glassEffect(in: .rect(cornerRadius: 16))
        .accessibilityIdentifier("reader-scrub-preview")
    }

    /// The cover, as when the book opened. It sits at the start of the page bar: the left
    /// for left-to-right books, the right for manga, where the bar runs the other way.
    @ViewBuilder
    private var coverButton: some View {
        if let cover {
            Button(action: showCover) {
                Image(uiImage: cover.image)
                    .resizable()
                    .aspectRatio(contentMode: .fill)
                    .frame(width: 24, height: 34)
                    .clipShape(RoundedRectangle(cornerRadius: 3, style: .continuous))
                    .overlay(RoundedRectangle(cornerRadius: 3, style: .continuous).strokeBorder(Color.ink.opacity(0.2)))
                    .shadow(color: .black.opacity(0.25), radius: 2, y: 1)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Show Cover")
            .accessibilityIdentifier("reader-show-cover")
        }
    }

    private var bottomBar: some View {
        HStack(spacing: 14) {
            if !state.rightToLeft { coverButton }
            Text(isScrubbing ? "\(Int(scrubPage) + 1) of \(state.pageCount)" : state.pageLabel)
                .font(.subheadline.monospacedDigit())
                .frame(minWidth: 90)
            if state.pageCount > 1 {
                Slider(value: $scrubPage, in: 0...Double(state.pageCount - 1), step: 1) { editing in
                    isScrubbing = editing
                    if !editing { state.jump(toPage: Int(scrubPage)) }
                }
                // Manga scrubs from right to left, like the pages.
                .environment(\.layoutDirection, state.rightToLeft ? .rightToLeft : .leftToRight)
                .accessibilityIdentifier("reader-scrubber")
                // Bookmarked pages, as small marks above the track.
                .overlay(alignment: .top) {
                    BookmarkTicks(pages: state.bookmarks, pageCount: state.pageCount, rightToLeft: state.rightToLeft)
                }
            }
            if state.rightToLeft { coverButton }
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 12)
        .glassEffect(in: .capsule)
        .frame(maxWidth: 720)
    }
}

/// A glass prompt in the reader: one capsule line where it fits, otherwise the message over
/// its buttons, so it fits an iPhone in portrait (#143).
private struct PromptBanner<Message: View, Buttons: View>: View {
    @ViewBuilder let message: Message
    @ViewBuilder let buttons: Buttons

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 12) {
                message
                buttons
            }
            .padding(.leading, 18)
            .padding(.trailing, 8)
            .padding(.vertical, 8)
            .fixedSize()
            .glassEffect(in: .capsule)

            VStack(alignment: .leading, spacing: 12) {
                HStack(spacing: 12) { message }
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 12) {
                    Spacer(minLength: 0)
                    buttons
                }
            }
            .padding(14)
            .glassEffect(in: .rect(cornerRadius: 24))
        }
        .padding(.horizontal, 16)
    }
}

/// Small orange marks above the page scrubber at the bookmarked pages.
private struct BookmarkTicks: View {
    let pages: [Int]
    let pageCount: Int
    let rightToLeft: Bool
    /// How far the slider's track starts in from its ends (about half its thumb).
    private let inset: CGFloat = 14

    var body: some View {
        GeometryReader { geo in
            let track = max(0, geo.size.width - inset * 2)
            ForEach(pages, id: \.self) { page in
                let fraction = pageCount > 1 ? CGFloat(page) / CGFloat(pageCount - 1) : 0
                Capsule()
                    .fill(Color.orange)
                    .frame(width: 3, height: 8)
                    .position(x: inset + track * (rightToLeft ? 1 - fraction : fraction), y: -4)
            }
        }
        .frame(height: 0)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// Reading history (#181): past the cover counts as reading; leaving the app ends the session,
/// and coming back starts another.
private struct ReadingHistoryTracking: ViewModifier {
    let state: ReaderState
    let showingCover: Bool
    let closing: Bool
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase

    func body(content: Content) -> some View {
        content
            .onChange(of: showingCover) { _, shown in
                if !shown { model.noteReading(state, wasFinished: state.book.finished) }
            }
            .onChange(of: scenePhase) { _, phase in
                if phase == .background {
                    model.readingHistory.endReading()
                } else if phase == .active, !showingCover, !closing {
                    model.noteReading(state, wasFinished: state.book.finished, resumed: true)
                }
            }
    }
}
