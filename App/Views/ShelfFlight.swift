import ComicCore
import SwiftUI
import UIKit

/// Opening a book from its cover, and putting it back (#127).
///
/// The library must not move at all while a book opens or closes. The reader and the library
/// disturb each other when either changes while both show: the reader hides the status bar,
/// which moves the library's layout, and closing a book moves it to the front of Continue
/// Reading. So the two never show together. Everything that moves is drawn on a stage, a plain
/// view above both:
///
/// - Opening: the cover lifts off its tile and flies to where the reader shows it, while the
///   reader's cover background fades in over the library. Only once that hides the library
///   does the reader appear, beneath the stage, and then the stage goes.
/// - Closing: a still picture of the reader covers the screen and the reader goes at once,
///   beneath it. The library takes in the new progress and lays itself out unseen. When it has
///   come to rest, the picture shrinks onto the book's tile, wherever that is now.
@MainActor
final class ShelfFlight {
    static let shared = ShelfFlight()

    /// Settings › Reading › Open from the Shelf.
    static let settingKey = "reader.openFromShelf"
    static var isEnabled: Bool { UserDefaults.standard.object(forKey: settingKey) as? Bool ?? true }

    /// A book's tile in one of the library's grids.
    struct Tile {
        weak var registry: LiftMenuRegistry?
        let id: String
    }

    /// How the reader looks as it closes.
    enum Departure {
        /// On a page.
        case page
        /// On the book's cover, moved up by `lift` (negative) if it was swiped.
        case cover(CoverIntro, lift: CGFloat)
        /// The page was swiped up: it goes on from where the finger left it.
        case swipedPage(SwipedPage)
    }

    /// A page let go of at the end of a swipe up.
    struct SwipedPage {
        let picture: UIView
        /// Where it is in the window.
        let rect: CGRect
        /// The reader's background behind it.
        let background: UIColor
    }

    /// Where the open book came from. Nil when it was opened another way (Resume, or reopened
    /// at launch): the reader then opens and closes as any full-screen view does.
    private struct TakeOff {
        let tile: Tile
        weak var window: UIWindow?
        let windowSize: CGSize
        let rect: CGRect
        /// The library was at the top, where rows that come or go above the grid should show.
        let atTop: Bool
    }

    private var takeOff: TakeOff?
    private var stage: FlightStage?
    /// Not just a flag: when the next book takes over, its reader appears before the old one
    /// has gone.
    private var readersShown: Set<ObjectIdentifier> = []

    /// A cover is in the air. The library then makes its changes without animating them.
    var isFlying: Bool { stage != nil }

    func readerAppeared(_ state: ReaderState) { readersShown.insert(ObjectIdentifier(state)) }
    func readerDisappeared(_ state: ReaderState) { readersShown.remove(ObjectIdentifier(state)) }

    /// Whether the open book can go back to a tile, so the reader need not fade out itself.
    var canGoHome: Bool {
        takeOff?.window != nil && takeOff?.tile.registry != nil && Self.isEnabled && !UIAccessibility.isReduceMotionEnabled && stage == nil
    }

    /// The next book opened goes in the usual way, and closes that way.
    func forgetTile() { takeOff = nil }

    // MARK: Opening

    private static let flight: TimeInterval = 0.42

    /// Lifts the cover off its tile and flies it to where the reader will show it. Returns once
    /// it hides the library; `land` then presents the reader. False when there is nothing to
    /// fly: open the usual way.
    func lift(from tile: Tile, intro: CoverIntro?) async -> Bool {
        takeOff = nil
        guard Self.isEnabled, !UIAccessibility.isReduceMotionEnabled, stage == nil, let intro,
              let registry = tile.registry, let window = registry.host?.window,
              let rect = Self.rect(of: tile.id, in: registry, window: window), window.bounds.intersects(rect) else { return false }
        takeOff = TakeOff(tile: tile, window: window, windowSize: window.bounds.size, rect: rect, atTop: Self.isAtTop(registry.scrollView))

        let screen = window.bounds
        let stage = FlightStage(frame: screen)
        let backdrop = CoverIntro.isEnabled ? Self.introBackground(intro.color, size: screen.size) : UIView(frame: screen)
        if !CoverIntro.isEnabled { backdrop.backgroundColor = .black }
        backdrop.alpha = 0
        stage.addSubview(backdrop)

        let card = CoverCard(image: intro.image)
        // The tile's cover as it looks on the shelf, badge and all, fading to the plain cover.
        if let picture = window.resizableSnapshotView(from: rect, afterScreenUpdates: false, withCapInsets: .zero) {
            card.setOverlay(picture)
        }
        card.place(in: rect, cornerRadius: registry.entries[tile.id]?.cornerRadius ?? 0)
        stage.addSubview(card)
        window.addSubview(stage)
        self.stage = stage
        registry.flying = tile.id
        // Away with the search field's keyboard, as when any full-screen view opens.
        window.endEditing(true)

        let target = CoverIntro.isEnabled
            ? CoverIntroView.coverRect(for: intro.image.size, in: screen.size)
            : Self.fitted(intro.image.size, in: screen.size)
        UIView.animate(withDuration: 0.3, delay: 0, options: .curveEaseOut) { backdrop.alpha = 1 }
        UIView.animate(withDuration: 0.2) { card.overlay?.alpha = 0 }
        await fly(card, to: target, cornerRadius: CoverIntro.isEnabled ? 8 : 0, shadow: 0.45)
        return true
    }

