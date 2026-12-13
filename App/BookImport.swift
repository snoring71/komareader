import ComicCore
import CoreTransferable
import Foundation
import LibraryKit
import UniformTypeIdentifiers

/// Copies books into a library folder (#151, #152): from Open In and the share sheet, drag and
/// drop, the Import button and Wi-Fi upload.
enum BookImport {
    /// File types offered in the Import picker and accepted by drops.
    /// What the import picker lets you choose: any file or folder. Cloud apps such as
    /// Google Drive label files by their own MIME types (a .cbz is often just "data"), so a
    /// list of comic types greys those files out. `copy` skips anything that isn't a book.
    static let contentTypes: [UTType] = [.data, .folder]

    /// Whether a file name is a book the app reads (or a folder, which may hold pages).
    static func isBook(name: String) -> Bool {
        guard let format = BookFormat.from(pathExtension: (name as NSString).pathExtension) else { return false }
        return format.isEnabled
    }

    /// A name for `name` that is free in `folder`: "Name.cbz", then "Name 2.cbz" and so on.
    static func freeURL(for name: String, in folder: URL) -> URL {
        let fm = FileManager.default
        var url = folder.appendingPathComponent(name)
        let base = (name as NSString).deletingPathExtension, ext = (name as NSString).pathExtension
        var n = 2
        while fm.fileExists(atPath: url.path) {
            url = folder.appendingPathComponent(ext.isEmpty ? "\(base) \(n)" : "\(base) \(n).\(ext)")
            n += 1
        }
        return url
    }

    /// A safe relative folder path from user or browser input: no "..", no hidden parts.
    static func cleanPath(_ path: String) -> String? {
        let parts = path.split(separator: "/").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        guard !parts.contains(where: { $0 == ".." || $0 == "." || $0.hasPrefix(".") }) else { return nil }
        return parts.joined(separator: "/")
    }

    struct Result: Sendable {
        var copied: [String] = []
        var skipped: [String] = []
        var failed: [String] = []
    }

    /// Copies each file (or folder of pages) into `folder`, reading through NSFileCoordinator so
    /// files in other apps' folders are fetched first. Other files are skipped.
    static func copy(_ urls: [URL], into folder: URL, progress: (@Sendable (Int) -> Void)? = nil) -> Result {
        var result = Result()
        let fm = FileManager.default
        try? fm.createDirectory(at: folder, withIntermediateDirectories: true)
        for (i, source) in urls.enumerated() {
            let accessing = source.startAccessingSecurityScopedResource()
            defer { if accessing { source.stopAccessingSecurityScopedResource() } }
            let name = source.lastPathComponent
            let isDirectory = (try? source.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true
            guard isDirectory || isBook(name: name) else {
                result.skipped.append(name)
                continue
            }
            var coordinationError: NSError?
            var copyError: Error?
            NSFileCoordinator().coordinate(readingItemAt: source, options: [.withoutChanges], error: &coordinationError) { readable in
                do {
                    try fm.copyItem(at: readable, to: freeURL(for: name, in: folder))
                } catch {
                    copyError = error
                }
            }
            if coordinationError == nil, copyError == nil { result.copied.append(name) } else { result.failed.append(name) }
            progress?(i + 1)
        }
        return result
    }
}

/// A file dropped on the library (#151). The system hands over a copy, which is moved aside
/// before the drop's own copy goes away.
struct DroppedBook: Transferable {
    let url: URL

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(importedContentType: .item) { received in
            let dir = FileManager.default.temporaryDirectory.appendingPathComponent("Drops-\(UUID().uuidString)", isDirectory: true)
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            let copy = dir.appendingPathComponent(received.file.lastPathComponent)
            try FileManager.default.copyItem(at: received.file, to: copy)
            return DroppedBook(url: copy)
        }
    }
}

extension AppModel {
    /// The folder of the open library that new books go into: the folder open in the library
    /// view, else the library's top folder.
    var importFolderPath: String {
        for item in libraryPath.reversed() + [selection ?? .all] {
            if case .folder(let path) = item { return path }
        }
        return ""
    }

    /// Copies books into the open library's open folder, then rescans. `temporary` files (from
    /// a drop) are deleted afterwards.
    func importBooks(_ urls: [URL], temporary: Bool = false) {
        guard !urls.isEmpty else { return }
        guard !isAllLibraries else {
            errorMessage = "All Libraries shows several libraries, so books can't be added to it. Switch to one library first."
            return
        }
        guard let root = libraryURL else { return }
        guard currentLibrary?.source.isWritable != false else {
            errorMessage = "Books can't be added to “\(libraryName)”, which is read from a server. Open a library on this \(DeviceKind.isPhone ? "iPhone" : "iPad") or a Files folder first."
            return
        }
        let path = importFolderPath
        let folder = path.isEmpty ? root : root.appendingPathComponent(path, isDirectory: true)
        importStatus = ImportStatus(total: urls.count, done: 0)
        Task {
            let result = await Task.detached(priority: .userInitiated) {
                let result = BookImport.copy(urls, into: folder) { done in
                    Task { @MainActor [weak self] in self?.importStatus?.done = done }
                }
                if temporary {
                    for url in urls { try? FileManager.default.removeItem(at: url.deletingLastPathComponent()) }
                }
                return result
            }.value
            importStatus = nil
            if !result.copied.isEmpty { await rescan(showProgress: false) }
            if !result.failed.isEmpty || !result.skipped.isEmpty {
                var lines: [String] = []
                if !result.copied.isEmpty { lines.append("Added \(result.copied.count) \(result.copied.count == 1 ? "book" : "books") to \(path.isEmpty ? libraryName : path).") }
                if !result.failed.isEmpty { lines.append("Could not copy: \(result.failed.joined(separator: ", ")).") }
                if !result.skipped.isEmpty { lines.append("Not comics: \(result.skipped.joined(separator: ", ")).") }
                errorMessage = lines.joined(separator: "\n")
            }
        }
    }

    /// A file opened in the app from Files, the share sheet, Mail or AirDrop (#151).
    func handleOpenURL(_ url: URL) {
        guard url.isFileURL else { return }
        // A book already in the open library just opens.
        if let root = libraryURL?.standardizedFileURL.path, url.standardizedFileURL.path.hasPrefix(root + "/") {
            let relative = String(url.standardizedFileURL.path.dropFirst(root.count + 1))
            if let book = books.first(where: { $0.relativePath == relative }) {
                Task { await open(book) }
                return
            }
        }
        pendingOpenURLs.append(url)
        importPrompt = true
    }

    /// Answer to the prompt for opened files: copy them into this library.
    func importPendingOpenURLs() {
        let urls = pendingOpenURLs
        pendingOpenURLs = []
        importBooks(urls)
    }
}

struct ImportStatus: Equatable {
    var total: Int
    var done: Int
}
