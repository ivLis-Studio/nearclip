import XCTest
@testable import NearclipKit

/// PROTOCOL.md §15.2 and §15.3 between real nodes: keywords of clips and pictures of links.
final class KeywordTests: PeerTestCase {
    private func item(_ id: String, _ words: [String], _ ts: Int64) -> KeywordItem { KeywordItem(id: id, words: words, ts: ts) }
    private func jpeg(_ size: Int) -> Data { Data([0xFF, 0xD8, 0xFF, 0xE0]) + NCCrypto.random(size - 4) }

    private func text(_ text: String, on a: Peer, and b: Peer) throws -> String {
        let sc = try XCTUnwrap(a.node.sendText(text))
        _ = arrived(b, sc.id)
        return sc.id
    }

    // MARK: Keywords

    func testOfTwoChangesAtTheSameMomentTheGreaterKeyWinsEverywhere() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let id = try text("110-000-000000", on: a, and: b), ts = clock.now
        for (p, other) in [(a, b), (b, a)] {
            send(KeywordMsg(items: [item(id, ["Z", "b"], ts), item(id, ["é"], ts), item(id, ["a", "é"], ts)]), from: other, to: p)
            p.waitUntil("the same keywords") { p.clip(id)?.keywords == ["é"] }
        }
        send(KeywordMsg(items: [item(id, ["z"], ts), item(id, ["older"], ts - 1), item(id, [], ts)]), from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(b.clip(id)?.keywords, ["é"])
        XCTAssertEqual(b.clip(id)?.pinned, false, "only a pin pins it")
        // A change made here comes after it, even if that one is from the future.
        send(KeywordMsg(items: [item(id, ["later"], ts + 5_000_000)]), from: a, to: b)
        b.waitUntil("later") { b.clip(id)?.keywords == ["later"] }
        b.node.setKeywords([id], [])
        b.waitUntil("none") { b.clip(id)?.keywords == nil }
        XCTAssertEqual(b.clip(id)?.keywordsTs, ts + 5_000_001)
        // None loses a tie against any.
        send(KeywordMsg(items: [item(id, ["back"], ts + 5_000_001)]), from: a, to: b)
        b.waitUntil("back") { b.clip(id)?.keywords == ["back"] }
    }

    func testMalformedKeywordsAreIgnored() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let old = try XCTUnwrap(b.node.sendText("of an earlier group"))
        pair(a, b)
        let id = try text("address", on: a, and: b), code = try XCTUnwrap(a.node.sendText("482915", otp: true))
        let card = try XCTUnwrap(a.node.sendText("4242 4242 4242 4242", detectSensitive: true))
        _ = arrived(b, card.id)
        send(KeywordMsg(items: [item(id, ["x"], 0), item(id, ["x"], .max), item(id, ["x"], Wire.maxTime + 1), item("../" + id, ["x"], 5), item(code.id, ["x"], 5), item(card.id, ["x"], 5),
                                item(old.id, ["x"], 5)]), from: a, to: b)
        for bad in [#"{"t":"keywords"}"#, #"{"t":"keywords","items":[{"id":"\#(id)","words":"x","ts":9}]}"#, #"{"t":"keywords","items":[{"id":"\#(id)","words":[7],"ts":9}]}"#,
                    #"{"t":"keywords","items":[{"id":"\#(id)","words":["x"]}]}"#, #"{"t":"keywords","items":[null]}"#] { send(json: bad, from: a, to: b) }
        send(KeywordMsg(items: (0..<200).map { item(newNearclipId(), ["\($0)"], 5) } + [item(id, ["number 201"], 5)]), from: a, to: b)
        try settle(a, b)
        for sc in [id, code.id, card.id, old.id] { XCTAssertNil(b.clip(sc)?.keywordsTs) }
        send(KeywordMsg(items: [item(id, ["# A\u{202E}b\n c ", "a B C", ""] + (0..<20).map { "\($0)" + String(repeating: "x", count: 100) }, Wire.maxTime)]), from: a, to: b)
        b.waitUntil("cleaned") { b.clip(id)?.keywords == ["Ab c", "a B C"] + (0..<6).map { "\($0)" + String(repeating: "x", count: 19) } }
        // The latest moment there is can still be followed by a change here.
        b.node.setKeywords([id], ["mine"])
        b.waitUntil("changed here") { b.clip(id)?.keywords == ["mine"] }
    }

