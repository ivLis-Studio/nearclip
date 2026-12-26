import Foundation

/// Folders of pinned clips (PROTOCOL.md §14.3) and titles of links (§14.4).
extension NearclipNode {
    static let maxFolderItems = 200
    static let maxTitleItems = 50

    // MARK: Folders (§14.3)

    /// Puts clips into a folder on every device, or out of theirs with an empty name. A folder exists as long as a pinned clip
    /// is in it, so renaming or deleting one is a change of its clips.
    public func setFolder(_ ids: [String], _ name: String) {
        queue.async { self.moveLocally(ids, name) }
    }

    func moveLocally(_ ids: [String], _ name: String) {
        let name = GroupRules.folderName(name)
        var changed: [StoredClip] = []
        for id in ids {
            guard let sc = store.clip(id.lowercased()), sc.clip.isPinnable, sc.folder ?? "" != name,
                  let updated = store.update(sc.id, { put(&$0, into: name, ts: timeOfChange(after: $0.folderTs)) }) else { continue }
            changed.append(updated)
            emit(.clipUpdated(updated))
        }
        sendFolders(changed, except: nil)
    }

    func put(_ sc: inout StoredClip, into name: String, ts: Int64) {
        sc.folder = name.isEmpty ? nil : name
        sc.folderTs = ts
    }

    /// The newer change wins. Of two at the same moment it is the greater name, so that all devices end up with the same.
    func folderWins(_ name: String, ts: Int64, over sc: StoredClip) -> Bool {
        let current = sc.folderTs ?? 0
        return ts > current || (ts == current && GroupRules.isGreater(name, than: sc.folder ?? ""))
    }

    /// Changes from a `folder` message, a clip message or an inventory.
    func applyFolders(_ items: [FolderItem], from source: PeerSession) {
        guard source.supportsFolders else { return }
        var changed: [StoredClip] = []
        for raw in items.prefix(Self.maxFolderItems) where Wire.isTime(raw.ts) && FileTransfers.validID(raw.id) {
            let id = raw.id.lowercased(), name = GroupRules.folderName(raw.name)
            if let sc = store.clip(id) {
                guard sc.clip.isPinnable, sc.groupId == store.state.groupId, folderWins(name, ts: raw.ts, over: sc),
                      let updated = store.update(id, { put(&$0, into: name, ts: raw.ts) }) else { continue }
                changed.append(updated)
                emit(.clipUpdated(updated))
            } else if store.tombstones[id] == nil {
                remember(name, ts: raw.ts, for: id)
            }
        }
        sendFolders(changed, except: source)
    }

    /// Kept for a clip that has not arrived yet, like a pin (§12.4): at most 1,000, for 30 days.
    private func remember(_ name: String, ts: Int64, for id: String) {
        var pending = store.state.pendingFolders ?? [:]
        if let p = pending[id], !(ts > p.ts || (ts == p.ts && GroupRules.isGreater(name, than: p.name))) { return }
        pending[id] = PendingFolder(name: name, ts: ts, at: currentMs())
        if pending.count > Self.maxPendingPins, let oldest = pending.min(by: { $0.value.at < $1.value.at })?.key { pending[oldest] = nil }
        store.state.pendingFolders = pending
        store.saveSoon()
    }

    /// To every `folder1` session that may receive the clips.
    private func sendFolders(_ clips: [StoredClip], except source: PeerSession?) {
        for s in online.values where s !== source && s.isMember && s.supportsFolders {
            let items = clips.filter { canSend($0, to: s) }.map { FolderItem(id: $0.id, name: $0.folder ?? "", ts: $0.folderTs ?? 0) }
            for start in stride(from: 0, to: items.count, by: Self.maxFolderItems) {
                s.sendJSON(FolderMsg(items: Array(items[start..<min(start + Self.maxFolderItems, items.count)])))
            }
        }
    }

    // MARK: Titles of links (§14.4)

    /// Stores the title of the page behind a link and shares it. The first title of a link stays, whichever device it came from,
    /// and one that only repeats the link is none.
    public func setTitle(_ id: String, _ title: String) {
        queue.async {
            let id = id.lowercased()
            guard let link = self.store.clip(id)?.clip.text, let title = LinkTitles.usable(title, for: link), let sc = self.keepTitle(title, for: id) else { return }
            for s in self.online.values { self.sendTitles([sc], to: s) }
            self.sortLater(sc)
        }
    }

    private func keepTitle(_ title: String, for id: String) -> StoredClip? {
        guard !title.isEmpty, let sc = store.clip(id), sc.title == nil, sc.groupId == store.state.groupId, sc.clip.isLink,
              let updated = store.update(id, { $0.title = title }) else { return nil }
        emit(.clipUpdated(updated))
        return updated
    }

    /// To a device that may have the links; ones without a title are skipped.
    func sendTitles(_ clips: [StoredClip], to s: PeerSession) {
        guard s.isMember, s.supportsTitles else { return }
        let items = clips.compactMap { sc in sc.title.flatMap { canSend(sc, to: s) ? TitleItem(id: sc.id, title: $0) : nil } }
        for start in stride(from: 0, to: items.count, by: Self.maxTitleItems) {
            s.sendJSON(TitleMsg(items: Array(items[start..<min(start + Self.maxTitleItems, items.count)])))
        }
    }

    func receiveTitles(_ m: TitleMsg, from s: PeerSession) {
        guard s.supportsTitles, let pid = s.peerId, online[pid] === s else { return }
        let fresh = (m.items ?? []).prefix(Self.maxTitleItems).compactMap { keepTitle(GroupRules.oneLine($0.title, 200), for: $0.id.lowercased()) }
        guard !fresh.isEmpty else { return }
        for other in online.values where other !== s { sendTitles(fresh, to: other) }
    }
}
