import XCTest
@testable import NearclipKit

/// Tests between real nodes over loopback. Every peer is stopped and its files are deleted afterwards.
class PeerTestCase: XCTestCase {
    private var peers: [Peer] = []

    override func tearDown() {
        for p in peers { p.node.stop(); try? FileManager.default.removeItem(at: p.dir) }
        peers = []
    }

    func peer(_ name: String, clock: FakeClock? = nil, repairGrace: Int64? = nil, platform: String? = nil,
              more: @escaping (inout NearclipNode.Config) -> Void = { _ in }) throws -> Peer {
        let p = try Peer(name) { config in
            if let clock { config.clock = { clock.now } }
            if let repairGrace { config.repairGrace = repairGrace }
            if let platform { config.platform = platform }
            more(&config)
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
        // On a busy machine a connection to 127.0.0.1 can fail, because one like it has just been closed.
        for _ in 0..<3 {
            joiner.mark()
            joiner.node.join(invite: invite)
            let isUp = joiner.wait("\(joiner.name) joined") { event -> Bool? in
                if case .peerUp(let m, _) = event, m.id == inviter.node.deviceId { return true }
                if case .pairFailed("unreachable") = event { return false }
                return nil
            }
            if isUp != false { break }
        }
        inviter.wait("\(joiner.name) up") { if case .peerUp(let m, _) = $0, m.id == joiner.node.deviceId { return true }; return nil }
    }

    func arrived(_ p: Peer, _ id: String, _ what: String = "clip") -> (StoredClip, Bool, Bool)? {
        p.wait(what) { e -> (StoredClip, Bool, Bool)? in
            if case .clipAdded(let sc, let live, let apply, false) = e, sc.id == id { return (sc, live, apply) }
            return nil
        }
    }

    /// `a` asks `b` by code. Returns the prompt of `b`.
    func ask(_ a: Peer, _ b: Peer) -> PairPrompt? {
        a.mark(); b.mark()
        a.node.pairWithCode(host: "127.0.0.1", port: b.listening, includeHistory: false)
        return b.wait("prompt") { if case .pairPrompt(let p) = $0 { return p }; return nil }
    }

    /// `b` accepts. Returns the code that `a` has to confirm.
    func accept(_ a: Peer, _ b: Peer) -> String {
        b.node.answerPairPrompt(accept: true)
        return a.wait("confirmation") { if case .pairCode(let code, _, true, _) = $0 { return code }; return nil } ?? ""
    }

    /// The group of `a` stays, everybody in the one of `b` moves into it.
    @discardableResult
    func merge(_ a: Peer, _ b: Peer) -> PairPrompt? {
        let prompt = ask(a, b)
        a.node.confirmOffer(code: accept(a, b))
        a.wait("paired") { if case .paired(_, let id, _, _) = $0, id == b.node.deviceId { return true }; return nil }
        b.wait("paired") { if case .paired(_, let id, _, _) = $0, id == a.node.deviceId { return true }; return nil }
        return prompt
    }

    /// Everything `a` sent before has been handled by `b` when this returns. The barrier is a link, which the rules in these
    /// tests let through.
    func settle(_ a: Peer, _ b: Peer) throws {
        let barrier = try XCTUnwrap(a.node.sendText("https://barrier.example/" + newNearclipId()))
        _ = arrived(b, barrier.id, "barrier")
    }

    /// Sends a message as it is, as another implementation could.
    func send<T: Encodable>(_ message: T, from a: Peer, to b: Peer) {
        a.node.queue.sync { a.node.online[b.node.deviceId]?.sendJSON(message) }
    }

    /// The same for a message no version of this app would write.
    func send(json: String, from a: Peer, to b: Peer) {
        struct Raw: Encodable {
            let value: [String: JSONValue]
            func encode(to encoder: Encoder) throws { try value.encode(to: encoder) }
        }
        guard let value = try? JSONDecoder().decode([String: JSONValue].self, from: Data(json.utf8)) else { return XCTFail("bad JSON in a test") }
        send(Raw(value: value), from: a, to: b)
    }

    /// Takes a feature away from what `b` knows about `a`, which then looks like an older version.
    func age(_ a: Peer, for b: Peer, _ change: @escaping (PeerSession) -> Void) {
        b.node.queue.sync { b.node.online[a.node.deviceId].map(change) }
    }
}

/// Any JSON, to send what a test spells out.
enum JSONValue: Codable {
    case null, bool(Bool), int(Int64), number(Double), string(String), array([JSONValue]), object([String: JSONValue])

    init(from decoder: Decoder) throws {
        let c = try decoder.singleValueContainer()
        if c.decodeNil() { self = .null }
        else if let v = try? c.decode(Bool.self) { self = .bool(v) }
        else if let v = try? c.decode(Int64.self) { self = .int(v) }
        else if let v = try? c.decode(Double.self) { self = .number(v) }
        else if let v = try? c.decode(String.self) { self = .string(v) }
        else if let v = try? c.decode([JSONValue].self) { self = .array(v) }
        else { self = .object(try c.decode([String: JSONValue].self)) }
    }

    func encode(to encoder: Encoder) throws {
        var c = encoder.singleValueContainer()
        switch self {
        case .null: try c.encodeNil()
        case .bool(let v): try c.encode(v)
        case .int(let v): try c.encode(v)
        case .number(let v): try c.encode(v)
        case .string(let v): try c.encode(v)
        case .array(let v): try c.encode(v)
        case .object(let v): try c.encode(v)
        }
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
