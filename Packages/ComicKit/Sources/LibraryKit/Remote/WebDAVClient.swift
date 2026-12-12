import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

/// Reads a folder on a WebDAV server (#153): Synology, QNAP, Nextcloud, ownCloud, Apache,
/// rclone serve and so on. Listing is PROPFIND with Depth 1; downloads are plain GETs.
public final class WebDAVClient: NSObject, RemoteFileClient, URLSessionTaskDelegate, @unchecked Sendable {
    /// The library's folder on the server, ending in "/".
    public let baseURL: URL
    private let user: String
    private let password: String
    private var session: URLSession!

    public init(baseURL: URL, user: String, password: String) {
        var text = baseURL.absoluteString
        if !text.hasSuffix("/") { text += "/" }
        self.baseURL = URL(string: text) ?? baseURL
        self.user = user
        self.password = password
        super.init()
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 60
        config.httpMaximumConnectionsPerHost = 6
        config.urlCache = nil
        session = URLSession(configuration: config, delegate: self, delegateQueue: nil)
    }

    /// Lets go of the connection (the session holds the client until then).
    public func close() {
        session.finishTasksAndInvalidate()
    }

    /// The URL of a path below the library folder, each part percent-encoded.
    func url(for path: String, directory: Bool) -> URL {
        var allowed = CharacterSet.urlPathAllowed
        allowed.remove(charactersIn: "/?#[]@!$&'()*+,;=")
        let encoded = path.split(separator: "/").map { String($0).addingPercentEncoding(withAllowedCharacters: allowed) ?? String($0) }.joined(separator: "/")
        let suffix = encoded.isEmpty ? "" : encoded + (directory ? "/" : "")
        return URL(string: suffix, relativeTo: baseURL)?.absoluteURL ?? baseURL
    }

    private func request(_ url: URL, method: String) -> URLRequest {
        var request = URLRequest(url: url)
        request.httpMethod = method
        if !user.isEmpty {
            // Sent up front: most servers use Basic over HTTPS; Digest is answered in the delegate.
            let token = Data("\(user):\(password)".utf8).base64EncodedString()
            request.setValue("Basic \(token)", forHTTPHeaderField: "Authorization")
        }
        return request
    }

    public func list(_ path: String) async throws -> [RemoteItem] {
        let folderURL = url(for: path, directory: true)
        var request = request(folderURL, method: "PROPFIND")
        request.setValue("1", forHTTPHeaderField: "Depth")
        request.setValue("application/xml; charset=utf-8", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data("""
        <?xml version="1.0" encoding="utf-8"?>
        <d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>
        """.utf8)
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else { throw RemoteError.badResponse }
        guard http.statusCode == 207 || http.statusCode == 200 else { throw RemoteError.http(http.statusCode) }
        return try Self.parse(data, folderURL: folderURL)
    }

    /// Reads a PROPFIND multistatus answer, leaving out the folder itself.
    static func parse(_ data: Data, folderURL: URL) throws -> [RemoteItem] {
        let reader = MultistatusReader()
        let parser = XMLParser(data: data)
        parser.shouldProcessNamespaces = true
        parser.delegate = reader
        guard parser.parse() else { throw RemoteError.badResponse }
        let folderPath = Self.decodedPath(folderURL.path(percentEncoded: true)).trimmingSlashes
        var items: [RemoteItem] = []
        for entry in reader.entries {
            // href is a path or a whole URL, percent-encoded.
            let raw = URL(string: entry.href, relativeTo: folderURL)?.path(percentEncoded: true) ?? entry.href
            let path = Self.decodedPath(raw).trimmingSlashes
            guard path != folderPath, !path.isEmpty else { continue }
            let name = (path as NSString).lastPathComponent
            guard !name.isEmpty else { continue }
            items.append(RemoteItem(name: name, isDirectory: entry.isCollection, size: entry.size, modified: entry.modified))
        }
        return items
    }

    static func decodedPath(_ path: String) -> String {
        path.removingPercentEncoding ?? path
    }

    public func download(_ path: String, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        let request = request(url(for: path, directory: false), method: "GET")
        let watcher = DownloadProgress(progress)
        let (temp, response) = try await session.download(for: request, delegate: watcher)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            try? FileManager.default.removeItem(at: temp)
            throw RemoteError.http((response as? HTTPURLResponse)?.statusCode ?? 0)
        }
        let fm = FileManager.default
        try fm.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fm.fileExists(atPath: destination.path) { try fm.removeItem(at: destination) }
        try fm.moveItem(at: temp, to: destination)
    }

    // Digest and other challenges.
    public func urlSession(_ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge) async
        -> (URLSession.AuthChallengeDisposition, URLCredential?) {
        let method = challenge.protectionSpace.authenticationMethod
        if method == NSURLAuthenticationMethodHTTPBasic || method == NSURLAuthenticationMethodHTTPDigest || method == NSURLAuthenticationMethodNTLM,
           !user.isEmpty, challenge.previousFailureCount == 0 {
            return (.useCredential, URLCredential(user: user, password: password, persistence: .forSession))
        }
        return (.performDefaultHandling, nil)
    }
}

/// Passes a download's progress on.
private final class DownloadProgress: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    let handler: (@Sendable (Double) -> Void)?
    init(_ handler: (@Sendable (Double) -> Void)?) { self.handler = handler }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard totalBytesExpectedToWrite > 0 else { return }
        handler?(min(0.99, Double(totalBytesWritten) / Double(totalBytesExpectedToWrite)))
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {}
}

/// Collects href, resource type, size and date from each `response` in a multistatus.
private final class MultistatusReader: NSObject, XMLParserDelegate {
    struct Entry {
        var href = ""
        var isCollection = false
        var size: Int64?
        var modified: Date?
    }
    var entries: [Entry] = []
    private var current: Entry?
    private var text = ""

    private static let dateFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(identifier: "GMT")
        formatter.dateFormat = "EEE, dd MMM yyyy HH:mm:ss zzz"
        return formatter
    }()

    func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?, qualifiedName: String?, attributes: [String: String] = [:]) {
        text = ""
        switch name.lowercased() {
        case "response": current = Entry()
        case "collection": current?.isCollection = true
        default: break
        }
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) { text += string }

    func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
        let value = text.trimmingCharacters(in: .whitespacesAndNewlines)
        switch name.lowercased() {
        case "href": if current?.href.isEmpty == true { current?.href = value }
        case "getcontentlength": current?.size = Int64(value)
        case "getlastmodified": current?.modified = Self.dateFormatter.date(from: value)
        case "response":
            if let current { entries.append(current) }
            current = nil
        default: break
        }
        text = ""
    }
}

private extension String {
    var trimmingSlashes: String { trimmingCharacters(in: CharacterSet(charactersIn: "/")) }
}
