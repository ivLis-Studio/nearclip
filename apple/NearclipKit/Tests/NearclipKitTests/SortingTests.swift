import XCTest
@testable import NearclipKit

/// Folders that fill themselves (PROTOCOL.md §16.4) and taking back (§16.8).
final class SortingTests: PeerTestCase {
    private func rules(_ p: Peer) -> [String] { p.node.autoFolders().map(\.folder) }

    func testRulesSortWhatIsCopied() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock), c = try peer("Windows", clock: clock)
        pair(a, b)
        a.node.setAutoFolder(AutoFolder(folder: "Links", at: 1, kinds: [.link]))
        a.node.setAutoFolder(AutoFolder(folder: "Work", at: 2, kinds: [.link], words: ["GitHub"]))
        a.node.setAutoFolder(AutoFolder(folder: "Colors", at: 3, kinds: [.color]))
        a.node.setAutoFolder(AutoFolder(folder: "No condition"))
        b.waitUntil("the rules") { self.rules(b) == ["Links", "Work", "Colors"] }
        func copy(_ text: String, on p: Peer, app: String? = nil) throws -> StoredClip { try XCTUnwrap(p.node.sendText(text, app: app)) }
        for (p, q) in [(a, b), (b, a)] {
            let work = try copy("https://github.com/nearclip?\(p.name)", on: p), link = try copy("https://example.com/\(p.name)", on: p), color = try copy("#4C5BF5", on: p), text = try copy("github.com \(p.name)", on: p)
            XCTAssertEqual([work, link, color, text].map(\.folder), ["Work", "Links", "Colors", nil])
            XCTAssertEqual([work, link, color, text].map(\.pinned), [true, true, true, false])
            _ = arrived(q, text.id)
            XCTAssertEqual([work, link, color, text].map { q.clip($0.id)?.folder }, ["Work", "Links", "Colors", nil])
            XCTAssertEqual([work, link, color, text].map { q.clip($0.id)?.pinned }, [true, true, true, false])
        }
        // A code, a snippet and what somebody sends by hand to one device.
        XCTAssertNil(a.node.sendText("482915", otp: true)?.folder)
        XCTAssertNil(a.node.saveSnippet("https://github.com/snippet")?.folder)
        // One that joins gets them, and everybody hears of a change. The newer one wins.
        pair(b, c)
        c.waitUntil("the rules") { self.rules(c) == ["Links", "Work", "Colors"] }
        var changed = try XCTUnwrap(c.node.autoFolders().last)
        changed.folder = "Palette"
        clock.advance(1_000)
        c.node.setAutoFolder(changed)
        for p in [a, b] { p.waitUntil("changed") { self.rules(p).contains("Palette") } }
        b.node.deleteAutoFolder(changed.id)
        for p in [a, c] { p.waitUntil("deleted") { self.rules(p) == ["Links", "Work"] } }
        try a.restart()
        XCTAssertEqual(rules(a), ["Links", "Work"])
        XCTAssertEqual(a.node.autoFolderItems().count, 3, "the deletion is remembered")
        XCTAssertEqual(try copy("#101114", on: a).folder, nil)
    }

    func testWhatIsKnownLaterCounts() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        a.node.setAutoFolder(AutoFolder(folder: "Receipts", words: ["receipt"]))
        b.waitUntil("the rule") { !self.rules(b).isEmpty }
        let link = try XCTUnwrap(a.node.sendText("https://example.com/1")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(2_000), mime: "image/png")), own = try XCTUnwrap(a.node.sendText("https://example.com/2"))
        _ = arrived(b, own.id)
        a.node.setPinned(true, id: own.id)
        a.node.setTitle(link.id, "Your receipt")
        a.node.setTitle(own.id, "Another receipt")
        a.node.storeImageText("RECEIPT 42,000", for: image.id)
        for p in [a, b] { p.waitUntil("sorted") { p.clip(link.id)?.folder == "Receipts" && p.clip(image.id)?.folder == "Receipts" && p.clip(image.id)?.pinned == true } }
        try settle(a, b)
        XCTAssertNil(b.clip(own.id)?.folder ?? nil, "somebody has decided about this one")
        // Another device does not sort what was copied here.
        let theirs = try XCTUnwrap(a.node.sendText("https://example.com/3"))
        _ = arrived(b, theirs.id)
        b.node.setTitle(theirs.id, "A receipt")
        a.waitUntil("titled") { a.clip(theirs.id)?.title != nil }
        XCTAssertNil(a.clip(theirs.id)?.folder ?? nil)
    }

    func testSortingWhatIsThere() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let links = try (0..<250).map { try XCTUnwrap(a.node.sendText("https://example.com/\($0)")) }, work = try XCTUnwrap(a.node.sendText("https://github.com/a")), moved = links[7]
        a.node.setFolder([moved.id], "Mine")
        a.node.setFolder([moved.id], "")
        let all = AutoFolder(folder: "Links", at: 1, kinds: [.link]), special = AutoFolder(folder: "Work", at: 2, kinds: [.link], words: ["github"])
        a.node.setAutoFolder(all); a.node.setAutoFolder(special)
        let ids = NearclipNode.items(of: a.node.snapshot().history, following: all.id, of: a.node.autoFolders())
        XCTAssertEqual(Set(ids), Set(links.map(\.id)).subtracting([moved.id]), "not the one with a folder of its own, and not the one somebody has moved")
        a.node.sort(ids, into: all)
        b.waitUntil("sorted there too", timeout: 30) { b.node.snapshot().history.filter { $0.folder == "Links" && $0.pinned }.count == 249 }
        XCTAssertNil(a.clip(work.id)?.folder ?? nil)
    }

    func testRulesFromElsewhere() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let id = newNearclipId(), now = nowMs()
        send(json: #"{"t":"autofolders","items":[7,{"id":"x","ts":\#(now),"folder":"a","kinds":["link"]},{"id":"\#(id)","ts":\#(now),"folder":"a"},{"id":"\#(id)","ts":0,"folder":"a","kinds":["link"]},{"id":"\#(id)","ts":9007199254740992,"folder":"a","kinds":["link"]},{"id":"\#(id)","ts":\#(now),"folder":"  Good\n","kinds":["link","video"],"words":["a"]}]}"#, from: a, to: b)
        b.waitUntil("the good one") { self.rules(b) == ["Good"] }
        XCTAssertEqual(b.node.autoFolders().first?.kinds, [.link])
        // At the same moment the greater one counts, wherever it comes from.
        send(json: #"{"t":"autofolders","items":[{"id":"\#(id)","ts":\#(now),"folder":"Best","kinds":["link"]}]}"#, from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(rules(b), ["Good"])
        send(json: #"{"t":"autofolders","items":[{"id":"\#(id)","ts":\#(now),"folder":"Zoo","kinds":["link"]}]}"#, from: a, to: b)
        b.waitUntil("the greater one") { self.rules(b) == ["Zoo"] }
        for start in 0..<3 {
            let many = (0..<150).map { #"{"id":"\#(newNearclipId())","ts":5,"folder":"\#(start) \#($0)","kinds":["link"]}"# }.joined(separator: ",")
            send(json: #"{"t":"autofolders","items":[\#(many)]}"#, from: a, to: b)
        }
        b.waitUntil("as many as there is room for") { self.rules(b).count == NearclipNode.maxAutoFolders }
    }

    // MARK: Taking back (§16.8)

    func testTakingBack() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock), c = try peer("Windows", clock: clock)
        pair(a, b); pair(b, c)
        a.waitUntil("all of them") { a.node.snapshot().members.count == 3 }
        c.goOffline(from: b)
        let wrong = try XCTUnwrap(a.node.sendText("the wrong thing"))
        _ = arrived(b, wrong.id)
        a.node.takeBack(ids: [wrong.id])
        func back(_ p: Peer) -> Bool { p.wait("taken back") { if case .takenBack(let ids) = $0 { return ids }; return nil } == [wrong.id] }
        for p in [a, b] {
            XCTAssertTrue(back(p))
            XCTAssertNil(p.clip(wrong.id))
        }
        // Also on a device that connects later, after a restart in between.
        try b.restart()
        c.node.setPaused(false)
        c.node.connect(host: "127.0.0.1", port: b.listening)
        XCTAssertTrue(back(c))
        // Once is enough, and an ordinary deletion does not touch a clipboard.
        c.mark()
        let plain = try XCTUnwrap(b.node.sendText("plain"))
        _ = arrived(c, plain.id)
        b.node.delete(ids: [plain.id])
        c.wait("deleted") { if case .clipsDeleted(let ids) = $0, ids == [plain.id] { return true }; return nil }
        XCTAssertEqual(c.count { if case .takenBack = $0 { return true }; return false }, 0)
        // It was deleted here already, but a clipboard can still hold it.
        b.node.takeBack(ids: [plain.id])
        c.wait("taken back after it was deleted") { if case .takenBack(let ids) = $0, ids == [plain.id] { return true }; return nil }
        XCTAssertEqual(b.node.queue.sync { b.node.store.backTombstones }, [wrong.id, plain.id])
        clock.advance(366 * 86_400_000)
        b.node.queue.sync { b.node.prune() }
        XCTAssertEqual(b.node.queue.sync { b.node.store.backTombstones }, [])
    }
}
