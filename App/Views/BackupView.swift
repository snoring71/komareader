import ComicCore
import SwiftUI
import UniformTypeIdentifiers

/// Settings › Backups (#167): back up now, weekly backups, the list of backups, restoring one,
/// and settings export and import (#169).
struct BackupView: View {
    @Environment(AppModel.self) private var model
    @State private var restoring: AppBackup.Entry?
    @State private var pickedBackup: URL?
    /// Which file the file picker is choosing (one picker: a view can only show one).
    @State private var importing: Importing = .backup
    @State private var showImporter = false
    @State private var exportFile: ExportFile?
    @State private var exportName = ""
    @State private var message: String?
    @State private var preparing = false

    var body: some View {
        let backups = model.backups
        ThemedForm {
            Section {
                if let working = backups.working {
                    LabeledContent(working) { ProgressView() }
                } else {
                    Button("Back Up Now", systemImage: "externaldrive.badge.plus") {
                        Task { await model.backUpNow() }
                    }
                    .accessibilityIdentifier("backup-now")
                }
                Toggle("Back Up Every Week", isOn: Binding(get: { backups.automatic }, set: { backups.automatic = $0 }))
                    .accessibilityIdentifier("backup-weekly")
                Button("Restore from File…", systemImage: "folder") { importing = .backup; showImporter = true }
                    .disabled(backups.working != nil)
                if let error = backups.lastError {
                    Text(error).font(.footnote).foregroundStyle(.orange)
                }
            } footer: {
                Text("A backup holds each library's tags, Read and Favorite marks, ratings, book data, edited covers, reader settings, page tables, lists and reading progress, plus your settings. It doesn't hold the comics themselves, and books you've never opened or changed have no data to save, so the count can be lower than the library's. Backups are kept in \(folderName). The latest \(AppBackup.keepAutomatic) weekly backups are kept.")
            }

            Section("Backups") {
                if backups.entries.isEmpty {
                    Text("No backups yet").foregroundStyle(.secondary)
                }
                ForEach(backups.entries) { entry in
                    Menu {
                        Button("Restore…", systemImage: "clock.arrow.circlepath") { restoring = entry }
                        Button("Save as .zip…", systemImage: "doc.zipper") { Task { await exportZip(entry) } }
                        Divider()
                        Button("Delete", systemImage: "trash", role: .destructive) { backups.delete(entry) }
                    } label: {
                        row(entry)
                    }
                    .disabled(backups.working != nil || preparing)
                    .swipeActions {
                        Button("Delete", systemImage: "trash", role: .destructive) { backups.delete(entry) }
                    }
                }
            }

            Section {
                Button("Export Settings…", systemImage: "square.and.arrow.up") { exportSettings() }
                    .accessibilityIdentifier("settings-export")
                Button("Import Settings…", systemImage: "square.and.arrow.down") { importing = .settings; showImporter = true }
                    .accessibilityIdentifier("settings-import")
            } header: {
                Text("Settings File")
            } footer: {
                Text("Book Defaults, saved looks, file-name rules, library appearance, cover labels and reading settings, as one file. Importing replaces those settings on this \(DeviceKind.name), and iCloud Sync takes them to your other devices.")
            }
        }
        .navigationTitle("Backups")
        .navigationBarTitleDisplayMode(.inline)
        .task { await backups.refresh() }
        .refreshable { await backups.refresh() }
        .confirmationDialog(restoreTitle, isPresented: Binding(get: { restoring != nil || pickedBackup != nil },
                                                             set: { if !$0 { restoring = nil; pickedBackup = nil } }),
                            titleVisibility: .visible) {
            Button("Restore", role: .destructive) {
                let folder = restoring?.url ?? pickedBackup
                restoring = nil
                pickedBackup = nil
                guard let folder else { return }
                Task {
                    if await model.restoreBackup(from: folder) { message = "Restored. The library is opening again with the backup's data." }
                }
            }
            .accessibilityIdentifier("backup-restore-confirm")
        } message: {
            Text("Tags, marks, ratings, book data, covers, reader settings, lists and settings go back to how they were in the backup. Reading progress since then is kept, and books added since are left alone. A backup of how things are now is made first.")
        }
        .fileImporter(isPresented: $showImporter,
                      allowedContentTypes: importing == .settings ? [.json] : [.folder, .zip]) { result in
            guard case .success(let url) = result else { return }
            if importing == .settings {
                importSettings(from: url)
            } else {
                Task { pickedBackup = await backups.open(picked: url) }
            }
        }
        .fileExporter(isPresented: Binding(get: { exportFile != nil }, set: { if !$0 { exportFile = nil } }),
                      document: exportFile, contentType: exportFile?.contentType ?? .json, defaultFilename: exportName) { _ in
            exportFile = nil
        }
        .alert(message ?? "", isPresented: Binding(get: { message != nil }, set: { if !$0 { message = nil } })) {
            Button("OK") { message = nil }
        }
    }

    private enum Importing { case backup, settings }

    private var folderName: String {
        model.backups.isCloud ? "iCloud Drive › Comic Reader › Backups" : "Files › On My \(DeviceKind.name) › Comic Reader › Backups"
    }

    private var restoreTitle: String {
        if let restoring { return "Restore the backup from \(restoring.manifest.createdAt.formatted(date: .abbreviated, time: .shortened))?" }
        if let pickedBackup, let manifest = DataBackup.manifest(in: pickedBackup) {
            return "Restore the backup from \(manifest.createdAt.formatted(date: .abbreviated, time: .shortened))?"
        }
        return "Restore this backup?"
    }

    private func row(_ entry: AppBackup.Entry) -> some View {
        let manifest = entry.manifest
        return VStack(alignment: .leading, spacing: 2) {
            Text(manifest.createdAt.formatted(date: .abbreviated, time: .shortened))
                .foregroundStyle(.primary)
            Text("\(manifest.device) · \(manifest.bookCount.formatted()) books with saved data\(manifest.automatic ? " · Weekly" : "")")
                .font(.subheadline)
                .foregroundStyle(.secondary)
        }
    }

    private func exportZip(_ entry: AppBackup.Entry) async {
        preparing = true
        defer { preparing = false }
        guard let zip = await model.backups.zip(entry), let data = try? Data(contentsOf: zip) else { return }
        exportName = zip.deletingPathExtension().lastPathComponent
        exportFile = ExportFile(data: data, contentType: .zip)
    }

    private func exportSettings() {
        guard let data = try? model.settingsSync.exportData() else {
            message = "Could not export the settings."
            return
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd"
        exportName = "Comic Reader Settings \(formatter.string(from: Date()))"
        exportFile = ExportFile(data: data, contentType: .json)
    }

    private func importSettings(from url: URL) {
        let accessing = url.startAccessingSecurityScopedResource()
        defer { if accessing { url.stopAccessingSecurityScopedResource() } }
        do {
            let data = try Data(contentsOf: url)
            try model.settingsSync.importData(data)
            message = "Settings imported."
        } catch {
            message = "That file isn't a Comic Reader settings file."
        }
    }
}

/// A file to save with the system's file exporter.
struct ExportFile: FileDocument {
    static var readableContentTypes: [UTType] { [.json, .zip] }
    let data: Data
    var contentType: UTType = .json

    init(data: Data, contentType: UTType) {
        self.data = data
        self.contentType = contentType
    }

    init(configuration: ReadConfiguration) throws {
        data = configuration.file.regularFileContents ?? Data()
    }

    func fileWrapper(configuration: WriteConfiguration) throws -> FileWrapper {
        FileWrapper(regularFileWithContents: data)
    }
}
