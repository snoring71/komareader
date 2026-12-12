import Foundation

/// Reading progress a comic server keeps for a book (#156, #157), in the app's terms: `page`
/// counts from 0.
public struct ServerProgress: Sendable, Equatable {
    public var page: Int
    public var pageCount: Int
    public var finished: Bool
    public var updatedAt: Date

    public init(page: Int, pageCount: Int, finished: Bool, updatedAt: Date) {
        self.page = page
        self.pageCount = pageCount
        self.finished = finished
        self.updatedAt = updatedAt
    }
}

/// A server that keeps its own reading progress and covers (Komga, Kavita).
public protocol ComicServerClient: RemoteFileClient {
    /// Progress from the last listing, by book path.
    func serverProgress() async -> [String: ServerProgress]
    /// Tells the server how far the book at `path` has been read.
    func pushProgress(path: String, page: Int, pageCount: Int, finished: Bool) async
    /// The server's cover image for the book at `path`.
    func cover(path: String) async throws -> Data
}

/// One book as a server lists it, placed at a path the app's library can show.
struct ServerBook: Sendable {
    var path: String
    var size: Int64?
    var modified: Date?
    var progress: ServerProgress?
    /// The server's ids for the book (Komga: book id; Kavita: chapter, volume, series, library).
    var ids: [String: String]
}

/// Turns a server's flat book list into folders for `RemoteScanner`.
struct ServerTree: Sendable {
    private(set) var books: [String: ServerBook] = [:]
    private var folders: [String: [RemoteItem]] = [:]

    init(_ list: [ServerBook]) {
        var seen: [String: Set<String>] = [:]
        for book in list {
            books[book.path] = book
            var parent = ""
            let parts = book.path.split(separator: "/").map(String.init)
            for (i, part) in parts.enumerated() {
                let isFile = i == parts.count - 1
                if seen[parent, default: []].insert(part).inserted {
                    folders[parent, default: []].append(RemoteItem(name: part, isDirectory: !isFile,
                                                                   size: isFile ? book.size : nil, modified: isFile ? book.modified : nil))
                }
                parent = parent.isEmpty ? part : "\(parent)/\(part)"
            }
        }
    }

    func list(_ path: String) -> [RemoteItem] { folders[path] ?? [] }

    /// A name for a folder or file from a server's title: no slashes, no leading dot.
    static func clean(_ text: String) -> String {
        var cleaned = text.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: "\\", with: "-")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        while cleaned.hasPrefix(".") { cleaned.removeFirst() }
        return cleaned.isEmpty ? "Untitled" : cleaned
    }
}

/// Shared HTTP plumbing for the server clients.
final class ServerHTTP: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    let baseURL: URL
    private(set) var session: URLSession!

    init(baseURL: URL) {
        var text = baseURL.absoluteString
        while text.hasSuffix("/") { text.removeLast() }
        self.baseURL = URL(string: text) ?? baseURL
        super.init()
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 60
        config.httpMaximumConnectionsPerHost = 6
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        session = URLSession(configuration: config, delegate: self, delegateQueue: nil)
    }

    func url(_ path: String, _ query: [String: String] = [:]) -> URL {
        var components = URLComponents(string: baseURL.absoluteString + path)!
        if !query.isEmpty { components.queryItems = query.sorted { $0.key < $1.key }.map { URLQueryItem(name: $0.key, value: $0.value) } }
        return components.url!
    }

    func send(_ request: URLRequest) async throws -> Data {
        let (data, response) = try await session.data(for: request)
        if let http = response as? HTTPURLResponse, !(200..<300).contains(http.statusCode) { throw RemoteError.http(http.statusCode) }
        return data
    }

    func download(_ request: URLRequest, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        let (temp, response) = try await session.download(for: request, delegate: ServerDownloadProgress(progress))
        if let http = response as? HTTPURLResponse, !(200..<300).contains(http.statusCode) {
            try? FileManager.default.removeItem(at: temp)
            throw RemoteError.http(http.statusCode)
        }
        let fm = FileManager.default
        try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fm.fileExists(atPath: destination.path) { try fm.removeItem(at: destination) }
        try fm.moveItem(at: temp, to: destination)
    }

    func close() { session.finishTasksAndInvalidate() }

    static let isoDate: @Sendable (String?) -> Date? = { text in
        guard let text else { return nil }
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let date = formatter.date(from: text) { return date }
        formatter.formatOptions = [.withInternetDateTime]
        if let date = formatter.date(from: text) { return date }
        // Kavita writes UTC times without a zone.
        return formatter.date(from: text + "Z")
    }
}

