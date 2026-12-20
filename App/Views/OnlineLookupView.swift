import ComicCore
import LibraryKit
import SwiftUI

/// Looks books up online (#173, #174): searches the sources turned on in Settings › Online
/// Lookup, then shows what a chosen match would change before anything is applied.
struct OnlineLookupView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let bookIds: Set<String>
    /// Set when a whole series is looked up from its long-press menu.
    var seriesName: String?
    /// False when pushed inside another sheet (Book Info).
    var inSheet = true

    @State private var query = ""
    @State private var searched = ""
    @State private var results: [LookupSource: [LookupResult]] = [:]
    @State private var errors: [LookupSource: String] = [:]
    @State private var searching: Set<LookupSource> = []
    @State private var loaded = false
    /// The search for `searched`. Not tied to the view's lifetime, so opening a result and
    /// coming back does not start it again (#173).
    @State private var searchTask: Task<Void, Never>?
    /// Details and volumes already fetched in this lookup, so each is asked for once.
    @State private var cache = LookupCache()

    private var books: [Book] { bookIds.compactMap { model.book(id: $0) } }
    private var sources: [LookupSource] { model.lookupSettings.enabled }

    var body: some View {
        let content = List {
            Section {
                HStack {
                    Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                    TextField("Title, or ISBN", text: $query)
                        .submitLabel(.search)
                        .autocorrectionDisabled()
                        .textInputAutocapitalization(.never)
                        .onSubmit { searched = query }
                        .accessibilityIdentifier("lookup-query")
                    if !query.isEmpty {
                        Button("Clear", systemImage: "xmark.circle.fill") { query = "" }
                            .labelStyle(.iconOnly)
                            .foregroundStyle(.secondary)
                            .buttonStyle(.plain)
                    }
                }
            } footer: {
                Text(scopeText)
            }

            if sources.isEmpty {
                Section {
                    Text("Every source is turned off. Turn one on in Settings › Online Lookup.")
                        .foregroundStyle(.secondary)
                }
            }

            ForEach(sources) { source in
                Section {
                    if searching.contains(source) {
                        HStack { ProgressView(); Text("Searching…").foregroundStyle(.secondary) }
                    } else if let error = errors[source] {
                        Text(error).foregroundStyle(.secondary)
                    } else if let found = results[source] {
                        if found.isEmpty {
                            Text("Nothing found.").foregroundStyle(.secondary)
                        }
                        ForEach(found.prefix(8)) { result in
                            NavigationLink {
                                LookupMatchView(result: result, bookIds: bookIds, seriesName: seriesName,
                                                searchText: searched, cache: cache, onApplied: { dismiss() })
                            } label: {
                                LookupResultRow(result: result)
                            }
                        }
                    }
                } header: {
                    Text(source.name)
                } footer: {
                    if source == sources.last {
                        Text(sources.map(\.credit).joined(separator: " "))
                    }
                }
            }
        }
        .navigationTitle(seriesName.map { "Look Up \($0)" } ?? "Look Up Online")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if inSheet {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
            }
        }
        .onAppear(perform: load)
        .onChange(of: searched) { _, text in startSearch(text) }

        if inSheet {
            NavigationStack { content }
        } else {
            content
        }
    }

    private var scopeText: String {
        if let seriesName { return "A match fills in every book in \(seriesName)." }
        if bookIds.count > 1 { return "A match fills in the \(bookIds.count) selected books." }
        return "Searches \(sources.map(\.name).joined(separator: ", "))."
    }

    private func load() {
        guard !loaded else { return }
        loaded = true
        let books = books
        let names = Set(books.map(\.series))
        if let seriesName {
            query = seriesName
        } else if names.count == 1, let name = names.first {
            query = name
        } else {
            query = books.first?.info.title ?? books.first?.title ?? ""
        }
        // Starts the search, through onChange(of: searched).
        searched = query
    }

    /// Searches every source once for `text`; a source that failed stays failed until the
    /// text changes or a new lookup starts.
    private func startSearch(_ text: String) {
        searchTask?.cancel()
        searchTask = Task { await search(text) }
    }

    private func search(_ text: String) async {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        let style = model.lookupSettings.nameStyle
        let one = books.count == 1 ? books.first : nil
        var lookup = LookupQuery(text: text, number: one?.number)
        if let isbn = LookupText.isbn(text) {
            lookup.isbn = isbn
        } else if let one, text == one.series {
            lookup.isbn = one.info.isbn
        }
        results = [:]
        errors = [:]
        searching = Set(sources)
        await withTaskGroup(of: (LookupSource, Result<[LookupResult], Error>).self) { group in
            for source in sources {
                group.addTask {
                    let provider = Lookup.provider(for: source)
                    do {
                        return (source, .success(try await provider.search(lookup, style: style)))
                    } catch {
                        return (source, .failure(error))
                    }
                }
            }
            for await (source, result) in group {
                guard !Task.isCancelled else { break }
                searching.remove(source)
                switch result {
                case .success(let found): results[source] = LookupMatcher.rank(found, for: text)
                case .failure(let error): errors[source] = error.localizedDescription
                }
            }
        }
    }
}

