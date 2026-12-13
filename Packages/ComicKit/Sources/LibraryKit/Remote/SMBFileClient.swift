import Foundation
import SMBClient

/// Reads a folder on an SMB share (#155): a Windows or Mac shared folder, or a NAS. Uses
/// SMBClient (MIT, pure Swift), which fits the App Store where libsmb2 (LGPL) does not.
///
/// One connection per library; requests go through it one at a time, and it logs in again
/// after the server drops it.
public actor SMBFileClient: RemoteFileClient {
    public let host: String
    public let port: Int
    public let share: String
    /// The library's folder inside the share, "/" separated, "" for the share itself.
    public let folder: String
    private let user: String
    private let password: String
    private var client: SMBClient?

    public init(host: String, port: Int = 445, share: String, folder: String, user: String, password: String) {
        self.host = host
        self.port = port
        self.share = share
        self.folder = folder.split(separator: "/").joined(separator: "/")
        self.user = user
        self.password = password
    }

    private func connected() async throws -> SMBClient {
        if let client { return client }
        let client = SMBClient(host: host, port: port)
        client.onDisconnected = { [weak self] _ in
            Task { await self?.dropConnection() }
        }
        let user = user, password = password, share = share
        do {
            try await Self.withTimeout(seconds: Self.connectTimeout) {
                // An empty user name signs in as a guest.
                try await client.login(username: user.isEmpty ? "guest" : user, password: user.isEmpty ? "" : password)
                _ = try await client.connectShare(share)
            }
        } catch {
            throw RemoteError.notConnected(Self.explain(error, host: host, share: share))
        }
        self.client = client
        return client
    }

    /// How long to wait for the server before giving up. A PC that answers at all does so
    /// within a second or two on a home network; the system's own TCP timeout is over a minute.
    static let connectTimeout: Double = 12

    struct TimedOut: Error {}

    /// Runs `body`, giving up after `seconds`. A task group would wait for a login that
    /// ignores cancellation, so this races a continuation instead and leaves the stuck
    /// attempt behind.
    private static func withTimeout(seconds: Double, _ body: @escaping @Sendable () async throws -> Void) async throws {
        final class Once: @unchecked Sendable {
            private let lock = NSLock()
            private var done = false
            func claim() -> Bool {
                lock.lock(); defer { lock.unlock() }
                if done { return false }
                done = true
                return true
            }
        }
        let once = Once()
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            let work = Task {
                do {
                    try await body()
                    if once.claim() { continuation.resume() }
                } catch {
                    if once.claim() { continuation.resume(throwing: error) }
                }
            }
            Task {
                try? await Task.sleep(for: .seconds(seconds))
                if once.claim() {
                    work.cancel()
                    continuation.resume(throwing: TimedOut())
                }
            }
        }
    }

    /// Turns connection errors into something a person can act on.
    static func explain(_ error: Error, host: String, share: String) -> String {
        let unreachable = "Couldn't reach \(host). Check that it's the computer's address (not the router's), "
            + "that it's on the same network, and that file sharing is allowed through its firewall "
            + "(on Windows, set the network to Private)."
        if error is TimedOut { return unreachable }
        let text = String(describing: error)
        let posix = (error as NSError).domain == NSPOSIXErrorDomain ? (error as NSError).code : nil
        if [60, 61, 64, 65].contains(posix ?? -1)
            || text.contains("Operation timed out") || text.contains("Connection refused")
            || text.contains("No route to host") || text.contains("Host is down") {
            return unreachable
        }
        if let response = error as? ErrorResponse {
            switch ErrorCode(rawValue: response.header.status) {
            case .logonFailure, .accessDenied:
                return "\(host) refused the user name or password. Windows needs your PC account; "
                    + "with a Microsoft account, use its email and password (not your PIN). Guest sign-in is off on most PCs."
            case .badNetworkName:
                return "\(host) has no shared folder called \"\(share)\". Check the share name."
            default:
                break
            }
        }
        return "Couldn't connect to \(share) on \(host): \(error.localizedDescription)"
    }

    private func dropConnection() { client = nil }

    private func full(_ path: String) -> String {
        [folder, path].filter { !$0.isEmpty }.joined(separator: "/")
    }

    /// Runs `body`, connecting again once if the old connection had gone.
    private func withClient<T>(_ body: (SMBClient) async throws -> T) async throws -> T {
        do {
            return try await body(try await connected())
        } catch let error as RemoteError {
            throw error
        } catch {
            client = nil
            return try await body(try await connected())
        }
    }

    public func list(_ path: String) async throws -> [RemoteItem] {
        let target = full(path)
        return try await withClient { client in
            try await client.listDirectory(path: target).compactMap { file in
                guard file.name != ".", file.name != "..", !file.isHidden else { return nil }
                return RemoteItem(name: file.name, isDirectory: file.isDirectory,
                                  size: file.isDirectory ? nil : Int64(file.size), modified: file.lastWriteTime)
            }
        }
    }

    public func download(_ path: String, to destination: URL, progress: (@Sendable (Double) -> Void)?) async throws {
        let target = full(path)
        try FileManager.default.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        try await withClient { client in
            try await client.download(path: target, localPath: destination, overwrite: true) { fraction in
                progress?(min(0.99, fraction))
            }
        }
    }

    public nonisolated func close() {
        Task { await self.logoff() }
    }

    private func logoff() async {
        guard let client else { return }
        self.client = nil
        _ = try? await client.disconnectShare()
        _ = try? await client.logoff()
    }
}
