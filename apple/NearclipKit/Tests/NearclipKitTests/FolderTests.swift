import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.1, §14.3 and §14.4 between real nodes: the app of a clip, edited snippets, folders and titles.
final class FolderTests: PeerTestCase {
    private func item(_ id: String, _ name: String, _ ts: Int64) -> FolderItem { FolderItem(id: id, name: name, ts: ts) }

    /// A pinned text that both have.
    private func pinned(_ text: String, on a: Peer, and b: Peer) throws -> String {
        let sc = try XCTUnwrap(a.node.sendText(text))
        a.node.setPinned(true, id: sc.id)
        b.waitUntil("pinned") { b.clip(sc.id)?.pinned == true }
        return sc.id
    }

    func testOfTwoChangesAtTheSameMomentTheGreaterNameWinsEverywhere() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let id = try pinned("address", on: a, and: b)
        let ts = clock.now
        // "Z" is before "a", and both are before "é", in bytes. A Swift comparison would order them by language.
        for (p, other) in [(a, b), (b, a)] {
            send(FolderMsg(items: [item(id, "Z", ts), item(id, "é", ts), item(id, "a", ts)]), from: other, to: p)
        }
        for p in [a, b] { p.waitUntil("one folder") { p.clip(id)?.folder == "é" } }
        send(FolderMsg(items: [item(id, "z", ts), item(id, "Older", ts - 1), item(id, "", ts)]), from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(b.clip(id)?.folder, "é")
        // A change made here comes after it, even if that one is from the future.
        send(FolderMsg(items: [item(id, "Later", ts + 5_000_000)]), from: a, to: b)
        b.waitUntil("later") { b.clip(id)?.folder == "Later" }
        b.node.setFolder([id], "")
        b.waitUntil("out of it") { b.clip(id)?.folder == nil }
        XCTAssertEqual(b.clip(id)?.folderTs, ts + 5_000_001)
        // Empty loses a tie against any name.
        send(FolderMsg(items: [item(id, "Back", ts + 5_000_001)]), from: a, to: b)
        b.waitUntil("back") { b.clip(id)?.folder == "Back" }
    }

