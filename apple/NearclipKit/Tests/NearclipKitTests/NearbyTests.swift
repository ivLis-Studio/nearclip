import XCTest
@testable import NearclipKit

/// PROTOCOL.md §16.10, without Bluetooth: values that go from one bridge to the other.
final class NearbyTests: PeerTestCase {
    /// One end of a connection between two bridges.
    private final class Link: NearbyLink {
        let capacity: Int
        var other: Link?
        weak var bridge: NearbyBridge?
        /// The value with this number is lost.
        var losesAfter = Int.max
        /// How long a value takes.
        var pause: TimeInterval = 0
        private var values = 0

        init(_ capacity: Int, _ bridge: NearbyBridge) { (self.capacity, self.bridge) = (capacity, bridge) }

        func send(_ value: Data, done: @escaping (Bool) -> Void) {
            XCTAssertLessThanOrEqual(value.count, capacity)
            values += 1
            guard let other, let there = other.bridge else { return done(false) }
            if values != losesAfter { there.queue.async { there.received(value, on: other) } }
            bridge?.queue.asyncAfter(deadline: .now() + pause) { done(true) }
        }

        func close() {
            guard let other else { return }
            self.other = nil
            other.bridge?.queue.async { other.bridge?.closed(other) }
        }
    }

    /// The air between devices that know each other and have no network.
    private final class Radio {
        var bridges: [String: NearbyBridge] = [:]
        var links: [Link] = []
        var losesAfter = Int.max
        var pause: TimeInterval = 0
        /// Who is there instead of the one that is asked for, and who a bridge says it was. Without a tag that is a guess.
        var mistaken: [String: String] = [:]
        private(set) var met: [String] = []

        func add(_ p: Peer) {
            var own: NearbyBridge!
            own = NearbyBridge(node: p.node, queue: DispatchQueue(label: "bridge " + p.name)) { [weak self] member, done in
                guard let self, let there = self.bridges[self.mistaken[member] ?? member] else { return done(nil) }
                let a = Link(180, own), b = Link(509, there)
                (a.other, b.other, a.losesAfter) = (b, a, self.losesAfter)
                (a.pause, b.pause) = (self.pause, self.pause)
                self.links += [a, b]
                there.queue.async { there.accept(b) }
                done(a)
            }
            own.met = { [weak self] in self?.met.append($1) }
            bridges[p.node.deviceId] = own
            own.start()
        }
    }

    /// Without the ways they know on the network.
    private func part(_ a: Peer, _ b: Peer) {
        for (p, q) in [(a, b), (b, a)] {
            p.node.queue.sync {
                p.node.store.state.endpoints = [:]
                p.node.online[q.node.deviceId]?.close()
            }
        }
        for (p, q) in [(a, b), (b, a)] { p.waitUntil("apart") { p.node.queue.sync { p.node.online[q.node.deviceId] == nil } } }
    }

    private func waitForBridges(_ peers: Peer...) {
        for p in peers { p.waitUntil("the bridge") { p.node.queue.sync { p.node.nearby.bridge != nil && (p.node.nearby.listener?.port?.rawValue ?? 0) > 0 } } }
        // The bridge hears the port of the engine a moment later.
        Thread.sleep(forTimeInterval: 0.05)
    }

    private func route(_ a: Peer, _ b: Peer) -> PeerRoute? { a.node.queue.sync { a.node.online[b.node.deviceId]?.route } }