    func testKeywordsThatArriveBeforeTheirClip() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let id = newNearclipId()
        send(KeywordMsg(items: [item(id, ["map"], 7), item(id, ["older"], 6), item(newNearclipId(), ["x"], 7)]), from: a, to: b)
        try settle(a, b)
        try b.restart()
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingKeywords?[id]?.words }, ["map"], "remembered over a restart")
        b.node.connect(host: "127.0.0.1", port: a.listening)
        b.wait("back") { if case .peerUp = $0 { return true }; return nil }
        _ = try XCTUnwrap(a.node.sendImage(NCCrypto.random(2_000), mime: "image/png", id: id))
        _ = arrived(b, id, "image")
        XCTAssertEqual(b.clip(id)?.keywords, ["map"])
        clock.advance(31 * 86_400_000)
        b.node.queue.sync { b.node.prune() }
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingKeywords?.count }, 0)
    }

    func testAnItemWithKeywordsIsKept() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let id = try text("address", on: a, and: b), other = try text("other", on: a, and: b)
        a.node.setKeywords([id.uppercased(), other], ["home"])
        for p in [a, b] { p.waitUntil("pinned") { [id, other].allSatisfy { p.clip($0)?.keywords == ["home"] && p.clip($0)?.pinned == true } } }
        // Nothing changes, so the pin that was taken away stays away.
        a.node.setPinned(false, id: other)
        b.waitUntil("unpinned") { b.clip(other)?.pinned == false }
        XCTAssertEqual(b.clip(other)?.keywords, ["home"])
        a.node.setKeywords([other], ["#home"])
        a.node.setKeywords([id], [])
        b.waitUntil("none") { b.clip(id)?.keywords == nil }
        XCTAssertEqual(b.clip(id)?.pinned, true)
        XCTAssertEqual(b.clip(other)?.pinned, false)
        // An older device gets the pin, and nothing it does not know.
        age(b, for: a) { $0.supportsKeywords = false }
        a.node.setKeywords([id, other], ["work"])
        b.waitUntil("pinned for an older one") { b.clip(other)?.pinned == true }
        XCTAssertEqual(b.clip(other)?.keywords, ["home"])
        clock.advance(40 * 86_400_000)
        a.node.queue.sync { a.node.prune() }
        XCTAssertEqual(Set(a.node.snapshot().history.map(\.id)), [id, other])
    }

    func testSnippetsKeepTheirKeywords() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let first = try XCTUnwrap(a.node.saveSnippet("first", folder: "Replies", keywords: ["thanks", "#Thanks", "bye"]))
        XCTAssertEqual(arrived(b, first.id, "snippet")?.0.keywords, ["thanks", "bye"])
        let second = try XCTUnwrap(a.node.replaceSnippet(first.id, with: "second"))
        XCTAssertEqual(arrived(b, second.id, "edited")?.0.keywords, ["thanks", "bye"])
        XCTAssertNil(a.node.replaceSnippet(second.id, with: "third", keywords: [])?.keywords)
    }

    // MARK: Pictures of links

    func testWhatIsTakenAsAPicture() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let old = try XCTUnwrap(b.node.sendText("https://example.com/earlier"))
        pair(a, b)
        let link = try text("https://example.com/1", on: a, and: b), plain = try text("see https://example.com/1", on: a, and: b)
        let code = try XCTUnwrap(a.node.sendText("https://example.com/3", otp: true)), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(500), mime: "image/png"))
        _ = arrived(b, image.id)
        let good = jpeg(3_000)
        for id in [old.id, plain, code.id, image.id, newNearclipId(), "../../" + link] { send(LinkPictureMsg(id: id, data: Base64URL.encode(good)), from: a, to: b) }
        for data in [nil, "", "no base64!", Base64URL.encode(Data([0x89, 0x50, 0x4E, 0x47])), Base64URL.encode(jpeg(100_001)), String(repeating: "A", count: 3_000_000)] {
            send(LinkPictureMsg(id: link, data: data), from: a, to: b)
        }
        send(json: #"{"t":"linkpic","id":"\#(link)","data":7}"#, from: a, to: b)
        try settle(a, b)
        XCTAssertTrue(b.node.snapshot().history.allSatisfy { $0.linkPicture == nil })
        XCTAssertEqual(pictures(b), [])
        send(LinkPictureMsg(id: link.uppercased(), data: Base64URL.encode(good)), from: a, to: b)
        b.waitUntil("picture") { b.clip(link)?.linkPicture == true }
        send(LinkPictureMsg(id: link, data: Base64URL.encode(jpeg(500))), from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(b.node.linkPicture(for: link), good, "the first one stays")
        // It is stored like the other contents of the history, and goes with its link.
        let file = b.dir.appendingPathComponent("blobs/\(link).pic")
        XCTAssertNil(try Data(contentsOf: file).range(of: good.prefix(64)))
        try Data("left over".utf8).write(to: b.dir.appendingPathComponent("blobs/\(newNearclipId()).pic"))
        try b.restart()
        XCTAssertEqual(b.node.linkPicture(for: link), good)
        XCTAssertEqual(pictures(b), [link + ".pic"])
        b.node.delete(ids: [link])
        b.waitUntil("deleted") { b.clip(link) == nil }
        XCTAssertEqual(pictures(b), [])
        // One that cannot be read is none, and no reason not to start.
        a.node.setLinkPicture(link, good)
        a.waitUntil("picture") { a.clip(link)?.linkPicture == true }
        try Data("NCV1 broken".utf8).write(to: a.dir.appendingPathComponent("blobs/\(link).pic"))
        try a.restart()
        XCTAssertNil(a.node.linkPicture(for: link))
    }

    func testPicturesForADeviceThatWasAway() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let known = try (0..<30).map { try text("https://example.com/\($0)", on: a, and: b) }
        b.goOffline(from: a)
        for id in known { a.node.setLinkPicture(id, jpeg(90_000)) }
        a.node.setLinkPicture(known[0], nil)
        let away = try XCTUnwrap(a.node.sendText("https://example.com/away")), bare = try XCTUnwrap(a.node.sendText("https://example.com/bare"))
        a.node.setLinkPicture(away.id, jpeg(80))
        a.node.setLinkPicture(bare.id, nil)
        b.comeBack(to: a)
        b.waitUntil("all of them", timeout: 30) { (known + [away.id]).allSatisfy { b.node.linkPicture(for: $0) == a.node.linkPicture(for: $0) && b.clip($0)?.linkPicture == true } }
        XCTAssertEqual(a.clip(bare.id)?.linkPicture, false)
        XCTAssertNil(b.clip(bare.id)?.linkPicture, "that a page has none is for each device to find out")
        // Another device can still have one.
        b.node.setLinkPicture(bare.id, jpeg(700))
        a.waitUntil("picture") { a.node.linkPicture(for: bare.id)?.count == 700 }
        // An older device gets nothing it does not know.
        age(b, for: a) { $0.supportsLinkPictures = false }
        let last = try text("https://example.com/last", on: a, and: b)
        a.node.setLinkPicture(last, jpeg(80))
        try settle(a, b)
        XCTAssertNil(b.clip(last)?.linkPicture)
    }

    private func pictures(_ p: Peer) -> [String] {
        p.node.queue.sync {}
        return ((try? FileManager.default.contentsOfDirectory(atPath: p.dir.appendingPathComponent("blobs").path)) ?? []).filter { $0.hasSuffix(".pic") }
    }
}
