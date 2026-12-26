import XCTest

/// End-to-end acceptance on the simulator: onboarding → pair through a nearclip:// link → catch-up →
/// send with the system Paste button. Needs a running peer; pass its link with TEST_RUNNER_NC_PAIR_LINK.
final class NearclipFlowTests: XCTestCase {
    private let app = XCUIApplication()
    private var shots: String { ProcessInfo.processInfo.environment["NC_SHOTS"] ?? "/tmp/nearclip-ios-shots" }

    override func setUp() {
        continueAfterFailure = false
    }

    private func shot(_ name: String) {
        try? FileManager.default.createDirectory(atPath: shots, withIntermediateDirectories: true)
        let data = XCUIScreen.main.screenshot().pngRepresentation
        try? data.write(to: URL(fileURLWithPath: shots + "/" + name + ".png"))
        let a = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        a.name = name
        a.lifetime = .keepAlways
        add(a)
    }

    private func language() -> [String] {
        let lang = ProcessInfo.processInfo.environment["NC_LANG"] ?? "en"
        return ["-AppleLanguages", "(\(lang))", "-AppleLocale", lang == "ko" ? "ko_KR" : "en_US"]
    }

    private func tapIfExists(_ e: XCUIElement, timeout: TimeInterval = 2) {
        if e.waitForExistence(timeout: timeout) { e.tap() }
    }

    /// Touches an element until that had an effect. A slow simulator loses a touch now and then, and a notice of the system, like who
    /// pasted what, can lie over the place for some seconds.
    private func tap(_ element: XCUIElement, every seconds: TimeInterval = 6, until isDone: () -> Bool, line: UInt = #line) {
        XCTAssertTrue(element.waitForExistence(timeout: 10), "there is nothing to touch", line: line)
        if !answers(element, every: seconds, until: isDone) { XCTFail("the touch has no effect", line: line) }
    }

    /// Whether touching it, again if need be, does what it is for.
    private func answers(_ element: XCUIElement, every seconds: TimeInterval = 6, until isDone: () -> Bool) -> Bool {
        for _ in 0..<4 {
            if element.exists, element.isHittable { element.tap() }
            let end = Date().addingTimeInterval(seconds)
            while Date() < end {
                if isDone() { return true }
                usleep(200_000)
            }
        }
        return false
    }

    /// Touches the button that closes what it is in.
    private func close(_ id: String, line: UInt = #line) {
        let button = app.buttons[id].firstMatch
        tap(button, until: { !button.exists }, line: line)
    }

    private func turn(_ control: XCUIElement, on: Bool, line: UInt = #line) {
        let wanted = on ? "1" : "0"
        XCTAssertTrue(control.waitForExistence(timeout: 10), "there is no switch", line: line)
        for _ in 0..<4 {
            if control.value as? String == wanted { return }
            control.coordinate(withNormalizedOffset: CGVector(dx: 0.92, dy: 0.5)).tap()
            if became("value == '\(wanted)'", control, timeout: 6) { return }
        }
        XCTFail("the switch does not move", line: line)
    }

