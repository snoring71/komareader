import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

/// OPDS 1.2 catalogues (#154): Komga, Kavita, Calibre, calibre-web, Ubooquity, Stump and others.
public struct OPDSFeed: Sendable, Equatable {
    public var title: String
    public var entries: [OPDSEntry]
    public var links: [OPDSLink]

    public init(title: String, entries: [OPDSEntry], links: [OPDSLink]) {
        self.title = title
        self.entries = entries
        self.links = links
    }

    public var nextURL: URL? { links.first { $0.rel == "next" }?.url }
    public var searchURL: URL? { links.first { $0.rel == "search" }?.url }
    public var searchType: String? { links.first { $0.rel == "search" }?.type }
}

public struct OPDSLink: Sendable, Equatable, Hashable {
    public var rel: String
    public var url: URL
    public var type: String?
    public var title: String?
    /// OPDS-PSE page count, where the server streams pages (later).
    public var count: Int?
}

public struct OPDSEntry: Sendable, Equatable, Identifiable {
    public var id: String
    public var title: String
    public var author: String?
    public var summary: String?
    public var links: [OPDSLink]

    /// A link to another feed (a folder, series or list).
    public var navigationURL: URL? {
        guard acquisition == nil else { return nil }
        return links.first { link in
            link.type?.contains("opds-catalog") == true || link.type?.contains("atom+xml") == true
                || link.rel == "subsection" || link.rel.hasSuffix("/sort/new") || link.rel.hasSuffix("/featured")
        }?.url
    }

    /// The best download: comic archives first, then PDF, then anything acquirable.
    public var acquisition: OPDSLink? {
        let candidates = links.filter { $0.rel == "http://opds-spec.org/acquisition" || $0.rel == "http://opds-spec.org/acquisition/open-access" }
        func rank(_ link: OPDSLink) -> Int {
            let type = link.type?.lowercased() ?? ""
            let ext = link.url.pathExtension.lowercased()
            if type.contains("cbz") || type.contains("comicbook+zip") || ext == "cbz" { return 0 }
            if type.contains("cbr") || type.contains("comicbook-rar") || ext == "cbr" { return 1 }
            if type.contains("zip") || type.contains("cb7") || type.contains("cbt") || ["zip", "cb7", "cbt"].contains(ext) { return 2 }
            if type.contains("pdf") || ext == "pdf" { return 3 }
            if type.contains("rar") || type.contains("7z") { return 4 }
            return 9
        }
        return candidates.min { rank($0) < rank($1) }.flatMap { rank($0) < 9 ? $0 : nil }
    }

    public var thumbnailURL: URL? {
        links.first { $0.rel == "http://opds-spec.org/image/thumbnail" }?.url ?? links.first { $0.rel == "http://opds-spec.org/image" }?.url
    }

    /// A file name for the download: the server's name when the link has one, else the title.
    public var fileName: String? {
        guard let link = acquisition else { return nil }
        let ext = Self.fileExtension(type: link.type, url: link.url)
        let last = link.url.lastPathComponent
        if !last.isEmpty, (last as NSString).pathExtension.lowercased() == ext { return last }
        let safe = title.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        return "\(safe).\(ext)"
    }

    static func fileExtension(type: String?, url: URL) -> String {
        let type = type?.lowercased() ?? ""
        let ext = url.pathExtension.lowercased()
        if ["cbz", "cbr", "cb7", "cbt", "pdf", "zip", "rar", "7z"].contains(ext) { return ext }
        if type.contains("rar") { return "cbr" }
        if type.contains("7z") { return "cb7" }
        if type.contains("tar") { return "cbt" }
        if type.contains("pdf") { return "pdf" }
        return "cbz"
    }
}

public enum OPDSParser {
    public static func parse(_ data: Data, baseURL: URL) throws -> OPDSFeed {
        let reader = AtomReader(baseURL: baseURL)
        let parser = XMLParser(data: data)
        parser.shouldProcessNamespaces = true
        parser.delegate = reader
        guard parser.parse() else { throw RemoteError.badResponse }
        return OPDSFeed(title: reader.feedTitle, entries: reader.entries, links: reader.feedLinks)
    }

    /// The search address from an OpenSearch description, with `{searchTerms}` in it.
    public static func openSearchTemplate(_ data: Data, baseURL: URL) -> String? {
        let reader = OpenSearchReader()
        let parser = XMLParser(data: data)
        parser.shouldProcessNamespaces = true
        parser.delegate = reader
        _ = parser.parse()
        guard let template = reader.templates.first(where: { $0.type?.contains("atom") == true }) ?? reader.templates.first else { return nil }
        if template.url.contains("://") { return template.url }
        // A relative template, resolved by hand: braces are not valid in a URL.
        guard let scheme = baseURL.scheme, let host = baseURL.host() else { return nil }
        let origin = "\(scheme)://\(host)" + (baseURL.port.map { ":\($0)" } ?? "")
        if template.url.hasPrefix("/") { return origin + template.url }
        let directory = baseURL.deletingLastPathComponent().absoluteString
        return directory + template.url
    }

    /// Fills a search template (`{searchTerms}`, optional parameters left empty).
    public static func searchURL(template: String, terms: String) -> URL? {
        let encoded = terms.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed.subtracting(CharacterSet(charactersIn: "&+=?#"))) ?? terms
        var text = template.replacingOccurrences(of: "{searchTerms}", with: encoded)
        while let open = text.range(of: "{"), let close = text.range(of: "}", range: open.upperBound..<text.endIndex) {
            text.removeSubrange(open.lowerBound..<close.upperBound)
        }
        return URL(string: text)
    }
}

