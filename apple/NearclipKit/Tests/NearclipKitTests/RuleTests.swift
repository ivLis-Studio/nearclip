import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.5 between real nodes: what a device of the group gets.
final class RuleTests: PeerTestCase {
    /// A local time that starts at a weekday and minute and runs with the clock of the test.
    private func wall(_ clock: FakeClock, _ weekday: Int, _ minute: Int) -> @Sendable (Int64) -> (weekday: Int, minute: Int) {
        let start = clock.now
        return { ms in
            let week = 7 * 1440, now = ((weekday - 1) * 1440 + minute + Int(((ms - start) / 60_000)) + 10 * week) % week
            return (now / 1440 + 1, now % 1440)
        }
    }

    private func device(_ name: String, app: String = "1.7.0", clock: FakeClock? = nil, _ more: @escaping (inout NearclipNode.Config) -> Void = { _ in }) throws -> Peer {
        try peer(name, clock: clock) { $0.appVersion = app; more(&$0) }
    }

    private func rule(_ p: Peer, _ of: Peer) -> DeviceRule { p.node.rule(for: of.node.deviceId) }
    private func set(_ rule: DeviceRule?, _ of: Peer, on a: Peer, everywhere: [Peer]) {
        a.node.setRule(rule, for: of.node.deviceId)
        for p in [a] + everywhere { p.waitUntil("rule") { self.rule(p, of) == rule ?? DeviceRule() } }
    }
    private func item(_ of: Peer, _ ts: Int64, _ kinds: [RuleKind]?) -> RuleItem { RuleItem(device: of.node.deviceId, ts: ts, rule: DeviceRule(kinds: kinds)) }
    private let links = DeviceRule(kinds: [.link])

    // MARK: The rules themselves

    func testTheNewestRuleWinsAndStays() throws {
        let clock = FakeClock()
        let a = try device("Mac", clock: clock), b = try device("Phone", clock: clock)
        pair(a, b)
        set(links, b, on: a, everywhere: [b])
        let ts = try XCTUnwrap(a.node.ruleItems().first).ts
        // An older one, and another one of the same moment with a smaller key.
        send(RulesMsg(items: [item(b, ts - 1, [.text])]), from: b, to: a)
        send(RulesMsg(items: [item(b, ts, [.image])]), from: b, to: a)
        try settle(a, b)
        a.node.queue.sync {}
        XCTAssertEqual(rule(a, b), links)
        // A device whose clock is ahead does not lock the rule.
        send(RulesMsg(items: [item(b, ts + 9_000_000, [.code])]), from: b, to: a)
        a.waitUntil("from the future") { self.rule(a, b).kinds == [.code] }
        set(DeviceRule(kinds: []), b, on: a, everywhere: [b])
        XCTAssertEqual(a.node.ruleItems().first?.ts, ts + 9_000_001)
        // Removed is a change like any other: it reaches a device that was away and still has the rule.
        b.goOffline(from: a)
        a.node.setRule(nil, for: b.node.deviceId)
        b.comeBack(to: a)
        b.waitUntil("removed") { self.rule(b, b).isEmpty }
        XCTAssertEqual(b.node.rules(), [:])
        XCTAssertEqual(b.node.ruleItems().count, 1)
        b.node.setRule(DeviceRule(when: RuleTimes(days: [5, 1, 5], from: 5, to: 5)), for: b.node.deviceId)
        try b.restart()
        XCTAssertEqual(rule(b, b), DeviceRule(when: RuleTimes(days: [1, 5], from: 5, to: 5)))
        XCTAssertEqual(b.node.snapshot().rules, [b.node.deviceId: rule(b, b)])
    }

