import UIKit

/// The magnifier (#166): touch and hold a page and a round loupe shows the page under your
/// finger, larger, just above it. Drag to move it; lift to put it away.
///
/// The loupe holds its own image views with the same images as the page's, laid out as on the
/// page and scaled up about the point under the finger, so it costs no drawing per move.
@MainActor
final class PageLoupe {
    static let enabledKey = "reader.magnifier"
    static let zoomKey = "reader.magnifierZoom"

    /// On unless turned off in Settings.
    static var isEnabled: Bool { UserDefaults.standard.object(forKey: enabledKey) as? Bool ?? true }

    /// How much larger the loupe shows the page than the page on screen.
    static var zoom: CGFloat {
        let value = UserDefaults.standard.double(forKey: zoomKey)
        return value >= 1.5 ? CGFloat(value) : 2.5
    }

    static let zoomChoices: [Double] = [2, 2.5, 3, 4]

    private let diameter: CGFloat
    /// Carries the shadow (a view that clips can't show one).
    private let holder = UIView()
    private let lens = UIView()
    private let mirror = UIView()
    private var copies: [UIImageView] = []
    private let feedback = UISelectionFeedbackGenerator()

    init(diameter: CGFloat) {
        self.diameter = diameter
        holder.frame = CGRect(x: 0, y: 0, width: diameter, height: diameter)
        holder.isUserInteractionEnabled = false
        holder.layer.shadowColor = UIColor.black.cgColor
        holder.layer.shadowOpacity = 0.35
        holder.layer.shadowRadius = 10
        holder.layer.shadowOffset = CGSize(width: 0, height: 4)
        holder.layer.shadowPath = UIBezierPath(ovalIn: holder.bounds).cgPath
        lens.frame = holder.bounds
        lens.layer.cornerRadius = diameter / 2
        lens.layer.cornerCurve = .circular
        lens.clipsToBounds = true
        lens.layer.borderWidth = 2
        lens.layer.borderColor = UIColor.white.withAlphaComponent(0.85).cgColor
        holder.addSubview(lens)
        lens.addSubview(mirror)
        holder.accessibilityIdentifier = "reader-magnifier"
    }

    var isShowing: Bool { holder.superview != nil }

    /// Shows the loupe in `host` over the pages in `content` (whose image views are `pages`).
    func show(in host: UIView, content: UIView, pages: [UIImageView], background: UIColor?) {
        lens.backgroundColor = background ?? .black
        mirror.transform = .identity
        mirror.layer.anchorPoint = CGPoint(x: 0.5, y: 0.5)
        mirror.frame = content.bounds
        copies.forEach { $0.removeFromSuperview() }
        copies = pages.map { page in
            let copy = UIImageView(frame: page.frame)
            copy.contentMode = page.contentMode
            copy.image = page.image
            mirror.addSubview(copy)
            return copy
        }
        holder.alpha = 0
        holder.transform = CGAffineTransform(scaleX: 0.6, y: 0.6)
        host.addSubview(holder)
        feedback.selectionChanged()
        UIView.animate(withDuration: 0.16, delay: 0, options: [.curveEaseOut, .beginFromCurrentState]) {
            self.holder.alpha = 1
            self.holder.transform = .identity
        }
    }

    /// Follows the finger: `point` in the host, `contentPoint` the same place in the content
    /// view, `scale` how large the content is on screen now (the page's zoom).
    func move(to point: CGPoint, contentPoint: CGPoint, scale: CGFloat, pages: [UIImageView]) {
        guard let host = holder.superview else { return }
        // Pages can get sharper while the loupe shows (see the page view's load).
        for (copy, page) in zip(copies, pages) where copy.image !== page.image {
            copy.image = page.image
            copy.frame = page.frame
        }
        // Above the finger, so it isn't hidden by it; below near the top of the screen.
        let lift = diameter / 2 + 44
        var center = CGPoint(x: point.x, y: point.y - lift)
        if center.y - diameter / 2 < host.safeAreaInsets.top + 4 { center.y = point.y + lift }
        center.x = min(max(center.x, diameter / 2 + 6), host.bounds.width - diameter / 2 - 6)
        holder.center = center
        let size = mirror.bounds.size
        guard size.width > 0, size.height > 0 else { return }
        mirror.layer.anchorPoint = CGPoint(x: contentPoint.x / size.width, y: contentPoint.y / size.height)
        mirror.center = CGPoint(x: diameter / 2, y: diameter / 2)
        mirror.transform = CGAffineTransform(scaleX: Self.zoom * scale, y: Self.zoom * scale)
    }

    func hide() {
        guard isShowing else { return }
        UIView.animate(withDuration: 0.14, delay: 0, options: [.curveEaseIn, .beginFromCurrentState]) {
            self.holder.alpha = 0
            self.holder.transform = CGAffineTransform(scaleX: 0.7, y: 0.7)
        } completion: { _ in
            // A new touch may have shown it again meanwhile.
            if self.holder.alpha == 0 {
                self.holder.removeFromSuperview()
                self.copies.forEach { $0.removeFromSuperview() }
                self.copies = []
            }
        }
    }
}
