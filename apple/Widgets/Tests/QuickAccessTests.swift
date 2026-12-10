import XCTest

/// The widget feed, quick links and the pending "send the clipboard" request (DESIGN.md §7.4).
final class QuickAccessTests: XCTestCase {
    private var dir: URL!

    override func setUpWithError() throws {
        dir = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-quick-" + UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: dir)
    }

    private func item(_ n: Int, text: String? = nil, image: Bool = false) -> WidgetFeed.Item {
        WidgetFeed.Item(id: "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b1\(n)", kind: image ? WidgetFeed.Item.image : WidgetFeed.Item.text,
                        text: image ? nil : text ?? "Item \(n)", from: "MacBook Pro", ts: 1_792_800_000_000 - Int64(n) * 60_000)
    }

    func testFeedIsTheAgreedJSON() throws {
        let feed = WidgetFeed(updatedAt: 1_792_800_000_000, locked: false, items: [item(1), item(2, image: true)])
        let data = try JSONEncoder().encode(feed)
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        XCTAssertEqual(Set(json.keys), ["v", "updatedAt", "locked", "items"])
        XCTAssertEqual(json["v"] as? Int, 1)
        XCTAssertEqual((json["updatedAt"] as? NSNumber)?.int64Value, 1_792_800_000_000)
        XCTAssertEqual(json["locked"] as? Bool, false)
        let items = try XCTUnwrap(json["items"] as? [[String: Any]])
        XCTAssertEqual(Set(items[0].keys), ["id", "kind", "text", "from", "ts"])
        XCTAssertEqual(items[0]["kind"] as? String, "text")
        XCTAssertEqual(items[1]["kind"] as? String, "image")
        XCTAssertTrue(items[1]["text"] is NSNull, "an image has \"text\":null")
        XCTAssertEqual((items[0]["ts"] as? NSNumber)?.int64Value, 1_792_799_940_000)
        XCTAssertEqual(try JSONDecoder().decode(WidgetFeed.self, from: data), feed)
    }

