import UIKit

/// What kind of device the app runs on, for the few places an iPhone needs other sizes (#143).
/// A Mac running the iPad app (#145) counts as an iPad.
@MainActor
enum DeviceKind {
    static let isPhone = UIDevice.current.userInterfaceIdiom == .phone
}
