import XCTest
@testable import NearclipKit

/// PROTOCOL.md §16.3: devices compare all of their history, day by day.
final class DaysTests: PeerTestCase {
    private let day: Int64 = 86_400_000

    private func digest(_ p: Peer) -> String { p.node.historyCount().digest }
    private func same(_ peers: [Peer], _ what: String, timeout: TimeInterval = 60) {
        peers[0].waitUntil(what, timeout: timeout) { Set(peers.map(self.digest)).count == 1 }
    }
    private func keepAll(_ peers: [Peer]) { for p in peers { p.node.setRetention(textDays: 0, imageDays: 0) } }
    /// A device that keeps everything from its first moment, also after a restart.
    private func keeper(_ name: String) throws -> Peer { try peer(name) { $0.retention = (0, 0) } }
    private func pairFresh(_ inviter: Peer, _ joiner: Peer) {
        var invite = inviter.node.createTicket().invite
        invite.hosts = ["127.0.0.1"]
        joiner.node.join(invite: invite, includeHistory: false)
        joiner.wait("joined") { if case .peerUp(let m, _) = $0, m.id == inviter.node.deviceId { return true }; return nil }
    }

    func testANewDeviceGetsAllOfIt() throws {
        let a = try keeper("Mac"), b = try keeper("Phone"), c = try keeper("Windows")
        a.node.fill(3_000, days: 400)
        let picture = try XCTUnwrap(a.node.sendImage(NCCrypto.random(50_000), mime: "image/png"))
        let old = a.node.snapshot().history[2_500]
        a.node.setPinned(true, id: old.id)
        a.node.setFolder([old.id], "Work")
        pair(a, b)
        same([a, b], "all of it")
        b.wait("done") { if case .historyCaughtUp(let id, let added) = $0, id == a.node.deviceId { return added }; return nil }.map { XCTAssertGreaterThan($0, 2_500) }
        let there = try XCTUnwrap(b.clip(old.id))
        XCTAssertEqual(there.clip, old.clip)
        XCTAssertEqual(there.folder, "Work")
        XCTAssertLessThan(abs(there.orderingTs - old.orderingTs), 5_000, "it keeps its place, however old it is")
        XCTAssertNotNil(b.node.blobData(for: picture.id))
        XCTAssertEqual(b.count { if case .clipAdded(_, true, _, _) = $0 { return true }; return false }, 0, "nothing of it is new")
        let added = b.count { if case .clipAdded = $0 { return true }; return false }, batches = b.count { if case .clipsCaughtUp = $0 { return true }; return false }
        XCTAssertLessThanOrEqual(added, 210)
        XCTAssertLessThan(batches, 100, "the app hears about many at once")
        // Of the days nothing is left to do, also after a restart.
        try b.restart()
        b.node.connect(host: "127.0.0.1", port: a.listening)
        b.wait("back") { if case .peerUp = $0 { return true }; return nil }
        try settle(a, b); try settle(b, a)
        XCTAssertNil(b.node.queue.sync { b.node.online[a.node.deviceId]?.catchUp })
        XCTAssertEqual(b.count { if case .clipsCaughtUp = $0 { return true }; return false }, 0)
        // The third one gets it from the phone. What it has goes to the phone, and from there to the first one, which it never meets.
        a.goOffline(from: b)
        pair(b, c)
        same([b, c], "the third one has it too")
        c.goOffline(from: b)
        a.comeBack(to: b)
        c.node.fill(300, days: 90)
        c.comeBack(to: b)
        same([a, b, c], "and the first one what is new")
        XCTAssertEqual(a.node.historyCount().texts, c.node.historyCount().texts)
    }

    /// A large picture takes a while, and in the meantime the days are compared.
    func testWhatIsOnItsWayIsNotRequestedAgain() throws {
        let a = try peer("Mac") { $0.retention = (0, 0); $0.blobPace = 1_500_000 }, b = try keeper("Phone")
        pair(a, b)
        a.goOffline(from: b)
        a.node.fill(50, days: 100)
        let picture = try XCTUnwrap(a.node.sendImage(NCCrypto.random(1_200_000), mime: "image/png"))
        a.comeBack(to: b)
        b.waitUntil("the picture") { b.clip(picture.id) != nil }
        same([a, b], "and everything else")
        // Cut off in the middle of one, the days are looked at again the next time.
        let other = try XCTUnwrap(a.node.sendImage(NCCrypto.random(3_000_000), mime: "image/png"))
        b.waitUntil("it is coming") { b.node.queue.sync { b.node.online[a.node.deviceId]?.pendingBlobs[other.id]?.next ?? 0 > 0 } }
        a.goOffline(from: b)
        XCTAssertNil(b.node.queue.sync { b.node.finishedDays[a.node.deviceId] })
        a.comeBack(to: b)
        same([a, b], "now it is there")
    }

