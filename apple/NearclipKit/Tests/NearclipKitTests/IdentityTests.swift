import XCTest
@testable import NearclipKit

/// PROTOCOL.md §16.2: members that were away when the key changed come back by themselves, and nobody else does.
final class IdentityTests: PeerTestCase {
    private var impostors: [Peer] = []

    override func tearDown() {
        for p in impostors { p.node.stop(); try? FileManager.default.removeItem(at: p.dir) }
        impostors = []
        super.tearDown()
    }

    private func tag(_ p: Peer) -> String { p.node.queue.sync { p.node.groupTag } }
    private func previous(_ p: Peer) -> [PreviousGroup] { p.node.queue.sync { p.node.store.state.previous ?? [] } }
    private func record(of a: Peer, at b: Peer) -> MemberRecord? { b.node.queue.sync { b.node.store.members[a.node.deviceId] } }
    private func active(_ p: Peer) -> Set<String> { Set(p.node.snapshot().members.filter { !$0.removed }.map(\.name)) }

    private func isUp(_ a: Peer, _ b: Peer) -> Bool { a.node.snapshot().online.contains(b.node.deviceId) }

    /// Every device tells the others who it is before anything happens to the group.
    private func known(_ peers: [Peer]) {
        for p in peers { for q in peers where q !== p { p.waitUntil("\(q.name) is known") { self.record(of: q, at: p)?.key != nil } } }
    }

    /// Dials until it is connected, like devices that see each other on the network.
    private func meet(_ a: Peer, _ b: Peer) {
        for p in [a, b] { p.node.setPaused(false) }
        let deadline = Date().addingTimeInterval(20)
        while !isUp(a, b) || !isUp(b, a) {
            guard Date() < deadline else { return XCTFail("\(a.name) and \(b.name) do not connect") }
            a.node.connect(host: "127.0.0.1", port: b.listening)
            Thread.sleep(forTimeInterval: 0.25)
        }
    }

    /// Somebody with the files of a device as they are now, who may say that it is another one.
    private func impostor(_ name: String, files p: Peer, change: (inout PersistedState) -> Void = { _ in }) throws -> Peer {
        p.node.queue.sync { p.node.store.saveNow() }
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-test-\(UUID().uuidString)")
        try FileManager.default.copyItem(at: p.dir, to: dir)
        let vault = try LocalVault(secrets: FileSecretStore(directory: dir.appendingPathComponent("secrets"))), url = dir.appendingPathComponent("state.json")
        var state = try JSONDecoder().decode(PersistedState.self, from: vault.read(url))
        change(&state)
        try vault.write(JSONEncoder().encode(state), to: url)
        let out = try Peer(name, dir: dir)
        impostors.append(out)
        out.node.start()
        return out
    }

    func testAMemberThatWasAwayComesBackByItself() throws {
        for whoDials in ["it", "the other", "a third one"] {
            let a = try peer("Mac", repairGrace: 0), lost = try peer("Lost"), c = try peer("Phone"), d = try peer("Windows")
            pair(a, lost); pair(a, c); pair(a, d)
            known([a, c, d])
            let before = try XCTUnwrap(c.node.sendText("before"))
            _ = arrived(a, before.id)
            c.goOffline(from: a)
            let old = tag(a)
            a.mark(); d.mark()
            a.node.removeMember(lost.node.deviceId)
            a.wait("Windows with the new key") { if case .peerUp(let m, _) = $0, m.id == d.node.deviceId { return true }; return nil }
            XCTAssertNotEqual(tag(a), old)
            for p in [a, d] {
                XCTAssertEqual(p.node.snapshot().waiting, [c.node.deviceId], "it comes back by itself")
                XCTAssertEqual(p.node.repairStatus(), [:])
                XCTAssertEqual(previous(p).map(\.replaced), [old])
            }
            // The keys are still there after a restart.
            try a.restart()
            let away = try XCTUnwrap(a.node.sendText("while the phone was away"))
            switch whoDials {
            case "it": meet(c, a)
            case "the other":
                c.node.setPaused(false)
                a.waitUntil("connected", timeout: 25) {
                    a.node.queue.sync { a.node.store.state.endpoints[c.node.deviceId] = [Endpoint(h: "127.0.0.1", p: Int(c.listening))] }
                    a.node.nudge()
                    Thread.sleep(forTimeInterval: 0.5)
                    return self.isUp(a, c)
                }
            default: meet(c, d); meet(c, a)
            }
            XCTAssertEqual(tag(c), tag(a))
            XCTAssertEqual(active(c), ["Mac", "Phone", "Windows"])
            c.waitUntil("what it missed") { c.clip(away.id) != nil }
            XCTAssertNotNil(c.clip(before.id))
            meet(d, a); meet(c, d)
            for p in [a, d] {
                p.waitUntil("nobody waits any more") { self.previous(p).isEmpty }
                XCTAssertNil(p.node.config.secretStore.load("old-key-" + old))
                XCTAssertEqual(p.node.snapshot().waiting, [])
            }
            for p in [a, lost, c, d] { p.node.stop() }
        }
    }

