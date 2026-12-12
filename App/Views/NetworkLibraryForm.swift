import SwiftUI

/// Add Library › WebDAV… or SMB… (#153, #155): the server's details, checked by listing the
/// folder before the library is added.
struct NetworkLibraryForm: View {
    enum Kind: String, Identifiable { case webdav, smb; var id: String { rawValue } }

    let kind: Kind
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var address = ""
    @State private var host = ""
    @State private var share = ""
    @State private var folder = ""
    @State private var user = ""
    @State private var password = ""
    @State private var checking = false
    @State private var error: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    if kind == .webdav {
                        TextField("https://nas.local:5006/comics", text: $address)
                            .keyboardType(.URL)
                            .textContentType(.URL)
                            .accessibilityIdentifier("webdav-address")
                    } else {
                        TextField("Server (name or address)", text: $host)
                            .keyboardType(.URL)
                            .accessibilityIdentifier("smb-host")
                        TextField("Share", text: $share)
                            .accessibilityIdentifier("smb-share")
                        TextField("Folder in the share (optional)", text: $folder)
                    }
                } header: {
                    Text(kind == .webdav ? "Folder Address" : "Server")
                } footer: {
                    Text(kind == .webdav
                         ? "The address of the folder that holds your comics on the WebDAV server, as your NAS or cloud service shows it."
                         : "For example a Mac with File Sharing on, a Windows shared folder, or a NAS. Leave the user name empty to connect as a guest.")
                }
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()

                Section("Sign In") {
                    TextField("User Name", text: $user)
                        .textContentType(.username)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                    SecureField("Password", text: $password)
                        .textContentType(.password)
                }

                Section {
                    TextField("Name (optional)", text: $name)
                } footer: {
                    Text("Books are listed from the server and downloaded when you open them. The password is kept in this device's keychain.")
                }

                if let error {
                    Section {
                        Label(error, systemImage: "exclamationmark.triangle")
                            .foregroundStyle(.red)
                    }
                }
            }
            .navigationTitle(kind == .webdav ? "WebDAV Library" : "SMB Library")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if checking {
                        ProgressView()
                    } else {
                        Button("Add") { Task { await add() } }
                            .disabled(kind == .webdav ? address.isEmpty : (host.isEmpty || share.isEmpty))
                    }
                }
            }
        }
    }

    private func add() async {
        checking = true
        error = nil
        defer { checking = false }
        let trim = { (text: String) in text.trimmingCharacters(in: .whitespacesAndNewlines) }
        let source: LibrarySource
        if kind == .webdav {
            var text = trim(address)
            if !text.contains("://") { text = "https://" + text }
            source = .webdav(url: text, user: trim(user))
        } else {
            var server = trim(host)
            if server.hasPrefix("smb://") { server.removeFirst(6) }
            server = server.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            source = .smb(host: server, share: trim(share).trimmingCharacters(in: CharacterSet(charactersIn: "/")),
                          folder: trim(folder).trimmingCharacters(in: CharacterSet(charactersIn: "/")), user: trim(user))
        }
        if let message = await model.addNetworkLibrary(name: trim(name), source: source, password: password) {
            error = message
        } else {
            dismiss()
        }
    }
}