    /// Two devices that were apart can both change a rule in the same moment, for example right after one from a clock that is ahead.
    func testOfTwoRulesOfTheSameMomentTheSameOneStaysEverywhere() throws {
        let clock = FakeClock()
        let a = try device("Mac", clock: clock), b = try device("Phone", clock: clock), c = try device("Tablet", clock: clock)
        pair(a, b); pair(a, c)
        set(links, c, on: a, everywhere: [b, c])
        // Both of the next changes get the time right after this one.
        let ahead = try XCTUnwrap(a.node.ruleItems().first).ts + 9_000_000
        send(RulesMsg(items: [item(c, ahead, [.code])]), from: c, to: a)
        for p in [a, b] { p.waitUntil("from the future") { self.rule(p, c).kinds == [.code] } }
        b.goOffline(from: a)
        let hours = DeviceRule(when: RuleTimes(days: [1], from: 540, to: 1080))
        a.node.setRule(hours, for: c.node.deviceId)
        b.node.setRule(DeviceRule(kinds: [.text, .image]), for: c.node.deviceId)
        c.waitUntil("the hours") { self.rule(c, c) == hours }
        XCTAssertEqual(rule(b, c).kinds, [.text, .image])
        XCTAssertEqual(a.node.ruleItems().map(\.ts), b.node.ruleItems().map(\.ts))
        b.comeBack(to: a)
        for p in [a, b, c] { p.waitUntil("the same rule") { self.rule(p, c).kinds == [.text, .image] } }
        XCTAssertNil(rule(b, c).when)
    }

