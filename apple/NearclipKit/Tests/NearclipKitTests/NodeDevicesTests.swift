import XCTest
@testable import NearclipKit

/// PROTOCOL.md §13.2, §13.3 and §13.6 between real nodes over loopback.
final class NodeDevicesTests: PeerTestCase {
    // MARK: §13.2 Opening a link on another device

    private let link = "https://example.com/기사?id=1&q=a%20b#part"

    private func ask(_ a: Peer, _ url: String, on b: Peer) -> Received<OpenResult> {
        let results = Received<OpenResult>()
        a.node.openLink(url, on: b.node.deviceId) { results.add($0) }
        return results
    }

    private func request(at p: Peer) -> OpenRequest? {
        defer { p.mark() }
        return p.wait("request") { if case .openRequest(let r) = $0 { return r }; return nil }
    }

    /// Requests that reached the app of `p` since the last mark.
    private func requests(at p: Peer) -> Int {
        p.count { if case .openRequest = $0 { return true }; return false }
    }

    func testWhatMayBeOpened() {
        for url in ["http://a", "https://example.com", "HTTPS://EXAMPLE.COM/A?b#c", "https://user:pw@example.com:8080/", "http://[::1]/", "https://예시.한국/길",
                    "https://e.com/" + String(repeating: "a", count: 8178)] {
            XCTAssertTrue(NearclipNode.isOpenable(url, onPhone: false), url)
        }
        for url in ["", "https:", "https://", "https:///path", "https://?q", "https://#x", "https://user@/x", "https://:443/", "http:/example.com", "http:example.com",
                    "//example.com", "example.com", "file:///etc/passwd", "javascript:alert(1)", "nearclip://pair?v=1", "mailto:a@b.c", "data:text/html,x", "sms:123",
                    " https://example.com", "https://example.com/a b", "https://example.com/\n", "https://example.com/\u{0}", "https://example.com/\u{7F}",
                    "https://example.com/\u{A0}", "https://example.com/\u{2028}", "https://e.com/" + String(repeating: "a", count: 8179)] {
            XCTAssertFalse(NearclipNode.isOpenable(url, onPhone: true), url)
        }
        for url in ["tel:112", "tel:+821055501234", "tel:*123#", "tel:" + String(repeating: "1", count: 20)] {
            XCTAssertTrue(NearclipNode.isOpenable(url, onPhone: true), url)
            XCTAssertFalse(NearclipNode.isOpenable(url, onPhone: false), "computers do not call")
        }
        for url in ["tel:", "tel:12", "tel:" + String(repeating: "1", count: 21), "tel:010-1234-5678", "tel:1;ext=2", "tel://112", "tel:١١٢"] {
            XCTAssertFalse(NearclipNode.isOpenable(url, onPhone: true), url)
        }
    }

    func testTheAnswerOfTheAppComesBack() throws {
        let a = try peer("Mac"), b = try peer("iPhone", platform: "ios")
        XCTAssertFalse(a.node.supportsOpen(b.node.deviceId))
        pair(a, b)
        XCTAssertTrue(a.node.supportsOpen(b.node.deviceId))
        for answer in [OpenResult.opened, .tap, .failed, .refused] {
            let result = ask(a, link, on: b)
            let r = try XCTUnwrap(request(at: b))
            XCTAssertEqual(r.url, link)
            XCTAssertEqual(r.from, a.node.deviceId)
            XCTAssertEqual(result.all, [], "nothing before the app answered")
            b.node.answerOpen(r.id, answer)
            b.node.answerOpen(r.id, .opened)
            a.waitUntil("answered") { result.all == [answer] }
        }
        let call = ask(a, "tel:+821055501234", on: b)
        b.node.answerOpen(try XCTUnwrap(request(at: b)).id, .opened)
        a.waitUntil("called") { call.all == [.opened] }
        try settle(a, b)
        XCTAssertFalse((a.node.snapshot().history + b.node.snapshot().history).contains { $0.clip.text == link }, "a link to open is not a clip")
    }