    /// Puts the reader up beneath the stage, and takes the stage away once it shows.
    func land(present: () -> Void) async {
        Self.withoutSliding(present)
        defer { UIView.setAnimationsEnabled(true) }
        for _ in 0..<120 where readersShown.isEmpty { await Self.pause(0.016) }
        NSLog("SHELF reader up")
        UIView.setAnimationsEnabled(true)
        // Drawn, and with its first page if it doesn't start on the cover.
        await Self.pause(CoverIntro.isEnabled ? 0.08 : 0.25)
        await clearStage(fade: 0.15)
    }

    // MARK: Closing

    /// Closes the reader back onto the book's tile. `dismiss` takes the reader away without
    /// animation. False when the book wasn't opened from a tile: close the usual way.
    func close(bookId: String, cover: UIImage?, from departure: Departure, dismiss: @escaping () -> Void) -> Bool {
        guard canGoHome, let takeOff, let cover, let window = takeOff.window,
              let picture = window.snapshotView(afterScreenUpdates: false) else { return false }
        Task { await goHome(takeOff, window: window, bookId: bookId, cover: cover, picture: picture, from: departure, dismiss: dismiss) }
        return true
    }

    /// Changes what is presented without the slide up or down. A transaction alone did not stop
    /// it: the reader was still sliding in as the stage went, with the library showing above
    /// it, and closing waited for it to slide away. UIKit's animations are off until the reader
    /// has come or gone; the caller turns them on again.
    private static func withoutSliding(_ change: () -> Void) {
        UIView.setAnimationsEnabled(false)
        var transaction = Transaction()
        transaction.disablesAnimations = true
        withTransaction(transaction, change)
    }

    private func goHome(_ takeOff: TakeOff, window: UIWindow, bookId: String, cover: UIImage, picture: UIView,
                        from departure: Departure, dismiss: () -> Void) async {
        let start = Date()
        let screen = window.bounds
        picture.frame = screen

        let stage = FlightStage(frame: screen)
        let card = CoverCard(image: cover)
        var backdrop: UIView?
        switch departure {
        case .page:
            stage.addSubview(picture)
        case .cover(let intro, let lift):
            let background = Self.introBackground(intro.color, size: screen.size)
            stage.addSubview(background)
            let rect = CoverIntroView.coverRect(for: cover.size, in: screen.size)
            card.place(in: CoverIntroView.lifted(rect, by: lift, in: screen.size), cornerRadius: 8)
            card.layer.shadowOpacity = 0.45
            stage.addSubview(card)
            stage.addSubview(picture)
            backdrop = background
        case .swipedPage(let page):
            let background = UIView(frame: screen)
            background.backgroundColor = page.background
            stage.addSubview(background)
            card.setOverlay(page.picture)
            card.place(in: page.rect, cornerRadius: 0)
            stage.addSubview(card)
            backdrop = background
        }
        window.addSubview(stage)
        self.stage = stage

        // On the cover, the controls fade away in the picture while the library settles; the
        // cover beneath it is in the same place.
        if case .cover = departure { UIView.animate(withDuration: 0.12) { picture.alpha = 0 } }
        Self.withoutSliding(dismiss)
        await settle(takeOff, window: window)
        UIView.setAnimationsEnabled(true)
        NSLog("SHELF ready after %d ms", Int(Date().timeIntervalSince(start) * 1000))
        ActivityLog.note("reader closed to the shelf: library ready after \(Int(Date().timeIntervalSince(start) * 1000)) ms")

        guard let (registry, id) = landingTile(for: bookId, takeOff: takeOff, window: window) else {
            // Its tile isn't on screen any more: fade to the library.
            await clearStage(fade: 0.25)
            return
        }
        // The tile's cover goes from the shelf, still unseen, until the flying one lands.
        registry.flying = id
        await Self.pause(0.03)
        guard let home = Self.rect(of: id, in: registry, window: window) else {
            await clearStage(fade: 0.25)
            return
        }

        switch departure {
        case .page:
            card.setOverlay(picture)
            card.place(in: screen, cornerRadius: 0)
            stage.addSubview(card)
            UIView.animate(withDuration: 0.26, delay: 0.04, options: .curveEaseInOut) { picture.alpha = 0 }
        case .cover:
            break
        case .swipedPage(let page):
            UIView.animate(withDuration: 0.26, delay: 0.04, options: .curveEaseInOut) { page.picture.alpha = 0 }
        }
        UIView.animate(withDuration: 0.3, delay: 0, options: .curveEaseOut) { backdrop?.alpha = 0 }
        await fly(card, to: home, cornerRadius: registry.entries[id]?.cornerRadius ?? 0, shadow: 0.3)
        await clearStage(fade: 0.15)
    }

