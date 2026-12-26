import Foundation

/// What became of the items of a backup.
public struct RestoreResult: Hashable, Sendable {
    /// In the history now.
    public var added = 0
    /// Here already, by id or by content.
    public var known = 0
    /// Verification codes, sensitive text and what this version cannot store.
    public var skipped = 0
}

/// Backups of the history (PROTOCOL.md §14.7). Everything public here takes a while and runs on the caller's thread. It stops
/// with a `CancellationError` when the task around it is cancelled.
extension NearclipNode {
    /// What a backup of this history holds: no codes, no sensitive text, and one entry per content, like a row of the history.
    /// Of several copies it is the pinned one, else the newest.
    public static func backupItems(of history: [StoredClip], includeImages: Bool = true, now: Int64 = nowMs()) -> [StoredClip] {
        var index: [Int: Int] = [:]
        var out: [StoredClip] = []
        for sc in history where !sc.clip.isCode && !sc.clip.isSensitive && !sc.isExpired(at: now) && (includeImages || !sc.clip.isImage) {
            if let i = index[sc.contentId] {
                if sc.pinned && !out[i].pinned { out[i] = sc }
            } else {
                index[sc.contentId] = out.count
                out.append(sc)
            }
        }
        return out
    }

    // MARK: Writing

    /// Writes the history of this device to a file that only opens with the password. The file takes its place when it is
    /// complete. Returns what is in it.
    @discardableResult
    public func writeBackup(to url: URL, password: String, includeImages: Bool = true, progress: ((Double) -> Void)? = nil) throws -> BackupSummary {
        let (items, members) = queue.sync { (Self.backupItems(of: store.history, includeImages: includeImages, now: currentMs()), store.members) }
        let planned = BackupSummary(created: currentMs(), app: config.appVersion, platform: platform, clips: items.count,
                                    pinned: items.filter(\.pinned).count, images: items.filter(\.clip.isImage).count)
        let files = FileManager.default
        // On the same volume, and a place where a sandboxed app may write as well.
        let folder = try files.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: url, create: true)
        defer { try? files.removeItem(at: folder) }
        let draft = folder.appendingPathComponent(url.lastPathComponent)
        guard files.createFile(atPath: draft.path, contents: nil, attributes: [.posixPermissions: 0o600]) else { throw CocoaError(.fileWriteUnknown) }
        let output = try FileHandle(forWritingTo: draft)
        defer { try? output.close() }

