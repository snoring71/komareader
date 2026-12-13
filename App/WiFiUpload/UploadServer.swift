import Foundation
import Network

/// A small web server for Upload over Wi-Fi (#152). A browser on the same network opens the
/// page it serves and sends books, which are written into the open library's folder.
///
/// Requests, one per connection:
/// - `GET /` the upload page
/// - `GET /api/list?path=<folder>` the folders and books in a folder, as JSON
/// - `POST /api/mkdir?path=<folder>` makes a folder
/// - `PUT /api/upload?path=<folder>&name=<file name>` the file as the body (streamed to disk)
final class UploadServer: @unchecked Sendable {
    enum State: Equatable, Sendable {
        case starting
        case running(port: UInt16)
        case failed(String)
    }

    let root: URL
    private let queue = DispatchQueue(label: "comicreader.upload-server")
    private var listener: NWListener?
    private let onState: @Sendable (State) -> Void
    private let onReceived: @Sendable (String) -> Void

    init(root: URL, onState: @escaping @Sendable (State) -> Void, onReceived: @escaping @Sendable (String) -> Void) {
        self.root = root
        self.onState = onState
        self.onReceived = onReceived
    }

    /// Starts on port 8080, else any free port.
    func start() {
        onState(.starting)
        start(port: 8080)
    }

    private func start(port: UInt16?) {
        do {
            let parameters = NWParameters.tcp
            parameters.allowLocalEndpointReuse = true
            let listener: NWListener
            if let port, let nwPort = NWEndpoint.Port(rawValue: port) {
                listener = try NWListener(using: parameters, on: nwPort)
            } else {
                listener = try NWListener(using: parameters)
            }
            listener.service = NWListener.Service(type: "_http._tcp")
            listener.stateUpdateHandler = { [weak self, weak listener] state in
                guard let self else { return }
                switch state {
                case .ready:
                    self.onState(.running(port: listener?.port?.rawValue ?? port ?? 0))
                case .failed(let error):
                    listener?.cancel()
                    if port != nil {
                        // 8080 is taken: try any port.
                        self.start(port: nil)
                    } else {
                        self.onState(.failed(error.localizedDescription))
                    }
                default:
                    break
                }
            }
            listener.newConnectionHandler = { [weak self] connection in
                guard let self else { connection.cancel(); return }
                HTTPConnection(connection: connection, server: self).start(on: self.queue)
            }
            self.listener = listener
            listener.start(queue: queue)
        } catch {
            if port != nil { start(port: nil) } else { onState(.failed(error.localizedDescription)) }
        }
    }

    func stop() {
        listener?.cancel()
        listener = nil
    }

    // MARK: Requests

    fileprivate func folderURL(_ path: String?) -> URL? {
        guard let clean = BookImport.cleanPath(path ?? "") else { return nil }
        return clean.isEmpty ? root : root.appendingPathComponent(clean, isDirectory: true)
    }

    fileprivate func list(_ path: String?) -> Data? {
        guard let folder = folderURL(path) else { return nil }
        let items = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: [.isDirectoryKey, .fileSizeKey], options: [.skipsHiddenFiles])) ?? []
        var folders: [String] = [], books: [[String: Any]] = []
        for item in items {
            let values = try? item.resourceValues(forKeys: [.isDirectoryKey, .fileSizeKey])
            if values?.isDirectory == true {
                folders.append(item.lastPathComponent)
            } else if BookImport.isBook(name: item.lastPathComponent) {
                books.append(["name": item.lastPathComponent, "size": values?.fileSize ?? 0])
            }
        }
        folders.sort { $0.localizedStandardCompare($1) == .orderedAscending }
        books.sort { ($0["name"] as? String ?? "").localizedStandardCompare($1["name"] as? String ?? "") == .orderedAscending }
        return try? JSONSerialization.data(withJSONObject: ["folders": folders, "books": books])
    }

    fileprivate func makeFolder(_ path: String?) -> Bool {
        guard let clean = BookImport.cleanPath(path ?? ""), !clean.isEmpty, let folder = folderURL(clean) else { return false }
        return (try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)) != nil
    }

    /// Moves a finished upload into place under a free name, and reports it.
    fileprivate func place(_ temp: URL, folder: String?, name: String) -> String? {
        let name = (name as NSString).lastPathComponent
        guard !name.hasPrefix("."), BookImport.isBook(name: name), let dir = folderURL(folder) else { return nil }
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let destination = BookImport.freeURL(for: name, in: dir)
        var coordinationError: NSError?
        var moved = false
        NSFileCoordinator().coordinate(writingItemAt: destination, options: [.forReplacing], error: &coordinationError) { url in
            moved = (try? FileManager.default.moveItem(at: temp, to: url)) != nil
        }
        guard moved else { return nil }
        let clean = BookImport.cleanPath(folder ?? "") ?? ""
        let relative = clean.isEmpty ? destination.lastPathComponent : "\(clean)/\(destination.lastPathComponent)"
        onReceived(relative)
        return relative
    }

    /// The device's addresses on the local network, Wi-Fi first.
    static func localAddresses() -> [String] {
        var addresses: [(name: String, address: String)] = []
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return [] }
        defer { freeifaddrs(list) }
        for pointer in sequence(first: first, next: { $0.pointee.ifa_next }) {
            let flags = Int32(pointer.pointee.ifa_flags)
            guard let addr = pointer.pointee.ifa_addr, addr.pointee.sa_family == UInt8(AF_INET),
                  flags & IFF_UP != 0, flags & IFF_LOOPBACK == 0 else { continue }
            let name = String(cString: pointer.pointee.ifa_name)
            // Wi-Fi (en0), and wired or USB Ethernet (en1…); not mobile data or VPNs.
            guard name.hasPrefix("en") else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            if getnameinfo(addr, socklen_t(addr.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 {
                let address = String(cString: host)
                // 169.254.x.x is a self-assigned link-local address (an adapter with no network
                // behind it, or a direct device link) that a computer on the Wi-Fi can't reach.
                if address.hasPrefix("169.254.") { continue }
                addresses.append((name, address))
            }
        }
        return addresses.sorted { $0.name < $1.name }.map(\.address)
    }
}