    func testMalformedRulesAreLeftOutOneByOne() throws {
        let a = try device("Mac"), b = try device("Phone")
        pair(a, b)
        let me = a.node.deviceId, other = b.node.deviceId
        for bad in [#"{"t":"rules"}"#, #"{"t":"rules","items":7}"#, #"{"t":"rules","items":{"device":"\#(me)","ts":5}}"#] { send(json: bad, from: b, to: a) }
        send(json: """
            {"t":"rules","items":[7,null,[],{"ts":5,"kinds":[]},{"device":7,"ts":5,"kinds":[]},{"device":"\(other)","kinds":[]},{"device":"\(other)","ts":"5","kinds":[]},
            {"device":"\(other)","ts":0,"kinds":[]},{"device":"\(other)","ts":\(Int64.max),"kinds":[]},{"device":"\(other)","ts":5.5,"kinds":[]},{"device":"\(newNearclipId())","ts":5,"kinds":[]},
            {"device":"\(other)","ts":5,"kinds":"link"},{"device":"\(other)","ts":5,"when":{"days":[8],"from":0,"to":5}},
            {"device":"\(me.uppercased())","ts":5,"kinds":["video","link"],"when":null,"more":{}}]}
            """, from: b, to: a)
        a.waitUntil("the good one counts") { self.rule(a, a) == self.links }
        XCTAssertEqual(a.node.ruleItems().map(\.device), [me])
        send(RulesMsg(items: (0..<NearclipNode.maxRules).map { _ in RuleItem(device: newNearclipId(), ts: 5, rule: links) } + [item(b, 5, [.link])]), from: b, to: a)
        try settle(b, a)
        XCTAssertEqual(a.node.ruleItems().count, 1)
        // What makes no sense cannot be set here either.
        a.node.setRule(DeviceRule(when: RuleTimes(days: [], from: 0, to: 0)), for: other)
        a.node.setRule(links, for: newNearclipId())
        a.node.queue.sync {}
        XCTAssertEqual(a.node.ruleItems().count, 1)
    }

    func testRulesGoWithTheirDevices() throws {
        let a = try device("Mac"), b = try device("Phone"), c = try device("Tablet")
        pair(a, b); pair(a, c)
        b.node.connect(host: "127.0.0.1", port: c.listening)
        set(links, b, on: a, everywhere: [b, c])
        set(links, c, on: a, everywhere: [b, c])
        set(DeviceRule(kinds: [.text]), a, on: a, everywhere: [b, c])
        a.node.removeMember(b.node.deviceId)
        for p in [a, c] { p.waitUntil("without the phone's rule") { p.node.rules().keys.sorted() == [a.node.deviceId, c.node.deviceId].sorted() } }
        // The device that is alone now keeps what it gets, and nothing about the others.
        b.waitUntil("alone") { b.node.rules() == [b.node.deviceId: self.links] }
        a.waitUntil("back after the new key") { a.node.snapshot().online.contains(c.node.deviceId) }
        // Its rule comes back with it.
        pair(a, b)
        for p in [a, c] { p.waitUntil("with its rule") { self.rule(p, b) == self.links } }
        b.waitUntil("the union") { b.node.rules().count == 3 }
        c.node.leaveGroup()
        c.waitUntil("left") { c.node.rules() == [c.node.deviceId: self.links] }
        a.waitUntil("gone") { a.node.rules()[c.node.deviceId] == nil }
    }

    func testMergingTakesTheRulesOfBothGroups() throws {
        let a = try device("A"), x = try device("X"), b = try device("B"), y = try device("Y")
        pair(a, x); pair(b, y)
        set(links, x, on: a, everywhere: [x])
        set(DeviceRule(kinds: [.image]), y, on: y, everywhere: [b])
        set(DeviceRule(kinds: [.text]), b, on: b, everywhere: [y])
        a.mark(); b.mark()
        a.node.pairWithCode(host: "127.0.0.1", port: b.listening, includeHistory: false)
        b.wait("prompt") { if case .pairPrompt = $0 { return true }; return nil }
        b.node.answerPairPrompt(accept: true)
        a.node.confirmOffer(code: a.wait("confirmation") { if case .pairCode(let code, _, true, _) = $0 { return code }; return nil } ?? "")
        let want = [x.node.deviceId: links, y.node.deviceId: DeviceRule(kinds: [.image]), b.node.deviceId: DeviceRule(kinds: [.text])]
        for p in [a, b] { p.waitUntil("the rules of both", timeout: 30) { p.node.rules() == want } }
        for p in [x, y] { p.node.connect(host: "127.0.0.1", port: a.listening) }
        for p in [x, y] { p.waitUntil("everywhere", timeout: 30) { p.node.rules() == want } }
    }

    // MARK: Keeping to them

    func testARuleHoldsForEverythingAboutAClip() throws {
        let a = try device("Mac"), b = try device("Phone")
        pair(a, b)
        let before = try XCTUnwrap(a.node.sendText("before the rule")), link = try XCTUnwrap(a.node.sendText("https://example.com/1"))
        _ = arrived(b, link.id)
        set(links, b, on: a, everywhere: [b])
        // A text that the phone has already stays there, but nothing more about it follows.
        a.node.setPinned(true, id: before.id)
        a.node.setFolder([before.id, link.id], "Folder")
        a.node.setPinned(true, id: link.id)
        a.node.setTitle(link.id, "Title")
        b.waitUntil("the link's folder, pin and title") { b.clip(link.id).map { $0.folder == "Folder" && $0.pinned && $0.title == "Title" } == true }
        XCTAssertEqual(b.clip(before.id)?.pinned, false)
        XCTAssertNil(b.clip(before.id)?.folder)
        // Nor with a new session.
        let text = try XCTUnwrap(a.node.sendText("after the rule")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png"))
        a.node.storeImageText("text in the image", for: image.id)
        b.goOffline(from: a); b.comeBack(to: a)
        let last = try XCTUnwrap(a.node.sendText("https://example.com/2"))
        _ = arrived(b, last.id)
        XCTAssertNil(b.clip(text.id)); XCTAssertNil(b.clip(image.id))
        XCTAssertEqual(b.clip(before.id)?.pinned, false)
        XCTAssertNil(b.node.queue.sync { b.node.store.state.pendingPins?[before.id] ?? b.node.store.state.pendingPins?[text.id] })
        // By hand it goes there, also what the phone sends stays free.
        let hand = try XCTUnwrap(a.node.sendText("by hand", recipients: [b.node.deviceId], requestReceipt: true))
        a.waitUntil("received") { a.clip(hand.id)?.delivered == true }
        let own = try XCTUnwrap(b.node.sendText("from the phone"))
        _ = arrived(a, own.id)
        XCTAssertTrue(a.node.gets(.link, device: b.node.deviceId))
        XCTAssertFalse(a.node.gets(.image, device: b.node.deviceId))
        XCTAssertTrue(a.node.gets(.image, device: a.node.deviceId))
    }

    /// A copy for everybody asks for a receipt when there is only one other device. That does not make it one for this device.
    func testACopyForEverybodyIsNotSentByHand() throws {
        let a = try device("Phone"), b = try device("Mac")
        pair(a, b)
        set(links, b, on: a, everywhere: [b])
        let text = try XCTUnwrap(a.node.sendText("pasted", requestReceipt: true)), link = try XCTUnwrap(a.node.sendText("https://example.com", requestReceipt: true))
        a.waitUntil("the link is received") { a.clip(link.id)?.delivered == true }
        XCTAssertNil(a.clip(text.id)?.clip.receipt)
        XCTAssertNil(b.clip(text.id))
    }

    /// By hand is what asks for a receipt and names this one device. Anything else could go past the rule of every device.
    func testAReceiptAloneIsNoWayAroundARule() throws {
        let a = try device("Hostile"), b = try device("Mac"), c = try device("Phone")
        pair(b, a); pair(b, c)
        set(links, a, on: b, everywhere: [])
        set(links, c, on: b, everywhere: [a, c])
        /// What the first device sends as it is, in place of what its own engine would make of it.
        func clip(_ text: String, _ recipients: [String]?) -> ClipMsg {
            ClipMsg(live: true, clip: Clip(id: newNearclipId(), ts: nowMs(), src: a.node.deviceId, kind: "text", text: text, recipients: recipients, receipt: true), ageMs: 0)
        }
        let everybody = clip("to everybody", nil), both = clip("to both", [b.node.deviceId, c.node.deviceId]), hand = clip("by hand", [b.node.deviceId])
        for m in [everybody, both, hand] { send(m, from: a, to: b) }
        _ = arrived(b, hand.clip.id)
        try settle(b, c)
        XCTAssertNotNil(b.clip(everybody.clip.id), "this device has no rule")
        for m in [everybody, both] { XCTAssertNil(c.clip(m.clip.id), "passed on in spite of the rule") }
        // The same when it comes from the sender itself.
        a.node.connect(host: "127.0.0.1", port: c.listening)
        a.waitUntil("connected") { a.node.snapshot().online.contains(c.node.deviceId) }
        let direct = clip("to everybody again", nil), asked = clip("by hand", [c.node.deviceId])
        for m in [direct, both, asked] { send(m, from: a, to: c) }
        _ = arrived(c, asked.clip.id)
        for m in [direct, both] { XCTAssertNil(c.clip(m.clip.id)) }
    }

    /// Devices before 1.7 do not know the rules, so the origin's allowlist keeps them from passing a clip on.
    func testOlderDevicesAreLeftOutOfTheAllowlist() throws {
        let a = try device("Mac"), old = try device("Old phone", app: "1.6.0"), new = try device("New phone"), none = try device("Tablet", app: "dev")
        for p in [old, new, none] { pair(a, p) }
        for p in [old, new, none] { set(links, p, on: a, everywhere: []) }
        XCTAssertEqual(try XCTUnwrap(a.node.sendText("text")).clip.recipients, [new.node.deviceId])
        XCTAssertNil(try XCTUnwrap(a.node.sendText("https://example.com")).clip.recipients)
        XCTAssertNil(try XCTUnwrap(a.node.saveSnippet("https://example.com/snippet")).clip.recipients)
        set(nil, old, on: a, everywhere: []); set(nil, none, on: a, everywhere: [])
        XCTAssertNil(try XCTUnwrap(a.node.sendText("text again")).clip.recipients)
    }

    /// An older sender does not know the rule, so the device keeps to it by itself: no tombstone, nothing passed on, and it
    /// does not ask for the same thing again.
    func testADeviceKeepsToItsOwnRule() throws {
        let a = try device("Old Mac"), b = try device("Phone"), c = try device("Tablet")
        pair(b, a); pair(b, c)
        set(links, b, on: b, everywhere: [a, c])
        /// The Mac forgets the rule, as if it had never understood it.
        func forget() { a.node.queue.sync { a.node.store.state.rules = nil } }
        forget()
        b.mark()
        let text = try XCTUnwrap(a.node.sendText("text")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png", id: a.node.announceImage()))
        let link = try XCTUnwrap(a.node.sendText("https://example.com"))
        _ = arrived(c, link.id)
        for p in [b, c] { XCTAssertNil(p.clip(text.id)); XCTAssertNil(p.clip(image.id)) }
        XCTAssertEqual(b.count { if case .transfer = $0 { return true }; return false }, 0, "an image that is not kept is not shown either")
        XCTAssertTrue(b.node.queue.sync { b.node.store.state.tombstones.isEmpty })
        let now = nowMs()
        b.node.queue.sync {
            XCTAssertFalse(b.node.wants(InvEntry(id: text.id, ts: now, ageMs: 5), now: now), "refused once already")
            XCTAssertTrue(b.node.wants(InvEntry(id: newNearclipId(), ts: now, ageMs: 5), now: now), "it could be a link")
            XCTAssertFalse(b.node.wants(InvEntry(id: newNearclipId(), ts: now, ageMs: 5, k: "image"), now: now), "an image never is")
        }
        // Copied files are declined, so that they do not wait on the other side for ever.
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-rule-\(UUID().uuidString).txt")
        try Data("x".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let ids = try a.node.offerCopiedFiles([file]).ids
        a.waitUntil("declined") { a.node.fileTransferList().first { ids.contains($0.id) }?.status == .declined }
        XCTAssertEqual(b.node.fileTransferList().count, 0)
        let sent = try a.node.queueFile(file, to: b.node.deviceId)
        a.waitUntil("by hand") { a.node.fileTransferList().first { $0.id == sent }?.status == .completed }
        XCTAssertNotNil(arrived(b, try XCTUnwrap(a.node.sendText("by hand", recipients: [b.node.deviceId], requestReceipt: true)).id))
        // Without the rule, what was refused may come after all.
        a.goOffline(from: b)
        b.node.setRule(nil, for: b.node.deviceId)
        a.comeBack(to: b)
        b.waitUntil("everything again") { b.clip(text.id) != nil && b.clip(image.id) != nil }
    }

    func testCopiedBatchesGoOnlyWhereFilesMayGo() throws {
        let a = try device("Mac"), b = try device("Other Mac"), c = try device("Windows")
        pair(a, b); pair(a, c)
        set(links, b, on: a, everywhere: [])
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-rule-\(UUID().uuidString).txt")
        try Data("x".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        XCTAssertEqual(try a.node.offerCopiedFiles([file]).ids.count, 1)
        c.waitUntil("there") { c.node.fileTransferList().first?.status == .completed }
        XCTAssertEqual(b.node.fileTransferList().count, 0)
    }

    /// Files that wait are offered again with every new session, and the rule can be another one by then.
    func testABatchThatWaitsGoesNoLongerWhereFilesMayNotGo() throws {
        let a = try device("Mac"), b = try device("Other Mac")
        pair(a, b)
        b.node.setAutoReceive(wifi: 0, mobile: 0)
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-rule-\(UUID().uuidString).txt")
        try Data("x".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let copied = try XCTUnwrap(a.node.offerCopiedFiles([file]).ids.first), sent = try a.node.queueFile(file, to: b.node.deviceId)
        func status(_ p: Peer, _ id: String) -> FileTransfer.Status? { p.node.fileTransferList().first { $0.id == id }?.status }
        b.waitUntil("both wait") { status(b, copied) == .offered && status(b, sent) == .offered }
        b.goOffline(from: a)
        a.node.setRule(links, for: b.node.deviceId)
        b.comeBack(to: a)
        a.waitUntil("over") { status(a, copied) == .cancelled }
        b.waitUntil("here too") { status(b, copied) == .cancelled }
        // What was sent by hand still waits for the answer.
        XCTAssertEqual(status(a, sent), .waiting)
        XCTAssertTrue(b.node.acceptFile(sent))
        a.waitUntil("arrived") { status(a, sent) == .completed }
    }

    // MARK: Hours

    func testTheTimeOfTheCopyDecides() throws {
        let clock = FakeClock(), time = wall(clock, 1, 535)
        let a = try device("Mac", clock: clock) { $0.localTime = time }, b = try device("Phone", clock: clock) { $0.localTime = time }
        pair(a, b)
        let work = DeviceRule(when: RuleTimes(days: [1, 2, 3, 4, 5], from: 540, to: 1080))
        set(work, b, on: a, everywhere: [b])
        let early = try XCTUnwrap(a.node.sendText("before work")), snippet = try XCTUnwrap(a.node.saveSnippet("not copied"))
        _ = arrived(b, snippet.id, "snippet")
        XCTAssertNil(b.clip(early.id))
        // Neither when the time has come nor after being away.
        clock.advance(10 * 60_000)
        let during = try XCTUnwrap(a.node.sendText("at work"))
        _ = arrived(b, during.id)
        a.node.setPinned(true, id: early.id)
        b.goOffline(from: a); b.comeBack(to: a)
        try settle(a, b)
        XCTAssertNil(b.clip(early.id))
        // The device itself is less strict by two minutes, for a sender whose clock is off.
        let start = clock.now
        b.node.queue.sync {
            func gets(_ minutes: Int64, _ c: Clip) -> Bool { b.node.obeysRule(of: b.node.deviceId, c, order: start + minutes * 60_000, slack: NearclipNode.ruleSlack) }
            XCTAssertFalse(gets(-8, during.clip)); XCTAssertTrue(gets(-7, during.clip), "8:58")
            XCTAssertTrue(gets(536, during.clip), "18:01"); XCTAssertFalse(gets(537, during.clip))
            XCTAssertTrue(gets(-300, snippet.clip))
            var hand = during.clip
            (hand.receipt, hand.recipients) = (true, [b.node.deviceId])
            XCTAssertTrue(gets(-300, hand))
        }
        // An image that is announced within the hours and copied after them does not leave a transfer behind.
        clock.advance((1080 - 545) * 60_000 - 20_000)
        b.mark()
        let id = a.node.announceImage()
        b.wait("announced") { if case .transfer(let t) = $0, t.id == id, t.state == .preparing { return true }; return nil }
        clock.advance(40_000)
        _ = try XCTUnwrap(a.node.sendImage(NCCrypto.random(500), mime: "image/png", id: id))
        b.wait("cancelled") { if case .transfer(let t) = $0, t.id == id, t.state == .failed, t.reason == "cancelled" { return true }; return nil }
    }

    func testTheRealLocalTime() throws {
        let node = try device("Mac").node
        let monday = DateComponents(calendar: Calendar(identifier: .gregorian), year: 2026, month: 12, day: 28, hour: 9, minute: 5, second: 59)
        let at = Int64(try XCTUnwrap(monday.date).timeIntervalSince1970 * 1000)
        XCTAssertTrue(node.config.localTime(at) == (weekday: 1, minute: 545))
        XCTAssertTrue(node.config.localTime(at + 6 * 86_400_000) == (weekday: 7, minute: 545))
    }
}
