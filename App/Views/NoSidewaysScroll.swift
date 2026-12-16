import SwiftUI
import UIKit

/// Keeps a vertical grid's scroll view from moving sideways. A jump from the letter index
/// (`ScrollViewProxy.scrollTo`) could leave the grid's scroll view offset to the side by a few
/// points, until the next scroll put it back, which pushed covers under an index on the left.
/// Put it in the background of the scroll view's content: it finds the scroll view and, for a
/// moment after each jump from the letter index, holds its horizontal offset at rest. Only then,
/// so it never fights the scroll view's own changes (rotation, layout) the rest of the time.
struct NoSidewaysScroll: UIViewRepresentable {
    /// When the letter index last jumped.
    @MainActor static var lastJump = Date.distantPast

    func makeUIView(context: Context) -> Probe { Probe() }
    func updateUIView(_ uiView: Probe, context: Context) {}

    final class Probe: UIView {
        private var observation: NSKeyValueObservation?
        private weak var scrollView: UIScrollView?

        override init(frame: CGRect) {
            super.init(frame: frame)
            isUserInteractionEnabled = false
            isHidden = true
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

        override func didMoveToWindow() {
            super.didMoveToWindow()
            guard window != nil else {
                observation = nil
                return
            }
            var view = superview
            while let current = view, !(current is UIScrollView) { view = current.superview }
            guard let found = view as? UIScrollView, found !== scrollView else { return }
            scrollView = found
            observation = found.observe(\.contentOffset, options: [.new]) { scrollView, _ in
                // Run on the main thread: KVO fires where the offset was set, which is main here.
                MainActor.assumeIsolated {
                    guard Date().timeIntervalSince(NoSidewaysScroll.lastJump) < 1.5 else { return }
                    let rest = -scrollView.adjustedContentInset.left
                    // Only when the content is no wider than the view, so nothing real is hidden.
                    guard scrollView.contentSize.width <= scrollView.bounds.width + 1,
                          abs(scrollView.contentOffset.x - rest) > 0.5 else { return }
                    scrollView.contentOffset.x = rest
                }
            }
        }
    }
}

extension View {
    /// See `NoSidewaysScroll`.
    func noSidewaysScroll() -> some View {
        background(NoSidewaysScroll().frame(width: 0, height: 0).allowsHitTesting(false))
    }
}
