import SwiftUI

struct RootView: View {
    @Environment(AppModel.self) private var model
    @AppStorage(SettingsKeys.coverShape) private var coverShape: CoverShape = .comic
    @AppStorage(SettingsKeys.coverShadow) private var coverShadow: Double = CoverStyle.defaultShadowStrength
    @AppStorage(SettingsKeys.coverShadowDirection) private var shadowDirection: CoverShadowDirection = .around
    @AppStorage(SettingsKeys.roundedCorners) private var roundedCorners = true
    var coverInfo = CoverInfoSettings()
    /// Whether the sidebar is out over the library. The toolbar's sidebar button and the
    /// swipes both change it.
    @State private var sidebarShown = false
    /// The reader restore (#66) is tried once, when the library is first ready.
    @State private var restoreTried = false

    var body: some View {
        @Bindable var model = model
        Group {
            switch model.phase {
            case .starting:
                ProgressView()
            case .needsFolder:
                WelcomeView()
            case .ready:
                // The sidebar floats over the library instead of sitting beside it (#56).
                SidebarOverlay(isShown: $sidebarShown, edgeSwipeEnabled: model.libraryPath.isEmpty) {
                    NavigationStack(path: $model.libraryPath) {
                        Group {
                            switch model.selection ?? .all {
                            case .series: SeriesGridView()
                            case .authors: SeriesGridView(kind: .authors)
                            case .publishers: SeriesGridView(kind: .publishers)
                            case .folders: FolderBrowserView()
                            case let item: LibraryGridView(item: item)
                            }
                        }
                        .toolbar { SidebarButton() }
                        .themedScreen()
                        .navigationDestination(for: SidebarItem.self) {
                            LibraryGridView(item: $0).toolbar { SidebarButton() }.themedScreen()
                        }
                    }
                    // Start from the top of the stack when another sidebar item is picked.
                    .id(model.selection)
                    .overlay(alignment: .bottomTrailing) { ResumeButton() }
                    // Books dragged in from Files or another app are copied into the open folder (#151).
                    .dropDestination(for: DroppedBook.self) { items, _ in
                        model.importBooks(items.map(\.url), temporary: true)
                        return !items.isEmpty
                    }
                    .overlay(alignment: .top) { ImportProgressPill() }
                } sidebar: {
                    SidebarView()
                }
                .environment(\.sidebarToggle, SidebarToggleAction(
                    toggle: { withAnimation(.snappy(duration: 0.28)) { sidebarShown.toggle() } },
                    close: { withAnimation(.snappy(duration: 0.28)) { sidebarShown = false } }
                ))
                // Picking something in the sidebar puts it away: a short pause so the new
                // highlight shows first, then a slower slide out.
                .onChange(of: model.selection) {
                    guard sidebarShown else { return }
                    Task { @MainActor in
                        try? await Task.sleep(for: .milliseconds(250))
                        withAnimation(.easeInOut(duration: 0.45)) { sidebarShown = false }
                    }
                }
            }
        }
        .themedScreen()
        .onChange(of: model.openBook?.id) { _, id in
            ReaderRestore.note(bookId: id)
        }
        // Once the library is showing (and its position restored underneath), back into the
        // book that was open when the app last ended.
        .task(id: model.phase) {
            guard model.phase == .ready, !restoreTried else { return }
            restoreTried = true
            guard let id = ReaderRestore.savedBook else { return }
            await model.restoreReader(bookId: id)
            if model.openBook == nil { ReaderRestore.clear() }
        }
        // One presentation for the whole time the reader is open: Read Now on a last page
        // swaps the next book in without going back to the library (#83).
        .fullScreenCover(item: Binding(
            get: { model.openBook.map(ReaderPresentation.init) },
            set: { if $0 == nil { model.openBook = nil } }
        )) { presented in
            let open = presented.open
            ReaderScreen(book: open.book, source: open.source, options: open.options, defaults: model.readerDefaults, handOff: open.handOff, intro: open.intro, bookmarks: open.bookmarks, pageTable: open.pageTable)
                .appStyle()
                // Handed in again: a Mac running the iPad app (#145) presented the reader
                // without the app's environment and crashed.
                .environment(model)
                .id(open.id)
        }
        // Beneath a flying cover (#127) nothing animates, the reader's own slide included.
        .transaction { if ShelfFlight.shared.isFlying { $0.disablesAnimations = true } }
        // Reading history and stats (#181).
        .fullScreenCover(isPresented: $model.statsShown) {
            ReadingStatsView()
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.bookInfo) { ref in
            BookInfoView(bookId: ref.id)
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.tagEditor) { request in
            TagEditorView(bookIds: request.ids)
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.smartEditor) { request in
            SmartListEditor(listId: request.listId, initial: request.filter)
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.listPicker) { request in
            ReadingListPicker(bookIds: request.ids)
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.dataEditor) { request in
            BookDataEditorView(bookIds: request.ids, seriesName: request.seriesName)
                .appStyle()
                .environment(model)
        }
        .sheet(item: $model.lookupRequest) { request in
            OnlineLookupView(bookIds: request.ids, seriesName: request.seriesName)
                .appStyle()
                .environment(model)
        }
        // Open In, the share sheet, Mail and AirDrop (#151).
        .onOpenURL { model.handleOpenURL($0) }
        .alert(model.pendingOpenURLs.count == 1 ? "Add This Book?" : "Add These Books?", isPresented: $model.importPrompt) {
            Button("Cancel", role: .cancel) { model.pendingOpenURLs = [] }
            Button("Add") { model.importPendingOpenURLs() }
        } message: {
            let folder = model.importFolderPath
            Text("\(model.pendingOpenURLs.map(\.lastPathComponent).joined(separator: ", ")) will be copied into \(folder.isEmpty ? model.libraryName : folder).")
        }
        .fileImporter(isPresented: $model.importerShown, allowedContentTypes: BookImport.contentTypes, allowsMultipleSelection: true) { result in
            if case .success(let urls) = result { model.importBooks(urls) }
        }
        .sheet(isPresented: $model.catalogsShown) {
            NavigationStack {
                CatalogsView()
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) {
                            Button("Done") { model.catalogsShown = false }
                        }
                    }
            }
            .appStyle()
            .environment(model)
        }
        .sheet(isPresented: $model.wifiUploadShown) {
            WiFiUploadView().appStyle().environment(model)
        }
        .sheet(isPresented: $model.librariesShown) {
            NavigationStack {
                LibrariesView()
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) {
                            Button("Done") { model.librariesShown = false }
                        }
                    }
            }
            .appStyle()
            .environment(model)
        }
        .fullScreenCover(item: $model.coverEditor) { request in
            CoverEditorView(book: request.book, initialEdit: request.initialEdit)
                .appStyle()
                .environment(model)
        }
        .alert("Something went wrong", isPresented: Binding(
            get: { model.errorMessage != nil },
            set: { if !$0 { model.errorMessage = nil } }
        )) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(model.errorMessage ?? "")
        }
        .environment(\.coverStyle, CoverStyle(shape: coverShape, shadowStrength: coverShadow, shadowDirection: shadowDirection, roundedCorners: roundedCorners))
        .environment(\.coverInfo, coverInfo.value)
    }
}