/// One request on one connection; the connection closes after the reply.
private final class HTTPConnection: @unchecked Sendable {
    private let connection: NWConnection
    private let server: UploadServer
    private var header = Data()
    private var method = "", path = "", query: [String: String] = [:]
    private var remaining = 0
    private var file: FileHandle?
    private var tempURL: URL?
    /// Kept alive until the connection ends.
    private var selfRef: HTTPConnection?

    init(connection: NWConnection, server: UploadServer) {
        self.connection = connection
        self.server = server
    }

    func start(on queue: DispatchQueue) {
        selfRef = self
        connection.stateUpdateHandler = { [weak self] state in
            switch state {
            case .failed, .cancelled: self?.finish()
            default: break
            }
        }
        connection.start(queue: queue)
        readHeader()
    }

    private func finish() {
        try? file?.close()
        file = nil
        if let tempURL { try? FileManager.default.removeItem(at: tempURL) }
        tempURL = nil
        selfRef = nil
    }

    private func readHeader() {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 64 * 1024) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            if let data { self.header.append(data) }
            if let end = self.header.range(of: Data("\r\n\r\n".utf8)) {
                let body = self.header[end.upperBound...]
                let head = String(decoding: self.header[..<end.lowerBound], as: UTF8.self)
                self.handle(head: head, body: Data(body))
            } else if error != nil || isComplete || self.header.count > 64 * 1024 {
                self.connection.cancel()
            } else {
                self.readHeader()
            }
        }
    }

    private func handle(head: String, body: Data) {
        let lines = head.components(separatedBy: "\r\n")
        let parts = lines.first?.split(separator: " ") ?? []
        guard parts.count >= 2 else { return reply(400, text: "Bad request") }
        method = String(parts[0]).uppercased()
        let components = URLComponents(string: "http://device" + String(parts[1]))
        path = components?.path ?? "/"
        for item in components?.queryItems ?? [] { query[item.name] = item.value ?? "" }
        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            headers[line[..<colon].lowercased()] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
        }

        switch (method, path) {
        case ("GET", "/"), ("GET", "/index.html"):
            reply(200, type: "text/html; charset=utf-8", body: Data(UploadPage.html.utf8))
        case ("GET", "/api/list"):
            if let data = server.list(query["path"]) { reply(200, type: "application/json", body: data) } else { reply(400, text: "Bad folder") }
        case ("POST", "/api/mkdir"):
            server.makeFolder(query["path"]) ? reply(201, text: "OK") : reply(400, text: "Could not make the folder")
        case ("PUT", "/api/upload"), ("POST", "/api/upload"):
            guard let lengthText = headers["content-length"], let length = Int(lengthText), length >= 0 else {
                return reply(411, text: "Length required")
            }
            guard let name = query["name"], BookImport.isBook(name: name) else { return reply(415, text: "Not a comic book file") }
            let temp = FileManager.default.temporaryDirectory.appendingPathComponent("upload-\(UUID().uuidString)")
            guard FileManager.default.createFile(atPath: temp.path, contents: nil), let handle = try? FileHandle(forWritingTo: temp) else {
                return reply(500, text: "Could not save")
            }
            tempURL = temp
            file = handle
            remaining = length
            let first = body.prefix(length)
            if !first.isEmpty {
                try? handle.write(contentsOf: first)
                remaining -= first.count
            }
            readBody()
        default:
            reply(404, text: "Not found")
        }
    }

    private func readBody() {
        guard remaining > 0 else { return finishUpload() }
        connection.receive(minimumIncompleteLength: 1, maximumLength: min(remaining, 1 << 20)) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            if let data, !data.isEmpty {
                do {
                    try self.file?.write(contentsOf: data)
                } catch {
                    return self.reply(507, text: "Could not save: \(error.localizedDescription)")
                }
                self.remaining -= data.count
            }
            if self.remaining <= 0 {
                self.finishUpload()
            } else if error != nil || isComplete {
                self.connection.cancel()
            } else {
                self.readBody()
            }
        }
    }

    private func finishUpload() {
        try? file?.close()
        file = nil
        guard let temp = tempURL else { return reply(500, text: "Could not save") }
        if let placed = server.place(temp, folder: query["path"], name: query["name"] ?? "") {
            tempURL = nil
            let json = (try? JSONSerialization.data(withJSONObject: ["path": placed])) ?? Data()
            reply(201, type: "application/json", body: json)
        } else {
            reply(500, text: "Could not save")
        }
    }

    private func reply(_ status: Int, text: String) {
        reply(status, type: "text/plain; charset=utf-8", body: Data(text.utf8))
    }

    private func reply(_ status: Int, type: String, body: Data) {
        let reason = HTTPURLResponse.localizedString(forStatusCode: status).capitalized
        var head = "HTTP/1.1 \(status) \(reason)\r\n"
        head += "Content-Type: \(type)\r\n"
        head += "Content-Length: \(body.count)\r\n"
        head += "Cache-Control: no-store\r\n"
        head += "Connection: close\r\n\r\n"
        var data = Data(head.utf8)
        data.append(body)
        connection.send(content: data, completion: .contentProcessed { [weak self] _ in
            self?.connection.cancel()
        })
    }
}
