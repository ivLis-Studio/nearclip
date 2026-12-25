import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.6 between real nodes: which files arrive by themselves, and what mobile data changes.
final class ReceptionTests: PeerTestCase {
    private var folder = URL(fileURLWithPath: "/")

    override func setUp() {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-reception-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDown() {
        super.tearDown()
        try? FileManager.default.removeItem(at: folder)
    }

    /// A sender that takes its time, and a receiver for which this network can be mobile data.
    private func devices(pace: Int = 0) throws -> (Peer, Peer) {
        let a = try peer("Mac") { $0.blobPace = pace }, b = try peer("Phone") { $0.metersLan = true }
        pair(a, b)
        return (a, b)
    }

    private func file(_ size: Int) throws -> URL {
        let url = folder.appendingPathComponent("\(UUID().uuidString).bin")
        try NCCrypto.random(size).write(to: url)
        return url
    }

    private func item(_ p: Peer, _ id: String) -> FileTransfer? { p.node.fileTransferList().first { $0.id == id } }
    private func state(_ p: Peer, _ id: String) -> String { item(p, id).map { $0.status.rawValue + ($0.waitReason.map { " " + $0 } ?? "") } ?? "none" }
    private func wait(_ p: Peer, _ id: String, _ want: String) { p.waitUntil("\(want), not \(state(p, id))", timeout: 30) { self.state(p, id) == want } }

    func testTheDecisionIsMadeAgainWhenTheNetworkOrTheLimitsChange() throws {
        let (a, b) = try devices()
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 300_000)
        let large = try a.node.queueFile(file(1_500_000), to: b.node.deviceId)
        wait(b, large, "offered")
        b.node.setMetered(true)
        let small = try a.node.queueFile(file(200_000), to: b.node.deviceId), middle = try a.node.queueFile(file(600_000), to: b.node.deviceId)
        wait(b, small, "completed"); wait(b, middle, "offered wifi"); wait(b, large, "offered")
        // Nothing else changes for the sender, and declining works as ever.
        XCTAssertEqual(state(a, middle), "waiting")
        let declined = try a.node.queueFile(file(600_000), to: b.node.deviceId)
        wait(b, declined, "offered wifi")
        b.node.declineOrCancelFile(declined)
        wait(a, declined, "declined")
        // Away and back it still waits, and goes on by itself on Wi-Fi.
        try b.restart()
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 300_000)
        b.node.setMetered(true)
        b.node.queue.sync {}
        XCTAssertEqual(state(b, middle), "offered wifi", "without a connection only mobile data could bring it")
        b.node.connect(host: "127.0.0.1", port: a.listening)
        b.wait("back") { if case .peerUp = $0 { return true }; return nil }
        wait(b, middle, "offered wifi")
        b.node.setMetered(false)
        wait(b, middle, "completed"); wait(b, large, "offered")
        b.node.setAutoReceive(wifi: nil, mobile: 0)
        wait(b, large, "completed")
        b.node.setAutoReceive(wifi: 0, mobile: nil)
        let empty = try a.node.queueFile(file(0), to: b.node.deviceId)
        wait(b, empty, "offered")
        XCTAssertTrue(b.node.acceptFile(empty))
        wait(b, empty, "completed")
    }

    func testAFileOnItsWayWaitsForWifiAndGoesOn() throws {
        let (a, b) = try devices(pace: 4_000_000)
        b.node.setAutoReceive(wifi: 30_000_000, mobile: 1_000_000)
        let source = try file(9_000_000), id = try a.node.queueFile(source, to: b.node.deviceId)
        b.waitUntil("on its way") { (self.item(b, id)?.bytes ?? 0) > 0 }
        b.node.setMetered(true)
        wait(b, id, "active wifi")
        a.waitUntil("the sender knows") { self.item(a, id)?.waitReason == "peer_policy" }
        let held = item(b, id)?.bytes
        XCTAssertFalse(b.node.hasPendingTransferWork, "nothing keeps the app awake for it")
        Thread.sleep(forTimeInterval: 1.5)
        XCTAssertEqual(item(b, id)?.bytes, held)
        // Neither a new session nor another setting starts it again.
        b.goOffline(from: a); b.comeBack(to: a)
        b.node.setPolicy(SyncPolicy(receive: false), for: a.node.deviceId)
        b.node.setPolicy(SyncPolicy(), for: a.node.deviceId)
        Thread.sleep(forTimeInterval: 0.5)
        XCTAssertEqual(state(b, id), "active wifi")
        XCTAssertEqual(item(b, id)?.bytes, held)
        b.node.setMetered(false)
        wait(b, id, "completed")
        let out = folder.appendingPathComponent("out")
        try b.node.exportReceivedFile(id, to: out)
        XCTAssertEqual(try Data(contentsOf: out), try Data(contentsOf: source))
    }

    func testWhatIsLeftDecides() throws {
        let (a, b) = try devices(pace: 4_000_000)
        b.node.setAutoReceive(wifi: 30_000_000, mobile: 5_500_000)
        let id = try a.node.queueFile(file(9_000_000), to: b.node.deviceId)
        b.waitUntil("4 MiB are here") { (self.item(b, id)?.bytes ?? 0) >= 4 * 1_048_576 }
        b.node.setMetered(true)
        wait(b, id, "completed")
    }

    /// "Receive now" is said about this connection. A file that was accepted on Wi-Fi does not use mobile data for that.
    func testOnlyAFileTakenOverMobileDataGoesOnThere() throws {
        let (a, b) = try devices(pace: 4_000_000)
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 500_000)
        let first = try a.node.queueFile(file(8_000_000), to: b.node.deviceId)
        wait(b, first, "offered")
        XCTAssertTrue(b.node.acceptFile(first))
        b.waitUntil("on its way") { (self.item(b, first)?.bytes ?? 0) > 0 }
        b.node.setMetered(true)
        wait(b, first, "active wifi")
        XCTAssertTrue(b.node.acceptFile(first), "receive now")
        b.waitUntil("goes on") { (self.item(b, first)?.bytes ?? 0) > 3_000_000 }
        try b.restart()
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 500_000)
        b.node.setMetered(true)
        b.node.connect(host: "127.0.0.1", port: a.listening)
        wait(b, first, "completed")
        XCTAssertFalse(b.node.acceptFile(first))
    }

    func testDevicesOnTheSameNetworkUseNoMobileData() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        b.node.setMetered(true)
        let id = try a.node.queueFile(file(12_000_000), to: b.node.deviceId)
        wait(b, id, "completed")
    }

    func testABatchIsDecidedAsAWhole() throws {
        let (a, b) = try devices()
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 500_000)
        let files = try [file(400_000), file(400_000)]
        b.node.setMetered(true)
        let first = try a.node.offerCopiedFiles(files)
        b.waitUntil("both wait") { first.ids.allSatisfy { self.state(b, $0) == "offered wifi" } }
        b.mark()
        b.node.setMetered(false)
        b.wait("the batch") { if case .fileBatch(let batch) = $0, batch.id == first.batch, batch.files.count == 2 { return true }; return nil }
        let second = try a.node.offerCopiedFiles(files + [file(400_000)])
        b.waitUntil("too large together") { second.ids.allSatisfy { self.state(b, $0) == "offered" } }
        b.node.setMetered(true)
        XCTAssertEqual(b.node.acceptBatch(second.batch).filter(\.accepted).count, 3)
        b.waitUntil("over mobile data") { second.ids.allSatisfy { self.state(b, $0) == "completed" } }
        // With the setting off a copy always waits for the user.
        b.node.setMetered(false)
        b.node.setAutoReceiveCopiedFiles(false)
        let third = try a.node.offerCopiedFiles([file(10)])
        b.waitUntil("waits") { self.state(b, third.ids[0]) == "offered" }
        b.node.setMetered(true); b.node.setMetered(false)
        b.node.queue.sync {}
        XCTAssertEqual(state(b, third.ids[0]), "offered")
        b.node.setAutoReceiveCopiedFiles(true)
        wait(b, third.ids[0], "completed")
    }

    /// The limit is about the whole batch, so a batch cannot be larger than it says.
    func testABatchThatClaimsToBeSmall() throws {
        let (a, b) = try devices()
        b.node.setAutoReceive(wifi: 1_000_000, mobile: 0)
        let batch = newNearclipId()
        func offer(_ size: Int64, total: Int64, count: Int, ageMs: Int64 = 0) -> String {
            let id = newNearclipId()
            var m = FileMessage(t: "file_offer", id: id, name: "x", size: size, sha: String(repeating: "0", count: 64))
            m.clip = FileClipInfo(batch: batch, count: count, total: total, ageMs: ageMs)
            send(m, from: a, to: b)
            return id
        }
        let first = offer(900_000, total: 1_000_000, count: 3), second = offer(900_000, total: 1_000_000, count: 3)
        let third = offer(50_000, total: 1_000_000, count: 3), fourth = offer(50_000, total: 1_000_000, count: 2)
        // Nor does it grow later: what its first offer said counts.
        let larger = [offer(50_000, total: 150_000_000, count: 3), offer(150_000_000, total: 200_000_000, count: 20), offer(50_000, total: 1_000_000, count: 4)]
        try settle(a, b)
        XCTAssertEqual([first, second, third, fourth].map { state(b, $0) }, ["active", "none", "active", "none"])
        XCTAssertEqual(larger.map { state(b, $0) }, ["none", "none", "none"])
    }

    // MARK: DESIGN.md §9.13

    func testAFileThatWentToAFolderLeavesItsReceipt() throws {
        let (a, b) = try devices()
        let id = try a.node.queueFile(file(300_000), to: b.node.deviceId)
        wait(b, id, "completed")
        XCTAssertEqual(b.node.storageUsage().files, 1)
        b.node.markFileSaved(id, to: "/Users/me/Downloads/Report (2).pdf")
        try b.restart()
        let saved = try XCTUnwrap(item(b, id))
        XCTAssertEqual(saved.savedTo, "/Users/me/Downloads/Report (2).pdf")
        XCTAssertFalse(saved.inLibrary)
        XCTAssertEqual(b.node.storageUsage().files, 0)
        XCTAssertFalse(b.node.fileTransfers.payloads.exists(id))
        XCTAssertThrowsError(try b.node.exportReceivedFile(id, to: folder.appendingPathComponent("out")))
        // It is not received again when the sender did not hear that it arrived.
        a.node.queue.sync {
            var again = a.node.fileTransfers.items[id]!
            again.status = .waiting
            try? a.node.fileTransfers.save(again)
        }
        b.node.connect(host: "127.0.0.1", port: a.listening)
        wait(a, id, "completed")
        XCTAssertEqual(item(b, id)?.savedTo, saved.savedTo)
        b.node.removeFinishedFile(id)
        XCTAssertNil(item(b, id))
    }
}
