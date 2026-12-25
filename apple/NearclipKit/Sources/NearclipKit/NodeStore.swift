import Foundation

/// What a history holds at most (PROTOCOL.md §7). Pinned items are not counted.
struct HistoryLimits {
    var texts = 10_000
    var images = 1_000
    /// Of all texts together, without their formats.
    var bytes = 100_000_000
}

private struct PersistedHistory: Codable { var clips: [StoredClip] }
private struct SideFormats: Codable { var html: String?; var rtf: String? }
/// Deletions are kept for a year (§16.3), so they are not written with the state, which changes with every copy.
private struct PersistedDeletions: Codable { var at: [String: Int64]; var cleared: Set<String>?; var back: Set<String>? }

/// Which piece of the history on the disk an item is in. A change of one item writes its piece again, and not all of them.
private struct Pieces {
    /// Items in one piece, and about the bytes of them.
    static let most = 100
    static let largest = 256 * 1024
    private var pieceOf: [String: Int] = [:]
    private(set) var ids: [Int: Set<String>] = [:]
    private var bytes: [Int: Int] = [:]
    private var newest = 0
    /// Pieces that are not on the disk as they are here.
    var changed = Set<Int>()

    func has(_ id: String) -> Bool { pieceOf[id] != nil }

    mutating func add(_ sc: StoredClip) {
        if ids[newest]?.count ?? 0 >= Self.most || bytes[newest] ?? 0 >= Self.largest { newest += 1 }
        put(sc, in: newest)
        changed.insert(newest)
    }

    mutating func put(_ sc: StoredClip, in piece: Int) {
        pieceOf[sc.id] = piece
        ids[piece, default: []].insert(sc.id)
        bytes[piece, default: 0] += 500 + min(sc.clip.text?.utf8.count ?? 0, NodeStore.inlineTextLimit) + (sc.imageText?.utf8.count ?? 0)
        newest = max(newest, piece)
    }

    mutating func touch(_ id: String) { if let piece = pieceOf[id] { changed.insert(piece) } }

    mutating func remove(_ id: String) {
        guard let piece = pieceOf.removeValue(forKey: id) else { return }
        ids[piece]?.remove(id)
        changed.insert(piece)
    }

    mutating func forget(_ piece: Int) { (ids[piece], bytes[piece]) = (nil, nil) }

    /// Many pieces with few items in them are left when a lot was deleted.
    var isSparse: Bool { ids.count > 20 && ids.count > 3 * (pieceOf.count / Self.most + 1) }

    /// Makes room for all items to be added again, to new pieces.
    mutating func restart() {
        changed.formUnion(ids.keys)
        for piece in ids.keys { ids[piece] = [] }
        pieceOf = [:]
        newest += 1
    }
}

/// Persistent node state. Only touched on the node queue; writes happen on a background queue.
final class NodeStore {
    let directory: URL
    let blobs: URL
    private let folder: URL
    private let vault: LocalVault
    private let cache: URL
    private let cacheLock = NSLock()
    var state: PersistedState
    var members: [String: MemberRecord]
    /// Newest first.
    private(set) var history: [StoredClip] = []
    /// The ordering time of every item, which finds it in the history without going through that.
    private var times: [String: Int64] = [:]
    private var pieces = Pieces()
    /// Deleted clips, with the time of the deletion (§6.3).
    var tombstones: [String: Int64] = [:] { didSet { deletionsChanged = true } }
    /// Tombstones made by applying a clear marker (§12.2). An inventory for `clear1` peers leaves them out: those peers apply the marker
    /// instead, which keeps the clips they have pinned. Dropped together with the tombstone.
    var clearTombstones = Set<String>() { didSet { deletionsChanged = true } }
    /// Tombstones of clips that were taken back (§16.8).
    var backTombstones = Set<String>() { didSet { deletionsChanged = true } }
    private var deletionsChanged = false
    /// Codes and sensitive text, which do not stay for long (§11, §12.6).
    private(set) var shortLived = Set<String>()
    /// What is there without a pin. Restored items are counted by themselves (§14.7).
    private struct Tally { var texts = 0, images = 0, bytes = 0 }
    private var arrived = Tally(), restored = Tally()
    /// Days to keep clips that are not pinned: texts with links, and images. 0 keeps them for ever.
    var textDays = 30
    var imageDays = 30
    var limits = HistoryLimits()
    private let io = DispatchQueue(label: "studio.ivlis.nearclip.store", qos: .utility)
    private var saveScheduled = false
    private let owner: DispatchQueue
    /// Longer texts are in a file of their own. So are HTML and RTF, which are only read when they are needed.
    static let inlineTextLimit = 16 * 1024
    private static let inlineFormatLimit = 2 * 1024
    /// More deletions than a year brings.
    static let maxTombstones = 20_000
    static let tombstoneLifetime: Int64 = 365 * 86_400_000

