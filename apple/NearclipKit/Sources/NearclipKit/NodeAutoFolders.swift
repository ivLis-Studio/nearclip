import Foundation

/// Folders that fill themselves (PROTOCOL.md §16.4). Every device keeps the rules, and the one something is copied on applies them.
extension NearclipNode {
    static let maxAutoFolders = 200
    private static let lifetimeOfDeleted: Int64 = 365 * 86_400_000

    /// The rules in the order in which they were made.
    var currentAutoFolders: [AutoFolder] {
        (store.state.autoFolders ?? []).map(\.rule).filter { !$0.folder.isEmpty }.sorted { ($0.at, $0.id) < ($1.at, $1.id) }
    }

    public func autoFolders() -> [AutoFolder] { queue.sync { currentAutoFolders } }

    /// Every rule with the time of its last change, also the ones that were deleted.
    public func autoFolderItems() -> [AutoFolderItem] { queue.sync { store.state.autoFolders ?? [] } }

    /// Stores a new rule, or a changed one. A rule without a folder or a condition is not taken.
    public func setAutoFolder(_ rule: AutoFolder) {
        guard let rule = rule.cleaned(), !rule.folder.isEmpty else { return }
        queue.async { self.changeAutoFolder(rule) }
    }

    /// What is in its folder stays there.
    public func deleteAutoFolder(_ id: String) { queue.async { self.changeAutoFolder(AutoFolder(id: id.lowercased(), folder: "", at: 0)) } }

    private func changeAutoFolder(_ rule: AutoFolder) {
        let known = store.state.autoFolders?.first { $0.rule.id == rule.id }
        guard rule != known?.rule, known != nil || !rule.folder.isEmpty else { return }
        keepAutoFolders([AutoFolderItem(ts: timeOfChange(after: known?.ts), rule: rule)], from: nil)
    }

    // MARK: Applying them

    /// Puts what was just copied here into the folder of the rule it follows.
    func sortNew(_ sc: inout StoredClip, at now: Int64) {
        guard sc.clip.isPinnable, !sc.clip.isSnippet, sc.folder == nil, let rule = AutoFolder.choose(currentAutoFolders, for: AutoFolder.Item(sc)) else { return }
        put(&sc, into: rule.folder, ts: now)
        (sc.pinned, sc.pinTs) = (true, now)
    }

    /// The same for a clip from here when its title or the text in it has become known, unless somebody has decided about it.
    func sortLater(_ sc: StoredClip) {
        guard sc.clip.src == deviceId, sc.clip.isPinnable, !sc.clip.isSnippet, sc.folderTs == nil, sc.pinTs == nil, sc.staysHere != true,
              let rule = AutoFolder.choose(currentAutoFolders, for: AutoFolder.Item(sc)) else { return }
        moveLocally([sc.id], rule.folder)
        pinLocally(sc.id, true)
    }

    /// The items of a history that a rule would put into its folder: the ones that follow it and never were in one. It goes through all of
    /// them, so not on the main thread. `kinds`: what a text is, for an app that has found it out already.
    public static func items(of history: [StoredClip], following id: String, of rules: [AutoFolder], kinds: (StoredClip) -> [TextKind] = AutoFolder.Item.kinds) -> [String] {
        guard let rule = rules.first(where: { $0.id == id }) else { return [] }
        return history.filter { sc in
            guard sc.clip.isPinnable, !sc.clip.isSnippet, sc.folderTs == nil else { return false }
            let item = AutoFolder.Item(sc, kinds: kinds(sc))
            // Most do not fit at all.
            return rule.fits(item) && AutoFolder.choose(rules, for: item)?.id == id
        }.map(\.id)
    }

    /// Puts items into the folder of a rule and pins them.
    public func sort(_ ids: [String], into rule: AutoFolder) {
        // In portions, so that the engine can do other things in between.
        for start in stride(from: 0, to: ids.count, by: Self.maxFolderItems) {
            let part = Array(ids[start..<min(start + Self.maxFolderItems, ids.count)])
            queue.async {
                self.moveLocally(part, rule.folder)
                for id in part { self.pinLocally(id, true) }
            }
        }
    }

    // MARK: Between devices

    func sendAutoFolders(_ items: [AutoFolderItem], to s: PeerSession) {
        guard s.isMember, s.supportsAutoFolders, !items.isEmpty else { return }
        s.sendJSON(AutoFoldersMsg(items: items))
    }

    /// A malformed item is left out and the others count, so each is looked at by itself.
    func receiveAutoFolders(_ json: Data, from s: PeerSession) {
        guard s.supportsAutoFolders, let pid = s.peerId, online[pid] === s,
              let message = (try? JSONSerialization.jsonObject(with: json)) as? [String: Any], let items = message["items"] as? [Any] else { return }
        keepAutoFolders(items.prefix(Self.maxAutoFolders).compactMap { raw in
            guard let item = raw as? [String: Any], let ts = item["ts"] as? Int64, Wire.isTime(ts), let rule = AutoFolder.clean(item) else { return nil }
            return AutoFolderItem(ts: ts, rule: rule)
        }, from: s)
    }

    /// Stores the rules that win over the ones known here and passes them on.
    private func keepAutoFolders(_ items: [AutoFolderItem], from source: PeerSession?) {
        let now = currentMs()
        var rules = (store.state.autoFolders ?? []).filter { !$0.rule.folder.isEmpty || $0.ts > now - Self.lifetimeOfDeleted }
        var fresh: [AutoFolderItem] = []
        for item in items {
            if let i = rules.firstIndex(where: { $0.rule.id == item.rule.id }) {
                guard item.wins(over: rules[i]) else { continue }
                rules[i] = item
            } else {
                // The oldest deletion makes room. A list full of rules takes no more.
                if rules.count >= Self.maxAutoFolders {
                    guard let i = rules.indices.filter({ rules[$0].rule.folder.isEmpty }).min(by: { rules[$0].ts < rules[$1].ts }) else { continue }
                    rules.remove(at: i)
                }
                rules.append(item)
            }
            fresh.append(item)
        }
        guard !fresh.isEmpty else { return }
        store.state.autoFolders = rules
        store.saveSoon()
        for s in online.values where s !== source { sendAutoFolders(fresh, to: s) }
        emit(.autoFoldersChanged(currentAutoFolders))
    }
}
