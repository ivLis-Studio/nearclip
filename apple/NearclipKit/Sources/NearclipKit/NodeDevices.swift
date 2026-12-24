import Foundation

/// What connected devices ask and tell each other: opening links (PROTOCOL.md §13.2), battery levels (§13.3), and why a
/// device is not connected (§13.6).
extension NearclipNode {
    // MARK: Opening a link on another device (§13.2)

    /// A link this device asked another one to open.
    struct SentLink {
        var session: PeerSession
        var completion: @Sendable (OpenResult) -> Void
    }

    /// A link another device asked this one to open; `result` is nil until the app answers.
    struct AskedLink {
        var id: String
        var from: String
        var at: Int64
        var result: OpenResult?
    }

    static let maxLink = 8192
    static let linkTimeout: TimeInterval = 5
    static let linksPerMinute = 10
    /// How long the answer to a request is kept, for a request that comes again.
    private static let linkMemory: Int64 = 600_000

    /// "Open links from my devices": off refuses every request.
    public func setOpensLinks(_ on: Bool) { queue.async { self.opensLinks = on } }

    /// Connected and new enough to open a link.
    public func supportsOpen(_ peer: String) -> Bool { queue.sync { online[peer]?.supportsOpen == true } }

    /// Asks a connected device to open an http(s) link, or a phone to call a `tel:` number. The other device decides
    /// whether it does. `completion` runs once, on `eventQueue`.
    public func openLink(_ url: String, on peer: String, completion: @escaping @Sendable (OpenResult) -> Void) {
        queue.async {
            guard let s = self.online[peer], s.supportsOpen, (self.store.state.policies?[peer] ?? SyncPolicy()).send,
                  url.utf8.count <= Self.maxLink else {
                self.eventQueue.async { completion(.failed) }
                return
            }
            let id = newNearclipId()
            self.sentLinks[id] = SentLink(session: s, completion: completion)
            s.sendJSON(OpenMsg(id: id, url: url, ageMs: 0))
            self.queue.asyncAfter(deadline: .now() + Self.linkTimeout) { self.finishLink(id, .failed) }
        }
    }

    /// The app's answer to an `openRequest` event. Only the first one counts.
    public func answerOpen(_ id: String, _ result: OpenResult) {
        queue.async {
            guard let i = self.askedLinks.firstIndex(where: { $0.id == id }), self.askedLinks[i].result == nil else { return }
            self.askedLinks[i].result = result
            if let s = self.online[self.askedLinks[i].from], s.supportsOpen { s.sendJSON(OpenResultMsg(id: id, result: result.rawValue)) }
        }
    }

    func receiveOpen(_ m: OpenMsg, from s: PeerSession) {
        guard let pid = s.peerId, online[pid] === s, s.supportsOpen, FileTransfers.validID(m.id) else { return }
        let id = m.id.lowercased(), now = currentMs()
        askedLinks.removeAll { !(0..<Self.linkMemory).contains(now - $0.at) }
        if let known = askedLinks.first(where: { $0.id == id }) {
            // Not opened twice. Without an answer yet, the one that is coming is enough.
            if let result = known.result, known.from == pid { s.sendJSON(OpenResultMsg(id: id, result: result.rawValue)) }
            return
        }
        let earlier = askedLinks.filter { $0.from == pid }
        let url = m.url ?? ""
        let accepted = opensLinks && (store.state.policies?[pid] ?? SyncPolicy()).receive && (m.ageMs ?? 0) <= 60_000
            && earlier.filter { now - $0.at < 60_000 }.count < Self.linksPerMinute
            && Self.isOpenable(url, onPhone: platform == "ios" || platform == "android")
        // As many as the limit lets through while they are remembered; a device that keeps asking replaces its own.
        if earlier.count >= 100, let oldest = askedLinks.firstIndex(where: { $0.from == pid }) { askedLinks.remove(at: oldest) }
        askedLinks.append(AskedLink(id: id, from: pid, at: now, result: accepted ? nil : .refused))
        if accepted { emit(.openRequest(OpenRequest(id: id, url: url, from: pid))) }
        else { s.sendJSON(OpenResultMsg(id: id, result: OpenResult.refused.rawValue)) }
    }

    func receiveOpenResult(_ m: OpenResultMsg, from s: PeerSession) {
        let id = m.id.lowercased()
        guard sentLinks[id]?.session === s else { return }
        finishLink(id, m.result.flatMap(OpenResult.init) ?? .failed)
    }

    private func finishLink(_ id: String, _ result: OpenResult) {
        guard let link = sentLinks.removeValue(forKey: id) else { return }
        eventQueue.async { link.completion(result) }
    }

