import ComicCore
import SwiftUI
import UIKit

// Drag to select in the library's Select mode, as in Photos.
//
// - A sideways drag that starts on a book picks every book from that one to the one under the
//   finger, in grid order. Up or down drags still scroll, so starting sideways is what tells
//   the two apart, as in Photos.
// - A drag that starts on a picked book unpicks instead.
// - Moving back shrinks the run, and books that leave it go back to how they were.
// - Holding the finger near the top or bottom of the grid scrolls it, faster nearer the edge,
//   and the run follows.
//
// Like the long-press menu (LiftMenu.swift), the grid's tiles report their frames in the grid's
// coordinates, and an empty view behind the grid puts one pan recognizer on the scroll view.

/// Where the grid's selectable tiles are.
@MainActor
final class DragSelectStore {
    /// Names the grid's coordinate space, so tiles report frames in the host view's coordinates.
    let space = "drag-select-\(UUID().uuidString)"
    fileprivate var frames: [String: CGRect] = [:]
    /// How many live copies of each tile are on screen (see `LiftMenuRegistry.Entry`).
    fileprivate var appearances: [String: Int] = [:]

    fileprivate func setOnScreen(_ id: String, _ onScreen: Bool) {
        appearances[id, default: 0] = max(0, appearances[id, default: 0] + (onScreen ? 1 : -1))
    }

    /// The tile under a point in the grid's coordinates.
    fileprivate func id(at point: CGPoint) -> String? {
        frames.first { appearances[$0.key, default: 0] > 0 && $0.value.contains(point) }?.key
    }

    /// The tile nearest a point: the finger between two tiles, or past the last one in a row
    /// or in the grid, still counts.
    fileprivate func nearest(to point: CGPoint) -> String? {
        var best: (id: String, distance: CGFloat)?
        for (id, frame) in frames where appearances[id, default: 0] > 0 {
            let dx = max(frame.minX - point.x, 0, point.x - frame.maxX)
            let dy = max(frame.minY - point.y, 0, point.y - frame.maxY)
            // Rows count first: a finger level with a row stays in it.
            let distance = dy * 4 + dx
            if best == nil || distance < best!.distance { best = (id, distance) }
        }
        return best?.id
    }
}

/// What the drag works on: the books in grid order and the selection.
struct DragSelectTarget {
    /// False outside Select mode: the recognizer is off, and scrolling is untouched.
    var isOn: Bool
    /// The ids in grid order, asked once as a drag starts.
    var order: @MainActor () -> [String]
    var selection: @MainActor () -> Set<String>
    var setSelection: @MainActor (Set<String>) -> Void
}

/// The run of a drag: from the book it started on to the one under the finger.
struct DragSelectRun {
    let ids: [String]
    /// Where each id is in `ids`.
    let positions: [String: Int]
    let base: Set<String>
    let anchor: Int
    /// Whether the run picks books (started on an unpicked one) or unpicks them.
    let picks: Bool

    init?(ids: [String], base: Set<String>, start: String) {
        guard let anchor = ids.firstIndex(of: start) else { return nil }
        self.ids = ids
        positions = Dictionary(ids.enumerated().map { ($0.element, $0.offset) }, uniquingKeysWith: { first, _ in first })
        self.base = base
        self.anchor = anchor
        picks = !base.contains(start)
    }

    /// The selection with the run reaching to `index`. Books outside the run keep the state
    /// they had when the drag began.
    func selection(to index: Int) -> Set<String> {
        var result = base
        for id in ids[min(anchor, index)...max(anchor, index)] {
            if picks { result.insert(id) } else { result.remove(id) }
        }
        return result
    }
}

extension View {
    /// Makes this view (the content of a scroll view) the host of drag to select.
    func dragSelectHost(_ target: DragSelectTarget) -> some View {
        modifier(DragSelectHostModifier(target: target))
    }

    /// A tile that a drag can pick, by id.
    func dragSelectItem(_ id: String) -> some View {
        modifier(DragSelectItemModifier(id: id))
    }
}

extension EnvironmentValues {
    @Entry var dragSelect: DragSelectStore?
}

private struct DragSelectHostModifier: ViewModifier {
    @State private var store = DragSelectStore()
    let target: DragSelectTarget

    func body(content: Content) -> some View {
        content
            .environment(\.dragSelect, store)
            .coordinateSpace(.named(store.space))
            .background(DragSelectHostView(store: store, target: target))
    }
}

private struct DragSelectItemModifier: ViewModifier {
    @Environment(\.dragSelect) private var store
    let id: String

    func body(content: Content) -> some View {
        if let store {
            content
                .onGeometryChange(for: CGRect.self) { [space = store.space] in $0.frame(in: .named(space)) } action: { frame in
                    store.frames[id] = frame
                }
                .onAppear { store.setOnScreen(id, true) }
                .onDisappear { store.setOnScreen(id, false) }
        } else {
            content
        }
    }
}

/// An empty view behind the grid that puts the drag recognizer on the scroll view around it.
private struct DragSelectHostView: UIViewRepresentable {
    let store: DragSelectStore
    let target: DragSelectTarget

    func makeUIView(context: Context) -> HostView {
        let view = HostView()
        view.store = store
        view.isUserInteractionEnabled = false
        view.backgroundColor = .clear
        view.target = target
        return view
    }

    func updateUIView(_ view: HostView, context: Context) {
        view.store = store
        view.target = target
    }

    static func dismantleUIView(_ view: HostView, coordinator: ()) {
        view.detach()
    }

