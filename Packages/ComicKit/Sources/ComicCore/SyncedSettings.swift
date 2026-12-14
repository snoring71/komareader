import Foundation

/// `settings.json` at the data root (`iCloud Drive/Comic Reader/settings.json`): the settings
/// that are about taste rather than about one device, so they follow the user to every device
/// (#140). Book Defaults, saved looks, file-name rules, library appearance and a few reading
/// switches.
///
/// Settings are kept in named groups. A group is changed and merged as a whole: the copy with
/// the newest `updatedAt` wins, so changing the cover shape on one device and Book Defaults on
/// another keeps both. Values are plain JSON; a reader that does not know a group keeps it as
/// it is.
public struct SyncedSettings: Codable, Equatable, Sendable {
    public struct Group: Codable, Equatable, Sendable {
        /// The group's settings by name. A setting left at its built-in value is absent.
        public var values: [String: LookupJSON]
        public var updatedAt: Date

        public init(values: [String: LookupJSON], updatedAt: Date) {
            self.values = values
            self.updatedAt = updatedAt
        }
    }

    public static let currentSchema = 1
    public static let fileName = "settings.json"

    public var schema: Int
    public var groups: [String: Group]

    public init(groups: [String: Group] = [:]) {
        self.schema = Self.currentSchema
        self.groups = groups
    }

    /// Each group from whichever side changed it last. Ties keep `self`.
    public func merged(with other: SyncedSettings) -> SyncedSettings {
        var result = self
        result.schema = max(schema, other.schema)
        for (name, theirs) in other.groups {
            if let mine = result.groups[name], mine.updatedAt >= theirs.updatedAt { continue }
            result.groups[name] = theirs
        }
        return result
    }

    // MARK: File

    /// Reads `settings.json` under `dataRoot`, folding in any iCloud conflict versions.
    /// Returns nil when there is no file yet (or it is still in iCloud only).
    public static func read(dataRoot: URL) -> SyncedSettings? {
        let url = dataRoot.appendingPathComponent(fileName)
        let decoder = RecordCoding.decoder()
        var settings = RecordStore.coordinatedRead(url).flatMap { try? decoder.decode(SyncedSettings.self, from: $0) }
        if let conflicts = NSFileVersion.unresolvedConflictVersionsOfItem(at: url), !conflicts.isEmpty {
            var merged = settings ?? SyncedSettings()
            for version in conflicts {
                if let data = try? Data(contentsOf: version.url), let other = try? decoder.decode(SyncedSettings.self, from: data) {
                    merged = merged.merged(with: other)
                }
            }
            if (try? RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(merged), to: url)) != nil {
                for version in conflicts { version.isResolved = true }
                try? NSFileVersion.removeOtherVersionsOfItem(at: url)
            }
            settings = merged
        }
        return settings
    }

    /// Merges `groups` into the file under `dataRoot` and writes it if anything changed.
    /// Returns the merged settings.
    @discardableResult
    public static func write(groups: [String: Group], dataRoot: URL) throws -> SyncedSettings {
        let url = dataRoot.appendingPathComponent(fileName)
        let existing = read(dataRoot: dataRoot)
        let merged = (existing ?? SyncedSettings()).merged(with: SyncedSettings(groups: groups))
        if merged != existing {
            try RecordStore.coordinatedWrite(try RecordCoding.encoder().encode(merged), to: url)
        }
        return merged
    }
}

/// Any JSON value, so a settings group can hold whatever its settings are.
public enum LookupJSON: Codable, Equatable, Sendable {
    case null
    case bool(Bool)
    case number(Double)
    case string(String)
    case array([LookupJSON])
    case object([String: LookupJSON])

    public init(from decoder: Decoder) throws {
        let container = try decoder.singleValueContainer()
        if container.decodeNil() {
            self = .null
        } else if let value = try? container.decode(Bool.self) {
            self = .bool(value)
        } else if let value = try? container.decode(Double.self) {
            self = .number(value)
        } else if let value = try? container.decode(String.self) {
            self = .string(value)
        } else if let value = try? container.decode([LookupJSON].self) {
            self = .array(value)
        } else {
            self = .object(try container.decode([String: LookupJSON].self))
        }
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        switch self {
        case .null: try container.encodeNil()
        case .bool(let value): try container.encode(value)
        case .number(let value):
            // Whole numbers as integers, so values meant as Int read back as Int.
            if value.rounded() == value, abs(value) < 1e15 { try container.encode(Int64(value)) } else { try container.encode(value) }
        case .string(let value): try container.encode(value)
        case .array(let value): try container.encode(value)
        case .object(let value): try container.encode(value)
        }
    }
}
