import ComicCore
import Foundation
import Observation

/// Keeps the settings that are about taste, not about one device, in `settings.json` in the
/// app's iCloud folder, so every device shares them (#140). The settings themselves stay in
/// UserDefaults, where the views read them; this copies changed groups out, and newer groups
/// from other devices in.
///
/// Stays on each device: the cover-making policy, grid size, scroll positions, search
/// history, pinned items and sort orders.
@MainActor
final class SettingsSync {
    /// One setting: its UserDefaults key, and whether it is stored as JSON data.
    struct Key {
        let name: String
        var isJSONData = false
    }

    /// The synced groups. A group changes and merges as a whole.
    static let groups: [String: [Key]] = [
        "bookDefaults": [Key(name: "readerDefaults", isJSONData: true), Key(name: "namedLooks", isJSONData: true)],
        "fileNames": [Key(name: "fileNameRules", isJSONData: true)],
        "libraryAppearance": [Key(name: SettingsKeys.coverShape), Key(name: SettingsKeys.coverShadow),
                              Key(name: SettingsKeys.coverShadowDirection), Key(name: SettingsKeys.roundedCorners)],
        // What shows under the covers (#169): its own group, so devices on an older build
        // keep their cover shape and shadow.
        "libraryLabels": [Key(name: SettingsKeys.coverInfo), Key(name: SettingsKeys.coverInfoName),
                          Key(name: SettingsKeys.coverInfoPages), Key(name: SettingsKeys.coverInfoSize),
                          Key(name: SettingsKeys.coverInfoFormat), Key(name: SettingsKeys.coverInfoLocation),
                          Key(name: SettingsKeys.coverInfoRating), Key(name: TitleGrid.books.key),
                          Key(name: TitleGrid.series.key), Key(name: TitleGrid.folders.key)],
        "reading": [Key(name: CoverIntro.settingKey), Key(name: PageTurnFeedback.soundKey), Key(name: PageTurnFeedback.hapticKey),
                    Key(name: PageLoupe.enabledKey), Key(name: PageLoupe.zoomKey)],
        // Groups of their own, so devices on an older build leave them alone (#127, #181).
        "openingBooks": [Key(name: ShelfFlight.settingKey)],
        "readingGoals": [Key(name: ReadingGoals.yearlyBooksKey), Key(name: ReadingGoals.dailyMinutesKey)],
    ]

    /// Told which groups came in from another device, after they were put into UserDefaults.
    var onApplied: ((Set<String>) -> Void)?

    private let defaults = UserDefaults.standard
    private var dataRoot: URL?
    private var observer: NSObjectProtocol?
    private var pushTask: Task<Void, Never>?
    private var applying = false
    /// Write the file at the next push even if nothing changed here (after attaching).
    private var needsWrite = false

    /// What each group held when it last changed here or arrived, and when.
    private struct GroupState: Codable {
        var values: [String: JSONValue]
        var updatedAt: Date
    }
    private static let stateKey = "settingsSync.state"
    private var state: [String: GroupState] = [:]

    init() {
        if let data = defaults.data(forKey: Self.stateKey),
           let saved = try? JSONDecoder().decode([String: GroupState].self, from: data) {
            state = saved
        }
        // First run: a group the user never touched counts as older than anything synced, so a
        // new device takes the others' settings; a group already changed here counts as new.
        for (name, _) in Self.groups where state[name] == nil {
            let values = snapshot(name)
            state[name] = GroupState(values: values, updatedAt: values.isEmpty ? .distantPast : Date())
        }
        saveState()
    }

