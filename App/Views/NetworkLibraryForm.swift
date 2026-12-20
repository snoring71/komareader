import SwiftUI

/// Add Library › WebDAV… or SMB… (#153, #155): the server's details, checked by listing the
/// folder before the library is added.
struct NetworkLibraryForm: View {
    enum Kind: String, Identifiable {
        case webdav, smb, komga, kavita
        var id: String { rawValue }
        var usesAddress: Bool { self != .smb }
    }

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
            ThemedForm {
                Section {
                    if kind.usesAddress {
                        TextField(placeholder, text: $address)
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
                    Text(addressHelp)
                }
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()

                Section {
                    if kind != .kavita {
                        TextField("User Name", text: $user)
                            .textContentType(.username)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                    }
                    SecureField(kind == .kavita ? "API Key" : "Password", text: $password)
                        .textContentType(.password)
                } header: {
                    Text("Sign In")
                } footer: {
                    if kind == .kavita {
                        Text("Your API key is in Kavita under User Settings › 3rd Party Clients (or API Key / OPDS).")
                    } else if kind == .komga {
                        Text("Your Komga email and password. Or leave the user name empty and put an API key (Komga › Account Settings › API Keys) in the password field.")
                    }
                }

                Section {
                    TextField("Name (optional)", text: $name)
                } footer: {
                    Text(kind == .komga || kind == .kavita
                         ? "Books are listed from the server and downloaded when you open them. Covers come from the server, and reading progress goes both ways. The password or key is kept in this device's keychain."
                         : "Books are listed from the server and downloaded when you open them. The password is kept in this device's keychain.")
                }

                if let error {
                    Section {
                        Label(error, systemImage: "exclamationmark.triangle")
                            .foregroundStyle(.red)
                    }
                }
            }
            .navigationTitle(title)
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
                            .disabled(kind.usesAddress ? address.isEmpty : (host.isEmpty || share.isEmpty))
                    }
                }
            }
        }
    }

    private var title: String {
        switch kind {
        case .webdav: "WebDAV Library"
        case .smb: "SMB Library"
        case .komga: "Komga Server"
        case .kavita: "Kavita Server"
        }
    }

    private var placeholder: String {
        switch kind {
        case .komga: "https://komga.local:25600"
        case .kavita: "https://kavita.local:5000"
        default: "https://nas.local:5006/comics"
        }
    }

    private var addressHelp: String {
        switch kind {
        case .webdav: "The address of the folder that holds your comics on the WebDAV server, as your NAS or cloud service shows it."
        case .smb: "For example a Mac with File Sharing on, a Windows shared folder, or a NAS. Leave the user name empty to connect as a guest."
        case .komga: "The address you open Komga at in a browser. Every library on the server is shown, one folder per series."
        case .kavita: "The address you open Kavita at in a browser. Every library on the server is shown, one folder per series."
        }
    }

    private func add() async {
        checking = true
        error = nil
        defer { checking = false }
        let trim = { (text: String) in text.trimmingCharacters(in: .whitespacesAndNewlines) }
        let source: LibrarySource
        if kind.usesAddress {
            var text = trim(address)
            if !text.contains("://") { text = "https://" + text }
            switch kind {
            case .komga: source = .komga(url: text, user: trim(user))
            case .kavita: source = .kavita(url: text)
            default: source = .webdav(url: text, user: trim(user))
            }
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