    func testARemovedDeviceGetsNothing() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone")
        pair(a, lost); pair(a, c)
        known([a, lost, c])
        c.goOffline(from: a)
        // Whoever has the lost device keeps what is on it, and does not hear that it was removed.
        let phone = c.node.deviceId, old = tag(a)
        let itself = try impostor("Itself", files: lost)
        let asPhone = try impostor("As the phone", files: lost) { $0.deviceId = phone }
        let withRecord = try impostor("With another key", files: lost) { state in
            state.deviceId = phone
            // It also says that the phone has its key, and that this is newer.
            for i in state.members.indices where state.members[i].id == phone {
                state.members[i].key = state.members.first { $0.id == lost.node.deviceId }?.key
                (state.members[i].addedAt, state.members[i].updatedAt) = (Wire.maxTime, Wire.maxTime)
            }
        }
        for p in impostors { p.node.setPaused(true) }
        a.node.removeMember(lost.node.deviceId)
        lost.wait("removed") { if case .left(let reason) = $0, reason == "removed" { return true }; return nil }
        XCTAssertNotEqual(tag(a), old)
        XCTAssertEqual(a.node.snapshot().waiting, [phone])

        for p in [itself, asPhone, withRecord] {
            p.node.setPaused(false)
            for _ in 0..<4 { p.node.connect(host: "127.0.0.1", port: a.listening); Thread.sleep(forTimeInterval: 0.2) }
            XCTAssertEqual(tag(p), old, "\(p.name) still has the old key")
            XCTAssertFalse(isUp(a, p))
            XCTAssertFalse(a.node.queue.sync { a.node.groupKey == p.node.groupKey })
            p.node.setPaused(true)
        }
        XCTAssertEqual(active(a), ["Mac", "Phone"])
        XCTAssertNotEqual(record(of: c, at: a)?.key, record(of: lost, at: a)?.key)
        // The real one is let in, although others have tried in its name. After too many attempts that takes an hour.
        XCTAssertEqual(a.node.queue.sync { a.node.handoverKeys(for: phone).count }, 0)
        try a.restart()
        meet(c, a)
        XCTAssertEqual(tag(c), tag(a))
    }

    /// The lost device tells a member that has not heard of its removal that it was added again, long after today.
    func testARemovedDeviceDoesNotComeBackThroughAMember() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone")
        pair(a, lost); pair(a, c)
        known([a, lost, c])
        meet(lost, c)
        c.goOffline(from: a)
        let gone = lost.node.deviceId
        lost.node.setPaused(true)
        a.waitUntil("away") { !self.isUp(a, lost) }
        a.node.removeMember(gone)
        a.node.setPaused(true)
        meet(lost, c)
        var forged = try XCTUnwrap(record(of: lost, at: lost))
        (forged.addedAt, forged.updatedAt) = (Wire.maxTime - 1, Wire.maxTime - 1)
        send(MembersMsg(members: [forged]), from: lost, to: c)
        c.waitUntil("taken for true") { self.record(of: lost, at: c)?.updatedAt == Wire.maxTime - 1 }
        lost.goOffline(from: c)

        meet(c, a)
        for p in [a, c] {
            p.waitUntil("it stays out") { self.record(of: lost, at: p)?.removed == true }
            XCTAssertEqual(active(p), ["Mac", "Phone"])
        }
        try settle(a, c); try settle(c, a)
        XCTAssertEqual(record(of: lost, at: a)?.removed, true)
        XCTAssertFalse(a.node.queue.sync { (a.node.store.state.previous ?? []).contains { $0.waiting.contains(gone) } })
        lost.node.setPaused(false)
        for p in [a, c] { for _ in 0..<3 { lost.node.connect(host: "127.0.0.1", port: p.listening); Thread.sleep(forTimeInterval: 0.2) } }
        XCTAssertFalse(isUp(a, lost) || isUp(c, lost))
        XCTAssertNotEqual(tag(lost), tag(a))
    }

    func testBothSidesRemovedADevice() throws {
        for same in [true, false] {
            let a = try peer("Mac"), b = try peer("Windows"), x = try peer("X"), y = try peer("Y")
            for p in [b, x, y] { pair(a, p) }
            known([a, b, x, y])
            for p in [b, x, y] { p.goOffline(from: a) }
            a.node.removeMember(x.node.deviceId)
            b.node.removeMember((same ? x : y).node.deviceId)
            a.waitUntil("changed") { self.previous(a).count == 1 }
            b.waitUntil("changed") { self.previous(b).count == 1 }
            let tags = [tag(a), tag(b)]
            XCTAssertNotEqual(tags[0], tags[1])
            XCTAssertEqual(previous(a).first?.gone, [x.node.deviceId])
            meet(b, a)
            a.waitUntil("the same key", timeout: 20) { self.tag(a) == self.tag(b) && self.isUp(a, b) }
            let out: Set<String> = same ? ["Mac", "Windows", "Y"] : ["Mac", "Windows"]
            for p in [a, b] { p.waitUntil("the same members") { self.active(p) == out } }
            // The one whose key stayed did not know that the other device was removed: that key may be known to it.
            XCTAssertEqual(tags.contains(tag(a)), same)
            if same { XCTAssertEqual(tag(a), tags.max(), "the greater one stays") }
            // Everybody who was away still finds the way back.
            if same {
                meet(y, a)
                XCTAssertEqual(tag(y), tag(a))
            }
            x.node.setPaused(false)
            for _ in 0..<3 { x.node.connect(host: "127.0.0.1", port: a.listening); Thread.sleep(forTimeInterval: 0.2) }
            XCTAssertFalse(isUp(a, x))
            for p in [a, b, x, y] { p.node.stop() }
        }
    }

    func testTheKeyInARecord() throws {
        func record(_ key: String?, added: Int64 = 10) -> MemberRecord {
            var r = MemberRecord(id: newNearclipId(), name: "x", platform: "cli", addedAt: added, updatedAt: 20)
            r.key = key
            return r
        }
        XCTAssertEqual(MemberRecord.key(known: record("a"), new: record("b")), "a", "the one that is known stays")
        XCTAssertEqual(MemberRecord.key(known: record("a"), new: record("b", added: 11)), "b", "unless it was paired again")
        XCTAssertEqual(MemberRecord.key(known: record("a"), new: record(nil, added: 11)), "a")
        XCTAssertEqual(MemberRecord.key(known: record(nil), new: record("b", added: 9)), "b")
        let json = { (key: String) in Data(#"{"id":"\#(newNearclipId())","updatedAt":1,"key":\#(key)}"#.utf8) }
        XCTAssertNil(try JSONDecoder().decode(MemberRecord.self, from: json("5")).key)
        XCTAssertNil(try JSONDecoder().decode(MemberRecord.self, from: json("\"AAAA\"")).key)

        // An older version leaves the key out of what it passes on. The next one who knows it adds it.
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Windows")
        pair(a, b); pair(a, c)
        known([a, b, c])
        var without = try XCTUnwrap(self.record(of: c, at: a))
        let key = try XCTUnwrap(without.key)
        (without.key, without.name, without.updatedAt) = (nil, "Renamed", without.updatedAt + 1)
        b.node.queue.sync { b.node.store.members[c.node.deviceId] = without }
        send(MembersMsg(members: [without]), from: b, to: a)
        a.waitUntil("renamed") { self.record(of: c, at: a)?.name == "Renamed" }
        XCTAssertEqual(self.record(of: c, at: a)?.key, key)
        send(MembersMsg(members: [try XCTUnwrap(self.record(of: c, at: a))]), from: a, to: b)
        b.waitUntil("the key by itself") { self.record(of: c, at: b)?.key == key }
        // A device keeps its identity.
        let own = try XCTUnwrap(self.record(of: a, at: a)?.key)
        try a.restart()
        XCTAssertEqual(self.record(of: a, at: a)?.key, own)
        a.node.leaveGroup()
        a.waitUntil("left") { self.active(a) == ["Mac"] }
        XCTAssertEqual(self.record(of: a, at: a)?.key, own)
    }

    func testOldKeysAreNotKeptForEver() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), c = try peer("Phone", clock: clock)
        pair(a, c)
        known([a, c])
        c.goOffline(from: a)
        for i in 0..<20 {
            let id = newNearclipId()
            a.node.queue.sync { a.node.store.members[id] = MemberRecord(id: id, name: "\(i)", platform: "cli", addedAt: clock.now, updatedAt: clock.now) }
            a.node.removeMember(id)
        }
        a.waitUntil("16 of them") { self.previous(a).count == PreviousGroup.limit }
        let secrets = try FileManager.default.contentsOfDirectory(atPath: a.dir.appendingPathComponent("secrets").path).filter { $0.hasPrefix("old-key-") }
        XCTAssertEqual(secrets.count, PreviousGroup.limit)
        clock.advance(PreviousGroup.lifetimeWithProof - 60_000)
        a.node.queue.sync { a.node.tick() }
        XCTAssertEqual(previous(a).count, PreviousGroup.limit)
        clock.advance(120_000)
        a.node.queue.sync { a.node.tick() }
        XCTAssertEqual(previous(a), [])
        XCTAssertEqual(a.node.repairStatus(), [c.node.deviceId: "rekey"])
    }
}