private final class AtomReader: NSObject, XMLParserDelegate {
    let baseURL: URL
    var feedTitle = ""
    var feedLinks: [OPDSLink] = []
    var entries: [OPDSEntry] = []
    private var entry: OPDSEntry?
    private var inAuthor = false
    private var text = ""

    init(baseURL: URL) { self.baseURL = baseURL }

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?, qualifiedName: String?, attributes: [String: String] = [:]) {
        text = ""
        switch name {
        case "entry": entry = OPDSEntry(id: "", title: "", links: [])
        case "author": inAuthor = true
        case "link":
            guard let href = attributes["href"], let url = URL(string: href, relativeTo: baseURL)?.absoluteURL else { return }
            // OPDS-PSE's count is in its own namespace; with namespaces on, the local name stays.
            let count = attributes["count"].flatMap(Int.init) ?? attributes["pse:count"].flatMap(Int.init)
            let link = OPDSLink(rel: attributes["rel"] ?? "alternate", url: url, type: attributes["type"], title: attributes["title"], count: count)
            if entry != nil { entry?.links.append(link) } else { feedLinks.append(link) }
        default: break
        }
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) { text += string }

    func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
        let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        switch name {
        case "title":
            if entry != nil { entry?.title = value } else if feedTitle.isEmpty { feedTitle = value }
        case "id":
            if entry != nil { entry?.id = value }
        case "name":
            if inAuthor, entry != nil, entry?.author == nil, !value.isEmpty { entry?.author = value }
        case "author":
            inAuthor = false
        case "summary", "content":
            if entry != nil, entry?.summary == nil, !value.isEmpty { entry?.summary = value }
        case "entry":
            if var entry {
                if entry.id.isEmpty { entry.id = entry.links.first?.url.absoluteString ?? UUID().uuidString }
                entries.append(entry)
            }
            entry = nil
        default: break
        }
        text = ""
    }
}

private final class OpenSearchReader: NSObject, XMLParserDelegate {
    var templates: [(url: String, type: String?)] = []
    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?, qualifiedName: String?, attributes: [String: String] = [:]) {
        if name == "Url", let template = attributes["template"] { templates.append((template, attributes["type"])) }
    }
}

/// Fetches feeds, covers and books from one catalogue, signed in with Basic auth.
public final class OPDSClient: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    public let rootURL: URL
    private let user: String
    private let password: String
    private var session: URLSession!

    public init(rootURL: URL, user: String, password: String) {
        self.rootURL = rootURL
        self.user = user
        self.password = password
        super.init()
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 60
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        session = URLSession(configuration: config, delegate: self, delegateQueue: nil)
    }

    public func close() { session.finishTasksAndInvalidate() }

    func request(_ url: URL) -> URLRequest {
        var request = URLRequest(url: url)
        request.setValue("application/atom+xml, application/xml;q=0.9, */*;q=0.5", forHTTPHeaderField: "Accept")
        if !user.isEmpty {
            request.setValue("Basic \(Data("\(user):\(password)".utf8).base64EncodedString())", forHTTPHeaderField: "Authorization")
        }
        return request
    }

    public func data(_ url: URL) async throws -> Data {
        let (data, response) = try await session.data(for: request(url))
        if let http = response as? HTTPURLResponse, !(200..<300).contains(http.statusCode) { throw RemoteError.http(http.statusCode) }
        return data
    }

    public func feed(_ url: URL) async throws -> OPDSFeed {
        try OPDSParser.parse(try await data(url), baseURL: url)
    }

    /// The search template of a feed, from its OpenSearch description or its own template link.
    public func searchTemplate(for feed: OPDSFeed) async -> String? {
        guard let url = feed.searchURL else { return nil }
        if url.absoluteString.contains("%7BsearchTerms%7D") || url.absoluteString.contains("{searchTerms}") {
            return url.absoluteString.replacingOccurrences(of: "%7BsearchTerms%7D", with: "{searchTerms}")
        }
        guard let data = try? await data(url) else { return nil }
        return OPDSParser.openSearchTemplate(data, baseURL: url)
    }

    /// Downloads a book to `destination`, telling `progress` 0…1.
    public func download(_ url: URL, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        let watcher = OPDSDownloadProgress(progress)
        let (temp, response) = try await session.download(for: request(url), delegate: watcher)
        if let http = response as? HTTPURLResponse, !(200..<300).contains(http.statusCode) {
            try? FileManager.default.removeItem(at: temp)
            throw RemoteError.http(http.statusCode)
        }
        let fm = FileManager.default
        try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fm.fileExists(atPath: destination.path) { try fm.removeItem(at: destination) }
        try fm.moveItem(at: temp, to: destination)
    }

    public func urlSession(_ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge) async
        -> (URLSession.AuthChallengeDisposition, URLCredential?) {
        let method = challenge.protectionSpace.authenticationMethod
        if method == NSURLAuthenticationMethodHTTPBasic || method == NSURLAuthenticationMethodHTTPDigest,
           !user.isEmpty, challenge.previousFailureCount == 0 {
            return (.useCredential, URLCredential(user: user, password: password, persistence: .forSession))
        }
        return (.performDefaultHandling, nil)
    }
}

private final class OPDSDownloadProgress: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    let handler: (@Sendable (Double) -> Void)?
    init(_ handler: (@Sendable (Double) -> Void)?) { self.handler = handler }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard totalBytesExpectedToWrite > 0 else { return }
        handler?(min(0.99, Double(totalBytesWritten) / Double(totalBytesExpectedToWrite)))
    }
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {}
}
