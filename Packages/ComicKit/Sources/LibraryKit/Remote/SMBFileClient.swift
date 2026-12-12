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
        do {
            // An empty user name signs in as a guest.
            try await client.login(username: user.isEmpty ? "guest" : user, password: user.isEmpty ? "" : password)
            _ = try await client.connectShare(share)
        } catch {
            throw RemoteError.notConnected("Couldn't connect to \(share) on \(host): \(error.localizedDescription)")
        }
        self.client = client
        return client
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
