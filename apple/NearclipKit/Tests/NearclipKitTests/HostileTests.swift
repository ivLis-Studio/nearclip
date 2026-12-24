import XCTest
@testable import NearclipKit

/// What no version of the app sends and another member of the group could: numbers from the ends of their range and lists that repeat
/// themselves. A calculation with such a number would end the app, again at every start.
final class HostileTests: PeerTestCase {
    private let ends = ["-9223372036854775808", "-1", "9223372036854775807", "9007199254740992"]

    private func reconnect(_ a: Peer, _ b: Peer) throws {
        b.node.connect(host: "127.0.0.1", port: a.listening)
        b.wait("back") { if case .peerUp = $0 { return true }; return nil }
        try settle(a, b); try settle(b, a)
    }

    func testClipsFromTheEndsOfTime() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        // Kept for ever, so that nothing goes because of its age.
        b.node.setRetention(textDays: 0, imageDays: 0)
        let me = a.node.deviceId, ids = ends.map { _ in newNearclipId() }, pinned = ends.map { _ in newNearclipId() }
        for (i, ts) in ends.enumerated() {
            for (extra, end) in [("", ""), (#","otp":true"#, ""), (#","sensitive":"card""#, "")] {
                send(json: #"{"t":"clip","live":true,"clip":{"id":"\#(newNearclipId())","ts":\#(ts),"src":"\#(me)","kind":"text","text":"x"\#(extra)}\#(end)}"#, from: a, to: b)
            }
            send(json: #"{"t":"clip","live":false,"clip":{"id":"\#(ids[i])","ts":\#(ts),"src":"\#(me)","kind":"text","text":"text \#(i)"}}"#, from: a, to: b)
            send(json: #"{"t":"clip","live":false,"ageMs":\#(ts),"clip":{"id":"\#(pinned[i])","ts":\#(ts),"src":"\#(me)","kind":"text","text":"pinned \#(i)"},"pin":{"pinned":true,"ts":5}}"#, from: a, to: b)
        }
        try settle(a, b)
        func check(_ ids: [String]) {
            for id in ids { XCTAssertTrue((0...nowMs()).contains(b.clip(id)?.orderingTs ?? -1)) }
            XCTAssertFalse(b.node.snapshot().history.contains { $0.clip.isCode })
        }
        check(ids + pinned)
        // The inventory tells the age of each one, and so does the clip when it is passed on.
        b.goOffline(from: a); b.comeBack(to: a)
        try settle(b, a)
        try b.restart()
        try reconnect(a, b)
        check(pinned)
    }

    /// Versions before 1.7 stored such a time as it was.
    func testAStoredClipFromTheEndOfTime() throws {
        var sc = StoredClip(clip: Clip(id: newNearclipId(), ts: .min, src: newNearclipId(), kind: "text", text: "x"), groupId: "", pinned: true, receivedAt: 5, localOrder: .min)
        sc.pinTs = .max
        let loaded = try JSONDecoder().decode(StoredClip.self, from: JSONEncoder().encode(sc))
        XCTAssertEqual(loaded.orderingTs, 0)
        XCTAssertEqual(loaded.clip.ts, 0)
        let a = try peer("Mac")
        XCTAssertEqual(a.node.timeOfChange(after: loaded.pinTs), Wire.maxTime)
        XCTAssertLessThanOrEqual(a.node.timeOfChange(after: .min), nowMs())
        a.node.queue.sync {
            a.node.store.add(sc, blob: nil)
            a.node.store.state.tombstones[newNearclipId()] = .max
        }
        try a.restart()
        // As if it had been pinned long ago: any change made now comes after it, here and elsewhere.
        XCTAssertEqual(a.clip(sc.id)?.pinTs, 1)
        a.waitUntil("a deletion that expires") { a.node.queue.sync { a.node.store.state.tombstones.values.allSatisfy { $0 <= nowMs() } } }
    }

    func testListsWithTimesFromTheEndsOfTheirRange() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let known = try XCTUnwrap(a.node.sendText("known"))
        _ = arrived(b, known.id)
        for ts in ends {
            let one = newNearclipId()
            send(json: #"{"t":"inv","clips":[{"id":"\#(known.id)","ts":\#(ts),"ageMs":\#(ts),"pinned":true,"pinTs":\#(ts),"folder":"x","folderTs":\#(ts)},{"id":"\#(one)","ts":\#(ts)},{"id":"\#(newNearclipId())","ts":5,"ageMs":\#(ts),"k":"image","pinned":true,"pinTs":\#(ts)}],"dels":[{"id":"\#(newNearclipId())","ts":\#(ts)}]}"#, from: a, to: b)
            send(json: #"{"t":"pin","items":[{"id":"\#(known.id)","pinned":true,"ts":\#(ts)},{"id":"\#(one)","pinned":true,"ts":\#(ts)}]}"#, from: a, to: b)
            send(json: #"{"t":"rules","items":[{"device":"\#(b.node.deviceId)","ts":\#(ts),"kinds":[]}]}"#, from: a, to: b)
            send(json: #"{"t":"folder","items":[{"id":"\#(known.id)","name":"x","ts":\#(ts)}]}"#, from: a, to: b)
            send(json: #"{"t":"open","id":"\#(newNearclipId())","url":"x","ageMs":\#(ts)}"#, from: a, to: b)
            send(json: #"{"t":"file_offer","id":"\#(newNearclipId())","name":"x","size":\#(ts),"sha":"\#(String(repeating: "0", count: 64))","clip":{"batch":"\#(one)","count":\#(ts),"total":\#(ts),"ageMs":\#(ts)}}"#, from: a, to: b)
        }
        try settle(a, b)
        XCTAssertEqual(b.clip(known.id)?.pinned, false)
        XCTAssertNil(b.clip(known.id)?.folder)
        XCTAssertEqual(b.node.rules(), [:])
        XCTAssertNil(b.node.queue.sync { b.node.store.state.pendingPins })
        try b.restart()
        try reconnect(a, b)
    }

    func testAMemberFromTheEndOfTime() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        pair(a, b); pair(a, c)
        b.node.connect(host: "127.0.0.1", port: c.listening)
        c.waitUntil("knows the phone") { c.node.snapshot().online.contains(b.node.deviceId) }
        let known = try XCTUnwrap(b.node.snapshot().members.first { $0.id == c.node.deviceId })
        func record(_ name: String, _ ts: String) -> String { #"{"id":"\#(c.node.deviceId)","name":"\#(name)","platform":"cli","addedAt":\#(ts),"updatedAt":\#(ts),"removed":false}"# }
        for ts in ends { send(json: #"{"t":"members","members":[\#(record("Forever", ts))]}"#, from: c, to: b) }
        try settle(c, b)
        XCTAssertEqual(b.node.snapshot().members.first { $0.id == c.node.deviceId }, known, "a record with such a time does not count")
        // Nor does one that an older version stored: the next change calculates with it.
        let stored = try JSONDecoder().decode(MemberRecord.self, from: Data(record("Old", ends[2]).utf8))
        XCTAssertEqual([stored.addedAt, stored.updatedAt], [0, 0])
        // With the latest time that counts it is still a member like any other: it can be removed, on every device.
        send(json: #"{"t":"members","members":[\#(record("Late", String(Wire.maxTime)))]}"#, from: c, to: b)
        for p in [a, b] { p.waitUntil("late") { p.node.snapshot().members.contains { $0.name == "Late" } } }
        a.node.removeMember(c.node.deviceId)
        for p in [a, b] { p.waitUntil("removed on \(p.name)") { p.node.snapshot().members.first { $0.id == c.node.deviceId }?.removed == true } }
        b.node.rename("Phone 2")
        a.waitUntil("back and renamed") { a.node.snapshot().members.contains { $0.name == "Phone 2" } }
    }

    /// Every device keeps the records it hears of, shows them and passes them on.
    func testMembersNobodyAdded() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        func record(_ id: String, _ name: String) -> MemberRecord {
            MemberRecord(id: id, name: name, platform: name, model: name, app: name, addedAt: nowMs(), updatedAt: nowMs())
        }
        let long = newNearclipId()
        send(MembersMsg(members: [record("../state", "no id"), record(long, String(repeating: "é", count: 1_000_000))]), from: a, to: b)
        send(MembersMsg(members: (0..<5000).map { record(newNearclipId(), "Ghost \($0)") }), from: a, to: b)
        try settle(a, b)
        let members = b.node.snapshot().members
        XCTAssertEqual(members.count, NearclipNode.maxMembers)
        XCTAssertFalse(members.contains { $0.name == "no id" })
        let cut = try XCTUnwrap(members.first { $0.id == long })
        XCTAssertEqual([cut.name.count, cut.platform.count, cut.model?.count, cut.app?.count], [256, 64, 256, 64])
    }

    func testClipsWithMoreThanBelongsToThem() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let data = NCCrypto.random(900)
        var image = Clip(id: newNearclipId(), ts: nowMs(), src: a.node.deviceId, kind: "image", text: String(repeating: "x", count: 6_000_000),
                         mime: String(repeating: "x", count: 65), size: data.count, sha: Hex.encode(NCCrypto.sha256(data)))
        image.html = "<b>x</b>"
        (image.w, image.h) = (.max, 5)
        var tokens = Clip(id: newNearclipId(), ts: nowMs(), src: a.node.deviceId, kind: "text", text: "tokens")
        tokens.historyFor = (0...NearclipNode.maxMembers).map { _ in newNearclipId() }
        let recipients = Clip(id: newNearclipId(), ts: nowMs(), src: a.node.deviceId, kind: "text", text: "recipients", recipients: [b.node.deviceId] + (0..<1000).map { _ in newNearclipId() })
        for clip in [tokens, recipients, image] { send(ClipMsg(live: true, clip: clip, ageMs: 0), from: a, to: b) }
        a.node.queue.sync { a.node.online[b.node.deviceId]?.sendChunk(clipId: image.id, index: 0, data: data) }
        let stored = try XCTUnwrap(arrived(b, image.id)).0
        XCTAssertNil(stored.clip.text)
        XCTAssertNil(stored.clip.mime)
        XCTAssertNil(stored.clip.html)
        XCTAssertNil(stored.clip.w ?? stored.clip.h)
        XCTAssertNil(b.clip(tokens.id))
        XCTAssertNil(b.clip(recipients.id))
    }

    func testAClipThatSaysItIsTwoThings() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        func clip(_ more: String) -> String {
            let id = newNearclipId()
            send(json: #"{"t":"clip","ageMs":0,"pin":{"pinned":true,"ts":5},"folder":{"name":"Work","ts":5},"clip":{"id":"\#(id)","ts":\#(nowMs()),"src":"\#(a.node.deviceId)","kind":"text","text":"1234","sensitive":"card"\#(more.replacingOccurrences(of: "ID", with: id))}}"#, from: a, to: b)
            return id
        }
        let snippet = clip(#","snippet":true,"replaces":"ID""#), code = clip(#","snippet":true,"otp":true"#), card = clip("")
        send(json: #"{"t":"folder","items":[{"id":"\#(card)","name":"Home","ts":6}]}"#, from: a, to: b)
        try settle(a, b)
        func look(_ id: String) throws -> [String] {
            let sc = try XCTUnwrap(b.clip(id)), c = sc.clip
            return [c.isSnippet ? "snippet" : nil, c.isCode ? "code" : nil, c.isSensitive ? "sensitive" : nil, sc.pinned ? "pinned" : nil, sc.folder, c.replaces].compactMap { $0 }
        }
        XCTAssertEqual(try look(snippet), ["snippet", "pinned", "Work"])
        XCTAssertEqual(try look(code), ["code"])
        XCTAssertEqual(try look(card), ["sensitive"])
    }

    /// The answer to an entry can be a title of 200 characters or a text of 8,192 bytes.
    func testAnInventoryThatListsAClipManyTimes() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let link = try XCTUnwrap(a.node.sendText("https://example.com")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png"))
        _ = arrived(b, image.id)
        a.node.setTitle(link.id, "Title")
        a.node.storeImageText("text", for: image.id)
        b.waitUntil("both") { b.clip(link.id)?.title != nil && b.clip(image.id)?.imageText != nil }
        let missing = newNearclipId()
        let entries = (0..<1000).flatMap { _ in [InvEntry(id: link.id, ts: 5), InvEntry(id: image.id.uppercased(), ts: 5), InvEntry(id: missing, ts: nowMs())] }
        let json = try Wire.encoder.encode(InvMsg(clips: entries, dels: []))
        let answers = try b.node.queue.sync { () -> Int in
            let s = try XCTUnwrap(b.node.online[a.node.deviceId]), before = s.conn.pendingSends
            b.node.sessionMessage(s, type: "inv", json: json)
            return s.conn.pendingSends - before
        }
        XCTAssertEqual(answers, 3, "a title, a text and one request")
    }

    func testDeletionsWithoutEnd() throws {
        let a = try peer("Mac"), b = try peer("Phone"), c = try peer("Tablet")
        pair(b, a); pair(b, c)
        let known = try XCTUnwrap(a.node.sendText("known"))
        _ = arrived(c, known.id)
        let now = nowMs(), limit = NodeStore.maxTombstones, many = (0..<limit + 5000).map { IdTs(id: newNearclipId(), ts: now - 1_000_000 - Int64($0)) }
        send(DelMsg(items: [IdTs(id: "../state", ts: now), IdTs(id: known.id, ts: 0), IdTs(id: known.id, ts: .max)]), from: a, to: b)
        try settle(a, b)
        XCTAssertNotNil(b.clip(known.id), "neither an id nor a time")
        send(DelMsg(items: many.reversed()), from: a, to: b)
        send(DelMsg(items: [IdTs(id: known.id.uppercased(), ts: Wire.maxTime)]), from: a, to: b)
        for p in [b, c] {
            p.waitUntil("deleted", timeout: 30) { p.clip(known.id) == nil }
            let kept = p.node.queue.sync { p.node.store.state.tombstones }
            XCTAssertEqual(kept.count, limit, p.name)
            XCTAssertNotNil(kept[many[limit - 2].id], "the newest stay")
            XCTAssertNil(kept[many[limit - 1].id], "the last one made room")
            XCTAssertLessThanOrEqual(kept[known.id] ?? .max, nowMs(), "not kept longer than others")
        }
        // Both still get through to each other, with all of them in their inventories.
        b.goOffline(from: a); b.comeBack(to: a)
        try settle(a, b); try settle(b, a)
    }

    func testPicturesThatAreAnnouncedAndNeverCome() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        func announce() -> String {
            let id = newNearclipId()
            send(ClipMsg(live: false, clip: Clip(id: id, ts: nowMs(), src: a.node.deviceId, kind: "image", mime: "image/png", size: Wire.maxImage, sha: String(repeating: "0", count: 64)), ageMs: 0), from: a, to: b)
            return id
        }
        func pending() -> [String: PendingBlob] { b.node.queue.sync { b.node.online[a.node.deviceId]?.pendingBlobs ?? [:] } }
        let begun = (0..<NearclipNode.maxImagesAtOnce + 1).map { _ in announce() }
        a.node.queue.sync { for id in begun { a.node.online[b.node.deviceId]?.sendChunk(clipId: id, index: 0, data: Data(count: 1000)) } }
        for _ in 0..<NearclipNode.maxPendingImages + 100 { _ = announce() }
        try settle(a, b)
        let all = pending()
        XCTAssertLessThanOrEqual(all.count, NearclipNode.maxPendingImages)
        XCTAssertEqual(all.filter { $0.value.next > 0 }.count, NearclipNode.maxImagesAtOnce)
        XCTAssertNil(all[begun[0]], "given up for the last one")
        XCTAssertTrue(all.filter { $0.value.next == 0 }.allSatisfy { $0.value.data.isEmpty })
        // With the next session it is as if nothing had happened.
        b.goOffline(from: a); b.comeBack(to: a)
        _ = arrived(b, try XCTUnwrap(a.node.sendImage(NCCrypto.random(2_500_000), mime: "image/png")).id, "a real one")
    }
}
