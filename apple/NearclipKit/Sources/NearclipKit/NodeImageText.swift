import Foundation

/// Text recognized in image clips (PROTOCOL.md §13.4). One device reads an image, the others get the result.
extension NearclipNode {
    static let maxImageText = 8192
    static let maxImageTextItems = 50

    /// "Search text in images". Off deletes the results stored here and ignores new ones; the other devices stop sending
    /// theirs from the next session on.
    public func setReadsImageText(_ on: Bool) {
        queue.async {
            self.readsImageText = on
            guard !on else { return }
            for sc in self.store.history where sc.imageText != nil {
                if let updated = self.store.update(sc.id, { $0.imageText = nil }) { self.emit(.clipUpdated(updated)) }
            }
        }
    }

    /// Images of the current group that are stored here and that no device has read yet, newest first.
    public func imagesWithoutText(limit: Int) -> [StoredClip] {
        queue.sync {
            guard readsImageText else { return [] }
            return Array(store.history.lazy.filter { sc in
                sc.imageText == nil && sc.groupId == self.store.state.groupId && self.hasPicture(sc)
            }.prefix(max(0, limit)))
        }
    }

    private func hasPicture(_ sc: StoredClip) -> Bool { sc.clip.isImage && FileManager.default.fileExists(atPath: store.blobURL(sc.id).path) }

    /// Images that nobody has looked for a QR code in yet, newest first (DESIGN.md §9.8).
    public func imagesWithoutQRCode(limit: Int) -> [StoredClip] {
        queue.sync { Array(store.history.lazy.filter { $0.qrText == nil && self.hasPicture($0) }.prefix(max(0, limit))) }
    }

    /// The content of the QR code in an image, empty when there is none. Unlike its text this stays on this device.
    public func storeQRCode(_ text: String, for id: String) {
        queue.async {
            guard let updated = self.store.update(id.lowercased(), { $0.qrText = text }) else { return }
            self.emit(.clipUpdated(updated))
        }
    }

    /// Stores what was read in an image and shares it. The first text of an image stays, whichever device it came from.
    public func storeImageText(_ text: String, for id: String) {
        let clean = Self.cleanImageText(text)
        queue.async {
            guard self.readsImageText, let sc = self.keepImageText(clean, for: id.lowercased()) else { return }
            for s in self.online.values { self.sendImageTexts([sc], to: s) }
            self.sortLater(sc)
        }
    }

    /// As it is stored and sent: `\n` between lines and at most 8,192 bytes. Empty when it has nothing to search for or
    /// something sensitive.
    static func cleanImageText(_ text: String) -> String {
        let all = text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        let kept = truncateUTF8(all, maxImageText)
        // The detector takes up to 8,192 bytes, and none of its patterns spans lines: for what is kept, the whole text
        // covers every line. Lines that are cut off or cut in two are looked at one by one.
        let cut = all.utf8.count > maxImageText ? all.split(separator: "\n").map(String.init) : []
        if SensitiveText.detect(kept) != nil || cut.contains(where: { SensitiveText.detect($0) != nil }) { return "" }
        return kept.allSatisfy(\.isWhitespace) ? "" : kept
    }

    /// `text` is only made when the image still needs one. It also takes the place of an empty result: another device may read more
    /// languages.
    private func keepImageText(_ text: @autoclosure () -> String, for id: String) -> StoredClip? {
        guard let sc = store.clip(id), sc.clip.isImage, (sc.imageText ?? "").isEmpty else { return nil }
        let result = text()
        guard result != sc.imageText, let updated = store.update(id, { $0.imageText = result }) else { return nil }
        emit(.clipUpdated(updated))
        return updated
    }

    /// To a device that may have the images; ones without a result are skipped.
    func sendImageTexts(_ clips: [StoredClip], to s: PeerSession) {
        guard s.isMember, s.supportsImageText else { return }
        let items = clips.compactMap { sc -> ImageTextItem? in
            guard let text = sc.imageText, canSend(sc, to: s) else { return nil }
            return ImageTextItem(id: sc.id, text: text)
        }
        for start in stride(from: 0, to: items.count, by: Self.maxImageTextItems) {
            s.sendJSON(ImageTextMsg(items: Array(items[start..<min(start + Self.maxImageTextItems, items.count)])))
        }
    }

    func receiveImageTexts(_ m: ImageTextMsg, from s: PeerSession) {
        guard readsImageText, s.supportsImageText, let pid = s.peerId, online[pid] === s else { return }
        var fresh: [StoredClip] = []
        for item in (m.items ?? []).prefix(Self.maxImageTextItems) where item.text.utf8.count <= Self.maxImageText {
            let id = item.id.lowercased()
            guard store.clip(id)?.groupId == store.state.groupId, let sc = keepImageText(Self.cleanImageText(item.text), for: id) else { continue }
            fresh.append(sc)
        }
        guard !fresh.isEmpty else { return }
        for other in online.values where other !== s { sendImageTexts(fresh, to: other) }
    }
}
