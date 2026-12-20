import SwiftUI
import UIKit

/// A color theme for the app's own surfaces: the library, the sidebar, settings and the reader's
/// controls. Light and Black use the system's own colors, so they look exactly as the app always
/// has; the rest paint their own backgrounds, text and accent. The same themes, with the same ids
/// and colors, are in the Windows app (`windows/src/KomaReader.App/Themes.cs`).
///
/// The accent goes where the app used to put a black or white fill: switches that are on, the
/// selected choice in a choice bar, prominent buttons, progress rings and bars, the selected
/// sidebar row and the reading-stats charts. In Light, Black and Charcoal it is the text color,
/// so those stay black and white.
struct AppTheme: Identifiable, Hashable, @unchecked Sendable {
    let id: String
    let name: String
    let isDark: Bool
    /// Uses the system colors (Light and Black): nothing is painted over the defaults.
    let systemLook: Bool
    /// The library, the reader's panels and plain screens.
    let background: UIColor
    /// Behind grouped settings lists.
    let grouped: UIColor
    /// Rows of grouped lists, cards, the sidebar.
    let surface: UIColor
    let text: UIColor
    let secondary: UIColor
    let accent: UIColor
    /// Text and symbols on an accent fill.
    let onAccent: UIColor

    static func == (a: AppTheme, b: AppTheme) -> Bool { a.id == b.id }
    func hash(into hasher: inout Hasher) { hasher.combine(id) }

    var colorScheme: ColorScheme { isDark ? .dark : .light }

    /// Cover placeholders, empty chart cells, the off track of a switch.
    var fill: UIColor { text.withAlphaComponent(isDark ? 0.16 : 0.09) }
    var divider: UIColor { text.withAlphaComponent(isDark ? 0.16 : 0.12) }

    /// The Read tab on a cover: ink in light themes, a soft grey in dark ones (#73).
    var readTabFill: UIColor { isDark ? Self.mix(background, text, 0.2) : text }
    var readTabCheck: UIColor { isDark ? Self.mix(background, text, 0.66) : background }

    static func mix(_ a: UIColor, _ b: UIColor, _ t: CGFloat) -> UIColor {
        var (r1, g1, b1, a1): (CGFloat, CGFloat, CGFloat, CGFloat) = (0, 0, 0, 0)
        var (r2, g2, b2, a2): (CGFloat, CGFloat, CGFloat, CGFloat) = (0, 0, 0, 0)
        a.getRed(&r1, green: &g1, blue: &b1, alpha: &a1)
        b.getRed(&r2, green: &g2, blue: &b2, alpha: &a2)
        return UIColor(red: r1 + (r2 - r1) * t, green: g1 + (g2 - g1) * t, blue: b1 + (b2 - b1) * t, alpha: 1)
    }
}

extension AppTheme {
    static let light = AppTheme(
        id: "light", name: "Light", isDark: false, systemLook: true,
        background: .white, grouped: UIColor(hex: 0xF2F2F7), surface: .white,
        text: .black, secondary: UIColor(hex: 0x86868B), accent: .black, onAccent: .white)

    static let black = AppTheme(
        id: "dark", name: "Black", isDark: true, systemLook: true,
        background: .black, grouped: .black, surface: UIColor(hex: 0x1C1C1E),
        text: .white, secondary: UIColor(hex: 0x98989F), accent: .white, onAccent: .black)

