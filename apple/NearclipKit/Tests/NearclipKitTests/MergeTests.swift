import XCTest
@testable import NearclipKit

/// PROTOCOL.md §5.3: two groups become one, also when a member is away or was removed before.
final class MergeTests: PeerTestCase {
    private func members(_ p: Peer) -> Set<String> { Set(p.node.snapshot().members.filter { !$0.removed }.map(\.id)) }
    private func ids(_ peers: [Peer]) -> Set<String> { Set(peers.map(\.node.deviceId)) }
    private func previous(_ p: Peer) -> [PreviousGroup] { p.node.queue.sync { p.node.store.state.previous ?? [] } }
    private func key(_ p: Peer, of group: String) -> Data? { p.node.config.secretStore.load("group-key-" + group) }

    /// `a` asks `b` by code. Returns the prompt of `b`.
    private func ask(_ a: Peer, _ b: Peer) -> PairPrompt? {
        a.mark(); b.mark()
        a.node.pairWithCode(host: "127.0.0.1", port: b.listening, includeHistory: false)
        return b.wait("prompt") { if case .pairPrompt(let p) = $0 { return p }; return nil }
    }

    /// `b` accepts. Returns the code that `a` has to confirm.
    private func accept(_ a: Peer, _ b: Peer) -> String {
        b.node.answerPairPrompt(accept: true)
        return a.wait("confirmation") { if case .pairCode(let code, _, true, _) = $0 { return code }; return nil } ?? ""
    }

    /// The group of `a` stays, everybody in the one of `b` moves into it.
    @discardableResult
    private func merge(_ a: Peer, _ b: Peer) -> PairPrompt? {
        let prompt = ask(a, b)
        a.node.confirmOffer(code: accept(a, b))
        a.wait("paired") { if case .paired(_, let id, _, _) = $0, id == b.node.deviceId { return true }; return nil }
        b.wait("paired") { if case .paired(_, let id, _, _) = $0, id == a.node.deviceId { return true }; return nil }
        return prompt
    }

    private func failure(_ p: Peer) -> String? { p.wait("pairing failed") { if case .pairFailed(let reason) = $0 { return reason }; return nil } }

    func testAMemberThatIsAwayFollowsByItself() throws {
        let x = try peer("Windows"), a = try peer("A"), b = try peer("B"), y = try peer("Phone")
        let everyone = ids([x, a, b, y])
        pair(a, x); pair(b, y)
        let left = try XCTUnwrap(a.node.sendText("copied in one group")), right = try XCTUnwrap(b.node.sendText("copied in the other"))
        _ = arrived(y, right.id)
        let group = a.node.snapshot().groupId, old = b.node.snapshot().groupId
        y.goOffline(from: b)

        let prompt = try XCTUnwrap(merge(a, b))
        XCTAssertTrue(prompt.merge)
        XCTAssertEqual(Set(prompt.name.components(separatedBy: ", ")), ["Windows", "A", "B", "Phone"])
        XCTAssertEqual(prompt.waiting, ["Phone"], "the prompt names who follows later")
        for p in [x, a, b] { p.waitUntil("one group without the phone") { p.node.snapshot().groupId == group && self.members(p) == everyone } }
        XCTAssertEqual(b.node.snapshot().waiting, ids([y]))
        XCTAssertEqual(a.node.snapshot().waiting, [], "only the device that moved knows the old key")
        XCTAssertNotNil(key(b, of: old))
        XCTAssertEqual(y.node.snapshot().groupId, old)
        let result = Received<[ConnectionCheck]>()
        b.node.checkConnections { result.add($0) }
        b.waitUntil("checked") { !result.all.isEmpty }
        XCTAssertEqual(result.all.first?.first { $0.id == y.node.deviceId }?.state, .waiting)

        // The device that moved still hands over the group after a restart.
        try b.restart()
        XCTAssertEqual(b.node.snapshot().waiting, ids([y]))
        y.node.setPaused(false)
        y.node.connect(host: "127.0.0.1", port: b.listening)
        y.waitUntil("the phone followed", timeout: 30) { y.node.snapshot().groupId == group && self.members(y) == everyone }
        y.node.connect(host: "127.0.0.1", port: b.listening)
        b.waitUntil("connected with the new key", timeout: 30) { b.node.snapshot().online.contains(y.node.deviceId) }
        XCTAssertEqual(b.node.snapshot().waiting, [])
        XCTAssertEqual(previous(b), [])
        XCTAssertNil(key(b, of: old), "nobody waits for the old key any more")
        try settle(y, b); try settle(b, y)
        XCTAssertNil(y.clip(left.id), "what was copied before stays in its group")
        XCTAssertNil(a.clip(right.id))
    }

