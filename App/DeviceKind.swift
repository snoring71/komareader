import UIKit

/// What kind of device the app runs on, for the few places an iPhone needs other sizes (#143),
/// and for naming the device in the interface (#172).
/// A Mac running the iPad app (#145) counts as an iPad for layout.
@MainActor
enum DeviceKind {
    static let isPhone = UIDevice.current.userInterfaceIdiom == .phone
    static let isMac = ProcessInfo.processInfo.isiOSAppOnMac

    /// The device's kind as people call it: "iPhone", "iPad" or "Mac".
    static let name: String = isMac ? "Mac" : (isPhone ? "iPhone" : "iPad")

    /// The SF Symbol for the device.
    static let symbol: String = isMac ? "laptopcomputer" : (isPhone ? "iphone" : "ipad")
}
