import Foundation

/// The network side of online lookups (#173): one request at a time per service, spaced so the
/// app stays well inside each service's limits, with one retry when a service says to wait.
public actor LookupHTTP {
    public static let shared = LookupHTTP()

    private let session: URLSession
    private var lastRequest: [String: Date] = [:]

    public init(session: URLSession? = nil) {
        if let session {
            self.session = session
        } else {
            let configuration = URLSessionConfiguration.default
            configuration.timeoutIntervalForRequest = 20
            configuration.requestCachePolicy = .useProtocolCachePolicy
            configuration.httpAdditionalHeaders = [
                "User-Agent": "ComicReader/1.0 (iOS; komareader)",
                "Accept-Language": "ja,en;q=0.8",
            ]
            self.session = URLSession(configuration: configuration)
        }
    }

    /// The least time between two requests to one host. MangaBaka allows 30 searches a
    /// minute; NDL asks for no bursts; AniList allows 90 a minute (30 while degraded).
    static func spacing(for host: String) -> TimeInterval {
        switch host {
        case "api.mangabaka.org": return 2.1
        case "graphql.anilist.co": return 2.1
        case "ndlsearch.ndl.go.jp": return 1.0
        case "api.mangaupdates.com": return 1.0
        default: return 0.5
        }
    }

    public func data(for request: URLRequest, source: String) async throws -> Data {
        let host = request.url?.host ?? ""
        for attempt in 0..<2 {
            let wait = (lastRequest[host] ?? .distantPast).addingTimeInterval(Self.spacing(for: host)).timeIntervalSinceNow
            // Claim the slot before waiting, so requests queued behind this one wait their turn.
            lastRequest[host] = Date().addingTimeInterval(max(0, wait))
            if wait > 0 { try await Task.sleep(for: .seconds(wait)) }
            try Task.checkCancellation()
            let (data, response): (Data, URLResponse)
            do {
                (data, response) = try await session.data(for: request)
            } catch let error as URLError where error.code == .notConnectedToInternet {
                throw LookupError.offline
            }
            guard let http = response as? HTTPURLResponse else { throw LookupError.badResponse(source) }
            if http.statusCode == 429 {
                let retryAfter = http.value(forHTTPHeaderField: "Retry-After").flatMap(Double.init) ?? 10
                guard attempt == 0, retryAfter <= 30 else { throw LookupError.rateLimited(source) }
                lastRequest[host] = Date().addingTimeInterval(retryAfter)
                continue
            }
            // A search with no hits is an empty answer, not a failure.
            if http.statusCode == 404 { return Data() }
            guard (200..<300).contains(http.statusCode) else { throw LookupError.badResponse(source) }
            return data
        }
        throw LookupError.rateLimited(source)
    }

    public func json(for request: URLRequest, source: String) async throws -> LookupJSON {
        let data = try await data(for: request, source: source)
        guard !data.isEmpty else { return LookupJSON(nil) }
        guard let object = try? JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed]) else {
            throw LookupError.badResponse(source)
        }
        return LookupJSON(object)
    }

    public func json(_ url: URL, source: String) async throws -> LookupJSON {
        try await json(for: URLRequest(url: url), source: source)
    }

    /// POSTs `body` as JSON.
    public nonisolated func json(post url: URL, body: [String: Any], source: String) async throws -> LookupJSON {
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.httpBody = try JSONSerialization.data(withJSONObject: body)
        return try await self.json(for: request, source: source)
    }
}

/// A forgiving walk through parsed JSON: a missing key or a value of another type reads as
/// nil, so a service adding or reshaping a field costs that field, not the whole result.
public struct LookupJSON: @unchecked Sendable {
    public let raw: Any?

    public init(_ raw: Any?) { self.raw = raw is NSNull ? nil : raw }

    public init(data: Data) {
        self.init(try? JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed]))
    }

    public subscript(key: String) -> LookupJSON { LookupJSON((raw as? [String: Any])?[key]) }

    public subscript(index: Int) -> LookupJSON {
        guard let array = raw as? [Any], array.indices.contains(index) else { return LookupJSON(nil) }
        return LookupJSON(array[index])
    }

    public var isNull: Bool { raw == nil }

    public var string: String? {
        switch raw {
        case let text as String:
            let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
            return trimmed.isEmpty ? nil : trimmed
        case let number as NSNumber:
            // Not a Bool dressed as a number.
            guard CFGetTypeID(number) != CFBooleanGetTypeID() else { return nil }
            return number.stringValue
        default: return nil
        }
    }

    public var int: Int? {
        if let number = raw as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() { return number.intValue }
        if let text = raw as? String { return Int(text.trimmingCharacters(in: .whitespaces)) }
        return nil
    }

    public var bool: Bool? { raw as? Bool }

    public var array: [LookupJSON] { (raw as? [Any])?.map { LookupJSON($0) } ?? [] }

    public var object: [String: LookupJSON] { ((raw as? [String: Any]) ?? [:]).mapValues { LookupJSON($0) } }

    /// Strings in an array, or a lone string as a list of one; objects in the array give their
    /// `name` (or `title`).
    public var strings: [String] {
        if let one = string { return [one] }
        return array.compactMap { $0.string ?? $0["name"].string ?? $0["title"].string }
    }
}
