import Foundation
import LibraryKit

/// Where a library's books come from (#148).
enum LibrarySource: Codable, Hashable, Sendable {
    /// A folder picked in the Files app: iCloud Drive, On My iPad, a USB drive, a server
    /// connected in Files, or another company's cloud folder (#149). Kept as a bookmark.
    case files(bookmark: Data)
    /// A folder inside the app's own Documents, shown in Files as On My iPad › Comic Reader (#150).
    case onDevice(folder: String)
    /// A folder on a WebDAV server (#153). `url` is the folder's address; the password is in
    /// the Keychain under the library's id.
    case webdav(url: String, user: String)
    /// A folder on an SMB share (#155). The password is in the Keychain under the library's id.
    case smb(host: String, share: String, folder: String, user: String)
    /// A Komga server (#156): user name and password, or an API key with no user name.
    case komga(url: String, user: String)
    /// A Kavita server (#157), signed in with the user's API key (in the Keychain).
    case kavita(url: String)

    /// Network libraries list their books from a server and download them on demand.
    var isNetwork: Bool {
        switch self {
        case .webdav, .smb, .komga, .kavita: true
        default: false
        }
    }

    @MainActor var kindName: String {
        switch self {
        case .files: "Files Folder"
        case .onDevice: DeviceKind.isPhone ? "On This iPhone" : "On This iPad"
        case .webdav(let url, _): "WebDAV · \(URL(string: url)?.host() ?? url)"
        case .smb(let host, let share, _, _): "SMB · \(host)/\(share)"
        case .komga(let url, _): "Komga · \(URL(string: url)?.host() ?? url)"
        case .kavita(let url): "Kavita · \(URL(string: url)?.host() ?? url)"
        }
    }

    @MainActor var systemImage: String {
        switch self {
        case .files: "folder"
        case .onDevice: DeviceKind.isPhone ? "iphone" : "ipad"
        case .webdav, .smb, .komga, .kavita: "server.rack"
        }
    }

    /// Whether books can be copied into it (imports and Wi-Fi uploads, #151, #152).
    var isWritable: Bool { !isNetwork }
}

/// One library this device knows about. The list is kept per device, since each device may
/// reach different folders and servers; the books' data syncs through iCloud either way.
struct LibraryEntry: Codable, Hashable, Identifiable, Sendable {
    var id: String
    /// What the sidebar and Settings call it. Starts as the folder's name.
    var name: String
    var source: LibrarySource
    /// The name of the folder the books are in, matched across devices (`LibraryInfo.folderName`).
    var folderName: String
    /// `LibraryInfo.sourceKey`: nil for Files folders, so their data is the same as before.
    var sourceKey: String?
    /// Added to this library's per-device setting keys (pins, position, reopened book), empty
    /// for the library this device had before several libraries, so it keeps its settings.
    var settingsSuffix: String

    init(name: String, source: LibrarySource, folderName: String, sourceKey: String?, settingsSuffix: String? = nil) {
        let id = UUID().uuidString
        self.id = id
        self.name = name
        self.source = source
        self.folderName = folderName
        self.sourceKey = sourceKey
        self.settingsSuffix = settingsSuffix ?? ".\(id)"
    }

    /// The id that stands for All Libraries (#158) in `LibraryList.currentId`.
    static let allId = "all-libraries"
    /// All Libraries' suffix for its own pins, position and reopened book.
    static let allSuffix = ".all-libraries"
}

/// The libraries saved on this device and which one is open.
@MainActor
enum LibraryList {
    private static let listKey = "libraries.list"
    private static let currentKey = "libraries.current"

    static func load() -> [LibraryEntry] {
        guard let data = UserDefaults.standard.data(forKey: listKey),
              let list = try? JSONDecoder().decode([LibraryEntry].self, from: data) else { return migrated() }
        return list
    }

    static func save(_ list: [LibraryEntry]) {
        if let data = try? JSONEncoder().encode(list) { UserDefaults.standard.set(data, forKey: listKey) }
    }

    static var currentId: String? {
        get { UserDefaults.standard.string(forKey: currentKey) }
        set { UserDefaults.standard.set(newValue, forKey: currentKey) }
    }

    /// The one library folder saved before several libraries, as the first library.
    private static func migrated() -> [LibraryEntry] {
        guard let bookmark = LibraryLocation.savedBookmark() else { return [] }
        var stale = false
        let url = try? URL(resolvingBookmarkData: bookmark, options: [], relativeTo: nil, bookmarkDataIsStale: &stale)
        let name = url?.lastPathComponent ?? "Comics"
        let entry = LibraryEntry(name: name, source: .files(bookmark: bookmark), folderName: name, sourceKey: nil, settingsSuffix: "")
        save([entry])
        currentId = entry.id
        return [entry]
    }

    /// The parent folder of a library kept on the device.
    static var onDeviceRoot: URL { URL.documentsDirectory }
}

/// The open library's suffix for settings kept per library on this device.
@MainActor
enum LibraryScope {
    static var suffix = ""
    static func key(_ base: String) -> String { base + suffix }
}