    func testRefusedWithoutAskingTheApp() throws {
        let a = try peer("Phone"), b = try peer("Mac", platform: "mac")
        pair(a, b)
        b.mark()
        func refused(_ url: String, _ why: String) {
            let result = ask(a, url, on: b)
            a.waitUntil(why) { result.all == [.refused] }
        }
        refused("file:///etc/passwd", "not a web link")
        refused("tel:112", "a computer does not call")
        b.node.setOpensLinks(false)
        refused(link, "the setting is off")
        b.node.setOpensLinks(true)
        b.node.setPolicy(SyncPolicy(receive: false), for: a.node.deviceId)
        refused(link, "receiving from this device is off")
        b.node.setPolicy(SyncPolicy(), for: a.node.deviceId)
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 0)
        let result = ask(a, link, on: b)
        b.node.answerOpen(try XCTUnwrap(request(at: b)).id, .opened)
        a.waitUntil("opened") { result.all == [.opened] }
    }

    func testFailsWithoutAnAnswer() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        pair(a, b); pair(a, c)
        // Another implementation could answer with a value this one does not know.
        let unknown = ask(a, link, on: b)
        let r = try XCTUnwrap(request(at: b))
        send(OpenResultMsg(id: r.id, result: "later"), from: b, to: a)
        a.waitUntil("unknown result") { unknown.all == [.failed] }
        b.node.answerOpen(r.id, .opened)
        // Only the device that was asked can answer.
        let silent = ask(a, link, on: b), asked = Date()
        let second = try XCTUnwrap(request(at: b))
        send(OpenResultMsg(id: second.id, result: "opened"), from: c, to: a)
        try settle(c, a)
        XCTAssertEqual(silent.all, [])
        a.waitUntil("no answer within 5 s") { silent.all == [.failed] }
        XCTAssertEqual(Date().timeIntervalSince(asked), 5, accuracy: 1)
        b.node.answerOpen(second.id, .opened)
        try settle(b, a)
        XCTAssertEqual(unknown.all + silent.all, [.failed, .failed], "a late answer changes nothing")
        let lost = ask(a, link, on: b)
        _ = request(at: b)
        b.goOffline(from: a)
        a.waitUntil("the session closed") { lost.all == [.failed] }
        let away = ask(a, link, on: b)
        a.waitUntil("not connected") { away.all == [.failed] }
        a.node.setPolicy(SyncPolicy(send: false), for: c.node.deviceId)
        let blocked = ask(a, link, on: c), long = ask(a, link + String(repeating: "x", count: 8192), on: c)
        a.waitUntil("not sent") { blocked.all == [.failed] && long.all == [.failed] }
        XCTAssertEqual(requests(at: c), 0)
    }

    func testARepeatedRequestIsOpenedOnce() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        b.mark()
        let id = newNearclipId()
        func again() -> Received<OpenResult> {
            let results = Received<OpenResult>()
            a.node.queue.sync {
                guard let s = a.node.online[b.node.deviceId] else { return }
                a.node.sentLinks[id] = NearclipNode.SentLink(session: s) { results.add($0) }
                s.sendJSON(OpenMsg(id: id, url: link, ageMs: 0))
            }
            return results
        }
        let first = again()
        a.node.queue.sync {}
        XCTAssertNotNil(b.wait("request") { if case .openRequest = $0 { return true }; return nil })
        // It comes again before the app has answered, and after.
        let second = again()
        try settle(a, b)
        XCTAssertEqual(second.all, [])
        b.node.answerOpen(id, .tap)
        a.waitUntil("answered") { second.all == [.tap] }
        let third = again()
        a.waitUntil("the same answer") { third.all == [.tap] }
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 1)
        XCTAssertEqual(first.all, [])
        // After ten minutes nothing is known about it any more.
        clock.advance(600_000)
        _ = again()
        b.waitUntil("asked again") { self.requests(at: b) == 2 }
    }

    func testAtMostTenRequestsAMinuteAndNoOldOnes() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock), c = try peer("Tablet", clock: clock)
        pair(b, a); pair(b, c)
        b.mark()
        for _ in 0..<13 { send(OpenMsg(id: newNearclipId(), url: link, ageMs: 0), from: a, to: b) }
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 10)
        send(OpenMsg(id: newNearclipId(), url: link, ageMs: 0), from: c, to: b)
        try settle(c, b)
        XCTAssertEqual(requests(at: b), 11, "every device has its own limit")
        clock.advance(60_000)
        for age: Int64 in [60_001, .max] { send(OpenMsg(id: newNearclipId(), url: link, ageMs: age), from: a, to: b) }
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 11, "asked more than a minute ago")
        for age: Int64? in [60_000, -5, nil] { send(OpenMsg(id: newNearclipId(), url: link, ageMs: age), from: a, to: b) }
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 14)
        // A device that never stops fills neither the memory nor the place of others.
        for _ in 0..<300 { send(OpenMsg(id: newNearclipId(), url: link, ageMs: 0), from: a, to: b) }
        try settle(a, b)
        let kept = b.node.queue.sync { b.node.askedLinks }
        XCTAssertEqual(kept.filter { $0.from == a.node.deviceId }.count, 100)
        XCTAssertEqual(kept.filter { $0.from == c.node.deviceId }.count, 1)
    }

    func testMalformedMessagesAreIgnored() throws {
        struct Raw: Encodable {
            var fields: [String: String]
            func encode(to encoder: Encoder) throws { try fields.encode(to: encoder) }
        }
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        b.mark()
        for fields in [["t": "open"], ["t": "open", "id": "../x", "url": link], ["t": "open", "id": newNearclipId()], ["t": "open", "id": newNearclipId(), "url": link, "ageMs": "soon"],
                       ["t": "open_result"], ["t": "open_result", "id": "x"], ["t": "status"], ["t": "status", "battery": "full"],
                       ["t": "imgtext"], ["t": "imgtext", "items": "none"]] {
            send(Raw(fields: fields), from: a, to: b)
        }
        try settle(a, b)
        XCTAssertEqual(requests(at: b), 0)
        XCTAssertEqual(b.node.snapshot().batteries, [:])
    }

    // MARK: §13.3 Battery level

    func testBatteryIsSentWhenItMatters() throws {
        let clock = FakeClock()
        let a = try peer("Phone", clock: clock), b = try peer("Mac", clock: clock)
        let id = a.node.deviceId
        func level() -> BatteryStatus? { b.node.snapshot().batteries[id] }
        a.node.setBattery(BatteryStatus(level: 82, charging: false))
        pair(a, b)
        b.wait("level after the welcome") { if case .peerStatus(id, let s) = $0, s == BatteryStatus(level: 82, charging: false) { return true }; return nil }
        XCTAssertEqual(level(), BatteryStatus(level: 82, charging: false))
        XCTAssertEqual(a.node.snapshot().batteries, [:], "a device without a battery sends nothing")

        clock.advance(120_000)
        a.node.setBattery(BatteryStatus(level: 78, charging: false))
        try settle(a, b)
        XCTAssertEqual(level()?.level, 82, "less than 5")
        a.node.setBattery(BatteryStatus(level: 77, charging: false))
        b.waitUntil("moved by 5") { level()?.level == 77 }
        // Within the minute after that only the last state counts, and it goes when the minute is over.
        a.node.setBattery(BatteryStatus(level: 77, charging: true))
        a.node.setBattery(BatteryStatus(level: 90, charging: true))
        clock.advance(45_000)
        a.node.setBattery(BatteryStatus(level: 91, charging: true))
        a.node.queue.sync { a.node.tick() }
        try settle(a, b)
        XCTAssertEqual(level(), BatteryStatus(level: 77, charging: false))
        clock.advance(15_000)
        b.wait("sent when the minute is over") { if case .peerStatus(id, let s) = $0, s == BatteryStatus(level: 91, charging: true) { return true }; return nil }
        // A change that was taken back in the meantime is not sent.
        b.mark()
        a.node.setBattery(BatteryStatus(level: 91, charging: false))
        a.node.setBattery(BatteryStatus(level: 91, charging: true))
        a.node.queue.sync {}
        clock.advance(60_000)
        a.node.queue.sync { a.node.tick() }
        try settle(a, b)
        XCTAssertEqual(b.count { if case .peerStatus = $0 { return true }; return false }, 0)

        b.mark()
        a.goOffline(from: b)
        XCTAssertNotNil(b.wait("unknown again") { if case .peerStatus(id, nil) = $0 { return true }; return nil })
        XCTAssertEqual(b.node.snapshot().batteries, [:])
        a.comeBack(to: b)
        b.waitUntil("a new session starts with the current level") { level() == BatteryStatus(level: 91, charging: true) }
    }

    func testLevelsOutOfRange() throws {
        let a = try peer("Phone"), b = try peer("Mac")
        a.node.setBattery(BatteryStatus(level: -1, charging: false))
        pair(a, b)
        b.mark()
        for level in [101, -1, .max] { send(StatusMsg(battery: level, charging: true), from: a, to: b) }
        send(StatusMsg(battery: nil, charging: true), from: a, to: b)
        try settle(a, b)
        XCTAssertEqual(b.count { if case .peerStatus = $0 { return true }; return false }, 0)
        for level in [0, 100] {
            send(StatusMsg(battery: level, charging: nil), from: a, to: b)
            b.waitUntil("level \(level)") { b.node.snapshot().batteries[a.node.deviceId] == BatteryStatus(level: level, charging: false) }
        }
    }

    // MARK: §13.6 Connection check

    private func check(_ p: Peer) -> (states: [String: ConnectionCheck], seconds: TimeInterval) {
        let results = Received<[ConnectionCheck]>(), started = Date()
        p.node.checkConnections { results.add($0) }
        p.waitUntil("checked") { !results.all.isEmpty }
        return (Dictionary(uniqueKeysWithValues: (results.all.first ?? []).map { ($0.id, $0) }), Date().timeIntervalSince(started))
    }

    func testCheckSaysWhyADeviceIsNotConnected() throws {
        let a = try peer("Mac")
        let connected = try peer("Connected"), off = try peer("Off"), silent = try peer("Silent"), moved = try peer("Moved"), foreign = try peer("Other key")
        for p in [connected, off, silent, moved, foreign] { pair(a, p) }
        off.node.stop(); silent.node.stop(); foreign.node.stop()
        // Left while this device was away, so nobody here knows. It answers with its new group.
        a.node.setPaused(true)
        moved.waitUntil("Mac away") { moved.node.snapshot().online.isEmpty }
        moved.node.leaveGroup()
        a.node.setPaused(false)
        a.node.connect(host: "127.0.0.1", port: connected.listening)
        a.waitUntil("connected") { a.node.snapshot().online.contains(connected.node.deviceId) }
        func seen(_ p: Peer, _ tag: String) -> (String, NearclipNode.Discovered) {
            (p.node.deviceId, .init(id: p.node.deviceId, name: p.name, platform: "mac", gt: tag, pm: false, endpoint: .hostPort(host: "127.0.0.1", port: 9)))
        }
        a.node.queue.sync { a.node.setDiscovered(Dictionary(uniqueKeysWithValues: [seen(silent, a.node.groupTag), seen(foreign, "0123456789abcdef")])) }
        let (states, seconds) = check(a)
        XCTAssertEqual(states[connected.node.deviceId], ConnectionCheck(id: connected.node.deviceId, state: .connected, route: .lan))
        XCTAssertEqual(states[off.node.deviceId]?.state, .missing)
        XCTAssertEqual(states[silent.node.deviceId]?.state, .blocked)
        XCTAssertEqual(states[moved.node.deviceId]?.state, .pairing, "answered group_mismatch")
        XCTAssertEqual(states[foreign.node.deviceId]?.state, .pairing, "reported by the repair state")
        XCTAssertEqual(states.count, 5)
        XCTAssertNil(states[off.node.deviceId]?.route)
        XCTAssertEqual(seconds, NearclipNode.checkTime, accuracy: 1)
    }

    func testCheckReconnectsAndEndsWhenAllAreConnected() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        XCTAssertEqual(check(a).states, [:], "no other devices")
        pair(a, b)
        XCTAssertLessThan(check(a).seconds, 2)
        a.goOffline(from: b)
        XCTAssertEqual(check(a).states[b.node.deviceId]?.state, .missing)
        XCTAssertLessThan(check(a).seconds, 2, "nothing to wait for while paused")
        a.node.setPaused(false)
        _ = a.listening
        // Its last attempts failed, so the next one would only come in minutes.
        a.node.queue.sync { a.node.backoff[b.node.deviceId] = (next: Date().addingTimeInterval(300), delay: 300) }
        let first = Received<[ConnectionCheck]>(), second = Received<[ConnectionCheck]>()
        let started = Date()
        a.node.checkConnections { first.add($0) }
        a.node.checkConnections { second.add($0) }
        a.waitUntil("both answered") { first.all.count == 1 && second.all.count == 1 }
        XCTAssertLessThan(Date().timeIntervalSince(started), 4)
        XCTAssertEqual(first.all, second.all)
        XCTAssertEqual(first.all.first?.map(\.state), [.connected])
        Thread.sleep(forTimeInterval: 0.2)
        XCTAssertEqual(first.all.count, 1)
    }
}