/// One series or volume in the results: its cover, title, other titles and details.
struct LookupResultRow: View {
    let result: LookupResult

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            AsyncImage(url: result.coverURL) { image in
                image.resizable().scaledToFill()
            } placeholder: {
                Rectangle().fill(.quaternary)
            }
            .frame(width: 44, height: 62)
            .clipShape(RoundedRectangle(cornerRadius: 4))
            VStack(alignment: .leading, spacing: 2) {
                Text(result.title).font(.headline).lineLimit(2)
                if !result.otherTitles.isEmpty {
                    Text(result.otherTitles.prefix(2).joined(separator: " · "))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                if !result.detail.isEmpty {
                    Text(result.detail).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                }
            }
        }
        .padding(.vertical, 2)
    }
}

/// The fields a match can fill, each of which can be left out before applying.
enum LookupField: String, CaseIterable, Identifiable {
    case series, title, number, people, publisher, released, count, genres, summary, isbn, language, ageRating, web, direction
    var id: String { rawValue }

    var label: String {
        switch self {
        case .series: return "Series"
        case .title: return "Title"
        case .number: return "Number"
        case .people: return "Creators"
        case .publisher: return "Publisher"
        case .released: return "Released"
        case .count: return "Books in Series"
        case .genres: return "Genres"
        case .summary: return "Summary"
        case .isbn: return "ISBN"
        case .language: return "Language"
        case .ageRating: return "Age Rating"
        case .web: return "Web Page"
        case .direction: return "Reads Right to Left"
        }
    }

    func text(in data: BookData) -> String? {
        switch self {
        case .series: return data.series.map { name in data.seriesReading.map { "\(name) (\($0))" } ?? name }
        case .title: return data.title
        case .number: return data.number
        case .people:
            let names = data.creators.map(\.name).reduce(into: [String]()) { list, name in if !list.contains(name) { list.append(name) } }
            return names.isEmpty ? nil : names.joined(separator: ", ")
        case .publisher: return data.publisher
        case .released: return BookInfoView.releaseText(data)
        case .count: return data.count.map(String.init)
        case .genres: return data.genres.flatMap { $0.isEmpty ? nil : $0.joined(separator: ", ") }
        case .summary: return data.summary
        case .isbn: return data.isbn
        case .language: return data.language.map { Locale.current.localizedString(forLanguageCode: $0) ?? $0 }
        case .ageRating: return data.ageRating
        case .web: return data.web
        case .direction: return data.rightToLeft == true ? "Yes" : nil
        }
    }

    /// Removes this field's values.
    func clear(in data: inout BookData) {
        switch self {
        case .series: data.series = nil; data.seriesReading = nil
        case .title: data.title = nil; data.titleReading = nil
        case .number: data.number = nil; data.volume = nil
        case .people:
            for role in BookData.Role.allCases { data[keyPath: role.keyPath] = nil }
            data.authorReading = nil
        case .publisher: data.publisher = nil; data.imprint = nil
        case .released: data.year = nil; data.month = nil; data.day = nil
        case .count: data.count = nil
        case .genres: data.genres = nil; data.tags = nil
        case .summary: data.summary = nil
        case .isbn: data.isbn = nil
        case .language: data.language = nil
        case .ageRating: data.ageRating = nil
        case .web: data.web = nil
        case .direction: data.rightToLeft = nil
        }
    }
}

