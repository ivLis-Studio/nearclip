import Foundation

/// What each device of the group gets (PROTOCOL.md §14.5). Every device keeps the rules of the members and keeps to them.
extension NearclipNode {
    /// The first version that knows the rules.
    public static let firstWithRules = "1.7.0"
    /// Minutes by which this device widens its own hours: the clock of a sender may be a little off.
    static let ruleSlack = 2
    static let maxRules = 256
    static let maxDropped = 5000

    /// The rules of the members that have one.
    var currentRules: [String: DeviceRule] {
        Dictionary((store.state.rules ?? []).filter { !$0.rule.isEmpty }.map { ($0.device, $0.rule) }, uniquingKeysWith: { a, _ in a })
    }

    public func rules() -> [String: DeviceRule] { queue.sync { currentRules } }

    /// Every rule with the time of its last change, also the ones that were removed.
    public func ruleItems() -> [RuleItem] { queue.sync { store.state.rules ?? [] } }

    /// Empty when the device gets everything.
    public func rule(for device: String) -> DeviceRule { queue.sync { storedRule(device.lowercased()) } }

    /// Sets what a device of the group gets, this one included; nil or an empty rule removes it. Every device hears about it.
    public func setRule(_ rule: DeviceRule?, for device: String) {
        queue.async {
            let device = device.lowercased(), known = self.store.state.rules?.first { $0.device == device }
            guard let rule = GroupRules.cleanRule(rule ?? DeviceRule()), rule != known?.rule ?? DeviceRule() else { return }
            self.keep([RuleItem(device: device, ts: self.timeOfChange(after: known?.ts), rule: rule)], from: nil)
        }
    }

    /// Whether something of this kind that is copied now would go to a device.
    public func gets(_ kind: RuleKind, device: String) -> Bool { queue.sync { gets(kind, device: device, copiedAt: currentMs()) } }

    // MARK: Asking the rules

    private func storedRule(_ device: String) -> DeviceRule { store.state.rules?.first { $0.device == device }?.rule ?? DeviceRule() }

    /// `copiedAt` in this device's clock; nil for what was not copied, so that only its kind counts.
    func gets(_ kind: RuleKind, device: String, copiedAt: Int64?, slack: Int = 0) -> Bool {
        var rule = storedRule(device)
        guard rule.when != nil, let copiedAt else {
            rule.when = nil
            return GroupRules.allows(rule, kind, weekday: 1, minute: 0)
        }
        let local = config.localTime(copiedAt)
        return GroupRules.allows(rule, kind, weekday: local.weekday, minute: local.minute, slack: slack)
    }

    /// What the user sent to a device by hand goes there whatever its rule says. Such a clip asks for a receipt and names that
    /// device and no other.
    func obeysRule(of device: String, _ c: Clip, order: Int64, slack: Int = 0) -> Bool {
        guard !(c.receipt == true && c.recipients == [device]), !storedRule(device).isEmpty else { return true }
        return gets(c.ruleKind, device: device, copiedAt: c.isSnippet ? nil : order, slack: slack)
    }

    // MARK: Between devices

    func sendRules(_ items: [RuleItem], to s: PeerSession) {
        guard s.isMember, s.supportsRules, !items.isEmpty else { return }
        s.sendJSON(RulesMsg(items: items))
    }

    /// A malformed item is left out and the others count, so each is looked at by itself.
    func receiveRules(_ json: Data, from s: PeerSession) {
        guard s.supportsRules, let pid = s.peerId, online[pid] === s,
              let message = (try? JSONSerialization.jsonObject(with: json)) as? [String: Any], let items = message["items"] as? [Any] else { return }
        keep(items.prefix(Self.maxRules).compactMap { raw in
            guard let item = raw as? [String: Any], let device = item["device"] as? String, let ts = item["ts"] as? Int64, Wire.isTime(ts),
                  let rule = GroupRules.cleanRule(item) else { return nil }
            return RuleItem(device: device.lowercased(), ts: ts, rule: rule)
        }, from: s)
    }

    /// Stores the rules that win over the ones known here and passes them on. Only members have one.
    private func keep(_ items: [RuleItem], from source: PeerSession?) {
        var rules = store.state.rules ?? []
        var fresh: [RuleItem] = []
        for item in items where store.members[item.device]?.removed == false {
            if let i = rules.firstIndex(where: { $0.device == item.device }) {
                guard item.wins(over: rules[i]) else { continue }
                rules[i] = item
            } else {
                rules.append(item)
            }
            fresh.append(item)
        }
        guard !fresh.isEmpty else { return }
        store.state.rules = rules
        store.saveSoon()
        // What this device did not take before may come now.
        if fresh.contains(where: { $0.device == deviceId }) { dropped = dropped.filter { $0.value != .rule } }
        for s in online.values where s !== source { sendRules(fresh, to: s) }
        emit(.rulesChanged(currentRules))
    }

    /// Drops the rules of devices that are not in the group any more.
    func pruneRules() {
        guard let rules = store.state.rules else { return }
        let kept = rules.filter { store.members[$0.device]?.removed == false }
        guard kept.count != rules.count else { return }
        store.state.rules = kept.isEmpty ? nil : kept
        store.saveSoon()
        emit(.rulesChanged(currentRules))
    }
}

extension Clip {
    /// What it counts as for the rules.
    var ruleKind: RuleKind { isCode ? .code : isImage ? .image : isLink ? .link : .text }
}