    func testBothWaysAfterALongTime() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        keepAll([a, b])
        pair(a, b)
        let gone = try XCTUnwrap(a.node.sendText("deleted while the phone was away")), stays = try XCTUnwrap(a.node.sendText("stays")), other = try XCTUnwrap(b.node.sendText("deleted on the phone"))
        _ = arrived(b, stays.id); _ = arrived(a, other.id)
        a.goOffline(from: b)
        clock.advance(day)
        a.node.delete(ids: [gone.id])
        b.node.delete(ids: [other.id])
        for i in 0..<40 {
            clock.advance(2 * day)
            _ = (i % 2 == 0 ? a : b).node.sendText("day \(2 * i)")
        }
        // The deletions are older than what an inventory lists, and the clips older than a week.
        a.comeBack(to: b)
        same([a, b], "the same history")
        for p in [a, b] {
            XCTAssertEqual(p.node.snapshot().history.count, 41, p.name)
            XCTAssertNil(p.clip(gone.id))
            XCTAssertNil(p.clip(other.id))
            XCTAssertNotNil(p.clip(stays.id))
        }
        XCTAssertEqual(a.node.snapshot().history.map(\.id), b.node.snapshot().history.map(\.id))
    }

    func testAClearAfterALongTime() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        keepAll([a, b])
        pair(a, b)
        let note = try XCTUnwrap(a.node.sendText("pinned on the phone")), plain = try XCTUnwrap(a.node.sendText("plain"))
        _ = arrived(b, plain.id)
        a.goOffline(from: b)
        clock.advance(1_000)
        b.node.setPinned(true, id: note.id)
        clock.advance(day)
        let between = try XCTUnwrap(b.node.sendText("copied before the clear"))
        clock.advance(day)
        a.node.clearHistory()
        a.waitUntil("cleared") { a.node.snapshot().history.isEmpty }
        clock.advance(day)
        let later = try XCTUnwrap(b.node.sendText("copied after the clear"))
        clock.advance(60 * day)
        a.comeBack(to: b)
        b.waitUntil("cleared") { b.clip(plain.id) == nil && b.clip(between.id) == nil }
        a.waitUntil("what is newer") { a.clip(later.id) != nil }
        try settle(a, b); try settle(b, a)
        XCTAssertEqual(b.clip(note.id)?.pinned, true, "it was pinned before anybody heard of the clear")
        XCTAssertNotNil(b.clip(later.id))
        // The two do not have the same, and know that they are done.
        a.goOffline(from: b); a.comeBack(to: b)
        try settle(a, b); try settle(b, a)
        for p in [a, b] { XCTAssertNil(p.node.queue.sync { p.node.online.values.first?.catchUp }) }
        XCTAssertEqual(b.clip(note.id)?.pinned, true)
    }

    func testADeviceThatJoinedWithoutTheHistoryCanGetIt() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Windows")
        keepAll([a, b, c])
        a.node.fill(600, days: 60)
        pair(a, c)
        same([a, c], "both have it")
        pairFresh(a, b)
        try settle(a, b)
        XCTAssertEqual(b.node.historyCount().texts, 1, "only what was copied since")
        XCTAssertTrue(b.node.snapshot().lacksHistory)
        XCTAssertTrue(b.node.getWholeHistory())
        same([a, b], "all of it")
        XCTAssertFalse(b.node.snapshot().lacksHistory)
        c.waitUntil("the others know") { c.node.snapshot().members.first { $0.id == b.node.deviceId }?.historyToken == nil }
        try b.restart()
        XCTAssertFalse(b.node.snapshot().lacksHistory)
        let alone = try peer("Alone")
        XCTAssertFalse(alone.node.getWholeHistory())
    }

    func testWhatADeviceDoesNotGetIsNotCounted() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock), c = try peer("Windows", clock: clock)
        keepAll([a, b, c])
        pair(a, b); pair(a, c)
        a.node.setRule(DeviceRule(kinds: [.link]), for: b.node.deviceId)
        b.waitUntil("the rule") { !b.node.rule(for: b.node.deviceId).isEmpty }
        let secret = try XCTUnwrap(a.node.sendText("only for Windows", recipients: [c.node.deviceId])), text = try XCTUnwrap(a.node.sendText("no link")), link = try XCTUnwrap(a.node.sendText("https://example.com/a"))
        _ = arrived(b, link.id); _ = arrived(c, secret.id)
        b.goOffline(from: a)
        clock.advance(20 * day)
        b.comeBack(to: a)
        try settle(a, b); try settle(b, a)
        XCTAssertNil(b.clip(secret.id))
        XCTAssertNil(b.clip(text.id))
        XCTAssertEqual(b.count { if case .clipsDeleted = $0 { return true }; return false }, 0)
        XCTAssertNil(b.node.queue.sync { b.node.online[a.node.deviceId]?.catchUp }, "both say the same about what the phone may have")
    }

    func testAFullHistoryDoesNotAskForWhatWouldNotStay() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        keepAll([a, b])
        b.node.queue.sync { b.node.store.limits.texts = 100 }
        a.node.fill(400, days: 40)
        pair(a, b)
        b.waitUntil("full") { b.node.historyCount().texts == 100 }
        b.wait("done") { if case .historyCaughtUp(_, let added) = $0 { return added }; return nil }.map { XCTAssertLessThan($0, 250, "it stops when it is full") }
        XCTAssertEqual(Set(b.node.snapshot().history.map(\.id)), Set(a.node.snapshot().history.prefix(100).map(\.id)))
        b.goOffline(from: a); b.comeBack(to: a)
        try settle(a, b); try settle(b, a)
        XCTAssertEqual(b.node.historyCount().texts, 100)
        // With a shorter retention only the days within it are looked at.
        let c = try peer("Tablet")
        c.node.setRetention(textDays: 7, imageDays: 1)
        pair(a, c)
        c.waitUntil("a week") { c.node.historyCount().texts >= 70 }
        try settle(a, c)
        XCTAssertLessThan(c.node.historyCount().texts, 80)
    }

    func testItGoesOnWhereItWasInterrupted() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        keepAll([a, b])
        a.node.fill(5_000, days: 900)
        pair(a, b)
        b.waitUntil("some of it") { b.node.historyCount().texts > 1_200 }
        b.goOffline(from: a)
        b.wait("interrupted") { if case .historyProgress(_, nil) = $0 { return true }; return nil }
        XCTAssertLessThan(b.node.historyCount().texts, 5_000)
        b.mark()
        b.comeBack(to: a)
        same([a, b], "the rest")
        b.wait("done") { if case .historyCaughtUp(_, let added) = $0 { return added }; return nil }.map { XCTAssertLessThan($0, 3_900) }
    }

    func testMessagesNobodyAskedFor() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let kept = try XCTUnwrap(b.node.sendText("kept"))
        _ = arrived(a, kept.id)
        for json in [#"{"t":"days","items":[{"d":1,"n":5,"x":"a"}]}"#, #"{"t":"day","d":1,"clips":[{"id":"\#(kept.id)","ts":1}],"last":true}"#, #"{"t":"wanted","mark":0}"#, #"{"t":"wanted"}"#,
                     #"{"t":"want_days","list":[-1,0,9223372036854775807]}"#, #"{"t":"want_days","list":"x"}"#, #"{"t":"want","ids":[],"mark":-3}"#,
                     #"{"t":"inv","clips":[],"dels":[],"all":"\#(String(repeating: "x", count: 5_000))"}"#, #"{"t":"inv","all":7}"#] {
            send(json: json, from: a, to: b)
        }
        try settle(a, b); try settle(b, a)
        XCTAssertNotNil(b.clip(kept.id))
        // Days that are not there, and too many of them.
        b.node.queue.sync { b.node.online[a.node.deviceId]?.catchUp = nil }
        send(json: #"{"t":"inv","all":"0000000000000000"}"#, from: a, to: b)
        b.waitUntil("asked", timeout: 5) { b.node.queue.sync { b.node.online[a.node.deviceId]?.catchUp } == nil }
        try settle(a, b); try settle(b, a)
    }

    func testTenThousandInAMoment() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        keepAll([a, b])
        a.node.fill(10_000, days: 1_000)
        let start = Date()
        pair(a, b)
        same([a, b], "all of it", timeout: 90)
        print("10,000 items came over in \(Date().timeIntervalSince(start)) s")
        XCTAssertLessThan(Date().timeIntervalSince(start), 45)
    }
}
