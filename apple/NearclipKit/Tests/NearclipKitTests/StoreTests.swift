import XCTest
@testable import NearclipKit

/// The history on the disk: in pieces, and as it was until 1.8.
final class StoreTests: XCTestCase {
    private var directory: URL!
    private let secrets = MemorySecretStore()
    /// Rests while a test runs, which has the store to itself: nothing is saved on its own.
    private let queue = DispatchQueue(label: "store tests", attributes: .initiallyInactive)

    override func setUpWithError() throws {
        directory = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-store-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    override func tearDown() {
        queue.activate()
        try? FileManager.default.removeItem(at: directory)
    }

    private func open() throws -> NodeStore { try NodeStore(directory: directory, defaultName: "Mac", owner: queue, secrets: secrets) }

    private func item(_ text: String, at: Int64, pinned: Bool = false, html: String? = nil) -> StoredClip {
        var clip = Clip(id: newNearclipId(), ts: at, src: newNearclipId(), kind: "text", text: text)
        clip.html = html
        var sc = StoredClip(clip: clip, groupId: "g", pinned: pinned, receivedAt: at, localOrder: at)
        if pinned { sc.pinTs = at }
        return sc
    }

    private var pieces: [String] { ((try? FileManager.default.contentsOfDirectory(atPath: directory.appendingPathComponent("history").path)) ?? []).sorted() }
    private func files(_ type: String) -> Int { ((try? FileManager.default.contentsOfDirectory(atPath: directory.appendingPathComponent("blobs").path)) ?? []).filter { $0.hasSuffix(type) }.count }
    private func modified(_ piece: String) throws -> Date {
        try XCTUnwrap(FileManager.default.attributesOfItem(atPath: directory.appendingPathComponent("history/" + piece).path)[.modificationDate] as? Date)
    }

    func testAChangeWritesOnePiece() throws {
        let store = try open(), items = (0..<350).map { item("text \($0)", at: 1_000 + Int64($0)) }
        for sc in items { XCTAssertTrue(store.add(sc, blob: nil)) }
        store.saveNow()
        XCTAssertEqual(pieces.count, 4)
        let before = try Dictionary(uniqueKeysWithValues: pieces.map { ($0, try modified($0)) })
        Thread.sleep(forTimeInterval: 0.05)
        XCTAssertEqual(store.update(items[10].id) { $0.folder = "Work" }?.folder, "Work")
        store.remove(items[120].id)
        store.saveNow()
        XCTAssertEqual(try pieces.filter { try modified($0) != before[$0] }.count, 2)

        let again = try open()
        XCTAssertEqual(again.history, store.history)
        XCTAssertEqual(again.clip(items[10].id)?.folder, "Work")
        XCTAssertNil(again.clip(items[120].id))
        XCTAssertEqual(again.history.map(\.orderingTs), again.history.map(\.orderingTs).sorted(by: >))
        // An empty piece goes, and a few items in many pieces are put together.
        again.remove(items[100..<200].map(\.id))
        again.saveNow()
        XCTAssertEqual(pieces.count, 3)
        for sc in (0..<2500).map({ item("more \($0)", at: 5_000 + Int64($0)) }) { again.add(sc, blob: nil) }
        again.saveNow()
        let many = pieces.count, kept = again.history.enumerated().filter { $0.offset % 60 == 0 }.map(\.element)
        again.remove(again.history.enumerated().filter { $0.offset % 60 != 0 }.map(\.element.id))
        again.saveNow()
        XCTAssertGreaterThan(pieces.count, many / 2)
        XCTAssertEqual(try open().history, kept)
        XCTAssertEqual(pieces.count, 1)
        XCTAssertEqual(try open().history, kept)
    }

    func testItemsOfTheSameMomentKeepTheirOrder() throws {
        let store = try open()
        for i in 0..<230 { store.add(item("text \(i)", at: 1_000 + Int64(i / 40)), blob: nil) }
        store.saveNow()
        XCTAssertEqual(try open().history, store.history)
        XCTAssertNotNil(store.update(store.history[50].id) { $0.folder = "Work" })
        store.saveNow()
        XCTAssertEqual(try open().history, store.history)
    }

    func testTheHistoryOfAnOlderVersionMovesIntoPieces() throws {
        let vault = try LocalVault(secrets: secrets), html = String(repeating: "<b>bold</b>", count: 2_000), long = String(repeating: "long ", count: 60_000)
        var items = (0..<250).map { item("text \($0)", at: 1_000 + Int64($0), pinned: $0 % 50 == 0) } + [item("formatted", at: 9_000, html: html), item(long, at: 9_001)]
        var old = items
        (old[251].clip.text, old[251].textFile) = (nil, true)
        let gone = old.removeFirst()
        items.removeFirst()
        struct History: Codable { var clips: [StoredClip] }
        var state = PersistedState(deviceId: newNearclipId(), deviceName: "Mac", groupId: "g", joinedAt: 1, members: [], endpoints: [:], lastSeen: [:], tombstones: [gone.id: 5])
        state.clearTombstones = [gone.id]
        try FileManager.default.createDirectory(at: directory.appendingPathComponent("blobs"), withIntermediateDirectories: true)
        try vault.write(Data(long.utf8), to: directory.appendingPathComponent("blobs/\(items[250].id).txt"))
        try vault.write(Data("orphan".utf8), to: directory.appendingPathComponent("blobs/\(newNearclipId()).bin"))
        try vault.write(JSONEncoder().encode(History(clips: old + [gone])), to: directory.appendingPathComponent("history.json"))
        try vault.write(JSONEncoder().encode(state), to: directory.appendingPathComponent("state.json"))

        let store = try open()
        XCTAssertEqual(store.state.deviceId, state.deviceId)
        XCTAssertEqual(store.tombstones, [gone.id: 5])
        XCTAssertEqual(store.clearTombstones, [gone.id])
        XCTAssertEqual(store.history.count, 251, "what was deleted does not come back")
        XCTAssertEqual(Set(store.history.map(\.id)), Set(items.map(\.id)))
        XCTAssertEqual(store.clip(items[250].id)?.clip.text, long)
        let formatted = try XCTUnwrap(store.clip(items[249].id))
        XCTAssertNil(formatted.clip.html)
        XCTAssertEqual(store.complete(formatted).html, html)
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent("history.json").path))
        XCTAssertEqual(pieces.count, 3)
        for _ in 0..<100 where files(".bin") > 0 { Thread.sleep(forTimeInterval: 0.02) }
        XCTAssertEqual([files(".bin"), files(".txt"), files(".fmt")], [0, 1, 1])