    static let lightThemes: [AppTheme] = [
        light,
        // A warm paper page, easy on the eyes for long reading.
        AppTheme(id: "paper", name: "Paper", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xF6F0E3), grouped: UIColor(hex: 0xECE4D2), surface: UIColor(hex: 0xFBF7EE),
                 text: UIColor(hex: 0x3B3127), secondary: UIColor(hex: 0x86786A),
                 accent: UIColor(hex: 0xA65A35), onAccent: UIColor(hex: 0xFFF8EE)),
        // Cherry blossom: a soft blush white with a pale sakura accent.
        AppTheme(id: "sakura-light", name: "Sakura Light", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xFCF8F8), grouped: UIColor(hex: 0xF6EDEE), surface: UIColor(hex: 0xFFFDFD),
                 text: UIColor(hex: 0x2A2224), secondary: UIColor(hex: 0x8E7F82),
                 accent: UIColor(hex: 0xE88A90), onAccent: UIColor(hex: 0xFFFFFF)),
        AppTheme(id: "solarized-light", name: "Solarized Light", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xFDF6E3), grouped: UIColor(hex: 0xEEE8D5), surface: UIColor(hex: 0xFFFBF0),
                 text: UIColor(hex: 0x073642), secondary: UIColor(hex: 0x657B83),
                 accent: UIColor(hex: 0x268BD2), onAccent: UIColor(hex: 0xFDF6E3)),
        AppTheme(id: "latte", name: "Catppuccin Latte", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xEFF1F5), grouped: UIColor(hex: 0xE6E9EF), surface: UIColor(hex: 0xF7F8FA),
                 text: UIColor(hex: 0x4C4F69), secondary: UIColor(hex: 0x7C7F93),
                 accent: UIColor(hex: 0x8839EF), onAccent: UIColor(hex: 0xEFF1F5)),
        AppTheme(id: "rose-pine-dawn", name: "Rosé Pine Dawn", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xFAF4ED), grouped: UIColor(hex: 0xF2E9E1), surface: UIColor(hex: 0xFFFAF3),
                 text: UIColor(hex: 0x575279), secondary: UIColor(hex: 0x797593),
                 accent: UIColor(hex: 0xB4637A), onAccent: UIColor(hex: 0xFFFAF3)),
        AppTheme(id: "nord-light", name: "Nord Light", isDark: false, systemLook: false,
                 background: UIColor(hex: 0xECEFF4), grouped: UIColor(hex: 0xE2E6EE), surface: UIColor(hex: 0xF5F7FA),
                 text: UIColor(hex: 0x2E3440), secondary: UIColor(hex: 0x5E6779),
                 accent: UIColor(hex: 0x5E81AC), onAccent: UIColor(hex: 0xF5F7FA)),
    ]

    static let darkThemes: [AppTheme] = [
        black,
        // Notion-like warm charcoal, as on Windows.
        AppTheme(id: "charcoal", name: "Charcoal", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x191919), grouped: UIColor(hex: 0x191919), surface: UIColor(hex: 0x252525),
                 text: UIColor(hex: 0xE8E8E6), secondary: UIColor(hex: 0x9B9A97),
                 accent: UIColor(hex: 0xE8E8E6), onAccent: UIColor(hex: 0x191919)),
        // Sakura at night: a deep plum charcoal with pale blossom pink.
        AppTheme(id: "sakura-dark", name: "Sakura Dark", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x1E191B), grouped: UIColor(hex: 0x181416), surface: UIColor(hex: 0x2B2427),
                 text: UIColor(hex: 0xF3E6E9), secondary: UIColor(hex: 0xB09FA4),
                 accent: UIColor(hex: 0xF2A7B4), onAccent: UIColor(hex: 0x1E191B)),
        AppTheme(id: "dracula", name: "Dracula", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x282A36), grouped: UIColor(hex: 0x21222C), surface: UIColor(hex: 0x343746),
                 text: UIColor(hex: 0xF8F8F2), secondary: UIColor(hex: 0xA4A9C6),
                 accent: UIColor(hex: 0xBD93F9), onAccent: UIColor(hex: 0x282A36)),
        AppTheme(id: "nord", name: "Nord", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x2E3440), grouped: UIColor(hex: 0x292E39), surface: UIColor(hex: 0x3B4252),
                 text: UIColor(hex: 0xECEFF4), secondary: UIColor(hex: 0xA3ACBD),
                 accent: UIColor(hex: 0x88C0D0), onAccent: UIColor(hex: 0x2E3440)),
        AppTheme(id: "solarized-dark", name: "Solarized Dark", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x002B36), grouped: UIColor(hex: 0x00232C), surface: UIColor(hex: 0x073642),
                 text: UIColor(hex: 0xEEE8D5), secondary: UIColor(hex: 0x93A1A1),
                 accent: UIColor(hex: 0x2AA198), onAccent: UIColor(hex: 0x002B36)),
        AppTheme(id: "mocha", name: "Catppuccin Mocha", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x1E1E2E), grouped: UIColor(hex: 0x181825), surface: UIColor(hex: 0x313244),
                 text: UIColor(hex: 0xCDD6F4), secondary: UIColor(hex: 0xA6ADC8),
                 accent: UIColor(hex: 0xF5C2E7), onAccent: UIColor(hex: 0x1E1E2E)),
        AppTheme(id: "gruvbox", name: "Gruvbox", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x282828), grouped: UIColor(hex: 0x1D2021), surface: UIColor(hex: 0x3C3836),
                 text: UIColor(hex: 0xEBDBB2), secondary: UIColor(hex: 0xA89984),
                 accent: UIColor(hex: 0xFABD2F), onAccent: UIColor(hex: 0x282828)),
        AppTheme(id: "rose-pine", name: "Rosé Pine", isDark: true, systemLook: false,
                 background: UIColor(hex: 0x191724), grouped: UIColor(hex: 0x14121E), surface: UIColor(hex: 0x26233A),
                 text: UIColor(hex: 0xE0DEF4), secondary: UIColor(hex: 0x908CAA),
                 accent: UIColor(hex: 0xEBBCBA), onAccent: UIColor(hex: 0x191724)),
    ]

    static let all = lightThemes + darkThemes

    static func named(_ id: String) -> AppTheme? { all.first { $0.id == id } }
}

extension UIColor {
    convenience init(hex: UInt32) {
        self.init(red: CGFloat((hex >> 16) & 0xFF) / 255,
                  green: CGFloat((hex >> 8) & 0xFF) / 255,
                  blue: CGFloat(hex & 0xFF) / 255,
                  alpha: 1)
    }
}
