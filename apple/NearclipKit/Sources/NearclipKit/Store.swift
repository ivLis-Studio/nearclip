import Foundation
import Security

/// Where the group key lives. Apps use the Keychain, the CLI a file.
public protocol SecretStore: AnyObject {
    func load(_ account: String) -> Data?
    func loadChecked(_ account: String) throws -> Data?
    func save(_ data: Data, account: String) throws
    func delete(_ account: String)
}

public extension SecretStore {
    func loadChecked(_ account: String) throws -> Data? { load(account) }
}

public final class FileSecretStore: SecretStore {
    let directory: URL

    public init(directory: URL) {
        self.directory = directory
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    private func url(_ account: String) -> URL { directory.appendingPathComponent(account + ".secret") }

    public func load(_ account: String) -> Data? { try? Data(contentsOf: url(account)) }

    public func save(_ data: Data, account: String) throws {
        let u = url(account)
        try data.write(to: u, options: [.atomic])
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: u.path)
    }

    public func delete(_ account: String) { try? FileManager.default.removeItem(at: url(account)) }
}

public final class KeychainSecretStore: SecretStore {
    let service: String

    public init(service: String = "studio.ivlis.nearclip") { self.service = service }

    private func base(_ account: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: service,
         kSecAttrAccount as String: account]
    }

    public func load(_ account: String) -> Data? {
        var q = base(account)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess else { return nil }
        return out as? Data
    }

    public func loadChecked(_ account: String) throws -> Data? {
        var q = base(account)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary, &out)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = out as? Data else { throw NearclipError.io("keychain \(status)") }
        return data
    }

    public func save(_ data: Data, account: String) throws {
        // Updating in place preserves the previous key if the Keychain is temporarily unavailable.
        let attributes: [String: Any] = [kSecValueData as String: data]
        let updated = SecItemUpdate(base(account) as CFDictionary, attributes as CFDictionary)
        if updated == errSecSuccess { return }
        guard updated == errSecItemNotFound else { throw NearclipError.io("keychain \(updated)") }
        var q = base(account)
        q[kSecValueData as String] = data
        q[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(q as CFDictionary, nil)
        guard status == errSecSuccess else { throw NearclipError.io("keychain \(status)") }
    }

    public func delete(_ account: String) { SecItemDelete(base(account) as CFDictionary) }
}

/// The newest "clear history" of the current group, `at` in this device's clock (PROTOCOL.md §12.2).
struct ClearMarker: Codable, Equatable {
    var id: String
    var at: Int64
    var group: String
}

/// A pin change for a clip that is not stored yet (§12.4); `at`: when it was remembered.
struct PendingPin: Codable, Equatable {
    var pinned: Bool
    var ts: Int64
    var at: Int64
}

/// The same for a folder (§14.3).
struct PendingFolder: Codable, Equatable {
    var name: String
    var ts: Int64
    var at: Int64
}

/// The same for keywords (§15.2).
struct PendingKeywords: Codable, Equatable {
    var words: [String]
    var ts: Int64
    var at: Int64
}

/// A group this device merged out of (PROTOCOL.md §5.3). Its key stays in the secret store for a while, so that members
/// that were away can still be handed the new group.
struct PreviousGroup: Codable, Equatable {
    var id: String
    var mergedAt: Int64
    /// Everyone who knows the key. Once one of them is removed, the key must not open anything any more.
    var members: [String]
    /// Members not seen in the new group yet.
    var waiting: [String]

    static let lifetime: Int64 = 30 * 86_400_000
    static let limit = 8
}