        func weight(_ sc: StoredClip) -> Double { 500 + Double(sc.clip.size ?? sc.clip.text?.utf8.count ?? 0) }
        let total = items.reduce(1) { $0 + weight($1) }
        var done = 0.0, summary = planned
        (summary.clips, summary.pinned, summary.images) = (0, 0, 0)
        var writer = try BackupFile.Writer(output, password: password, summary: planned)
        for sc in items {
            try Task.checkCancellation()
            try autoreleasepool {
                let blob = sc.clip.isImage ? store.blobData(sc.id) : nil
                // Without its picture when it was deleted in the meantime.
                guard !sc.clip.isImage || blob != nil else { return }
                var clip = store.complete(sc)
                (clip.historyFor, clip.recipients, clip.receipt) = (nil, nil, nil)
                let source = members[clip.src]
                let item = BackupItem(clip: clip, at: sc.orderingTs, pin: sc.pinTs.map { PinState(pinned: sc.pinned, ts: $0) },
                                      folder: sc.folderTs.map { FolderState(name: sc.folder ?? "", ts: $0) },
                                      keywords: sc.keywordsTs.map { KeywordState(words: sc.keywords ?? [], ts: $0) }, title: sc.title, imageText: sc.imageText,
                                      srcName: source?.name ?? sc.srcName, srcPlatform: source?.platform ?? sc.srcPlatform)
                guard try writer.add(item, blob: blob) else { return }
                summary.clips += 1
                if sc.pinned { summary.pinned += 1 }
                if blob != nil { summary.images += 1 }
            }
            done += weight(sc)
            progress?(done / total)
        }
        try writer.finish()
        try output.close()
        if files.fileExists(atPath: url.path) { _ = try files.replaceItemAt(url, withItemAt: draft) } else { try files.moveItem(at: draft, to: url) }
        return summary
    }

    // MARK: Restoring

    /// Opens a backup and goes through all of it, so that a damaged one is found before anything is restored.
    public func readBackup(from url: URL, password: String, progress: ((Double) -> Void)? = nil) throws -> CheckedBackup {
        let file = try BackupFile.open(url, password: password)
        return CheckedBackup(file: file, summary: try BackupFile.read(file, progress: progress))
    }

    /// Puts the items of a backup into the history of this device, all of them or none. Pinned ones go to the other devices,
    /// the others stay here.
    @discardableResult
    public func restoreBackup(_ backup: CheckedBackup, progress: ((Double) -> Void)? = nil) throws -> RestoreResult {
        var result = RestoreResult()
        /// Items that are here or about to be, by what they contain. A code or a sensitive text with the same content is none:
        /// it is gone in a few minutes.
        var ids = Set<String>(), contents: [Int: String] = [:]
        let (deleted, readsText, now) = queue.sync { () -> (Set<String>, Bool, Int64) in
            ids = Set(store.history.map(\.id))
            for sc in Self.backupItems(of: store.history, now: currentMs()) { contents[sc.contentId] = sc.id }
            return (Set(store.tombstones.keys), readsImageText, currentMs())
        }
        var fresh: [StoredClip] = []
        var pins: [(id: String, folder: String?, keywords: KeywordItem?)] = []
        var picture: (item: StoredClip, data: Data)?

        // Pictures go to the disk one by one. Their items follow at the end, all at once.
        func storePicture() throws {
            guard let (item, data) = picture else { return }
            picture = nil
            try queue.sync { if !store.has(item.id) { try store.storeBlob(data, for: item.id) } }
            fresh.append(item)
        }
        func forget() {
            queue.sync { for sc in fresh where sc.clip.isImage && !store.has(sc.id) { store.removeBlob(sc.id) } }
        }
        do {
            try BackupFile.read(backup.file, progress: progress) { part in
                if case .chunk(let data) = part { picture?.data.append(data) }
                guard case .item(let item) = part else { return }
                try storePicture()
                guard var sc = Self.restored(item, readsText: readsText, now: now) else {
                    result.skipped += 1
                    return
                }
                if let known = ids.contains(sc.id) ? sc.id : contents[sc.contentId] {
                    result.known += 1
                    if sc.pinned { pins.append((known, sc.folder, sc.keywordsTs.map { KeywordItem(id: known, words: sc.keywords ?? [], ts: $0) })) }
                    return
                }
                // Deleted on some device since the backup was made. Restoring it is the newer wish.
                if deleted.contains(sc.id) {
                    sc.clip.id = newNearclipId()
                    sc.pinTs = sc.pinned ? now : nil
                    sc.renewed = true
                }
                ids.insert(sc.id)
                contents[sc.contentId] = sc.id
                // In one piece from the start: a picture that grows leaves its smaller predecessors behind.
                if sc.clip.isImage { picture = (sc, Data(capacity: sc.clip.size ?? 0)) } else { fresh.append(sc) }
            }
            try storePicture()
        } catch {
            forget()
            throw error
        }
        queue.sync {
            let now = currentMs()
            let added = fresh.compactMap { item -> StoredClip? in
                // It arrived from another device while the backup was read, or was deleted there.
                guard !store.has(item.id), store.tombstones[item.id] == nil else { return nil }
                var sc = item
                sc.groupId = store.state.groupId
                sc.restoredAt = now
                sc.staysHere = sc.pinned ? nil : true
                address(&sc.clip, order: sc.orderingTs)
                return sc
            }
            store.add(contentsOf: added)
            if !added.isEmpty { emit(.clipsRestored(added.compactMap { store.clip($0.id) })) }
            for p in pins {
                // Its keywords, unless it ever had some here (§15.2).
                if let keywords = p.keywords, let here = store.clip(p.id), here.keywordsTs == nil { applyKeywords([keywords], from: nil) }
                guard let here = store.clip(p.id), !here.pinned else { continue }
                // The folder it had, unless it was in another one here.
                if let name = p.folder, here.folderTs == nil { moveLocally([p.id], name) }
                pinLocally(p.id, true)
            }
            prune()
            store.saveNow()
            result.known += fresh.count - added.count
            // More than a history holds.
            result.added = added.filter { store.has($0.id) }.count
            result.skipped += added.count - result.added
            sendRestored(added.filter(\.pinned).map(\.id))
        }
        forget()
        return result
    }

    /// An item as this device stores it, or nil when a history does not keep it. A file is checked like a message from another
    /// device: somebody else may have made it.
    private static func restored(_ item: BackupItem, readsText: Bool, now: Int64) -> StoredClip? {
        var c = item.clip
        guard !c.isCode, !c.isSensitive, c.hasValidIdentity else { return nil }
        c.id = c.id.lowercased()
        c.src = c.src.lowercased()
        c.ts = max(0, min(c.ts, now))
        (c.historyFor, c.recipients, c.receipt) = (nil, nil, nil)
        c.normalizeExtensions()
        if c.isText {
            guard let text = c.text, !text.isEmpty, text.utf8.count <= Wire.maxText else { return nil }
        } else {
            guard c.isImage, let size = c.size, (1...Wire.maxImage).contains(size), c.sha?.utf8.count == 64,
                  c.mime == "image/png" || c.mime == "image/jpeg" else { return nil }
        }
        func line(_ text: String?, _ limit: Int) -> String? { text.map { GroupRules.oneLine($0, limit) }.flatMap { $0.isEmpty ? nil : $0 } }
        let at = max(1, min(item.at ?? c.ts, now))
        var sc = StoredClip(clip: c, groupId: "", pinned: false, receivedAt: at, srcName: line(item.srcName, 64), srcPlatform: line(item.srcPlatform, 16),
                            textFile: nil, localOrder: at)
        if let pin = item.pin {
            sc.pinned = pin.pinned
            // With a time that does not count it is still pinned, as if long ago.
            sc.pinTs = Wire.isTime(pin.ts) ? min(pin.ts, now) : 1
        }
        if let folder = item.folder, Wire.isTime(folder.ts) {
            let name = GroupRules.folderName(folder.name)
            (sc.folder, sc.folderTs) = (name.isEmpty ? nil : name, min(folder.ts, now))
        }
        if let keywords = item.keywords, Wire.isTime(keywords.ts) {
            let words = HistorySearch.cleanKeywords(keywords.words)
            (sc.keywords, sc.keywordsTs) = (words.isEmpty ? nil : words, min(keywords.ts, now))
        }
        if c.isLink { sc.title = line(item.title, 200) }
        if c.isImage, readsText { sc.imageText = item.imageText.map(cleanImageText) }
        return sc
    }

    // MARK: Pinned items that came back

    /// Like new snippets (§12.4): as history, with their pins and their folders.
    func sendRestored(_ ids: [String]) { for s in online.values { sendLater(ids, to: s) } }
}
