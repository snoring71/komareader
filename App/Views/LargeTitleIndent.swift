import SwiftUI
import UIKit

/// Moves the navigation bar's large title in from the leading edge, so it lines up with the
/// section headings when the letter index is on the left. SwiftUI has no setting for this; the
/// title's paragraph style in the bar's appearance does it. An indent of 0 puts it back.
struct LargeTitleIndent: UIViewRepresentable {
    /// Where the title's text should start, measured from the screen's leading edge.
    let leading: CGFloat?

    func makeUIView(context: Context) -> Probe { Probe() }

    func updateUIView(_ uiView: Probe, context: Context) {
        uiView.leading = leading
        uiView.apply()
    }

    final class Probe: UIView {
        var leading: CGFloat?
        private var applied: CGFloat?

        override init(frame: CGRect) {
            super.init(frame: frame)
            isUserInteractionEnabled = false
            isHidden = true
        }

        required init?(coder: NSCoder) { fatalError("init(coder:) is not used") }

        override func didMoveToWindow() {
            super.didMoveToWindow()
            applied = nil
            apply()
        }

        func apply() {
            // After the view is in its window, so the navigation controller can be found.
            DispatchQueue.main.async { [weak self] in self?.update() }
        }

        private func update() {
            guard window != nil, let navigation = navigationController else { return }
            let bar = navigation.navigationBar
            let indent = leading.map { max(0, $0 - bar.layoutMargins.left) } ?? 0
            guard indent != applied else { return }
            applied = indent
            func indented(_ appearance: UINavigationBarAppearance) -> UINavigationBarAppearance {
                let copy = appearance.copy()
                let style = NSMutableParagraphStyle()
                style.firstLineHeadIndent = indent
                style.headIndent = indent
                var attributes = copy.largeTitleTextAttributes
                attributes[.paragraphStyle] = style
                copy.largeTitleTextAttributes = attributes
                return copy
            }
            bar.standardAppearance = indented(bar.standardAppearance)
            bar.scrollEdgeAppearance = indented(bar.scrollEdgeAppearance ?? bar.standardAppearance)
            if let item = navigation.topViewController?.navigationItem {
                if let appearance = item.standardAppearance { item.standardAppearance = indented(appearance) }
                if let appearance = item.scrollEdgeAppearance { item.scrollEdgeAppearance = indented(appearance) }
            }
            bar.setNeedsLayout()
        }

        private var navigationController: UINavigationController? {
            var responder: UIResponder? = self
            while let current = responder {
                if let controller = current as? UIViewController, let navigation = controller.navigationController {
                    return navigation
                }
                responder = current.next
            }
            return nil
        }
    }
}

extension View {
    /// See `LargeTitleIndent`. Nil leaves the title where the system puts it.
    func largeTitleLeading(_ leading: CGFloat?) -> some View {
        background(LargeTitleIndent(leading: leading).frame(width: 0, height: 0).allowsHitTesting(false))
    }
}
