import XCTest
@testable import NearclipKit

/// PROTOCOL.md §13.4: text recognized in images.
final class ImageTextTests: PeerTestCase {
    private func image(_ p: Peer, recipients: [String]? = nil) throws -> StoredClip {
        try XCTUnwrap(p.node.sendImage(NCCrypto.random(3_000), mime: "image/png", recipients: recipients))
    }

    func testWhatIsStored() {
        func clean(_ text: String) -> String { NearclipNode.cleanImageText(text) }
        XCTAssertEqual(clean("Invoice 2026-113\r\nTotal\r42,000\n"), "Invoice 2026-113\nTotal\n42,000\n")
        XCTAssertEqual(clean(" \n\t\r\n"), "")
        // At most 8,192 bytes, never half a character.
        XCTAssertEqual(clean(String(repeating: "가", count: 5_000)), String(repeating: "가", count: 2_730))
        XCTAssertEqual(clean(String(repeating: "a", count: 8_192)).utf8.count, 8_192)
        XCTAssertEqual(clean(String(repeating: "a", count: 8_191) + "é"), String(repeating: "a", count: 8_191))
        // One sensitive line empties the whole result.
        for secret in ["4242 4242 4242 4242", "900101-1234567", "ghp_" + String(repeating: "a", count: 36), "-----BEGIN PRIVATE KEY-----"] {
            XCTAssertEqual(clean(secret), "")
            XCTAssertEqual(clean("Receipt\n  \(secret)\r\nThank you"), "", secret)
            // Also where the text is too long for the detector as a whole, and in what is cut off or cut in two.
            let filler = String(repeating: "word ", count: 1_600)
            XCTAssertEqual(clean(filler + "\n" + secret + "\n" + filler), "", secret)
            XCTAssertEqual(clean(filler + filler + "\n" + secret), "", secret)
            XCTAssertEqual(clean(String(repeating: "x", count: 8_185) + "\n" + secret), "", secret)
        }
        XCTAssertNotEqual(clean("4242 4242\n4242 4242"), "", "a number does not go on in the next line")
    }

