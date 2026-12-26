import Network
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

    /// Both have the key that came after this one and are connected with it. For a moment the sessions with the old one still count as connected.
    private func reconnected(_ a: Peer, _ b: Peer, after old: String) {
        b.waitUntil("the new key") { self.tag(b) != old && self.tag(b) == self.tag(a) }
        for (p, other) in [(a, b), (b, a)] {
            p.waitUntil("connected with it") { self.isUp(p, other) && !self.previous(p).contains { $0.waiting.contains(other.node.deviceId) } }
        }
    }

    /// It is away for these, whether they were connected or not.
    private func leaves(_ p: Peer, _ others: Peer...) {
        p.node.setPaused(true)
        for other in others { other.waitUntil("\(p.name) is away") { !self.isUp(other, p) } }
    }

    /// Every device tells the others who it is before anything happens to the group.
    private func known(_ peers: [Peer]) {
        for p in peers { for q in peers where q !== p { p.waitUntil("\(q.name) is known") { self.record(of: q, at: p)?.key != nil } } }
    }

    /// They see each other on the network until they are connected.
    private func meet(_ a: Peer, _ b: Peer) {
        for p in [a, b] { p.node.setPaused(false) }
        func sees(_ p: Peer, _ other: Peer?) {
            var map: [String: NearclipNode.Discovered] = [:]
            if let other {
                let id = other.node.deviceId, port = NWEndpoint.Port(rawValue: other.listening)!
                map[id] = .init(id: id, name: other.name, platform: "cli", gt: tag(other), pm: false, endpoint: .hostPort(host: "127.0.0.1", port: port))
            }
            p.node.queue.sync { p.node.setDiscovered(map) }
        }
        let deadline = Date().addingTimeInterval(20)
        while !isUp(a, b) || !isUp(b, a) {
            guard Date() < deadline else { return XCTFail("\(a.name) and \(b.name) do not connect") }
            sees(a, b); sees(b, a)
            Thread.sleep(forTimeInterval: 0.25)
            sees(a, nil); sees(b, nil)
        }
    }

    /// Somebody with the files of a device as they are now, who may say that it is another one.
    private func impostor(_ name: String, files p: Peer, change: (inout PersistedState) -> Void = { _ in }) throws -> Peer {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-test-\(UUID().uuidString)")
        try p.node.queue.sync {
            // Nothing is being written while they are copied.
            p.node.store.saveNow()
            try FileManager.default.copyItem(at: p.dir, to: dir)
        }
        let vault = try LocalVault(secrets: FileSecretStore(directory: dir.appendingPathComponent("secrets"))), url = dir.appendingPathComponent("state.json")
        var state = try JSONDecoder().decode(PersistedState.self, from: vault.read(url))
        change(&state)
        try vault.write(JSONEncoder().encode(state), to: url)
        let out = try Peer(name, dir: dir)
        impostors.append(out)
        out.node.start()
        return out
    }

    /// Somebody is added while a connection is being made: this side has said who the members are, and has not heard the other one yet.
    func testWhoIsJustConnectingHearsOfANewMember() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("iPad")
        pair(a, b); pair(a, c)
        known([a, b])
        let phone = try XCTUnwrap(record(of: b, at: a)), new = newNearclipId()
        func knows(_ p: Peer) -> Bool { p.node.queue.sync { p.node.store.members[new] != nil } }
        let session = try XCTUnwrap(a.node.queue.sync {
            let session = a.node.online.removeValue(forKey: b.node.deviceId)
            if let session { a.node.sessionEstablished(session) }
            return session
        })
        send(MembersMsg(members: [MemberRecord(id: new, name: "New", platform: "cli", addedAt: 5, updatedAt: 5)]), from: c, to: a)
        a.waitUntil("it knows the new one") { knows(a) }
        Thread.sleep(forTimeInterval: 0.3)
        XCTAssertFalse(knows(b))
        a.node.queue.sync { a.node.sessionWelcome(session, WelcomeMsg(device: phone)) }
        b.waitUntil("the phone knows it, too") { knows(b) }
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
            a.node.removeMember(lost.node.deviceId)
            reconnected(a, d, after: old)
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

    /// The phone gets the new key from one device, and what the other one has seen of it on the network is from before that.
    func testWhoeverHasTheNewKeyAlreadyIsMetWithThat() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone"), d = try peer("Windows")
        for p in [lost, c, d] { pair(a, p) }
        known([a, c, d])
        c.goOffline(from: a)
        let old = tag(a), id = c.node.deviceId
        a.node.removeMember(lost.node.deviceId)
        reconnected(a, d, after: old)
        leaves(a, d)
        meet(c, d)
        XCTAssertEqual(tag(c), tag(a))
        XCTAssertEqual(a.node.snapshot().waiting, [id])
        // The phone does not know where the Mac is now.
        c.node.queue.sync { c.node.store.state.endpoints[a.node.deviceId] = nil }
        a.node.setPaused(false)
        a.waitUntil("ready") { !a.node.snapshot().paused }
        let port = try XCTUnwrap(NWEndpoint.Port(rawValue: c.listening))
        a.node.queue.sync { a.node.setDiscovered([id: .init(id: id, name: "Phone", platform: "cli", gt: old, pm: false, endpoint: .hostPort(host: "127.0.0.1", port: port))]) }
        a.waitUntil("connected", timeout: 8) { self.isUp(a, c) }
        XCTAssertEqual(a.node.snapshot().waiting, [])
        try settle(a, c); try settle(c, a)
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
        // The real one is let in, although others have tried in its name.
        XCTAssertEqual(a.node.queue.sync { a.node.handoverKeys(for: phone).count }, 1)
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
            XCTAssertFalse(tags.contains(tag(a)), "each of the removed devices may know one of them")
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

    /// Stands for the public key of the lost device, which whoever has it can also show as somebody else.
    private func key(of p: Peer) throws -> String { try XCTUnwrap(record(of: p, at: p)?.key) }

    /// The members that were away have not heard of the removal, and whoever has the lost device can tell them anything before they do.
    func testALostDeviceGetsNothingThroughAMemberThatWasAway() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone"), d = try peer("Tablet")
        for p in [lost, c, d] { pair(a, p) }
        known([a, lost, c, d])
        let right = try key(of: d), wrong = try key(of: lost), old = tag(a), ghost = newNearclipId()
        for p in [lost, c, d] { p.goOffline(from: a) }
        let itself = try impostor("Itself", files: lost)
        a.node.removeMember(lost.node.deviceId)
        a.waitUntil("changed") { self.tag(a) != old }
        a.node.setPaused(true)

        // A device that does not exist, the tablet with another key, and itself: added again, long after today.
        meet(itself, c)
        var made = MemberRecord(id: ghost, name: "Ghost", platform: "cli", addedAt: 5, updatedAt: 5), tablet = try XCTUnwrap(record(of: d, at: c)), again = try XCTUnwrap(record(of: lost, at: lost))
        let soon = currentTime() + 86_400_000
        made.key = wrong
        (tablet.key, tablet.addedAt, tablet.updatedAt) = (wrong, soon, soon)
        (again.addedAt, again.updatedAt) = (Wire.maxTime - 1, Wire.maxTime - 1)
        send(MembersMsg(members: [made, tablet, again]), from: itself, to: c)
        c.waitUntil("taken for true") { self.record(of: d, at: c)?.key == wrong && self.active(c).contains("Ghost") }
        let asGhost = try impostor("As the ghost", files: lost) { $0.deviceId = ghost }
        let asTablet = try impostor("As the tablet", files: lost) { $0.deviceId = d.node.deviceId }
        meet(asGhost, c); meet(asTablet, c)

        // Then the phone meets the Mac. Nobody who is connected with it now gets anything.
        meet(c, a)
        for p in [a, c] {
            p.waitUntil("the members") { self.active(p) == ["Mac", "Phone", "Tablet"] }
            XCTAssertEqual(record(of: lost, at: p)?.removed, true)
            XCTAssertNil(p.node.queue.sync { p.node.store.members[ghost] })
            XCTAssertEqual(record(of: d, at: p)?.key, right)
            XCTAssertEqual(p.node.snapshot().waiting, [d.node.deviceId])
            for i in impostors { for _ in 0..<2 { i.node.connect(host: "127.0.0.1", port: p.listening); Thread.sleep(forTimeInterval: 0.15) } }
        }
        for i in impostors {
            // One that hears that it was removed starts a group of its own.
            XCTAssertFalse([tag(a), tag(c)].contains(tag(i)), "\(i.name) has the new key")
            i.node.stop()
        }
        // The real one is let in, also by the phone.
        meet(d, c)
        XCTAssertEqual(tag(d), tag(a))
        XCTAssertEqual(active(d), ["Mac", "Phone", "Tablet"])
    }

    /// Whoever has the lost device gives a member that was away a key of its own.
    func testAKeyFromALostDeviceDoesNotLast() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone"), extra = newNearclipId()
        pair(a, lost); pair(a, c)
        known([a, lost, c])
        let old = tag(a)
        for p in [lost, c] { p.goOffline(from: a) }
        let thief = try impostor("Thief", files: lost)
        a.node.removeMember(lost.node.deviceId)
        a.waitUntil("changed") { self.tag(a) != old }
        let current = tag(a)
        a.node.setPaused(true)
        meet(thief, c)
        thief.node.queue.sync { thief.node.store.members[extra] = MemberRecord(id: extra, name: "Extra", platform: "cli", addedAt: 5, updatedAt: 5) }
        thief.node.removeMember(extra)
        c.waitUntil("the key of the thief") { self.tag(c) != old && self.tag(c) == self.tag(thief) }
        let planted = tag(c)

        meet(c, a)
        a.waitUntil("one key", timeout: 20) { self.tag(a) == self.tag(c) && self.isUp(a, c) }
        XCTAssertFalse([old, planted, current].contains(tag(a)), "the key that the thief knows is not the one of the group")
        for p in [a, c] {
            p.waitUntil("the members") { self.active(p) == ["Mac", "Phone"] }
            for _ in 0..<2 { thief.node.connect(host: "127.0.0.1", port: p.listening); Thread.sleep(forTimeInterval: 0.15) }
            XCTAssertFalse(isUp(p, thief))
        }
        // When it hears that it was removed, it starts a group of its own.
        XCTAssertFalse([tag(a), tag(c)].contains(tag(thief)))
        try settle(a, c); try settle(c, a)
    }

    /// While it was still a member, the lost device said that another one has its key.
    func testAKeyThatAMemberHasShownStays() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), c = try peer("Phone")
        pair(a, lost); pair(a, c)
        known([a, lost, c])
        let right = try key(of: c), wrong = try key(of: lost)
        var forged = try XCTUnwrap(record(of: c, at: a))
        (forged.key, forged.addedAt, forged.updatedAt, forged.name) = (wrong, currentTime() + 3_600_000, currentTime() + 3_600_000, "Renamed")
        send(MembersMsg(members: [forged]), from: lost, to: a)
        a.waitUntil("the rest of the record") { self.record(of: c, at: a)?.name == "Renamed" }
        XCTAssertEqual(record(of: c, at: a)?.key, right)
        for p in [lost, c] { p.goOffline(from: a) }
        let asPhone = try impostor("As the phone", files: lost) { $0.deviceId = c.node.deviceId }
        let old = tag(a)
        a.node.removeMember(lost.node.deviceId)
        a.waitUntil("changed") { self.tag(a) != old }
        for _ in 0..<4 { asPhone.node.connect(host: "127.0.0.1", port: a.listening); Thread.sleep(forTimeInterval: 0.2) }
        XCTAssertEqual(tag(asPhone), old)
        meet(c, a)

        // A device that has lost its identity shows its new one with the current key.
        c.goOffline(from: a)
        c.node.stop()
        c.node.config.secretStore.delete("identity-key")
        try c.restart()
        let new = try key(of: c)
        XCTAssertNotEqual(new, right)
        meet(c, a)
        a.waitUntil("the new key") { self.record(of: c, at: a)?.key == new }
    }

    /// A record from the future would win on every device for ever. One that is in time can be right: somebody has added the device again.
    func testARecordFromTheFutureDoesNotBringADeviceBack() throws {
        let a = try peer("Mac"), lost = try peer("Lost"), b = try peer("Windows"), c = try peer("Phone")
        for p in [lost, b, c] { pair(a, p) }
        known([a, lost, b, c])
        for p in [lost, c] { p.goOffline(from: a) }
        a.node.removeMember(lost.node.deviceId)
        b.waitUntil("removed") { self.record(of: lost, at: b)?.removed == true && self.isUp(a, b) && self.isUp(b, a) }
        var forged = try XCTUnwrap(record(of: lost, at: a))
        forged.removed = false
        for time in [currentTime() + 3 * 86_400_000, Wire.maxTime] {
            (forged.addedAt, forged.updatedAt) = (time, time)
            send(MembersMsg(members: [forged]), from: b, to: a)
            b.waitUntil("the sender hears that it is wrong") { (self.record(of: lost, at: b)?.updatedAt ?? 0) >= min(time + 1, Wire.maxTime) }
            for p in [a, b] { XCTAssertEqual(record(of: lost, at: p)?.removed, true) }
        }
        XCTAssertEqual(a.node.snapshot().waiting, [c.node.deviceId])
    }

    /// The PC has moved to another group, and the Mac has removed somebody from the one they had together. What the lost device tells the PC meanwhile does not reach the Mac.
    func testTheOneThatHasMovedSendsItsGroup() throws {
        for _ in 0..<3 {
            let a = try peer("Mac"), lost = try peer("Lost"), b = try peer("Windows"), c = try peer("Phone"), x = try peer("iPhone"), other = try peer("iPad")
            for p in [lost, b, c] { pair(a, p) }
            known([a, lost, b, c])
            let right = try key(of: c), wrong = try key(of: lost), ghost = newNearclipId()
            for p in [lost, b, c] { p.goOffline(from: a) }
            a.node.removeMember(lost.node.deviceId)
            a.waitUntil("changed") { self.previous(a).count == 1 }
            a.node.setPaused(true)
            b.node.setPaused(false)
            pair(x, other)
            merge(x, b)
            b.waitUntil("moved") { b.node.snapshot().groupId == x.node.snapshot().groupId }
            for p in [x, other] { leaves(p, b) }
            meet(lost, b)
            var made = MemberRecord(id: ghost, name: "Ghost", platform: "cli", addedAt: 5, updatedAt: 5), phone = try XCTUnwrap(record(of: c, at: b))
            let soon = currentTime() + 86_400_000
            made.key = wrong
            (phone.key, phone.addedAt, phone.updatedAt) = (wrong, soon, soon)
            send(MembersMsg(members: [made, phone]), from: lost, to: b)
            b.waitUntil("taken for true") { self.record(of: c, at: b)?.key == wrong && self.active(b).contains("Ghost") }
            lost.goOffline(from: b)

            meet(b, a)
            // Whoever was not paired with one of the two comes back later.
            for p in [a, b] {
                p.waitUntil("the members", timeout: 20) { self.active(p) == ["Mac", "Windows", "Phone", "iPhone"] }
                XCTAssertEqual(record(of: c, at: p)?.key, right)
                XCTAssertEqual(tag(p), tag(a))
                XCTAssertEqual(p.node.snapshot().groupId, x.node.snapshot().groupId)
                for (name, id) in [("Itself", lost.node.deviceId), ("As the ghost", ghost), ("As the phone", c.node.deviceId)] {
                    let i = try impostor(name, files: lost) { $0.deviceId = id }
                    i.node.setPaused(false)
                    for _ in 0..<2 { i.node.connect(host: "127.0.0.1", port: p.listening); Thread.sleep(forTimeInterval: 0.15) }
                    XCTAssertNotEqual(tag(i), tag(a), name)
                    i.node.stop()
                }
            }
            meet(c, a); meet(x, b); meet(other, x)
            for p in [a, b, c, x, other] {
                XCTAssertEqual(tag(p), tag(a))
                p.waitUntil("everybody") { self.active(p).isSuperset(of: ["Mac", "Windows", "Phone", "iPhone", "iPad"]) }
                XCTAssertEqual(record(of: c, at: p)?.key, right)
            }
            for p in [a, lost, b, c, x, other] { p.node.stop() }
        }
    }

    /// Both have left their group for the same one, one after the other, and then each of them has changed the key of that.
    func testBothMovedToTheSameGroup() throws {
        let a = try peer("iMac"), b = try peer("Mac"), c = try peer("Phone"), d = try peer("Tablet"), x = try peer("iPad")
        let everybody: Set<String> = ["iMac", "Mac", "Phone", "Tablet", "iPad"]
        for p in [c, d] { pair(b, p) }
        known([b, c, d])
        c.goOffline(from: b)
        pair(a, x)
        merge(a, b)
        for p in [b, d] { p.waitUntil("moved") { self.active(p) == everybody } }
        meet(d, b)
        d.goOffline(from: b)
        meet(c, b)
        c.goOffline(from: b)
        for p in [a, b, x] { p.node.setPaused(true) }
        let group = tag(b)
        for p in [c, d] {
            XCTAssertEqual(tag(p), group)
            changeKey(of: p)
        }
        let apart = [tag(c), tag(d)]
        XCTAssertNotEqual(apart[0], apart[1])
        // The first key they have in common is the one of the group that both have left.
        meet(c, d)
        XCTAssertFalse(apart.contains(tag(c)))
        XCTAssertEqual(tag(c), tag(d))
        for p in [c, d] { p.waitUntil("the members") { self.active(p) == everybody } }
        try settle(c, d); try settle(d, c)
    }

    /// Removes a device that has just been added.
    private func changeKey(of p: Peer) {
        let id = newNearclipId(), old = tag(p)
        p.node.queue.sync { p.node.store.members[id] = MemberRecord(id: id, name: "x", platform: "cli", addedAt: p.node.currentMs(), updatedAt: p.node.currentMs()) }
        p.node.removeMember(id)
        p.waitUntil("changed") { self.tag(p) != old }
    }

    // MARK: - Another key for a member

    /// Somebody who still is in the group connects as another one, which is away, to come back as that after its own removal.
    func testWhoeverSpokeForAnotherDeviceDoesNotComeBackAsThatOne() throws {
        for staysConnected in [true, false] {
            let a = try peer("Mac"), lost = try peer("Lost"), b = try peer("Windows"), c = try peer("Phone")
            // The phone was paired with the PC. The Mac has only seen it.
            pair(b, a); pair(b, c); pair(b, lost)
            known([a, lost, b, c])
            meet(c, a)
            let right = try key(of: c), wrong = try key(of: lost), old = tag(a)
            leaves(c, a, b, lost)
            let asPhone = try impostor("As the phone", files: lost) { $0.deviceId = c.node.deviceId }
            meet(asPhone, a)
            a.waitUntil("another key") { self.record(of: c, at: a)?.key == wrong }
            // The others do not hear of it, and neither does one that is added now.
            let new = try peer("New")
            pair(a, new)
            XCTAssertNil(record(of: c, at: new)?.key)
            for p in [b, lost] { XCTAssertEqual(record(of: c, at: p)?.key, right) }
            if !staysConnected { leaves(asPhone, a) }

            a.node.removeMember(lost.node.deviceId)
            for p in [a, b] { p.waitUntil("another key") { self.tag(p) != old && self.tag(p) == self.tag(a) } }
            XCTAssertFalse(a.node.snapshot().waiting.contains(c.node.deviceId), "nobody knows whether it comes back by itself")
            asPhone.node.setPaused(false)
            for p in [a, b] { for _ in 0..<3 { asPhone.node.connect(host: "127.0.0.1", port: p.listening); Thread.sleep(forTimeInterval: 0.2) } }
            XCTAssertNotEqual(tag(asPhone), tag(a))
            for p in [a, b] { XCTAssertFalse(isUp(p, c)) }
            asPhone.node.stop()

            // The PC knows better, and then the Mac does, too.
            meet(c, b)
            XCTAssertEqual(tag(c), tag(a))
            meet(c, a)
            for p in [a, b] { XCTAssertEqual(record(of: c, at: p)?.key, right) }
            for p in [a, b, lost, c, new] { p.node.stop() }
        }
    }

    /// After a time with an older version a device has another identity than the others remember. It is a member like before, but gets no key by itself until it has been the same one for a while.
    func testAnotherIdentityCountsAfterAWhile() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock, repairGrace: 0), c = try peer("Phone", clock: clock)
        func forgetIdentity() throws -> String {
            c.goOffline(from: a)
            c.node.stop()
            c.node.config.secretStore.delete("identity-key")
            try c.restart()
            return try key(of: c)
        }
        pair(a, c)
        known([a, c])
        var new = try forgetIdentity()
        meet(c, a)
        a.waitUntil("the new key") { self.record(of: c, at: a)?.key == new }
        try settle(a, c); try settle(c, a)
        changeKey(of: a)
        a.waitUntil("away") { !self.isUp(a, c) }
        XCTAssertEqual(a.node.snapshot().waiting, [])
        XCTAssertEqual(a.node.repairStatus(), [c.node.deviceId: "rekey"])
        XCTAssertNotEqual(tag(c), tag(a))
        // Paired again, it counts at once.
        pair(a, c)
        changeKey(of: a)
        a.waitUntil("the phone has the key") { self.tag(a) == self.tag(c) && self.isUp(a, c) }

        new = try forgetIdentity()
        meet(c, a)
        for days: Int64 in [20, 11] {
            c.goOffline(from: a)
            clock.advance(days * 86_400_000)
            meet(c, a)
        }
        XCTAssertEqual(record(of: c, at: a)?.key, new)
        changeKey(of: a)
        a.waitUntil("the same one for a month") { self.tag(a) == self.tag(c) && self.isUp(a, c) }
    }

    private func currentTime() -> Int64 { Int64(Date().timeIntervalSince1970 * 1000) }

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