struct PersistedState: Codable {
    var deviceId: String
    var deviceName: String
    var groupId: String
    var joinedAt: Int64
    var members: [MemberRecord]
    var endpoints: [String: [Endpoint]]
    var lastSeen: [String: Int64]
    var tombstones: [String: Int64]
    var clipboardOrder: Int64?
    var policies: [String: SyncPolicy]?
    var clear: ClearMarker?
    var pendingPins: [String: PendingPin]?
    /// Tombstones made by applying a clear marker (§12.2). `inv` to `clear1` peers leaves them out: those peers apply
    /// the marker instead, which keeps the clips they have pinned. Dropped together with the tombstone.
    var clearTombstones: Set<String>?
    /// When this device installed a rotated group key (§12.8).
    var rekeyedAt: Int64?
    /// When each member last opened a session with this device (§12.8).
    var sessionAt: [String: Int64]?
    /// Groups this device merged out of whose members have not all followed yet, oldest first (§5.3).
    var previous: [PreviousGroup]?
    var pendingFolders: [String: PendingFolder]?
    /// What the members of the group get (§14.5).
    var rules: [RuleItem]?
    var pendingKeywords: [String: PendingKeywords]?
}

private struct PersistedHistory: Codable { var clips: [StoredClip] }
private struct SideFormats: Codable { var html: String?; var rtf: String? }

/// Persistent node state. Only touched on the node queue; writes happen on a background queue.
final class NodeStore {
    let directory: URL
    let blobs: URL
    private let vault: LocalVault
    private let cache: URL
    private let cacheLock = NSLock()
    var state: PersistedState
    var members: [String: MemberRecord]
    private(set) var history: [StoredClip] = []
    private var ids = Set<String>()
    /// Days to keep clips that are not pinned: texts with links, and images. 0 keeps them for ever.
    var textDays = 30
    var imageDays = 30
    var maxItems = 1000
    private let io = DispatchQueue(label: "studio.ivlis.nearclip.store", qos: .utility)
    private var saveScheduled = false
    private let owner: DispatchQueue
    static let inlineTextLimit = 256 * 1024
    /// More deletions than a month brings.
    static let maxTombstones = 20_000