    func testWithoutANetwork() throws {
        let a = try peer("Mac", platform: "test"), b = try peer("Phone", platform: "test"), radio = Radio()
        pair(a, b)
        XCTAssertEqual(a.node.nearbyPlan()?.missing, [])
        part(a, b)
        let plan = try XCTUnwrap(a.node.nearbyPlan()), theirs = try XCTUnwrap(b.node.nearbyPlan())
        XCTAssertEqual(plan.missing, [b.node.deviceId])
        XCTAssertEqual(plan.members[theirs.service]?[theirs.tag], b.node.deviceId, "by its tag")
        let old = try XCTUnwrap(a.node.sendText("copied while nobody was there"))
        // Nothing happens without a bridge.
        a.node.noteNearby(b.node.deviceId)
        radio.add(a); radio.add(b)
        waitForBridges(a, b)
        a.mark(); b.mark()
        a.node.noteNearby(b.node.deviceId)
        b.wait("connected over Bluetooth") { if case .peerUp(let m, .nearby) = $0, m.id == a.node.deviceId { return true }; return nil }
        _ = arrived(b, old.id)
        let text = try XCTUnwrap(b.node.sendText(String(repeating: "가나다 ", count: 4_000)))
        XCTAssertEqual(arrived(a, text.id)?.0.clip.text, text.clip.text)
        // The formats stay behind when they are large.
        let html = "<b>" + String(repeating: "x", count: 250_000) + "</b>", plain = try XCTUnwrap(a.node.sendText("in bold", html: html)), short = try XCTUnwrap(a.node.sendText("short", html: "<b>short</b>"))
        XCTAssertNil(arrived(b, plain.id)?.0.clip.html)
        XCTAssertEqual(arrived(b, short.id)?.0.clip.html, "<b>short</b>")
        let small = try XCTUnwrap(a.node.sendImage(NCCrypto.random(120_000), mime: "image/png")), large = try XCTUnwrap(a.node.sendImage(NCCrypto.random(300_000), mime: "image/png"))
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-nearby-\(UUID().uuidString).bin")
        try NCCrypto.random(1_000).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let sent = try a.node.queueFile(file, to: b.node.deviceId)
        XCTAssertEqual(arrived(b, small.id, "a small image")?.0.clip.sha, small.clip.sha)
        try settle(a, b)
        XCTAssertNil(b.clip(large.id), "a large one waits")
        XCTAssertNil(b.node.fileTransferList().first { $0.id == sent })
        // A network takes over, and everything that waited follows.
        b.node.connect(host: "127.0.0.1", port: a.listening)
        for (p, q) in [(a, b), (b, a)] { p.waitUntil("on the network") { self.route(p, q) == .lan } }
        b.waitUntil("the large image") { b.clip(large.id) != nil }
        b.waitUntil("the file") { b.node.fileTransferList().first { $0.id == sent }?.inLibrary == true }
        a.waitUntil("nobody keeps the connection open") { radio.links.allSatisfy { $0.other == nil } }
        XCTAssertEqual(b.count { if case .peerDown = $0 { return true }; return false }, 0, "it was there all the time")
    }

    /// A device in the middle that gets a long history does not hand it on over Bluetooth.
    func testOnlyWhatIsNewIsPassedOn() throws {
        let a = try peer("Mac", platform: "test"), b = try peer("Phone", platform: "test"), c = try peer("PC", platform: "test"), radio = Radio()
        pair(a, b); pair(a, c)
        for (p, q) in [(b, a), (c, a), (c, b)] { p.waitUntil("known") { p.node.snapshot().members.contains { $0.id == q.node.deviceId && !$0.removed } } }
        c.node.setPaused(true)
        part(a, b)
        radio.add(a); radio.add(b)
        waitForBridges(a, b)
        a.node.noteNearby(b.node.deviceId)
        a.waitUntil("connected") { self.route(a, b) == .nearby }
        c.node.fill(40, days: 3)
        let recent = try XCTUnwrap(c.node.sendText("copied just now"))
        c.node.setPaused(false)
        c.node.connect(host: "127.0.0.1", port: a.listening)
        a.waitUntil("everything") { a.node.snapshot().history.count >= 41 }
        b.waitUntil("the new one") { b.clip(recent.id) != nil }
        try settle(a, b)
        let old = b.node.snapshot().history.filter { $0.clip.text?.hasPrefix("filled") == true && $0.orderingTs < nowMs() - NearclipNode.nearbyAge - 60_000 }
        XCTAssertEqual(old.map(\.clip.text), [])
    }

