import Foundation

/// `library.json`: one per library, identifies which user folder the data belongs to.
public struct LibraryInfo: Codable, Equatable, Sendable {
    public static let currentSchema = 1
    public var schema: Int
    public var libraryId: String
    /// Name of the library folder the user picked (e.g. "Comics"), so other devices can
    /// match their own pick of the same folder to this data.
    public var folderName: String
    public var createdAt: Date
    /// Where the books come from, for libraries that are not a folder picked in Files (#148):
    /// `device:<name>` for a library kept on the device, `webdav://host/path` and so on. Devices
    /// match their own library to this data by `sourceKey` when it is set, else by `folderName`.
    /// Absent for Files folders, so libraries made before several libraries are unchanged.
    public var sourceKey: String?

    public init(libraryId: String = UUID().uuidString, folderName: String, sourceKey: String? = nil, createdAt: Date = Date()) {
        self.schema = Self.currentSchema
        self.libraryId = libraryId
        self.folderName = folderName
        self.sourceKey = sourceKey
        self.createdAt = createdAt
    }

    /// What a device matches its own library against: the source key, else the folder name.
    public var matchKey: String { sourceKey ?? folderName }
}
