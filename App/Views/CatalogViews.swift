import LibraryKit
import SwiftUI

/// An OPDS catalogue saved on this device (#154). The password is in the Keychain.
struct CatalogEntry: Codable, Hashable, Identifiable {
    var id = UUID().uuidString
    var name: String
    var url: String
    var user: String

    var keychainAccount: String { "catalog.\(id)" }

    func client() -> OPDSClient? {
        URL(string: url).map { OPDSClient(rootURL: $0, user: user, password: Keychain.password(for: keychainAccount) ?? "") }
    }

    static let storageKey = "catalogs.list"

    static func load() -> [CatalogEntry] {
        guard let data = UserDefaults.standard.data(forKey: storageKey) else { return [] }
        return (try? JSONDecoder().decode([CatalogEntry].self, from: data)) ?? []
    }

    static func save(_ list: [CatalogEntry]) {
        if let data = try? JSONEncoder().encode(list) { UserDefaults.standard.set(data, forKey: storageKey) }
    }
}

/// Books being downloaded from catalogues, one at a time, into the open library.
@MainActor
@Observable
final class CatalogDownloads {
    enum State: Equatable { case queued, downloading(Double), done, failed(String) }
    private(set) var states: [String: State] = [:]
    @ObservationIgnored private var queue: [(key: String, client: OPDSClient, url: URL, destination: URL)] = []
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored var onFinished: (() -> Void)?

    func state(_ key: String) -> State? { states[key] }

    func enqueue(key: String, client: OPDSClient, url: URL, destination: URL) {
        switch states[key] {
        case .queued, .downloading, .done: return
        default: break
        }
        states[key] = .queued
        queue.append((key, client, url, destination))
        guard task == nil else { return }
        task = Task { [weak self] in
            while let self, !self.queue.isEmpty {
                let job = self.queue.removeFirst()
                self.states[job.key] = .downloading(0)
                do {
                    let destination = BookImport.freeURL(for: job.destination.lastPathComponent, in: job.destination.deletingLastPathComponent())
                    try await job.client.download(job.url, to: destination) { fraction in
                        Task { @MainActor [weak self] in
                            if case .downloading = self?.states[job.key] { self?.states[job.key] = .downloading(fraction) }
                        }
                    }
                    self.states[job.key] = .done
                } catch {
                    self.states[job.key] = .failed(error.localizedDescription)
                }
                if self.queue.isEmpty { self.onFinished?() }
            }
            self?.task = nil
        }
    }
}

/// Settings › Libraries › Catalogues, and Browse Catalogues… in the sidebar's library menu.
struct CatalogsView: View {
    @Environment(AppModel.self) private var model
    @State private var catalogs = CatalogEntry.load()
    @State private var adding = false
    @State private var name = ""
    @State private var url = ""
    @State private var user = ""
    @State private var password = ""

    var body: some View {
        ThemedListView {
            Section {
                ForEach(catalogs) { catalog in
                    if let client = catalog.client(), let root = URL(string: catalog.url) {
                        NavigationLink {
                            CatalogFeedView(catalog: catalog, client: client, url: root)
                        } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(catalog.name)
                                Text(catalog.url).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                            }
                        }
                    }
                }
                .onDelete { offsets in
                    for i in offsets { Keychain.delete(catalogs[i].keychainAccount) }
                    catalogs.remove(atOffsets: offsets)
                    CatalogEntry.save(catalogs)
                }
                Button("Add Catalogue…", systemImage: "plus") {
                    name = ""; url = ""; user = ""; password = ""
                    adding = true
                }
                .accessibilityIdentifier("add-catalog")
            } footer: {
                Text("OPDS catalogues from Komga, Kavita, Calibre, calibre-web, Ubooquity and other servers. Books you download go into \(model.libraryName), in a folder named after the catalogue.")
            }
        }
        .navigationTitle("Catalogues")
        .sheet(isPresented: $adding) {
            NavigationStack {
                ThemedForm {
                    Section {
                        TextField("https://komga.local/opds/v1.2/catalog", text: $url)
                            .keyboardType(.URL)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                    } header: {
                        Text("Catalogue Address")
                    } footer: {
                        Text("Komga: /opds/v1.2/catalog. Kavita: the OPDS address in your user settings (it includes your API key). Calibre: /opds.")
                    }
                    Section("Sign In (if needed)") {
                        TextField("User Name", text: $user)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        SecureField("Password", text: $password)
                    }
                    Section { TextField("Name (optional)", text: $name) }
                }
                .navigationTitle("Add Catalogue")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) { Button("Cancel") { adding = false } }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("Add") {
                            var text = url.trimmingCharacters(in: .whitespacesAndNewlines)
                            if !text.contains("://") { text = "https://" + text }
                            let host = URL(string: text)?.host() ?? text
                            let entry = CatalogEntry(name: name.isEmpty ? host : name, url: text, user: user.trimmingCharacters(in: .whitespaces))
                            Keychain.setPassword(password, for: entry.keychainAccount)
                            catalogs.append(entry)
                            CatalogEntry.save(catalogs)
                            adding = false
                        }
                        .disabled(url.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                }
            }
            .appStyle()
        }
    }
}

/// One page of a catalogue: folders to open and books to download.
struct CatalogFeedView: View {
    let catalog: CatalogEntry
    let client: OPDSClient
    let url: URL
    @Environment(AppModel.self) private var model
    @State private var feed: OPDSFeed?
    @State private var entries: [OPDSEntry] = []
    @State private var next: URL?
    @State private var error: String?
    @State private var searchTemplate: String?
    @State private var search = ""
    @State private var loadingMore = false

