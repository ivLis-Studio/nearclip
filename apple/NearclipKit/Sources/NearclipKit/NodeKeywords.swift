import Foundation

/// Keywords of clips (PROTOCOL.md §15.2) and pictures of links (§15.3).
extension NearclipNode {
    static let maxKeywordItems = 200
    public static let maxLinkPicture = 100_000

    // MARK: Keywords (§15.2)

    /// Words that the search finds clips by, whatever is in them, on every device. They take the place of the ones the clips had. A clip
    /// with keywords is one to keep, so it gets pinned too.
    public func setKeywords(_ ids: [String], _ words: [String]) {
        queue.async { self.keywordsLocally(ids, words) }
    }

    func keywordsLocally(_ ids: [String], _ words: [String]) {
        let words = HistorySearch.cleanKeywords(words)
        var changed: [StoredClip] = []
        for id in ids {
            guard let sc = store.clip(id.lowercased()), sc.clip.isPinnable, sc.keywords ?? [] != words,
                  let updated = store.update(sc.id, { put(&$0, keywords: words, ts: timeOfChange(after: $0.keywordsTs)) }) else { continue }
            changed.append(updated)
            emit(.clipUpdated(updated))
        }
        sendKeywords(changed, except: nil)
        if !words.isEmpty { for sc in changed { pinLocally(sc.id, true) } }
    }

    func put(_ sc: inout StoredClip, keywords: [String], ts: Int64) {
        sc.keywords = keywords.isEmpty ? nil : keywords
        sc.keywordsTs = ts
    }

    /// The newer change wins. Of two at the same moment it is the one with the greater key, so that all devices end up with the same.
    func keywordsWin(_ words: [String], ts: Int64, over sc: StoredClip) -> Bool {
        let current = sc.keywordsTs ?? 0
        return ts > current || (ts == current && GroupRules.isGreater(HistorySearch.key(words), than: HistorySearch.key(sc.keywords ?? [])))
    }

    /// Changes from a `keywords` message, a clip message or an inventory, or with no `source` from a backup.
    func applyKeywords(_ items: [KeywordItem], from source: PeerSession?) {
        guard source?.supportsKeywords != false else { return }
        var changed: [StoredClip] = []
        for raw in items.prefix(Self.maxKeywordItems) where Wire.isTime(raw.ts) && FileTransfers.validID(raw.id) {
            let id = raw.id.lowercased(), words = HistorySearch.cleanKeywords(raw.words)
            if let sc = store.clip(id) {
                guard sc.clip.isPinnable, sc.groupId == store.state.groupId, keywordsWin(words, ts: raw.ts, over: sc),
                      let updated = store.update(id, { put(&$0, keywords: words, ts: raw.ts) }) else { continue }
                changed.append(updated)
                emit(.clipUpdated(updated))
            } else if store.state.tombstones[id] == nil {
                remember(words, ts: raw.ts, for: id)
            }
        }
        sendKeywords(changed, except: source)
    }

    /// Kept for a clip that has not arrived yet, like a pin (§12.4): at most 1,000, for 30 days.
    private func remember(_ words: [String], ts: Int64, for id: String) {
        var pending = store.state.pendingKeywords ?? [:]
        if let p = pending[id], !(ts > p.ts || (ts == p.ts && GroupRules.isGreater(HistorySearch.key(words), than: HistorySearch.key(p.words)))) { return }
        pending[id] = PendingKeywords(words: words, ts: ts, at: currentMs())
        if pending.count > Self.maxPendingPins, let oldest = pending.min(by: { $0.value.at < $1.value.at })?.key { pending[oldest] = nil }
        store.state.pendingKeywords = pending
        store.saveSoon()
    }

    /// To every `keyword1` session that may receive the clips.
    private func sendKeywords(_ clips: [StoredClip], except source: PeerSession?) {
        for s in online.values where s !== source && s.isMember && s.supportsKeywords {
            let items = clips.filter { canSend($0, to: s) }.map { KeywordItem(id: $0.id, words: $0.keywords ?? [], ts: $0.keywordsTs ?? 0) }
            for start in stride(from: 0, to: items.count, by: Self.maxKeywordItems) {
                s.sendJSON(KeywordMsg(items: Array(items[start..<min(start + Self.maxKeywordItems, items.count)])))
            }
        }
    }

    // MARK: Pictures of links (§15.3)

    /// Stores the picture of the page behind a link, a small JPEG, and shares it. The first picture of a link stays, whichever device it came
    /// from. nil: the page has none, which only this device remembers.
    public func setLinkPicture(_ id: String, _ jpeg: Data?) {
        queue.async {
            let id = id.lowercased()
            if let jpeg {
                guard let sc = self.keepLinkPicture(jpeg, for: id) else { return }
                for s in self.online.values { self.sendLinkPicture(sc, to: s) }
            } else if self.store.clip(id)?.linkPicture == nil, let updated = self.store.update(id, { $0.linkPicture = false }) {
                self.emit(.clipUpdated(updated))
            }
        }
    }

    /// The picture of a link as JPEG. Any thread.
    public func linkPicture(for id: String) -> Data? { store.linkPicture(id) }

    private func keepLinkPicture(_ jpeg: Data, for id: String) -> StoredClip? {
        guard jpeg.count <= Self.maxLinkPicture, jpeg.starts(with: [0xFF, 0xD8, 0xFF]), let sc = store.clip(id), sc.linkPicture != true,
              sc.groupId == store.state.groupId, sc.clip.isLink, store.storeLinkPicture(jpeg, for: id),
              let updated = store.update(id, { $0.linkPicture = true }) else { return nil }
        emit(.clipUpdated(updated))
        return updated
    }

    /// To a device that may have the link; one without a picture is skipped.
    func sendLinkPicture(_ sc: StoredClip, to s: PeerSession) {
        guard s.isMember, s.supportsLinkPictures, sc.linkPicture == true, canSend(sc, to: s), let jpeg = store.linkPicture(sc.id) else { return }
        s.sendJSON(LinkPictureMsg(id: sc.id, data: Base64URL.encode(jpeg)))
    }

    /// The ones a device lacks by its inventory, behind the clips it asks for: those are what the user waits for.
    func sendLinkPicturesLater(_ ids: [String], to s: PeerSession) {
        let waiting = !s.unpictured.isEmpty
        s.unpictured = ids
        if !waiting { sendWaitingPictures(to: s) }
    }

    private func sendWaitingPictures(to s: PeerSession) {
        while let id = s.unpictured.first {
            guard s.isMember, !s.conn.isClosed else { s.unpictured = []; return }
            guard s.backlog.isEmpty, s.conn.pendingBytes <= Self.maxPendingBytes else {
                queue.asyncAfter(deadline: .now() + 0.1) { [weak self, weak s] in if let s { self?.sendWaitingPictures(to: s) } }
                return
            }
            s.unpictured.removeFirst()
            if let sc = store.clip(id) { sendLinkPicture(sc, to: s) }
        }
    }

    func receiveLinkPicture(_ m: LinkPictureMsg, from s: PeerSession) {
        guard s.supportsLinkPictures, let pid = s.peerId, online[pid] === s, let data = m.data, data.utf8.count <= Self.maxLinkPicture * 4 / 3 + 4,
              let jpeg = Base64URL.decode(data), let sc = keepLinkPicture(jpeg, for: m.id.lowercased()) else { return }
        for other in online.values where other !== s { sendLinkPicture(sc, to: other) }
    }
}