struct WelcomeView: View {
    @Environment(AppModel.self) private var model
    @State private var showPicker = false

    var body: some View {
        ContentUnavailableView {
            Label("Choose Your Comics Folder", systemImage: "books.vertical")
        } description: {
            Text("Pick the folder that holds your comics, such as iCloud Drive › Comics. Books stay where they are; nothing in the folder is changed. No folder yet? Keep books on this \(DeviceKind.name) and add them from Files.")
        } actions: {
            Button { showPicker = true } label: {
                // Inverse text on the black or white accent glass (#55).
                Text("Choose Folder…").foregroundStyle(Color.onAccent)
            }
                .buttonStyle(.glassProminent)
                .controlSize(.large)
            Button("Use the Comic Reader Folder") { Task { await model.useAppFolder() } }
                .buttonStyle(.glass)
            // A library inside the app, for people with no cloud folder (#150).
            Button("Keep Books on This \(DeviceKind.name)") { Task { await model.addDeviceLibrary(named: "Comics") } }
                .buttonStyle(.glass)
                .accessibilityIdentifier("welcome-device-library")
            // Libraries already added, for when the open one could not be reached (#149).
            ForEach(model.libraries) { entry in
                Button("Open \(entry.name)", systemImage: entry.source.systemImage) { Task { await model.switchLibrary(to: entry.id) } }
                    .buttonStyle(.glass)
            }
        }
        .fileImporter(isPresented: $showPicker, allowedContentTypes: [.folder]) { result in
            if case .success(let url) = result {
                Task { await model.choose(folder: url) }
            }
        }
    }
}

/// One glass button that opens the last book; a long press lists recent books.
struct ResumeButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let last = model.lastBook {
            Menu {
                Section("Recently Read") {
                    ForEach(model.recentBooks(limit: 8)) { book in
                        Button {
                            Task { await model.open(book) }
                        } label: {
                            Label(book.title, systemImage: book.status == .read ? "checkmark.circle" : "book")
                        }
                    }
                }
            } label: {
                HStack(spacing: 10) {
                    Image(systemName: "book.fill").font(.title3)
                    VStack(alignment: .leading, spacing: 0) {
                        Text("Resume").font(.headline)
                        Text(last.title).font(.caption).lineLimit(1).opacity(0.85)
                    }
                }
                .frame(maxWidth: 220, alignment: .leading)
                .padding(.horizontal, 6)
                .padding(.vertical, 4)
                // Inverse text on the black or white accent glass (#55).
                .foregroundStyle(Color.onAccent)
            } primaryAction: {
                Task { await model.open(last) }
            }
            .menuStyle(.button)
            .buttonStyle(.glassProminent)
            .buttonBorderShape(.capsule)
            .padding(24)
            .accessibilityIdentifier("resume-button")
            // Out of the way of the search history box, which it would cover (#109).
            .opacity(model.searchHistoryShown ? 0 : 1)
            .allowsHitTesting(!model.searchHistoryShown)
            .animation(.easeInOut(duration: 0.25), value: model.searchHistoryShown)
        }
    }
}

/// Shows how far an import has got (#151).
struct ImportProgressPill: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let status = model.importStatus {
            HStack(spacing: 8) {
                ProgressView()
                Text("Adding \(min(status.done + 1, status.total)) of \(status.total)…")
                    .font(.subheadline.weight(.medium))
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 8)
            .glassEffect(.regular, in: .capsule)
            .padding(.top, 8)
            .transition(.opacity)
        }
    }
}

/// The reader's full-screen presentation, the same one whichever book is open in it.
private struct ReaderPresentation: Identifiable {
    let open: AppModel.OpenBook
    var id: String { "reader" }
}