    var body: some View {
        ThemedListView {
            if let error {
                Label(error, systemImage: "exclamationmark.triangle").foregroundStyle(.red)
            }
            ForEach(entries) { entry in
                if let link = entry.navigationURL {
                    NavigationLink {
                        CatalogFeedView(catalog: catalog, client: client, url: link)
                    } label: {
                        Label(entry.title, systemImage: "folder")
                    }
                } else if entry.acquisition != nil {
                    CatalogBookRow(entry: entry, client: client, state: model.catalogDownloads.state(entry.id)) { download(entry) }
                }
            }
            if let next {
                Button(loadingMore ? "Loading…" : "Load More") { Task { await loadMore(next) } }
                    .disabled(loadingMore)
            }
        }
        .overlay { if feed == nil && error == nil { ProgressView() } }
        .navigationTitle(feed?.title ?? catalog.name)
        .searchable(text: $search, placement: .navigationBarDrawer, prompt: "Search \(catalog.name)")
        .onSubmit(of: .search) { runSearch() }
        .toolbar {
            let books = entries.filter { $0.acquisition != nil }
            if books.count > 1 {
                ToolbarItem(placement: .primaryAction) {
                    Button("Download All (\(books.count))") { books.forEach(download) }
                }
            }
        }
        .task { await load() }
    }

    private func load() async {
        guard feed == nil else { return }
        do {
            let feed = try await client.feed(url)
            self.feed = feed
            entries = feed.entries
            next = feed.nextURL
            searchTemplate = await client.searchTemplate(for: feed)
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func loadMore(_ url: URL) async {
        loadingMore = true
        defer { loadingMore = false }
        do {
            let page = try await client.feed(url)
            entries += page.entries.filter { new in !entries.contains { $0.id == new.id } }
            next = page.nextURL
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func runSearch() {
        let terms = search.trimmingCharacters(in: .whitespaces)
        guard !terms.isEmpty else { return }
        guard let template = searchTemplate, let searchURL = OPDSParser.searchURL(template: template, terms: terms) else {
            error = "This catalogue doesn't offer search."
            return
        }
        Task {
            feed = nil
            entries = []
            next = nil
            error = nil
            do {
                let found = try await client.feed(searchURL)
                feed = OPDSFeed(title: "“\(terms)”", entries: found.entries, links: found.links)
                entries = found.entries
                next = found.nextURL
            } catch {
                self.error = error.localizedDescription
            }
        }
    }

    /// Downloads into the open library, in Catalogue/Feed title/.
    private func download(_ entry: OPDSEntry) {
        guard let link = entry.acquisition, let fileName = entry.fileName, let root = model.libraryURL else { return }
        guard model.currentLibrary?.source.isWritable != false else {
            error = "“\(model.libraryName)” is read from a server. Open a library on this device or a Files folder to download into it."
            return
        }
        func clean(_ text: String) -> String {
            let cleaned = text.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
                .trimmingCharacters(in: CharacterSet(charactersIn: ". ").union(.whitespacesAndNewlines))
            return cleaned.isEmpty ? "Downloads" : cleaned
        }
        var folder = root.appendingPathComponent(clean(catalog.name), isDirectory: true)
        if let title = feed?.title, title != catalog.name, !title.hasPrefix("“") { folder.appendPathComponent(clean(title), isDirectory: true) }
        model.catalogDownloads.onFinished = { [weak model] in model?.rescanSoon() }
        model.catalogDownloads.enqueue(key: entry.id, client: client, url: link.url, destination: folder.appendingPathComponent(clean(fileName)))
    }
}

struct CatalogBookRow: View {
    let entry: OPDSEntry
    let client: OPDSClient
    let state: CatalogDownloads.State?
    let download: () -> Void
    @State private var thumbnail: UIImage?

    var body: some View {
        HStack(spacing: 12) {
            Group {
                if let thumbnail {
                    Image(uiImage: thumbnail).resizable().scaledToFill()
                } else {
                    Rectangle().fill(.quaternary)
                }
            }
            .frame(width: 44, height: 62)
            .clipShape(RoundedRectangle(cornerRadius: 4))
            VStack(alignment: .leading, spacing: 2) {
                Text(entry.title).lineLimit(2)
                if let author = entry.author { Text(author).font(.caption).foregroundStyle(.secondary) }
                if case .failed(let message) = state { Text(message).font(.caption).foregroundStyle(.red) }
            }
            Spacer()
            switch state {
            case .queued:
                ProgressView()
            case .downloading(let fraction):
                ProgressView(value: fraction).progressViewStyle(.circular)
            case .done:
                Image(systemName: "checkmark.circle.fill").accessibilityLabel("Downloaded")
            default:
                Button(action: download) {
                    Image(systemName: "arrow.down.circle").font(.title2)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Download")
            }
        }
        .task(id: entry.thumbnailURL) {
            guard thumbnail == nil, let url = entry.thumbnailURL, let data = try? await client.data(url) else { return }
            // Decoded off the main thread, so a catalog list scrolls smoothly as covers arrive.
            thumbnail = await Task.detached(priority: .userInitiated) {
                UIImage(data: data)?.preparingThumbnail(of: CGSize(width: 132, height: 186))
            }.value
        }
    }
}
