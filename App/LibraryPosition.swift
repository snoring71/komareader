import Foundation

/// Where the user was in the library (the sidebar item, the folders or series opened from it,
/// and the book at the top of the grid), saved on this device so a relaunch opens in the same
/// place.
@MainActor
enum LibraryPosition {
    // Per library (#148): the library this device had first keeps the plain keys.
    private static var selectionKey: String { LibraryScope.key("library.selection") }
    private static var pathKey: String { LibraryScope.key("library.path") }
    private static var anchorListKey: String { LibraryScope.key("library.anchorList") }
    private static var anchorBookKey: String { LibraryScope.key("library.anchorBook") }

    /// The demo library (UI tests) always starts on All Books.
    static var isEnabled: Bool { !AppModel.isDemo }

    /// True while a library closes (#148), so resetting the view does not overwrite where the
    /// user was in it.
    static var isSuspended = false

    static func save(selection: SidebarItem?, path: [SidebarItem]) {
        guard isEnabled, !isSuspended else { return }
        let defaults = UserDefaults.standard
        defaults.set(selection?.storageKey, forKey: selectionKey)
        defaults.set(path.map(\.storageKey), forKey: pathKey)
    }

    static func restore() -> (selection: SidebarItem, path: [SidebarItem], anchor: Anchor?)? {
        guard isEnabled, let key = UserDefaults.standard.string(forKey: selectionKey),
              let selection = SidebarItem(storageKey: key) else { return nil }
        let path = (UserDefaults.standard.stringArray(forKey: pathKey) ?? []).compactMap(SidebarItem.init(storageKey:))
        var anchor: Anchor?
        if let list = UserDefaults.standard.string(forKey: anchorListKey), let book = UserDefaults.standard.string(forKey: anchorBookKey) {
            anchor = Anchor(list: list, bookId: book)
        }
        return (selection, path, anchor)
    }

    /// The book at the top of a grid (`list` is the grid's `SidebarItem.storageKey`).
    struct Anchor: Equatable {
        let list: String
        let bookId: String
    }

    /// Kept in memory while scrolling and written out by `flush`, since the visible books
    /// change many times a second during a fast scroll.
    private static var pending: Anchor?

    static func noteTopBook(_ anchor: Anchor) {
        guard isEnabled else { return }
        pending = anchor
    }

    /// Writes the latest scroll position. Called when the app leaves the foreground.
    static func flush() {
        guard let anchor = pending else { return }
        pending = nil
        UserDefaults.standard.set(anchor.list, forKey: anchorListKey)
        UserDefaults.standard.set(anchor.bookId, forKey: anchorBookKey)
    }
}
