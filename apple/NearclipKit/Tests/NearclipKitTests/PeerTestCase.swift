import XCTest
@testable import NearclipKit

/// Tests between real nodes over loopback. Every peer is stopped and its files are deleted afterwards.
class PeerTestCase: XCTestCase {
    private var peers: [Peer] = []

    override func tearDown() {
        for p in peers { p.node.stop(); try? FileManager.default.removeItem(at: p.dir) }
        peers = []
    }

    func peer(_ name: String, clock: FakeClock? = nil, repairGrace: Int64? = nil, platform: String? = nil) throws -> Peer {
        let p = try Peer(name) { config in
            if let clock { config.clock = { clock.now } }
            if let repairGrace { config.repairGrace = repairGrace }
            if let platform { config.platform = platform }
        }
        peers.append(p)
        p.node.start()
        return p
    }

    func pair(_ inviter: Peer, _ joiner: Peer) {
        _ = inviter.listening
        inviter.mark(); joiner.mark()
        var invite = inviter.node.createTicket().invite
        invite.hosts = ["127.0.0.1"]
        joiner.node.join(invite: invite)
        joiner.wait("\(joiner.name) joined") { if case .peerUp(let m, _) = $0, m.id == inviter.node.deviceId { return true }; return nil }
        inviter.wait("\(joiner.name) up") { if case .peerUp(let m, _) = $0, m.id == joiner.node.deviceId { return true }; return nil }
    }

    func arrived(_ p: Peer, _ id: String, _ what: String = "clip") -> (StoredClip, Bool, Bool)? {
        p.wait(what) { e -> (StoredClip, Bool, Bool)? in
            if case .clipAdded(let sc, let live, let apply, false) = e, sc.id == id { return (sc, live, apply) }
            return nil
        }
    }

    /// Everything `a` sent before has been handled by `b` when this returns.
    func settle(_ a: Peer, _ b: Peer) throws {
        let barrier = try XCTUnwrap(a.node.sendText("barrier " + newNearclipId()))
        _ = arrived(b, barrier.id, "barrier")
    }

    /// Sends a message as it is, as another implementation could.
    func send<T: Encodable>(_ message: T, from a: Peer, to b: Peer) {
        a.node.queue.sync { a.node.online[b.node.deviceId]?.sendJSON(message) }
    }
}

/// What completions delivered, from any queue.
final class Received<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var list: [Value] = []
    var all: [Value] { lock.lock(); defer { lock.unlock() }; return list }
    func add(_ value: Value) { lock.lock(); list.append(value); lock.unlock() }
}

/// The JSON of a file in spec/, which the other apps check as well.
func specVectors(_ name: String) throws -> [String: Any] {
    let url = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()
        .appendingPathComponent("spec").appendingPathComponent(name)
    return try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
}
