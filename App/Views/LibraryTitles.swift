import SwiftUI

/// The kinds of library grid that remember Show Titles separately (issue #57), so each can
/// have its own default.
enum TitleGrid {
    case books, series, folders

    var key: String {
        switch self {
        case .books: return "library.showTitles.books"
        case .series: return "library.showTitles.series"
        case .folders: return "library.showTitles.folders"
        }
    }
}

/// The size of the icons and percentage above the covers. It follows the cover size, in about
/// the proportion other comic apps use (about a ninth of the cover's width), so the row looks the
/// same zoomed in or out and always fits: three icon slots and "100%" take about 6.5 times it.
///
/// An iPhone's covers go smaller than an iPad's, too narrow for the row at its smallest regular
/// size (about 91 pt wide). Those get slightly smaller icons, set closer together.
@MainActor
enum LibraryIconSize {
    private static let smallest: CGFloat = 10
    private static let smallestCompact: CGFloat = 9
    private static let compactBelow: Double = 92

    static func forCover(width: Double) -> CGFloat {
        let size = CGFloat(width * 0.105)
        if DeviceKind.isPhone, width < compactBelow { return max(size, smallestCompact) }
        return min(max(size, smallest), 22)
    }

    /// Whether a row of this size is set tighter to fit a narrow iPhone cover.
    static func isCompact(_ iconSize: CGFloat) -> Bool { iconSize < smallest }
}

extension EnvironmentValues {
    @Entry var libraryIconSize: CGFloat = 13

    /// Whether library cells show the title under the cover. Set by each grid from its own setting.
    @Entry var showTitles = true
}

/// A thin line between two parts of a page, fading out towards its ends.
struct SoftDivider: View {
    @Environment(\.displayScale) private var displayScale

    var body: some View {
        LinearGradient(
            stops: [
                .init(color: .primary.opacity(0), location: 0),
                .init(color: .primary.opacity(0.22), location: 0.2),
                .init(color: .primary.opacity(0.22), location: 0.8),
                .init(color: .primary.opacity(0), location: 1),
            ],
            startPoint: .leading, endPoint: .trailing
        )
        .frame(height: max(1 / displayScale, 0.5))
        .accessibilityHidden(true)
    }
}

/// The back cards of a series stack (issue #59): drawn behind a cover, the same shape, each
/// one narrower and peeking a fixed amount above the top, so the stack shows at every cover
/// size and every stack in a row keeps the same bottom edge.
struct StackCards: View {
    @Environment(\.coverStyle) private var style
    /// How many cards to draw behind the cover (0, 1 or 2).
    let count: Int

    /// The space above the cover that the cards peek into. Every stack cell reserves it,
    /// with or without cards, so all covers in a row line up.
    static let peek: CGFloat = 12

    var body: some View {
        ZStack {
            if count >= 2 { card(level: 2, fill: Color(.systemGray4)) }
            if count >= 1 { card(level: 1, fill: Color(.systemGray3)) }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func card(level: Int, fill: Color) -> some View {
        let step = Self.peek / 2
        return RoundedRectangle(cornerRadius: style.cornerRadius, style: .continuous)
            .fill(fill)
            .padding(.horizontal, step * 1.5 * CGFloat(level))
            .offset(y: -step * CGFloat(level))
    }
}