        // The old file is there again, as if Nearclip had been ended before it could delete it: nothing is there twice, and what is newer stays.
        XCTAssertNotNil(store.update(items[5].id) { $0.folder = "Work" })
        store.saveNow()
        try vault.write(JSONEncoder().encode(History(clips: old)), to: directory.appendingPathComponent("history.json"))
        let again = try open()
        XCTAssertEqual(again.history.count, 251)
        XCTAssertEqual(again.clip(items[5].id)?.folder, "Work")
        XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent("history.json").path))
    }

    func testDamagedFiles() throws {
        let store = try open()
        for i in 0..<250 { store.add(item("text \(i)", at: 1_000 + Int64(i)), blob: nil) }
        store.saveNow()
        XCTAssertEqual(pieces, ["0.json", "1.json", "2.json"])
        try Data("NCV1 nothing".utf8).write(to: directory.appendingPathComponent("history/1.json"))
        let left = try open()
        XCTAssertEqual(left.history.count, 150)
        XCTAssertTrue(pieces.contains("1.json.damaged"))
        // With another key nothing opens. The files stay as they are.
        XCTAssertThrowsError(try NodeStore(directory: directory, defaultName: "Mac", owner: queue, secrets: MemorySecretStore()))
        XCTAssertEqual(try open().history.count, 150)
    }

    func testAFailedWriteIsTriedAgain() throws {
        let store = try open(), folder = directory.appendingPathComponent("history")
        store.add(item("first", at: 1), blob: nil)
        store.saveNow()
        try FileManager.default.setAttributes([.posixPermissions: 0o500], ofItemAtPath: folder.path)
        for i in 0..<150 { store.add(item("text \(i)", at: 2 + Int64(i)), blob: nil) }
        store.saveNow()
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: folder.path)
        XCTAssertEqual(try open().history.count, 1)
        store.saveNow()
        XCTAssertEqual(try open().history.count, 151)
    }

    func testLimits() throws {
        let store = try open(), now: Int64 = 100_000_000
        (store.textDays, store.imageDays) = (0, 0)
        store.limits = HistoryLimits(texts: 10, images: 3, bytes: 1_000)
        XCTAssertNil(store.limit(image: false))
        for i in 0..<15 { store.add(item("text \(i)", at: now - 100 + Int64(i), pinned: i < 2), blob: nil) }
        XCTAssertEqual(store.prune(now: now).count, 3)
        XCTAssertEqual(store.history.map(\.clip.text), (5..<15).reversed().map { "text \($0)" } + ["text 1", "text 0"])
        XCTAssertEqual(store.limit(image: false), now - 95)
        XCTAssertNil(store.limit(image: true))
        for i in 0..<5 {
            var picture = item("", at: now + Int64(i))
            (picture.clip.kind, picture.clip.text, picture.clip.size, picture.clip.sha) = ("image", nil, 1, String(repeating: "\(i)", count: 64))
            store.add(picture, blob: Data([UInt8(i)]))
        }
        XCTAssertEqual(store.prune(now: now).count, 2)
        XCTAssertEqual(files(".bin"), 3)
        // A long text makes room for itself, unless it is too long for that.
        store.add(item(String(repeating: "x", count: 960), at: now + 10), blob: nil)
        XCTAssertEqual(store.prune(now: now).count, 5)
        XCTAssertEqual(store.history.filter { !$0.pinned && !$0.clip.isImage }.count, 6)
        // Unpinned ones count again.
        XCTAssertNotNil(store.update(store.history.last!.id) { ($0.pinned, $0.pinTs) = (false, now) })
        store.limits = HistoryLimits(texts: 6, images: 3, bytes: 10_000)
        XCTAssertEqual(store.prune(now: now).count, 1)
        store.textDays = 1
        XCTAssertEqual(store.prune(now: now + 86_400_000 - 87).count, 3, "older than a day")
        XCTAssertEqual(try open().history.count, 0, "nothing was saved yet")
        store.saveNow()
        XCTAssertEqual(try open().history, store.history)
    }

    func testTenThousandItems() throws {
        let store = try open(), start = Date()
        store.textDays = 0
        store.add(contentsOf: (0..<10_000).map { i in item("item \(i) " + String(repeating: "word ", count: i % 100), at: 1_000 + Int64(i), html: i % 10 == 0 ? String(repeating: "<b>x</b>", count: 5_000) : nil) })
        store.saveNow()
        let written = Date()
        let again = try open(), loaded = Date()
        XCTAssertEqual(again.history.count, 10_000)
        XCTAssertLessThan(loaded.timeIntervalSince(written), 3)
        let ids = again.history.map(\.id)
        for i in stride(from: 0, to: 10_000, by: 7) { XCTAssertEqual(again.clip(ids[i])?.id, ids[i]) }
        let looked = Date()
        for i in 0..<100 {
            again.add(item("new \(i)", at: 20_000 + Int64(i)), blob: nil)
            _ = again.prune(now: 30_000)
        }
        again.saveNow()
        let added = Date()
        XCTAssertEqual(again.history.count, 10_000)
        XCTAssertLessThan(added.timeIntervalSince(looked), 1.5)
        print("10,000 items: written \(written.timeIntervalSince(start)), loaded \(loaded.timeIntervalSince(written)), looked up \(looked.timeIntervalSince(loaded)), 100 more \(added.timeIntervalSince(looked))")
    }
}