    func testMalformedFoldersAreIgnored() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let old = try XCTUnwrap(b.node.sendText("of an earlier group"))
        pair(a, b)
        let id = try pinned("address", on: a, and: b)
        let code = try XCTUnwrap(a.node.sendText("482915", otp: true)), card = try XCTUnwrap(a.node.sendText("4242 4242 4242 4242", detectSensitive: true))
        _ = arrived(b, card.id)
        send(FolderMsg(items: [item(id, "x", 0), item(id, "x", -5), item(id, "x", .max), item(id, "x", Wire.maxTime + 1), item("../" + id, "x", 5),
                               item(code.id, "x", 5), item(card.id, "x", 5), item(old.id, "x", 5)]), from: a, to: b)
        for bad in [#"{"t":"folder"}"#, #"{"t":"folder","items":{"id":"\#(id)"}}"#, #"{"t":"folder","items":[{"id":"\#(id)","name":7,"ts":9}]}"#,
                    #"{"t":"folder","items":[{"id":"\#(id)","name":"x"}]}"#, #"{"t":"folder","items":[null]}"#] { send(json: bad, from: a, to: b) }
        // Only the first 200 of a message.
        send(FolderMsg(items: (0..<200).map { item(newNearclipId(), "\($0)", 5) } + [item(id, "number 201", 5)]), from: a, to: b)
        try settle(a, b)
        for sc in [id, code.id, card.id, old.id] { XCTAssertNil(b.clip(sc)?.folderTs) }
        // The latest moment there is can still be followed by a change here.
        send(FolderMsg(items: [item(id, " A\u{202E} name\n" + String(repeating: "x", count: 100), Wire.maxTime)]), from: a, to: b)
        b.waitUntil("cleaned") { b.clip(id)?.folder == "A name " + String(repeating: "x", count: 33) }
        b.node.setFolder([id], "Mine")
        b.waitUntil("changed here") { b.clip(id)?.folder == "Mine" }
        b.node.setPinned(false, id: id)
        send(PinMsg(items: [PinItem(id: id, pinned: true, ts: .max)]), from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(b.clip(id)?.pinned, false)
    }

    func testAFolderThatArrivesBeforeItsClip() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let id = newNearclipId(), never = newNearclipId()
        send(FolderMsg(items: [item(id, "Photos", 7), item(id, "Older", 6), item(never, "x", 7)]), from: a, to: b)
        try settle(a, b)
        try b.restart()
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingFolders?[id]?.name }, "Photos", "remembered over a restart")
        b.node.connect(host: "127.0.0.1", port: a.listening)
        b.wait("back") { if case .peerUp = $0 { return true }; return nil }
        _ = try XCTUnwrap(a.node.sendImage(NCCrypto.random(2_000), mime: "image/png", id: id))
        _ = arrived(b, id, "image")
        XCTAssertEqual(b.clip(id)?.folder, "Photos")
        XCTAssertNil(b.node.queue.sync { b.node.store.state.pendingFolders?[id] })
        clock.advance(31 * 86_400_000)
        b.node.queue.sync { b.node.prune() }
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingFolders?.count }, 0)
        // At most 1,000 of them.
        for start in 0..<6 {
            send(FolderMsg(items: (0..<200).map { item(newNearclipId(), "\(start) \($0)", 5) }), from: a, to: b)
        }
        try settle(a, b)
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingFolders?.count }, 1_000)
    }

    /// One rename of a large folder, and a device that was away.
    func testManyItemsAtOnce() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let ids = try (0..<230).map { try XCTUnwrap(a.node.saveSnippet("snippet \($0)", folder: "Replies")).id }
        b.waitUntil("all in the folder", timeout: 30) { Set(b.node.snapshot().history.filter { $0.folder == "Replies" }.map(\.id)) == Set(ids) }
        a.node.setFolder(ids, "Answers")
        b.waitUntil("renamed", timeout: 30) { b.node.snapshot().history.filter { $0.folder == "Answers" }.count == 230 }
        b.goOffline(from: a)
        a.node.setFolder(ids, "")
        b.comeBack(to: a)
        b.waitUntil("deleted while away", timeout: 30) { b.node.snapshot().history.allSatisfy { $0.folder == nil } }
    }

    func testUnpinningKeepsTheFolderAndClearingForgetsIt() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let id = try pinned("address", on: a, and: b)
        a.node.setFolder([id.uppercased()], "Home")
        b.waitUntil("folder") { b.clip(id)?.folder == "Home" }
        b.node.setPinned(false, id: id)
        a.waitUntil("unpinned") { a.clip(id)?.pinned == false }
        XCTAssertEqual(a.clip(id)?.folder, "Home")
        a.node.setPinned(true, id: id)
        b.waitUntil("pinned again") { b.clip(id)?.pinned == true }
        XCTAssertEqual(b.clip(id)?.folder, "Home")
        // An older device neither gets the folders nor loses anything else.
        age(b, for: a) { $0.supportsFolders = false }
        a.node.setFolder([id], "Work")
        let text = try XCTUnwrap(a.node.saveSnippet("new one", folder: "Work"))
        XCTAssertEqual(arrived(b, text.id, "snippet")?.0.folder, nil)
        XCTAssertEqual(b.clip(id)?.folder, "Home")
    }

    // MARK: §14.1

    func testTheAppGoesOnlyWithOrdinaryCopies() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        func app(_ sc: StoredClip?) throws -> String? {
            let sc = try XCTUnwrap(sc)
            let got = try XCTUnwrap(arrived(b, sc.id)).0.clip.app
            XCTAssertEqual(got, sc.clip.app)
            return got
        }
        XCTAssertEqual(try app(a.node.sendText("text", app: " Safari\n")), "Safari")
        XCTAssertEqual(try app(a.node.sendImage(NCCrypto.random(500), mime: "image/png", app: "Preview")), "Preview")
        XCTAssertNil(try app(a.node.sendText("nothing visible", app: "\u{200B} \u{202E}")))
        XCTAssertNil(try app(a.node.sendText("482915", otp: true, app: "Messages")))
        XCTAssertNil(try app(a.node.sendText("4242 4242 4242 4242", detectSensitive: true, app: "Safari")))
        // An older or broken sender puts it where it does not belong, or something else in it.
        for (extra, want) in [(#""app":"  A\tB ""#, "A B" as String?), (#""app":7"#, nil), (#""app":"Notes","snippet":true"#, nil), (#""app":"Notes","sensitive":"card""#, nil),
                              (#""replaces":"\#(newNearclipId())""#, nil)] {
            let id = newNearclipId()
            send(json: #"{"t":"clip","live":true,"ageMs":0,"clip":{"id":"\#(id)","ts":\#(nowMs()),"src":"\#(a.node.deviceId)","kind":"text","text":"\#(id)",\#(extra)}}"#, from: a, to: b)
            let got = try XCTUnwrap(arrived(b, id)).0.clip
            XCTAssertEqual(got.app, want, extra)
            XCTAssertNil(got.replaces, extra)
        }
    }

    func testAnEditedSnippetNamesTheOldOneAndStaysInItsFolder() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let first = try XCTUnwrap(a.node.saveSnippet("first", folder: "Replies"))
        XCTAssertEqual(arrived(b, first.id, "snippet")?.0.folder, "Replies")
        b.mark()
        let second = try XCTUnwrap(a.node.replaceSnippet(first.id, with: "second"))
        // The new one comes before the old one goes, so that nothing that hangs on it is ever without an item.
        var order: [String] = []
        b.wait("edited") { e -> Bool? in
            if case .clipAdded(let sc, _, _, _) = e, sc.id == second.id { order.append("added") }
            if case .clipsDeleted(let ids) = e, ids.contains(first.id) { return true }
            return nil
        }
        XCTAssertEqual(order.first, "added")
        let got = try XCTUnwrap(b.clip(second.id))
        XCTAssertEqual(got.clip.replaces, first.id)
        XCTAssertEqual(got.folder, "Replies")
        XCTAssertTrue(got.pinned)
        XCTAssertEqual(a.node.replaceSnippet(second.id, with: "third", folder: "Other")?.folder, "Other")
        XCTAssertNil(a.node.replaceSnippet(second.id, with: "gone already"))
    }

    // MARK: §14.4

    func testWhatIsTakenAsATitle() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let old = try XCTUnwrap(b.node.sendText("https://example.com/earlier"))
        pair(a, b)
        let link = try XCTUnwrap(a.node.sendText("https://example.com/1")), other = try XCTUnwrap(a.node.sendText("https://example.com/2"))
        let text = try XCTUnwrap(a.node.sendText("see https://example.com/1")), code = try XCTUnwrap(a.node.sendText("https://example.com/3", otp: true))
        _ = arrived(b, code.id)
        func title(_ id: String, _ title: String) -> TitleItem { TitleItem(id: id, title: title) }
        send(TitleMsg(items: [title(old.id, "x"), title(text.id, "x"), title(code.id, "x"), title(newNearclipId(), "x"), title("nothing", "x"), title(link.id, " \u{200B}\n")]), from: a, to: b)
        send(TitleMsg(items: (0..<50).map { title(newNearclipId(), "\($0)") } + [title(link.id, "number 51")]), from: a, to: b)
        send(json: #"{"t":"title","items":[{"id":"\#(link.id)","title":["x"]}]}"#, from: a, to: b)
        try settle(a, b)
        XCTAssertTrue(b.node.snapshot().history.allSatisfy { $0.title == nil })
        send(TitleMsg(items: [title(link.id.uppercased(), "One\n title"), title(link.id, "Another")]), from: a, to: b)
        b.waitUntil("title") { b.clip(link.id)?.title == "One title" }
        // Only what an older version of this device or another one read first stays, and it reaches a device that connects later.
        a.node.setTitle(other.id, "Two")
        a.node.setTitle(other.id, "Three")
        b.waitUntil("title") { b.clip(other.id)?.title == "Two" }
        let third = try XCTUnwrap(a.node.sendText("https://example.com/4"))
        a.node.setTitle(third.id, "Example.com")
        a.node.queue.sync {}
        XCTAssertNil(a.clip(third.id)?.title)
        try a.restart()
        XCTAssertEqual(a.clip(other.id)?.title, "Two")
        a.node.connect(host: "127.0.0.1", port: b.listening)
        a.waitUntil("the title the phone had") { a.clip(link.id)?.title == "One title" }
    }
}
