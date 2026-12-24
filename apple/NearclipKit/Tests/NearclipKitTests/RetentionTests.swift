import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.1: how long texts and images are kept, and not asking twice for what is too old.
final class RetentionTests: PeerTestCase {
    private let day: Int64 = 86_400_000

    func testTextsAndImagesHaveTheirOwnRetention() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock)
        func copy() throws -> [String] {
            [try XCTUnwrap(a.node.sendText("text \(clock.now)")).id, try XCTUnwrap(a.node.sendImage(NCCrypto.random(500), mime: "image/png")).id]
        }
        let old = try copy()
        clock.advance(2 * day)
        let new = try copy()
        a.node.setRetention(textDays: 7, imageDays: 1)
        a.waitUntil("the old image is gone") { a.clip(old[1]) == nil }
        XCTAssertNotNil(a.clip(old[0])); XCTAssertNotNil(a.clip(new[1]))
        a.node.setPinned(true, id: new[1])
        clock.advance(400 * day)
        a.node.setRetention(textDays: 0, imageDays: 1)
        a.node.queue.sync {}
        XCTAssertEqual(Set(a.node.snapshot().history.map(\.id)), [old[0], new[0], new[1]], "0 keeps them for ever, and pinned ones stay")
        a.node.setRetention(textDays: 1, imageDays: 0)
        a.waitUntil("texts gone") { a.node.snapshot().history.map(\.id) == [new[1]] }
    }

    func testWhatIsAskedFor() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock)
        a.node.setRetention(textDays: 7, imageDays: 1)
        let now = clock.now, days = { (n: Int64) in n * self.day }
        a.node.queue.sync {
            func wants(_ age: Int64, k: String? = nil, new: Bool = true) -> Bool {
                a.node.wants(InvEntry(id: newNearclipId(), ts: now - age, ageMs: age, k: k), now: now, namesImages: new)
            }
            XCTAssertTrue(wants(days(2))); XCTAssertFalse(wants(days(8)))
            XCTAssertFalse(wants(days(2), k: "image")); XCTAssertTrue(wants(days(1) - 5, k: "image"))
            // From an older device it could be either.
            XCTAssertTrue(wants(days(2), new: false)); XCTAssertFalse(wants(days(8), new: false))
            // The elapsed time counts, not the clock of the other device.
            XCTAssertTrue(a.node.wants(InvEntry(id: newNearclipId(), ts: now - days(90), ageMs: 5), now: now, namesImages: true))
            XCTAssertFalse(a.node.wants(InvEntry(id: newNearclipId(), ts: now, ageMs: days(90)), now: now, namesImages: true))
            XCTAssertFalse(a.node.wants(InvEntry(id: newNearclipId(), ts: now, ageMs: .max), now: now, namesImages: true))
            XCTAssertTrue(a.node.wants(InvEntry(id: newNearclipId(), ts: .min, ageMs: .min), now: now, namesImages: true))
            XCTAssertFalse(a.node.wants(InvEntry(id: newNearclipId(), ts: .min), now: now, namesImages: true))
        }
        a.node.setRetention(textDays: 1, imageDays: 0)
        a.node.queue.sync {
            XCTAssertTrue(a.node.wants(InvEntry(id: newNearclipId(), ts: now - days(20)), now: now), "images are kept for ever, and this could be one")
            XCTAssertFalse(a.node.wants(InvEntry(id: newNearclipId(), ts: now - days(20)), now: now, namesImages: true))
        }
    }

    /// An older device does not say what is an image. One that is too old is dropped when it arrives, and not asked for again.
    func testAnImageFromAnOlderDeviceThatIsTooOldIsRefusedOnce() throws {
        let clock = FakeClock()
        let a = try peer("Old Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        b.goOffline(from: a)
        let image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png")), text = try XCTUnwrap(a.node.sendText("text"))
        clock.advance(2 * day)
        b.node.setRetention(textDays: 7, imageDays: 1)
        // What an older device answers when it was asked for both.
        b.comeBack(to: a)
        b.waitUntil("the text") { b.clip(text.id) != nil }
        a.node.queue.sync { a.node.online[b.node.deviceId].map { a.node.sendClip(image.clip, blob: a.node.store.blobData(image.id), live: false, to: $0) } }
        try settle(a, b)
        XCTAssertNil(b.clip(image.id))
        XCTAssertNil(b.node.queue.sync { b.node.store.state.tombstones[image.id] })
        let entry = InvEntry(id: image.id, ts: image.orderingTs, ageMs: clock.now - image.orderingTs)
        b.node.queue.sync {
            XCTAssertFalse(b.node.wants(entry, now: clock.now))
            var pinned = entry
            (pinned.pinned, pinned.pinTs) = (true, 5)
            XCTAssertTrue(b.node.wants(pinned, now: clock.now), "a pinned one is wanted however old it is")
        }
        b.node.setRetention(textDays: 7, imageDays: 7)
        b.node.queue.sync { XCTAssertTrue(b.node.wants(entry, now: clock.now), "another retention is another question") }
        b.goOffline(from: a); b.comeBack(to: a)
        b.waitUntil("the image after all") { b.clip(image.id) != nil }
    }

    func testRefusedClipsDoNotPileUp() throws {
        let a = try peer("Mac")
        a.node.queue.sync {
            for _ in 0..<(NearclipNode.maxDropped + 10) {
                XCTAssertFalse(a.node.keeps(Clip(id: newNearclipId(), ts: 1, src: a.node.deviceId, kind: "text", text: "x"), order: 1, pinned: false, now: nowMs()))
            }
            XCTAssertLessThanOrEqual(a.node.dropped.count, NearclipNode.maxDropped)
        }
    }
}