    init(directory: URL, defaultName: String, owner: DispatchQueue, secrets: SecretStore) throws {
        vault = try LocalVault(secrets: secrets)
        cache = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-preview-" + UUID().uuidString)
        try FileManager.default.createDirectory(at: cache, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        self.directory = directory
        blobs = directory.appendingPathComponent("blobs", isDirectory: true)
        folder = directory.appendingPathComponent("history", isDirectory: true)
        self.owner = owner
        for dir in [blobs, folder] { try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true) }
        let vault = vault
        func stored<T: Decodable>(_ type: T.Type, _ name: String) throws -> T? {
            let u = directory.appendingPathComponent(name)
            guard FileManager.default.fileExists(atPath: u.path) else { return nil }
            return try? JSONDecoder().decode(T.self, from: vault.read(u))
        }
        // A file that is there but cannot be opened stops here, before anything is written over it.
        for name in ["state.json", "deleted.json"] {
            let u = directory.appendingPathComponent(name)
            if FileManager.default.fileExists(atPath: u.path) { _ = try vault.read(u) }
        }
        state = try stored(PersistedState.self, "state.json")
            ?? PersistedState(deviceId: newNearclipId(), deviceName: defaultName, groupId: newNearclipId(),
                              joinedAt: nowMs(), members: [], endpoints: [:], lastSeen: [:], tombstones: [:])
        members = Dictionary(state.members.map { ($0.id, $0) }, uniquingKeysWith: { a, b in a.updatedAt >= b.updatedAt ? a : b })
        let deletions = try stored(PersistedDeletions.self, "deleted.json")
        // Up to 1.8 they were in the state.
        tombstones = (deletions?.at ?? [:]).merging(state.tombstones) { max($0, $1) }
        clearTombstones = (deletions?.cleared ?? []).union(state.clearTombstones ?? [])
        backTombstones = deletions?.back ?? []
        deletionsChanged = !state.tombstones.isEmpty
        (state.tombstones, state.clearTombstones) = ([:], nil)
        try load()
    }

    deinit { try? FileManager.default.removeItem(at: cache) }

    // MARK: Files

