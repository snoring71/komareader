import Observation
import SwiftUI
import UIKit

/// Which theme is in use: one theme always, or (Match System) a light theme and a dark theme that
/// follow the system's Light/Dark setting. Kept on this device only, like the Windows app's.
struct ThemeChoice: Hashable, Sendable {
    var matchSystem = true
    /// The one theme when Match System is off.
    var fixed = AppTheme.light.id
    var light = AppTheme.light.id
    var dark = AppTheme.black.id

    /// The theme ids for the light and dark system settings. With Match System off, both are the
    /// one theme, and the window is held in that theme's mode.
    var pair: ThemePair {
        matchSystem ? ThemePair(light: light, dark: dark) : ThemePair(light: fixed, dark: fixed)
    }

    var fixedTheme: AppTheme { AppTheme.named(fixed) ?? .light }
    var lightTheme: AppTheme { AppTheme.named(light).flatMap { $0.isDark ? nil : $0 } ?? .light }
    var darkTheme: AppTheme { AppTheme.named(dark).flatMap { $0.isDark ? $0 : nil } ?? .black }

    /// The light/dark mode the window is held in, or `.unspecified` to follow the system.
    var interfaceStyle: UIUserInterfaceStyle {
        matchSystem ? .unspecified : (fixedTheme.isDark ? .dark : .light)
    }

    /// A short description, as on the Settings row.
    var summary: String {
        matchSystem ? "System (\(lightTheme.name), \(darkTheme.name))" : fixedTheme.name
    }
}

/// The light and dark theme ids carried in the trait collection, so dynamic colors, UIKit views and
/// every SwiftUI presentation (sheets and full-screen covers included) resolve the theme.
struct ThemePair: Hashable, Sendable {
    var light: String
    var dark: String

    func theme(dark isDark: Bool) -> AppTheme {
        let id = isDark ? dark : light
        if let theme = AppTheme.named(id) { return theme }
        return isDark ? .black : .light
    }
}

struct ThemeTrait: UITraitDefinition {
    static let defaultValue = ThemePair(light: AppTheme.light.id, dark: AppTheme.black.id)
    static let affectsColorAppearance = true
    static let name = "ComicReaderTheme"
}

extension UITraitCollection {
    var themePair: ThemePair { self[ThemeTrait.self] }
    /// The theme these traits show: the light or dark theme of the pair, by the light/dark mode.
    var appTheme: AppTheme { themePair.theme(dark: userInterfaceStyle == .dark) }
}

extension UIMutableTraits {
    var themePair: ThemePair {
        get { self[ThemeTrait.self] }
        set { self[ThemeTrait.self] = newValue }
    }
}

/// Bridges the trait into SwiftUI, both ways, so `Color(uiColor:)` with a dynamic theme color
/// resolves to the right theme inside SwiftUI views too.
struct ThemePairKey: UITraitBridgedEnvironmentKey {
    static let defaultValue = ThemeTrait.defaultValue
    static func read(from traitCollection: UITraitCollection) -> ThemePair { traitCollection.themePair }
    static func write(to mutableTraits: inout UIMutableTraits, value: ThemePair) { mutableTraits.themePair = value }
}

extension EnvironmentValues {
    var themePair: ThemePair {
        get { self[ThemePairKey.self] }
        set { self[ThemePairKey.self] = newValue }
    }

    /// The theme on screen here.
    var appTheme: AppTheme { themePair.theme(dark: colorScheme == .dark) }
}

/// The theme setting, saved in UserDefaults, and putting it on the app's windows.
@MainActor @Observable
final class ThemeStore {
    static let shared = ThemeStore()

    private static let matchSystemKey = "theme.matchSystem"
    private static let fixedKey = "theme.fixed"
    private static let lightKey = "theme.light"
    private static let darkKey = "theme.dark"

    private(set) var choice: ThemeChoice

    private func update(_ next: ThemeChoice) {
        guard next != choice else { return }
        choice = next
        save()
        apply()
    }