    /// The key of the group that was left opens nothing after 30 days. Once somebody who knows it was removed, the others have to show who they are.
    func testThePreviousGroupIsForgotten() throws {
        let clock = FakeClock()
        for removed in [false, true] {
            let a = try peer("A", clock: clock), x = try peer("X", clock: clock)
            let b = try peer("B", clock: clock), y = try peer("Y", clock: clock), z = try peer("Z", clock: clock)
            pair(a, x); pair(b, y); pair(b, z)
            y.goOffline(from: b); z.goOffline(from: b)
            let old = b.node.snapshot().groupId
            merge(a, b)
            XCTAssertEqual(b.node.snapshot().waiting, ids([y, z]))
            if removed {
                b.node.removeMember(z.node.deviceId)
                b.waitUntil("removed") { self.previous(b).first?.needsProof == true }
                XCTAssertEqual(b.node.queue.sync { b.node.handoverKeys(for: z.node.deviceId).count }, 0)
            } else {
                clock.advance(PreviousGroup.lifetime - 60_000)
                b.node.queue.sync { b.node.tick() }
                XCTAssertEqual(previous(b).map(\.id), [old])
                clock.advance(120_000)
                b.node.queue.sync { b.node.tick() }
                XCTAssertEqual(previous(b), [])
                XCTAssertEqual(b.node.snapshot().waiting, [])
                XCTAssertNil(key(b, of: old))
            }
            for p in [z, y] {
                p.node.setPaused(false)
                for _ in 0..<3 { p.node.connect(host: "127.0.0.1", port: b.listening); Thread.sleep(forTimeInterval: 0.3) }
            }
            XCTAssertEqual(z.node.snapshot().groupId, old, "it needs pairing again")
            guard removed else { XCTAssertEqual(y.node.snapshot().groupId, old, "it needs pairing again"); continue }
            XCTAssertEqual(y.node.snapshot().groupId, a.node.snapshot().groupId, "it has shown who it is")
            b.waitUntil("nobody waits any more") { self.previous(b).allSatisfy { $0.id != old } }
            XCTAssertNil(key(b, of: old))
        }
    }

    /// An old record does not stand in the way, whichever side starts, also when the clock of the device that has it is ahead.
    func testADeviceThatWasRemovedBefore() throws {
        for removedStarts in [true, false] {
            let ahead = FakeClock()
            ahead.advance(3_600_000)
            let x = try peer("X"), a = try peer("A"), b = try peer("B", clock: ahead), y = try peer("Y")
            pair(b, a); pair(b, y)
            b.node.removeMember(a.node.deviceId)
            a.wait("removed") { if case .left(let reason) = $0, reason == "removed" { return true }; return nil }
            y.node.connect(host: "127.0.0.1", port: b.listening)
            b.waitUntil("Y back with the new key") { b.node.snapshot().online == self.ids([y]) }
            XCTAssertEqual(b.node.snapshot().members.first { $0.id == a.node.deviceId }?.removed, true)
            pair(x, a)

            let everyone = ids([x, a, b, y])
            let first = removedStarts ? a : b, second = removedStarts ? b : a
            let group = first.node.snapshot().groupId
            XCTAssertEqual(merge(first, second)?.waiting, [])
            for p in [x, a, b, y] { p.waitUntil("one group") { p.node.snapshot().groupId == group && self.members(p) == everyone } }
            // Every later exchange of the lists keeps it that way.
            for p in [x, a, b, y] where p !== first {
                p.node.connect(host: "127.0.0.1", port: first.listening)
                p.waitUntil("connected to \(first.name)") { p.node.snapshot().online.contains(first.node.deviceId) }
            }
            try settle(x, y); try settle(y, x)
            for p in [x, a, b, y] {
                XCTAssertEqual(members(p), everyone, p.name)
                XCTAssertEqual(p.node.snapshot().groupId, group, p.name)
            }
        }
    }

    /// Both people approved a list. When it changes before the end, nothing happens and they can try again.
    func testAListThatChangedInTheMeantime() throws {
        let x = try peer("X"), a = try peer("A"), b = try peer("B"), y = try peer("Y")
        pair(a, x); pair(b, y)
        let groups = [a, b].map { $0.node.snapshot().groupId }
        func rename(_ p: Peer, _ name: String, seenBy other: Peer) {
            p.node.rename(name)
            other.waitUntil("\(name) known") { other.node.snapshot().members.contains { $0.name == name } }
        }
        // On the accepting side, while its prompt is open.
        XCTAssertEqual(ask(a, b)?.waiting, [])
        rename(y, "Y2", seenBy: b)
        b.node.answerPairPrompt(accept: true)
        XCTAssertEqual(failure(a), "group_changed")
        b.wait("prompt closed") { if case .pairPromptDismissed = $0 { return true }; return nil }
        // On the initiating side, before its user confirms.
        XCTAssertNotNil(ask(a, b))
        let code = accept(a, b)
        rename(x, "X2", seenBy: a)
        a.node.confirmOffer(code: code)
        XCTAssertEqual(failure(a), "group_changed")
        b.wait("prompt closed") { if case .pairPromptDismissed = $0 { return true }; return nil }
        XCTAssertEqual([a, b].map { $0.node.snapshot().groupId }, groups)
        XCTAssertEqual(members(a), ids([a, x]))
        XCTAssertEqual(members(b), ids([b, y]))

        XCTAssertEqual(merge(a, b)?.name.components(separatedBy: ", ").sorted(), ["A", "B", "X2", "Y2"])
        for p in [x, a, b, y] { p.waitUntil("one group") { self.members(p) == self.ids([x, a, b, y]) && p.node.snapshot().groupId == groups[0] } }
    }
}
