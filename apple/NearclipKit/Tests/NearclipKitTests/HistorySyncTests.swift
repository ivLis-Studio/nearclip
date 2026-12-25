import XCTest
@testable import NearclipKit

/// Real time plus jumps, shared by the nodes of a test (PROTOCOL.md §12 compares elapsed times).
final class FakeClock: @unchecked Sendable {
    private let lock = NSLock()
    private var offset: Int64 = 0
    var now: Int64 { lock.lock(); defer { lock.unlock() }; return nowMs() + offset }
    func advance(_ ms: Int64) { lock.lock(); offset += ms; lock.unlock() }
}

extension Peer {
    /// The listener port once it is up (does not consume events).
    var listening: UInt16 {
        let deadline = Date().addingTimeInterval(10)
        while Date() < deadline {
            let p = node.snapshot().port
            if p > 0 { return p }
            Thread.sleep(forTimeInterval: 0.02)
        }
        XCTFail("\(name): no listener")
        return 0
    }

    func clip(_ id: String) -> StoredClip? { node.snapshot().history.first { $0.id == id } }

    func waitUntil(_ what: String, timeout: TimeInterval = 15, _ condition: () -> Bool) {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if condition() { return }
            Thread.sleep(forTimeInterval: 0.03)
        }
        XCTFail("\(name): timed out waiting until \(what)")
    }

    /// Syncing paused: every session closes, as when the device is away.
    func goOffline(from other: Peer) {
        other.mark()
        node.setPaused(true)
        other.wait("\(name) away") { if case .peerDown(let id) = $0, id == self.node.deviceId { return true }; return nil }
    }

    func comeBack(to other: Peer) {
        mark(); other.mark()
        node.setPaused(false)
        node.connect(host: "127.0.0.1", port: other.listening)
        wait("\(other.name) back") { if case .peerUp(let m, _) = $0, m.id == other.node.deviceId { return true }; return nil }
        other.wait("\(name) back") { if case .peerUp(let m, _) = $0, m.id == self.node.deviceId { return true }; return nil }
    }
}

/// PROTOCOL.md §12 between real nodes over loopback.
final class HistorySyncTests: PeerTestCase {
    // MARK: §6.2 What was copied before the other device was there

    func testWhatWasJustCopiedStillReachesTheClipboard() throws {
        let clock = FakeClock()
        let a = try peer("Phone", clock: clock) { $0.liveRetry = 60_000 }, b = try peer("Mac", clock: clock)
        pair(a, b)
        func copy(_ text: String, on p: Peer) throws -> StoredClip {
            clock.advance(1_000)
            return try XCTUnwrap(p.node.sendText(text))
        }
        /// Where the Mac puts what the phone copied while its app was not connected.
        func places(_ copied: () throws -> [StoredClip]) throws -> [String] {
            a.goOffline(from: b)
            let clips = try copied()
            clock.advance(500)
            a.comeBack(to: b)
            return clips.compactMap { arrived(b, $0.id) }.map { $0.2 ? "clipboard" : $0.1 ? "nowhere" : "history" }
        }
        XCTAssertEqual(try places { [try copy("first", on: a), try copy("last", on: a)] }, ["history", "clipboard"])
        XCTAssertEqual(try places { [try XCTUnwrap(a.node.sendImage(NCCrypto.random(300_000), mime: "image/png", width: 10, height: 10))] }, ["clipboard"])
        XCTAssertEqual(try places { let clip = try copy("a minute ago", on: a); clock.advance(60_000); return [clip] }, ["history"])
        XCTAssertEqual(try places { let clip = try copy("before something from the history", on: a); clock.advance(1_000); a.node.noteClipboardWritten(); return [clip] }, ["history"])
        // The Mac has a newer copy of its own, and keeps it.
        XCTAssertEqual(try places { let clip = try copy("before the copy on the Mac", on: a); _ = try copy("on the Mac", on: b); return [clip] }, ["nowhere"])
        XCTAssertEqual(try places { [try XCTUnwrap(a.node.saveSnippet("saved, not copied"))] }, ["history"])
    }

    // MARK: §12.2 Clearing history