    func blobURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".bin") }
    func textURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".txt") }
    func formatURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".fmt") }
    private func linkPictureURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".pic") }
    private func pieceURL(_ n: Int) -> URL { folder.appendingPathComponent("\(n).json") }
    func blobData(_ id: String) -> Data? { try? vault.read(blobURL(id)) }
    func linkPicture(_ id: String) -> Data? { try? vault.read(linkPictureURL(id)) }
    func storeLinkPicture(_ jpeg: Data, for id: String) -> Bool { (try? vault.write(jpeg, to: linkPictureURL(id))) != nil }
    func previewURL(_ id: String) -> URL {
        cacheLock.lock(); defer { cacheLock.unlock() }
        let url = cache.appendingPathComponent(id + ".bin")
        if !FileManager.default.fileExists(atPath: url.path), let data = blobData(id) {
            try? data.write(to: url, options: [.atomic])
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        }
        return url
    }

    /// The clip of an item with its HTML and RTF. Any thread.
    func complete(_ sc: StoredClip) -> Clip {
        var c = sc.clip
        if sc.formatFile == true, let bytes = try? vault.read(formatURL(c.id)), let f = try? JSONDecoder().decode(SideFormats.self, from: bytes) {
            (c.html, c.rtf) = (f.html, f.rtf)
        }
        return c
    }

    /// As it is kept in memory: long HTML and RTF go into their file. They stay when that cannot be written.
    private func kept(_ original: StoredClip) -> StoredClip {
        var sc = original
        sc.keepContentKey()
        guard (sc.clip.html?.utf8.count ?? 0) + (sc.clip.rtf?.utf8.count ?? 0) > Self.inlineFormatLimit,
              let data = try? JSONEncoder().encode(SideFormats(html: sc.clip.html, rtf: sc.clip.rtf)), (try? vault.write(data, to: formatURL(sc.id))) != nil else { return sc }
        (sc.clip.html, sc.clip.rtf, sc.formatFile) = (nil, nil, true)
        return sc
    }

    /// The size of all these files. Any thread.
    func formatBytes() -> Int64 {
        let files = (try? FileManager.default.contentsOfDirectory(at: blobs, includingPropertiesForKeys: [.fileSizeKey])) ?? []
        return files.lazy.filter { $0.pathExtension == "fmt" }.reduce(0) { $0 + Int64((try? $1.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? 0) }
    }

    private func removeFiles(of sc: StoredClip) {
        var files: [URL] = []
        if sc.clip.isImage { files.append(blobURL(sc.id)) }
        if sc.textFile == true || (sc.clip.text?.utf8.count ?? 0) > Self.inlineTextLimit { files.append(textURL(sc.id)) }
        if sc.formatFile == true { files.append(formatURL(sc.id)) }
        if sc.linkPicture == true { files.append(linkPictureURL(sc.id)) }
        for file in files { try? FileManager.default.removeItem(at: file) }
        guard sc.clip.isImage else { return }
        cacheLock.lock()
        try? FileManager.default.removeItem(at: cache.appendingPathComponent(sc.id + ".bin"))
        cacheLock.unlock()
    }

    // MARK: Loading

    private func load() throws {
        let numbers = ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [])
            .compactMap { $0.hasSuffix(".json") ? Int($0.dropLast(5)) : nil }.sorted(by: >)
        // Up to 1.8 all of it was in one file.
        let old = directory.appendingPathComponent("history.json"), hasOld = FileManager.default.fileExists(atPath: old.path)
        let files = numbers.map(pieceURL) + (hasOld ? [old] : [])
        let read = Self.concurrently(files) { [vault] file -> [StoredClip]? in
            guard let bytes = try? vault.read(file) else { return nil }
            return ((try? JSONDecoder().decode(PersistedHistory.self, from: bytes))?.clips ?? []).compactMap(self.ready)
        }
        // Without the key no file opens, and nothing may be written over them. A single one that is damaged does not keep the others back.
        if !files.isEmpty, read.allSatisfy({ $0 == nil }) { throw NearclipError.io("history") }
        for (file, clips) in zip(files, read) where clips == nil { try? FileManager.default.moveItem(at: file, to: file.appendingPathExtension("damaged")) }

        // An item is in two files when Nearclip was ended while it moved it. The later piece counts, and the old file last.
        for (i, clips) in read.enumerated() {
            for sc in clips ?? [] {
                if tombstones[sc.id] == nil, times[sc.id] == nil {
                    times[sc.id] = sc.orderingTs
                    history.append(sc)
                    count(sc, 1)
                    if i < numbers.count { pieces.put(sc, in: numbers[i]) }
                } else if i < numbers.count {
                    pieces.changed.insert(numbers[i])
                }
            }
        }
        history.sort { $0.orderingTs > $1.orderingTs }
        if pieces.isSparse { pieces.restart() }
        // The oldest first: what is new and still changes stays together at the end.
        for sc in history.reversed() where !pieces.has(sc.id) { pieces.add(sc) }
        if hasOld || deletionsChanged || !pieces.changed.isEmpty { saveNow() }
        if hasOld, pieces.changed.isEmpty { try? FileManager.default.removeItem(at: old) }
        tidyUp(isComplete: !read.contains { $0 == nil })
    }

    private func ready(_ stored: StoredClip) -> StoredClip? {
        var c = stored
        if c.textFile == true {
            guard let bytes = try? vault.read(textURL(c.id)), let t = String(data: bytes, encoding: .utf8) else { return nil }
            c.clip.text = t
        }
        // Versions before 1.7 took any time from other devices, also one that no later change can follow (§0).
        if let ts = c.pinTs, !Wire.isTime(ts) { c.pinTs = nil }
        // A pin from 1.3 never had a pin time and so never synced. As the oldest possible pin change it now
        // reaches the other devices, and any later pin or unpin there still wins (§12.4).
        if c.pinned && c.pinTs == nil && c.clip.isPinnable { c.pinTs = 1 }
        return kept(c)
    }

    private static func concurrently<A, B>(_ list: [A], _ work: (A) -> B?) -> [B?] {
        var out = [B?](repeating: nil, count: list.count)
        let lock = NSLock()
        DispatchQueue.concurrentPerform(iterations: list.count) { i in
            let result = work(list[i])
            lock.lock()
            out[i] = result
            lock.unlock()
        }
        return out
    }

    /// Files without an item: Nearclip was ended while it restored a backup, or before it saved what just arrived. And files from before 1.1,
    /// which get encrypted.
    private func tidyUp(isComplete: Bool) {
        let files = ((try? FileManager.default.contentsOfDirectory(at: blobs, includingPropertiesForKeys: nil)) ?? []).filter { ["bin", "txt", "fmt", "pic"].contains($0.pathExtension) }
        let orphans = isComplete ? files.filter { times[$0.deletingPathExtension().lastPathComponent] == nil } : []
        io.async { [vault] in
            for file in orphans { try? FileManager.default.removeItem(at: file) }
            for file in files { vault.upgrade(file) }
        }
    }

    // MARK: Items

    func has(_ id: String) -> Bool { times[id] != nil }
    func clip(_ id: String) -> StoredClip? { index(of: id).map { history[$0] } }

    private func index(of id: String) -> Int? {
        guard let ts = times[id] else { return nil }
        var i = place(of: ts)
        while i < history.count, history[i].orderingTs == ts {
            if history[i].id == id { return i }
            i += 1
        }
        return nil
    }

    /// Where the first item is that is not newer than this.
    private func place(of ts: Int64) -> Int {
        var low = 0, high = history.count
        while low < high {
            let middle = (low + high) / 2
            if history[middle].orderingTs > ts { low = middle + 1 } else { high = middle }
        }
        return low
    }

    private func count(_ sc: StoredClip, _ n: Int) {
        if sc.clip.isCode || sc.clip.isSensitive {
            if n > 0 { shortLived.insert(sc.id) } else { shortLived.remove(sc.id) }
        }
        guard !sc.pinned else { return }
        func add(to tally: inout Tally) {
            if sc.clip.isImage { tally.images += n; return }
            tally.texts += n
            tally.bytes += n * (sc.clip.text?.utf8.count ?? 0)
        }
        if sc.restoredAt == nil { add(to: &arrived) } else { add(to: &restored) }
    }

    @discardableResult
    func add(_ clip: StoredClip, blob: Data?) -> Bool {
        guard !has(clip.id) else { return false }
        if let blob {
            do { try vault.write(blob, to: blobURL(clip.id)) }
            catch { return false }
        }
        let sc = kept(clip)
        history.insert(sc, at: place(of: sc.orderingTs))
        note(sc)
        saveSoon()
        return true
    }

    private func note(_ sc: StoredClip) {
        times[sc.id] = sc.orderingTs
        pieces.add(sc)
        count(sc, 1)
    }

    func markDelivered(_ id: String) -> StoredClip? {
        guard let sc = clip(id), sc.delivered != true else { return nil }
        return update(id) { ($0.delivered, $0.refused) = (true, nil) }
    }

    /// Changes a stored clip in place (pin state, refusals) and saves soon.
    func update(_ id: String, _ change: (inout StoredClip) -> Void) -> StoredClip? {
        guard let i = index(of: id) else { return nil }
        count(history[i], -1)
        change(&history[i])
        count(history[i], 1)
        pieces.touch(id)
        saveSoon()
        return history[i]
    }

    @discardableResult
    func remove(_ id: String) -> Bool { !remove([id]).isEmpty }

    /// Returns the ones that were here.
    @discardableResult
    func remove(_ ids: [String]) -> [StoredClip] {
        var gone: [StoredClip] = []
        if ids.count < 10 {
            for id in ids { if let i = index(of: id) { gone.append(history.remove(at: i)) } }
        } else {
            let wanted = Set(ids)
            history.removeAll { sc in
                guard wanted.contains(sc.id) else { return false }
                gone.append(sc)
                return true
            }
        }
        for sc in gone {
            times[sc.id] = nil
            pieces.remove(sc.id)
            count(sc, -1)
            removeFiles(of: sc)
        }
        if !gone.isEmpty { saveSoon() }
        return gone
    }

    // MARK: Many at once (PROTOCOL.md §14.7, §16.3)

    /// Stores the picture of an item that is added with all the others once the whole backup was read.
    func storeBlob(_ blob: Data, for id: String) throws { try vault.write(blob, to: blobURL(id)) }

    func removeBlob(_ id: String) { try? FileManager.default.removeItem(at: blobURL(id)) }

    func add(contentsOf clips: [StoredClip]) {
        let fresh = clips.filter { !has($0.id) }.map(kept)
        history = (history + fresh).sorted { $0.orderingTs > $1.orderingTs }
        for sc in fresh { note(sc) }
        saveSoon()
    }

    /// The same item under a new id.
    func renew(_ id: String, now: Int64) -> StoredClip? {
        guard var c = clip(id) else { return nil }
        (c.clip, c.formatFile) = (complete(c), nil)
        c.clip.id = newNearclipId()
        c.pinTs = c.pinned ? now : nil
        c.renewed = true
        let blob = c.clip.isImage ? blobData(id) : nil
        guard !c.clip.isImage || blob != nil, add(c, blob: blob) else { return nil }
        if let picture = linkPicture(id) { _ = storeLinkPicture(picture, for: c.id) }
        remove(id)
        return clip(c.id)
    }

    // MARK: What is not kept

    /// Clips of this kind from before this moment are not kept; nil when they are kept for ever (§14.1).
    func cutoff(image: Bool, now: Int64) -> Int64? {
        let days = image ? imageDays : textDays
        return days > 0 ? now - Int64(days) * 86_400_000 : nil
    }

    /// When the history is full, the ordering time that a clip of this kind has to be newer than to stay.
    func limit(image: Bool) -> Int64? {
        guard image ? arrived.images >= limits.images : arrived.texts >= limits.texts || arrived.bytes >= limits.bytes else { return nil }
        return history.last { !$0.pinned && $0.restoredAt == nil && $0.clip.isImage == image }?.orderingTs
    }

    /// Keeps the newest deletions. Every inventory lists many of them, so another device must not decide how many there are.
    func limitTombstones() {
        guard tombstones.count > Self.maxTombstones else { return }
        let newest = tombstones.sorted { ($0.value, $0.key) > ($1.value, $1.key) }.prefix(Self.maxTombstones)
        tombstones = Dictionary(uniqueKeysWithValues: newest.map { ($0.key, $0.value) })
    }

    /// Applies retention and the limits to unpinned clips. Returns removed ids (local only, no tombstones).
    func prune(now: Int64 = nowMs()) -> [String] {
        var drop: [String] = []
        let texts = cutoff(image: false, now: now), images = cutoff(image: true, now: now)
        if let latest = [texts, images].compactMap({ $0 }).max() {
            // The old ones are at the end.
            for c in history.reversed() {
                guard c.orderingTs < latest else { break }
                if !c.pinned, let cutoff = c.clip.isImage ? images : texts, c.keptSince < cutoff { drop.append(c.id) }
            }
        }
        remove(drop)
        // Restored items are counted by themselves. They are old, so a full history would drop them at once, and they must not
        // push out what was there.
        for isRestored in [false, true] {
            var tally = isRestored ? restored : arrived, more: [String] = []
            guard tally.texts > limits.texts || tally.images > limits.images || tally.bytes > limits.bytes else { continue }
            for c in history.reversed() where !c.pinned && (c.restoredAt != nil) == isRestored {
                if c.clip.isImage {
                    guard tally.images > limits.images else { continue }
                    tally.images -= 1
                } else {
                    guard tally.texts > limits.texts || tally.bytes > limits.bytes else { continue }
                    tally.texts -= 1
                    tally.bytes -= c.clip.text?.utf8.count ?? 0
                }
                more.append(c.id)
            }
            remove(more)
            drop += more
        }
        return drop
    }

    /// Forgets old deletions (§16.3).
    func pruneTombstones(now: Int64) {
        // Versions before 1.7 stored any number of them, also from the future.
        if tombstones.contains(where: { $0.value < now - Self.tombstoneLifetime || $0.value > now }) {
            tombstones = tombstones.filter { $0.value >= now - Self.tombstoneLifetime }.mapValues { min($0, now) }
            saveSoon()
        }
        limitTombstones()
        for marked in [\NodeStore.clearTombstones, \.backTombstones] where self[keyPath: marked].contains(where: { tombstones[$0] == nil }) {
            self[keyPath: marked] = self[keyPath: marked].filter { tombstones[$0] != nil }
            saveSoon()
        }
    }

    // MARK: Saving

    func saveSoon(after delay: TimeInterval = 0.3) {
        guard !saveScheduled else { return }
        saveScheduled = true
        owner.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self else { return }
            self.saveScheduled = false
            self.save(sync: false)
        }
    }

    func saveNow() { save(sync: true) }

    private func save(sync: Bool) {
        var s = state
        s.members = Array(members.values).sorted { $0.addedAt < $1.addedAt }
        // Empty ones last: their items can be on the way to another piece.
        let changed = pieces.changed.map { n in (n: n, clips: (pieces.ids[n] ?? []).compactMap(index).sorted().map { history[$0] }) }.sorted { $0.clips.count > $1.clips.count }
        for piece in changed where piece.clips.isEmpty { pieces.forget(piece.n) }
        pieces.changed = []
        let deletions = deletionsChanged ? PersistedDeletions(at: tombstones, cleared: clearTombstones, back: backTombstones) : nil
        deletionsChanged = false
        let work = { [vault, directory] () -> (pieces: [Int], deletions: Bool) in
            func write(_ value: some Encodable, _ url: URL) -> Bool { (try? vault.write(JSONEncoder().encode(value), to: url)) != nil }
            let hasFailed = deletions.map { !write($0, directory.appendingPathComponent("deleted.json")) } ?? false
            _ = write(s, directory.appendingPathComponent("state.json"))
            var failed: [Int] = []
            for (n, clips) in changed {
                if clips.isEmpty {
                    // When a piece before could not be written, its items may only be here.
                    if failed.isEmpty { try? FileManager.default.removeItem(at: self.pieceURL(n)) } else { failed.append(n) }
                } else if !write(PersistedHistory(clips: clips.compactMap(self.forDisk)), self.pieceURL(n)) {
                    failed.append(n)
                }
            }
            return (failed, hasFailed)
        }
        if sync { saved(io.sync(execute: work)) } else {
            io.async {
                let result = work()
                self.owner.async { self.saved(result) }
            }
        }
    }

    /// What could not be written is tried again.
    private func saved(_ failed: (pieces: [Int], deletions: Bool)) {
        guard !failed.pieces.isEmpty || failed.deletions else { return }
        pieces.changed.formUnion(failed.pieces)
        if failed.deletions { deletionsChanged = true }
        saveSoon(after: 5)
    }

    /// Without a long text, which gets a file of its own.
    private func forDisk(_ stored: StoredClip) -> StoredClip? {
        guard let t = stored.clip.text, t.utf8.count > Self.inlineTextLimit else { return stored }
        let url = textURL(stored.id)
        if !FileManager.default.fileExists(atPath: url.path) { guard (try? vault.write(Data(t.utf8), to: url)) != nil else { return stored } }
        var c = stored
        c.clip.text = nil
        c.textFile = true
        return c
    }
}