private final class ServerDownloadProgress: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    let handler: (@Sendable (Double) -> Void)?
    init(_ handler: (@Sendable (Double) -> Void)?) { self.handler = handler }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard totalBytesExpectedToWrite > 0 else { return }
        handler?(min(0.99, Double(totalBytesWritten) / Double(totalBytesExpectedToWrite)))
    }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {}
}

// MARK: Komga (#156)

/// A Komga server, signed in with a user name and password, or an API key (Komga 1.13 and
/// later) in place of the password with no user name.
public actor KomgaClient: ComicServerClient {
    private let http: ServerHTTP
    private let user: String
    private let secret: String
    private var tree = ServerTree([])

    public init(baseURL: URL, user: String, password: String) {
        http = ServerHTTP(baseURL: baseURL)
        self.user = user
        self.secret = password
    }

    private func request(_ url: URL, method: String = "GET") -> URLRequest {
        var request = URLRequest(url: url)
        request.httpMethod = method
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        if user.isEmpty {
            request.setValue(secret, forHTTPHeaderField: "X-API-Key")
        } else {
            request.setValue("Basic \(Data("\(user):\(secret)".utf8).base64EncodedString())", forHTTPHeaderField: "Authorization")
        }
        return request
    }

    struct Library: Decodable { var id: String; var name: String }
    struct Page: Decodable { var content: [Book]; var last: Bool }
    struct Book: Decodable {
        var id: String
        var seriesTitle: String
        var name: String
        var url: String
        var sizeBytes: Int64?
        var fileLastModified: String?
        var libraryId: String
        var media: Media?
        var readProgress: Progress?
        struct Media: Decodable { var pagesCount: Int? }
        struct Progress: Decodable { var page: Int; var completed: Bool; var lastModified: String? }
    }

    public func list(_ path: String) async throws -> [RemoteItem] {
        if path.isEmpty { try await refresh() }
        return tree.list(path)
    }

    private func refresh() async throws {
        let decoder = JSONDecoder()
        let libraries = try decoder.decode([Library].self, from: try await http.send(request(http.url("/api/v1/libraries"))))
        let names = Dictionary(libraries.map { ($0.id, ServerTree.clean($0.name)) }, uniquingKeysWith: { a, _ in a })
        var all: [Book] = []
        var page = 0
        while true {
            var listRequest = self.request(http.url("/api/v1/books/list", ["page": "\(page)", "size": "500", "sort": "metadata.numberSort,asc"]), method: "POST")
            listRequest.setValue("application/json", forHTTPHeaderField: "Content-Type")
            listRequest.httpBody = Data("{}".utf8)
            let result: Page
            do {
                result = try decoder.decode(Page.self, from: try await http.send(listRequest))
            } catch RemoteError.http(let code) where code == 404 || code == 405 {
                // Komga before 1.19: the older list.
                let old = self.request(http.url("/api/v1/books", ["page": "\(page)", "size": "500"]))
                result = try decoder.decode(Page.self, from: try await http.send(old))
            }
            all += result.content
            if result.last || result.content.isEmpty { break }
            page += 1
        }
        let several = libraries.count > 1
        var used = Set<String>()
        let books = all.map { book -> ServerBook in
            let fileName = ServerTree.clean((book.url as NSString).lastPathComponent)
            var path = [several ? names[book.libraryId] ?? "Library" : nil, ServerTree.clean(book.seriesTitle), fileName].compactMap { $0 }.joined(separator: "/")
            if !used.insert(path).inserted { path = (path as NSString).deletingPathExtension + " (\(book.id))." + (path as NSString).pathExtension }
            let pages = book.media?.pagesCount ?? 0
            let progress = book.readProgress.map {
                ServerProgress(page: max(0, $0.page - 1), pageCount: pages, finished: $0.completed,
                               updatedAt: ServerHTTP.isoDate($0.lastModified) ?? .distantPast)
            }
            return ServerBook(path: path, size: book.sizeBytes, modified: ServerHTTP.isoDate(book.fileLastModified), progress: progress, ids: ["book": book.id])
        }
        tree = ServerTree(books)
    }

    public func download(_ path: String, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        guard let id = tree.books[path]?.ids["book"] else { throw RemoteError.http(404) }
        try await http.download(request(http.url("/api/v1/books/\(id)/file")), to: destination, progress: progress)
    }

    public func serverProgress() async -> [String: ServerProgress] {
        tree.books.compactMapValues(\.progress)
    }

    public func pushProgress(path: String, page: Int, pageCount: Int, finished: Bool) async {
        guard let id = tree.books[path]?.ids["book"] else { return }
        var update = self.request(http.url("/api/v1/books/\(id)/read-progress"), method: "PATCH")
        update.setValue("application/json", forHTTPHeaderField: "Content-Type")
        let body: [String: Any] = finished ? ["completed": true] : ["page": page + 1, "completed": false]
        update.httpBody = try? JSONSerialization.data(withJSONObject: body)
        _ = try? await http.send(update)
    }

    public func cover(path: String) async throws -> Data {
        guard let id = tree.books[path]?.ids["book"] else { throw RemoteError.http(404) }
        return try await http.send(request(http.url("/api/v1/books/\(id)/thumbnail")))
    }

    public nonisolated func close() { http.close() }
}

