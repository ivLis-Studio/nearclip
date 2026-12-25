import Foundation
import Network

/// What the app does over Bluetooth at the moment (PROTOCOL.md §16.10).
public struct NearbyPlan: Equatable, Sendable {
    /// The service this device offers today, and the tag that says which device it is.
    public var service: UUID
    public var tag: String
    /// The services of yesterday, today and tomorrow, each with the members by their tags.
    public var members: [UUID: [String: String]]
    /// The members that are not connected in any way: as long as there is one, it is worth looking.
    public var missing: Set<String>
}

/// Members that are close but share no network. The app looks for them over Bluetooth, tells them that this device is there and carries the bytes. Between it and
/// the engine there are connections of the loopback address, like those of the tailnet (§10.1).
struct Nearby {
    /// Where the app's bridge listens, and the word that lets the engine in; nil while it is off.
    var bridge: (port: UInt16, token: String)?
    /// Takes the connections that others open.
    var listener: NWListener?
    /// The members that were seen, and when.
    var seen: [String: Date] = [:]
    var direct = PeerToPeer()

    /// The peer-to-peer Wi-Fi between Apple devices. It has a listener and a browser of its own, so that everything else stays as it is, and only while it is needed.
    struct PeerToPeer {
        var until = Date.distantPast
        var listener: NWListener?
        var browser: NWBrowser?
        var found: [String: NWEndpoint] = [:]
    }
}

extension NearclipNode {
    /// Candidates over Bluetooth start this much later than the ones on a network.
    static let nearbyDelay: TimeInterval = 2
    /// The largest text or image that goes over it, and what an inventory lists.
    static let nearbyLimit = 200_000
    static let nearbyClips = 20
    static let nearbyAge: Int64 = 3_600_000
    /// So long after it was seen last a member still counts as close.
    private static let nearbyMemory: TimeInterval = 30
    private static let peerToPeerType = "_nearclip-p2p._tcp"
    private static let peerToPeerTime: TimeInterval = 60

    // MARK: For the app

    /// What to offer and to look for now; nil while syncing is paused or there is no other device.
    public func nearbyPlan() -> NearbyPlan? {
        queue.sync {
            let others = store.members.values.filter { !$0.removed && $0.id != deviceId }.map(\.id)
            guard running, !paused, !others.isEmpty else { return nil }
            let today = NearbyNames.day(currentMs())
            let members = Dictionary(uniqueKeysWithValues: (today - 1...today + 1).map { day in
                (NearbyNames.service(groupKey, day: day), Dictionary(others.map { (NearbyNames.tag(groupKey, day: day, device: $0), $0) }) { first, _ in first })
            })
            return NearbyPlan(service: NearbyNames.service(groupKey, day: today), tag: NearbyNames.tag(groupKey, day: today, device: deviceId), members: members,
                              missing: Set(others.filter { online[$0] == nil }))
        }
    }