    func testAResultReachesTheOtherDevicesAndStays() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        // The tablet only knows the phone, so everything goes through it.
        pair(b, a); pair(b, c)
        let first = try image(a), second = try image(a)
        _ = arrived(c, second.id)
        XCTAssertNil(c.clip(first.id)?.imageText)
        c.mark()
        a.node.storeImageText("Invoice 2026-113\r\nTotal 42,000원", for: first.id.uppercased())
        let updated = c.wait("text") { e -> StoredClip? in if case .clipUpdated(let sc) = e, sc.id == first.id { return sc }; return nil }
        XCTAssertEqual(updated?.imageText, "Invoice 2026-113\nTotal 42,000원")
        for p in [a, b, c] { XCTAssertEqual(p.clip(first.id)?.imageText, updated?.imageText, p.name) }
        // The first text stays on every device.
        a.node.storeImageText("4242 4242 4242 4242", for: second.id)
        c.waitUntil("nothing usable") { c.clip(second.id)?.imageText == "" }
        c.node.storeImageText("another device read it as well", for: first.id)
        send(ImageTextMsg(items: [ImageTextItem(id: first.id, text: "and sent it")]), from: b, to: a)
        try settle(b, a); try settle(c, b)
        for p in [a, b, c] {
            XCTAssertEqual(p.clip(first.id)?.imageText, updated?.imageText, p.name)
            XCTAssertEqual(p.clip(second.id)?.imageText, "", p.name)
        }
        try c.restart()
        XCTAssertEqual(c.clip(first.id)?.imageText, updated?.imageText, "kept with the history")
        XCTAssertEqual(c.clip(second.id)?.imageText, "")
    }

    /// Another device may read more languages, or read better.
    func testATextTakesThePlaceOfAnEmptyResult() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        pair(b, a); pair(b, c)
        let images = try (0..<3).map { _ in try image(a) }.map(\.id)
        _ = arrived(c, images[2])
        for id in images { a.node.storeImageText("", for: id) }
        c.waitUntil("nothing found") { images.allSatisfy { c.clip($0)?.imageText == "" } }
        c.node.storeImageText("請求書", for: images[0])
        for p in [a, b, c] { p.waitUntil("a text") { p.clip(images[0])?.imageText == "請求書" } }
        // An empty result changes nothing and is not passed on.
        for p in [a, b, c] { p.mark() }
        c.node.storeImageText(" ", for: images[0])
        c.node.storeImageText(" ", for: images[1])
        try settle(c, b); try settle(b, a)
        for p in [a, b, c] {
            XCTAssertEqual(p.count { if case .clipUpdated = $0 { return true }; return false }, 0, p.name)
            XCTAssertEqual(images.map { p.clip($0)?.imageText }, ["請求書", "", ""], p.name)
        }
        // It also reaches a device that was away, whichever of the two has the text.
        a.goOffline(from: b)
        a.node.storeImageText("read on the Mac", for: images[1])
        b.node.storeImageText("read on the phone", for: images[2])
        a.comeBack(to: b)
        for p in [a, b, c] { p.waitUntil("both") { images.map { p.clip($0)?.imageText } == ["請求書", "read on the Mac", "read on the phone"] } }
    }

    func testResultsCatchUp() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let here = try image(a), there = try image(a)
        _ = arrived(b, there.id)
        b.goOffline(from: a)
        // Read on each side while they were apart, and a new image with its text.
        a.node.storeImageText("read on the Mac", for: here.id)
        b.node.storeImageText("read on the phone", for: there.id)
        let new = try image(a)
        a.node.storeImageText("came with its image", for: new.id)
        b.comeBack(to: a)
        for p in [a, b] {
            p.waitUntil("\(p.name) has all three") {
                [here, there, new].map { p.clip($0.id)?.imageText } == ["read on the Mac", "read on the phone", "came with its image"]
            }
        }
    }

    /// A result only goes where its image may go.
    func testResultsFollowTheRecipients() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        pair(a, b); pair(a, c)
        let only = try image(a, recipients: [b.node.deviceId])
        _ = arrived(b, only.id)
        // Even if the tablet had it.
        XCTAssertTrue(c.node.queue.sync { c.node.store.add(only, blob: Data([1])) })
        a.node.storeImageText("for the phone", for: only.id)
        b.waitUntil("text") { b.clip(only.id)?.imageText == "for the phone" }
        try settle(a, c)
        XCTAssertNil(c.clip(only.id)?.imageText)
    }

    func testWhatIsTakenFromOtherDevices() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let old = try image(b)
        pair(a, b)
        let one = try image(a), two = try image(a), many = try image(a)
        let text = try XCTUnwrap(a.node.sendText("not an image"))
        _ = arrived(b, text.id)
        func item(_ id: String, _ text: String) -> ImageTextItem { ImageTextItem(id: id, text: text) }
        send(ImageTextMsg(items: [item(text.id, "x"), item(old.id, "of an earlier group"), item(newNearclipId(), "unknown"), item("../x", "x"),
                                  item(one.id, String(repeating: "a", count: 8_193)), item(two.id, "Card\r\n4242 4242 4242 4242")]), from: a, to: b)
        // More than 50 in one message.
        send(ImageTextMsg(items: (0..<50).map { item(newNearclipId(), "\($0)") } + [item(many.id, "number 51")]), from: a, to: b)
        try settle(a, b)
        XCTAssertNil(b.clip(text.id)?.imageText)
        XCTAssertNil(b.clip(old.id)?.imageText)
        XCTAssertNil(b.clip(one.id)?.imageText, "over the limit")
        XCTAssertNil(b.clip(many.id)?.imageText)
        XCTAssertEqual(b.clip(two.id)?.imageText, "", "sensitive text is not stored even when another device sends it")
    }

    func testTurnedOff() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let one = try image(a), two = try image(a)
        _ = arrived(b, two.id)
        a.node.storeImageText("first", for: one.id)
        b.waitUntil("text") { b.clip(one.id)?.imageText == "first" }
        b.mark()
        b.node.setReadsImageText(false)
        b.wait("deleted here") { if case .clipUpdated(let sc) = $0, sc.id == one.id, sc.imageText == nil { return true }; return nil }
        XCTAssertNil(b.clip(one.id)?.imageText)
        XCTAssertEqual(b.node.imagesWithoutText(limit: 10), [])
        // Neither a result that was still being made here nor one from another device comes in.
        b.node.storeImageText("late", for: two.id)
        a.node.storeImageText("second", for: two.id)
        try settle(a, b)
        XCTAssertNil(b.clip(two.id)?.imageText)
        XCTAssertEqual(a.clip(one.id)?.imageText, "first", "other devices keep theirs")
        func advertised() -> Bool? { a.node.queue.sync { a.node.online[b.node.deviceId]?.supportsImageText } }
        XCTAssertEqual(advertised(), true)
        b.goOffline(from: a); b.comeBack(to: a)
        XCTAssertEqual(advertised(), false, "from the next session on")
        try settle(a, b)
        XCTAssertNil(b.clip(one.id)?.imageText)
        b.node.setReadsImageText(true)
        b.goOffline(from: a); b.comeBack(to: a)
        b.waitUntil("on again: the results come back") { b.clip(one.id)?.imageText == "first" && b.clip(two.id)?.imageText == "second" }
    }

    func testImagesThatStillNeedReading() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock)
        _ = try image(a)
        a.node.leaveGroup()
        XCTAssertEqual(a.node.imagesWithoutText(limit: 10), [], "of an earlier group")
        var images: [StoredClip] = []
        for _ in 0..<4 { clock.advance(1_000); images.append(try image(a)) }
        _ = a.node.sendText("text")
        XCTAssertEqual(a.node.imagesWithoutText(limit: 10).map(\.id), images.reversed().map(\.id), "newest first")
        XCTAssertEqual(a.node.imagesWithoutText(limit: 2).map(\.id), [images[3].id, images[2].id])
        XCTAssertEqual(a.node.imagesWithoutText(limit: 0), [])
        XCTAssertEqual(a.node.imagesWithoutText(limit: -1), [])
        a.node.storeImageText("", for: images[3].id)
        a.node.storeImageText("read", for: images[1].id)
        try FileManager.default.removeItem(at: a.node.store.blobURL(images[0].id))
        XCTAssertEqual(a.node.imagesWithoutText(limit: 10).map(\.id), [images[2].id])
    }

    // MARK: §13.7 {clipboard}

    func testNewestText() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock)
        XCTAssertNil(a.node.newestText())
        _ = a.node.sendText("of an earlier group")
        a.node.leaveGroup()
        XCTAssertNil(a.node.newestText())
        for text in ["older", "newest"] { clock.advance(1_000); _ = a.node.sendText(text) }
        clock.advance(1_000)
        _ = a.node.sendText("4242 4242 4242 4242", detectSensitive: true)
        _ = a.node.sendText("482915", otp: true)
        _ = a.node.saveSnippet("Hello {clipboard}")
        _ = try image(a)
        XCTAssertEqual(a.node.newestText(), "newest")
    }
}
