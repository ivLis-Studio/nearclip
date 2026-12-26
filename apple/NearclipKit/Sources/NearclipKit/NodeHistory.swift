import Foundation

/// History across devices (PROTOCOL.md §12): clearing it everywhere, synced pins, and local storage.
extension NearclipNode {
    static let markerLifetime: Int64 = 365 * 86_400_000
    /// What is remembered for clips that are not here yet (§12.4).
    private static let pendingLifetime: Int64 = 30 * 86_400_000
    static let maxPendingPins = 1000

    /// The clear marker of the current group while it is at most a year old (§12.2, §16.3).
    var clearMarker: ClearMarker? {
        guard let m = store.state.clear, m.group == store.state.groupId, m.at >= currentMs() - Self.markerLifetime else { return nil }
        return m
    }

    /// Whether a received clip may be stored: nothing from before the clear marker unless it is pinned (§12.2), no
    /// sensitive text past its 10 minutes (§12.6).
    func admits(_ c: Clip, order: Int64, pinned: Bool, now: Int64) -> Bool {
        if c.isSensitive && order + SensitiveText.lifetime <= now { return false }
        if let m = clearMarker, order <= m.at, !(pinned && c.isPinnable) { return false }
        return true
    }

    // MARK: Clearing history (§12.2)

    func clearHistoryInternal() {
        // Clips of an earlier group never reach this group's devices; they only go from this one.
        let earlier = store.history.filter { $0.groupId != store.state.groupId && !$0.pinned }.map(\.id)
        store.remove(earlier)
        if !earlier.isEmpty { emit(.clipsDeleted(earlier)) }
        applyClear(ClearMarker(id: newNearclipId(), at: currentMs(), group: store.state.groupId), from: nil)
    }

    func receiveClear(id raw: String, ageMs: Int64?, from s: PeerSession) {
        let id = raw.lowercased()
        guard UUID(uuidString: id) != nil else { return }
        let at = currentMs() - max(0, min(ageMs ?? 0, s.maxAge))
        if let m = clearMarker, m.id == id || at <= m.at { return }
        applyClear(ClearMarker(id: id, at: at, group: store.state.groupId), from: s)
    }

    /// Deletes every unpinned clip of the group up to the marker, keeps the marker and passes it on: `clear` to the
    /// other `clear1` sessions, the new tombstones to sessions without it.
    private func applyClear(_ marker: ClearMarker, from source: PeerSession?) {
        let now = currentMs()
        // An item that came back from a backup counts from then on: only a later clear includes it (§14.7).
        let fresh = store.history.filter { $0.groupId == marker.group && !$0.pinned && $0.keptSince <= marker.at }
            .map { IdTs(id: $0.id, ts: now) }
        var cleared = store.clearTombstones
        for it in fresh {
            store.tombstones[it.id] = it.ts
            cleared.insert(it.id)
            store.state.pendingPins?[it.id] = nil
            store.state.pendingFolders?[it.id] = nil
            store.state.pendingKeywords?[it.id] = nil
        }
        store.remove(fresh.map(\.id))
        if !fresh.isEmpty { store.clearTombstones = cleared }
        store.state.clear = marker
        store.saveSoon()
        for s in online.values where s !== source && s.isMember {
            if s.supportsClear { s.sendJSON(ClearMsg(id: marker.id, ageMs: max(0, now - marker.at))) }
            else if !fresh.isEmpty { s.sendJSON(DelMsg(items: fresh)) }
        }
        if !fresh.isEmpty { emit(.clipsDeleted(fresh.map(\.id))) }
    }

    func pruneHistoryState(now: Int64) {
        var changed = false
        if let m = store.state.clear, m.group != store.state.groupId || m.at < now - Self.markerLifetime {
            store.state.clear = nil
            changed = true
        }
        if let pending = store.state.pendingPins {
            let kept = pending.filter { $0.value.at >= now - Self.pendingLifetime }
            if kept.count != pending.count {
                store.state.pendingPins = kept
                changed = true
            }
        }
        if let pending = store.state.pendingFolders {
            let kept = pending.filter { $0.value.at >= now - Self.pendingLifetime }
            if kept.count != pending.count {
                store.state.pendingFolders = kept
                changed = true
            }
        }
        if let pending = store.state.pendingKeywords {
            let kept = pending.filter { $0.value.at >= now - Self.pendingLifetime }
            if kept.count != pending.count {
                store.state.pendingKeywords = kept
                changed = true
            }
        }
        if changed { store.saveSoon() }
    }

