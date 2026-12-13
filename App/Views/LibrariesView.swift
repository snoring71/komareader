import SwiftUI

/// Settings › Libraries (#148): every library on this device, which one is open, and adding,
/// renaming, reordering and removing them.
struct LibrariesView: View {
    @Environment(AppModel.self) private var model
    @State private var showFolderPicker = false
    @State private var askDeviceName = false
    @State private var newName = ""
    @State private var renaming: LibraryEntry?
    @State private var removing: LibraryEntry?
    @State private var networkForm: NetworkLibraryForm.Kind?

    var body: some View {
        Form {
            Section {
                ForEach(model.libraries) { entry in
                    Button {
                        Task { await model.switchLibrary(to: entry.id) }
                    } label: {
                        LibraryRow(entry: entry, isCurrent: entry.id == model.currentLibraryId)
                    }
                    .foregroundStyle(.primary)
                    .contextMenu {
                        Button("Rename…", systemImage: "pencil") {
                            newName = entry.name
                            renaming = entry
                        }
                        Button("Remove from This Device", systemImage: "minus.circle", role: .destructive) { removing = entry }
                    }
                    .swipeActions {
                        Button("Remove", role: .destructive) { removing = entry }
                        Button("Rename") {
                            newName = entry.name
                            renaming = entry
                        }
                    }
                    .accessibilityIdentifier("library-row-\(entry.name)")
                }
                .onMove { model.moveLibraries(from: $0, to: $1) }
            } header: {
                Text("Libraries")
            } footer: {
                Text("Tap a library to open it. Reading progress, covers, tags and lists are kept for each library and sync through iCloud. Removing a library from this device never deletes its books.")
            }

            Section {
                Button("Folder from Files…", systemImage: "folder.badge.plus") { showFolderPicker = true }
                    .accessibilityIdentifier("add-library-files")
                Button(DeviceKind.isPhone ? "On This iPhone…" : "On This iPad…", systemImage: DeviceKind.isPhone ? "iphone" : "ipad") {
                    newName = "Comics"
                    askDeviceName = true
                }
                .accessibilityIdentifier("add-library-device")
                Button("WebDAV Server…", systemImage: "server.rack") { networkForm = .webdav }
                    .accessibilityIdentifier("add-library-webdav")
                Button("SMB Shared Folder…", systemImage: "externaldrive.connected.to.line.below") { networkForm = .smb }
                    .accessibilityIdentifier("add-library-smb")
                Button("Komga Server…", systemImage: "server.rack") { networkForm = .komga }
                    .accessibilityIdentifier("add-library-komga")
                Button("Kavita Server…", systemImage: "server.rack") { networkForm = .kavita }
                    .accessibilityIdentifier("add-library-kavita")
            } header: {
                Text("Add Library")
            } footer: {
                Text("A folder from Files can be in iCloud Drive, On My iPad, on a USB drive, on a server connected in Files, or in the Dropbox, Google Drive or OneDrive apps. A library on this device is a folder in Files › On My iPad › Comic Reader, where you can add books. WebDAV and SMB libraries list books from a NAS or computer and download them as you read.")
            }

            Section {
                NavigationLink {
                    CatalogsView()
                } label: {
                    Label("Catalogues", systemImage: "books.vertical.circle")
                }
                .accessibilityIdentifier("settings-catalogs")
            } footer: {
                Text("Browse OPDS catalogues from Komga, Kavita, Calibre and other servers, and download books into the open library.")
            }
            .foregroundStyle(.primary)
        }
        .foregroundStyle(.primary)
        .navigationTitle("Libraries")
        .toolbar { EditButton() }
        .sheet(item: $networkForm) { kind in
            NetworkLibraryForm(kind: kind).environment(model)
        }
        .fileImporter(isPresented: $showFolderPicker, allowedContentTypes: [.folder]) { result in
            if case .success(let url) = result {
                Task { await model.addFilesLibrary(url) }
            }
        }
        .alert("New Library", isPresented: $askDeviceName) {
            TextField("Name", text: $newName)
            Button("Cancel", role: .cancel) {}
            Button("Add") { Task { await model.addDeviceLibrary(named: newName) } }
        } message: {
            Text("The library's folder appears in Files under On My \(DeviceKind.isPhone ? "iPhone" : "iPad") › Comic Reader.")
        }
        .alert("Rename Library", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } })) {
            TextField("Name", text: $newName)
            Button("Cancel", role: .cancel) {}
            Button("Rename") { if let entry = renaming { model.renameLibrary(entry.id, to: newName) } }
        } message: {
            Text("Only the name shown in the app changes, not the folder.")
        }
        .confirmationDialog(removing.map { "Remove “\($0.name)” from this device?" } ?? "",
                            isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
                            titleVisibility: .visible) {
            Button("Remove Library", role: .destructive) {
                if let entry = removing { Task { await model.removeLibrary(entry.id) } }
            }
        } message: {
            Text("The books are not deleted, and their progress and covers stay in iCloud for when you add the library again.")
        }
    }
}

struct LibraryRow: View {
    let entry: LibraryEntry
    let isCurrent: Bool

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: entry.source.systemImage)
                .frame(width: 24)
            VStack(alignment: .leading, spacing: 2) {
                Text(entry.name)
                Text(entry.source.kindName)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if isCurrent {
                Image(systemName: "checkmark")
                    .fontWeight(.semibold)
                    .accessibilityLabel("Open")
            }
        }
        .contentShape(Rectangle())
    }
}