// MARK: Kavita (#157)

/// A Kavita server, signed in with the user's API key (Kavita › User Settings › 3rd Party Clients).
public actor KavitaClient: ComicServerClient {
    private let http: ServerHTTP
    private let apiKey: String
    private var token: String?
    private var tree = ServerTree([])

    public init(baseURL: URL, apiKey: String) {
        http = ServerHTTP(baseURL: baseURL)
        self.apiKey = apiKey
    }

    struct User: Decodable { var token: String? }
    struct Library: Decodable { var id: Int; var name: String }
    struct Series: Decodable { var id: Int; var name: String; var libraryId: Int }
    struct Volume: Decodable { var id: Int; var chapters: [Chapter]? }
    struct Chapter: Decodable {
        var id: Int
        var pages: Int?
        var pagesRead: Int?
        var lastReadingProgressUtc: String?
        var volumeId: Int?
        var files: [File]?
        struct File: Decodable { var filePath: String?; var bytes: Int64?; var created: String? }
    }

    private func signIn() async throws -> String {
        if let token { return token }
        var request = URLRequest(url: http.url("/api/Plugin/authenticate", ["apiKey": apiKey, "pluginName": "ComicReader"]))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        let user = try JSONDecoder().decode(User.self, from: try await http.send(request))
        guard let token = user.token else { throw RemoteError.http(401) }
        self.token = token
        return token
    }

    private func send(_ url: URL, method: String = "GET", body: Any? = nil) async throws -> Data {
        func make(_ token: String) -> URLRequest {
            var request = URLRequest(url: url)
            request.httpMethod = method
            request.setValue("application/json", forHTTPHeaderField: "Accept")
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
            if let body {
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
                request.httpBody = try? JSONSerialization.data(withJSONObject: body)
            }
            return request
        }
        do {
            return try await http.send(make(try await signIn()))
        } catch RemoteError.http(401) {
            token = nil
            return try await http.send(make(try await signIn()))
        }
    }

    public func list(_ path: String) async throws -> [RemoteItem] {
        if path.isEmpty { try await refresh() }
        return tree.list(path)
    }

    private func refresh() async throws {
        let decoder = JSONDecoder()
        let libraries = try decoder.decode([Library].self, from: try await send(http.url("/api/Library/libraries")))
        let names = Dictionary(libraries.map { ($0.id, ServerTree.clean($0.name)) }, uniquingKeysWith: { a, _ in a })
        var series: [Series] = []
        var page = 1
        let filter: [String: Any] = ["statements": [], "combination": 1, "limitTo": 0, "sortOptions": ["sortField": 1, "isAscending": true]]
        while true {
            let batch = try decoder.decode([Series].self, from: try await send(http.url("/api/Series/all-v2", ["PageNumber": "\(page)", "PageSize": "500"]),
                                                                              method: "POST", body: filter))
            series += batch
            if batch.count < 500 { break }
            page += 1
        }
        // Volumes and chapters, six series at a time.
        var volumes: [Int: [Volume]] = [:]
        var index = 0
        while index < series.count {
            let wave = series[index..<min(series.count, index + 6)]
            index += wave.count
            let results = try await withThrowingTaskGroup(of: (Int, [Volume]).self) { group in
                for item in wave {
                    group.addTask {
                        (item.id, try decoder.decode([Volume].self, from: try await self.send(self.http.url("/api/Series/volumes", ["seriesId": "\(item.id)"]))))
                    }
                }
                var all: [(Int, [Volume])] = []
                for try await result in group { all.append(result) }
                return all
            }
            for (id, list) in results { volumes[id] = list }
        }
        let several = libraries.count > 1
        var used = Set<String>()
        var books: [ServerBook] = []
        for item in series {
            for volume in volumes[item.id] ?? [] {
                for chapter in volume.chapters ?? [] {
                    guard let file = chapter.files?.first, let filePath = file.filePath else { continue }
                    let name = ServerTree.clean((filePath.replacingOccurrences(of: "\\", with: "/") as NSString).lastPathComponent)
                    var path = [several ? names[item.libraryId] ?? "Library" : nil, ServerTree.clean(item.name), name].compactMap { $0 }.joined(separator: "/")
                    if !used.insert(path).inserted { path = (path as NSString).deletingPathExtension + " (\(chapter.id))." + (path as NSString).pathExtension }
                    let pages = chapter.pages ?? 0
                    var progress: ServerProgress?
                    if let read = chapter.pagesRead, read > 0 {
                        progress = ServerProgress(page: max(0, min(read, pages) - 1), pageCount: pages, finished: pages > 0 && read >= pages,
                                                  updatedAt: ServerHTTP.isoDate(chapter.lastReadingProgressUtc) ?? .distantPast)
                    }
                    books.append(ServerBook(path: path, size: file.bytes, modified: ServerHTTP.isoDate(file.created), progress: progress,
                                            ids: ["chapter": "\(chapter.id)", "volume": "\(chapter.volumeId ?? volume.id)",
                                                  "series": "\(item.id)", "library": "\(item.libraryId)"]))
                }
            }
        }
        tree = ServerTree(books)
    }

    public func download(_ path: String, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        guard let id = tree.books[path]?.ids["chapter"] else { throw RemoteError.http(404) }
        var request = URLRequest(url: http.url("/api/Download/chapter", ["chapterId": id]))
        request.setValue("Bearer \(try await signIn())", forHTTPHeaderField: "Authorization")
        try await http.download(request, to: destination, progress: progress)
    }

    public func serverProgress() async -> [String: ServerProgress] {
        tree.books.compactMapValues(\.progress)
    }

    public func pushProgress(path: String, page: Int, pageCount: Int, finished: Bool) async {
        guard let ids = tree.books[path]?.ids, let chapter = ids["chapter"].flatMap(Int.init), let volume = ids["volume"].flatMap(Int.init),
              let series = ids["series"].flatMap(Int.init), let library = ids["library"].flatMap(Int.init) else { return }
        let pageNum = finished ? max(pageCount, page + 1) : page + 1
        let body: [String: Any] = ["chapterId": chapter, "volumeId": volume, "seriesId": series, "libraryId": library, "pageNum": pageNum]
        _ = try? await send(http.url("/api/Reader/progress"), method: "POST", body: body)
    }

    public func cover(path: String) async throws -> Data {
        guard let id = tree.books[path]?.ids["chapter"] else { throw RemoteError.http(404) }
        return try await send(http.url("/api/Image/chapter-cover", ["chapterId": id, "apiKey": apiKey]))
    }

    public nonisolated func close() { http.close() }
}