    // MARK: Pins (§12.4)

    func pinLocally(_ id: String, _ pinned: Bool) {
        guard let sc = store.clip(id), sc.clip.isPinnable, sc.pinned != pinned else { return }
        let ts = timeOfChange(after: sc.pinTs)
        guard let updated = store.update(id, { Self.setPin(&$0, pinned, ts) }) else { return }
        emit(.clipUpdated(updated))
        // A restored item stayed on this device. Now that it is pinned, the others get it as a whole (§14.7).
        if sc.staysHere == true { sendRestored([id]) } else { sendPin(PinItem(id: id, pinned: pinned, ts: ts), for: updated, except: nil) }
    }

    private static func setPin(_ sc: inout StoredClip, _ pinned: Bool, _ ts: Int64) {
        sc.pinned = pinned
        sc.pinTs = ts
        if pinned { sc.staysHere = nil }
    }

    /// A pin change from a `pin` message, a clip message or an inventory entry: the newer change wins, a pin wins a tie.
    func applyPin(_ raw: PinItem, from source: PeerSession?) {
        let id = raw.id.lowercased()
        guard UUID(uuidString: id) != nil, Wire.isTime(raw.ts) else { return }
        let item = PinItem(id: id, pinned: raw.pinned, ts: raw.ts)
        if let sc = store.clip(id) {
            guard sc.clip.isPinnable, sc.groupId == store.state.groupId, pinWins(ts: item.ts, pinned: item.pinned, over: sc),
                  let updated = store.update(id, { Self.setPin(&$0, item.pinned, item.ts) }) else { return }
            emit(.clipUpdated(updated))
            sendPin(item, for: updated, except: source)
        } else if store.tombstones[id] == nil {
            // Kept for a clip that has not arrived yet: at most 1,000, for 30 days.
            var pending = store.state.pendingPins ?? [:]
            if let p = pending[id], !(item.ts > p.ts || (item.ts == p.ts && item.pinned && !p.pinned)) { return }
            pending[id] = PendingPin(pinned: item.pinned, ts: item.ts, at: currentMs())
            if pending.count > Self.maxPendingPins, let oldest = pending.min(by: { $0.value.at < $1.value.at })?.key {
                pending[oldest] = nil
            }
            store.state.pendingPins = pending
            store.saveSoon()
        }
    }

    func pinWins(ts: Int64, pinned: Bool, over sc: StoredClip) -> Bool {
        let current = sc.pinTs ?? 0
        return ts > current || (ts == current && pinned && !sc.pinned)
    }

    /// To every `pin1` session that may receive the clip (the rules of §6.1, §6.2 and §11).
    private func sendPin(_ item: PinItem, for sc: StoredClip, except source: PeerSession?) {
        for s in online.values where s !== source && s.isMember && s.supportsPins && canSend(sc, to: s) {
            s.sendJSON(PinMsg(items: [item]))
        }
    }

    /// What `{clipboard}` stands for in a snippet (§13.7): the newest text of the current group that is neither a snippet, a
    /// code nor sensitive.
    public func newestText() -> String? {
        queue.sync {
            store.history.first {
                $0.groupId == store.state.groupId && $0.clip.isText && !$0.clip.isSnippet && !$0.clip.isCode && !$0.clip.isSensitive
            }?.clip.text
        }
    }

    // MARK: Storage (§12.9)

    /// Received files kept on this device and images in its history. Local only.
    public func storageUsage() -> StorageUsage {
        var usage = queue.sync {
            let files = fileTransfers.items.values.filter(\.inLibrary)
            var usage = StorageUsage(files: files.count, fileBytes: files.reduce(0) { $0 + max(0, $1.size) }, images: 0, imageBytes: 0)
            for sc in store.history {
                if sc.clip.isImage {
                    usage.images += 1
                    usage.imageBytes += Int64(sc.clip.size ?? 0)
                } else {
                    for text in [sc.clip.text, sc.clip.html, sc.clip.rtf] { usage.textBytes += Int64(text?.utf8.count ?? 0) }
                }
            }
            return usage
        }
        usage.textBytes += store.formatBytes()
        return usage
    }

    /// Deletes every received file from this device; other devices keep theirs. Returns how many were deleted.
    @discardableResult
    public func deleteAllReceivedFiles() -> Int {
        let ids = queue.sync { fileTransfers.items.values.filter(\.inLibrary).map(\.id) }
        return ids.filter { deleteReceivedFile($0) }.count
    }
}