    /// Starts syncing with `settings.json` under `dataRoot` (only when it is the iCloud folder).
    func attach(dataRoot: URL, isCloud: Bool) {
        self.dataRoot = isCloud ? dataRoot : nil
        if observer == nil {
            observer = NotificationCenter.default.addObserver(forName: UserDefaults.didChangeNotification, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.localChangeSoon() }
            }
        }
        guard isCloud else { return }
        needsWrite = true
        pull()
        localChangeSoon()
    }

    /// Reads `settings.json` and takes every group that is newer than this device's copy.
    func pull() {
        guard let dataRoot else { return }
        Task {
            let remote = await Task.detached(priority: .utility) { SyncedSettings.read(dataRoot: dataRoot) }.value
            guard let remote else { return }
            self.apply(remote)
        }
    }

    private func apply(_ remote: SyncedSettings) {
        var applied: Set<String> = []
        applying = true
        for (name, group) in remote.groups {
            guard let keys = Self.groups[name] else { continue }
            let mine = state[name]
            guard group.updatedAt > (mine?.updatedAt ?? .distantPast) else { continue }
            if group.values != snapshot(name) {
                for key in keys {
                    if let value = group.values[key.name], let object = Self.object(from: value, key: key) {
                        defaults.set(object, forKey: key.name)
                    } else {
                        defaults.removeObject(forKey: key.name)
                    }
                }
                applied.insert(name)
            }
            state[name] = GroupState(values: snapshot(name), updatedAt: group.updatedAt)
        }
        applying = false
        saveState()
        if !applied.isEmpty { onApplied?(applied) }
    }

    /// A setting changed somewhere in UserDefaults: after a pause, see whether a synced group
    /// changed, and write it out.
    private func localChangeSoon() {
        guard !applying else { return }
        pushTask?.cancel()
        pushTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(1))
            guard let self, !Task.isCancelled else { return }
            self.push()
        }
    }

    private func push() {
        let now = Date()
        var changed = false
        for (name, _) in Self.groups {
            let values = snapshot(name)
            if values != state[name]?.values {
                state[name] = GroupState(values: values, updatedAt: now)
                changed = true
            }
        }
        if changed { saveState() }
        guard let dataRoot, changed || needsWrite else { return }
        needsWrite = false
        let groups = state.filter { $0.value.updatedAt > .distantPast }
            .mapValues { SyncedSettings.Group(values: $0.values, updatedAt: $0.updatedAt) }
        guard !groups.isEmpty else { return }
        Task {
            let merged = await Task.detached(priority: .utility) { try? SyncedSettings.write(groups: groups, dataRoot: dataRoot) }.value
            // Another device's newer group may have been in the file.
            if let merged { self.apply(merged) }
        }
    }

    // MARK: Export and import (#169)

    /// Every synced setting as it is now, as a settings file (the same format as settings.json).
    func exportData() throws -> Data {
        let now = Date()
        var groups: [String: SyncedSettings.Group] = [:]
        for name in Self.groups.keys {
            groups[name] = SyncedSettings.Group(values: snapshot(name), updatedAt: state[name]?.updatedAt ?? now)
        }
        return try RecordCoding.encoder().encode(SyncedSettings(groups: groups))
    }

    /// Takes every group in a settings file (an export, or a backup's), whatever its date. The
    /// groups then count as changed now, so they go to the other devices too. Returns the
    /// groups taken.
    @discardableResult
    func importData(_ data: Data) throws -> Set<String> {
        let settings = try RecordCoding.decoder().decode(SyncedSettings.self, from: data)
        var applied: Set<String> = []
        applying = true
        for (name, group) in settings.groups {
            guard let keys = Self.groups[name] else { continue }
            for key in keys {
                if let value = group.values[key.name], let object = Self.object(from: value, key: key) {
                    defaults.set(object, forKey: key.name)
                } else {
                    defaults.removeObject(forKey: key.name)
                }
            }
            applied.insert(name)
        }
        applying = false
        guard !applied.isEmpty else { throw CocoaError(.fileReadCorruptFile) }
        let now = Date()
        for name in applied { state[name] = GroupState(values: snapshot(name), updatedAt: now) }
        saveState()
        needsWrite = true
        push()
        onApplied?(applied)
        return applied
    }

    private func saveState() {
        if let data = try? JSONEncoder().encode(state) { defaults.set(data, forKey: Self.stateKey) }
    }

    // MARK: Values

    /// A group's settings as they are in UserDefaults now. Settings never set are left out.
    private func snapshot(_ name: String) -> [String: JSONValue] {
        var values: [String: JSONValue] = [:]
        for key in Self.groups[name] ?? [] {
            if let object = defaults.object(forKey: key.name), let value = Self.value(from: object, key: key) {
                values[key.name] = value
            }
        }
        return values
    }

    private static func value(from object: Any, key: Key) -> JSONValue? {
        if key.isJSONData {
            guard let data = object as? Data else { return nil }
            return try? JSONDecoder().decode(JSONValue.self, from: data)
        }
        if let string = object as? String { return .string(string) }
        if let number = object as? NSNumber {
            if CFGetTypeID(number) == CFBooleanGetTypeID() { return .bool(number.boolValue) }
            return .number(number.doubleValue)
        }
        return nil
    }

    private static func object(from value: JSONValue, key: Key) -> Any? {
        if key.isJSONData { return try? JSONEncoder().encode(value) }
        switch value {
        case .bool(let bool): return bool
        case .number(let number):
            if number.rounded() == number, abs(number) < 1e15 { return Int(number) }
            return number
        case .string(let string): return string
        default: return nil
        }
    }
}
