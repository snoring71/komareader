import ArchiveKit
import ComicCore
import Foundation
import LibraryKit
import Observation

/// Backups of the app's own data (#167): Back Up Now, a weekly automatic backup, the list of
/// backups, sharing one as a .zip, and restoring.
///
/// Backups go in a Backups folder beside the data: iCloud Drive › Comic Reader › Backups when
/// iCloud is on (so they outlive the device), else Files › On My iPad › Comic Reader › Backups.
@MainActor
@Observable
final class AppBackup {
    static let automaticKey = "backup.automatic"
    static let lastAutomaticKey = "backup.lastAutomatic"
    /// Automatic backups kept; older ones are deleted. Backups made by hand are kept.
    static let keepAutomatic = 5
    static let interval: TimeInterval = 7 * 24 * 60 * 60

    struct Entry: Identifiable, Hashable {
        let url: URL
        let manifest: DataBackup.Manifest
        var id: URL { url }
        static func == (a: Entry, b: Entry) -> Bool { a.url == b.url && a.manifest == b.manifest }
        func hash(into hasher: inout Hasher) { hasher.combine(url) }
    }

    private(set) var entries: [Entry] = []
    /// What is happening now ("Backing up…"), shown in place of the buttons.
    private(set) var working: String?
    var lastError: String?
    /// Where backups are kept, once known.
    private(set) var folder: URL?
    private(set) var isCloud = false

    var automatic: Bool = UserDefaults.standard.object(forKey: AppBackup.automaticKey) as? Bool ?? true {
        didSet { UserDefaults.standard.set(automatic, forKey: Self.automaticKey) }
    }

    /// The data folder and where its backups go. Off the main thread: the first iCloud lookup is slow.
    private func locate() async -> (dataRoot: URL, folder: URL) {
        let onDevice = LibraryList.onDeviceRoot
        let found = await Task.detached(priority: .utility) { () -> (URL, Bool) in
            let location = LibraryLocation.appDataRoot()
            return (location.url, location.isCloud)
        }.value
        let folder = (found.1 ? found.0 : onDevice).appendingPathComponent("Backups", isDirectory: true)
        self.folder = folder
        self.isCloud = found.1
        return (found.0, folder)
    }

    /// Reads the list of backups, newest first.
    func refresh() async {
        let folder = await locate().folder
        entries = await Task.detached(priority: .utility) { Self.list(in: folder) }.value
    }