    /// The history goes one item after another, and what is copied meanwhile comes in between.
    func testANewCopyDoesNotWaitForTheHistory() throws {
        let a = try peer("Mac", platform: "test"), b = try peer("Phone", platform: "test"), radio = Radio()
        pair(a, b)
        part(a, b)
        let old = try (0..<12).map { try XCTUnwrap(a.node.sendText("\($0) " + String(repeating: "x", count: 15_000))) }
        radio.pause = 0.003
        radio.add(a); radio.add(b)
        waitForBridges(a, b)
        a.node.noteNearby(b.node.deviceId)
        func there() -> Int { old.filter { b.clip($0.id) != nil }.count }
        b.waitUntil("the first of them") { there() > 0 }
        let before = there(), new = try XCTUnwrap(a.node.sendText("copied meanwhile"))
        _ = arrived(b, new.id)
        XCTAssertLessThan(there() - before, 6, "it waited")
        b.waitUntil("all of them") { old.allSatisfy { b.clip($0.id) != nil } }
    }

    func testAnotherOneThanWasThought() throws {
        let a = try peer("Mac", platform: "test"), b = try peer("Phone", platform: "test"), c = try peer("PC", platform: "test"), radio = Radio()
        pair(a, b); pair(a, c)
        for p in [b, c] { p.node.setPaused(true); part(a, p) }
        radio.mistaken = [b.node.deviceId: c.node.deviceId]
        for p in [a, b, c] { radio.add(p) }
        c.node.setPaused(false)
        waitForBridges(a, c)
        a.node.noteNearby(b.node.deviceId)
        a.waitUntil("the other one") { self.route(a, c) == .nearby }
        XCTAssertNil(route(a, b))
        let own = try XCTUnwrap(radio.bridges[a.node.deviceId])
        a.waitUntil("who it was") { own.queue.sync { radio.met } == [c.node.deviceId] }
    }

    func testALostValueEndsTheConnection() throws {
        let a = try peer("Mac", platform: "test"), b = try peer("Phone", platform: "test"), radio = Radio()
        pair(a, b)
        part(a, b)
        radio.losesAfter = 60
        radio.add(a); radio.add(b)
        waitForBridges(a, b)
        a.node.noteNearby(b.node.deviceId)
        a.waitUntil("connected") { self.route(a, b) == .nearby }
        let text = try XCTUnwrap(a.node.sendText(String(repeating: "x", count: 40_000)))
        a.waitUntil("closed") { self.route(a, b) == nil }
        XCTAssertNil(b.clip(text.id), "nothing is made of what came after it")
        // The next one has all of it.
        radio.losesAfter = .max
        a.node.queue.sync { a.node.nearby.seen = [:] }
        a.node.noteNearby(b.node.deviceId)
        b.waitUntil("the text") { b.clip(text.id)?.clip.text == text.clip.text }
    }

    /// Over the peer-to-peer Wi-Fi of the system, which one Mac also has with itself.
    func testAppleDevicesFindEachOtherDirectly() throws {
        var hasNetwork = true
        let a = try peer("Mac", platform: "mac") { $0.lanDial = hasNetwork }, b = try peer("iPhone", platform: "ios") { $0.lanDial = hasNetwork }, radio = Radio()
        pair(a, b)
        hasNetwork = false
        try a.restart()
        try b.restart()
        XCTAssertNil(route(a, b))
        radio.add(a); radio.add(b)
        waitForBridges(a, b)
        a.node.noteNearby(b.node.deviceId)
        b.node.noteNearby(a.node.deviceId)
        a.waitUntil("directly", timeout: 30) { a.node.queue.sync { a.node.online[b.node.deviceId]?.conn.isPeerToPeer == true } }
        let large = try XCTUnwrap(a.node.sendImage(NCCrypto.random(400_000), mime: "image/png"))
        b.waitUntil("a large image") { b.clip(large.id) != nil }
        // It ends when nobody needs it any more.
        a.node.queue.sync { a.node.nearby.direct.until = .distantPast; a.node.tick() }
        XCTAssertNotNil(a.node.queue.sync { a.node.nearby.direct.listener }, "not while it is used")
        part(a, b)
        a.node.queue.sync { a.node.tick() }
        XCTAssertNil(a.node.queue.sync { a.node.nearby.direct.listener })
    }
}