/// What a chosen match would change, field by field, with each volume paired to a book for
/// a series (#174). Nothing is written until Apply.
struct LookupMatchView: View {
    @Environment(AppModel.self) private var model
    let result: LookupResult
    let bookIds: Set<String>
    var seriesName: String?
    let searchText: String
    let cache: LookupCache
    let onApplied: () -> Void

    @State private var detailed: LookupResult?
    @State private var volumes: [LookupResult] = []
    @State private var volumeSource: LookupSource?
    @State private var fillVolumes = true
    @State private var wholeSeries = true
    @State private var excluded: Set<LookupField> = []
    @State private var loading = true
    @State private var problem: String?

    private var settings: LookupSettings { model.lookupSettings }

    /// The books the match is for: the chosen ones, or with Whole Series every book in the
    /// first one's series.
    private var targetIds: Set<String> {
        guard bookIds.count == 1, seriesName == nil, wholeSeries, let book = model.book(id: bookIds.first!),
              result.scope == .series else { return bookIds }
        return model.bookIds(inSeries: book.series).union(bookIds)
    }

    /// How many books the single book's series has, for the Whole Series switch.
    private var seriesCount: Int {
        guard bookIds.count == 1, seriesName == nil, let book = model.book(id: bookIds.first!) else { return 0 }
        return model.bookIds(inSeries: book.series).count
    }

    private var matches: [String: LookupMatcher.Match] {
        let match = detailed ?? result
        let books = targetIds.compactMap { model.book(id: $0) }
        let refs = books.map { LookupMatcher.BookRef(id: $0.id, number: $0.number) }
        if match.scope == .volume {
            // A volume match fills the books it was looked up for, as it is.
            var found: [String: LookupMatcher.Match] = [:]
            for ref in refs {
                found[ref.id] = LookupMatcher.Match(source: match.source, sourceId: match.sourceId, url: match.url, values: match.values)
            }
            return found
        }
        return LookupMatcher.matches(books: refs, series: match, volumes: fillVolumes ? volumes : [], seriesName: nil)
    }

    var body: some View {
        let match = detailed ?? result
        let found = matches
        let preview = LookupMatcher.seriesValues(match.values)
        ThemedForm {
            Section {
                LookupResultRow(result: match)
                if let url = match.url.flatMap(URL.init(string:)) {
                    Link(destination: url) {
                        Label("Open on \(match.source.name)", systemImage: "safari")
                    }
                    .foregroundStyle(.primary)
                }
            }

            if loading {
                Section { HStack { ProgressView(); Text("Getting details…").foregroundStyle(.secondary) } }
            }
            if let problem {
                Section { Text(problem).foregroundStyle(.secondary) }
            }

            if match.scope == .series, seriesCount > 1 {
                Section {
                    Toggle("All \(seriesCount) Books in the Series", isOn: $wholeSeries)
                } footer: {
                    Text("Off fills in this book only, and leaves its series name as it is so it stays with the rest of the series.")
                }
            }

            Section {
                ForEach(LookupField.allCases) { field in
                    if let value = field.text(in: match.scope == .series ? preview : match.values) {
                        Toggle(isOn: Binding(
                            get: { !excluded.contains(field) },
                            set: { on in if on { excluded.remove(field) } else { excluded.insert(field) } }
                        )) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(field.label)
                                Text(value).font(.subheadline).foregroundStyle(.secondary).lineLimit(field == .summary ? 4 : 2)
                            }
                        }
                    }
                }
            } header: {
                Text(match.scope == .series ? "For Every Book" : "Fills In")
            } footer: {
                Text("Your own edits still come first. Matched data syncs to your other devices and can be removed from Book Info.")
            }

            if match.scope == .series, let volumeSource {
                Section {
                    Toggle("Volumes from \(volumeSource.name)", isOn: $fillVolumes)
                    if fillVolumes {
                        let paired = targetIds.compactMap { id in found[id].flatMap { m in m.values.isbn != nil || m.values.year != nil ? id : nil } }
                        LabeledContent("Volumes Found", value: "\(volumes.count)")
                        LabeledContent("Books Paired", value: "\(paired.count) of \(targetIds.count)")
                    }
                } footer: {
                    Text("Adds each volume's own title, release date, publisher and ISBN, paired with your books by volume number.")
                }
            }

