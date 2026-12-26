import XCTest

/// The screenshots of iPhone and iPad for the pictures of the stores (promo/screens.json). apple/tools/store_screens_ios.py runs this and is the other devices. The two talk through
/// files in NC_SCREENS: this test makes "first" when it wants the items of the first round, and the script makes "first.done" when they are there.
final class StoreScreens: XCTestCase {
    private let app = XCUIApplication()
    private let env = ProcessInfo.processInfo.environment
    private var folder: URL { URL(fileURLWithPath: env["NC_SCREENS"] ?? "/tmp/nearclip-screens") }

    override func setUp() { continueAfterFailure = false }

    func testScreens() throws {
        try XCTSkipIf(env["NC_SCREENS"] == nil, "only for the pictures of the stores")
        executionTimeAllowance = 900
        let language = try given("NC_LANG"), isPad = UIDevice.current.userInterfaceIdiom == .pad
        app.launchArguments = ["-AppleLanguages", "(\(language))", "-AppleLocale", try given("NC_LOCALE")]
        app.launchEnvironment["TZ"] = try given("NC_ZONE")
        addUIInterruptionMonitor(withDescription: "local network") { alert in
            guard alert.buttons.count > 1 else { return false }
            alert.buttons.element(boundBy: alert.buttons.count - 1).tap()
            return true
        }
        app.launch()
        let later = app.buttons["onboarding.later"]
        for _ in 0..<12 where !later.exists {
            if app.buttons["onboarding.next"].exists { app.buttons["onboarding.next"].tap() }
            app.tap()
            _ = later.waitForExistence(timeout: 2)
        }
        later.tap()
        try join()
        ask("first")
        open()
        XCTAssertTrue(app.buttons.matching(identifier: "clip.row").firstMatch.waitForExistence(timeout: 60), "no items")
        ask("connected")
        shot("history")

        if !isPad {
            UIPasteboard.general.string = try given("NC_SENT")
            app.activate()
            app.buttons["send.paste"].tap()
            let takeBack = app.buttons["toast.takeBack"].firstMatch
            XCTAssertTrue(takeBack.waitForExistence(timeout: 10))
            // The system says for some seconds who pasted what.
            sleep(5)
            XCTAssertTrue(takeBack.exists, "the notice is gone already")
            shot("sent")
            ask("sent")
        }

        ask("second")
        open()
        let folders = app.descendants(matching: .any).matching(identifier: "folder.header")
        XCTAssertTrue(folders.firstMatch.waitForExistence(timeout: 30), "no folders")
        ask("connected")
        tap(app.buttons["filter.pinned"].firstMatch)
        let colors = folders.matching(NSPredicate(format: "label CONTAINS %@", try given("NC_FOLDER"))).firstMatch
        tap(colors)
        shot("folders")

        open()
        let search = app.searchFields.firstMatch
        for _ in 0..<3 where !(search.exists && search.isHittable) { app.swipeDown() }
        tap(search)
        search.typeText(try given("NC_SEARCH"))
        shot("search", after: 2)

        open()
        tap(app.buttons["home.addDevice"].firstMatch)
        shot("add", after: 3)
        guard !isPad else { return }
        open()
        ask("connected")
        tap(app.buttons["home.devices"].firstMatch)
        shot("devices")
    }

    private func given(_ name: String) throws -> String { try XCTUnwrap(env[name], "\(name) is not set") }

    /// Starts the app again, so that no notice of what has just come in is on the screen.
    private func open() {
        app.terminate()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 30))
    }

    private func join() throws {
        ask("invite")
        app.open(URL(string: try String(contentsOf: folder.appendingPathComponent("link"), encoding: .utf8))!)
        let alert = XCUIApplication(bundleIdentifier: "com.apple.springboard").alerts.firstMatch
        if alert.waitForExistence(timeout: 3) { alert.buttons.element(boundBy: alert.buttons.count - 1).tap() }
        let history = app.switches["pair.importHistory"].firstMatch
        XCTAssertTrue(history.waitForExistence(timeout: 20), "the link did not open")
        for _ in 0..<4 where history.value as? String != "1" {
            history.coordinate(withNormalizedOffset: CGVector(dx: 0.92, dy: 0.5)).tap()
            sleep(1)
        }
        tap(app.buttons["pair.confirmLink"].firstMatch)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        tap(app.buttons["join.done"].firstMatch)
    }

    private func tap(_ element: XCUIElement, line: UInt = #line) {
        if !element.waitForExistence(timeout: 20) {
            shot("FAIL", after: 0)
            try? app.debugDescription.write(to: folder.appendingPathComponent("FAIL.txt"), atomically: true, encoding: .utf8)
            XCTFail("there is nothing to touch", line: line)
        }
        for _ in 0..<10 where !element.isHittable { sleep(1) }
        element.tap()
    }

    /// Has the script do something and waits until it has.
    private func ask(_ what: String) {
        let done = folder.appendingPathComponent(what + ".done")
        try? FileManager.default.removeItem(at: done)
        FileManager.default.createFile(atPath: folder.appendingPathComponent(what).path, contents: nil)
        let end = Date().addingTimeInterval(120)
        while !FileManager.default.fileExists(atPath: done.path), Date() < end { usleep(200_000) }
        XCTAssertTrue(FileManager.default.fileExists(atPath: done.path), "the script did not answer '\(what)'")
    }

    private func shot(_ name: String, after seconds: UInt32 = 2) {
        sleep(seconds)
        try? XCUIScreen.main.screenshot().pngRepresentation.write(to: folder.appendingPathComponent(name + ".png"))
    }
}