    nonisolated private static func list(in folder: URL) -> [Entry] {
        let fm = FileManager()
        let urls = (try? fm.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        // Backups made on another device may still be in iCloud only.
        try? fm.startDownloadingUbiquitousItem(at: folder)
        return urls.filter { !$0.lastPathComponent.hasPrefix(".") }
            .compactMap { url in DataBackup.manifest(in: url).map { Entry(url: url, manifest: $0) } }
            .sorted { $0.manifest.createdAt > $1.manifest.createdAt }
    }

    /// Makes a backup now. `settings` is the settings file to put in it.
    @discardableResult
    func backUp(automatic: Bool = false, settings: Data?, device: String) async -> Bool {
        guard working == nil else { return false }
        working = "Backing Up…"
        defer { working = nil }
        let (dataRoot, folder) = await locate()
        let now = Date()
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH.mm"
        let name = "Backup \(formatter.string(from: now))"
        do {
            try await Task.detached(priority: automatic ? .background : .userInitiated) {
                let fm = FileManager()
                try fm.createDirectory(at: folder, withIntermediateDirectories: true)
                var target = folder.appendingPathComponent(name, isDirectory: true)
                var n = 2
                while fm.fileExists(atPath: target.path) {
                    target = folder.appendingPathComponent("\(name) (\(n))", isDirectory: true)
                    n += 1
                }
                try DataBackup.make(dataRoot: dataRoot, into: target, settings: settings, createdAt: now,
                                    automatic: automatic, device: device)
                if automatic { Self.pruneAutomatic(in: folder) }
            }.value
            if automatic { UserDefaults.standard.set(now, forKey: Self.lastAutomaticKey) }
            lastError = nil
        } catch {
            lastError = "Could not back up: \(error.localizedDescription)"
        }
        entries = await Task.detached(priority: .utility) { Self.list(in: folder) }.value
        return lastError == nil
    }

    /// The weekly backup, if it is on and due. Called when a library opens.
    func backUpIfDue(settings: @escaping () -> Data?, device: String) {
        guard automatic, working == nil else { return }
        let last = UserDefaults.standard.object(forKey: Self.lastAutomaticKey) as? Date ?? .distantPast
        guard Date().timeIntervalSince(last) >= Self.interval else { return }
        Task {
            // After the library has settled.
            try? await Task.sleep(for: .seconds(20))
            await backUp(automatic: true, settings: settings(), device: device)
        }
    }

    nonisolated private static func pruneAutomatic(in folder: URL) {
        let automatic = list(in: folder).filter(\.manifest.automatic)
        for old in automatic.dropFirst(keepAutomatic) {
            try? FileManager().removeItem(at: old.url)
        }
    }

    func delete(_ entry: Entry) {
        do {
            var error: NSError?
            var deleteError: Error?
            NSFileCoordinator(filePresenter: nil).coordinate(writingItemAt: entry.url, options: .forDeleting, error: &error) { url in
                do { try FileManager().removeItem(at: url) } catch { deleteError = error }
            }
            if let failure = (error as Error?) ?? deleteError { throw failure }
            entries.removeAll { $0.id == entry.id }
        } catch {
            lastError = "Could not delete the backup: \(error.localizedDescription)"
        }
    }

    /// The backup as a .zip in a temporary folder, to share or save elsewhere.
    func zip(_ entry: Entry) async -> URL? {
        let source = entry.url
        let result = await Task.detached(priority: .userInitiated) { () -> URL? in
            var zipped: URL?
            var error: NSError?
            // Asking to read a folder "for uploading" makes the system zip it.
            NSFileCoordinator(filePresenter: nil).coordinate(readingItemAt: source, options: .forUploading, error: &error) { url in
                let target = FileManager.default.temporaryDirectory.appendingPathComponent("\(source.lastPathComponent).zip")
                try? FileManager.default.removeItem(at: target)
                if (try? FileManager.default.copyItem(at: url, to: target)) != nil { zipped = target }
            }
            return zipped
        }.value
        if result == nil { lastError = "Could not make a .zip of the backup." }
        return result
    }

    /// A backup picked in Files: a backup folder, or a .zip of one, unpacked into a temporary
    /// folder. Returns the folder holding backup.json.
    func open(picked url: URL) async -> URL? {
        let accessing = url.startAccessingSecurityScopedResource()
        defer { if accessing { url.stopAccessingSecurityScopedResource() } }
        let found = await Task.detached(priority: .userInitiated) { () -> URL? in
            let fm = FileManager()
            let temp = fm.temporaryDirectory.appendingPathComponent("Restore-\(UUID().uuidString)", isDirectory: true)
            var isFolder: ObjCBool = false
            if fm.fileExists(atPath: url.path, isDirectory: &isFolder), isFolder.boolValue {
                // Copied, so the restore reads it after access to the picked folder ends.
                try? fm.createDirectory(at: temp, withIntermediateDirectories: true)
                let copy = temp.appendingPathComponent(url.lastPathComponent, isDirectory: true)
                var error: NSError?
                NSFileCoordinator(filePresenter: nil).coordinate(readingItemAt: url, options: [], error: &error) { url in
                    try? fm.copyItem(at: url, to: copy)
                }
                return DataBackup.manifest(in: copy) == nil ? nil : copy
            }
            guard (try? ArchiveExtract.extractAll(from: url, to: temp)) != nil else { return nil }
            if DataBackup.manifest(in: temp) != nil { return temp }
            // A zip of the folder holds the folder.
            let inner = (try? fm.contentsOfDirectory(at: temp, includingPropertiesForKeys: nil)) ?? []
            return inner.first { DataBackup.manifest(in: $0) != nil }
        }.value
        if found == nil { lastError = "That file isn't a Comic Reader backup." }
        return found
    }

    /// Puts a backup back into the data folder (see `DataBackup.restore`).
    func restoreData(from folder: URL) async -> DataBackup.RestoreResult? {
        working = "Restoring…"
        defer { working = nil }
        let dataRoot = await locate().dataRoot
        do {
            let result = try await Task.detached(priority: .userInitiated) {
                try DataBackup.restore(from: folder, into: dataRoot)
            }.value
            lastError = nil
            return result
        } catch {
            lastError = "Could not restore: \(error.localizedDescription)"
            return nil
        }
    }
}