    /// Connects the app's bridge, which listens on a port of the loopback address, or takes it away. `ready` gets the port for connections that others open.
    public func setNearby(_ bridge: (port: UInt16, token: String)?, ready: @escaping @Sendable (UInt16) -> Void = { _ in }) {
        queue.async {
            self.nearby.listener?.cancel()
            self.nearby.listener = nil
            self.nearby.bridge = bridge
            guard bridge != nil else {
                self.nearby.seen = [:]
                self.stopPeerToPeer()
                for s in self.sessions where s.route == .nearby { s.close() }
                return
            }
            let params = FramedConnection.parameters()
            params.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: .any)
            guard let l = try? NWListener(using: params) else { return }
            self.nearby.listener = l
            l.newConnectionHandler = { [weak self] nw in self?.accept(nw, relayed: .nearby) }
            l.stateUpdateHandler = { [weak l] state in if case .ready = state, let port = l?.port?.rawValue { ready(port) } }
            l.start(queue: self.queue)
        }
    }

    /// A member was seen.
    public func noteNearby(_ id: String) {
        queue.async {
            guard self.nearby.bridge != nil, let member = self.store.members[id], !member.removed else { return }
            let isNew = self.nearby.seen[id].map { Date().timeIntervalSince($0) > Self.nearbyMemory } ?? true
            self.nearby.seen[id] = Date()
            if ["mac", "ios"].contains(member.platform), ["mac", "ios"].contains(self.platform), self.online[id]?.conn.isPeerToPeer != true, !self.isConnected(id) {
                self.startPeerToPeer()
            }
            guard isNew, !self.isConnected(id) else { return }
            self.backoff[id] = nil
            self.tick()
        }
    }

    // MARK: Ways to a member

    /// Connected on a network. A member that is only connected over Bluetooth is still dialed there.
    func isConnected(_ id: String) -> Bool { online[id].map { $0.route != .nearby } ?? false }

    func nearbyCandidates(for id: String) -> [DialCandidate] {
        var out: [DialCandidate] = []
        if let endpoint = nearby.direct.found[id] {
            out.append(DialCandidate(endpoint: endpoint, address: nil, proxyRequest: nil, delay: 0.2, route: .lan, isPeerToPeer: true))
        }
        if let bridge = nearby.bridge, let seen = nearby.seen[id], Date().timeIntervalSince(seen) <= Self.nearbyMemory, online[id] == nil,
           let port = NWEndpoint.Port(rawValue: bridge.port) {
            out.append(DialCandidate(endpoint: .hostPort(host: "127.0.0.1", port: port), address: nil, proxyRequest: "NCBT1 \(bridge.token) \(id)\n", delay: Self.nearbyDelay, route: .nearby))
        }
        return out
    }

    // MARK: Peer-to-peer Wi-Fi between Apple devices

    private func startPeerToPeer() {
        nearby.direct.until = Date().addingTimeInterval(Self.peerToPeerTime)
        guard running, !paused, nearby.direct.listener == nil, let l = try? NWListener(using: FramedConnection.parameters(peerToPeer: true)) else { return }
        nearby.direct.listener = l
        l.service = NWListener.Service(name: deviceId, type: Self.peerToPeerType, txtRecord: NWTXTRecord(["v": "1", "id": deviceId, "gt": groupTag]))
        l.newConnectionHandler = { [weak self] nw in self?.accept(nw, isPeerToPeer: true) }
        l.start(queue: queue)
        let b = NWBrowser(for: .bonjourWithTXTRecord(type: Self.peerToPeerType, domain: nil), using: .tcp.withPeerToPeer)
        nearby.direct.browser = b
        b.browseResultsChangedHandler = { [weak self, weak b] results, _ in
            guard let self, let b, self.nearby.direct.browser === b else { return }
            var found: [String: NWEndpoint] = [:]
            for r in results {
                guard case .bonjour(let txt) = r.metadata, txt["gt"] == self.groupTag, let id = txt["id"]?.lowercased(), self.store.members[id]?.removed == false, id != self.deviceId else { continue }
                found[id] = r.endpoint
            }
            let new = found.keys.filter { self.nearby.direct.found[$0] == nil && !self.isConnected($0) }
            self.nearby.direct.found = found
            for id in new { self.backoff[id] = nil }
            if !new.isEmpty { self.tick() }
        }
        b.start(queue: queue)
    }

    /// Ends it when its time is over and nobody uses it.
    func endPeerToPeer(now: Date) {
        guard nearby.direct.listener != nil, now > nearby.direct.until, !online.values.contains(where: \.conn.isPeerToPeer) else { return }
        stopPeerToPeer()
    }

    func stopPeerToPeer() {
        nearby.direct.listener?.cancel()
        nearby.direct.browser?.cancel()
        nearby.direct = Nearby.PeerToPeer()
    }
}

private extension NWParameters {
    var withPeerToPeer: NWParameters {
        includePeerToPeer = true
        return self
    }
}