    func testClearReachesAnOfflinePeerKeepsPinsAndSurvivesRestart() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock), b = try peer("Bravo", clock: clock)
        pair(a, b)
        let kept = try XCTUnwrap(a.node.sendText("pinned before the clear"))
        let gone = try XCTUnwrap(a.node.sendText("cleared everywhere"))
        _ = arrived(b, gone.id)
        a.node.setPinned(true, id: kept.id)
        b.waitUntil("the pin arrived") { b.clip(kept.id)?.pinned == true }

        b.goOffline(from: a)
        clock.advance(1_000)
        let onlyThere = try XCTUnwrap(b.node.sendText("copied while away"))
        let pinnedThere = try XCTUnwrap(b.node.sendText("pinned while away"))
        b.node.setPinned(true, id: pinnedThere.id)
        clock.advance(1_000)
        a.node.clearHistory()
        a.wait("cleared here") { if case .clipsDeleted(let ids) = $0, ids.contains(gone.id) { return true }; return nil }
        XCTAssertNotNil(a.clip(kept.id))
        XCTAssertNotNil(a.node.queue.sync { a.node.store.tombstones[gone.id] })
        try a.restart()
        XCTAssertNotNil(a.node.queue.sync { a.node.clearMarker }, "the marker survives a restart")

        b.comeBack(to: a)
        b.wait("the clip only Bravo had is cleared") { if case .clipsDeleted(let ids) = $0, ids.contains(onlyThere.id) { return true }; return nil }
        b.waitUntil("Bravo's history is cleared") { b.clip(gone.id) == nil && b.clip(onlyThere.id) == nil }
        XCTAssertEqual(b.clip(kept.id)?.pinned, true)
        XCTAssertEqual(b.clip(pinnedThere.id)?.pinned, true)
        XCTAssertNotNil(b.node.queue.sync { b.node.clearMarker })
        // Pinned clips come over in spite of the marker; the cleared one is never requested.
        a.waitUntil("Alpha gets the clip pinned while away") { a.clip(pinnedThere.id)?.pinned == true }
        XCTAssertNil(a.clip(onlyThere.id))
        clock.advance(1_000)
        let after = try XCTUnwrap(b.node.sendText("copied after the clear"))
        XCTAssertEqual(arrived(a, after.id)?.1, true)
    }

    func testClearMarkerFiltersRequestsAndIsDroppedAfterAYearOrOnGroupChange() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock)
        a.node.clearHistory()
        a.node.queue.sync {}
        clock.advance(10)
        let now = clock.now
        let before = newNearclipId(), viaTs = newNearclipId(), newer = newNearclipId()
        a.node.queue.sync {
            XCTAssertFalse(a.node.wants(InvEntry(id: before, ts: now - 5_000, ageMs: 5_000), now: now))
            XCTAssertTrue(a.node.wants(InvEntry(id: before, ts: now - 5_000, ageMs: 5_000, pinned: true, pinTs: 1), now: now))
            XCTAssertFalse(a.node.wants(InvEntry(id: viaTs, ts: now - 60_000), now: now), "without ageMs: min(ts, now)")
            XCTAssertTrue(a.node.wants(InvEntry(id: newer, ts: now - 5_000_000, ageMs: 0), now: now), "elapsed time, not the clock")
        }
        clock.advance(364 * 86_400_000)
        a.node.queue.sync { a.node.prune() }
        XCTAssertNotNil(a.node.queue.sync { a.node.store.state.clear })
        clock.advance(2 * 86_400_000)
        a.node.queue.sync { a.node.prune() }
        XCTAssertNil(a.node.queue.sync { a.node.store.state.clear })
        a.node.clearHistory()
        XCTAssertNotNil(a.node.queue.sync { a.node.store.state.clear })
        a.node.leaveGroup()
        XCTAssertNil(a.node.queue.sync { a.node.store.state.clear })
    }

    func testAClearKeepsAClipPinnedElsewhereWhileTheClearingDeviceWasAway() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock), b = try peer("Bravo", clock: clock)
        pair(a, b)
        let note = try XCTUnwrap(a.node.sendText("pinned on Bravo while Alpha is away"))
        let other = try XCTUnwrap(a.node.sendText("unpinned everywhere"))
        _ = arrived(b, note.id)
        _ = arrived(b, other.id)
        a.goOffline(from: b)
        clock.advance(1_000)
        b.node.setPinned(true, id: note.id)
        b.waitUntil("pinned on Bravo") { b.clip(note.id)?.pinned == true }
        clock.advance(1_000)
        a.node.clearHistory()
        a.waitUntil("cleared on Alpha") { a.clip(note.id) == nil && a.clip(other.id) == nil }
        XCTAssertEqual(a.node.queue.sync { a.node.store.clearTombstones.contains(note.id) }, true)
        a.comeBack(to: b)
        b.waitUntil("Bravo applies the clear") { b.clip(other.id) == nil }
        Thread.sleep(forTimeInterval: 0.5)
        XCTAssertEqual(b.clip(note.id)?.pinned, true, "the clear tombstone stays out of the inventory for a clear1 peer")
    }

    func testInventoryDeletionsKeepPinsFromBeforeTheMarkerButADelMessageDoesNot() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock)
        let pinned = try XCTUnwrap(a.node.sendText("pinned before the marker"))
        a.node.setPinned(true, id: pinned.id)
        a.waitUntil("pinned") { a.clip(pinned.id)?.pinned == true }
        clock.advance(1_000)
        a.node.clearHistory()
        a.node.queue.sync {}
        clock.advance(1_000)
        let newer = try XCTUnwrap(a.node.sendText("copied after the marker"))
        let pinnedNewer = try XCTUnwrap(a.node.sendText("pinned after the marker"))
        a.node.setPinned(true, id: pinnedNewer.id)
        a.waitUntil("pinned") { a.clip(pinnedNewer.id)?.pinned == true }
        // An older version lists its clear tombstones to every peer (§12.2).
        let now = clock.now
        a.node.queue.sync {
            a.node.applyDeletes([IdTs(id: pinned.id, ts: now), IdTs(id: newer.id, ts: now), IdTs(id: pinnedNewer.id, ts: now)],
                                from: nil, fromInventory: true)
        }
        XCTAssertEqual(a.clip(pinned.id)?.pinned, true)
        XCTAssertNil(a.node.queue.sync { a.node.store.tombstones[pinned.id] })
        XCTAssertNil(a.clip(newer.id))
        XCTAssertNil(a.clip(pinnedNewer.id), "a pin newer than the marker is not protected")
        a.node.queue.sync { a.node.applyDeletes([IdTs(id: pinned.id, ts: now)], from: nil) }
        XCTAssertNil(a.clip(pinned.id), "a del message still deletes a pinned clip")
    }

    func testPinsFrom13GetTheOldestPinTimeAndSync() throws {
        let a = try peer("Alpha"), b = try peer("Bravo")
        pair(a, b)
        let old = try XCTUnwrap(a.node.sendText("pinned in 1.3"))
        _ = arrived(b, old.id)
        b.goOffline(from: a)
        a.node.setPinned(true, id: old.id)
        a.waitUntil("pinned") { a.clip(old.id)?.pinned == true }
        // As 1.3 stored it: pinned, with no pin time, and never sent.
        a.node.queue.sync { _ = a.node.store.update(old.id) { $0.pinTs = nil } }
        try a.restart()
        XCTAssertEqual(a.clip(old.id)?.pinTs, 1)
        XCTAssertEqual(a.clip(old.id)?.pinned, true)
        b.comeBack(to: a)
        b.waitUntil("the 1.3 pin reaches Bravo") { b.clip(old.id)?.pinned == true }
        XCTAssertEqual(b.clip(old.id)?.pinTs, 1)
    }

    // MARK: §12.4 Pins and snippets

    func testPinsFollowTheNewestChangeAndCatchUpAfterBeingAway() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock), b = try peer("Bravo", clock: clock)
        pair(a, b)
        let note = try XCTUnwrap(a.node.sendText("pin me"))
        _ = arrived(b, note.id)
        // Pinned while Bravo was away: it catches up from the inventory.
        b.goOffline(from: a)
        clock.advance(1_000)
        a.node.setPinned(true, id: note.id)
        a.waitUntil("pinned here") { a.clip(note.id)?.pinned == true }
        b.comeBack(to: a)
        b.waitUntil("the pin caught up") { b.clip(note.id)?.pinned == true }
        XCTAssertEqual(b.clip(note.id)?.pinTs, a.clip(note.id)?.pinTs)
        // A later change made while away wins over the earlier one.
        b.goOffline(from: a)
        clock.advance(1_000)
        b.node.setPinned(false, id: note.id)
        b.waitUntil("unpinned while away") { b.clip(note.id)?.pinned == false }
        b.comeBack(to: a)
        a.waitUntil("the newer unpin wins") { a.clip(note.id)?.pinned == false }
        XCTAssertEqual(b.clip(note.id)?.pinned, false)
        // Live changes go out at once.
        clock.advance(1_000)
        b.node.setPinned(true, id: note.id)
        a.waitUntil("live pin") { a.clip(note.id)?.pinned == true }
        let sc = try XCTUnwrap(a.clip(note.id))
        let ts = try XCTUnwrap(sc.pinTs)
        var unpinned = sc
        unpinned.pinned = false
        a.node.queue.sync {
            XCTAssertTrue(a.node.pinWins(ts: ts + 1, pinned: false, over: sc))
            XCTAssertFalse(a.node.pinWins(ts: ts, pinned: false, over: sc))
            XCTAssertTrue(a.node.pinWins(ts: ts, pinned: true, over: unpinned), "a tie goes to the pin")
            XCTAssertFalse(a.node.pinWins(ts: ts - 1, pinned: true, over: unpinned))
        }
    }

    func testPinBeforeItsClipAndClipsThatCannotBePinned() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock), b = try peer("Bravo", clock: clock)
        pair(a, b)
        let id = newNearclipId()
        b.node.queue.sync { b.node.applyPin(PinItem(id: id, pinned: true, ts: clock.now), from: nil) }
        XCTAssertEqual(b.node.queue.sync { b.node.store.state.pendingPins?[id]?.pinned }, true)
        _ = try XCTUnwrap(a.node.sendImage(NCCrypto.random(2_000), mime: "image/png", id: id))
        _ = arrived(b, id, "image")
        XCTAssertEqual(b.clip(id)?.pinned, true)
        XCTAssertNil(b.node.queue.sync { b.node.store.state.pendingPins?[id] })

        let code = try XCTUnwrap(a.node.sendText("482915", otp: true))
        let card = try XCTUnwrap(a.node.sendText("4242 4242 4242 4242", detectSensitive: true))
        _ = arrived(b, card.id)
        a.node.setPinned(true, id: code.id)
        a.node.setPinned(true, id: card.id)
        b.node.queue.sync { b.node.applyPin(PinItem(id: card.id, pinned: true, ts: clock.now + 5_000), from: nil) }
        XCTAssertEqual(a.clip(code.id)?.pinned, false)
        XCTAssertEqual(a.clip(card.id)?.pinned, false)
        XCTAssertEqual(b.clip(card.id)?.pinned, false)
        XCTAssertNil(a.clip(card.id)?.pinTs)
    }

    func testSnippetsArePinnedHistoryNeverAppliedNorSensitive() throws {
        let a = try peer("Alpha"), b = try peer("Bravo")
        pair(a, b)
        let order = a.node.queue.sync { a.node.newestLocalTs }
        let snippet = try XCTUnwrap(a.node.saveSnippet("4242 4242 4242 4242"))
        XCTAssertEqual(a.node.queue.sync { a.node.newestLocalTs }, order, "not a clipboard action")
        XCTAssertTrue(snippet.pinned)
        XCTAssertGreaterThan(snippet.pinTs ?? 0, 0)
        XCTAssertNil(snippet.clip.sensitive)
        let got = try XCTUnwrap(arrived(b, snippet.id, "snippet"))
        XCTAssertFalse(got.1, "sent as history")
        XCTAssertFalse(got.2, "never applied")
        XCTAssertTrue(got.0.pinned)
        XCTAssertTrue(got.0.clip.isSnippet)
        XCTAssertNil(got.0.clip.sensitive)
        // Editing deletes it and saves a new one.
        b.mark()
        let edited = try XCTUnwrap(a.node.replaceSnippet(snippet.id, with: "Office: 1 Main St"))
        b.wait("old snippet deleted") { if case .clipsDeleted(let ids) = $0, ids.contains(snippet.id) { return true }; return nil }
        XCTAssertEqual(arrived(b, edited.id, "edited snippet")?.0.pinned, true)
        XCTAssertNil(a.clip(snippet.id))
        XCTAssertNil(a.node.replaceSnippet(edited.id, with: ""))
        XCTAssertNotNil(a.clip(edited.id))
    }

    // MARK: §12.3 Refused delivery

    func testRefusalIsKeptUntilARetryOrAReceipt() throws {
        let a = try peer("Alpha"), b = try peer("Bravo")
        pair(a, b)
        b.node.setPolicy(SyncPolicy(receive: false), for: a.node.deviceId)
        let sent = try XCTUnwrap(a.node.sendText("for Bravo", recipients: [b.node.deviceId], requestReceipt: true))
        a.waitUntil("refused") { a.clip(sent.id)?.refused == "policy" }
        XCTAssertNil(b.clip(sent.id))
        XCTAssertNil(b.node.queue.sync { b.node.store.tombstones[sent.id] }, "the recipient stores nothing")
        try a.restart()
        XCTAssertEqual(a.clip(sent.id)?.refused, "policy")
        a.node.connect(host: "127.0.0.1", port: b.listening)
        a.wait("back") { if case .peerUp(let m, _) = $0, m.id == b.node.deviceId { return true }; return nil }
        XCTAssertTrue(a.node.retryClip(sent.id))
        a.wait("retry clears the reason") { if case .clipUpdated(let sc) = $0, sc.id == sent.id, sc.refused == nil { return true }; return nil }
        a.wait("refused again") { if case .clipUpdated(let sc) = $0, sc.id == sent.id, sc.refused == "policy" { return true }; return nil }
        b.node.setPolicy(SyncPolicy(), for: a.node.deviceId)
        XCTAssertTrue(a.node.retryClip(sent.id))
        a.waitUntil("received") { a.clip(sent.id)?.delivered == true }
        XCTAssertNil(a.clip(sent.id)?.refused)
        // The recipient does not sync images at all.
        b.node.setSyncImages(false)
        let image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(3_000), mime: "image/png", recipients: [b.node.deviceId], requestReceipt: true))
        a.waitUntil("images refused") { a.clip(image.id)?.refused == "images" }
        XCTAssertNil(b.clip(image.id))
    }

    // MARK: §12.5 Formats

    func testFormatsTravelWithTheTextWithinTheirLimits() throws {
        let a = try peer("Alpha"), b = try peer("Bravo")
        pair(a, b)
        let rtf = Data(#"{\rtf1\ansi {\b Hello}}"#.utf8)
        let sent = try XCTUnwrap(a.node.sendText("Hello", html: "<b>Hello</b>", rtf: rtf))
        let got = try XCTUnwrap(arrived(b, sent.id))
        XCTAssertEqual(got.0.clip.html, "<b>Hello</b>")
        XCTAssertEqual(got.0.clip.rtfData, rtf)
        let tooLarge = try XCTUnwrap(a.node.sendText("Plain still syncs", html: String(repeating: "a", count: Wire.maxFormat + 1),
                                                     rtf: Data(count: Wire.maxFormat + 1)))
        XCTAssertNil(tooLarge.clip.html)
        XCTAssertNil(tooLarge.clip.rtf)
        XCTAssertEqual(arrived(b, tooLarge.id)?.0.clip.text, "Plain still syncs")
        let page = "<p>" + String(repeating: "Nearclip ", count: 40_000) + "</p>"
        let large = try XCTUnwrap(a.node.sendText("Page", html: page, rtf: rtf))
        _ = arrived(b, large.id)
        try b.restart()
        let stored = try XCTUnwrap(b.clip(large.id))
        XCTAssertTrue(stored.hasFormats)
        XCTAssertNil(stored.clip.html, "large formats live in a side file")
        XCTAssertEqual(b.node.complete(stored).html, page)
        XCTAssertEqual(b.node.complete(stored).rtfData, rtf)
        XCTAssertEqual(b.clip(sent.id)?.clip.html, "<b>Hello</b>")
        let code = try XCTUnwrap(a.node.sendText("123456", otp: true, html: "<b>123456</b>", rtf: rtf))
        XCTAssertNil(code.clip.html)
        XCTAssertNil(code.clip.rtf)
    }

    /// The pieces of an image that was refused are still on their way when the sender tries again.
    func testWhatIsLeftOfARefusedAttemptDoesNotSpoilTheNextOne() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let data = NCCrypto.random(2 * Wire.chunkSize + 500)
        let image = Clip(id: newNearclipId(), ts: nowMs(), src: a.node.deviceId, kind: "image", mime: "image/png", size: data.count, sha: Hex.encode(NCCrypto.sha256(data)),
                         recipients: [b.node.deviceId], receipt: true)
        func pieces(_ range: Range<Int>) {
            a.node.queue.sync {
                for i in range { a.node.online[b.node.deviceId]?.sendChunk(clipId: image.id, index: UInt32(i), data: data.dropFirst(i * Wire.chunkSize).prefix(Wire.chunkSize)) }
            }
        }
        b.node.setSyncImages(false)
        b.node.queue.sync {}
        send(ClipMsg(live: true, clip: image, ageMs: 0), from: a, to: b)
        pieces(0..<1)
        try settle(a, b)
        b.node.setSyncImages(true)
        b.node.queue.sync {}
        send(ClipMsg(live: true, clip: image, ageMs: 0), from: a, to: b)
        pieces(1..<3)
        pieces(0..<3)
        _ = arrived(b, image.id, "the image")
        XCTAssertEqual(b.node.blobData(for: image.id), data)
    }

    /// An inventory lists up to 700 clips, and one request gets up to 500.
    func testANewDeviceGetsEverythingThatIsListed() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        let snippets = try (0..<450).map { try XCTUnwrap(a.node.saveSnippet("snippet \($0)")).id }, texts = try (0..<200).map { try XCTUnwrap(a.node.sendText("text \($0)")).id }
        pair(a, b)
        b.waitUntil("all of them", timeout: 30) { Set(b.node.snapshot().history.map(\.id)) == Set(snippets + texts) }
        // The other apps ask for all of them in one request.
        b.node.queue.sync { for id in snippets + texts { b.node.store.remove(id) } }
        send(WantMsg(ids: snippets + texts), from: b, to: a)
        b.waitUntil("all of them again", timeout: 30) { Set(b.node.snapshot().history.map(\.id)) == Set(snippets + texts) }
    }

    /// A device that was away asks for everything at once. The pictures are not all taken into memory for that.
    func testManyPicturesGoOneAfterAnother() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        b.goOffline(from: a)
        let size = 1_500_000, ids = try (0..<30).map { _ in try XCTUnwrap(a.node.sendImage(NCCrypto.random(size), mime: "image/png")).id }
        let text = try XCTUnwrap(a.node.sendText("the newest")).id
        let most = Received<Int>(), done = DispatchSemaphore(value: 0)
        Thread.detachNewThread {
            while done.wait(timeout: .now() + 0.002) == .timedOut { most.add(a.node.queue.sync { a.node.online[b.node.deviceId]?.conn.pendingBytes ?? 0 }) }
        }
        b.comeBack(to: a)
        b.waitUntil("all of them", timeout: 60) { (ids + [text]).allSatisfy { b.clip($0) != nil } }
        done.signal()
        XCTAssertEqual(ids.filter { b.node.blobData(for: $0) == a.node.blobData(for: $0) }.count, ids.count)
        XCTAssertLessThan(most.all.max() ?? 0, NearclipNode.maxPendingBytes + size + 100_000)
        a.waitUntil("nothing left to send") { !a.node.hasPendingTransferWork }
    }

    func testMalformedOrOversizedFieldsAreIgnoredAndTheClipKept() throws {
        let json = #"{"id":"3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10","ts":1,"src":"3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b11","kind":"text","text":"x","html":["no"],"rtf":5,"sensitive":true,"snippet":"yes"}"#
        var clip = try JSONDecoder().decode(Clip.self, from: Data(json.utf8))
        XCTAssertEqual(clip.text, "x")
        XCTAssertNil(clip.html); XCTAssertNil(clip.rtf); XCTAssertNil(clip.sensitive); XCTAssertNil(clip.snippet)
        clip.rtf = "!!not base64url!!"
        clip.html = String(repeating: "x", count: Wire.maxFormat + 1)
        clip.sensitive = "passport"
        clip.normalizeExtensions()
        XCTAssertNil(clip.rtf); XCTAssertNil(clip.html)
        XCTAssertEqual(clip.sensitive, "passport", "unknown kinds are kept and masked as generic")
        var image = Clip(id: newNearclipId(), ts: 1, src: newNearclipId(), kind: "image", mime: "image/png", size: 1, sha: String(repeating: "0", count: 64))
        image.sensitive = "card"; image.html = "<b>x</b>"; image.snippet = true
        image.normalizeExtensions()
        XCTAssertNil(image.sensitive); XCTAssertNil(image.html); XCTAssertNil(image.snippet)
        let plain = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(Clip(id: "a", ts: 1, src: "b", kind: "text", text: "t"))) as? [String: Any])
        XCTAssertEqual(Set(plain.keys), ["id", "ts", "src", "kind", "text"])
    }

    // MARK: §12.6 Sensitive text

    func testSensitiveTextIsDeletedEverywhereTenMinutesAfterItsOrderingTime() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock), b = try peer("Bravo", clock: clock)
        pair(a, b)
        let card = try XCTUnwrap(a.node.sendText("카드 4242-4242-4242-4242", detectSensitive: true))
        XCTAssertEqual(card.clip.sensitive, "card")
        XCTAssertNil(try XCTUnwrap(a.node.sendText("4242 4242 4242 4242")).clip.sensitive, "detection off")
        XCTAssertNil(try XCTUnwrap(a.node.sendText("424242", otp: true)).clip.sensitive, "never on codes")
        XCTAssertEqual(arrived(b, card.id)?.0.clip.sensitive, "card")
        clock.advance(SensitiveText.lifetime - 5_000)
        a.node.queue.sync { a.node.prune() }
        b.node.queue.sync { b.node.prune() }
        XCTAssertNotNil(a.clip(card.id))
        XCTAssertNotNil(b.clip(card.id))
        clock.advance(5_000)
        XCTAssertEqual(a.clip(card.id)?.isExpired(at: clock.now), true)
        a.node.queue.sync { a.node.prune() }
        a.wait("deleted here") { if case .clipsDeleted(let ids) = $0, ids.contains(card.id) { return true }; return nil }
        b.wait("deleted there") { if case .clipsDeleted(let ids) = $0, ids.contains(card.id) { return true }; return nil }
        XCTAssertNotNil(a.node.queue.sync { a.node.store.tombstones[card.id] })
        XCTAssertNotNil(b.node.queue.sync { b.node.store.tombstones[card.id] })
        // A device that was away does not catch up on one that expired in the meantime.
        b.goOffline(from: a)
        let token = try XCTUnwrap(a.node.sendText("ghp_" + String(repeating: "a", count: 36), detectSensitive: true))
        XCTAssertEqual(token.clip.sensitive, "token")
        clock.advance(SensitiveText.lifetime)
        b.comeBack(to: a)
        let barrier = try XCTUnwrap(a.node.sendText("barrier"))
        _ = arrived(b, barrier.id)
        XCTAssertNil(b.clip(token.id))
    }

    // MARK: §12.7 Copied files

    func testCopiedFilesArriveAsOneBatch() throws {
        let a = try peer("Mac"), b = try peer("Other Mac")
        pair(a, b)
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-batch-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        let one = dir.appendingPathComponent("Report.pdf"), two = dir.appendingPathComponent("Photos.zip")
        try Data("first file".utf8).write(to: one)
        try NCCrypto.random(1_500_000).write(to: two)

        // Small enough: taken automatically, reported once complete, applied (no clipboard action since).
        let first = try a.node.offerCopiedFiles([one, two])
        XCTAssertEqual(first.ids.count, 2)
        let batch = try XCTUnwrap(b.wait("batch", timeout: 30) { e -> FileBatch? in
            if case .fileBatch(let fb) = e, fb.id == first.batch { return fb }
            return nil
        })
        XCTAssertTrue(batch.apply)
        XCTAssertEqual(batch.from, a.node.deviceId)
        XCTAssertEqual(Set(batch.files.map(\.name)), ["Report.pdf", "Photos.zip"])
        XCTAssertTrue(batch.files.allSatisfy { $0.batchCount == 2 && $0.batchTotal == 1_500_010 })
        for f in batch.files {
            let out = dir.appendingPathComponent("received-" + f.name)
            try b.node.exportReceivedFile(f.id, to: out)
            XCTAssertEqual(try Data(contentsOf: out), try Data(contentsOf: f.name == "Report.pdf" ? one : two))
        }
        a.waitUntil("sent") { a.node.fileTransferList().filter { $0.batch == first.batch }.allSatisfy { $0.status == .completed } }

        // Waiting for the user, who takes the batch as a whole; a clipboard action meanwhile means it is not applied.
        b.node.setAutoReceiveCopiedFiles(false)
        let second = try a.node.offerCopiedFiles([one, two])
        b.waitUntil("offered") { b.node.fileTransferList().filter { $0.batch == second.batch && $0.status == .offered }.count == 2 }
        b.node.noteClipboardWritten()
        let answers = b.node.acceptBatch(second.batch)
        XCTAssertEqual(answers.count, 2)
        XCTAssertTrue(answers.allSatisfy(\.accepted))
        let late = try XCTUnwrap(b.wait("second batch", timeout: 30) { e -> FileBatch? in
            if case .fileBatch(let fb) = e, fb.id == second.batch { return fb }
            return nil
        })
        XCTAssertFalse(late.apply)

        let third = try a.node.offerCopiedFiles([one])
        b.waitUntil("offered") { b.node.fileTransferList().contains { $0.batch == third.batch && $0.status == .offered } }
        b.node.declineBatch(third.batch)
        a.waitUntil("declined") { a.node.fileTransferList().first { $0.batch == third.batch }?.status == .declined }

        // Over 30,000,000 bytes waits even with automatic receiving on; over the batch limits nothing is sent.
        b.node.setAutoReceiveCopiedFiles(true)
        let large = dir.appendingPathComponent("Large.bin")
        XCTAssertTrue(FileManager.default.createFile(atPath: large.path, contents: nil))
        let handle = try FileHandle(forWritingTo: large)
        try handle.truncate(atOffset: 30_000_001)
        try handle.close()
        let fourth = try a.node.offerCopiedFiles([large])
        b.waitUntil("large batch waits") { b.node.fileTransferList().first { $0.batch == fourth.batch }?.status == .offered }
        XCTAssertThrowsError(try a.node.offerCopiedFiles(Array(repeating: one, count: 21)))
    }

    /// §12.7: on a device that asks first, only the newest waiting copy stays, and the older one closes on both ends.
    func testNewerWaitingCopyReplacesOlder() throws {
        let a = try peer("Mac"), b = try peer("iPhone")
        pair(a, b)
        b.node.setAutoReceiveCopiedFiles(false)
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-copies-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        let one = dir.appendingPathComponent("One.txt"), two = dir.appendingPathComponent("Two.txt"), three = dir.appendingPathComponent("Three.txt")
        try Data("one".utf8).write(to: one)
        try Data("two".utf8).write(to: two)
        try Data("three".utf8).write(to: three)
        let first = try a.node.offerCopiedFiles([one, two])
        b.waitUntil("first copy waits") { b.node.fileTransferList().filter { $0.batch == first.batch && $0.status == .offered }.count == 2 }
        let second = try a.node.offerCopiedFiles([three])
        b.waitUntil("second copy waits") { b.node.fileTransferList().contains { $0.batch == second.batch && $0.status == .offered } }
        b.waitUntil("first copy replaced") { b.node.fileTransferList().filter { $0.batch == first.batch }.allSatisfy { $0.status == .declined } }
        a.waitUntil("sender closed the first copy") {
            let files = a.node.fileTransferList().filter { $0.batch == first.batch }
            return files.count == 2 && files.allSatisfy { $0.status == .declined }
        }
        XCTAssertTrue(a.node.fileTransferList().filter { $0.batch == second.batch }.allSatisfy { !$0.terminal })
    }

    /// macOS file URLs carry decomposed Hangul; offers name files composed, as other systems expect.
    func testFileNamesAreComposed() {
        let decomposed = "/tmp/\u{1109}\u{1161}\u{110C}\u{1175}\u{11AB} 1.jpg"
        XCTAssertEqual(Array(FileTransfers.name(decomposed).unicodeScalars), Array("\u{C0AC}\u{C9C4} 1.jpg".unicodeScalars))
        XCTAssertEqual(FileTransfers.name(URL(fileURLWithPath: "/tmp/사진 1.jpg").lastPathComponent).unicodeScalars.count, 8)
    }

    // MARK: §12.8 Pairing again

    func testMembersThatMissedARotationNeedPairingAgain() throws {
        let clock = FakeClock()
        let a = try peer("Alpha", clock: clock, repairGrace: 30_000)
        // Like a version before 1.9, which cannot show who it is (§16.2).
        let c = try peer("Charlie", clock: clock) { $0.comparesHistory = false }
        let b = try peer("Bravo", clock: clock), d = try peer("Delta", clock: clock, repairGrace: 0)
        pair(a, b); pair(a, c); pair(a, d)
        a.mark()
        c.node.stop()
        a.wait("Charlie away") { if case .peerDown(let id) = $0, id == c.node.deviceId { return true }; return nil }
        a.mark(); d.mark()
        a.node.removeMember(b.node.deviceId)
        a.wait("Delta back with the new key") { if case .peerUp(let m, _) = $0, m.id == d.node.deviceId { return true }; return nil }
        XCTAssertEqual(a.node.repairStatus(), [:], "not within the grace period")
        clock.advance(30_000)
        XCTAssertEqual(a.node.repairStatus(), [c.node.deviceId: "rekey"])
        a.node.queue.sync { a.node.updateRepair() }
        a.wait("repair event") { if case .repairChanged(let states) = $0, states[c.node.deviceId] == "rekey" { return true }; return nil }
        XCTAssertEqual(a.node.snapshot().repair[c.node.deviceId], "rekey")
        d.waitUntil("Delta flags Charlie at once") { d.node.repairStatus() == [c.node.deviceId: "rekey"] }
        // Pairing it again clears it.
        try c.restart()
        pair(a, c)
        a.waitUntil("cleared") { a.node.repairStatus().isEmpty }
    }

    // MARK: §12.9 Storage

    func testStorageUsageAndDeletingReceivedFiles() throws {
        let a = try peer("Alpha"), b = try peer("Bravo")
        pair(a, b)
        let image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(4_000), mime: "image/png"))
        _ = arrived(b, image.id, "image")
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-storage-\(UUID().uuidString).bin")
        try NCCrypto.random(10_000).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let id = try a.node.queueFile(file, to: b.node.deviceId)
        b.waitUntil("received") { b.node.fileTransferList().first { $0.id == id }?.inLibrary == true }
        XCTAssertEqual(b.node.storageUsage(), StorageUsage(files: 1, fileBytes: 10_000, images: 1, imageBytes: 4_000))
        XCTAssertEqual(a.node.storageUsage().files, 0, "sent files are not received files")
        XCTAssertEqual(b.node.deleteAllReceivedFiles(), 1)
        XCTAssertEqual(b.node.storageUsage().files, 0)
        XCTAssertEqual(b.node.storageUsage().images, 1)
    }
}