    func failLinks(of s: PeerSession) {
        for (id, link) in sentLinks where link.session === s { finishLink(id, .failed) }
    }

    /// An http(s) address with a host, or on phones `tel:` with a number; nothing else is opened for another device.
    static func isOpenable(_ url: String, onPhone: Bool) -> Bool {
        let u = url.unicodeScalars
        guard url.utf8.count <= maxLink, !u.contains(where: { $0.properties.isWhitespace || $0.properties.generalCategory == .control }),
              let colon = u.firstIndex(of: ":") else { return false }
        let rest = u[u.index(after: colon)...]
        switch String(u[..<colon]).lowercased() {
        case "http", "https":
            guard rest.starts(with: "//".unicodeScalars) else { return false }
            let authority = rest.dropFirst(2).prefix { !"/?#".unicodeScalars.contains($0) }
            let host = authority.split(separator: "@", omittingEmptySubsequences: false).last?.prefix { $0 != ":" }
            return host?.isEmpty == false
        case "tel":
            return onPhone && (3...20).contains(rest.count) && rest.allSatisfy { "0123456789+*#".unicodeScalars.contains($0) }
        default:
            return false
        }
    }

    // MARK: Battery level (§13.3)

    /// The battery of this device, nil for a device without one. The engine decides when the others hear about it.
    public func setBattery(_ status: BatteryStatus?) {
        queue.async {
            self.battery = status.flatMap { (0...100).contains($0.level) ? $0 : nil }
            for s in self.online.values { self.sendBattery(to: s) }
        }
    }

    /// First after the `welcome`, then when charging changed or the level moved by 5, at most once a minute per session.
    /// `tick` sends what changed within that minute.
    func sendBattery(to s: PeerSession) {
        guard let battery, s.isMember, s.supportsStatus else { return }
        let now = currentMs()
        if let last = s.sentBattery {
            guard battery.charging != last.status.charging || abs(battery.level - last.status.level) >= 5,
                  !(0..<60_000).contains(now - last.at) else { return }
        }
        s.sentBattery = (battery, now)
        s.sendJSON(StatusMsg(battery: battery.level, charging: battery.charging))
    }

    func receiveStatus(_ m: StatusMsg, from s: PeerSession) {
        guard let pid = s.peerId, online[pid] === s, s.supportsStatus, let level = m.battery, (0...100).contains(level) else { return }
        let status = BatteryStatus(level: level, charging: m.charging ?? false)
        guard s.battery != status else { return }
        s.battery = status
        emit(.peerStatus(pid, status))
    }

    // MARK: Connection check (§13.6)

    final class RunningCheck {
        var completions: [@Sendable ([ConnectionCheck]) -> Void]
        /// Members that answered `group_mismatch` since it started.
        var mismatched = Set<String>()
        init(_ completion: @escaping @Sendable ([ConnectionCheck]) -> Void) { completions = [completion] }
    }

    static let checkTime: TimeInterval = 6

    /// Dials every disconnected member at once and says how each one is connected, or why it is not: as soon as all are
    /// connected, at the latest after 6 s. A second call while one runs gets the same answer. `completion` runs on
    /// `eventQueue`.
    public func checkConnections(_ completion: @escaping @Sendable ([ConnectionCheck]) -> Void) {
        queue.async {
            if let check = self.check {
                check.completions.append(completion)
                return
            }
            let check = RunningCheck(completion)
            self.check = check
            // Nothing can connect while syncing is paused.
            guard self.running, !self.paused else { self.finish(check); return }
            self.backoff = [:]
            for m in self.roster(besides: self.deviceId) where self.online[m.id] == nil { self.dialNow(m.id) }
            self.queue.asyncAfter(deadline: .now() + Self.checkTime) { self.finish(check) }
            self.finishCheckIfConnected()
        }
    }

    func finishCheckIfConnected() {
        guard let check, roster(besides: deviceId).allSatisfy({ online[$0.id] != nil }) else { return }
        finish(check)
    }

    private func finish(_ check: RunningCheck) {
        guard self.check === check else { return }
        self.check = nil
        let repair = repairStates()
        let found = roster(besides: deviceId).map { m -> ConnectionCheck in
            if let s = online[m.id] { return ConnectionCheck(id: m.id, state: .connected, route: s.route) }
            if followers.contains(m.id) { return ConnectionCheck(id: m.id, state: .waiting) }
            if repair[m.id] != nil || check.mismatched.contains(m.id) { return ConnectionCheck(id: m.id, state: .pairing) }
            return ConnectionCheck(id: m.id, state: discovered[m.id]?.gt == groupTag ? .blocked : .missing)
        }
        eventQueue.async { for completion in check.completions { completion(found) } }
    }
}
