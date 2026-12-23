import UIKit
import XCTest

/// The library and reader on an iPhone (#143). CI runs only this class on an iPhone simulator,
/// after the iPad tests; on an iPad it skips. Screenshots are named `phone-…`.
final class PhoneScreenshotTests: XCTestCase {
    override func setUpWithError() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "iPhone only")
        continueAfterFailure = false
        XCUIDevice.shared.orientation = .portrait
    }

    func testPhoneLibraryAndReader() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-demo"]
        app.launch()
        // A freshly booted simulator is slow to make the demo library (see ScreenshotTests).
        sleep(20)

        let firstBook = app.buttons["book-Starfall 1"]
        XCTAssertTrue(firstBook.waitForExistence(timeout: 90), "Demo library did not appear")
        sleep(3)
        capture(app, "phone-01-library")

        // The sidebar over the library.
        let toggle = app.buttons["sidebar-toggle"].firstMatch
        if toggle.waitForExistence(timeout: 5) {
            toggle.tap()
            sleep(1)
            capture(app, "phone-02-sidebar")
            app.coordinate(withNormalizedOffset: CGVector(dx: 0.95, dy: 0.5)).tap()
            sleep(1)
        }

        // Search, and the history box under the field.
        let field = app.searchFields["Search books"].firstMatch
        if field.waitForExistence(timeout: 5) {
            field.tap()
            field.typeText("Night\n")
            sleep(1)
            field.tap()
            field.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 5))
            sleep(1)
            capture(app, "phone-03-search-history")
            // Out of search: Cancel, or the X beside the field on iOS 26.
            for name in ["Cancel", "Close"] where app.buttons[name].firstMatch.exists {
                app.buttons[name].firstMatch.tap()
                break
            }
            sleep(1)
        }

        // The reader in portrait, with its controls.
        XCTAssertTrue(firstBook.waitForExistence(timeout: 10))
        if !firstBook.isHittable {
            app.swipeDown()
            sleep(1)
        }
        firstBook.tap()
        let page = app.otherElements["reader-page"].firstMatch
        XCTAssertTrue(page.waitForExistence(timeout: 20), "Reader did not open")
        sleep(2)
        capture(app, "phone-04-reader-cover")
        // Past the cover to page 1, then the controls.
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.9, dy: 0.5)).tap()
        sleep(1)
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5)).tap()
        let menuBar = app.descendants(matching: .any)["reader-menu-bar"].firstMatch
        XCTAssertTrue(menuBar.waitForExistence(timeout: 3), "A tap in the middle did not show the controls")
        sleep(1)
        capture(app, "phone-05-reader-controls")

        // Every button of the menu bar is on screen.
        for id in ["favorite", "bookmark", "layout", "fit", "crop", "direction", "background", "adjust", "more"] {
            let button = app.buttons["reader-bar-\(id)"].firstMatch
            XCTAssertTrue(button.exists && button.isHittable, "Menu bar button \(id) is off screen")
        }

        let adjust = app.buttons["reader-bar-adjust"].firstMatch
        adjust.tap()
        sleep(1)
        capture(app, "phone-06-reader-adjustments")
        // Away from the panel, keeping the controls.
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.97)).tap()
        sleep(1)

        // Landscape: the panel scrolls if it is taller than the screen.
        XCUIDevice.shared.orientation = .landscapeLeft
        sleep(2)
        if !menuBar.exists {
            app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5)).tap()
            sleep(1)
        }
        capture(app, "phone-07-reader-landscape")
        if adjust.exists, adjust.isHittable {
            adjust.tap()
            sleep(1)
            capture(app, "phone-08-reader-adjustments-landscape")
            app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.97)).tap()
            sleep(1)
        }

        XCUIDevice.shared.orientation = .portrait
        sleep(2)
        if !menuBar.exists {
            app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5)).tap()
            sleep(1)
        }
        let close = app.buttons["reader-close"]
        XCTAssertTrue(close.waitForExistence(timeout: 3))
        close.tap()
        XCTAssertTrue(firstBook.waitForExistence(timeout: 10))
        sleep(2)
        capture(app, "phone-09-library-continue-reading")

        XCUIDevice.shared.orientation = .landscapeLeft
        sleep(2)
        capture(app, "phone-10-library-landscape")
        XCUIDevice.shared.orientation = .portrait
        sleep(2)

        // Larger covers, so Continue Reading reaches past the screen and fades out on both sides
        // once it is scrolled a little.
        app.buttons["library-options"].firstMatch.tap()
        let larger = app.buttons["library-cover-larger"].firstMatch
        XCTAssertTrue(larger.waitForExistence(timeout: 5))
        for _ in 0..<2 where larger.isEnabled {
            larger.tap()
            sleep(1)
        }
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.05, dy: 0.95)).tap()
        sleep(2)
        let rowHeading = app.staticTexts["Continue Reading"].firstMatch
        if rowHeading.exists, rowHeading.isHittable {
            let start = rowHeading.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: 200, dy: 120))
            start.press(forDuration: 0.05, thenDragTo: start.withOffset(CGVector(dx: -60, dy: 0)))
            sleep(1)
        }
        capture(app, "phone-11-row-fades")

        // The smallest covers, where the row above them has the least room.
        app.buttons["library-options"].firstMatch.tap()
        let smaller = app.buttons["library-cover-smaller"].firstMatch
        XCTAssertTrue(smaller.waitForExistence(timeout: 5))
        for _ in 0..<5 where smaller.isEnabled {
            smaller.tap()
            sleep(1)
        }
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.05, dy: 0.95)).tap()
        sleep(2)
        capture(app, "phone-12-library-small-covers")
        checkGridColumns(app)
        XCUIDevice.shared.orientation = .landscapeLeft
        sleep(2)
        capture(app, "phone-13-library-small-covers-landscape")
        checkGridColumns(app)
        XCUIDevice.shared.orientation = .portrait
    }

    /// Every row of the All Books grid starts at the section heading's left edge and keeps to
    /// the same columns, whatever badges its books have.
    private func checkGridColumns(_ app: XCUIApplication) {
        let headings = app.staticTexts.matching(NSPredicate(format: "label == 'All Books'")).allElementsBoundByIndex
        guard let heading = headings.map(\.frame).max(by: { $0.minY < $1.minY }) else {
            return XCTFail("No All Books heading")
        }
        let cells = app.buttons.matching(NSPredicate(format: "identifier BEGINSWITH 'book-'")).allElementsBoundByIndex
            .map(\.frame).filter { $0.minY >= heading.maxY }
        let rows = Dictionary(grouping: cells) { Int($0.minY.rounded()) }
            .sorted { $0.key < $1.key }.map { $0.value.map(\.minX).sorted() }
        guard let first = rows.first, first.count > 1 else { return XCTFail("No grid rows found") }
        XCTAssertEqual(first[0], heading.minX, accuracy: 1, "The grid does not line up with its heading")
        for row in rows {
            for (x, column) in zip(row, first) {
                XCTAssertEqual(x, column, accuracy: 1, "A cover is out of its column")
            }
        }
    }

    private func capture(_ app: XCUIApplication, _ name: String) {
        let screenshot = XCUIScreen.main.screenshot()
        let attachment = XCTAttachment(screenshot: screenshot)
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
        if let dir = ProcessInfo.processInfo.environment["SCREENSHOT_DIR"], !dir.isEmpty {
            let url = URL(fileURLWithPath: dir, isDirectory: true)
            try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
            // Bake a landscape capture's rotation into the pixels (see ScreenshotTests).
            let image = screenshot.image
            let format = UIGraphicsImageRendererFormat()
            format.scale = image.scale
            let upright = UIGraphicsImageRenderer(size: image.size, format: format).image { _ in
                image.draw(in: CGRect(origin: .zero, size: image.size))
            }
            try? upright.pngData()?.write(to: url.appendingPathComponent("\(name).png"))
        }
    }
}