            if settings.writeComicInfo {
                let books = targetIds.compactMap { model.book(id: $0) }
                let writable = books.filter { model.canWriteComicInfo($0) }.count
                Section {
                    LabeledContent("Saved into Files", value: "\(writable) of \(books.count)")
                } footer: {
                    Text("ComicInfo.xml is saved inside CBZ files that are on this device. Other formats and books on servers keep their data in Comic Reader only.")
                }
            }
        }
        .navigationTitle(match.scope == .series ? "Match Series" : "Match Book")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .confirmationAction) {
                Button("Apply") { apply() }
                    .disabled(loading || found.isEmpty)
                    .accessibilityIdentifier("lookup-apply")
            }
        }
        .task {
            // Fetched once per lookup: coming back to this result shows what was found.
            let loaded = await cache.details(for: result) { await fetchDetails() }
            detailed = loaded.result
            volumes = loaded.volumes
            volumeSource = loaded.volumeSource
            problem = loaded.problem
            loading = false
        }
    }

    private func fetchDetails() async -> LookupCache.Loaded {
        var problem: String?
        var volumes: [LookupResult] = []
        var volumeSource: LookupSource?
        let style = settings.nameStyle
        let provider = Lookup.provider(for: result.source)
        var full = result
        do {
            full = try await provider.details(result, style: style)
        } catch {
            problem = error.localizedDescription
        }
        // MangaBaka and MangaUpdates give names in romaji; AniList has them in Japanese. AniList
        // also fills in genres when the match has none.
        let wantsNames = style == .japanese
        let wantsGenres = full.values.genres?.isEmpty ?? true
        if wantsNames || wantsGenres, full.source != .aniList, let id = full.links[.aniList],
           let aniList = try? await AniListSource(http: .shared).series(id: id, style: style) {
            if wantsNames { full.values = LookupMatcher.withNames(from: aniList, on: full.values) }
            full.values = LookupMatcher.withGenres(from: aniList, on: full.values)
        }
        if full.scope == .series,
           let source = settings.enabled.first(where: { $0.scope == .volume }),
           let provider = Lookup.provider(for: source) as? VolumeLookupProvider {
            volumeSource = source
            // Volume catalogues are searched by the title as published.
            let titles = [full.title] + full.otherTitles
            let title = (style == .japanese ? titles.first(where: LookupText.hasJapanese) : nil) ?? full.title
            do {
                volumes = try await provider.volumes(of: title, author: nil, style: style)
            } catch {
                problem = error.localizedDescription
            }
        }
        return LookupCache.Loaded(result: full, volumes: volumes, volumeSource: volumeSource, problem: problem)
    }

    private func apply() {
        let now = Date()
        let keepSeriesName = result.scope == .series && bookIds.count == 1 && seriesName == nil && !wholeSeries && seriesCount > 1
        var online: [String: BookRecord.Online] = [:]
        for (id, match) in matches {
            var values = match.values
            for field in excluded { field.clear(in: &values) }
            if keepSeriesName { values.series = nil; values.seriesReading = nil }
            online[id] = match.online(at: now)
            online[id]?.values = values.isEmpty ? nil : values
        }
        model.applyOnlineMatches(online)
        onApplied()
    }
}

/// What one lookup has fetched for the results opened in it (#173): each result's details
/// and volumes are fetched once, even when the result is opened again or left before they
/// arrive.
@MainActor final class LookupCache {
    struct Loaded {
        var result: LookupResult
        var volumes: [LookupResult]
        var volumeSource: LookupSource?
        var problem: String?
    }

    private var tasks: [String: Task<Loaded, Never>] = [:]

    func details(for result: LookupResult, fetch: @escaping @MainActor () async -> Loaded) async -> Loaded {
        if let task = tasks[result.id] { return await task.value }
        let task = Task { await fetch() }
        tasks[result.id] = task
        return await task.value
    }
}