    private init() {
        let defaults = UserDefaults.standard
        var choice = ThemeChoice()
        if defaults.object(forKey: Self.matchSystemKey) != nil {
            choice.matchSystem = defaults.bool(forKey: Self.matchSystemKey)
        }
        if let id = defaults.string(forKey: Self.fixedKey), AppTheme.named(id) != nil { choice.fixed = id }
        if let id = defaults.string(forKey: Self.lightKey), AppTheme.named(id)?.isDark == false { choice.light = id }
        if let id = defaults.string(forKey: Self.darkKey), AppTheme.named(id)?.isDark == true { choice.dark = id }
        // UI tests pick a theme with launch arguments: -theme dracula, or -theme system:paper:nord.
        let arguments = ProcessInfo.processInfo.arguments
        if let index = arguments.firstIndex(of: "-theme"), index + 1 < arguments.count {
            let parts = arguments[index + 1].split(separator: ":").map(String.init)
            if parts.count == 3, parts[0] == "system" {
                choice.matchSystem = true
                choice.light = parts[1]
                choice.dark = parts[2]
            } else if AppTheme.named(parts[0]) != nil {
                choice.matchSystem = false
                choice.fixed = parts[0]
            }
        }
        self.choice = choice
        // A theme from the launch arguments is kept, so a test can put the defaults back.
        if arguments.contains("-theme") { save() }
    }

    /// Picks a theme. With Match System on, it becomes the light or dark theme (by its kind);
    /// otherwise the one theme, and it is remembered as the light or dark pick for later.
    func pick(_ theme: AppTheme) {
        var next = choice
        if theme.isDark { next.dark = theme.id } else { next.light = theme.id }
        if !next.matchSystem { next.fixed = theme.id }
        update(next)
    }

    /// Turns Match System on or off. Turning it off keeps the theme on screen now.
    func setMatchSystem(_ on: Bool, currentlyDark: Bool) {
        var next = choice
        if !on, next.matchSystem {
            next.fixed = currentlyDark ? next.darkTheme.id : next.lightTheme.id
        }
        next.matchSystem = on
        update(next)
    }

    /// Whether a theme is the one picked (for its kind, with Match System on).
    func isPicked(_ theme: AppTheme) -> Bool {
        if choice.matchSystem { return theme.isDark ? choice.darkTheme == theme : choice.lightTheme == theme }
        return choice.fixedTheme == theme
    }

    private func save() {
        let defaults = UserDefaults.standard
        defaults.set(choice.matchSystem, forKey: Self.matchSystemKey)
        defaults.set(choice.fixed, forKey: Self.fixedKey)
        defaults.set(choice.light, forKey: Self.lightKey)
        defaults.set(choice.dark, forKey: Self.darkKey)
    }

    /// Puts the theme on every window: the trait the theme colors read, the light/dark mode and
    /// the tint UIKit uses (alerts, menus, text selection).
    func apply() {
        for scene in UIApplication.shared.connectedScenes {
            guard let scene = scene as? UIWindowScene else { continue }
            for window in scene.windows { apply(to: window) }
        }
    }

    /// What each window was last given, so applying again changes nothing (a trait change makes
    /// SwiftUI update the window's views, which must not set the traits again).
    @ObservationIgnored private var applied: [ObjectIdentifier: ThemeChoice] = [:]

    func apply(to window: UIWindow) {
        let key = ObjectIdentifier(window)
        guard applied[key] != choice else { return }
        applied[key] = choice
        window.traitOverrides.themePair = choice.pair
        window.overrideUserInterfaceStyle = choice.interfaceStyle
        window.tintColor = .themeAccent
    }

    /// Theme colors for UIKit that are set once: navigation bar titles follow the theme's text.
    static func configureAppearance() {
        let navigationBar = UINavigationBar.appearance()
        navigationBar.titleTextAttributes = [.foregroundColor: UIColor.themeText]
        navigationBar.largeTitleTextAttributes = [.foregroundColor: UIColor.themeText]
    }
}

extension UIColor {
    private static func themed(_ pick: @escaping @Sendable (AppTheme, UITraitCollection) -> UIColor) -> UIColor {
        UIColor { traits in pick(traits.appTheme, traits) }
    }