    /// Waits, unseen, until the library has finished with the closed book: the reader gone, the
    /// status bar back, the book in its new place. A grid that was scrolled down is put back so
    /// the tile is where it was, if rows above it came or went.
    private func settle(_ takeOff: TakeOff, window: UIWindow) async {
        struct Look: Equatable {
            var rect: CGRect?
            var top: CGFloat
            var offset: CGPoint?
        }
        let start = Date()
        var last: Look?
        var same = 0
        var corrections = 0
        while Date().timeIntervalSince(start) < 2.5 {
            await Self.pause(0.016)
            let registry = takeOff.tile.registry
            let rect = registry.flatMap { Self.rect(of: takeOff.tile.id, in: $0, window: window) }
            let look = Look(rect: rect, top: window.safeAreaInsets.top, offset: registry?.scrollView?.contentOffset)
            same = look == last ? same + 1 : 0
            NSLog("SHELF look readers %d same %d", readersShown.count, same)
            last = look
            guard readersShown.isEmpty, same >= 3 else { continue }
            if corrections < 2, !takeOff.atTop, window.bounds.size == takeOff.windowSize, let rect, let scroll = registry?.scrollView {
                let moved = rect.minY - takeOff.rect.minY
                let lowest = -scroll.adjustedContentInset.top
                let highest = max(lowest, scroll.contentSize.height + scroll.adjustedContentInset.bottom - scroll.bounds.height)
                let y = min(max(scroll.contentOffset.y + moved, lowest), highest)
                if abs(moved) > 0.5, abs(y - scroll.contentOffset.y) > 0.5 {
                    corrections += 1
                    same = 0
                    scroll.setContentOffset(CGPoint(x: scroll.contentOffset.x, y: y), animated: false)
                    continue
                }
            }
            return
        }
    }

    /// The tile it was opened from, or another of the same book: after Read Now on a last page
    /// the open book is another one, and a finished book leaves Continue Reading.
    private func landingTile(for bookId: String, takeOff: TakeOff, window: UIWindow) -> (LiftMenuRegistry, String)? {
        guard let registry = takeOff.tile.registry else { return nil }
        let tiles = registry.entries.keys.filter { $0.hasSuffix(":\(bookId)") }
            .sorted { ($0 == takeOff.tile.id ? 0 : 1, $0) < ($1 == takeOff.tile.id ? 0 : 1, $1) }
        let area = window.bounds.inset(by: window.safeAreaInsets)
        let shown = tiles.first { id in
            guard let rect = Self.rect(of: id, in: registry, window: window) else { return false }
            let part = rect.intersection(area)
            return !part.isNull && part.width * part.height >= rect.width * rect.height * 0.6
        }
        return shown.map { (registry, $0) }
    }

    // MARK: Pieces