    func testReadIgnoresUnknownFields() throws {
        let url = dir.appendingPathComponent("widget-feed.json")
        try Data(#"{"v":1,"updatedAt":5,"locked":false,"x":1,"items":[{"id":"a","kind":"text","text":"hi","from":"Mac","ts":4,"y":2}]}"#.utf8)
            .write(to: url)
        XCTAssertEqual(WidgetFeed.read(from: url)?.items.first?.text, "hi")
        XCTAssertNil(WidgetFeed.read(from: dir.appendingPathComponent("missing.json")))
    }

    @MainActor
    func testPublishKeepsThreeItemsOf300Characters() throws {
        let url = dir.appendingPathComponent("widget-feed.json")
        var reloads = 0
        let long = String(repeating: "가", count: 400)
        XCTAssertTrue(WidgetFeed.publish(items: [item(1, text: long), item(2), item(3), item(4)], locked: false, to: url) { reloads += 1 })
        let feed = try XCTUnwrap(WidgetFeed.read(from: url))
        XCTAssertEqual(feed.items.map(\.id), [item(1), item(2), item(3)].map(\.id))
        XCTAssertEqual(feed.items[0].text, String(repeating: "가", count: 300))
        XCTAssertFalse(feed.locked)
        XCTAssertEqual(reloads, 1)
    }

    @MainActor
    func testPublishWritesAndReloadsOnlyWhenSomethingChanged() throws {
        let url = dir.appendingPathComponent("widget-feed.json")
        var reloads = 0
        XCTAssertTrue(WidgetFeed.publish(items: [item(1)], locked: false, to: url) { reloads += 1 })
        let written = try XCTUnwrap(WidgetFeed.read(from: url))
        XCTAssertFalse(WidgetFeed.publish(items: [item(1)], locked: false, to: url) { reloads += 1 })
        XCTAssertEqual(WidgetFeed.read(from: url), written, "an unchanged feed is not rewritten")
        XCTAssertTrue(WidgetFeed.publish(items: [item(2), item(1)], locked: false, to: url) { reloads += 1 })
        XCTAssertEqual(WidgetFeed.read(from: url)?.items.map(\.id), [item(2).id, item(1).id])
        XCTAssertEqual(reloads, 2)
    }

    @MainActor
    func testAFeedFromAnEarlierLaunchIsNotReloadedAgain() throws {
        let url = dir.appendingPathComponent("widget-feed.json")
        try JSONEncoder().encode(WidgetFeed(updatedAt: 1, locked: false, items: [item(1)])).write(to: url)
        XCTAssertFalse(WidgetFeed.publish(items: [item(1)], locked: false, to: url) { XCTFail("reloaded an unchanged feed") })
    }

    @MainActor
    func testALockedFeedHasNoItems() throws {
        let url = dir.appendingPathComponent("widget-feed.json")
        var reloads = 0
        XCTAssertTrue(WidgetFeed.publish(items: [item(1)], locked: true, to: url) { reloads += 1 })
        let feed = try XCTUnwrap(WidgetFeed.read(from: url))
        XCTAssertTrue(feed.locked)
        XCTAssertEqual(feed.items, [])
        // History changing behind App lock changes nothing the widget shows.
        XCTAssertFalse(WidgetFeed.publish(items: [item(2)], locked: true, to: url) { reloads += 1 })
        XCTAssertTrue(WidgetFeed.publish(items: [item(2)], locked: false, to: url) { reloads += 1 })
        XCTAssertEqual(reloads, 2)
    }

    func testQuickLinks() throws {
        let id = "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10"
        XCTAssertEqual(QuickLinks.parse(try XCTUnwrap(URL(string: "nearclip://copy?id=" + id.uppercased()))), .copy(id: id))
        XCTAssertEqual(QuickLinks.parse(QuickLinks.copyURL(id: id)), .copy(id: id))
        XCTAssertEqual(QuickLinks.copyURL(id: id).absoluteString, "nearclip://copy?id=" + id)
        XCTAssertEqual(QuickLinks.parse(QuickLinks.sendClipboardURL), .sendClipboard)
        XCTAssertEqual(QuickLinks.parse(try XCTUnwrap(URL(string: "NearClip://Send-Clipboard/"))), .sendClipboard)
        // Pairing links (PROTOCOL.md §5.1) are not quick links; the app keeps handling them.
        XCTAssertNil(QuickLinks.parse(try XCTUnwrap(URL(string: "nearclip://pair?v=1&id=\(id)&p=45821&s=AAAAAAAAAAAAAAAAAAAAAA"))))
        for s in ["nearclip://copy", "nearclip://copy?id=", "nearclip://copy/x?id=a", "https://copy?id=a", "nearclip://debug-send-code?message=1"] {
            XCTAssertNil(QuickLinks.parse(try XCTUnwrap(URL(string: s))), s)
        }
    }

    func testASendClipboardRequestIsTakenOnce() {
        let url = dir.appendingPathComponent("send-clipboard-request")
        let now = Date()
        XCTAssertFalse(QuickRequests.takePendingSendClipboard(now: now, at: url))
        QuickRequests.requestSendClipboard(now: now, at: url)
        XCTAssertTrue(QuickRequests.takePendingSendClipboard(now: now.addingTimeInterval(4), at: url))
        XCTAssertFalse(QuickRequests.takePendingSendClipboard(now: now.addingTimeInterval(5), at: url))
    }

    func testAStaleRequestIsDropped() {
        let url = dir.appendingPathComponent("send-clipboard-request")
        let now = Date()
        QuickRequests.requestSendClipboard(now: now, at: url)
        XCTAssertFalse(QuickRequests.takePendingSendClipboard(now: now.addingTimeInterval(QuickRequests.lifetime + 1), at: url))
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
    }

    func testTimelineKeepsTimesCurrent() throws {
        let now = Date(timeIntervalSince1970: 1_792_800_000)
        func feed(ageMs: Int64) -> WidgetFeed {
            WidgetFeed(updatedAt: 0, locked: false, items: [item(1), WidgetFeed.Item(id: "a", kind: "text", text: "a", from: "Mac",
                                                                                    ts: 1_792_800_000_000 - ageMs)])
        }
        // Every minute for the first hour, then every 15 minutes, for six hours.
        let fresh = RecentEntry.dates(for: feed(ageMs: 30_000), from: now)
        XCTAssertEqual(fresh.first, now)
        XCTAssertEqual(fresh[1].timeIntervalSince(now), 60)
        XCTAssertEqual(fresh.count, 1 + 60 + 20)
        XCTAssertEqual(try XCTUnwrap(fresh.last).timeIntervalSince(now), 6 * 3600)
        // Hourly once the newest item is a day old.
        XCTAssertEqual(RecentEntry.dates(for: WidgetFeed(updatedAt: 0, locked: false, items: [
            WidgetFeed.Item(id: "a", kind: "text", text: "a", from: "Mac", ts: 1_792_800_000_000 - 3 * 86_400_000)]), from: now).count, 7)
        XCTAssertEqual(RecentEntry.dates(for: WidgetFeed(updatedAt: 0, locked: true, items: []), from: now), [now])
        XCTAssertEqual(RecentEntry.dates(for: nil, from: now), [now])
    }
}