    final class HostView: UIView {
        var store: DragSelectStore?
        var target: DragSelectTarget? {
            didSet {
                pan?.isEnabled = target?.isOn == true
                if target?.isOn != true { finish() }
            }
        }
        private var pan: UIPanGestureRecognizer?
        /// The pan's delegate. Its own object: UIView has a `gestureRecognizerShouldBegin` of
        /// its own, for recognizers on the view itself.
        private lazy var panDelegate = PanDelegate(host: self)
        private weak var scrollView: UIScrollView?
        private var run: DragSelectRun?
        /// The index the run reaches to now.
        private var reach: Int?
        private var link: CADisplayLink?
        /// -1...1 (a little more past the edge): how fast the grid scrolls, and which way.
        private var autoScroll: CGFloat = 0

        override func didMoveToWindow() {
            super.didMoveToWindow()
            if window == nil {
                detach()
            } else if pan == nil {
                var view = superview
                while let current = view, !(current is UIScrollView) { view = current.superview }
                guard let scrollView = view as? UIScrollView else { return }
                let pan = UIPanGestureRecognizer(target: self, action: #selector(handle(_:)))
                pan.maximumNumberOfTouches = 1
                pan.delegate = panDelegate
                pan.isEnabled = target?.isOn == true
                scrollView.addGestureRecognizer(pan)
                self.pan = pan
                self.scrollView = scrollView
            }
        }

        func detach() {
            finish()
            if let pan { pan.view?.removeGestureRecognizer(pan) }
            pan = nil
            scrollView = nil
        }

        @MainActor final class PanDelegate: NSObject, UIGestureRecognizerDelegate {
            weak var host: HostView?
            init(host: HostView) { self.host = host }

            func gestureRecognizerShouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
                host?.shouldBegin(recognizer) ?? false
            }

            func gestureRecognizer(_ recognizer: UIGestureRecognizer,
                                   shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
                host?.mustFail(recognizer, before: other) ?? false
            }
        }

        fileprivate func shouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
            guard let pan, recognizer === pan, target?.isOn == true, let store else { return false }
            let velocity = pan.velocity(in: self)
            let moved = pan.translation(in: self)
            // Sideways, as in Photos: up and down is left to scrolling.
            let sideways = abs(velocity.x) + abs(moved.x) > (abs(velocity.y) + abs(moved.y)) * 1.2
            guard sideways else { return false }
            return store.id(at: start(of: pan)) != nil
        }

        /// The scroll view waits to see whether a drag is a sideways one on a book. That is
        /// decided as soon as the finger moves, so scrolling starts as it always did.
        fileprivate func mustFail(_ recognizer: UIGestureRecognizer, before other: UIGestureRecognizer) -> Bool {
            recognizer === pan && other === scrollView?.panGestureRecognizer
        }

        private func start(of pan: UIPanGestureRecognizer) -> CGPoint {
            let location = pan.location(in: self)
            let moved = pan.translation(in: self)
            return CGPoint(x: location.x - moved.x, y: location.y - moved.y)
        }

        // MARK: The drag

        @objc private func handle(_ pan: UIPanGestureRecognizer) {
            switch pan.state {
            case .began:
                guard let store, let target, let id = store.id(at: start(of: pan)),
                      let run = DragSelectRun(ids: target.order(), base: target.selection(), start: id) else {
                    finish()
                    return
                }
                self.run = run
                reach = nil
                ActivityLog.note("drag to select: \(run.picks ? "pick" : "unpick")")
                follow(pan)
                let link = CADisplayLink(target: self, selector: #selector(tick(_:)))
                link.add(to: .main, forMode: .common)
                self.link = link
            case .changed:
                follow(pan)
            default:
                finish()
            }
        }

        private func finish() {
            link?.invalidate()
            link = nil
            run = nil
            reach = nil
            autoScroll = 0
        }

        /// Stretches the run to the book under the finger, and sets the edge scrolling.
        private func follow(_ pan: UIPanGestureRecognizer) {
            guard let run, let store, let target else { return }
            if let id = store.nearest(to: pan.location(in: self)),
               let index = run.positions[id], index != reach {
                reach = index
                target.setSelection(run.selection(to: index))
            }
            guard let scrollView else { return }
            let y = pan.location(in: scrollView).y
            let top = scrollView.bounds.minY + scrollView.adjustedContentInset.top
            let bottom = scrollView.bounds.maxY - scrollView.adjustedContentInset.bottom
            let zone = min(80, (bottom - top) / 5)
            if y < top + zone {
                autoScroll = -min(1.5, (top + zone - y) / zone)
            } else if y > bottom - zone {
                autoScroll = min(1.5, (y - (bottom - zone)) / zone)
            } else {
                autoScroll = 0
            }
        }

        /// Points a second at full speed, at the very edge.
        private static let maxSpeed: CGFloat = 1400

        @objc private func tick(_ link: CADisplayLink) {
            guard autoScroll != 0, let scrollView, let pan else { return }
            let step = Self.maxSpeed * autoScroll * abs(autoScroll) * CGFloat(link.targetTimestamp - link.timestamp)
            let inset = scrollView.adjustedContentInset
            let lowest = -inset.top
            let highest = max(lowest, scrollView.contentSize.height - scrollView.bounds.height + inset.bottom)
            let y = min(highest, max(lowest, scrollView.contentOffset.y + step))
            guard y != scrollView.contentOffset.y else { return }
            scrollView.contentOffset.y = y
            follow(pan)
        }
    }
}