    private func fly(_ card: CoverCard, to rect: CGRect, cornerRadius: CGFloat, shadow: Float) async {
        let animator = UIViewPropertyAnimator(duration: Self.flight, dampingRatio: 1) {
            card.place(in: rect, cornerRadius: cornerRadius)
            card.layer.shadowOpacity = shadow
        }
        animator.startAnimation()
        // By the clock, not the animator's completion, which may not come if the window goes.
        await Self.pause(Self.flight + 0.02)
    }

    /// Shows the tile again beneath the card on it, then fades the stage away.
    private func clearStage(fade: TimeInterval) async {
        takeOff?.tile.registry?.flying = nil
        await Self.pause(0.05)
        guard let stage else { return }
        UIView.animate(withDuration: fade) { stage.alpha = 0 }
        await Self.pause(fade + 0.02)
        stage.removeFromSuperview()
        self.stage = nil
    }

    /// Where a tile's cover is, in the window; nil if the tile is not on screen.
    private static func rect(of id: String, in registry: LiftMenuRegistry, window: UIWindow) -> CGRect? {
        guard let host = registry.host, host.window === window, let entry = registry.entries[id], entry.onScreen,
              !entry.cover.isNull, !entry.cover.isEmpty else { return nil }
        return host.convert(entry.cover, to: nil)
    }

    private static func isAtTop(_ scroll: UIScrollView?) -> Bool {
        guard let scroll else { return true }
        return scroll.contentOffset.y <= -scroll.adjustedContentInset.top + 1
    }

    /// The reader's own background behind the cover, so the one takes over from the other unseen.
    private static func introBackground(_ color: UIColor, size: CGSize) -> UIView {
        let host = UIHostingController(rootView: CoverIntroBackground(color: color).ignoresSafeArea())
        host.safeAreaRegions = []
        let view = host.view!
        view.backgroundColor = .clear
        view.frame = CGRect(origin: .zero, size: size)
        return view
    }

    private static func fitted(_ shape: CGSize, in screen: CGSize) -> CGRect {
        guard shape.width > 0, shape.height > 0 else { return CGRect(origin: .zero, size: screen) }
        let scale = min(screen.width / shape.width, screen.height / shape.height)
        let size = CGSize(width: shape.width * scale, height: shape.height * scale)
        return CGRect(x: (screen.width - size.width) / 2, y: (screen.height - size.height) / 2, width: size.width, height: size.height)
    }

    private static func pause(_ seconds: TimeInterval) async {
        try? await Task.sleep(for: .seconds(seconds))
    }
}

/// Covers the window, above the library and the reader, and keeps touches from both.
private final class FlightStage: UIView {
    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        autoresizingMask = [.flexibleWidth, .flexibleHeight]
        // Above the reader too, which joins the window after it.
        layer.zPosition = 1000
        accessibilityElementsHidden = true
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError() }
}

/// The flying cover: the image filling a rounded card with a shadow, cropped as on the shelf,
/// with a picture over it that fades (the tile as it was, or the page being closed).
private final class CoverCard: UIView {
    private let clip = UIView()
    private let imageView: UIImageView
    private(set) var overlay: UIView?

    init(image: UIImage) {
        imageView = UIImageView(image: image)
        super.init(frame: .zero)
        imageView.contentMode = .scaleAspectFill
        imageView.accessibilityIgnoresInvertColors = true
        clip.clipsToBounds = true
        clip.layer.cornerCurve = .continuous
        clip.addSubview(imageView)
        addSubview(clip)
        layer.shadowColor = UIColor.black.cgColor
        layer.shadowOpacity = 0
        layer.shadowRadius = 18
        layer.shadowOffset = CGSize(width: 0, height: 10)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError() }

    func setOverlay(_ view: UIView) {
        overlay = view
        clip.addSubview(view)
    }

    /// Moves the card and all in it; inside an animation, they move together.
    func place(in rect: CGRect, cornerRadius: CGFloat) {
        frame = rect
        clip.frame = bounds
        clip.layer.cornerRadius = cornerRadius
        imageView.frame = clip.bounds
        if let overlay, overlay.bounds.width > 0, overlay.bounds.height > 0 {
            // Filled and cropped like the image: scaled, never squeezed.
            let scale = max(rect.width / overlay.bounds.width, rect.height / overlay.bounds.height)
            overlay.center = CGPoint(x: rect.width / 2, y: rect.height / 2)
            overlay.transform = CGAffineTransform(scaleX: scale, y: scale)
        }
    }
}