    /// Text and symbols: the label color in Light and Black.
    static let themeText = themed { theme, traits in
        theme.systemLook ? UIColor.label.resolvedColor(with: traits) : theme.text
    }
    static let themeSecondary = themed { theme, traits in
        theme.systemLook ? UIColor.secondaryLabel.resolvedColor(with: traits) : theme.secondary
    }
    static let themeAccent = themed { theme, _ in theme.accent }
    static let themeOnAccent = themed { theme, _ in theme.onAccent }
    static let themeBackground = themed { theme, traits in
        theme.systemLook ? UIColor.systemBackground.resolvedColor(with: traits) : theme.background
    }
    static let themeGrouped = themed { theme, traits in
        theme.systemLook ? UIColor.systemGroupedBackground.resolvedColor(with: traits) : theme.grouped
    }
    static let themeSurface = themed { theme, traits in
        theme.systemLook ? UIColor.secondarySystemGroupedBackground.resolvedColor(with: traits) : theme.surface
    }
    static let themeFill = themed { theme, traits in
        theme.systemLook ? UIColor.systemGray5.resolvedColor(with: traits) : theme.fill
    }
    static let themeSwitchOff = themed { theme, traits in
        theme.systemLook ? UIColor.systemFill.resolvedColor(with: traits) : theme.fill
    }
    static let themeReadTabFill = themed { theme, _ in
        // Black's grey tab stands out from the black background without glare (#73).
        theme.id == AppTheme.black.id ? UIColor(hex: 0x3A3A3C) : theme.readTabFill
    }
    static let themeReadTabCheck = themed { theme, _ in
        theme.id == AppTheme.black.id ? UIColor(white: 0xA8 / 255, alpha: 1) : theme.readTabCheck
    }
}

extension Color {
    /// The theme's text color, in place of `Color.ink`.
    static let ink = Color(uiColor: .themeText)
    static let inkSecondary = Color(uiColor: .themeSecondary)
    /// The theme's accent: switches that are on, selected choices, prominent buttons, progress.
    static let themeAccent = Color(uiColor: .themeAccent)
    /// Text and symbols on an accent fill.
    static let onAccent = Color(uiColor: .themeOnAccent)
    static let themeBackground = Color(uiColor: .themeBackground)
    static let themeGrouped = Color(uiColor: .themeGrouped)
    static let themeSurface = Color(uiColor: .themeSurface)
    static let themeFill = Color(uiColor: .themeFill)
    static let themeSwitchOff = Color(uiColor: .themeSwitchOff)
    /// The Read tab's fill and checkmark (#73).
    static let readTabFill = Color(uiColor: .themeReadTabFill)
    static let readTabCheck = Color(uiColor: .themeReadTabCheck)
}

/// The app's look for a view tree: the theme's text color and accent, and black-and-white style
/// switches (#55). Presentations (sheets, popovers, full-screen covers) do not inherit these, so
/// each presentation's root applies it again.
struct AppStyle: ViewModifier {
    func body(content: Content) -> some View {
        content
            .toggleStyle(MonoToggleStyle())
            .tint(Color.themeAccent)
            .foregroundStyle(Color.ink)
    }
}

/// Grouped lists (Form, List) in the theme's colors. Light and Black keep the system look.
struct ThemedList: ViewModifier {
    @Environment(\.appTheme) private var theme

    // The same modifiers for every theme, only their values change: an `if` here would make
    // switching between Light/Black and another theme a different view, which rebuilt the
    // Form and popped Settings › Theme off its navigation stack.
    func body(content: Content) -> some View {
        content
            .scrollContentBackground(theme.systemLook ? .automatic : .hidden)
            .background(theme.systemLook ? Color.clear : Color.themeGrouped)
    }
}

/// A plain screen (the library grids) on the theme's background. Light and Black keep the system look.
struct ThemedScreen: ViewModifier {
    @Environment(\.appTheme) private var theme

    func body(content: Content) -> some View {
        content.background(theme.systemLook ? Color.clear : Color.themeBackground)
    }
}

extension View {
    /// See `AppStyle`.
    func appStyle() -> some View { modifier(AppStyle()) }
    /// See `ThemedList`.
    func themedList() -> some View { modifier(ThemedList()) }
    /// See `ThemedScreen`.
    func themedScreen() -> some View { modifier(ThemedScreen()) }
}

/// A Form whose rows take the theme's surface color (Light and Black keep the system look).
/// A drop-in for `Form { … }`.
struct ThemedForm<Content: View>: View {
    @Environment(\.appTheme) private var theme
    @ViewBuilder var content: Content

    var body: some View {
        Form {
            Group { content }
                .listRowBackground(theme.systemLook ? nil : Color.themeSurface)
        }
        .themedList()
    }
}

/// A List whose rows take the theme's surface color (Light and Black keep the system look).
/// A drop-in for `List { … }`.
struct ThemedListView<Content: View>: View {
    @Environment(\.appTheme) private var theme
    @ViewBuilder var content: Content

    var body: some View {
        List {
            Group { content }
                .listRowBackground(theme.systemLook ? nil : Color.themeSurface)
        }
        .themedList()
    }
}