    /// The link of the peer. A link is only good for ten minutes, so there can be a file with the newest one.
    private func pairLink() throws -> String {
        let env = ProcessInfo.processInfo.environment
        if let file = env["NC_PAIR_LINK_FILE"] { return try String(contentsOfFile: file, encoding: .utf8) }
        return try XCTUnwrap(env["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
    }

    private func openPairingLink(_ link: String, includeHistory: Bool = false) {
        open(link)
        let history = app.switches["pair.importHistory"].firstMatch
        XCTAssertTrue(history.waitForExistence(timeout: 10))
        XCTAssertEqual(history.value as? String, "0")
        if includeHistory { turn(history, on: true) }
        close("pair.confirmLink")
    }

    private func open(_ link: String) {
        app.open(URL(string: link)!)
        let systemAlert = XCUIApplication(bundleIdentifier: "com.apple.springboard").alerts.firstMatch
        if systemAlert.waitForExistence(timeout: 2) {
            for label in ["Open", "열기"] where systemAlert.buttons[label].exists {
                systemAlert.buttons[label].tap()
                break
            }
        }
    }

    func testOnboardingPairSyncAndSend() throws {
        let text = ProcessInfo.processInfo.environment["NC_SEND_TEXT"] ?? "Hello from the iPhone simulator"
        addUIInterruptionMonitor(withDescription: "system alerts") { alert in
            for label in ["Allow", "허용", "OK", "확인", "Open", "열기"] where alert.buttons[label].exists {
                alert.buttons[label].tap()
                return true
            }
            return false
        }
        app.launchArguments = language()
        app.launch()
        let start = app.buttons["onboarding.next"]
        XCTAssertTrue(start.waitForExistence(timeout: 10))
        shot("01-welcome")
        tap(start) { app.staticTexts["onboarding.network.title"].exists }
        shot("02-network")
        tap(start) { app.staticTexts["onboarding.codes.title"].exists }
        app.tap() // lets the interruption monitor handle a local-network alert, if any
        XCTAssertTrue(app.staticTexts["onboarding.codes.title"].waitForExistence(timeout: 5))
        shot("03-codes")
        tap(app.buttons["onboarding.codes.guide"]) { app.staticTexts["codes.guide.title"].exists }
        shot("03b-codes-guide")
        close("codes.guide.done")
        tap(start) { app.buttons["onboarding.later"].exists }
        shot("04-add-devices")
        tap(app.buttons["onboarding.later"]) { app.buttons["home.addDevice"].exists }
        shot("05-home-empty")

        openPairingLink(try pairLink(), includeHistory: true)
        let connected = app.staticTexts["join.success"]
        XCTAssertTrue(connected.waitForExistence(timeout: 30))
        shot("05-joined")
        let sent = app.staticTexts["join.test.status"]
        tap(app.buttons["join.test.send"]) { sent.exists }
        XCTAssertTrue(sent.label.contains("Test clip sent") || sent.label.contains("테스트 클립을 보냈어요"))
        close("join.done")
        tapIfExists(app.buttons["sheet.done"])
        // Catch-up brings the history of the other devices.
        XCTAssertTrue(app.buttons.matching(identifier: "clip.row").firstMatch.waitForExistence(timeout: 20))
        let historyRow = app.buttons.matching(identifier: "clip.row")
            .matching(NSPredicate(format: "label CONTAINS %@", "History from the paired computer")).firstMatch
        if ProcessInfo.processInfo.environment["NC_CI"] == "1" {
            XCTAssertTrue(historyRow.waitForExistence(timeout: 10))
            historyRow.tap()
        }
        shot("06-home-history")

        UIPasteboard.general.string = text
        app.activate()
        let paste = app.buttons["send.paste"]
        XCTAssertTrue(paste.waitForExistence(timeout: 5))
        shot("07-pending-clipboard")
        paste.tap()
        XCTAssertTrue(app.buttons["toast.takeBack"].waitForExistence(timeout: 8))
        shot("08-sent")

        let devices = app.collectionViews["devices.list"]
        tap(app.buttons["home.devices"]) { devices.exists }
        sleep(1)
        shot("09-devices")
        // Native per-device settings persist when reopened.
        let peer = devices.staticTexts["CI Windows PC"].firstMatch
        if ProcessInfo.processInfo.environment["NC_CI"] == "1" { XCTAssertTrue(peer.waitForExistence(timeout: 5)) }
        if peer.exists {
            let send = app.switches["policy.send"]
            tap(peer) { send.exists }
            XCTAssertEqual(send.value as? String, "1")
            turn(send, on: false)
            shot("09b-device-policy")
            close("policy.done")
            tap(peer) { send.exists }
            XCTAssertEqual(app.switches["policy.send"].value as? String, "0")
            turn(send, on: true)
            close("policy.done")
        }
        app.navigationBars.buttons.element(boundBy: 0).tap()
        tap(app.buttons["home.settings"]) { app.buttons["sheet.done"].exists }
        sleep(1)
        shot("10-settings")
        close("sheet.done")
        app.buttons["home.addDevice"].tap()
        sleep(2)
        shot("11-add-device")
    }

    private func row(_ text: String, without other: String = "\u{0}") -> XCUIElement {
        app.buttons.matching(identifier: "clip.row")
            .matching(NSPredicate(format: "label CONTAINS %@ AND NOT label CONTAINS %@", text, other)).firstMatch
    }

    /// What the rows say that are there at one moment. To ask one after the other fails when the list goes on meanwhile.
    private func rowLabels() -> [String] {
        func labels(_ element: XCUIElementSnapshot) -> [String] { (element.identifier == "clip.row" ? [element.label] : []) + element.children.flatMap(labels) }
        return (try? app.snapshot()).map(labels) ?? []
    }

    private var toast: XCUIElement { app.descendants(matching: .any)["toast"] }

    /// The animation of an open context menu never counts as finished, so XCTest waits a minute at every step with one. This
    /// test waits for the elements it needs itself.
    private func stopWaitingForAnimations() {
        guard let process = NSClassFromString("XCUIApplicationProcess") else { return }
        if let m = class_getInstanceMethod(process, Selector(("waitForQuiescenceIncludingAnimationsIdle:"))) {
            let skip: @convention(block) (AnyObject, Bool) -> Void = { _, _ in }
            method_setImplementation(m, imp_implementationWithBlock(skip))
        }
        if let m = class_getInstanceMethod(process, Selector(("waitForQuiescenceIncludingAnimationsIdle:isPreEvent:"))) {
            let skip: @convention(block) (AnyObject, Bool, Bool) -> Void = { _, _, _ in }
            method_setImplementation(m, imp_implementationWithBlock(skip))
        }
    }

    /// Opens the menu of an item. A notice about the step before can lie over the row and would take the touch.
    private func openMenu(of row: XCUIElement) {
        if toast.firstMatch.exists { XCTAssertTrue(became("exists == false", toast.firstMatch), "a notice stays") }
        row.press(forDuration: 1.2)
    }

    /// What stands under "More" in the menu of an item (DESIGN.md §12.4).
    private static let more = ["Copy as plain text", "Copy without tracking", "Show QR code", "Move to folder", "Add keywords…", "Edit keywords…", "Select", "Show what was copied around it", "Take back"]

    /// Opens what is under "More" in the open menu. The home screen has a button of that name, too.
    private func openMore() -> Bool {
        let more = app.buttons.matching(NSPredicate(format: "label == 'More'"))
        guard app.buttons["Delete from All Devices"].firstMatch.waitForExistence(timeout: 8), let entry = more.allElementsBoundByIndex.last(where: \.isHittable) else { return false }
        entry.tap()
        return true
    }

    /// Opens the menu of an item and chooses an entry; `name` keeps a picture of the menu.
    private func choose(_ title: String, in row: XCUIElement, picture name: String? = nil, thenWait pause: UInt32 = 1) {
        func open() {
            openMenu(of: row)
            if Self.more.contains(title), !openMore() {
                openMenu(of: row)
                XCTAssertTrue(openMore(), "no More in the menu")
            }
        }
        open()
        let entry = app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", title)).firstMatch
        if !entry.waitForExistence(timeout: 8) {
            open()
            XCTAssertTrue(entry.waitForExistence(timeout: 8), "no \(title) in the menu")
        }
        sleep(1)
        if let name { shot(name) }
        for _ in 0..<3 where !entry.isHittable { app.buttons["Copy"].firstMatch.swipeUp() }
        // On a slow simulator a menu that is still opening can miss the touch. Then it stays, with the entry in it.
        let same = app.buttons.matching(identifier: entry.identifier).matching(NSPredicate(format: "label BEGINSWITH %@", title)).firstMatch
        entry.tap()
        let end = Date().addingTimeInterval(2)
        while same.exists, Date() < end { usleep(100_000) }
        if same.exists { same.tap() }
        sleep(pause)
    }

    /// Chooses an entry whose effect is only there for a moment, so nothing else is looked at before that.
    private func choose(_ title: String, in row: XCUIElement, andSee effect: XCUIElement) -> Bool {
        openMenu(of: row)
        let entry = app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", title)).firstMatch
        guard entry.waitForExistence(timeout: 8) else { return false }
        sleep(1)
        for _ in 0..<2 where entry.exists {
            entry.tap()
            if effect.waitForExistence(timeout: 8) { return true }
        }
        return false
    }

    /// What is new in 1.6 (DESIGN.md §8), on the app that testOnboardingPairSyncAndSend has paired. The peer of
    /// tools/acceptance/ios_ci.py sent a link and a text with a date, and answers an opened link with a copy of its own.
    func testPhoneFeatures() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        stopWaitingForAnimations()
        // Not the row with both, once they were copied together.
        let link = row("example.com", without: "Dinner"), date = row("Dinner on December 31", without: "example.com")
        XCTAssertTrue(link.waitForExistence(timeout: 20))
        XCTAssertTrue(date.waitForExistence(timeout: 5))

        // Several items at once.
        choose("Select", in: date)
        let together = app.buttons["pick.copy"]
        XCTAssertTrue(together.waitForExistence(timeout: 5))
        link.tap()
        shot("70-select")
        together.tap()
        XCTAssertTrue(toast.waitForExistence(timeout: 5))
        XCTAssertTrue(toast.label.contains("Copied together: 2"), toast.label)
        shot("71-copied-together")

        // A link as a QR code, and on the computer.
        choose("Show QR code", in: link, picture: "72-link-menu")
        XCTAssertTrue(app.navigationBars["Show QR code"].waitForExistence(timeout: 5))
        sleep(1)
        shot("73-qr")
        close("sheet.done")

        // The system's event editor, filled in.
        choose("Add to calendar", in: date, picture: "74-date-menu")
        let title = app.textFields.matching(NSPredicate(format: "value CONTAINS %@", "Dinner on December 31")).firstMatch
        // It opens empty, and the system fills it in when it gets round to it.
        XCTAssertTrue(title.waitForExistence(timeout: 180), "the event editor did not open")
        shot("75-event")
        app.navigationBars.buttons.element(boundBy: 0).tap()
        tapIfExists(app.buttons["Discard Changes"], timeout: 3)

        // What the computer copies next takes the place of this copy, and Undo brings it back.
        XCTAssertTrue(became("hittable == true", date), "the event editor stays")
        date.tap()
        openMenu(of: link)
        let openOn = app.buttons["Open on…"]
        XCTAssertTrue(openOn.waitForExistence(timeout: 5), "the computer is not offered")
        let computer = app.buttons["CI Windows PC"].firstMatch
        tap(openOn) { computer.exists }
        tap(computer) { !computer.exists }
        let undo = app.buttons["toast.undo"]
        XCTAssertTrue(undo.waitForExistence(timeout: 20), "no Undo after a copy from the computer")
        shot("76-undo")
        undo.tap()
        let back = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS 'earlier copy'"), object: toast)
        XCTAssertEqual(XCTWaiter().wait(for: [back], timeout: 5), .completed)

        // A snippet that fills in the date.
        app.buttons["Pinned"].firstMatch.tap()
        sleep(1)
        let editor = app.textViews["snippet.text"]
        tap(app.buttons["history.newSnippet"].firstMatch) { editor.exists }
        tap(editor) { hasCursor(editor) }
        editor.typeText("See you on ")
        app.buttons["snippet.insert.date"].tap()
        XCTAssertTrue(became("value == 'See you on {date}'", editor), editor.value as? String ?? "")
        shot("77-snippet")
        close("snippet.save")
        XCTAssertTrue(row("See you on {date}").waitForExistence(timeout: 5))
        app.buttons["All"].firstMatch.tap()

        // Battery, and the connection check.
        tap(app.buttons["home.devices"]) { app.collectionViews["devices.list"].exists }
        XCTAssertTrue(app.staticTexts["Charging, 64%"].waitForExistence(timeout: 10) || app.otherElements["Charging, 64%"].exists)
        tap(app.buttons["devices.check"]) { app.buttons["check.done"].exists }
        XCTAssertTrue(app.staticTexts["CI Windows PC"].waitForExistence(timeout: 15))
        sleep(2)
        shot("78-check")
        close("check.done")
        app.navigationBars.buttons.element(boundBy: 0).tap()

        // Settings: a pause of 15 minutes, and back.
        let pause = app.switches["Pause syncing"]
        tap(app.buttons["home.settings"]) { pause.exists }
        turn(pause, on: true)
        let length = app.buttons["settings.pauseLength"], quarter = app.buttons["For 15 minutes"]
        tap(length) { quarter.exists }
        tap(quarter) { !quarter.exists }
        let timed = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS 'resumes at'"), object: length)
        XCTAssertEqual(XCTWaiter().wait(for: [timed], timeout: 10), .completed, length.label)
        shot("79-paused")
        turn(pause, on: false)
        app.swipeUp()
        shot("80-settings")
        app.swipeUp()
        shot("81-settings-history")
        close("sheet.done")
    }

    /// A single look at an element can take several seconds on a busy machine.
    private func became(_ state: String, _ element: XCUIElement, timeout: TimeInterval = 30) -> Bool {
        XCTWaiter().wait(for: [XCTNSPredicateExpectation(predicate: NSPredicate(format: state), object: element)], timeout: timeout) == .completed
    }

    /// The keyboard of a simulator can be the one of the Mac, which nobody sees.
    private func hasCursor(_ field: XCUIElement) -> Bool { field.exists && field.value(forKey: "hasKeyboardFocus") as? Bool == true }

    /// Copies a text and sends it with the system's Paste button.
    private func send(_ text: String) {
        UIPasteboard.general.string = text
        app.activate()
        XCTAssertTrue(app.buttons["send.paste"].waitForExistence(timeout: 5))
        app.buttons["send.paste"].tap()
    }

    /// Chooses one of the filters under the search field, which brings the few items of this kind to the top.
    private func show(_ filter: String) {
        let chip = app.buttons[filter].firstMatch
        XCTAssertTrue(chip.waitForExistence(timeout: 5), filter)
        sleep(1)
        chip.tap()
        sleep(1)
    }

    /// Moves the settings up until all of this one can be touched, slowly, so that nothing is jumped over. A busy simulator does that now and then nevertheless: then
    /// they go down again. A touch right at the lower edge of the screen belongs to the system.
    @discardableResult
    private func reveal(_ setting: String) -> XCUIElement {
        let element = app.descendants(matching: .any)[setting].firstMatch
        var last = CGRect.null
        for turn in 0..<24 {
            if element.exists && element.isHittable {
                // At the end of the list nothing moves any more.
                let frame = element.frame
                if frame.maxY < app.frame.maxY - 30 || frame == last { return element }
                last = frame
            }
            if turn < 12 { app.swipeUp(velocity: .slow) } else { app.swipeDown(velocity: .slow) }
        }
        if !element.exists { XCTFail("no \(setting) in the settings") }
        return element
    }

    /// Touches something in a dialog of the Files app, which may first have to be shown the files on this phone.
    /// - Parameter reopen: Opens the dialog again. The one of the simulator sometimes stays empty or stops answering, and a new one does not.
    private func inFiles(_ element: XCUIElement, picture name: String, until isDone: (() -> Bool)? = nil, reopen: (() -> Void)? = nil) {
        // It opens with the files used last. Each of these leads on once.
        var ways = [app.buttons["Browse"].firstMatch, app.cells.matching(NSPredicate(format: "label CONTAINS 'On My iPhone'")).firstMatch]
        let end = Date().addingTimeInterval(reopen == nil ? 90 : 45)
        var ready = false
        while !ready, Date() < end {
            ready = element.exists && element.isEnabled && element.isHittable
            if !ready, let next = ways.firstIndex(where: { $0.exists && $0.isHittable && !$0.isSelected }) { ways.remove(at: next).tap() }
            if !ready { sleep(1) }
        }
        shot(name)
        if ready, answers(element, until: isDone ?? { !element.exists }) { return }
        guard let reopen else {
            print("Files hierarchy: \(app.debugDescription)")
            return XCTFail("\(name): the dialog " + (ready ? "does not answer" : "looks different"))
        }
        print("The Files dialog " + (ready ? "does not answer" : "stays empty") + ": once more")
        let top = app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.12))
        top.press(forDuration: 0.1, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.95)))
        reopen()
        inFiles(element, picture: name, until: isDone)
    }

    /// What is new in 1.7 (DESIGN.md §9), on the app that testOnboardingPairSyncAndSend has paired. When it gets the name of this
    /// test, the peer of tools/acceptance/ios_ci.py sends a text from an app, a link with a title, a picture of a QR code and a
    /// text to delete, and a file later. NC_BACKUP is a backup of a computer that was never paired.
    func testWhatIsNewIn17() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        stopWaitingForAnimations()
        let any = app.descendants(matching: .any)
        send("testWhatIsNewIn17")
        let old = row("Delete this later"), link = row("A Story Worth Reading"), picture = row("Image"), note = row("Goes into a folder")
        XCTAssertTrue(old.waitForExistence(timeout: 30), "nothing from the peer")

        // A deletion can be taken back for five seconds.
        let undo = app.buttons["deletion.undo"]
        XCTAssertTrue(choose("Delete from All Devices", in: old, andSee: undo), "no Undo after a deletion")
        undo.tap()
        XCTAssertTrue(old.waitForExistence(timeout: 5), "Undo did not bring it back")
        choose("Delete from All Devices", in: old)
        shot("90-deleted")
        XCTAssertTrue(became("exists == false", undo))
        XCTAssertFalse(old.exists)

        // The large view: a link under its title, and a picture with a QR code.
        show("Links")
        XCTAssertTrue(link.waitForExistence(timeout: 10), "no title")
        choose("View larger", in: link)
        let text = app.textViews["large.text"]
        XCTAssertTrue(text.waitForExistence(timeout: 5), "the large view did not open")
        XCTAssertEqual(text.value as? String, "A Story Worth Reading\n\nhttps://example.com/story")
        XCTAssertTrue(became("label == 'Characters: 25 · Lines: 1'", app.staticTexts["large.info"]))
        shot("91-large-link")
        close("large.done")
        show("Images")
        XCTAssertTrue(picture.waitForExistence(timeout: 5))
        choose("View larger", in: picture)
        let large = any["large.picture"].firstMatch
        XCTAssertTrue(large.waitForExistence(timeout: 10))
        large.doubleTap()
        XCTAssertTrue(app.buttons["qr.copy"].waitForExistence(timeout: 40), "the QR code was not found")
        XCTAssertTrue(app.buttons["qr.open"].label.contains("example.com"), app.buttons["qr.open"].label)
        shot("92-large-picture")
        app.buttons["qr.copy"].tap()
        XCTAssertTrue(became("label CONTAINS 'QR code content copied'", toast.firstMatch))
        close("large.done")

        // Into a new folder, which pins it. The row names the app it was copied from.
        show("Text")
        XCTAssertTrue(note.waitForExistence(timeout: 5))
        XCTAssertTrue(note.label.contains("Notes for Windows"), note.label)
        choose("Select", in: note)
        let newFolder = app.buttons["New folder…"]
        tap(app.buttons["pick.folder"]) { newFolder.exists }
        let name = app.alerts.textFields.firstMatch
        tap(newFolder) { name.exists }
        name.typeText("Recipes")
        let folder = any["folder.header"].firstMatch
        tap(app.alerts.buttons["Save"]) { folder.exists }
        XCTAssertEqual(folder.label, "Folder, Recipes")
        XCTAssertTrue(became("exists == false", app.buttons["pick.cancel"]), "still selecting")
        shot("93-folder")
        // While it is closed, its item stands at its time, with the name of the folder.
        tap(folder) { note.exists && note.label.contains("Recipes") }
        shot("93-closed-folder")
        tap(folder) { note.exists && !note.label.contains("Recipes") }

        // Only what was copied on the computer.
        let own = row("testWhatIsNewIn17")
        XCTAssertTrue(own.waitForExistence(timeout: 5))
        let computer = app.buttons["CI Windows PC"].firstMatch
        tap(app.buttons["history.scope"].firstMatch) { computer.exists }
        let chip = app.buttons["history.scope.device"]
        tap(computer) { chip.exists }
        XCTAssertTrue(became("exists == false", own), "an item of this phone passes the filter")
        shot("94-filter")
        tap(chip) { !chip.exists }
        show("All")

        // What the computer gets.
        let peer = app.collectionViews["devices.list"].staticTexts["CI Windows PC"].firstMatch
        tap(app.buttons["home.devices"]) { peer.exists }
        let files = app.switches["rule.file"]
        tap(peer) { files.exists }
        turn(files, on: false)
        shot("95-rule")
        close("policy.done")
        XCTAssertTrue(became("label == 'Text, Links, Images, Verification codes'", app.staticTexts["device.rule"]))
        app.navigationBars.buttons.element(boundBy: 0).tap()

        // A backup of another computer, opened from outside.
        var url = URLComponents(string: "nearclip://debug-open-backup")!
        url.queryItems = [URLQueryItem(name: "path", value: try XCTUnwrap(ProcessInfo.processInfo.environment["NC_BACKUP"]))]
        open(url.string!)
        let password = app.secureTextFields["restore.password"]
        XCTAssertTrue(password.waitForExistence(timeout: 10), "the backup did not open")
        password.tap()
        password.typeText("not the password")
        app.buttons["restore.unlock"].tap()
        XCTAssertTrue(app.staticTexts["restore.wrongPassword"].waitForExistence(timeout: 20))
        password.tap()
        password.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 20) + "correct horse")
        app.buttons["restore.unlock"].tap()
        let summary = any["restore.summary"].firstMatch
        XCTAssertTrue(summary.waitForExistence(timeout: 20))
        XCTAssertTrue(summary.label.contains("Items: 2 · Pinned: 1"), summary.label)
        shot("96-restore")
        app.buttons["restore.start"].tap()
        let message = any["backup.message"].firstMatch
        XCTAssertTrue(became("label CONTAINS 'Restored: 2 · Already here: 0'", message, timeout: 20))
        close("restore.done")
        XCTAssertTrue(row("From the old computer").waitForExistence(timeout: 5))

        // The new settings. Received files go to a folder of this phone.
        tap(app.buttons["home.settings"]) { app.buttons["sheet.done"].exists }
        let received = reveal("settings.filesFolder")
        let choice = app.buttons["Choose a folder…"].firstMatch
        func chooseFolder() {
            for _ in 0..<3 {
                tap(received, every: 15) { choice.exists }
                sleep(1)
                // A second touch while the menu was still opening has closed it again.
                if choice.exists { break }
            }
            tap(choice) { !choice.exists }
        }
        chooseFolder()
        inFiles(app.buttons["Open"].firstMatch, picture: "97-choose-folder", reopen: chooseFolder)
        // "Done" of the settings lies under "Open", and gets the second touch when a slow dialog closes at that moment.
        sleep(1)
        if !app.buttons["sheet.done"].exists {
            tap(app.buttons["home.settings"]) { app.buttons["sheet.done"].exists }
            reveal("settings.filesFolder")
        }
        XCTAssertTrue(became("label CONTAINS 'iPhone'", received), received.label)
        shot("98-files")
        for setting in ["settings.receiveWifi", "settings.receiveMobile", "settings.clearSensitive", "settings.retentionText",
                        "settings.retentionImages", "settings.linkPreviews", "backup.create"] { reveal(setting) }
        shot("99-settings")

        // A backup of this phone, which goes through the system's dialogs both ways.
        tap(app.buttons["backup.create"]) { app.secureTextFields["backup.password"].exists }
        for field in ["backup.password", "backup.repeat"] {
            app.secureTextFields[field].tap()
            app.secureTextFields[field].typeText("correct horse")
        }
        shot("100-backup")
        app.buttons["backup.save"].tap()
        inFiles(app.buttons.matching(NSPredicate(format: "identifier != 'backup.save' AND label IN {'Save', 'Move'}")).firstMatch, picture: "101-save",
                reopen: { self.app.buttons["backup.save"].tap() })
        XCTAssertTrue(became("label CONTAINS 'Backup saved'", message))
        tap(app.buttons["backup.done"]) { !message.exists }
        reveal("backup.restore").tap()
        inFiles(any.matching(NSPredicate(format: "label BEGINSWITH 'Nearclip 20'")).firstMatch, picture: "102-open", until: { password.exists },
                reopen: { self.reveal("backup.restore").tap() })
        password.tap()
        password.typeText("correct horse")
        app.buttons["restore.unlock"].tap()
        XCTAssertTrue(summary.waitForExistence(timeout: 20))
        shot("103-own-backup")
        close("backup.cancel")
        close("sheet.done")

        // What the computer sends now is in the chosen folder and opens from there.
        send("testWhatIsNewIn17 file")
        for _ in 0..<4 where !app.navigationBars["Transfers"].exists {
            // The system says who pasted what, and for some seconds that lies over the button.
            sleep(6)
            app.buttons["Transfers"].firstMatch.tap()
            sleep(2)
        }
        let saved = app.buttons["transfer.open"].firstMatch
        XCTAssertTrue(saved.waitForExistence(timeout: 30), "the file did not get to the folder")
        shot("104-saved")
        tap(saved) { !(saved.exists && saved.isHittable) }
        sleep(2)
        shot("105-opened")
    }

    /// What is new in 1.8 (DESIGN.md §10), on the app that testOnboardingPairSyncAndSend has paired. When it gets the name of this
    /// test, the peer of tools/acceptance/ios_ci.py sends an account number, and a link with a title, a picture and a keyword.
    func testWhatIsNewIn18() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        // Nearclip closes its connections while it is away. What is sent right after it opens again still goes onto the clipboard of the
        // computer (PROTOCOL.md §6.2), and tools/acceptance/ios_ci.py looks whether it did.
        XCUIDevice.shared.press(.home)
        sleep(12)
        stopWaitingForAnimations()
        send("testWhatIsNewIn18")
        let account = row("110-234-567890"), link = row("Three Days in Lisbon")
        XCTAssertTrue(account.waitForExistence(timeout: 30), "nothing from the peer")
        XCTAssertTrue(link.waitForExistence(timeout: 10), "no title")
        XCTAssertTrue(became("label CONTAINS '#Holidays'", link), link.label)
        shot("110-link")
        choose("View larger", in: link)
        XCTAssertTrue(app.textViews["large.text"].waitForExistence(timeout: 5), "the large view did not open")
        let keywords = app.descendants(matching: .any)["large.keywords"].firstMatch
        XCTAssertTrue(keywords.exists && keywords.label.contains("#Holidays"), keywords.label)
        shot("111-large-link")
        close("large.done")

        // Three keywords: with the button, with a comma, and what is still in the field when the sheet closes. They pin the item.
        choose("Add keywords…", in: account)
        let field = app.textFields["keywords.field"]
        XCTAssertTrue(field.waitForExistence(timeout: 5), "the editor did not open")
        tap(field) { hasCursor(field) }
        field.typeText("Rent")
        app.buttons["keywords.add"].tap()
        XCTAssertTrue(app.buttons["Remove keyword Rent"].waitForExistence(timeout: 5))
        field.typeText("Landlord,Bank")
        XCTAssertTrue(app.buttons["Remove keyword Landlord"].waitForExistence(timeout: 5))
        shot("112-keywords")
        close("sheet.done")
        XCTAssertTrue(became("label CONTAINS '#Rent'", account), account.label)
        sleep(1)
        shot("113-keywords-row")

        // The search finds both by their keywords, and says why.
        let search = app.searchFields.firstMatch
        for _ in 0..<3 where !(search.exists && search.isHittable) { app.swipeDown() }
        tap(search) { hasCursor(search) }
        search.typeText("ban")
        XCTAssertTrue(became("exists == false", link), "the search finds too much")
        XCTAssertTrue(became("label CONTAINS '#Bank'", account), account.label)
        shot("114-search")
        search.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 3) + "holi")
        XCTAssertTrue(link.waitForExistence(timeout: 10), "the keyword of the other device finds nothing")
        XCTAssertTrue(became("exists == false", account), "the search finds too much")
        shot("115-search-link")
    }

    /// What is new in 1.9 (DESIGN.md §11), on the app that testOnboardingPairSyncAndSend has paired. When it gets the name of this test, the peer of
    /// tools/acceptance/ios_ci.py sends twelve numbered texts, a phone number and a link.
    func testWhatIsNewIn19() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        stopWaitingForAnimations()
        // What was just sent can be taken back, here and on the computer. The notice stays for ten seconds, which a slow simulator can need to find it.
        let takeBack = app.buttons["toast.takeBack"].firstMatch
        var isBack = false
        for attempt in ["", " again", " once more"] where !isBack {
            send("Sent by mistake" + attempt)
            let mistake = row("Sent by mistake" + attempt)
            XCTAssertTrue(takeBack.waitForExistence(timeout: 15), "the notice does not offer it")
            guard let place = try? takeBack.snapshot().frame, !place.isEmpty else { continue }
            shot("120-take-back")
            app.coordinate(withNormalizedOffset: .zero).withOffset(CGVector(dx: place.midX, dy: place.midY)).tap()
            isBack = became("exists == false", mistake, timeout: 8)
        }
        XCTAssertTrue(isBack, "it is still there")
        shot("121-taken-back")

        send("testWhatIsNewIn19")
        let number = row("415-555-0199"), link = row("github.com"), last = row("Stop 12 of the tour")

        // Words that mean a kind.
        let search = app.searchFields.firstMatch
        for _ in 0..<3 where !(search.exists && search.isHittable) { app.swipeDown() }
        tap(search) { hasCursor(search) }
        search.typeText("phone number")
        XCTAssertTrue(number.waitForExistence(timeout: 30), "nothing from the peer")
        XCTAssertTrue(became("exists == false", last), "the search finds too much")
        shot("122-search-kind")

        // What was copied around an item that was found, and back.
        search.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 12) + "Stop 6 of")
        let sixth = row("Stop 6 of the tour"), fifth = row("Stop 5 of the tour"), seventh = row("Stop 7 of the tour")
        XCTAssertTrue(sixth.waitForExistence(timeout: 10))
        XCTAssertTrue(became("exists == false", fifth), "the search finds too much")
        choose("Show what was copied around it", in: sixth)
        let back = app.buttons["history.back"].firstMatch
        // A slow simulator takes a while to close the search, and the list moves only after that.
        XCTAssertTrue(fifth.waitForExistence(timeout: 30), "the rest of the history does not show")
        sleep(2)
        XCTAssertTrue(fifth.exists && seventh.exists && sixth.isHittable, "the item is not in the middle")
        shot("123-around")
        for _ in 0..<6 where !(back.exists && back.isHittable) { app.swipeDown() }
        shot("124-around-top")
        tap(back) { !fifth.exists }
        XCTAssertTrue(sixth.waitForExistence(timeout: 5), "the results have not come back")
        // The button that ends the search says "Cancel", "Close" or "close", as the version of iOS has it.
        tap(app.buttons.matching(NSPredicate(format: "label ==[c] 'cancel' OR label ==[c] 'close'")).firstMatch) {
            app.buttons["home.settings"].exists && app.buttons["home.settings"].isHittable
        }

        // A rule for a folder, also for what is there already. The folder is closed, and the link stands at its time.
        tap(app.buttons["home.settings"]) { app.buttons["sheet.done"].exists }
        reveal("nearby.toggle")
        shot("125-nearby")
        reveal("sorting.new").tap()
        let save = app.buttons["sorting.save"].firstMatch
        XCTAssertTrue(save.waitForExistence(timeout: 5), "the editor did not open")
        XCTAssertFalse(save.isEnabled)
        let name = app.textFields["sorting.folderName"].firstMatch
        if !name.waitForExistence(timeout: 2) {
            app.buttons["sorting.folder"].firstMatch.tap()
            let new = app.buttons["New folder…"].firstMatch
            XCTAssertTrue(new.waitForExistence(timeout: 5))
            new.tap()
        }
        tap(name) { hasCursor(name) }
        name.typeText("Code\n")
        app.buttons.matching(NSPredicate(format: "label == 'Links'")).allElementsBoundByIndex.last { $0.isHittable }?.tap()
        let words = app.textFields["sorting.words"].firstMatch
        tap(words) { hasCursor(words) }
        words.typeText("github.com\n")
        XCTAssertTrue(became("isEnabled == true", save), "it cannot be saved")
        shot("126-rule")
        turn(reveal("sorting.existing"), on: true)
        shot("127-rule-existing")
        save.tap()
        XCTAssertTrue(app.buttons["sorting.rule"].firstMatch.waitForExistence(timeout: 10), "the rule is not in the list")
        shot("128-rules")
        close("sheet.done")
        for _ in 0..<3 { app.swipeDown() }
        XCTAssertTrue(app.descendants(matching: .any)["folder.header"].firstMatch.waitForExistence(timeout: 10), "no folder")
        shot("129-folder")
        for _ in 0..<4 where !(link.exists && link.isHittable) { app.swipeUp(velocity: .slow) }
        XCTAssertTrue(became("label CONTAINS 'Code'", link), link.label)
        shot("130-in-closed-folder")
    }

    /// What is new in 1.10 (DESIGN.md §12.4, §12.6), on the app that testOnboardingPairSyncAndSend has paired. When it gets the name of this test, the peer of
    /// tools/acceptance/ios_ci.py sends the account of somebody.
    func testWhatIsNewIn110() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launchEnvironment["NC_PAY"] = "1"
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        stopWaitingForAnimations()
        send("testWhatIsNewIn110")
        let account = row("신한은행 110-234-567890")
        XCTAssertTrue(account.waitForExistence(timeout: 30), "nothing from the peer")
        openMenu(of: account)
        let toss = app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Send money with Toss'")).firstMatch
        XCTAssertTrue(toss.waitForExistence(timeout: 8), "no app to send money with")
        XCTAssertTrue(app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Send money with KakaoPay'")).firstMatch.exists)
        XCTAssertFalse(app.buttons["Select"].exists, "the first level has everything")
        shot("140-menu")
        XCTAssertTrue(openMore(), "no More in the menu")
        XCTAssertTrue(app.buttons["Select"].waitForExistence(timeout: 5))
        sleep(1)
        shot("141-menu-more")
        // Out of the submenu, and out of the menu: beside the title, as the status bar takes no touches for the app.
        for _ in 0..<3 where app.buttons["Select"].exists || toss.exists { app.coordinate(withNormalizedOffset: CGVector(dx: 0.7, dy: 0.17)).tap(); sleep(1) }

        // A simulator has no such app, so the number is on the clipboard and a notice says so.
        func notice(_ text: String) -> XCUIElement { app.descendants(matching: .any).matching(NSPredicate(format: "identifier == 'toast' AND label CONTAINS %@", text)).firstMatch }
        XCTAssertTrue(choose("Send money with Toss", in: account, andSee: notice("The account number is copied")), "nothing says that the number is copied")
        shot("142-not-there")
        // The system would ask before it lets the test read that. Nearclip may paste it, and knows the number as something that it has put there itself.
        app.buttons["send.paste"].tap()
        XCTAssertTrue(notice("Already on your devices").waitForExistence(timeout: 10), "something else is on the clipboard")
    }

    /// A history of some months (DESIGN.md §11.2): nine thousand items come from the peer when the app connects, and the history still opens, finds and scrolls at once.
    func testWithALongHistory() throws {
        executionTimeAllowance = 600
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        stopWaitingForAnimations()
        send("testWithALongHistory")
        let search = app.searchFields.firstMatch
        func find(_ text: String) {
            for _ in 0..<3 where !(search.exists && search.isHittable) { app.swipeDown() }
            tap(search) { hasCursor(search) }
            search.typeText(text)
        }
        func timed(_ what: String, _ most: TimeInterval, _ isDone: () -> Bool, line: UInt = #line) {
            let start = Date(), end = start.addingTimeInterval(60)
            while !isDone(), Date() < end { usleep(50_000) }
            let took = Date().timeIntervalSince(start)
            print(String(format: "  %@: %.2f s", what, took))
            XCTAssertLessThan(took, most, what, line: line)
        }
        find("nine thousand")
        XCTAssertTrue(row("There are nine thousand").waitForExistence(timeout: 60), "nothing from the peer")
        app.terminate()
        app.launch()
        stopWaitingForAnimations()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 20))
        let oldest = row("filled 8999 of 9000")
        find("filled 8999")
        timed("the oldest item is there", 60) { oldest.exists }
        shot("140-long-search")
        search.typeText(String(repeating: XCUIKeyboardKey.delete.rawValue, count: 4) + "4321")
        let middle = row("filled 4321 of 9000")
        timed("another one is found", 8) { middle.exists && !oldest.exists }
        app.terminate()
        app.launch()
        stopWaitingForAnimations()
        let newest = row("filled 0 of 9000")
        timed("the history opens", 15) { app.buttons["home.devices"].exists }
        for _ in 0..<12 where !newest.exists { app.swipeUp() }
        XCTAssertTrue(newest.exists, "the items are not in the list")
        // Beyond the rows that are made at first.
        var last = 0
        for _ in 0..<45 where last < 200 {
            app.swipeUp(velocity: .fast)
            last = max(last, rowLabels().compactMap { $0.hasPrefix("filled ") ? Int($0.dropFirst(7).prefix { $0.isNumber }) : nil }.max() ?? 0)
        }
        print("  scrolled to", last)
        XCTAssertGreaterThanOrEqual(last, 200, "the list does not go on")
        shot("141-long-list")
    }

    /// Exercises the real system share extension, hosted by Safari, against the same paired CLI peer.
    func testShareFromSafari() throws {
        let url = try XCTUnwrap(ProcessInfo.processInfo.environment["NC_SHARE_URL"])
        addUIInterruptionMonitor(withDescription: "share network access") { alert in
            for label in ["Allow", "OK"] where alert.buttons[label].exists { alert.buttons[label].tap(); return true }
            return false
        }
        app.launchArguments = language(); app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        let safari = XCUIApplication(bundleIdentifier: "com.apple.mobilesafari")
        safari.launchArguments = language(); safari.launch(); safari.open(URL(string: url)!)
        tapIfExists(safari.buttons["Continue"], timeout: 2)
        tapIfExists(safari.buttons["Start Browsing"], timeout: 2)
        // A fresh Safari can still be showing its start page while the URL is loading.
        // Its compact toolbar exposes sharing through More; some runtimes label the action Share Tab.
        XCTAssertTrue(safari.webViews.staticTexts["Privacy Policy"].firstMatch.waitForExistence(timeout: 30))
        shot("60a-safari-open")
        let share = safari.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", "Share")).firstMatch
        if !share.waitForExistence(timeout: 3) {
            let more = safari.buttons["More"].firstMatch
            XCTAssertTrue(more.waitForExistence(timeout: 5)); more.tap()
            shot("60b-safari-menu")
            print("Safari menu hierarchy: \(safari.debugDescription)")
        }
        XCTAssertTrue(share.waitForExistence(timeout: 10)); share.tap()
        shot("60-safari-share")
        sendSharedItem(in: safari, kind: "safari")
    }

    /// Exercises URL, plain text and image providers through UIKit's actual extension host.
    func testShareFromNativeHost() throws {
        executionTimeAllowance = 600
        app.launchArguments = language(); app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        let host = XCUIApplication(bundleIdentifier: "studio.ivlis.nearclip.share-harness")
        host.launchArguments = language()
        host.launchEnvironment = ["NC_SHARE_URL": try XCTUnwrap(ProcessInfo.processInfo.environment["NC_SHARE_URL"]),
                                  "NC_SHARE_TEXT": try XCTUnwrap(ProcessInfo.processInfo.environment["NC_SHARE_TEXT"])]
        host.launch()
        for kind in ["url", "text", "image"] {
            let button = host.buttons["host.share." + kind]
            XCTAssertTrue(button.waitForExistence(timeout: 10)); button.tap()
            sendSharedItem(in: host, kind: kind)
        }
    }

    private func sendSharedItem(in host: XCUIApplication, kind: String) {
        print("Share hierarchy: \(host.debugDescription)")
        func visible(_ label: String) -> XCUIElement? {
            host.descendants(matching: .any).matching(NSPredicate(format: "label == %@", label))
                .allElementsBoundByIndex.first { $0.exists && $0.isHittable }
        }
        // The system's sheet takes its time on a busy machine.
        XCTAssertTrue(host.collectionViews["activityCollectionView"].waitForExistence(timeout: 60), "no share sheet for " + kind)
        var opened = false
        for _ in 0..<5 {
            if let nearclip = visible("Nearclip") { nearclip.tap(); opened = true; break }
            if let more = visible("More") { more.tap(); continue }
            let apps = host.collectionViews.firstMatch
            if apps.exists { apps.swipeLeft() } else { host.swipeUp() }
        }
        XCTAssertTrue(opened, "Nearclip activity missing for " + kind)
        let destination = host.staticTexts["CI Windows PC"].firstMatch
        let hasDestination = destination.waitForExistence(timeout: 20)
        if !hasDestination { print("Extension hierarchy after launch: \(host.debugDescription)") }
        XCTAssertTrue(hasDestination); shot("61-" + kind + "-destination"); destination.tap()
        let gone = XCTNSPredicateExpectation(predicate: NSPredicate(format: "exists == false"), object: destination)
        XCTAssertEqual(XCTWaiter().wait(for: [gone], timeout: 25), .completed)
        shot("62-" + kind + "-finished")
    }

    /// Cross-device acceptance on an onboarded app: joins the group of NC_PAIR_LINK first when it is set, expects the
    /// clips named in NC_EXPECT (comma separated) to arrive through catch-up, then sends NC_SEND_TEXT with the system
    /// Paste button.
    func testReceiveThenSend() throws {
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        if let link = ProcessInfo.processInfo.environment["NC_PAIR_LINK"] {
            openPairingLink(link, includeHistory: true)
            XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
            app.buttons["join.done"].tap()
            tapIfExists(app.buttons["sheet.done"])
        }
        for expected in (ProcessInfo.processInfo.environment["NC_EXPECT"] ?? "").split(separator: ",").map(String.init) where !expected.isEmpty {
            let row = app.buttons.matching(NSPredicate(format: "label CONTAINS %@", expected)).firstMatch
            XCTAssertTrue(row.waitForExistence(timeout: 20), "missing clip: \(expected)")
        }
        shot("30-received")
        UIPasteboard.general.string = ProcessInfo.processInfo.environment["NC_SEND_TEXT"] ?? "FINAL from iPhone"
        app.activate()
        let paste = app.buttons["send.paste"]
        XCTAssertTrue(paste.waitForExistence(timeout: 5))
        paste.tap()
        XCTAssertTrue(app.staticTexts["toast"].waitForExistence(timeout: 8) || app.otherElements["toast"].waitForExistence(timeout: 2))
        sleep(1)
        shot("31-sent")
    }

    /// A large image from another device (PROTOCOL.md §6.6), driven by apple/tools/ios_transfer.py: pairs through
    /// NC_PAIR_LINK, then the peer announces an image and sends it slowly. The card above the send bar shows
    /// "Receiving an image from …" (first "Preparing…", then "3.1 / 10.6 MB"), then "Copied from …" takes its place.
    func testIncomingImageProgress() throws {
        let link = try XCTUnwrap(ProcessInfo.processInfo.environment["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
        app.launchArguments = language()
        app.launch()
        if app.buttons["onboarding.next"].waitForExistence(timeout: 4) {
            app.buttons["onboarding.next"].tap()
            app.buttons["onboarding.next"].tap()
            app.tap()
            app.buttons["onboarding.next"].tap()
            if app.buttons["onboarding.later"].waitForExistence(timeout: 5) { app.buttons["onboarding.later"].tap() }
        }
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        openPairingLink(link)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        app.buttons["join.done"].tap()
        tapIfExists(app.buttons["sheet.done"])

        let card = app.descendants(matching: .any)["transfer"]
        XCTAssertTrue(card.waitForExistence(timeout: 60), "no card for the announced image")
        shot("40-transfer-preparing")
        let sized = XCTNSPredicateExpectation(predicate: NSPredicate(format: "label CONTAINS ' MB'"), object: card)
        XCTAssertEqual(XCTWaiter().wait(for: [sized], timeout: 30), .completed, "no progress: \(card.label)")
        sleep(3)
        shot("41-transfer-receiving")
        let gone = XCTNSPredicateExpectation(predicate: NSPredicate(format: "exists == false"), object: card)
        XCTAssertEqual(XCTWaiter().wait(for: [gone], timeout: 60), .completed, "the card did not go away")
        let toast = app.descendants(matching: .any)["toast"]
        XCTAssertTrue(toast.waitForExistence(timeout: 3), "no toast when the image came in")
        shot("42-transfer-copied")
        XCTAssertTrue(app.buttons.matching(identifier: "clip.row").firstMatch.exists)
    }

    /// A verification code from another device (PROTOCOL.md §6.7), driven by apple/tools/ios_code.py: pairs through
    /// NC_PAIR_LINK, then the peer sends two codes. The banner asks "Copy it?" with the code in large digits and
    /// nothing is copied on its own; Copy puts it on the clipboard ("Copied"); the second code goes away with Not Now.
    /// Then Settings › Verification codes shows the Shortcuts guide.
    func testCodeOffer() throws {
        let link = try XCTUnwrap(ProcessInfo.processInfo.environment["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
        app.launchArguments = language()
        app.launch()
        if app.buttons["onboarding.next"].waitForExistence(timeout: 4) {
            app.buttons["onboarding.next"].tap()
            app.buttons["onboarding.next"].tap()
            app.tap()
            app.buttons["onboarding.next"].tap()
            if app.buttons["onboarding.later"].waitForExistence(timeout: 5) { app.buttons["onboarding.later"].tap() }
        }
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        openPairingLink(link)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        app.buttons["join.done"].tap()
        tapIfExists(app.buttons["sheet.done"])

        let banner = app.descendants(matching: .any)["codeOffer"]
        XCTAssertTrue(banner.waitForExistence(timeout: 60), "no banner for the code")
        let toast = app.descendants(matching: .any)["toast"]
        XCTAssertFalse(toast.exists, "the code was copied on its own")
        sleep(1)
        shot("50-code-offer")
        app.buttons["codeOffer.copy"].tap()
        XCTAssertTrue(toast.waitForExistence(timeout: 3), "no Copied after Copy")
        shot("51-code-copied")
        let gone = XCTNSPredicateExpectation(predicate: NSPredicate(format: "exists == false"), object: banner)
        XCTAssertEqual(XCTWaiter().wait(for: [gone], timeout: 5), .completed, "the banner stayed after Copy")

        XCTAssertTrue(banner.waitForExistence(timeout: 40), "no banner for the second code")
        app.buttons["codeOffer.dismiss"].tap()
        let gone2 = XCTNSPredicateExpectation(predicate: NSPredicate(format: "exists == false"), object: banner)
        XCTAssertEqual(XCTWaiter().wait(for: [gone2], timeout: 5), .completed, "the banner stayed after Not Now")

        app.buttons["home.settings"].tap()
        let guide = app.buttons["codes.guide"]
        for _ in 0..<4 where !guide.isHittable { app.swipeUp() }
        shot("52-settings-codes")
        guide.tap()
        XCTAssertTrue(app.staticTexts["codes.guide.title"].waitForExistence(timeout: 5))
        shot("53-codes-guide")
    }

    /// "Send Verification Code" (SendCodeIntent) as a Shortcuts automation runs it, through the Debug-only
    /// nearclip://debug-send-code link; driven by apple/tools/ios_code.py --intent, whose peer checks that just the
    /// code arrives, marked as a code, and that a message without a code sends nothing.
    func testSendCodeIntent() throws {
        let link = try XCTUnwrap(ProcessInfo.processInfo.environment["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
        app.launchArguments = language()
        app.launch()
        if app.buttons["onboarding.next"].waitForExistence(timeout: 4) {
            app.buttons["onboarding.next"].tap()
            app.buttons["onboarding.next"].tap()
            app.tap()
            app.buttons["onboarding.next"].tap()
            if app.buttons["onboarding.later"].waitForExistence(timeout: 5) { app.buttons["onboarding.later"].tap() }
        }
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        openPairingLink(link)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        app.buttons["join.done"].tap()
        tapIfExists(app.buttons["sheet.done"])
        sleep(4)
        for message in ["[카카오] 인증번호는 482915입니다. 타인에게 절대 알려주지 마세요.", "내일 3시에 회의실에서 봬요"] {
            var c = URLComponents(string: "nearclip://debug-send-code")!
            c.queryItems = [URLQueryItem(name: "message", value: message)]
            app.open(c.url!)
            sleep(8)
        }
    }

    /// Needs an already onboarded app (run after testOnboardingPairSyncAndSend).
    func testSheetsOpenFromHome() throws {
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        app.buttons["home.devices"].tap()
        XCTAssertTrue(app.collectionViews["devices.list"].waitForExistence(timeout: 5), "Devices page did not open")
        shot("20-devices")
        app.navigationBars.buttons.element(boundBy: 0).tap()
        app.buttons["home.settings"].tap()
        XCTAssertTrue(app.buttons["sheet.done"].waitForExistence(timeout: 5), "Settings sheet did not open")
        shot("21-settings")
        app.buttons["sheet.done"].tap()
        app.buttons["home.addDevice"].tap()
        XCTAssertTrue(app.buttons["sheet.done"].waitForExistence(timeout: 5), "Add Device sheet did not open")
        sleep(2)
        shot("22-add-device")
    }

    /// History additions of 1.4 (DESIGN.md §7, PROTOCOL.md §12), driven by apple/tools/ios_history14.py: pairs through
    /// NC_PAIR_LINK; the peer saves a snippet and sends a card number, a formatted text and a copied batch of two files.
    /// The card number is masked until Show; New snippet saves a pinned snippet; on a phone the batch waits in
    /// Transfers as one row with Receive and Decline; Settings has the new sections.
    func testHistoryAdditions() throws {
        let link = try XCTUnwrap(ProcessInfo.processInfo.environment["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
        let ko = (ProcessInfo.processInfo.environment["NC_LANG"] ?? "en") == "ko"
        app.launchArguments = language()
        app.launch()
        if app.buttons["onboarding.next"].waitForExistence(timeout: 4) {
            app.buttons["onboarding.next"].tap()
            app.buttons["onboarding.next"].tap()
            app.tap()
            app.buttons["onboarding.next"].tap()
            if app.buttons["onboarding.later"].waitForExistence(timeout: 5) { app.buttons["onboarding.later"].tap() }
        }
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        openPairingLink(link)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        app.buttons["join.done"].tap()
        tapIfExists(app.buttons["sheet.done"])

        let rows = app.buttons.matching(identifier: "clip.row")
        func row(_ text: String) -> XCUIElement { rows.matching(NSPredicate(format: "label CONTAINS %@", text)).firstMatch }
        let masked = row(ko ? "카드 번호 •••• 4242" : "Card number •••• 4242")
        XCTAssertTrue(masked.waitForExistence(timeout: 60), "no masked card number")
        XCTAssertFalse(masked.label.contains("4242 4242"), "the card number shows unmasked")
        XCTAssertTrue(masked.label.contains(ko ? "뒤 지워져요" : "Deleted in"), "no countdown: \(masked.label)")
        XCTAssertTrue(row("Office").waitForExistence(timeout: 20), "no snippet")
        XCTAssertTrue(row(ko ? "문구" : "Snippet").exists, "no snippet tag")
        XCTAssertTrue(row("Formatted hello").waitForExistence(timeout: 20))
        sleep(1)
        shot("70-history")

        masked.press(forDuration: 1.2)
        let show = app.buttons[ko ? "보기" : "Show"]
        XCTAssertTrue(show.waitForExistence(timeout: 5), "no Show")
        show.tap()
        XCTAssertTrue(row("4242 4242 4242 4242").waitForExistence(timeout: 5), "Show did not reveal it")
        shot("71-revealed")

        let newSnippet = app.buttons["history.newSnippet"].firstMatch
        XCTAssertTrue(newSnippet.waitForExistence(timeout: 5), "no New snippet")
        newSnippet.tap()
        let editor = app.textViews["snippet.text"]
        XCTAssertTrue(editor.waitForExistence(timeout: 5))
        tap(editor) { hasCursor(editor) }
        editor.typeText("See you at 7")
        shot("72-new-snippet")
        app.buttons["snippet.save"].tap()
        XCTAssertTrue(row("See you at 7").waitForExistence(timeout: 5), "the new snippet is not in history")
        sleep(1)
        shot("73-snippet-saved")

        app.buttons[ko ? "전송" : "Transfers"].firstMatch.tap()
        let receive = app.buttons["batch.receive"]
        XCTAssertTrue(receive.waitForExistence(timeout: 30), "no copied batch waiting")
        XCTAssertTrue(app.descendants(matching: .any).matching(NSPredicate(format: "label CONTAINS %@",
                      ko ? "에서 복사한 파일 2개" : "2 files copied on")).firstMatch.exists)
        shot("74-batch-waiting")
        receive.tap()
        XCTAssertTrue(app.staticTexts[ko ? "받은 파일" : "Received files"].waitForExistence(timeout: 30), "the batch did not arrive")
        sleep(1)
        shot("75-batch-received")
        app.buttons[ko ? "완료" : "Done"].firstMatch.tap()

        app.buttons["home.settings"].tap()
        XCTAssertTrue(app.switches["settings.detectSensitive"].waitForExistence(timeout: 5))
        XCTAssertTrue(app.switches["settings.receiveCopiedFiles"].exists)
        XCTAssertEqual(app.switches["settings.receiveCopiedFiles"].value as? String, "0", "phones receive copied files on request")
        shot("76-settings")
        let deleteFiles = app.buttons["storage.deleteFiles"]
        for _ in 0..<6 where !(deleteFiles.exists && deleteFiles.isHittable) { app.swipeUp() }
        XCTAssertTrue(deleteFiles.isEnabled, "received files are not counted")
        shot("77-settings-storage")
    }

    /// App lock (DESIGN.md §7.3) on an onboarded app (run after testHistoryAdditions): turned on in Settings, the app
    /// opens behind the lock screen, which covers sheets too.
    func testAppLock() throws {
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.settings"].waitForExistence(timeout: 10))
        app.buttons["home.settings"].tap()
        let lock = app.switches["settings.appLock"]
        XCTAssertTrue(lock.waitForExistence(timeout: 5))
        guard lock.isEnabled else {
            shot("80-app-lock-unavailable")
            throw XCTSkip("no passcode or biometrics on this simulator")
        }
        if (lock.value as? String) != "1" { lock.switches.firstMatch.exists ? lock.switches.firstMatch.tap() : lock.tap() }
        XCTAssertTrue(app.buttons["settings.lockAfter"].waitForExistence(timeout: 5) || app.otherElements["settings.lockAfter"].exists)
        shot("80-app-lock-on")
        app.terminate()
        app.launch()
        let screen = app.descendants(matching: .any)["lock.screen"]
        XCTAssertTrue(screen.waitForExistence(timeout: 10), "no lock screen")
        XCTAssertFalse(app.buttons.matching(identifier: "clip.row").firstMatch.isHittable, "history shows while locked")
        sleep(2)
        shot("81-locked")
    }

    /// Settings › About › Open-source licenses: the embedded Tailscale node's components and one full license text.
    /// Needs an already onboarded app.
    func testOpenSourceLicenses() throws {
        app.launchArguments = language()
        app.launch()
        XCTAssertTrue(app.buttons["home.settings"].waitForExistence(timeout: 10))
        app.buttons["home.settings"].tap()
        let link = app.buttons["about.licenses"]
        XCTAssertTrue(app.buttons["sheet.done"].waitForExistence(timeout: 5), "Settings sheet did not open")
        for _ in 0..<8 where !(link.exists && link.isHittable) { app.swipeUp() } // the list is lazy
        XCTAssertTrue(link.waitForExistence(timeout: 5))
        link.tap()
        let any = app.descendants(matching: .any)
        XCTAssertTrue(any.matching(NSPredicate(format: "label CONTAINS %@", "Tailscale (tsnet)")).firstMatch.waitForExistence(timeout: 5))
        shot("50-licenses")
        let row = app.buttons.matching(NSPredicate(format: "label BEGINSWITH %@", "tailscale.com ")).firstMatch
        for _ in 0..<12 where !(row.exists && row.isHittable) { app.swipeUp() }
        row.tap()
        XCTAssertTrue(any.matching(NSPredicate(format: "label CONTAINS %@", "Tailscale Inc")).firstMatch.waitForExistence(timeout: 5))
        shot("51-license-text")
    }

    /// Remote connection (PROTOCOL.md §10) against a test control server: pair through NC_PAIR_LINK, turn on
    /// "Sync across networks", wait until the peer is reached through the tailnet (apple/tools/ios_remote.py makes
    /// the peer LAN-unreachable), then expect NC_EXPECT to arrive. Pass NC_TAILNET_CONTROL to the app.
    func testRemoteConnection() throws {
        let env = ProcessInfo.processInfo.environment
        let link = try XCTUnwrap(env["NC_PAIR_LINK"], "set TEST_RUNNER_NC_PAIR_LINK")
        addUIInterruptionMonitor(withDescription: "system alerts") { alert in
            for label in ["Allow", "허용", "OK", "확인", "Open", "열기"] where alert.buttons[label].exists {
                alert.buttons[label].tap()
                return true
            }
            return false
        }
        app.launchArguments = language()
        app.launchEnvironment["NC_TAILNET_CONTROL"] = env["NC_TAILNET_CONTROL"]
        app.launch()
        let next = app.buttons["onboarding.next"]
        if next.waitForExistence(timeout: 6) {
            next.tap()
            if next.waitForExistence(timeout: 3) { next.tap() }
            app.tap()
            if next.waitForExistence(timeout: 3) { next.tap() }
            tapIfExists(app.buttons["onboarding.later"], timeout: 5)
        }
        XCTAssertTrue(app.buttons["home.settings"].waitForExistence(timeout: 10))
        openPairingLink(link)
        XCTAssertTrue(app.staticTexts["join.success"].waitForExistence(timeout: 30))
        app.buttons["join.done"].tap()
        tapIfExists(app.buttons["sheet.done"])

        app.buttons["home.settings"].tap()
        let toggle = app.switches["remote.toggle"]
        XCTAssertTrue(toggle.waitForExistence(timeout: 5))
        if (toggle.value as? String) != "1" {
            let knob = toggle.switches.firstMatch
            if knob.exists { knob.tap() } else { toggle.tap() }
        }
        let running = app.descendants(matching: .any)
            .matching(NSPredicate(format: "label CONTAINS %@ OR label CONTAINS %@", "On ·", "켜짐 ·")).firstMatch
        XCTAssertTrue(running.waitForExistence(timeout: 60), "remote connection did not come up")
        sleep(1)
        shot("40-remote-on")
        app.buttons["sheet.done"].tap()

        app.buttons["home.devices"].tap()
        XCTAssertTrue(app.collectionViews["devices.list"].waitForExistence(timeout: 5))
        let remote = app.staticTexts
            .matching(NSPredicate(format: "label CONTAINS %@ OR label CONTAINS %@", "Connected · Remote", "연결됨 · 원격")).firstMatch
        XCTAssertTrue(remote.waitForExistence(timeout: 120), "peer never connected through the tailnet")
        sleep(1)
        shot("41-devices-remote")
        app.navigationBars.buttons.element(boundBy: 0).tap()
        for expected in (env["NC_EXPECT"] ?? "").split(separator: ",").map(String.init) where !expected.isEmpty {
            let row = app.buttons.matching(NSPredicate(format: "label CONTAINS %@", expected)).firstMatch
            XCTAssertTrue(row.waitForExistence(timeout: 60), "missing clip: \(expected)")
        }
        sleep(1)
        shot("42-home-remote-clip")

        // iOS: the short share-extension grace period ends and the embedded node stops; a fresh one
        // starts when the app is active again (tailscale/tailscale#20060). The remote session must come back.
        XCUIDevice.shared.press(.home)
        sleep(14)
        app.activate()
        XCTAssertTrue(app.buttons["home.devices"].waitForExistence(timeout: 10))
        app.buttons["home.devices"].tap()
        let again = app.staticTexts
            .matching(NSPredicate(format: "label CONTAINS %@ OR label CONTAINS %@", "Connected · Remote", "연결됨 · 원격")).firstMatch
        XCTAssertTrue(again.waitForExistence(timeout: 60), "remote session did not come back after the background pause")
        sleep(1)
        shot("43-devices-remote-after-background")
    }
}