    init(directory: URL, defaultName: String, owner: DispatchQueue, secrets: SecretStore) throws {
        vault = try LocalVault(secrets: secrets)
        cache = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-preview-" + UUID().uuidString)
        try FileManager.default.createDirectory(at: cache, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        self.directory = directory
        self.blobs = directory.appendingPathComponent("blobs", isDirectory: true)
        self.owner = owner
        try? FileManager.default.createDirectory(at: blobs, withIntermediateDirectories: true)
        let dec = JSONDecoder()
        for name in ["state.json", "history.json"] {
            let u = directory.appendingPathComponent(name)
            if FileManager.default.fileExists(atPath: u.path) { _ = try vault.read(u) }
        }
        // A link does without a picture that cannot be read.
        let side = ((try? FileManager.default.contentsOfDirectory(at: blobs, includingPropertiesForKeys: nil)) ?? [])
            .filter { ["bin", "txt", "fmt", "pic"].contains($0.pathExtension) }
        for u in side where u.pathExtension != "pic" { _ = try vault.read(u) }
        if let d = try? vault.read(directory.appendingPathComponent("state.json")),
           let s = try? dec.decode(PersistedState.self, from: d) {
            state = s
        } else {
            state = PersistedState(deviceId: newNearclipId(), deviceName: defaultName, groupId: newNearclipId(),
                                   joinedAt: nowMs(), members: [], endpoints: [:], lastSeen: [:], tombstones: [:])
        }
        members = Dictionary(state.members.map { ($0.id, $0) }, uniquingKeysWith: { a, b in a.updatedAt >= b.updatedAt ? a : b })
        if let d = try? vault.read(directory.appendingPathComponent("history.json")),
           let h = try? dec.decode(PersistedHistory.self, from: d) {
            var loaded: [StoredClip] = []
            for var c in h.clips {
                if c.textFile == true {
                    guard let bytes = try? vault.read(textURL(c.id)), let t = String(data: bytes, encoding: .utf8) else { continue }
                    c.clip.text = t
                }
                if c.formatFile == true, let bytes = try? vault.read(formatURL(c.id)),
                   let f = try? dec.decode(SideFormats.self, from: bytes) {
                    c.clip.html = f.html
                    c.clip.rtf = f.rtf
                }
                // Versions before 1.7 took any time from other devices, also one that no later change can follow (§0).
                if let ts = c.pinTs, !Wire.isTime(ts) { c.pinTs = nil }
                // A pin from 1.3 never had a pin time and so never synced. As the oldest possible pin change it now
                // reaches the other devices, and any later pin or unpin there still wins (§12.4).
                if c.pinned && c.pinTs == nil && c.clip.isPinnable { c.pinTs = 1 }
                loaded.append(c)
            }
            history = loaded.sorted { $0.orderingTs > $1.orderingTs }
            ids = Set(history.map(\.id))
            // Pictures without an item: Nearclip was ended while it restored a backup, or before it saved what just arrived.
            for u in side where !ids.contains(u.deletingPathExtension().lastPathComponent) { try? FileManager.default.removeItem(at: u) }
        }
    }

    func blobURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".bin") }
    func textURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".txt") }
    func formatURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".fmt") }
    private func linkPictureURL(_ id: String) -> URL { blobs.appendingPathComponent(id + ".pic") }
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
    deinit { try? FileManager.default.removeItem(at: cache) }

    func has(_ id: String) -> Bool { ids.contains(id) }
    func clip(_ id: String) -> StoredClip? { history.first { $0.id == id } }

    @discardableResult
    func add(_ clip: StoredClip, blob: Data?) -> Bool {
        guard !ids.contains(clip.id) else { return false }
        if let blob {
            do { try vault.write(blob, to: blobURL(clip.id)) }
            catch { return false }
        }
        let idx = history.firstIndex { $0.orderingTs <= clip.orderingTs } ?? history.count
        history.insert(clip, at: idx)
        ids.insert(clip.id)
        saveSoon()
        return true
    }

    func markDelivered(_ id: String) -> StoredClip? {
        guard let i = history.firstIndex(where: { $0.id == id }), history[i].delivered != true else { return nil }
        history[i].delivered = true
        history[i].refused = nil
        saveSoon()
        return history[i]
    }

    /// Changes a stored clip in place (pin state, refusals) and saves soon.
    func update(_ id: String, _ change: (inout StoredClip) -> Void) -> StoredClip? {
        guard let i = history.firstIndex(where: { $0.id == id }) else { return nil }
        change(&history[i])
        saveSoon()
        return history[i]
    }

    @discardableResult
    func remove(_ id: String) -> Bool {
        guard ids.contains(id) else { return false }
        history.removeAll { $0.id == id }
        ids.remove(id)
        try? FileManager.default.removeItem(at: blobURL(id))
        try? FileManager.default.removeItem(at: textURL(id))
        try? FileManager.default.removeItem(at: formatURL(id))
        try? FileManager.default.removeItem(at: linkPictureURL(id))
        cacheLock.lock()
        try? FileManager.default.removeItem(at: cache.appendingPathComponent(id + ".bin"))
        cacheLock.unlock()
        saveSoon()
        return true
    }

    // MARK: Restored items (PROTOCOL.md §14.7)

    /// Stores the picture of an item that is added with all the others once the whole backup was read.
    func storeBlob(_ blob: Data, for id: String) throws { try vault.write(blob, to: blobURL(id)) }

    func removeBlob(_ id: String) { try? FileManager.default.removeItem(at: blobURL(id)) }

    func add(contentsOf clips: [StoredClip]) {
        history = (history + clips).sorted { $0.orderingTs > $1.orderingTs }
        ids.formUnion(clips.map(\.id))
        saveSoon()
    }

    /// The same item under a new id.
    func renew(_ id: String, now: Int64) -> StoredClip? {
        guard var c = clip(id) else { return nil }
        c.clip.id = newNearclipId()
        c.pinTs = c.pinned ? now : nil
        c.renewed = true
        let blob = c.clip.isImage ? blobData(id) : nil
        guard !c.clip.isImage || blob != nil, add(c, blob: blob) else { return nil }
        if let picture = linkPicture(id) { _ = storeLinkPicture(picture, for: c.id) }
        remove(id)
        return c
    }

    /// Clips of this kind from before this moment are not kept; nil when they are kept for ever (§14.1).
    func cutoff(image: Bool, now: Int64) -> Int64? {
        let days = image ? imageDays : textDays
        return days > 0 ? now - Int64(days) * 86_400_000 : nil
    }

    /// Keeps the newest deletions. Every inventory lists all of them, so another device must not decide how many there are.
    func limitTombstones() {
        guard state.tombstones.count > Self.maxTombstones else { return }
        let newest = state.tombstones.sorted { ($0.value, $0.key) > ($1.value, $1.key) }.prefix(Self.maxTombstones)
        state.tombstones = Dictionary(uniqueKeysWithValues: newest.map { ($0.key, $0.value) })
    }

    /// Applies retention and the item cap to unpinned clips. Returns removed ids (local only, no tombstones).
    func prune(now: Int64 = nowMs()) -> [String] {
        var drop = Set<String>()
        let texts = cutoff(image: false, now: now), images = cutoff(image: true, now: now)
        for c in history where !c.pinned {
            if let cutoff = c.clip.isImage ? images : texts, c.keptSince < cutoff { drop.insert(c.id) }
        }
        // Restored items are counted by themselves. They are old, so a full history would drop them at once, and they must not
        // push out what was there.
        for restored in [false, true] {
            let unpinned = history.filter { !$0.pinned && !drop.contains($0.id) && ($0.restoredAt != nil) == restored }
            if unpinned.count > maxItems { for c in unpinned.suffix(unpinned.count - maxItems) { drop.insert(c.id) } }
        }
        for id in drop { remove(id) }
        let tombCutoff = now - 30 * 86_400_000
        let before = state.tombstones.count
        // Versions before 1.7 stored any number of them, also from the future.
        state.tombstones = state.tombstones.filter { $0.value >= tombCutoff }.mapValues { min($0, now) }
        limitTombstones()
        if before != state.tombstones.count { saveSoon() }
        if let cleared = state.clearTombstones {
            let kept = cleared.filter { state.tombstones[$0] != nil }
            if kept.count != cleared.count {
                state.clearTombstones = kept.isEmpty ? nil : kept
                saveSoon()
            }
        }
        return Array(drop)
    }

    func saveSoon() {
        guard !saveScheduled else { return }
        saveScheduled = true
        owner.asyncAfter(deadline: .now() + 0.3) { [weak self] in
            guard let self else { return }
            self.saveScheduled = false
            self.writeSnapshot(sync: false)
        }
    }

    func saveNow() { writeSnapshot(sync: true) }

    private func writeSnapshot(sync: Bool) {
        var s = state
        s.members = Array(members.values).sorted { $0.addedAt < $1.addedAt }
        var clips: [StoredClip] = []
        var sideTexts: [(URL, String)] = []
        var sideFormats: [(URL, SideFormats)] = []
        for var c in history {
            if let t = c.clip.text, t.utf8.count > Self.inlineTextLimit {
                sideTexts.append((textURL(c.id), t))
                c.clip.text = nil
                c.textFile = true
            }
            // HTML and RTF up to 2 MiB each: large ones live next to the text instead of in history.json (§12.5).
            if (c.clip.html?.utf8.count ?? 0) + (c.clip.rtf?.utf8.count ?? 0) > Self.inlineTextLimit {
                sideFormats.append((formatURL(c.id), SideFormats(html: c.clip.html, rtf: c.clip.rtf)))
                c.clip.html = nil
                c.clip.rtf = nil
                c.formatFile = true
            }
            clips.append(c)
        }
        let dir = directory
        let vault = self.vault
        let work = {
            let enc = JSONEncoder()
            for (url, text) in sideTexts where !FileManager.default.fileExists(atPath: url.path) {
                try? vault.write(Data(text.utf8), to: url)
            }
            for (url, formats) in sideFormats where !FileManager.default.fileExists(atPath: url.path) {
                if let d = try? enc.encode(formats) { try? vault.write(d, to: url) }
            }
            if let d = try? enc.encode(s) { try? vault.write(d, to: dir.appendingPathComponent("state.json")) }
            if let d = try? enc.encode(PersistedHistory(clips: clips)) { try? vault.write(d, to: dir.appendingPathComponent("history.json")) }
        }
        if sync { io.sync(execute: work) } else { io.async(execute: work) }
    }
}

