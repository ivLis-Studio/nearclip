import Foundation
import Network

/// What a member session proves and is keyed with when it is not the current key: the one of a previous group, or one that was replaced
/// (PROTOCOL.md §4.1, §5.3, §16.2). `account`: where it is in the secret store.
struct GroupKeys { var account: String; var tag: String; var auth: Data }

/// How to start pairing with a device (PROTOCOL.md §5.3).
enum PairingStart {
    /// Join its group.
    case join
    /// Ask to join, and say which devices would be lost by that, so it can turn the request into an offer.
    case ask
    /// Offer it a place in this group.
    case offer
}

/// The Nearclip engine: listener, Bonjour, sessions, pairing, gossip and history.
/// Everything runs on `queue`; events are delivered on `eventQueue`.
public final class NearclipNode: @unchecked Sendable {
    public struct Config {
        public var stateDirectory: URL
        public var deviceName: String
        public var platform: String
        public var model: String?
        public var appVersion: String?
        public var port: UInt16
        public var bonjour: Bool
        public var secretStore: SecretStore
        /// Embedded Tailscale node (remote connection, PROTOCOL.md §10). nil = not available.
        public var tailnet: TailnetOptions?
        /// Tests and demos: never dial or advertise LAN endpoints, so sessions must go through the tailnet
        /// (what a phone on mobile data looks like to the other devices).
        public var lanDial = true
        /// Tests and demos: send image chunks at about this many bytes per second, like a slow network, so the
        /// receiving side's progress can be seen (PROTOCOL.md §6.6). 0: as fast as the connection takes them.
        public var blobPace = 0
        /// What was copied here last still goes out as a copy, and not as history, to a device that connects within this many ms (PROTOCOL.md §6.2).
        /// 0: never, for tests of the history.
        public var liveRetry: Int64 = 0
        /// Unix time in ms. Tests pass a fake clock; history ordering, expiry and markers read it.
        public var clock: @Sendable () -> Int64 = { nowMs() }
        /// A member that missed a key rotation is reported as needing pairing again after this long (PROTOCOL.md §12.8).
        public var repairGrace: Int64 = 30_000
        /// Weekday (1 = Monday) and minute of the day of a moment in this device's time zone. Tests pass another local time.
        public var localTime: @Sendable (Int64) -> (weekday: Int, minute: Int) = { ms in
            let c = Calendar(identifier: .gregorian).dateComponents([.weekday, .hour, .minute], from: Date(timeIntervalSince1970: Double(ms) / 1000))
            return (((c.weekday ?? 1) + 5) % 7 + 1, (c.hour ?? 0) * 60 + (c.minute ?? 0))
        }
        /// Tests: files on the same network count as mobile data as well while the connection is metered (PROTOCOL.md §14.6).
        public var metersLan = false
        /// Compares all of the history with the other devices (PROTOCOL.md §16.3). The share extension has none.
        public var comparesHistory = true
        /// How long unpinned items are kept from the start, before anybody calls `setRetention`.
        public var retention: (textDays: Int, imageDays: Int) = (30, 30)

        public init(stateDirectory: URL, deviceName: String, platform: String, model: String? = nil,
                    appVersion: String? = nil, port: UInt16 = 45821, bonjour: Bool = true, secretStore: SecretStore,
                    tailnet: TailnetOptions? = nil, liveRetry: Int64 = 0, retention: (textDays: Int, imageDays: Int) = (30, 30)) {
            self.stateDirectory = stateDirectory; self.deviceName = deviceName; self.platform = platform
            self.model = model; self.appVersion = appVersion; self.port = port; self.bonjour = bonjour
            self.secretStore = secretStore; self.tailnet = tailnet; self.liveRetry = liveRetry; self.retention = retention
        }
    }

    struct Discovered {
        var id: String
        var name: String
        var platform: String
        var gt: String
        var pm: Bool
        var endpoint: NWEndpoint
    }

    private struct Ticket {
        var secret: Data
        var expires: Date
        var failures: Int
    }

    /// What a message leaves behind is freed after it, also while the next ones wait already.
    public let queue = DispatchQueue(label: "studio.ivlis.nearclip.node", autoreleaseFrequency: .workItem)
    public var eventQueue: DispatchQueue = .main
    public var onEvent: ((NodeEvent) -> Void)?

    let config: Config
    let store: NodeStore
    let fileTransfers: FileTransfers
    let fileVerifier = DispatchQueue(label: "studio.ivlis.nearclip.file-verification", qos: .utility)
    var verifyingFiles: [String: PeerSession] = [:]
    var filePulls: [String: FilePullWindow] = [:]
    var remotePausedFiles: [String: PeerSession] = [:]
    public let deviceId: String
    private(set) var deviceName: String
    var platform: String { config.platform }
    private(set) var groupKey: Data
    private(set) var groupTag: String
    private(set) var authKey: Data
    /// Who this device is to the others when the key has changed (§16.2); nil in a share extension that was not told.
    private let identity: EphemeralKey?
    /// Keys of `store.state.previous`, for members that have not followed yet (§5.3, §16.2).
    private var previousKeys: [GroupKeys] = []
    /// Handovers to a member that did not show up in the current group afterwards.
    private var handovers: [String: (count: Int, last: Date)] = [:]
    static let handoverLimit = 6
    /// So long a session waits for the key that the peer has said it has.
    private static let keyTimeout: TimeInterval = 15
    /// So far apart the clocks of two devices can be. One that is ahead by more is not believed that somebody was added again (§16.2).
    private static let clocksApart: Int64 = 2 * 86_400_000
    /// This device sets right what the others know about it at most once in this time.
    private static let correctionPause: Int64 = 60_000
    /// An identity that took the place of another one counts when it has been the same for so long.
    private static let doubtTime: Int64 = 30 * 86_400_000
    /// Entries of an inventory that are looked at, several times what a device lists (§6.2, §12.4), and ids in one request. This app
    /// answered no more of them before 1.7. The others ask for everything at once.
    static let maxInventory = 5000
    static let maxWanted = 500
    /// Records of members, also of removed ones. No group comes near it.
    static let maxMembers = 1000
    /// Images of one session that are announced and not complete, and those of them that are being put together in memory. A device
    /// sends the pieces of one after those of another.
    static let maxPendingImages = 1000
    static let maxImagesAtOnce = 8
    /// Images that are only announced, by all devices together (§6.6).
    static let maxAnnouncedImages = 100
    /// Clips on their way to one session (see `sendLater`), and the bytes of them the network has not taken yet.
    static let maxBacklog = 5000
    static let maxPendingBytes = 4 * Wire.chunkSize
    /// How long a device that was just added gets redialed every second when it does not know the group yet (ms).
    private static let settling: Int64 = 10_000

    private var listener: NWListener?
    private var browser: NWBrowser?
    private(set) var port: UInt16 = 0
    var sessions = Set<PeerSession>()
    var online: [String: PeerSession] = [:]
    private var dialing: [String: Date] = [:]
    var backoff: [String: (next: Date, delay: TimeInterval)] = [:]
    private(set) var discovered: [String: Discovered] = [:]
    private var ticket: Ticket?
    private var codeSession: PeerSession?
    private var codeAttempts: [Date] = []
    private var joining = false
    private var joinSession: PeerSession?
    private var pairingMode = false
    var paused = false
    private(set) var running = false
    private var timer: DispatchSourceTimer?
    var newestLocalTs: Int64 = 0
    /// What was copied here last. It no longer counts when `newestLocalTs` says that something else came onto the clipboard since.
    private var lastCopy: (id: String, at: Int64)?
    /// "Sync images": off refuses incoming images (PROTOCOL.md §12.3).
    var syncImages = true
    /// "Receive copied files automatically" (§12.7).
    var autoReceiveCopiedFiles = true
    private var lastRepair: [String: String] = [:]
    /// The largest files and copied batches taken without asking, on an ordinary connection and over mobile data; nil for any
    /// size, 0 for none (§14.6).
    var autoReceive: (wifi: Int64?, mobile: Int64?) = (Int64(FileTransfers.automaticLimit), 10_000_000)
    /// The system reports the connection as one that costs money.
    var metered = false
    /// Clips that came and were not kept, so that they are not asked for again while this runs: older than the retention
    /// (§14.1), or against this device's own rule (§14.5).
    enum Dropped { case age, rule }
    var dropped: [String: Dropped] = [:]
    /// What was compared last with each device, all of it and by day (§16.3).
    var finishedDays: [String: (all: String?, days: [Int64: String])] = [:]
    /// "Open links from my devices", and links on their way to and from other devices (§13.2).
    var opensLinks = true
    var sentLinks: [String: SentLink] = [:]
    var askedLinks: [AskedLink] = []
    /// This device's own battery (§13.3).
    var battery: BatteryStatus?
    /// "Search text in images" (§13.4).
    var readsImageText = true
    /// "Remove location from photos" (§13.5).
    private var removesPhotoLocation = true
    /// The connection check in progress (§13.6).
    var check: RunningCheck?

    /// A live image arriving from another device (PROTOCOL.md §6.6). The same clip can come through several
    /// sessions (forwarding); the transfer ends when one of them delivers it or all of them are gone.
    private struct Transfer {
        var from: String
        var total: Int
        var received: Int
        var sessions: Set<ObjectIdentifier>
        var updated: Date
    }
    private var transfers: [String: Transfer] = [:]
    /// Images this device announced and has not sent or cancelled yet.
    private var announced: [String: Date] = [:]
    /// A transfer that makes no progress for this long is reported as failed (§6.6).
    static let transferTimeout: TimeInterval = 60

    // Remote connection (embedded Tailscale node, PROTOCOL.md §10).
    /// Tailnet port every Nearclip node accepts connections on.
    static let tailnetPort = 45821
    /// Tailnet candidates start this much later than LAN candidates (§10.3).
    static let tailnetDelay: TimeInterval = 0.4
    private var remoteEnabled = false
    private var tailnetStatus = TailnetStatus.off
    private var tailnetListener: NWListener?
    private var tailnetForwardPort: UInt16 = 0
    private var tailnetGeneration = 0
    private var tailnetReach = ""
    private let tailnetQueue = DispatchQueue(label: "studio.ivlis.nearclip.tailnet")
    private var pathMonitor: NWPathMonitor?
    /// Members that are close but share no network (§16.10).
    var nearby = Nearby()
    private var pathSignature: String?
    private var pathWork: DispatchWorkItem?

    public init(config: Config) throws {
        self.config = config
        try FileManager.default.createDirectory(at: config.stateDirectory, withIntermediateDirectories: true)
        let store = try NodeStore(directory: config.stateDirectory, defaultName: config.deviceName, owner: queue, secrets: config.secretStore)
        (store.textDays, store.imageDays) = config.retention
        self.store = store
        self.fileTransfers = try FileTransfers(config.stateDirectory.appendingPathComponent("transfers", isDirectory: true), secrets: config.secretStore)
        deviceId = store.state.deviceId
        deviceName = store.state.deviceName
        let key: Data
        if let k = config.secretStore.load("group-key-" + store.state.groupId), k.count == 32 {
            key = k
        } else {
            // First launch (or the key is gone): start a fresh solo group.
            key = NCCrypto.random(32)
            store.state.groupId = newNearclipId()
            store.state.joinedAt = config.clock()
            store.members = [:]
            store.state.endpoints = [:]
            for g in store.state.previous ?? [] { config.secretStore.delete("group-key-" + g.id) }
            store.state.previous = nil
            try config.secretStore.save(key, account: "group-key-" + store.state.groupId)
        }
        groupKey = key
        groupTag = NCCrypto.groupTag(key)
        authKey = NCCrypto.authKey(key)
        identity = try Self.identity(in: config)
        for g in store.state.previous ?? [] {
            guard let k = config.secretStore.load(g.account), k.count == 32 else { continue }
            // Of a key that was replaced only what opens a session is kept.
            previousKeys.append(GroupKeys(account: g.account, tag: g.replaced ?? NCCrypto.groupTag(k), auth: g.replaced == nil ? NCCrypto.authKey(k) : k))
        }
        newestLocalTs = store.state.clipboardOrder ?? 0
        ensureOwnRecord()
        store.saveNow()
        let legacy = Array(fileTransfers.items.values)
        let payloads = fileTransfers.payloads
        DispatchQueue.global(qos: .utility).async {
            for item in legacy where item.inLibrary || !item.terminal || (item.outgoing && item.status == .failed) {
                try? payloads.migrate(item)
            }
        }
    }

    /// The key of this device's identity, made at the first start (§16.2). A share extension only has the one it was given.
    private static func identity(in config: Config) throws -> EphemeralKey? {
        let account = "identity-key"
        if let raw = try config.secretStore.loadChecked(account), let key = try? EphemeralKey(raw: raw) { return key }
        guard config.comparesHistory else { return nil }
        let key = EphemeralKey()
        try config.secretStore.save(key.privateKey.rawRepresentation, account: account)
        return key
    }

    // MARK: - Public API (thread-safe)

    public func start() { queue.async { self.startInternal() } }

    /// Sends `bye` to every peer and flushes state. Blocks until done.
    public func stop() {
        queue.sync {
            guard running else { store.saveNow(); return }
            running = false
            stopNetworking(reason: "shutdown")
            pathMonitor?.cancel()
            pathMonitor = nil
            timer?.cancel()
            timer = nil
            store.saveNow()
        }
        // Let the embedded node shut down cleanly (bounded by the bridge's own timeout).
        tailnetQueue.sync {}
    }

    public func snapshot() -> NodeSnapshot { queue.sync { snapshotInternal() } }

    public func shareSeed(paused: Bool, pausedUntil: Int64? = nil, images: Bool) throws -> ShareSeed {
        try queue.sync {
            var state = store.state
            state.members = memberList()
            return ShareSeed(state: try JSONEncoder().encode(state), groupId: state.groupId, groupKey: groupKey,
                             deviceName: deviceName, model: config.model, appVersion: config.appVersion, members: memberList().filter { !$0.removed && $0.id != deviceId }, paused: paused, images: images, remote: tailnetStatus.isRunning ? tailnetStatus : nil,
                             pausedUntil: pausedUntil, removesPhotoLocation: removesPhotoLocation, identity: identity?.privateKey.rawRepresentation)
        }
    }
    func borrowShareRoute(_ status: TailnetStatus) { queue.sync { tailnetStatus = status } }
    public func supportsTargeting(_ id: String) -> Bool { queue.sync { online[id]?.supportsPolicies == true } }
    public func outgoingIdle(to id: String) -> Bool { queue.sync { online[id].map { !$0.conn.isClosed && $0.conn.pendingSends == 0 } ?? false } }

    public func policy(for id: String) -> SyncPolicy { queue.sync { store.state.policies?[id] ?? SyncPolicy() } }
    public func setPolicy(_ policy: SyncPolicy, for id: String) {
        queue.sync {
            if store.state.policies == nil { store.state.policies = [:] }
            let old = store.state.policies?[id] ?? SyncPolicy()
            store.state.policies?[id] = policy
            store.saveNow()
            filePolicyChanged(peer: id, old: old, new: policy)
        }
    }

    /// Whether a device gets a clip: its recipients, what the device missed before it was paired, the policies and the
    /// device's rule. `order`: when it was copied, in this device's clock.
    func canSend(_ c: Clip, order: Int64, to s: PeerSession) -> Bool {
        guard let id = s.peerId, !c.isExpired(at: currentMs()) else { return false }
        // Over Bluetooth much of it would take minutes, so only what has just been copied and is small. The rest follows on the next network (§16.10).
        if s.route == .nearby, (c.isImage ? c.size ?? 0 : c.text?.utf8.count ?? 0) > Self.nearbyLimit || order < currentMs() - Self.nearbyAge { return false }
        if c.recipients != nil, !c.isAddressed(to: id) || !s.supportsPolicies { return false }
        if let token = store.members[id]?.historyToken, c.historyFor?.contains(token) != true { return false }
        return (store.state.policies?[id] ?? SyncPolicy()).permits(c, sending: true) && obeysRule(of: id, c, order: order)
    }

    /// The same for a stored clip and for what is known about it: its pin, folder, keywords, text, title or picture.
    func canSend(_ sc: StoredClip, to s: PeerSession) -> Bool {
        sc.groupId == store.state.groupId && sc.staysHere != true && canSend(sc.clip, order: sc.orderingTs, to: s)
    }

    /// Why this device does not store a clip because of its own settings (PROTOCOL.md §12.3); nil when it does.
    private func refusal(_ c: Clip) -> String? {
        if c.isImage && !syncImages { return "images" }
        return (store.state.policies?[c.src] ?? SyncPolicy()).permits(c, sending: false) ? nil : "policy"
    }
    private func canReceive(_ c: Clip) -> Bool {
        c.hasValidIdentity && !c.isExpired(at: currentMs()) && c.isAddressed(to: deviceId) && refusal(c) == nil
    }

    /// The node's clock (Unix ms); a fake one in tests.
    func currentMs() -> Int64 { config.clock() }

    /// The time of a change made here: now, or right after the last one when that came from a clock that is ahead. It stays within
    /// what the other devices take.
    func timeOfChange(after last: Int64?) -> Int64 { max(currentMs(), min(last ?? 0, Wire.maxTime - 1) + 1) }

    private func inHistoryScope(_ c: Clip, from s: PeerSession, live: Bool) -> Bool {
        guard let token = ownRecord.historyToken else { return true }
        return c.historyFor?.contains(token) ?? (!s.supportsFreshHistory && live && c.src == s.peerId && c.ts >= store.state.joinedAt && c.ts <= currentMs() + 60_000)
    }

    public func blobData(for id: String) -> Data? { store.blobData(id) }
    public func blobURL(for id: String) -> URL { store.previewURL(id) }

    /// `otp`: a verification code found in a message (PROTOCOL.md §6.7). `html`/`rtf`: the same text in the formats the
    /// copied item offered (§12.5). `detectSensitive`: the user's "Detect sensitive info" setting (§12.6). `app`: the name of the
    /// app it was copied from (§14.1).
    @discardableResult
    public func sendText(_ text: String, otp: Bool = false, recipients: [String]? = nil, requestReceipt: Bool = false,
                         html: String? = nil, rtf: Data? = nil, detectSensitive: Bool = false, app: String? = nil) -> StoredClip? {
        queue.sync {
            sendTextInternal(text, otp: otp, recipients: recipients, requestReceipt: requestReceipt, html: html, rtf: rtf,
                             detectSensitive: detectSensitive, app: app)
        }
    }

    /// Send a sample only when the selected device can receive it over its live session.
    public func sendPairingTest(_ text: String, to peerID: String) -> StoredClip? {
        queue.sync { sendTextInternal(text, otp: false, recipients: [peerID], requiredPeer: peerID) }
    }

    private func sendTextInternal(_ text: String, otp: Bool, recipients: [String]?, requiredPeer: String? = nil, requestReceipt: Bool = false,
                                  html: String? = nil, rtf: Data? = nil, detectSensitive: Bool = false, app: String? = nil) -> StoredClip? {
        guard !text.isEmpty else { return nil }
        guard text.utf8.count <= Wire.maxText else { emit(.tooLarge(kind: "text")); return nil }
        var c = Clip(id: newNearclipId(), ts: currentMs(), src: deviceId, kind: "text", text: text,
                     otp: otp ? true : nil, recipients: recipients, receipt: requestReceipt ? true : nil)
        if !otp {
            // A format over its limit is dropped; the plain text still syncs (§12.5).
            if let html, !html.isEmpty, html.utf8.count <= Wire.maxFormat { c.html = html }
            if let rtf, !rtf.isEmpty, rtf.count <= Wire.maxFormat { c.rtf = Base64URL.encode(rtf) }
            if detectSensitive { c.sensitive = SensitiveText.detect(text) }
        }
        c.app = app
        if let requiredPeer {
            c.historyFor = store.members[requiredPeer]?.historyToken.map { [$0] }
            guard !paused, let session = online[requiredPeer], !session.conn.isClosed, canSend(c, order: c.ts, to: session) else { return nil }
        }
        return produce(c, blob: nil)
    }

    /// Saves text the user wrote in the app as a snippet (PROTOCOL.md §12.4): pinned on every device, never written to
    /// another device's clipboard, never treated as sensitive. `folder`: where it goes (§14.3). `keywords`: what finds it (§15.2).
    @discardableResult
    public func saveSnippet(_ text: String, folder: String? = nil, keywords: [String] = []) -> StoredClip? {
        queue.sync { saveSnippetInternal(text, folder: folder, keywords: keywords) }
    }

    /// Editing a snippet saves the new text, which names the old snippet, and then deletes that one everywhere (§14.1). It
    /// stays in its folder unless `folder` names another one; empty for none. The same goes for its keywords.
    @discardableResult
    public func replaceSnippet(_ id: String, with text: String, folder: String? = nil, keywords: [String]? = nil) -> StoredClip? {
        queue.sync {
            guard let old = store.clip(id.lowercased()), old.clip.isSnippet,
                  let new = saveSnippetInternal(text, folder: folder ?? old.folder, keywords: keywords ?? old.keywords ?? [], replacing: old.id) else { return nil }
            applyDeletes([IdTs(id: old.id, ts: currentMs())], from: nil)
            return new
        }
    }

    private func saveSnippetInternal(_ text: String, folder: String?, keywords: [String], replacing old: String? = nil) -> StoredClip? {
        guard !text.isEmpty else { return nil }
        guard text.utf8.count <= Wire.maxText else { emit(.tooLarge(kind: "text")); return nil }
        var c = Clip(id: newNearclipId(), ts: currentMs(), src: deviceId, kind: "text", text: text)
        c.snippet = true
        c.replaces = old
        return produce(c, blob: nil, folder: GroupRules.folderName(folder ?? ""), keywords: HistorySearch.cleanKeywords(keywords))
    }

    @discardableResult
    public func sendImage(_ data: Data, mime: String, width: Int? = nil, height: Int? = nil, id: String? = nil, recipients: [String]? = nil, requestReceipt: Bool = false,
                          app: String? = nil) -> StoredClip? {
        // A large image takes a moment to go through: here, while the queue stays free.
        let image = withoutLocation(data)
        let sha = image.count <= Wire.maxImage ? Hex.encode(NCCrypto.sha256(image)) : ""
        return queue.sync {
            let announcedId = id?.lowercased()
            if let a = announcedId { announced[a] = nil }
            guard !image.isEmpty else { cancelAnnouncement(announcedId); return nil }
            guard image.count <= Wire.maxImage else {
                cancelAnnouncement(announcedId)
                emit(.tooLarge(kind: "image"))
                return nil
            }
            var cid = newNearclipId()
            if let a = announcedId, UUID(uuidString: a) != nil, !store.has(a), store.tombstones[a] == nil { cid = a }
            var c = Clip(id: cid, ts: currentMs(), src: deviceId, kind: "image",
                         mime: mime, size: image.count, sha: sha, w: width, h: height, recipients: recipients, receipt: requestReceipt ? true : nil)
            c.app = app
            let sc = produce(c, blob: image)
            // The hours of a device can end between the announcement and the image (§14.5).
            for s in online.values where announcedId != nil && s.isMember && !canSend(sc, to: s) { s.sendJSON(IncomingMsg(id: cid, cancel: true)) }
            return sc
        }
    }

    /// "Remove location from photos" (PROTOCOL.md §13.5): images from this device leave it without the place they were taken.
    public func setRemovesPhotoLocation(_ on: Bool) { queue.async { self.removesPhotoLocation = on } }

    /// Not on the node queue: it goes through the whole image.
    func withoutLocation(_ image: Data) -> Data {
        queue.sync { removesPhotoLocation } ? ImageLocation.removed(from: image) : image
    }

    /// Tells the other devices that an image was just copied here, before it is encoded (PROTOCOL.md §6.6), so they
    /// can show it arriving right away. Pass the returned id to `sendImage`, or to `cancelImage` if it is not sent.
    public func announceImage() -> String {
        let id = newNearclipId()
        queue.async {
            guard self.running, !self.paused else { return }
            self.announced[id] = Date()
            for s in self.online.values where s.isMember && s.route != .nearby {
                let p = self.store.state.policies?[s.peerId ?? ""] ?? SyncPolicy()
                if p.send && p.images && self.gets(.image, device: s.peerId ?? "", copiedAt: self.currentMs()) { s.sendJSON(IncomingMsg(id: id, kind: "image")) }
            }
        }
        return id
    }

    /// The announced image will not be sent after all (unreadable, too large, replaced by a newer copy).
    public func cancelImage(_ id: String) {
        queue.async {
            let id = id.lowercased()
            guard self.announced.removeValue(forKey: id) != nil else { return }
            self.cancelAnnouncement(id)
        }
    }

    private func cancelAnnouncement(_ id: String?) {
        guard let id else { return }
        for s in online.values where s.isMember { s.sendJSON(IncomingMsg(id: id, cancel: true)) }
    }

    /// Tells the engine that a clip was written to the system clipboard by the app (keeps "newest" ordering right).
    public func noteClipboardWritten() {
        queue.async {
            self.newestLocalTs = self.currentMs()
            self.store.state.clipboardOrder = self.newestLocalTs
            self.store.saveSoon()
        }
    }

    public func delete(ids: [String]) {
        queue.async { self.applyDeletes(ids.map { IdTs(id: $0.lowercased(), ts: self.currentMs()) }, from: nil) }
    }

    /// Deletes items on every device and clears the clipboards that still hold them (PROTOCOL.md §16.8).
    public func takeBack(ids: [String]) {
        queue.async { self.applyDeletes(ids.map { IdTs(id: $0.lowercased(), ts: self.currentMs(), back: true) }, from: nil) }
    }

    /// The clip of an item with its HTML and RTF, which the history leaves in their files. Any thread.
    public func complete(_ sc: StoredClip) -> Clip { store.complete(sc) }

    /// Clears history on every device; pinned clips stay (PROTOCOL.md §12.2).
    public func clearHistory() { queue.async { self.clearHistoryInternal() } }

    /// Pins sync to every device (PROTOCOL.md §12.4). Verification codes and sensitive text cannot be pinned.
    public func setPinned(_ pinned: Bool, id: String) {
        queue.async { self.pinLocally(id.lowercased(), pinned) }
    }

    /// "Sync images": when off, incoming images are not stored, and a manual one is refused (PROTOCOL.md §12.3).
    public func setSyncImages(_ on: Bool) { queue.async { self.syncImages = on } }

    /// "Receive copied files automatically" (PROTOCOL.md §12.7): computers default on, phones and tablets off.
    public func setAutoReceiveCopiedFiles(_ on: Bool) {
        queue.async {
            self.autoReceiveCopiedFiles = on
            self.reconsiderFiles()
        }
    }

    /// How long unpinned items are kept, texts with links and images apart (PROTOCOL.md §14.1). 0: for ever.
    public func setRetention(textDays: Int, imageDays: Int) {
        queue.async {
            self.store.textDays = textDays
            self.store.imageDays = imageDays
            self.dropped = self.dropped.filter { $0.value != .age }
            self.prune()
        }
    }

    public func rename(_ name: String) {
        let trimmed = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(64))
        guard !trimmed.isEmpty else { return }
        queue.async {
            self.deviceName = trimmed
            self.store.state.deviceName = trimmed
            var me = self.ownRecord
            me.name = trimmed
            me.updatedAt = self.timeOfChange(after: me.updatedAt)
            self.store.members[self.deviceId] = me
            self.store.saveSoon()
            for s in self.online.values { s.sendJSON(MembersMsg(members: [me])) }
            self.refreshAdvertisement()
            self.emit(.membersChanged(self.memberList()))
        }
    }

    public func removeMember(_ id: String) {
        queue.async {
            let id = id.lowercased()
            guard id != self.deviceId, var r = self.store.members[id] else { return }
            r.removed = true
            r.updatedAt = self.timeOfChange(after: r.updatedAt)
            self.store.members[id] = r
            self.forgetKeys(of: id)
            self.prunePrevious()
            if let s = self.online[id] { s.bye("removed") }
            for (pid, s) in self.online where pid != id && !s.supportsRekey { s.sendJSON(MembersMsg(members: [r])) }
            self.changeKey(gone: [id])
            self.emit(.membersChanged(self.memberList()))
            self.pruneRules()
        }
    }

    /// This device leaves its group and starts a new, empty one (history is kept).
    public func leaveGroup() { queue.async { self.leave(reason: "leaving", announce: true) } }

    public func setPaused(_ value: Bool) {
        queue.async { self.applyPause(value) }
    }

    /// Let iOS release its background execution time after the embedded node has closed.
    public func pauseForBackground() async {
        await withCheckedContinuation { continuation in
            queue.async {
                self.applyPause(true)
                self.tailnetQueue.async { continuation.resume() }
            }
        }
    }

    public var hasPendingTransferWork: Bool {
        queue.sync {
            !transfers.isEmpty || !announced.isEmpty || joining || codeSession != nil ||
                fileTransfers.items.values.contains { item in
                    guard item.status == .active, online[item.peer] != nil, remotePausedFiles[item.id] == nil else { return false }
                    let policy = store.state.policies?[item.peer] ?? SyncPolicy()
                    return item.outgoing ? policy.send : policy.receive && !isHeld(item)
                } ||
                sessions.contains { !$0.conn.isClosed && ($0.conn.pendingSends > 0 || !$0.backlog.isEmpty) }
        }
    }

    private func applyPause(_ value: Bool) {
        guard paused != value else { return }
        paused = value
        guard running else { return }
        if value { stopNetworking(reason: "shutdown") } else { startNetworking() }
    }

    /// Advertise `pm=1` while the Add-device UI is visible.
    public func setPairingMode(_ on: Bool) {
        queue.async {
            guard self.pairingMode != on else { return }
            self.pairingMode = on
            self.refreshAdvertisement()
        }
    }

    @discardableResult
    public func createTicket() -> PairingTicket { queue.sync { createTicketInternal() } }

    public func cancelTicket() { queue.async { self.ticket = nil } }

    /// Joiner: QR / link pairing.
    public func join(invite: PairingInvite, includeHistory: Bool = true) { queue.async { self.joinInternal(invite, includeHistory: includeHistory) } }

    /// Joiner: numeric-comparison pairing with a device found nearby.
    public func pairWithCode(nearbyId: String, includeHistory: Bool = true) {
        queue.async {
            guard let d = self.discovered[nearbyId.lowercased()] else { self.emit(.pairFailed(reason: "unreachable")); return }
            self.startCodeJoin([DialCandidate(endpoint: d.endpoint, address: nil, proxyRequest: nil, delay: 0, route: .lan)], includeHistory: includeHistory)
        }
    }

    /// Joiner: numeric-comparison pairing with an explicit address.
    public func pairWithCode(host: String, port: UInt16, includeHistory: Bool = true) {
        queue.async {
            let targets = self.candidates(for: [Endpoint(h: host, p: Int(port))], fallback: true)
            guard !targets.isEmpty else { self.emit(.pairFailed(reason: "unreachable")); return }
            self.startCodeJoin(targets, includeHistory: includeHistory)
        }
    }

    public func cancelJoin() {
        queue.async {
            self.joinSession?.onPairResult = nil
            self.joinSession?.close()
            self.joinSession = nil
            self.joining = false
        }
    }

    /// Inviter: answer the pending code-pairing prompt.
    public func answerPairPrompt(accept: Bool) {
        queue.async { [self] in
            guard let s = self.codeSession, s.phase == .awaitDecision, let pid = s.peerId else { return }
            if accept && s.receivedOffer {
                guard !self.joining else { s.sendJSON(ErrorMsg(code: "busy"), thenClose: true); return }
                guard self.canAccept(s, from: pid) else { s.sendJSON(ErrorMsg(code: "group_changed"), thenClose: true); return }
                s.onPairResult = { [weak self, weak s] result in
                    guard let self, let s, case .success(let accept) = result, !self.joining, self.canAccept(s, from: pid) else { return }
                    if s.merging { self.acceptMerge(s, accept) } else { self.completeJoin(accept, via: s) }
                }
                s.acceptOffer()
            } else if accept {
                self.inviterAccept(s)
            } else {
                s.sendJSON(SimpleMsg(t: "pair_decline"), thenClose: true)
                self.codeSession = nil
            }
        }
    }

    /// Dial a member session at an explicit address.
    public func connect(host: String, port: UInt16) {
        queue.async {
            self.dialMember(peerId: nil, candidates: self.candidates(for: [Endpoint(h: host, p: Int(port))], fallback: true))
        }
    }

    /// Call after wake from sleep / network changes: drop sessions that went silent, forget back-off and redial now.
    public func nudge() {
        queue.async { self.networkChanged() }
    }

    // MARK: - Remote connection (public)

    /// Whether this build can run the embedded Tailscale node.
    public var isTailnetAvailable: Bool { config.tailnet != nil }

    /// Remote connection on/off (the app persists the choice). The node runs only while networking runs.
    public func setRemoteEnabled(_ on: Bool) {
        queue.async {
            guard self.remoteEnabled != on else { return }
            self.remoteEnabled = on
            if on { self.startTailnetIfNeeded() } else { self.stopTailnet() }
        }
    }

    /// Makes sure a Tailscale sign-in URL exists. The completion runs on `eventQueue` with the fresh status.
    public func tailnetLogin(_ completion: @escaping @Sendable (TailnetStatus) -> Void) {
        queue.async {
            let gen = self.tailnetGeneration
            guard self.tailnetListener != nil else {
                let st = self.tailnetStatus
                self.eventQueue.async { completion(st) }
                return
            }
            self.tailnetQueue.async {
                let st = TailnetBridge.login()
                self.queue.async {
                    if gen == self.tailnetGeneration { self.applyTailnet(st) }
                    self.eventQueue.async { completion(st) }
                }
            }
        }
    }

    /// Signs this device out of Tailscale (remote connection then needs a new sign-in).
    public func tailnetLogout() {
        queue.async {
            let gen = self.tailnetGeneration
            guard self.tailnetListener != nil else { return }
            self.tailnetQueue.async {
                let st = TailnetBridge.logout()
                self.queue.async { if gen == self.tailnetGeneration { self.applyTailnet(st) } }
            }
        }
    }

    // MARK: - Internal state

    var ownRecord: MemberRecord {
        store.members[deviceId] ?? newRecord(at: currentMs())
    }

    /// This device as a member of a group it has just made.
    private func newRecord(at now: Int64) -> MemberRecord {
        var record = MemberRecord(id: deviceId, name: deviceName, platform: platform, model: config.model, app: config.appVersion, addedAt: now, updatedAt: now)
        record.key = identityKey
        return record
    }

    /// The public key of the identity as the others know it (§16.2).
    private var identityKey: String? { identity.map { Base64URL.encode($0.publicX963) } }

    func joinerRecord(historyToken: String?) -> MemberRecord {
        var record = ownRecord
        record.historyToken = historyToken
        record.removed = false
        return record
    }

    private func ensureOwnRecord() {
        var rec = store.members[deviceId] ?? newRecord(at: currentMs())
        if rec.name != deviceName || rec.platform != platform || rec.app != config.appVersion || rec.model != config.model || rec.removed || rec.key != identityKey || !Wire.isTime(rec.updatedAt) {
            rec.name = deviceName
            rec.platform = platform
            rec.app = config.appVersion
            rec.model = config.model
            rec.key = identityKey
            rec.removed = false
            rec.updatedAt = timeOfChange(after: rec.updatedAt)
        }
        store.members[deviceId] = rec
    }

    func memberList() -> [MemberRecord] { store.members.values.sorted { $0.addedAt < $1.addedAt } }

    private func snapshotInternal() -> NodeSnapshot {
        NodeSnapshot(deviceId: deviceId, deviceName: deviceName, platform: platform, groupId: store.state.groupId,
                     members: memberList(), online: Set(online.keys), lastSeen: store.state.lastSeen,
                     history: store.history, nearby: nearbyList(), port: port, paused: paused,
                     addresses: LocalAddresses.ipv4(), routes: online.mapValues { $0.route },
                     remoteEnabled: remoteEnabled, tailnet: tailnetStatus, repair: repairStates(),
                     batteries: online.compactMapValues(\.battery), waiting: followers, rules: currentRules, autoFolders: currentAutoFolders,
                     lacksHistory: ownRecord.historyToken != nil)
    }

    func emit(_ e: NodeEvent) {
        let handler = onEvent
        eventQueue.async { handler?(e) }
    }

    private func log(_ s: String) { emit(.log(s)) }

    // MARK: - Networking

    private func startInternal() {
        guard !running else { return }
        running = true
        prune()
        if !paused { startNetworking() }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now() + 1, repeating: 5)
        t.setEventHandler { [weak self] in self?.tick() }
        t.resume()
        timer = t
        startPathMonitor()
    }

    private func startNetworking() {
        if listener == nil { startListener(port: config.port) }
        if config.bonjour && browser == nil { startBrowser() }
    }

    private func stopNetworking(reason: String) {
        listener?.cancel()
        listener = nil
        browser?.cancel()
        browser = nil
        stopPeerToPeer()
        for s in sessions {
            if s.isMember { s.bye(reason) } else { s.close() }
        }
        stopTailnet()
        discovered = [:]
        emit(.nearbyChanged([]))
    }

    private func startListener(port preferred: UInt16) {
        let params = FramedConnection.parameters()
        params.allowLocalEndpointReuse = true
        let nwPort: NWEndpoint.Port = preferred == 0 ? .any : (NWEndpoint.Port(rawValue: preferred) ?? .any)
        guard let l = try? NWListener(using: params, on: nwPort) else {
            if preferred != 0 { startListener(port: 0) }
            return
        }
        listener = l
        l.newConnectionHandler = { [weak self] nw in self?.accept(nw) }
        l.stateUpdateHandler = { [weak self, weak l] state in
            guard let self, let l, self.listener === l else { return }
            switch state {
            case .ready:
                self.port = l.port?.rawValue ?? 0
                self.emit(.ready(port: self.port, groupId: self.store.state.groupId, groupTag: self.groupTag))
                self.startTailnetIfNeeded()
            case .failed(let error):
                l.cancel()
                self.listener = nil
                if preferred != 0, case .posix(let code) = error, code == .EADDRINUSE {
                    self.startListener(port: 0)
                } else {
                    self.log("listener failed: \(error)")
                    self.queue.asyncAfter(deadline: .now() + 2) {
                        if self.running && !self.paused && self.listener == nil { self.startListener(port: preferred) }
                    }
                }
            default:
                break
            }
        }
        if config.bonjour { l.service = makeService() }
        l.start(queue: queue)
    }

    static func truncateUTF8(_ s: String, _ limit: Int) -> String {
        guard s.utf8.count > limit else { return s }
        var out = ""
        var used = 0
        for ch in s {
            let n = String(ch).utf8.count
            if used + n > limit { break }
            out.append(ch)
            used += n
        }
        return out
    }

    private func makeService() -> NWListener.Service {
        var txt = NWTXTRecord()
        txt["v"] = "1"
        txt["id"] = deviceId
        txt["nm"] = Self.truncateUTF8(deviceName, 60)
        txt["pf"] = platform
        txt["gt"] = groupTag
        if pairingMode { txt["pm"] = "1" }
        let name = Self.truncateUTF8(deviceName.isEmpty ? "Nearclip" : deviceName, 63)
        return NWListener.Service(name: name, type: Wire.serviceType, domain: nil, txtRecord: txt)
    }

    private func refreshAdvertisement() {
        guard config.bonjour, let l = listener else { return }
        l.service = makeService()
    }

    private func startBrowser() {
        let b = NWBrowser(for: .bonjourWithTXTRecord(type: Wire.serviceType, domain: nil), using: .tcp)
        browser = b
        b.browseResultsChangedHandler = { [weak self, weak b] results, _ in
            guard let self, let b, self.browser === b else { return }
            self.updateDiscovered(results)
        }
        b.stateUpdateHandler = { [weak self, weak b] state in
            guard let self, let b, self.browser === b else { return }
            if case .failed(let error) = state {
                self.log("browser failed: \(error)")
                b.cancel()
                self.browser = nil
                self.queue.asyncAfter(deadline: .now() + 3) {
                    if self.running && !self.paused && self.browser == nil && self.config.bonjour { self.startBrowser() }
                }
            }
        }
        b.start(queue: queue)
    }

    private func updateDiscovered(_ results: Set<NWBrowser.Result>) {
        var map: [String: Discovered] = [:]
        for r in results {
            guard case .bonjour(let txt) = r.metadata, txt["v"] == "1",
                  let id = txt["id"]?.lowercased(), !id.isEmpty, id != deviceId else { continue }
            var name = txt["nm"] ?? ""
            if name.isEmpty, case .service(let n, _, _, _) = r.endpoint { name = n }
            map[id] = Discovered(id: id, name: name, platform: txt["pf"] ?? "", gt: txt["gt"] ?? "", pm: txt["pm"] == "1", endpoint: r.endpoint)
        }
        setDiscovered(map)
    }

    /// The devices seen on the network now. Unit tests run without Bonjour and call this themselves.
    func setDiscovered(_ map: [String: Discovered]) {
        let previous = discovered
        discovered = map
        for d in map.values where isReachable(d) {
            if previous[d.id] == nil { backoff[d.id] = nil }
            considerDial(d)
        }
        emit(.nearbyChanged(nearbyList()))
        updateRepair()
    }

    private func nearbyList() -> [NearbyDevice] {
        discovered.values.filter { $0.gt != groupTag }
            .map { NearbyDevice(id: $0.id, name: $0.name, platform: $0.platform, pairingMode: $0.pm) }
            .sorted { ($0.pairingMode ? 0 : 1, $0.name) < ($1.pairingMode ? 0 : 1, $1.name) }
    }

    // MARK: - Devices that need pairing again (PROTOCOL.md §12.8)

    /// Members that are not connected and either missed a key rotation (`rekey`, after the grace period) or are
    /// advertised on the network with another group tag (`mismatch`). Not the ones that come back by themselves (§5.3, §16.2).
    func repairStates() -> [String: String] {
        let now = currentMs()
        var out: [String: String] = [:]
        for (id, rec) in store.members where id != deviceId && !rec.removed && online[id] == nil {
            if let d = discovered[id], !d.gt.isEmpty, d.gt != groupTag {
                if !isReachable(d) { out[id] = "mismatch" }
            } else if missedRotation(rec), handoverKeys(for: id).isEmpty || isDoubted(id), now - (store.state.rekeyedAt ?? now) >= config.repairGrace {
                out[id] = "rekey"
            }
        }
        return out
    }

    /// This device installed a rotated key and `rec` has not been connected since: it still has the old one.
    private func missedRotation(_ rec: MemberRecord) -> Bool {
        guard let rekeyed = store.state.rekeyedAt, !rec.removed, online[rec.id] == nil else { return false }
        return rec.addedAt < rekeyed && (store.state.sessionAt?[rec.id] ?? 0) < rekeyed
    }

    func updateRepair() {
        let states = repairStates()
        guard states != lastRepair else { return }
        lastRepair = states
        emit(.repairChanged(states))
    }

    /// Members that need pairing again: id → `rekey` or `mismatch`.
    public func repairStatus() -> [String: String] { queue.sync { repairStates() } }

    private func considerDial(_ d: Discovered) {
        guard running, !paused, !isConnected(d.id), dialing[d.id] == nil, store.members[d.id]?.removed != true else { return }
        // A member still in a previous group does not recognize this device in discovery, so it will not dial first.
        if deviceId < d.id || d.gt != groupTag {
            dialMember(peerId: d.id, candidates: dialCandidates(for: d.id))
        } else {
            queue.asyncAfter(deadline: .now() + 3) { [weak self] in
                guard let self, let d2 = self.discovered[d.id], self.isReachable(d2), self.running, !self.paused,
                      !self.isConnected(d.id), self.dialing[d.id] == nil else { return }
                self.dialMember(peerId: d2.id, candidates: self.dialCandidates(for: d2.id))
            }
        }
    }

    /// All ways to reach a member: the discovered service, remembered endpoints and its tailnet node.
    private func dialCandidates(for id: String) -> [DialCandidate] {
        var out: [DialCandidate] = []
        if config.lanDial, let d = discovered[id], isReachable(d) {
            out.append(DialCandidate(endpoint: d.endpoint, address: nil, proxyRequest: nil, delay: 0, route: .lan))
        }
        var eps = store.state.endpoints[id] ?? []
        if tailnetStatus.isRunning {
            let id8 = String(id.replacingOccurrences(of: "-", with: "").prefix(8))
            for p in tailnetStatus.peers where p.idPrefix == id8 { eps.append(Endpoint(h: p.ip, p: Self.tailnetPort)) }
        }
        return out + candidates(for: eps) + nearbyCandidates(for: id)
    }

    /// Direct candidates for LAN endpoints; tailnet endpoints go through the bridge proxy (and through the
    /// OS when the Tailscale app itself is connected) and start a little later (PROTOCOL.md §10.3).
    private func candidates(for eps: [Endpoint], fallback: Bool = false) -> [DialCandidate] {
        var out: [DialCandidate] = []
        var seen = Set<Endpoint>()
        let st = tailnetStatus
        var osTailnet: Bool?
        for e in eps where !e.h.isEmpty && seen.insert(e).inserted {
            guard TailnetAddress.contains(e.h) else {
                if config.lanDial, let c = DialCandidate.direct(e) { out.append(c) }
                continue
            }
            if e.h == st.ip { continue }
            if st.isRunning, let pp = st.proxyPort, let token = st.token, let proxy = NWEndpoint.Port(rawValue: UInt16(clamping: pp)) {
                out.append(DialCandidate(endpoint: .hostPort(host: "127.0.0.1", port: proxy), address: e,
                                         proxyRequest: "NCTN1 \(token) \(e.h):\(e.p)\n", delay: Self.tailnetDelay, route: .remote))
            }
            if osTailnet == nil { osTailnet = LocalAddresses.ipv4().contains(where: TailnetAddress.contains) }
            if osTailnet == true, let c = DialCandidate.direct(e, delay: Self.tailnetDelay, route: .remote) { out.append(c) }
        }
        if out.isEmpty, fallback, let e = eps.first, let c = DialCandidate.direct(e) { out.append(c) }
        return out
    }

    /// `handover`: dial with a previous group's key; by default when the member is seen advertising that group.
    private func dialMember(peerId: String?, candidates: [DialCandidate], handover: GroupKeys? = nil) {
        guard running, !paused else { return }
        // Bluetooth has no part in the race on the networks: somebody else can answer at an address that the member had, and would win it.
        let near = candidates.filter { $0.route == .nearby }, others = candidates.filter { $0.route != .nearby }
        if let pid = peerId, !near.isEmpty {
            queue.asyncAfter(deadline: .now() + Self.nearbyDelay) { [weak self] in self?.dialNearby(pid, near, handover) }
        }
        guard !others.isEmpty else { return }
        if let pid = peerId {
            guard !isConnected(pid), dialing[pid] == nil else { return }
            dialing[pid] = Date()
        }
        dial(peerId, others, handover)
    }

    /// Dials over Bluetooth, unless that is being done already or there is a connection by now.
    private func dialNearby(_ id: String, _ candidates: [DialCandidate], _ handover: GroupKeys?) {
        // Another one can have answered in its place. Then it is still missing.
        guard running, !paused, store.members[id]?.removed == false,
              !sessions.contains(where: { !$0.conn.isClosed && ($0.peerId == id || $0.route == .nearby && $0.peerId == nil && $0.expectedPeerId == id) }) else { return }
        dial(id, candidates, handover)
    }

    private func dial(_ peerId: String?, _ candidates: [DialCandidate], _ handover: GroupKeys?) {
        var keys = handover
        if keys == nil, let pid = peerId, let gt = discovered[pid]?.gt, gt != groupTag { keys = handoverKeys(for: pid).first { $0.tag == gt } }
        let conn = FramedConnection(candidates: candidates, queue: queue)
        let s = PeerSession(role: .client, mode: .member, connection: conn, node: self, handover: keys)
        s.expectedPeerId = peerId
        sessions.insert(s)
        s.start()
    }

    func accept(_ nw: NWConnection, relayed: PeerRoute? = nil, isPeerToPeer: Bool = false) {
        guard running, !paused else { nw.cancel(); return }
        let conn = FramedConnection(nw: nw, queue: queue, isPeerToPeer: isPeerToPeer)
        conn.relayed = relayed
        let s = PeerSession(role: .server, mode: nil, connection: conn, node: self)
        sessions.insert(s)
        s.start()
    }

    private func ownEndpoints() -> [Endpoint] {
        guard port > 0 else { return [] }
        var eps = config.lanDial ? LocalAddresses.ipv4().map { Endpoint(h: $0, p: Int(port)) } : []
        if tailnetStatus.isRunning, let ip = tailnetStatus.ip { eps.append(Endpoint(h: ip, p: Self.tailnetPort)) }
        return eps
    }

    /// Keeps up to 6 LAN and 2 tailnet endpoints per member, newest first (PROTOCOL.md §4.5).
    private func rememberEndpoints(_ peerId: String, _ eps: [Endpoint]) {
        var seen = Set<Endpoint>()
        let merged = (eps + (store.state.endpoints[peerId] ?? [])).filter { !$0.h.isEmpty && seen.insert($0).inserted }
        let lan = merged.filter { !TailnetAddress.contains($0.h) }.prefix(6)
        let tail = merged.filter { TailnetAddress.contains($0.h) }.prefix(2)
        store.state.endpoints[peerId] = Array(lan) + Array(tail)
        store.saveSoon()
    }

    func tick() {
        guard running else { return }
        let now = Date()
        if let t = ticket, t.expires <= now {
            ticket = nil
            emit(.ticketExpired)
        }
        expireTransfers(now: now)
        retryWaitingFiles(now: now)
        prune()
        prunePrevious()
        updateRepair()
        for s in online.values { sendBattery(to: s) }
        guard !paused else { return }
        endPeerToPeer(now: now)
        for (id, rec) in store.members where id != deviceId && !rec.removed && !isConnected(id) && dialing[id] == nil {
            let b = backoff[id] ?? (next: .distantPast, delay: 10)
            guard now >= b.next else { continue }
            // Every known way to reach the member at once; the first connection wins (PROTOCOL.md §4.5).
            let targets = dialCandidates(for: id)
            guard !targets.isEmpty else { continue }
            backoff[id] = (next: now.addingTimeInterval(b.delay), delay: min(b.delay * 2, 300))
            dialMember(peerId: id, candidates: targets)
        }
    }

    // MARK: - Network changes

    private func startPathMonitor() {
        let m = NWPathMonitor()
        m.pathUpdateHandler = { [weak self] path in
            guard let self else { return }
            let sig = "\(path.status)|" + path.availableInterfaces.map { "\($0.name)" }.joined(separator: ",")
                + "|" + LocalAddresses.ipv4().joined(separator: ",")
            guard sig != self.pathSignature else { return }
            let first = self.pathSignature == nil
            self.pathSignature = sig
            guard !first else { return }
            self.pathWork?.cancel()
            let w = DispatchWorkItem { [weak self] in
                self?.log("network changed")
                self?.networkChanged()
            }
            self.pathWork = w
            self.queue.asyncAfter(deadline: .now() + 1, execute: w)
        }
        m.start(queue: queue)
        pathMonitor = m
    }

    /// Wake from sleep, app back in the foreground, interface change: drop sessions that went silent,
    /// forget back-off and redial now (PROTOCOL.md §4.5, §10.4).
    private func networkChanged() {
        guard running, !paused else { return }
        let now = Date()
        // A long text over Bluetooth takes longer than that, and has nothing to do with the network.
        for s in online.values where s.route != .nearby && now.timeIntervalSince(s.lastReceived) > 20 { s.close() }
        backoff = [:]
        if listener == nil { startListener(port: config.port) }
        if config.bonjour && browser == nil { startBrowser() }
        if tailnetListener != nil { tailnetQueue.async { TailnetBridge.networkChanged() } }
        for s in online.values { s.sendJSON(SimpleMsg(t: "ping")) }
        tick()
    }

    // MARK: - Embedded Tailscale node

    private func startTailnetIfNeeded() {
        guard remoteEnabled, running, !paused, let opts = config.tailnet, port > 0 else { return }
        guard let _ = tailnetListener else { startTailnetListener(); return }
        guard tailnetForwardPort > 0 else { return }  // continues when the loopback listener is ready
        var cfg: [String: Any] = ["dir": opts.directory.path, "deviceId": deviceId, "deviceName": deviceName,
                                  "ports": [Int(port)], "forward": "127.0.0.1:\(tailnetForwardPort)"]
        if let c = opts.controlURL { cfg["controlURL"] = c }
        if let l = opts.logPath { cfg["logPath"] = l }
        if opts.testMode { cfg["testMode"] = true }
        Self.excludeFromBackup(opts.directory)
        tailnetGeneration += 1
        let gen = tailnetGeneration
        if !tailnetStatus.isRunning { applyTailnet(TailnetStatus(state: "starting")) }
        tailnetQueue.async { [weak self] in
            let st = TailnetBridge.start(cfg)
            guard let self else { return }
            self.queue.async {
                guard gen == self.tailnetGeneration else { return }
                self.applyTailnet(st)
                self.scheduleTailnetPoll(gen)
            }
        }
    }

    /// Inbound tailnet connections arrive here from the bridge (loopback only).
    private func startTailnetListener() {
        let params = FramedConnection.parameters()
        params.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: .any)
        guard let l = try? NWListener(using: params) else {
            applyTailnet(TailnetStatus(state: "error", error: "loopback listener"))
            return
        }
        tailnetListener = l
        l.newConnectionHandler = { [weak self] nw in self?.accept(nw, relayed: .remote) }
        l.stateUpdateHandler = { [weak self, weak l] state in
            guard let self, let l, self.tailnetListener === l else { return }
            switch state {
            case .ready:
                self.tailnetForwardPort = l.port?.rawValue ?? 0
                self.startTailnetIfNeeded()
            case .failed(let error):
                self.log("tailnet listener failed: \(error)")
                l.cancel()
                self.tailnetListener = nil
                self.tailnetForwardPort = 0
                self.applyTailnet(TailnetStatus(state: "error", error: error.localizedDescription))
            default:
                break
            }
        }
        l.start(queue: queue)
    }

    private func stopTailnet() {
        let active = tailnetListener != nil || tailnetStatus.state != "off"
        tailnetListener?.cancel()
        tailnetListener = nil
        tailnetForwardPort = 0
        tailnetGeneration += 1
        guard active else { return }
        tailnetQueue.async { _ = TailnetBridge.stop() }
        applyTailnet(.off)
    }

    private func scheduleTailnetPoll(_ gen: Int) {
        let delay: TimeInterval = tailnetStatus.isRunning ? 5 : 1.5
        queue.asyncAfter(deadline: .now() + delay) { [weak self] in
            guard let self, gen == self.tailnetGeneration, self.tailnetListener != nil else { return }
            self.tailnetQueue.async {
                let st = TailnetBridge.status()
                self.queue.async {
                    guard gen == self.tailnetGeneration else { return }
                    self.applyTailnet(st)
                    self.scheduleTailnetPoll(gen)
                }
            }
        }
    }

    private func applyTailnet(_ st: TailnetStatus) {
        let old = tailnetStatus
        tailnetStatus = st
        if !old.sameEssentials(st) { emit(.tailnetChanged(st)) }
        // New ways to reach members (node came up, other nodes appeared): dial at once.
        let reach = st.isRunning ? (st.ip ?? "") + "|" + st.peers.map { "\($0.idPrefix ?? "")@\($0.ip)" }.joined(separator: ",") : ""
        if reach != tailnetReach {
            tailnetReach = reach
            if st.isRunning {
                backoff = [:]
                tick()
            }
        }
    }

    private static func excludeFromBackup(_ url: URL) {
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
        var u = url
        var v = URLResourceValues()
        v.isExcludedFromBackup = true
        try? u.setResourceValues(v)
    }

    // MARK: - Session callbacks

    func sessionEstablished(_ s: PeerSession) {
        guard !s.retired else { s.close(); return }
        guard s.peerId != nil else { s.close(); return }
        if s.handover != nil {
            // Only this device's own record: the peer must not mix the new group's members into its old list.
            s.sendJSON(welcome(to: s, members: []))
            return
        }
        // Removal is decided after both welcomes were merged (PROTOCOL §4.3): a re-added device carries a
        // newer record of itself than a member that was offline when it was re-added.
        s.told = told(memberList())
        s.sendJSON(welcome(to: s, members: s.told))
    }

    private func welcome(to s: PeerSession, members: [MemberRecord]) -> WelcomeMsg {
        var m = WelcomeMsg(device: ownRecord, members: members, addrs: ownEndpoints())
        m.proof = identity.flatMap(s.proof)
        if let used = s.handover, used.tag != groupTag {
            m.gt = groupTag
            if store.state.previous?.first(where: { $0.account == used.account })?.id != store.state.groupId { m.moved = true }
        }
        // With the search in images off the others do not send their results here (§13.1).
        if !readsImageText { m.features?.removeAll { $0 == "imgtext1" } }
        if !config.comparesHistory { m.features?.removeAll { $0 == "days1" } }
        return m
    }

    func sessionWelcome(_ s: PeerSession, _ msg: WelcomeMsg) {
        guard !s.retired else { s.close(); return }
        guard let pid = s.peerId else { return }
        s.peerProof = msg.proof
        if s.route != .nearby {
            if let expected = s.expectedPeerId, expected != pid { dialing[expected] = nil }
            dialing[pid] = nil
        }
        if s.route == .nearby, s.role == .client, let port = s.conn.localPort { nearby.met?(port, pid) }
        var eps = (msg.addrs ?? []).filter { !$0.h.isEmpty && $0.p > 0 && $0.p < 65536 }
        if let a = s.dialedEndpoint {
            eps.insert(a, at: 0)
        } else if s.role == .server, s.conn.relayed == nil, !s.conn.isPeerToPeer, let host = s.conn.remoteHost, let p = msg.addrs?.first?.p {
            // Never remember the loopback address of connections that a bridge relays (§10.1), nor one that is gone with the peer-to-peer Wi-Fi.
            eps.insert(Endpoint(h: host, p: p), at: 0)
        }
        if let keys = s.handover {
            handOver(to: s, peerId: pid, keys: keys, welcome: msg, endpoints: eps)
            return
        }
        rememberEndpoints(pid, eps)
        s.supportsFiles = msg.features?.contains("file1") == true
        s.supportsFileWindow = msg.features?.contains("filewindow1") == true
        s.supportsPolicies = msg.features?.contains("policy1") == true
        s.supportsFreshHistory = msg.features?.contains("freshhistory1") == true
        s.supportsClipReceipts = msg.features?.contains("clipreceipt1") == true
        s.supportsMerge = msg.features?.contains("merge1") == true
        s.supportsRekey = msg.features?.contains("rekey1") == true
        s.supportsClear = msg.features?.contains("clear1") == true
        s.supportsReceipt2 = msg.features?.contains("receipt2") == true
        s.supportsPins = msg.features?.contains("pin1") == true
        s.supportsFileClips = msg.features?.contains("fileclip1") == true
        s.supportsOpen = msg.features?.contains("open1") == true
        s.supportsStatus = msg.features?.contains("status1") == true
        s.supportsImageText = msg.features?.contains("imgtext1") == true
        s.supportsFolders = msg.features?.contains("folder1") == true
        s.supportsTitles = msg.features?.contains("title1") == true
        s.supportsRules = msg.features?.contains("rules1") == true
        s.supportsKeywords = msg.features?.contains("keyword1") == true
        s.supportsLinkPictures = msg.features?.contains("linkpic1") == true && s.route != .nearby
        s.supportsDays = config.comparesHistory && msg.features?.contains("days1") == true && s.route != .nearby
        s.supportsAutoFolders = msg.features?.contains("autofolder1") == true
        var device = msg.device
        device.id = pid
        let theirs = (msg.members ?? []) + [device]
        mergeMembers(theirs, from: s)
        guard !s.conn.isClosed, s.phase == .established else { return }
        if store.members[pid]?.removed == true { s.bye("removed"); return }
        // It has another key by now and gives it to this device, which then connects again (§16.2).
        if let theirs = msg.gt, theirs != groupTag { awaitKey(s); return }
        keepShown(device.key, of: pid, in: s)
        guard registerOnline(s) else { return }
        backoff[pid] = nil
        // What has changed since the welcome of this side only went to those that were connected already (§4.4).
        let news = told(memberList()).filter { !s.told.contains($0) && !theirs.contains($0) }
        s.told = []
        if !news.isEmpty { s.sendJSON(MembersMsg(members: news)) }
        sendRules(store.state.rules ?? [], to: s)
        sendAutoFolders(store.state.autoFolders ?? [], to: s)
        sendInventory(s)
        offerFiles(to: s)
        sendBattery(to: s)
        finishCheckIfConnected()
    }

    private func registerOnline(_ s: PeerSession) -> Bool {
        guard let pid = s.peerId else { return false }
        followed(pid)
        if let existing = online[pid], existing !== s {
            // A network counts more than Bluetooth, whoever opened the connection (§16.10).
            if (existing.route == .nearby) != (s.route == .nearby) {
                guard existing.route == .nearby else {
                    s.bye("duplicate")
                    // Who calls over Bluetooth has lost the other connection. As long as this side has not noticed that, it would turn all the calls away.
                    if s.role == .server { prove(existing) }
                    return false
                }
                online[pid] = s
                s.battery = existing.battery
                existing.bye("duplicate")
                if let rec = store.members[pid] { emit(.peerUp(rec, s.route)) }
                return true
            }
            let newClient = s.role == .client ? deviceId : pid
            let oldClient = existing.role == .client ? deviceId : pid
            // The same one has called twice over Bluetooth. The one that was called tells connections apart by who calls, and has ended the first one by now (§16.10).
            let isAgain = s.route == .nearby && newClient == oldClient
            if isAgain || newClient < oldClient {
                online[pid] = s
                s.battery = existing.battery
                if isAgain { existing.close() } else { existing.bye("duplicate") }
                return true
            }
            s.bye("duplicate")
            return false
        }
        online[pid] = s
        let now = currentMs()
        store.state.lastSeen[pid] = now
        if store.state.sessionAt == nil { store.state.sessionAt = [:] }
        store.state.sessionAt?[pid] = now
        store.saveSoon()
        if let rec = store.members[pid] { emit(.peerUp(rec, s.route)) }
        updateRepair()
        return true
    }

    func sessionMessage(_ s: PeerSession, type: String, json: Data) {
        let dec = Wire.decoder
        if type == "rekey" || type == "group_merge" {
            if !s.retired, let m = try? dec.decode(RekeyMsg.self, from: json) { takeKey(m, from: s) }
            return
        }
        guard !s.retired, s.handover == nil, !s.takesKey else { return }
        switch type {
        case "file_offer", "file_pull", "file_status", "file_pause":
            if let m = try? dec.decode(FileMessage.self, from: json) { receiveFileMessage(m, from: s) }
        case "clip_receipt":
            if let m = try? dec.decode(ClipReceiptMsg.self, from: json) { handleClipReceipt(m, from: s) }
        case "clip":
            if let m = try? dec.decode(ClipMsg.self, from: json) { handleClip(m, from: s) }
        case "clear":
            if let m = try? dec.decode(ClearMsg.self, from: json) { receiveClear(id: m.id, ageMs: m.ageMs, from: s) }
        case "pin":
            if let m = try? dec.decode(PinMsg.self, from: json) { for item in (m.items ?? []).prefix(1000) { applyPin(item, from: s) } }
        case "inv":
            if let m = try? dec.decode(InvMsg.self, from: json) { handleInventory(m, from: s) }
        case "want":
            if let m = try? dec.decode(WantMsg.self, from: json) { handleWant(m, from: s) }
        case "del":
            if let m = try? dec.decode(DelMsg.self, from: json) { applyDeletes(m.items ?? [], from: s) }
        case "members":
            if let m = try? dec.decode(MembersMsg.self, from: json) { mergeMembers(m.members ?? [], from: s) }
        case "incoming":
            if let m = try? dec.decode(IncomingMsg.self, from: json) { handleIncoming(m, from: s) }
        case "open":
            if let m = try? dec.decode(OpenMsg.self, from: json) { receiveOpen(m, from: s) }
        case "open_result":
            if let m = try? dec.decode(OpenResultMsg.self, from: json) { receiveOpenResult(m, from: s) }
        case "status":
            if let m = try? dec.decode(StatusMsg.self, from: json) { receiveStatus(m, from: s) }
        case "imgtext":
            if let m = try? dec.decode(ImageTextMsg.self, from: json) { receiveImageTexts(m, from: s) }
        case "folder":
            if let m = try? dec.decode(FolderMsg.self, from: json) { applyFolders(m.items ?? [], from: s) }
        case "title":
            if let m = try? dec.decode(TitleMsg.self, from: json) { receiveTitles(m, from: s) }
        case "keywords":
            if let m = try? dec.decode(KeywordMsg.self, from: json) { applyKeywords(m.items ?? [], from: s) }
        case "linkpic":
            if let m = try? dec.decode(LinkPictureMsg.self, from: json) { receiveLinkPicture(m, from: s) }
        case "rules":
            receiveRules(json, from: s)
        case "autofolders":
            receiveAutoFolders(json, from: s)
        case "want_days":
            if let m = try? dec.decode(WantDaysMsg.self, from: json) { receiveWantDays(m, from: s) }
        case "days":
            if let m = try? dec.decode(DaysMsg.self, from: json) { receiveDays(m, from: s) }
        case "day":
            if let m = try? dec.decode(DayMsg.self, from: json) { receiveDay(m, from: s) }
        case "wanted":
            if let m = try? dec.decode(WantedMsg.self, from: json) { receiveWanted(m, from: s) }
        case "error":
            if let m = try? dec.decode(ErrorMsg.self, from: json) { log("peer error \(m.code ?? "") \(m.msg ?? "")") }
        default:
            break
        }
    }

    func sessionBye(_ s: PeerSession, reason: String) {
        guard !s.retired, s.handover == nil else { return }
        if reason == "removed" && s.mode == .member { leave(reason: "removed", announce: false) }
    }

    func sessionClosed(_ s: PeerSession) {
        filePulls = filePulls.filter { $0.value.session !== s }
        remotePausedFiles = remotePausedFiles.filter { $0.value !== s }
        sessions.remove(s)
        let key = ObjectIdentifier(s)
        for (id, t) in transfers where t.sessions.contains(key) { dropTransfer(id, session: s, reason: "disconnected") }
        endCatchUp(of: s)
        failLinks(of: s)
        if s.role == .client, s.mode == .member, s.route != .nearby {
            if let pid = s.expectedPeerId { dialing[pid] = nil }
            if let pid = s.peerId { dialing[pid] = nil }
        }
        if let pid = s.peerId, online[pid] === s {
            online[pid] = nil
            store.state.lastSeen[pid] = currentMs()
            store.saveSoon()
            if s.battery != nil { emit(.peerStatus(pid, nil)) }
            emit(.peerDown(pid))
            emit(.fileTransfersChanged)
            updateRepair()
        }
        if codeSession === s {
            codeSession = nil
            emit(.pairPromptDismissed)
        }
        if joinSession === s { joinSession = nil }
        // The member may still use a group this device merged out of (§5.3).
        if s.role == .client, s.mode == .member, s.closeError == .remote("group_mismatch"), let pid = s.expectedPeerId {
            check?.mismatched.insert(pid)
            let keys = handoverKeys(for: pid)
            let tried = s.handover.flatMap { last in keys.firstIndex { $0.account == last.account } }
            if let next = tried.map({ keys.dropFirst($0 + 1).first }) ?? keys.first {
                dialMember(peerId: pid, candidates: dialCandidates(for: pid), handover: next)
            } else if let rec = store.members[pid], (0..<Self.settling).contains(currentMs() - rec.addedAt) {
                // It was added a moment ago and may still be storing the group it was given.
                queue.asyncAfter(deadline: .now() + 1) { [weak self] in
                    guard let self, self.store.members[pid]?.removed == false else { return }
                    self.dialMember(peerId: pid, candidates: self.dialCandidates(for: pid))
                }
            }
        }
    }

    // MARK: - Another key for the group (PROTOCOL.md §11, §16.2)

    /// Another key for the group, whose members are the ones here now. The last one is kept for those that are away. `gone`: who was removed. The members that are
    /// connected get the key at once, apart from `source`, which has it.
    ///
    /// Nobody gets it at once when it comes from a device that was away itself or goes to one (`late`): whoever was removed has had time to connect here as
    /// somebody else. The others come back and show who they are.
    private func changeKey(to key: Data = NCCrypto.random(32), gone: Set<String>, from source: PeerSession? = nil, late: Bool = false) {
        let old = (tag: groupTag, auth: authKey), now = currentMs()
        do { try config.secretStore.save(key, account: "group-key-" + store.state.groupId) }
        catch { log("could not save the new group key"); return }
        // Existing session traffic has independent ephemeral keys. It goes out before they close.
        groupKey = key; groupTag = NCCrypto.groupTag(key); authKey = NCCrypto.authKey(key)
        // Members that were away now get it when they can show who they are; the others need pairing again (§12.8).
        store.state.rekeyedAt = now
        let members = roster(besides: nil).map(\.id)
        keepKey(PreviousGroup(id: store.state.groupId, mergedAt: now, members: members + gone, waiting: members.filter { $0 != deviceId }, replaced: old.tag, needsProof: true,
                              gone: Array(gone)), auth: old.auth)
        prunePrevious()
        // It is stored before anybody else hears of it.
        store.saveNow()
        let news = RekeyMsg(previous: old.tag, groupId: store.state.groupId, key: Base64URL.encode(key), members: told(memberList()))
        if !late { for s in online.values where s !== source && s.supportsRekey && isWhoItSays(s) { s.sendJSON(news) } }
        for s in sessions {
            s.retired = true
            s.bye(s.peerId.flatMap { store.members[$0]?.removed } == true ? "removed" : "rekey")
        }
        refreshAdvertisement()
        backoff = [:]
    }

    /// Whether the peer is the member it says it is, as far as this device can tell: it has shown it, or the key of its identity is not known here.
    private func isWhoItSays(_ s: PeerSession) -> Bool {
        guard let id = s.peerId, let member = store.members[id], !member.removed else { return false }
        return member.key == nil || keys(of: id).contains(where: s.hasShown)
    }

    /// The keys by which a member can show who it is: the one that is known, unless that is in doubt, and the one from when it was paired with this device.
    private func keys(of id: String) -> [String] { [isDoubted(id) ? nil : store.members[id]?.key, keyWhenPaired(id)].compactMap { $0 } }

    private func isDoubted(_ id: String) -> Bool { store.state.doubted?[id] != nil }
    private func doubt(_ id: String) { store.state.doubted = (store.state.doubted ?? [:]).merging([id: currentMs()]) { _, new in new } }

    /// Members as the others hear of them: without a key that is in doubt here. They would take it for certain.
    private func told(_ members: [MemberRecord]) -> [MemberRecord] {
        members.map { member in
            var m = member
            if isDoubted(m.id) { m.key = nil }
            return m
        }
    }

    /// The record with the key that counts: the one that the member has shown here, or else the one that comes. Versions before 1.9 leave it out.
    private func withKey(_ record: MemberRecord, known: MemberRecord) -> MemberRecord {
        guard let key = known.key, record.key != key else { return record }
        var r = record
        if r.key == nil || store.state.shown?[r.id] != nil { r.key = key } else { doubt(r.id) }
        return r
    }

    /// The peer has another key and gives it to this device. Meanwhile it does not count as connected.
    private func awaitKey(_ s: PeerSession) {
        s.takesKey = true
        queue.asyncAfter(deadline: .now() + Self.keyTimeout) { [weak s] in if let s, s.takesKey { s.bye("shutdown") } }
    }

    /// Another key for this group, or the one of a group this device moves to (§5.3). It comes from a member of the group with that key, which has shown who it is there.
    private func takeKey(_ m: RekeyMsg, from s: PeerSession) {
        let late = s.takesKey, isMerge = m.t == "group_merge", moves = m.groupId != store.state.groupId
        // When both have left the group of the old key for the same one, it comes as a `group_merge` as well.
        guard let pid = s.peerId, late || (s.handover == nil && online[pid] === s), m.previous == s.handover?.tag ?? groupTag,
              let key = Base64URL.decode(m.key), key.count == 32, UUID(uuidString: m.groupId) != nil, isMerge ? moves || s.handover != nil : !moves,
              m.members.count <= Self.maxMembers else { return }
        var list: [String: MemberRecord] = [:]
        for var r in m.members where Wire.isTime(r.updatedAt) && FileTransfers.validID(r.id) {
            r.id = r.id.lowercased()
            list[r.id] = r
        }
        guard [deviceId, pid].allSatisfy({ list[$0]?.removed == false }), list[pid]?.key == nil || s.hasShown(list[pid]?.key) else { return }
        s.takesKey = false
        if let used = s.handover { return takeOtherKey(m.groupId, key, list, from: pid, instead: used) }
        if late { forgetKeys(areListed: list[pid]?.key != nil) }
        if isMerge {
            installMerge(RekeyMsg(t: m.t, previous: m.previous, groupId: m.groupId, key: m.key, members: Array(list.values)), distribute: false)
        } else {
            let before = roster(besides: deviceId)
            takeMembers(list)
            changeKey(to: key, gone: removed(of: before), from: s, late: late)
            settleMembers(before)
        }
        if late { dialMember(peerId: pid, candidates: dialCandidates(for: pid)) }
    }

    /// This device was away. Whoever was removed meanwhile can have told and shown it anything about the keys of the others, so only those in the list count that comes now. `areListed`:
    /// versions before 1.9 leave them out.
    private func forgetKeys(areListed: Bool) {
        store.state.shown = nil
        guard areListed else { return }
        store.state.doubted = nil
        for m in roster(besides: deviceId) { store.members[m.id]?.key = nil }
    }

    private func removed(of members: [MemberRecord]) -> Set<String> { Set(members.map(\.id).filter { store.members[$0]?.removed == true }) }

    /// The members are the ones in the list that has come with a key. Somebody who was removed can have told this device anything before it heard of that: that a member
    /// has another key, that there is one more, or that it was added again itself. So the list counts, whatever the times in the records say. Only the members that this
    /// very device was paired with stay, with the key they had then.
    private func takeMembers(_ list: [String: MemberRecord]) {
        var next = list.mapValues(fromList)
        next[deviceId] = ownRecord
        for (id, known) in store.members where next[id] == nil && (known.removed || store.state.paired?[id] != nil) {
            next[id] = known
            if !known.removed { next[id]?.key = keyWhenPaired(id) }
        }
        store.members = next
    }

    /// A member of a list that came with a key. One that is removed there is removed here, whatever a record says about a later time.
    private func fromList(_ record: MemberRecord) -> MemberRecord {
        guard record.id != deviceId, let known = store.members[record.id] else { return record }
        guard record.removed else { return withKey(record, known: known) }
        var r = record
        r.updatedAt = max(r.updatedAt, known.removed ? known.updatedAt : timeOfChange(after: known.updatedAt))
        return r
    }

    /// The key of a member when it was paired with this device; nil when it had none, or was paired with another one.
    private func keyWhenPaired(_ id: String) -> String? { store.state.paired?[id].flatMap { $0.isEmpty ? nil : $0 } }

    /// Remembers whom this very device was paired with, and the keys they had.
    private func notePaired(_ members: [MemberRecord]) {
        store.state.paired = (store.state.paired ?? [:]).merging(members.map { ($0.id.lowercased(), $0.key ?? "") }) { _, new in new }
        for m in members { store.state.doubted?[m.id.lowercased()] = nil }
        store.saveSoon()
    }

    private func forgetKeys(of id: String) {
        store.state.paired?[id] = nil
        store.state.shown?[id] = nil
        store.state.doubted?[id] = nil
    }

    /// What a member shows on a session with the current key is its key from then on, and no record brings another one. When it takes the place of another one, either the device was set up
    /// anew, or somebody who still is in the group speaks for it and wants to come back as this device after its own removal. Nobody can tell, so it gets no key of the group by itself until
    /// it has been the same for a while (§16.2).
    private func keepShown(_ key: String?, of id: String, in s: PeerSession) {
        guard let key, let known = store.members[id], s.hasShown(key) else { return }
        if let before = known.key, before != key {
            doubt(id)
        } else if let since = store.state.doubted?[id], abs(currentMs() - since) > Self.doubtTime {
            store.state.doubted?[id] = nil
        } else if store.state.shown?[id] == key {
            return
        }
        store.state.shown = (store.state.shown ?? [:]).merging([id: key]) { _, new in new }
        store.members[id]?.key = key
        store.saveSoon()
    }

    /// What follows when the members are others than before.
    private func settleMembers(_ before: [MemberRecord]) {
        let known = Set(before.map(\.id)), now = currentMs()
        // Whoever is new here has the current key (§12.8).
        for m in roster(besides: deviceId) where !known.contains(m.id) { store.state.sessionAt = (store.state.sessionAt ?? [:]).merging([m.id: now]) { _, new in new } }
        for id in known where store.members[id]?.removed != false {
            store.state.endpoints[id] = nil
            forgetKeys(of: id)
        }
        store.saveNow()
        pruneRules()
        emit(.membersChanged(memberList()))
        updateRepair()
    }

    /// Both sides have had a new key since the one of the session, and this one takes the other (§16.2). Each of them can have been told things by the devices that the
    /// other one had removed, so only those stay who are members on both sides, or were paired with this device. Such a device can also know the key that has just come,
    /// whatever the list says about it, so the key is changed once more.
    private func takeOtherKey(_ group: String, _ key: Data, _ list: [String: MemberRecord], from giver: String, instead used: GroupKeys) {
        let gone = goneSince(used), before = roster(besides: deviceId), moves = group != store.state.groupId
        // When the others have only moved to another group, nobody was removed here who could have a part in that.
        let isMove = moves && gone.isEmpty, members = isMove ? list : agreed(with: list, of: giver, gone: gone, moves: moves)
        forgetKeys(areListed: true)
        if moves {
            installMerge(RekeyMsg(t: "group_merge", previous: groupTag, groupId: group, key: Base64URL.encode(key), members: Array(members.values)), distribute: false)
            guard store.state.groupId == group else { return }
        } else {
            store.members = members
            changeKey(to: key, gone: removed(of: before), late: true)
        }
        // The peer has the key that has just come and none from before.
        followed(giver)
        if !isMove {
            changeKey(gone: gone, late: true)
            settleMembers(before)
        }
        let last = NCCrypto.groupTag(key)
        dialMember(peerId: giver, candidates: dialCandidates(for: giver), handover: handoverKeys(for: giver).first { $0.tag == last })
    }

    /// The members that are active here and in the list of the giver, with the key that both know or else the one from when they were paired with this device, and those that were paired with
    /// it. The others can be made up. Those of another group come back through the devices they were paired with.
    private func agreed(with list: [String: MemberRecord], of giver: String, gone: Set<String>, moves: Bool) -> [String: MemberRecord] {
        // Who is only removed there is so here as well.
        var out = list.filter { $0.value.removed && store.members[$0.key] == nil }
        out[deviceId] = moves ? list[deviceId] : ownRecord
        for (id, known) in store.members where id != deviceId {
            let theirs = list[id], isGone = gone.contains(id), latest = max(known.updatedAt, theirs?.updatedAt ?? 0)
            var r = known
            if isGone || known.removed || theirs?.removed == true {
                // It stays out on every device, also where the last one heard that it was added again. A merge forgets who was removed in the old group before.
                guard !moves || isGone || theirs?.removed == true else { continue }
                r.removed = true
                r.updatedAt = known.removed && theirs?.removed != false ? latest : timeOfChange(after: latest)
            } else if let theirs {
                if moves || theirs.updatedAt > known.updatedAt { r = theirs }
                r.key = id == giver ? theirs.key : theirs.key == known.key && !isDoubted(id) ? known.key : keyWhenPaired(id)
            } else if !moves, store.state.paired?[id] != nil {
                r.key = keyWhenPaired(id)
            } else {
                // After a merge they come along when they were paired here (installMerge).
                continue
            }
            out[id] = r
        }
        return out
    }

    /// Remembers what opened a session until now.
    private func keepKey(_ old: PreviousGroup, auth: Data) {
        guard !old.waiting.isEmpty, (try? config.secretStore.save(auth, account: old.account)) != nil else { return }
        previousKeys.removeAll { $0.account == old.account }
        previousKeys.append(GroupKeys(account: old.account, tag: old.replaced ?? "", auth: auth))
        store.state.previous = ((store.state.previous ?? []).filter { $0.account != old.account } + [old])
        for dropped in store.state.previous!.dropLast(PreviousGroup.limit) { forgetKey(dropped) }
        store.state.previous = Array(store.state.previous!.suffix(PreviousGroup.limit))
    }

    private func forgetKey(_ old: PreviousGroup) {
        previousKeys.removeAll { $0.account == old.account }
        if old.account != "group-key-" + store.state.groupId { config.secretStore.delete(old.account) }
    }

    // MARK: - Clips

    /// `folder` and `keywords`: of a new snippet.
    private func produce(_ original: Clip, blob: Data?, folder: String = "", keywords: [String] = []) -> StoredClip {
        var c = original
        c.normalizeExtensions()
        let now = currentMs()
        address(&c, order: now)
        // A snippet is saved in the app, not copied: no clipboard action, sent as history (PROTOCOL.md §12.4).
        let snippet = c.isSnippet
        if !c.isCode && !snippet {
            newestLocalTs = now
            store.state.clipboardOrder = newestLocalTs
            lastCopy = (c.id, now)
        }
        var sc = StoredClip(clip: c, groupId: store.state.groupId, pinned: snippet, receivedAt: now,
                            srcName: deviceName, srcPlatform: platform, textFile: nil)
        if snippet { sc.pinTs = now }
        if !folder.isEmpty { put(&sc, into: folder, ts: now) }
        if !keywords.isEmpty { put(&sc, keywords: keywords, ts: now) }
        sortNew(&sc, at: now)
        store.add(sc, blob: blob)
        sc = store.clip(sc.id) ?? sc
        for s in online.values { sendClip(c, blob: blob, live: !snippet, to: s) }
        emit(.clipAdded(sc, live: !snippet, apply: false, local: true))
        dropOld()
        return sc
    }

    /// Who gets a clip that starts out here: the history tokens of the members known now, and an allowlist when somebody is
    /// left out and the devices in between have to know (§6.2, §11).
    func address(_ c: inout Clip, order: Int64) {
        let peers = store.members.values.filter { !$0.removed && $0.id != deviceId }
        c.historyFor = store.members.values.filter { !$0.removed }.compactMap(\.historyToken)
        let permitted = peers.filter { (store.state.policies?[$0.id] ?? SyncPolicy()).permits(c, sending: true) }
        if let requested = c.recipients {
            c.recipients = requested.map { $0.lowercased() }.filter { id in permitted.contains { $0.id == id } }
        } else {
            // A device with the rules keeps to its own. An older one does not know them, so the allowlist leaves it out (§14.5).
            let kind = c.ruleKind, copiedAt = c.isSnippet ? nil : order
            let getting = permitted.filter { gets(kind, device: $0.id, copiedAt: copiedAt) }
            let allowed = permitted.filter { m in getting.contains { $0.id == m.id } || !GroupRules.isOlder(m.app, than: Self.firstWithRules) }
            // A copy for everybody has no receipt, also when there is only one other device and its rule keeps the copy out.
            if getting.count != 1 { c.receipt = nil }
            if (c.receipt == true && allowed.count == 1) || allowed.count != peers.count { c.recipients = allowed.map(\.id) }
        }
        if c.recipients?.count != 1 { c.receipt = nil }
    }

    func sendClip(_ c: Clip, blob: Data?, live: Bool, to s: PeerSession) {
        let now = currentMs()
        let stored = store.clip(c.id)
        let order = stored?.orderingTs ?? min(c.ts, now)
        guard s.isMember, stored?.staysHere != true, canSend(c, order: order, to: s) else { return }
        // Sensitive text is not passed on after its 10 minutes (§12.6).
        if c.isSensitive && order + SensitiveText.lifetime <= now { return }
        let age = now - max(now - s.maxAge, min(order, now))
        // The stored pin state travels with the clip to `pin1` peers (§12.4).
        var pin: PinState?
        if s.supportsPins, let stored, c.isPinnable, let ts = stored.pinTs, ts > 0 { pin = PinState(pinned: stored.pinned, ts: ts) }
        // And its folder to `folder1` peers (§14.3).
        let folder = s.supportsFolders ? stored?.folderTs.map { FolderState(name: stored?.folder ?? "", ts: $0) } : nil
        // And its keywords to `keyword1` peers (§15.2).
        let keywords = s.supportsKeywords ? stored?.keywordsTs.map { KeywordState(words: stored?.keywords ?? [], ts: $0) } : nil
        if c.isImage {
            guard let blob else { return }
            s.sendJSON(ClipMsg(live: live, clip: c, ageMs: age, pin: pin, folder: folder, keywords: keywords))
            if config.blobPace > 0 {
                sendChunksPaced(clipId: c.id, blob: blob, offset: 0, index: 0, to: s)
                return
            }
            var index: UInt32 = 0
            var offset = 0
            let piece = s.route == .nearby ? Self.nearbyPiece : Wire.chunkSize
            while offset < blob.count {
                let end = min(offset + piece, blob.count)
                s.sendChunk(clipId: c.id, index: index, data: blob.subdata(in: offset..<end))
                offset = end
                index += 1
            }
            if let stored { sendImageTexts([stored], to: s) }
        } else {
            // Its HTML and RTF are in a file.
            var c = stored.map { $0.clip == c ? store.complete($0) : c } ?? c
            if s.route == .nearby, [c.text, c.html, c.rtf].reduce(0, { $0 + ($1?.utf8.count ?? 0) }) > Self.nearbyLimit { (c.html, c.rtf) = (nil, nil) }
            s.sendJSON(ClipMsg(live: live, clip: c, ageMs: age, pin: pin, folder: folder, keywords: keywords))
            if let stored {
                sendTitles([stored], to: s)
                sendLinkPicture(stored, to: s)
            }
        }
    }

    /// One chunk now and the next one when it would have gone out at `config.blobPace` (demos and tests).
    private func sendChunksPaced(clipId: String, blob: Data, offset: Int, index: UInt32, to s: PeerSession) {
        guard sessions.contains(s), !s.conn.isClosed else { return }
        guard offset < blob.count else {
            if let stored = store.clip(clipId) { sendImageTexts([stored], to: s) }
            return
        }
        let end = min(offset + Wire.chunkSize, blob.count)
        s.sendChunk(clipId: clipId, index: index, data: blob.subdata(in: offset..<end))
        let delay = Double(end - offset) / Double(max(1, config.blobPace))
        queue.asyncAfter(deadline: .now() + delay) { [weak self] in
            self?.sendChunksPaced(clipId: clipId, blob: blob, offset: end, index: index + 1, to: s)
        }
    }

    private func handleClip(_ m: ClipMsg, from s: PeerSession) {
        var c = m.clip
        c.id = c.id.lowercased()
        c.src = c.src.lowercased()
        c.normalizeExtensions()
        s.requested.remove(c.id)
        let live = m.live ?? false
        guard c.kind == "text" || c.kind == "image" else { return }
        let now = currentMs()
        // A pin, a folder or keywords with a time that does not count are none (§0).
        let pin = m.pin.flatMap { Wire.isTime($0.ts) ? $0 : nil }, folder = m.folder.flatMap { Wire.isTime($0.ts) ? $0 : nil }
        let keywords = m.keywords.flatMap { Wire.isTime($0.ts) ? $0 : nil }
        if !canReceive(c) || !inHistoryScope(c, from: s, live: live) || store.tombstones[c.id] != nil {
            // The named recipient of a manual clip says why it did not take it; it stores nothing (§12.3).
            if let reason = refusal(c), c.hasValidIdentity, !c.isExpired(at: now), c.receipt == true, c.recipients == [deviceId],
               c.src == s.peerId, s.supportsClipReceipts, s.supportsReceipt2, !store.has(c.id), store.tombstones[c.id] == nil {
                s.sendJSON(ClipReceiptMsg(id: c.id, refused: reason))
            }
            if c.isImage { s.skipBlobs.insert(c.id) }
            return
        }
        if let existing = store.clip(c.id) {
            sendClipReceipt(existing, to: s)
            if let pin { applyPin(PinItem(id: c.id, pinned: pin.pinned, ts: pin.ts), from: s) }
            if let folder { applyFolders([FolderItem(id: c.id, name: folder.name, ts: folder.ts)], from: s) }
            if let keywords { applyKeywords([KeywordItem(id: c.id, words: keywords.words, ts: keywords.ts)], from: s) }
            if c.isImage { s.skipBlobs.insert(c.id) }
            return
        }
        let order = m.ageMs.map { now - max(0, min($0, s.maxAge)) } ?? min(c.ts, now)
        guard admits(c, order: order, pinned: pin?.pinned == true, now: now), keeps(c, order: order, pinned: pin?.pinned == true, now: now) else {
            if c.isImage {
                s.skipBlobs.insert(c.id)
                dropTransfer(c.id, session: s, reason: "cancelled")
            }
            return
        }
        if c.isText {
            guard let t = c.text, t.utf8.count <= Wire.maxText else { return }
            acceptClip(c, blob: nil, order: order, live: live, pin: pin, folder: folder, keywords: keywords, from: s)
        } else {
            guard let size = c.size, size > 0, size <= Wire.maxImage, let sha = c.sha, sha.count == 64 else {
                s.skipBlobs.insert(c.id)
                dropTransfer(c.id, session: s, reason: "corrupt")
                return
            }
            guard s.pendingBlobs[c.id] == nil, s.pendingBlobs.count < Self.maxPendingImages else { return }
            s.skipBlobs.remove(c.id)
            s.pendingBlobs[c.id] = PendingBlob(clip: c, live: live, order: order, data: Data(), next: 0, pin: pin, folder: folder, keywords: keywords)
            if live { startTransfer(c, size: size, session: s) }
        }
    }

    func sessionChunk(_ s: PeerSession, clipId: String, index: UInt32, data: Data) {
        guard !s.retired, s.handover == nil else { return }
        if receiveFileChunk(clipId, index: index, data: data, from: s) { return }
        if s.skipBlobs.contains(clipId) { return }
        guard var p = s.pendingBlobs.removeValue(forKey: clipId) else { return }
        let size = p.clip.size ?? 0
        if p.next == 0 && index > 0 {
            // The rest of an attempt that was refused here (§12.3). The one that counts starts from the beginning.
            s.pendingBlobs[clipId] = p
            return
        }
        guard index == p.next, p.data.count + data.count <= size else {
            s.skipBlobs.insert(clipId)
            log("bad chunk for \(clipId)")
            dropTransfer(clipId, session: s, reason: "corrupt")
            return
        }
        if p.next == 0 {
            // Memory for all of it, but not before it comes: anything can be announced.
            limitImagesAtOnce(of: s)
            p.data.reserveCapacity(size)
        }
        p.data.append(data)
        p.next += 1
        p.updated = Date()
        noteProgress(clipId, received: p.data.count, session: s)
        guard p.data.count == size else {
            s.pendingBlobs[clipId] = p
            return
        }
        guard Hex.encode(NCCrypto.sha256(p.data)) == p.clip.sha?.lowercased() else {
            log("checksum mismatch for \(clipId)")
            dropTransfer(clipId, session: s, reason: "corrupt")
            return
        }
        if store.has(clipId) || store.tombstones[clipId] != nil {
            dropTransfer(clipId, session: s, reason: "cancelled")
            return
        }
        acceptClip(p.clip, blob: p.data, order: p.order, live: p.live, pin: p.pin, folder: p.folder, keywords: p.keywords, from: s)
    }

    /// Makes room for one more image by giving up the one that has waited longest for its next piece.
    private func limitImagesAtOnce(of s: PeerSession) {
        let begun = s.pendingBlobs.filter { $0.value.next > 0 }
        guard begun.count >= Self.maxImagesAtOnce, let oldest = begun.min(by: { $0.value.updated < $1.value.updated })?.key else { return }
        s.pendingBlobs[oldest] = nil
        dropTransfer(oldest, session: s, reason: "corrupt")
    }

    private func acceptClip(_ c: Clip, blob: Data?, order: Int64, live: Bool, pin: PinState?, folder: FolderState?, keywords: KeywordState?, from s: PeerSession) {
        let now = currentMs()
        guard canReceive(c), inHistoryScope(c, from: s, live: live), admits(c, order: order, pinned: pin?.pinned == true, now: now) else {
            dropTransfer(c.id, session: s, reason: "cancelled")
            return
        }
        let src = store.members[c.src]
        var sc = StoredClip(clip: c, groupId: store.state.groupId, pinned: false, receivedAt: now,
                            srcName: src?.name, srcPlatform: src?.platform, textFile: nil, localOrder: order)
        // The pin state that came with the clip, then a pin change that arrived before the clip (§12.4).
        if c.isPinnable {
            if let pin { sc.pinned = pin.pinned; sc.pinTs = pin.ts }
            if let p = store.state.pendingPins?[c.id], pinWins(ts: p.ts, pinned: p.pinned, over: sc) { sc.pinned = p.pinned; sc.pinTs = p.ts }
            // The same for its folder (§14.3).
            if let folder { put(&sc, into: GroupRules.folderName(folder.name), ts: folder.ts) }
            if let f = store.state.pendingFolders?[c.id], folderWins(f.name, ts: f.ts, over: sc) { put(&sc, into: f.name, ts: f.ts) }
            // And for its keywords (§15.2).
            if let keywords { put(&sc, keywords: HistorySearch.cleanKeywords(keywords.words), ts: keywords.ts) }
            if let k = store.state.pendingKeywords?[c.id], keywordsWin(k.words, ts: k.ts, over: sc) { put(&sc, keywords: k.words, ts: k.ts) }
        }
        store.state.pendingPins?[c.id] = nil
        store.state.pendingFolders?[c.id] = nil
        store.state.pendingKeywords?[c.id] = nil
        guard store.add(sc, blob: blob) else {
            dropTransfer(c.id, session: s, reason: "storage")
            return
        }
        transfers[c.id] = nil
        sc = store.clip(c.id) ?? sc
        if c.receipt == true, c.src == s.peerId, s.supportsClipReceipts {
            store.saveNow()
            sendClipReceipt(sc, to: s)
        }
        // What comes in with the whole history is not passed on one by one: the others compare it themselves (§16.3).
        if noteCaughtUp(sc, from: s) {
            dropOld()
            return
        }
        for other in online.values where other !== s { sendClip(c, blob: blob, live: live, to: other) }
        // A verification code is offered by the app, not written to the clipboard on its own (§6.7); a snippet is
        // never written to another device's clipboard (§12.4).
        let apply = live && c.src != deviceId && order >= min(newestLocalTs, now) && !c.isCode && !c.isSnippet
        if apply {
            newestLocalTs = order
            store.state.clipboardOrder = order
            store.saveSoon()
        }
        emit(.clipAdded(sc, live: live, apply: apply, local: false))
        dropOld()
    }

    public func supportsClipReceipts(_ peer: String) -> Bool? { queue.sync { online[peer]?.supportsClipReceipts } }

    public func retryClip(_ id: String) -> Bool {
        queue.sync {
            guard !paused, let sc = store.clip(id), sc.groupId == store.state.groupId,
                  sc.clip.src == deviceId, sc.clip.receipt == true, sc.delivered != true,
                  let recipients = sc.clip.recipients, recipients.count == 1, let peer = recipients.first,
                  let session = online[peer], session.supportsClipReceipts, canSend(sc, to: session) else { return false }
            let blob = sc.clip.isImage ? store.blobData(id) : nil
            guard !sc.clip.isImage || blob != nil else { return false }
            sendClip(sc.clip, blob: blob, live: true, to: session)
            // Retrying clears an earlier refusal (§12.3).
            if sc.refused != nil, let updated = store.update(sc.id, { $0.refused = nil }) { emit(.clipUpdated(updated)) }
            return true
        }
    }

    private func sendClipReceipt(_ sc: StoredClip, to s: PeerSession) {
        guard s.supportsClipReceipts, sc.groupId == store.state.groupId, sc.clip.receipt == true, sc.clip.src == s.peerId,
              sc.clip.recipients == [deviceId] else { return }
        s.sendJSON(ClipReceiptMsg(id: sc.id))
    }

    private func handleClipReceipt(_ m: ClipReceiptMsg, from s: PeerSession) {
        guard s.supportsClipReceipts, let peer = s.peerId, online[peer] === s,
              let sc = store.clip(m.id.lowercased()), sc.groupId == store.state.groupId, sc.clip.src == deviceId,
              sc.clip.receipt == true, sc.clip.recipients == [peer] else { return }
        if let reason = m.refused {
            // Accepted like a receipt, for this device's own unconfirmed manual clip; shown until a retry or a
            // positive receipt (§12.3).
            guard s.supportsReceipt2, sc.delivered != true, !reason.isEmpty else { return }
            let r = String(reason.prefix(64))
            guard sc.refused != r, let updated = store.update(sc.id, { $0.refused = r }) else { return }
            emit(.clipUpdated(updated))
            return
        }
        guard let updated = store.markDelivered(sc.id) else { return }
        emit(.clipUpdated(updated))
    }

    // MARK: - Transfers in progress (PROTOCOL.md §6.6)

    private func handleIncoming(_ m: IncomingMsg, from s: PeerSession) {
        guard let pid = s.peerId, UUID(uuidString: m.id) != nil else { return }
        let id = m.id.lowercased()
        if m.cancel == true {
            // Only an announcement can be cancelled; once the clip message came, the chunks decide.
            if let t = transfers[id], t.total == 0 { dropTransfer(id, session: s, reason: "cancelled") }
            return
        }
        let policy = store.state.policies?[pid] ?? SyncPolicy()
        guard syncImages, policy.receive, policy.images, m.kind == "image", transfers[id] == nil, transfers.count < Self.maxAnnouncedImages,
              !store.has(id), store.tombstones[id] == nil,
              gets(.image, device: deviceId, copiedAt: currentMs(), slack: Self.ruleSlack) else { return }
        transfers[id] = Transfer(from: pid, total: 0, received: 0, sessions: [ObjectIdentifier(s)], updated: Date())
        emitTransfer(id, .preparing)
    }

    private func startTransfer(_ c: Clip, size: Int, session s: PeerSession) {
        var t = transfers[c.id] ?? Transfer(from: c.src, total: size, received: 0, sessions: [], updated: Date())
        t.from = c.src
        t.total = size
        t.sessions.insert(ObjectIdentifier(s))
        t.updated = Date()
        transfers[c.id] = t
        emitTransfer(c.id, .receiving)
    }

    private func noteProgress(_ id: String, received: Int, session s: PeerSession) {
        guard var t = transfers[id], t.sessions.contains(ObjectIdentifier(s)), received > t.received else { return }
        t.received = received
        t.updated = Date()
        transfers[id] = t
        emitTransfer(id, .receiving)
    }

    /// The session will not deliver the clip; the transfer fails once no other session is bringing it.
    private func dropTransfer(_ id: String, session s: PeerSession, reason: String) {
        guard var t = transfers[id] else { return }
        guard t.sessions.remove(ObjectIdentifier(s)) != nil else { return }
        if t.sessions.isEmpty {
            transfers[id] = nil
            emit(.transfer(IncomingTransfer(id: id, from: t.from, state: .failed, received: t.received, total: t.total, reason: reason)))
        } else {
            transfers[id] = t
        }
    }

    private func emitTransfer(_ id: String, _ state: IncomingTransfer.State) {
        guard let t = transfers[id] else { return }
        emit(.transfer(IncomingTransfer(id: id, from: t.from, state: state, received: t.received, total: t.total)))
    }

    private func expireTransfers(now: Date) {
        for (id, t) in transfers where now.timeIntervalSince(t.updated) > Self.transferTimeout {
            transfers[id] = nil
            emit(.transfer(IncomingTransfer(id: id, from: t.from, state: .failed, received: t.received, total: t.total, reason: "timeout")))
        }
        announced = announced.filter { now.timeIntervalSince($0.value) < 300 }
    }

    /// What is too old or too much.
    private func dropOld() {
        let now = currentMs()
        // Codes after 3 minutes and sensitive text after 10, everywhere, with ordinary tombstones (§11, §12.6).
        let expired = store.shortLived.filter { store.clip($0)?.isExpired(at: now) == true }.map { IdTs(id: $0, ts: now) }
        if !expired.isEmpty { applyDeletes(expired, from: nil) }
        let removed = store.prune(now: now)
        if !removed.isEmpty { emit(.clipsDeleted(removed)) }
    }

    /// The same, and what is remembered about clips that are not here.
    func prune() {
        dropOld()
        store.pruneTombstones(now: currentMs())
        pruneHistoryState(now: currentMs())
    }

    /// What an inventory says about a clip.
    func inventoryEntry(_ sc: StoredClip, for s: PeerSession) -> InvEntry {
        var e = InvEntry(id: sc.id, ts: sc.orderingTs)
        // Elapsed time for `clear1` peers (§12.2), pin state for `pin1` peers (§12.4).
        if s.supportsClear { e.ageMs = max(0, currentMs() - sc.orderingTs) }
        if s.supportsPins, let ts = sc.pinTs, ts > 0 { e.pinned = sc.pinned; e.pinTs = ts }
        if s.supportsImageText { e.txt = sc.imageText.map { !$0.isEmpty } }
        if sc.clip.isImage { e.k = sc.clip.kind }
        if s.supportsFolders, let ts = sc.folderTs { e.folder = sc.folder ?? ""; e.folderTs = ts }
        if s.supportsTitles, sc.title != nil { e.ttl = true }
        if s.supportsKeywords, let ts = sc.keywordsTs { e.words = sc.keywords ?? []; e.wordsTs = ts }
        if s.supportsLinkPictures, sc.linkPicture == true { e.pic = true }
        return e
    }

    func sendInventory(_ s: PeerSession) {
        let now = currentMs(), isNearby = s.route == .nearby
        func offered(_ sc: StoredClip) -> Bool { !sc.isExpired(at: now) && canSend(sc, to: s) }
        var listed = Array(store.history.lazy.prefix { $0.orderingTs >= now - (isNearby ? Self.nearbyAge : 7 * 86_400_000) }.filter(offered).prefix(isNearby ? Self.nearbyClips : 200))
        if s.supportsPins, !isNearby {
            // Beyond the regular entries: every pinned clip and every pin change of the last 30 days.
            let ids = Set(listed.map(\.id))
            let pins = store.history.filter { sc in
                let ts = sc.pinTs ?? 0
                return (sc.pinned || (ts > 0 && ts >= now - 30 * 86_400_000)) && !ids.contains(sc.id) && offered(sc)
            }
            listed += pins.sorted { ($0.pinTs ?? 0) > ($1.pinTs ?? 0) }.prefix(500)
        }
        // A `clear1` peer learns a clear from the marker, which keeps its pinned clips; the tombstones the clear left
        // here would delete those (§12.2).
        let cleared = s.supportsClear ? store.clearTombstones : []
        let dels = store.tombstones.filter { $0.value >= now - (isNearby ? Self.nearbyAge : 30 * 86_400_000) && !cleared.contains($0.key) }
            .map { deletion(of: $0.key, at: $0.value) }
        var msg = InvMsg(clips: listed.map { inventoryEntry($0, for: s) }, dels: dels, all: wholeHistory(for: s))
        // Others would take an older marker for one of 30 days ago (§16.3).
        if s.supportsClear, let m = clearMarker, now - m.at <= s.maxAge { msg.clear = ClearRef(id: m.id, ageMs: max(0, now - m.at)) }
        s.sendJSON(msg)
    }

    /// A deletion as the other devices hear of it, with the mark of one that was taken back (§16.8).
    private func deletion(of id: String, at ts: Int64) -> IdTs { IdTs(id: id, ts: ts, back: store.backTombstones.contains(id) ? true : nil) }

    private func handleInventory(_ m: InvMsg, from s: PeerSession) {
        // The clear marker first, then deletions, then clips (§12.2).
        if let clear = m.clear { receiveClear(id: clear.id, ageMs: clear.ageMs, from: s) }
        applyDeletes(m.dels ?? [], from: s, fromInventory: true)
        if ownRecord.historyToken != nil && !s.supportsFreshHistory { return }
        let want = compare((m.clips ?? []).prefix(Self.maxInventory), with: s)
        s.requested.formUnion(want)
        for start in stride(from: 0, to: want.count, by: Self.maxWanted) { s.sendJSON(WantMsg(ids: Array(want[start..<min(start + Self.maxWanted, want.count)]))) }
        if let all = m.all { compareHistory(all, with: s) }
    }

    /// Takes over what another device says about its clips and sends what it lacks about them. Returns the ones that are missing here.
    /// `isWhole`: it is all of a day, and not just the last ones (§16.3).
    func compare(_ entries: some Sequence<InvEntry>, with s: PeerSession, isWhole: Bool = false) -> [String] {
        let now = currentMs()
        var want: [String] = []
        var unread: [StoredClip] = []
        var untitled: [StoredClip] = []
        var unpictured: [String] = []
        var folders: [FolderItem] = []
        var keywords: [KeywordItem] = []
        // Each clip once: what is missing there can be much longer than the entry that says so.
        var listed = Set<String>()
        var deleted: [IdTs] = []
        // A full history does not ask for what would not stay.
        let oldestText = isWhole ? store.limit(image: false) : nil, oldestImage = isWhole ? store.limit(image: true) : nil
        for entry in entries where listed.insert(entry.id.lowercased()).inserted {
            let id = entry.id.lowercased()
            if let sc = store.clip(id) {
                if s.supportsClipReceipts { sendClipReceipt(sc, to: s) }
                if s.supportsPins, let pinned = entry.pinned, let ts = entry.pinTs { applyPin(PinItem(id: id, pinned: pinned, ts: ts), from: s) }
                if let name = entry.folder, let ts = entry.folderTs { folders.append(FolderItem(id: id, name: name, ts: ts)) }
                if let words = entry.words, let ts = entry.wordsTs { keywords.append(KeywordItem(id: id, words: words, ts: ts)) }
                if entry.txt == nil || (entry.txt == false && sc.imageText != "") { unread.append(sc) }
                if entry.ttl != true { untitled.append(sc) }
                if entry.pic != true && sc.linkPicture == true { unpictured.append(id) }
            } else if isWhole, let ts = store.tombstones[id] {
                // It was away for longer than the deletion was listed. One that a clear left does not count for a clip that is pinned there (§12.2).
                if !store.clearTombstones.contains(id) { deleted.append(deletion(of: id, at: ts)) }
            } else if s.requested.contains(id) || s.pendingBlobs[id] != nil {
                // It is on its way.
            } else if wants(entry, now: now, namesImages: s.supportsRules, maxAge: s.maxAge, full: entry.k == "image" ? oldestImage : oldestText) {
                want.append(id)
            }
        }
        for start in stride(from: 0, to: folders.count, by: Self.maxFolderItems) {
            applyFolders(Array(folders[start..<min(start + Self.maxFolderItems, folders.count)]), from: s)
        }
        for start in stride(from: 0, to: keywords.count, by: Self.maxKeywordItems) {
            applyKeywords(Array(keywords[start..<min(start + Self.maxKeywordItems, keywords.count)]), from: s)
        }
        if !deleted.isEmpty { s.sendJSON(DelMsg(items: deleted)) }
        // Texts of images that the other device has not read, or in which it found none (§13.4).
        sendImageTexts(unread, to: s)
        // Titles of links that it does not have (§14.4).
        sendTitles(untitled, to: s)
        // And their pictures (§15.3).
        sendLinkPicturesLater(unpictured, to: s)
        return want
    }

    /// Whether to request an inventory entry this device lacks: not deleted here, within retention and newer than the
    /// clear marker (§12.2) — or pinned, which is requested beyond both (§12.4). `namesImages`: the other device says which
    /// entries are images (§14.1). `full`: the history is full, and what is not newer than this would not stay.
    func wants(_ entry: InvEntry, now: Int64, namesImages: Bool = false, maxAge: Int64 = Wire.maxAge, full: Int64? = nil) -> Bool {
        let id = entry.id.lowercased()
        guard !store.has(id), store.tombstones[id] == nil, dropped[id] != .rule else { return false }
        let order = entry.ageMs.map { now - max(0, min($0, maxAge)) } ?? max(0, min(entry.ts, now))
        let isImage = entry.k == "image"
        if isImage, !gets(.image, device: deviceId, copiedAt: order, slack: Self.ruleSlack) { return false }
        if entry.pinned == true && Wire.isTime(entry.pinTs ?? 0) { return true }
        guard dropped[id] != .age else { return false }
        if let full, order <= full { return false }
        // From an older device any entry can be an image. The longer retention decides, and what turns out to be too old is
        // dropped when it arrives.
        let cutoffs = [isImage, isImage || !namesImages].map { store.cutoff(image: $0, now: now) ?? .min }
        // The age as it is: clamped to 30 days, an older clip would look as if it had just reached them.
        guard entry.ageMs.map({ now - max(0, $0) }) ?? entry.ts >= cutoffs.min()! else { return false }
        if let marker = clearMarker, order <= marker.at { return false }
        return true
    }

    /// Whether a clip that may be stored here is kept: it is younger than the retention (§14.1), and this device's own rule
    /// lets it in, which an older sender does not know (§14.5). One that is not kept is not asked for again.
    func keeps(_ c: Clip, order: Int64, pinned: Bool, now: Int64) -> Bool {
        let why: Dropped
        if !obeysRule(of: deviceId, c, order: order, slack: Self.ruleSlack) { why = .rule }
        else if !(pinned && c.isPinnable), let cutoff = store.cutoff(image: c.isImage, now: now), order <= cutoff { why = .age }
        else { return true }
        if dropped.count >= Self.maxDropped { dropped = [:] }
        dropped[c.id] = why
        return false
    }

    private func handleWant(_ m: WantMsg, from s: PeerSession) {
        let largest = s.supportsFiles ? Self.automaticTransferLimit : Wire.maxCatchUpImage
        sendLater((m.ids ?? []).prefix(2 * Self.maxWanted).map { $0.lowercased() }.filter { id in
            store.clip(id).map { !$0.clip.isImage || ($0.clip.size ?? 0) <= largest } ?? false
        }, then: s.supportsDays ? m.mark : nil, to: s)
    }

    /// Sends stored clips as history, one after another as the network takes them: the pictures of hundreds at once would fill the
    /// memory of a phone. What is left when the session ends goes out with the next inventory. `mark` is sent after the last one (§16.3).
    func sendLater(_ ids: [String], then mark: Int? = nil, to s: PeerSession) {
        let waiting = !s.backlog.isEmpty
        var known = Set(s.backlog)
        s.backlog += ids.map { .clip($0) }.filter { known.insert($0).inserted }.prefix(max(0, Self.maxBacklog - s.backlog.count))
        if let mark, s.backlog.count < 2 * Self.maxBacklog { s.backlog.append(.mark(mark)) }
        if !waiting { sendBacklog(to: s) }
    }

    func sendBacklog(to s: PeerSession) {
        while !s.awaitsPong, let next = s.backlog.first {
            guard s.isMember, !s.conn.isClosed else { s.backlog = []; return }
            guard s.conn.pendingBytes <= Self.maxPendingBytes else {
                queue.asyncAfter(deadline: .now() + 0.05) { [weak self, weak s] in if let s { self?.sendBacklog(to: s) } }
                return
            }
            s.backlog.removeFirst()
            switch next {
            case .mark(let mark): s.sendJSON(WantedMsg(mark: mark))
            case .clip(let id):
                guard let sc = store.clip(id), sc.groupId == store.state.groupId else { continue }
                sendClip(sc.clip, blob: sc.clip.isImage ? store.blobData(id) : nil, live: isJustCopied(id), to: s)
                if s.route == .nearby { s.askForPong() }
            }
        }
    }

    /// Copied here a moment ago, before the other device was connected: the app of an iPhone only connects when it is opened. It belongs on the other
    /// clipboards like any copy.
    private func isJustCopied(_ id: String) -> Bool {
        guard let lastCopy, lastCopy.id == id, lastCopy.at == newestLocalTs else { return false }
        return currentMs() - lastCopy.at < config.liveRetry
    }

    /// `fromInventory`: a pinned clip from before the clear marker stays. Such a tombstone comes from a clear on a device
    /// that had not seen the pin (an older version lists those tombstones to every peer); a deliberate deletion of a
    /// pinned clip reaches the devices that are online as a `del` message (§6.3, §12.2).
    func applyDeletes(_ items: [IdTs], from s: PeerSession?, fromInventory: Bool = false) {
        let marker = fromInventory ? clearMarker : nil, now = currentMs()
        var fresh: [IdTs] = []
        var gone: [String] = []
        var back: [String] = []
        var renewed: [StoredClip] = []
        for it in items where Wire.isTime(it.ts) && FileTransfers.validID(it.id) {
            let id = it.id.lowercased()
            // Taken back (§16.8), also when it was deleted here already: a clipboard can still hold it.
            let isBack = it.back == true && !store.backTombstones.contains(id)
            guard isBack || store.tombstones[id] == nil else { continue }
            if let marker, let sc = store.clip(id), sc.pinned, sc.orderingTs <= marker.at { continue }
            if store.has(id) { gone.append(id) }
            // Deleted there before it was restored here, which was the newer wish: it stays under a new id (§14.7). Only once, or an
            // item could not be deleted on a device with a clock that is behind.
            if s != nil, let sc = store.clip(id), sc.renewed != true, let restored = sc.restoredAt, it.ts < restored,
               let new = store.renew(id, now: now) { renewed.append(new) }
            // Kept for a year from now at the latest.
            let ts = min(it.ts, now)
            if store.tombstones[id] == nil { store.tombstones[id] = ts }
            if isBack {
                store.backTombstones.insert(id)
                back.append(id)
            }
            store.state.pendingPins?[id] = nil
            store.state.pendingFolders?[id] = nil
            store.state.pendingKeywords?[id] = nil
            fresh.append(deletion(of: id, at: ts))
        }
        guard !fresh.isEmpty else { return }
        store.remove(gone)
        store.limitTombstones()
        store.saveSoon()
        // What is forgotten here already is not passed on, or it would travel in circles.
        let kept = fresh.filter { store.tombstones[$0.id] != nil }
        if !kept.isEmpty { for other in online.values where other !== s { other.sendJSON(DelMsg(items: kept)) } }
        if !gone.isEmpty { emit(.clipsDeleted(gone)) }
        if !back.isEmpty { emit(.takenBack(back)) }
        if !renewed.isEmpty {
            emit(.clipsRestored(renewed))
            sendRestored(renewed.filter(\.pinned).map(\.id))
        }
    }

    // MARK: - Members

    private func mergeMembers(_ incoming: [MemberRecord], from source: PeerSession?) {
        var changed: [MemberRecord] = []
        // What the one that sent them has wrong.
        var corrected: [MemberRecord] = []
        var mustLeave = false
        let now = currentMs()
        for var r in incoming where Wire.isTime(r.updatedAt) && FileTransfers.validID(r.id) {
            r.id = r.id.lowercased()
            if r.id == deviceId {
                var own = ownRecord
                if r.removed && r.updatedAt >= own.updatedAt {
                    mustLeave = true
                } else if r.key != nil, r.key != own.key, now - own.updatedAt > Self.correctionPause {
                    // The others know another key of this device, one it had before or one that somebody made up. They only take the right one with a later time (§16.2).
                    own.addedAt = timeOfChange(after: max(own.addedAt, r.addedAt))
                    own.updatedAt = timeOfChange(after: max(own.updatedAt, r.updatedAt))
                    corrected.append(own)
                }
                continue
            }
            if let cur = store.members[r.id] {
                if cur.removed, !r.removed, r.updatedAt > max(now + Self.clocksApart, cur.updatedAt + 1) {
                    // It was removed, and a record says that it was added again long after today. No clock is that wrong, so the removal has to win everywhere (§16.2).
                    var removal = cur
                    removal.updatedAt = timeOfChange(after: r.updatedAt)
                    corrected.append(removal)
                    continue
                }
                // Its key by itself, also from a record that is not newer: older versions leave it out when they pass one on (§16.2).
                var theirs = r
                theirs.key = MemberRecord.key(known: cur, new: r)
                let key = withKey(theirs, known: cur).key
                if r.updatedAt > cur.updatedAt || (r.updatedAt == cur.updatedAt && r.removed && !cur.removed) {
                    r.key = key
                    store.members[r.id] = r
                    changed.append(r)
                } else if key != cur.key {
                    store.members[r.id]?.key = key
                    changed.append(store.members[r.id]!)
                }
            } else if store.members.count < Self.maxMembers {
                store.members[r.id] = r
                changed.append(r)
            }
        }
        for r in corrected { store.members[r.id] = r }
        if !corrected.isEmpty { source?.sendJSON(MembersMsg(members: corrected)) }
        changed += corrected
        for r in changed where r.removed { forgetKeys(of: r.id) }
        if !changed.isEmpty {
            store.saveSoon()
            prunePrevious()
            for r in changed where r.removed {
                if let s = online[r.id] { s.bye("removed") }
            }
            for (pid, s) in online where s !== source && store.members[pid]?.removed != true {
                s.sendJSON(MembersMsg(members: told(changed)))
            }
            emit(.membersChanged(memberList()))
            updateRepair()
            pruneRules()
        }
        if mustLeave { leave(reason: "removed", announce: false) }
    }

    /// `leaving`: the group this device merges out of, kept so that its other members can follow (§5.3). Without it, all
    /// earlier keys are dropped as well.
    private func switchGroup(id: String, key: Data, leaving: PreviousGroup? = nil) {
        let old = store.state.groupId
        try? config.secretStore.save(key, account: "group-key-" + id)
        let known = (store.state.previous ?? []).filter { $0.account != "group-key-" + old }
        // The key of a group this device returns to is its current one again.
        let kept = leaving.map { (known.filter { $0.account != "group-key-" + id } + [$0]).suffix(PreviousGroup.limit) } ?? []
        previousKeys = (previousKeys.filter { $0.account != "group-key-" + old } + [GroupKeys(account: "group-key-" + old, tag: groupTag, auth: authKey)])
            .filter { k in kept.contains { $0.account == k.account } }
        for gone in Set(known.map(\.account) + ["group-key-" + old]) where gone != "group-key-" + id && !kept.contains(where: { $0.account == gone }) {
            config.secretStore.delete(gone)
        }
        store.state.previous = kept.isEmpty ? nil : Array(kept)
        handovers = [:]
        finishedDays = [:]
        store.state.groupId = id
        discardInactiveTransfers()
        store.state.joinedAt = currentMs()
        // History markers, pin changes and repair state belong to the group (PROTOCOL.md §12.2, §12.4, §12.8).
        store.state.clear = nil
        store.state.pendingPins = nil
        store.state.pendingFolders = nil
        store.state.pendingKeywords = nil
        store.state.rekeyedAt = nil
        store.state.sessionAt = nil
        (store.state.paired, store.state.shown, store.state.doubted) = (nil, nil, nil)
        groupKey = key
        groupTag = NCCrypto.groupTag(key)
        authKey = NCCrypto.authKey(key)
        ticket = nil
    }

    private func leave(reason: String, announce: Bool) {
        if announce {
            var me = ownRecord
            me.removed = true
            me.updatedAt = timeOfChange(after: me.updatedAt)
            for s in online.values { s.sendJSON(MembersMsg(members: [me])) }
        }
        for s in sessions where s.isMember { s.bye(reason == "removed" ? "shutdown" : "leaving") }
        online = [:]
        dialing = [:]
        backoff = [:]
        switchGroup(id: newNearclipId(), key: NCCrypto.random(32))
        store.members = [deviceId: newRecord(at: currentMs())]
        store.state.endpoints = [:]
        store.state.lastSeen = [:]
        store.saveSoon()
        refreshAdvertisement()
        emit(.left(reason: reason))
        emit(.membersChanged(memberList()))
        emit(.nearbyChanged(nearbyList()))
        pruneRules()
    }

    // MARK: - Members that have not followed yet (PROTOCOL.md §5.3, §16.2)

    /// Members that have not been seen with the current key and get it when they connect.
    /// Not one whose key is in doubt: it may not have the one any more by which it could.
    var followers: Set<String> { Set((store.state.previous ?? []).flatMap { old in old.waiting.filter { canFollow($0, from: old) && !isDoubted($0) } }) }

    private func canFollow(_ id: String, from old: PreviousGroup) -> Bool { old.waiting.contains(id) && (old.needsProof != true || !keys(of: id).isEmpty) }

    /// Earlier keys `id` may still use, oldest first.
    func handoverKeys(for id: String) -> [GroupKeys] {
        guard let previous = store.state.previous, store.members[id]?.removed == false else { return [] }
        // It keeps coming back with the old key: it cannot take the new group, so stop trying for a while.
        if let h = handovers[id], h.count >= Self.handoverLimit, Date().timeIntervalSince(h.last) < 3600 { return [] }
        return previous.filter { canFollow(id, from: $0) }.compactMap { g in previousKeys.first { $0.account == g.account } }
    }

    /// Advertised with this group's tag, or by a member that can still follow: with the tag of an earlier key, or with any when it can show who it is, because it can have changed
    /// the key itself.
    private func isReachable(_ d: Discovered) -> Bool {
        d.gt == groupTag || handoverKeys(for: d.id).contains { $0.tag == d.gt || !keys(of: d.id).isEmpty }
    }

    /// Gives a member that still uses an earlier key and has shown who it is the current one. It reconnects with that.
    private func handOver(to s: PeerSession, peerId pid: String, keys: GroupKeys, welcome: WelcomeMsg, endpoints: [Endpoint]) {
        // Somebody can have told this device that the member has another key. The one from when they were paired is certain.
        let isShown = self.keys(of: pid).contains(where: s.hasShown)
        // Without the right proof nothing it says counts: the real member is still away.
        guard handoverKeys(for: pid).contains(where: { $0.account == keys.account }), let old = store.state.previous?.first(where: { $0.account == keys.account }),
              isShown || (old.needsProof != true && welcome.gt == nil) else { s.bye("shutdown"); return }
        rememberEndpoints(pid, endpoints)
        if welcome.gt == groupTag {
            // Somebody else has given it the key, and what was seen of it on the network is from before that. With that tag the two would only ever meet like this.
            discovered[pid]?.gt = groupTag
            s.bye("rekey")
            dialMember(peerId: pid, candidates: dialCandidates(for: pid))
            return
        }
        let isMerge = old.id != store.state.groupId
        if let theirs = welcome.gt, isMerge == (welcome.moved == true) ? GroupRules.isGreater(theirs, than: groupTag) : !isMerge {
            // Each side has another key by now. The one of the group that somebody has moved to stays, or else the one with the greater tag.
            awaitKey(s)
            return
        }
        handovers[pid] = ((handovers[pid]?.count ?? 0) + 1, Date())
        // Versions before 1.5 cannot change groups. They follow after an update.
        if welcome.features?.contains(isMerge ? "merge1" : "rekey1") == true {
            s.sendJSON(RekeyMsg(t: isMerge ? "group_merge" : "rekey", previous: keys.tag, groupId: store.state.groupId, key: Base64URL.encode(groupKey), members: members(since: keys)))
        }
        s.bye("rekey")
        backoff[pid] = (next: Date().addingTimeInterval(1), delay: 10)
    }

    /// Who was removed since this was the current key and has not come back with a newer one.
    private func goneSince(_ used: GroupKeys) -> Set<String> {
        guard let previous = store.state.previous, let i = previous.firstIndex(where: { $0.account == used.account }) else { return [] }
        return Set(previous[i...].flatMap { $0.gone ?? [] })
    }

    /// The members as a device hears of them that still has this key. Whoever was removed since is out, also when a record says that it was added again, or when the group this
    /// device has moved to does not know it.
    private func members(since used: GroupKeys) -> [MemberRecord] {
        let gone = goneSince(used), now = currentMs()
        let known = told(memberList()).map { member in
            guard gone.contains(member.id), !member.removed else { return member }
            var out = member
            out.removed = true
            out.updatedAt = timeOfChange(after: member.updatedAt)
            return out
        }
        return known + gone.filter { store.members[$0] == nil }.map { id in
            var out = MemberRecord(id: id, name: "", platform: "", addedAt: now, updatedAt: now)
            out.removed = true
            return out
        }
    }

    /// `id` is connected in the current group: nothing left to hand over.
    private func followed(_ id: String) {
        handovers[id] = nil
        guard store.state.previous?.contains(where: { $0.waiting.contains(id) || $0.gone?.contains(id) == true }) == true else { return }
        for i in store.state.previous!.indices {
            store.state.previous![i].waiting.removeAll { $0 == id }
            store.state.previous![i].gone?.removeAll { $0 == id }
        }
        prunePrevious()
        store.saveSoon()
    }

    /// Drops earlier keys nobody waits for and expired ones. Once a removed device knows one, the others have to show who they are.
    private func prunePrevious() {
        guard let previous = store.state.previous else { return }
        let now = currentMs()
        let kept = previous.compactMap { group -> PreviousGroup? in
            var g = group
            // For good, also when a record brings the device back later.
            g.waiting.removeAll { store.members[$0]?.removed != false }
            let removed = g.members.filter { store.members[$0]?.removed == true && g.gone?.contains($0) != true }
            if !removed.isEmpty { g.gone = (g.gone ?? []) + removed }
            if g.gone?.isEmpty == false { g.needsProof = true }
            return g.waiting.isEmpty || now - g.mergedAt > (g.needsProof == true ? PreviousGroup.lifetimeWithProof : PreviousGroup.lifetime) ? nil : g
        }
        guard kept != previous else { return }
        for g in previous where !kept.contains(where: { $0.account == g.account }) { forgetKey(g) }
        store.state.previous = kept.isEmpty ? nil : kept
        store.saveSoon()
    }

    // MARK: - Pairing

    private func createTicketInternal() -> PairingTicket {
        let secret = NCCrypto.random(16)
        var hosts = LocalAddresses.ipv4()
        // A joiner in the same tailnet can pair from another network (the node also listens on `port`).
        if tailnetStatus.isRunning, let ip = tailnetStatus.ip, !hosts.contains(ip) { hosts.append(ip) }
        let invite = PairingInvite(inviterId: deviceId, name: deviceName, platform: platform,
                                   hosts: hosts, port: port, secret: secret)
        // Time enough to install the app first (§16.9).
        let t = Ticket(secret: secret, expires: Date().addingTimeInterval(1800), failures: 0)
        ticket = t
        let pt = PairingTicket(invite: invite, expiresAt: t.expires)
        emit(.ticket(pt))
        return pt
    }

    func currentTicketSecret() -> Data? {
        guard let t = ticket, t.expires > Date() else { return nil }
        return t.secret
    }

    func ticketDecryptFailed() {
        guard var t = ticket else { return }
        t.failures += 1
        ticket = t.failures >= 10 ? nil : t
    }

    func reserveQrMerge(_ s: PeerSession) -> Bool {
        guard let secret = currentTicketSecret(), secret == s.pairSecret, reserveCodePairing(s) else { return false }
        ticket = nil
        return true
    }

    func reserveCodePairing(_ s: PeerSession) -> Bool {
        let now = Date()
        codeAttempts = codeAttempts.filter { now.timeIntervalSince($0) < 60 }
        if let cur = codeSession, !cur.conn.isClosed { return false }
        guard codeAttempts.count < 10 else { return false }
        codeAttempts.append(now)
        codeSession = s
        return true
    }

    // Offline members still belong to the group. Only a known peer may request a repair.
    private func hasOthers(besides id: String) -> Bool {
        store.members.values.contains { !$0.removed && $0.id != deviceId && $0.id != id }
    }

    /// Active members, this device included. A device that is pairing from another group does not count as one,
    /// whatever an old record here says (§5.3).
    func roster(besides id: String?) -> [MemberRecord] { memberList().filter { !$0.removed && $0.id != id } }

    func pairingStart(with id: String) -> PairingStart {
        let others = hasOthers(besides: id)
        guard let rec = store.members[id], !rec.removed else { return others ? .offer : .join }
        if missedRotation(rec) { return .offer }
        return others ? .ask : .join
    }

    /// Both lists are still what the two people were shown.
    private func rosterMatches(_ s: PeerSession) -> Bool {
        let now = roster(besides: s.peerId)
        return now.count == s.localGroup.count && s.localGroup.allSatisfy { m in now.contains { $0.id == m.id && $0.name == m.name } }
    }

    func validMerge(_ s: PeerSession) -> Bool {
        let ids = s.otherGroup.map(\.id)
        guard s.merging, let pid = s.peerId, rosterMatches(s), ids.contains(pid), !ids.contains(deviceId),
              Set(ids).count == ids.count else { return false }
        return s.otherGroup.allSatisfy { !$0.removed && (s.receivedOffer || $0.historyToken?.isEmpty == false) }
    }

    /// Whether this device can still take the offer it was shown (§5.3).
    private func canAccept(_ s: PeerSession, from pid: String) -> Bool {
        s.merging ? validMerge(s) : s.rejoining || !hasOthers(besides: pid)
    }

    /// Members of this group that cannot be moved right now. They follow when they connect again (§5.3).
    private func waitingMembers(_ s: PeerSession) -> [MemberRecord] {
        s.localGroup.filter { m in
            guard m.id != deviceId else { return false }
            guard let o = online[m.id], !o.conn.isClosed else { return true }
            return !o.supportsMerge
        }
    }

    private func acceptMerge(_ s: PeerSession, _ accept: PairAcceptMsg) {
        // Members in both lists keep the token the initiator's group knows them by.
        let shared = Set(s.otherGroup.map(\.id))
        guard let next = accept.members,
              Set(next.filter { !$0.removed }.map(\.id)) == Set((s.localGroup + s.otherGroup).map(\.id)),
              s.localGroup.allSatisfy({ m in shared.contains(m.id) || next.contains { $0.id == m.id && $0.historyToken == m.historyToken } })
        else { log("merge does not match what was approved"); return }
        let old = store.state.groupId
        installMerge(RekeyMsg(t: "group_merge", previous: groupTag, groupId: accept.group.id,
                              key: accept.group.key, members: next), distribute: true)
        if store.state.groupId != old {
            notePaired([accept.device])
            emit(.paired(groupId: store.state.groupId, peerId: accept.device.id, peerName: accept.device.name, joined: false))
        }
    }

    /// Moves this device into another group: one its user approved, or one a member of its group approved for all of them.
    private func installMerge(_ m: RekeyMsg, distribute: Bool) {
        guard m.groupId != store.state.groupId, UUID(uuidString: m.groupId) != nil,
              let key = Base64URL.decode(m.key), key.count == 32,
              m.members.count <= Self.maxMembers, Set(m.members.map(\.id)).count == m.members.count,
              m.members.contains(where: { $0.id == deviceId && !$0.removed }) else { return }
        let old = roster(besides: nil)
        let now = currentMs()
        var next = Dictionary(uniqueKeysWithValues: m.members.map { ($0.id, fromList($0)) })
        let gone = old.map(\.id).filter { next[$0]?.removed == true }, state = store.state
        for var r in old where next[r.id] == nil {
            if gone.isEmpty || state.paired?[r.id] != nil {
                // Added to the old group while the approving device was away: they come along, for new copies only. Once somebody was removed, the ones that were not added here
                // can be made up (§16.2).
                r.historyToken = newNearclipId()
                r.addedAt = now
                r.updatedAt = timeOfChange(after: r.updatedAt)
                if !gone.isEmpty { r.key = keyWhenPaired(r.id) }
                next[r.id] = r
            }
        }
        let left = groupTag
        switchGroup(id: m.groupId, key: key,
                    leaving: PreviousGroup(id: store.state.groupId, mergedAt: now, members: old.map(\.id),
                                           waiting: old.map(\.id).filter { $0 != deviceId && next[$0]?.removed == false }, needsProof: gone.isEmpty ? nil : true, gone: gone.isEmpty ? nil : gone))
        store.members = next
        // They are who they were in the old group.
        func stays(_ id: String) -> Bool { next[id]?.removed == false }
        store.state.paired = state.paired?.filter { stays($0.key) }
        store.state.shown = state.shown?.filter { stays($0.key) && next[$0.key]?.key == $0.value }
        store.state.doubted = state.doubted?.filter { stays($0.key) }
        ensureOwnRecord()
        prunePrevious()
        store.saveNow()
        if distribute {
            var news = m
            (news.previous, news.members) = (left, told(m.members))
            for r in old where r.id != deviceId { if let s = online[r.id], s.supportsMerge, isWhoItSays(s) { s.sendJSON(news) } }
        }
        for s in sessions where s.isMember { s.retired = true; s.bye("rekey") }
        dialing = [:]
        backoff = [:]
        refreshAdvertisement()
        emit(.membersChanged(memberList()))
        emit(.nearbyChanged(nearbyList()))
        pruneRules()
    }

    public func confirmOffer(code: String) {
        queue.async {
            guard self.joining, let s = self.joinSession, s.phase == .confirmOffer, s.sas == code,
                  !s.conn.isClosed else { return }
            guard s.offeredGroup == self.store.state.groupId, self.rosterMatches(s), !s.merging || self.validMerge(s) else {
                s.fail(.remote("group_changed"))
                return
            }
            s.onPairResult = nil
            self.joining = false
            self.joinSession = nil
            self.inviterAccept(s)
        }
    }

    func inviterPrompt(_ s: PeerSession) {
        guard codeSession === s, let pid = s.peerId else { s.close(); return }
        if s.receivedOffer && (joining || !canAccept(s, from: pid)) {
            s.sendJSON(ErrorMsg(code: joining ? "busy" : "group_changed"), thenClose: true)
            return
        }
        let rec = s.peerRecord
        let name = (rec?.name).flatMap { $0.isEmpty ? nil : $0 } ?? s.peerName ?? ""
        let pf = (rec?.platform).flatMap { $0.isEmpty ? nil : $0 } ?? s.peerPlatform ?? ""
        emit(.pairPrompt(PairPrompt(peerId: pid, name: s.merging ? s.mergeNames : name, platform: pf, code: s.sas ?? "", merge: s.merging,
                                    waiting: s.merging ? waitingMembers(s).map(\.name) : [])))
    }

    func inviterAccept(_ s: PeerSession) {
        guard let pid = s.peerId, var rec = s.peerRecord else { s.close(); return }
        let now = currentMs()
        rec.id = pid
        // Later than any pairing before, so that everybody takes the key it has now (§16.2).
        rec.addedAt = timeOfChange(after: store.members[pid]?.addedAt)
        rec.updatedAt = timeOfChange(after: store.members[pid]?.updatedAt)
        rec.removed = false
        var added = [rec]
        if s.merging {
            for var m in s.otherGroup where m.id != pid {
                let known = store.members[m.id]
                if let known, !known.removed {
                    // Listed in both groups. The device may be in this one, so the token it uses here stays.
                    let key = MemberRecord.key(known: known, new: m)
                    m = m.updatedAt > known.updatedAt ? m : known
                    m.key = key
                    m.historyToken = known.historyToken
                    m.addedAt = known.addedAt
                } else {
                    m.addedAt = max(now, timeOfChange(after: known?.addedAt))
                    m.updatedAt = max(m.updatedAt, timeOfChange(after: known?.updatedAt))
                }
                added.append(m)
            }
        }
        for m in added {
            store.members[m.id] = m
            if m.id == pid || store.state.shown?[m.id] != m.key { store.state.shown?[m.id] = nil }
        }
        notePaired(added.filter { $0.id == pid || !isDoubted($0.id) })
        // Whoever was removed before is a member again.
        for i in (store.state.previous ?? []).indices { store.state.previous![i].gone?.removeAll { id in added.contains { $0.id == id } } }
        let accept = PairAcceptMsg(group: GroupWire(id: store.state.groupId, key: Base64URL.encode(groupKey)),
                                   device: ownRecord, members: told(memberList()))
        s.sendJSON(accept, thenClose: true)
        if s.mode == .pairQR && s.offeredGroup == nil { ticket = nil }
        if codeSession === s { codeSession = nil }
        store.saveSoon()
        for (opid, o) in online where opid != pid { o.sendJSON(MembersMsg(members: told(added))) }
        emit(.membersChanged(memberList()))
        if s.offeredGroup != nil, let ep = s.dialedEndpoint { store.state.endpoints[pid] = [ep] }
        emit(.paired(groupId: store.state.groupId, peerId: pid, peerName: rec.name, joined: s.offeredGroup != nil))
        if s.offeredGroup != nil { dialNow(pid) }
    }

    /// Dials a member whose address was just learned. An attempt at an old address may still be waiting for its timeout.
    func dialNow(_ pid: String) {
        for s in sessions where s.role == .client && s.mode == .member && s.expectedPeerId == pid && !s.isMember { s.close() }
        dialing[pid] = nil
        backoff[pid] = nil
        dialMember(peerId: pid, candidates: dialCandidates(for: pid))
    }

    func joinerGotCode(_ s: PeerSession) {
        emit(.pairCode(code: s.sas ?? "", peerName: s.merging ? s.mergeNames : s.peerName ?? "", confirmOffer: s.phase == .confirmOffer, merge: s.merging))
    }

    private func joinInternal(_ invite: PairingInvite, includeHistory: Bool) {
        guard !joining else { emit(.pairFailed(reason: "busy")); return }
        guard invite.inviterId != deviceId else { emit(.pairFailed(reason: "self")); return }
        var targets: [DialCandidate] = []
        if let d = discovered[invite.inviterId] {
            targets.append(DialCandidate(endpoint: d.endpoint, address: nil, proxyRequest: nil, delay: 0, route: .lan))
        }
        var eps = invite.hosts.map { Endpoint(h: $0, p: Int(invite.port)) }
        if tailnetStatus.isRunning {
            let id8 = String(invite.inviterId.replacingOccurrences(of: "-", with: "").prefix(8))
            for p in tailnetStatus.peers where p.idPrefix == id8 { eps.append(Endpoint(h: p.ip, p: Int(invite.port))) }
        }
        targets += candidates(for: eps)
        guard !targets.isEmpty else { emit(.pairFailed(reason: "unreachable")); return }
        joining = true
        attemptJoin(mode: .pairQR, secret: invite.secret, targets: targets, includeHistory: includeHistory)
    }

    private func startCodeJoin(_ targets: [DialCandidate], includeHistory: Bool) {
        guard !joining else { emit(.pairFailed(reason: "busy")); return }
        joining = true
        attemptJoin(mode: .pairCode, secret: nil, targets: targets, includeHistory: includeHistory)
    }

    /// Races all targets (PROTOCOL.md §4.5); the first that opens carries the pairing.
    private func attemptJoin(mode: PeerSession.Mode, secret: Data?, targets: [DialCandidate], includeHistory: Bool) {
        guard joining else { return }
        let conn = FramedConnection(candidates: targets, queue: queue)
        let s = PeerSession(role: .client, mode: mode, connection: conn, node: self)
        s.pairSecret = secret
        s.historyToken = includeHistory ? nil : newNearclipId()
        s.onPairResult = { [weak self, weak s] result in
            guard let self else { return }
            switch result {
            case .success(let accept):
                self.completeJoin(accept, via: s)
            case .failure(let error):
                self.joining = false
                let reachedInviter = s?.gotPeerHello ?? false
                let reason: String
                if error == .timeout {
                    reason = "timeout"
                } else if !reachedInviter && error.code == "io" {
                    reason = "unreachable"
                } else if mode == .pairQR && s?.offeredGroup == nil && error.code == "io" {
                    // A QR inviter silently closes on an expired, used or wrong ticket.
                    reason = "no_ticket"
                } else if s?.offeredGroup != nil && s?.peerRecord == nil && error.code == "io" {
                    reason = "invite_here"
                } else {
                    reason = error.code
                }
                self.emit(.pairFailed(reason: reason))
            }
        }
        joinSession = s
        sessions.insert(s)
        s.start()
    }

    private func completeJoin(_ accept: PairAcceptMsg, via s: PeerSession?) {
        joining = false
        guard accept.group.id.count == 36, UUID(uuidString: accept.group.id) != nil,
              let key = Base64URL.decode(accept.group.key), key.count == 32 else {
            emit(.pairFailed(reason: "protocol"))
            return
        }
        let inviter = accept.device.id.lowercased()
        // Only 1.5.0 accepts a request that would cut off this device's others; newer versions turn it into an offer (§5.3).
        if accept.group.id.lowercased() != store.state.groupId && hasOthers(besides: inviter) {
            emit(.pairFailed(reason: "group_conflict"))
            return
        }
        for o in sessions where o.isMember { o.bye("leaving") }
        online = [:]
        dialing = [:]
        backoff = [:]
        switchGroup(id: accept.group.id.lowercased(), key: key)
        var members: [String: MemberRecord] = [:]
        for var r in (accept.members ?? []).prefix(Self.maxMembers) + [accept.device] {
            r.id = r.id.lowercased()
            if let cur = members[r.id], cur.updatedAt > r.updatedAt { continue }
            members[r.id] = r
        }
        var me = members[deviceId] ?? ownRecord
        me.name = deviceName
        me.platform = platform
        me.model = config.model
        me.app = config.appVersion
        me.key = identityKey
        me.removed = false
        me.historyToken = s?.historyToken
        me.updatedAt = timeOfChange(after: me.updatedAt)
        members[deviceId] = me
        store.members = members
        notePaired(members[inviter].map { [$0] } ?? [])
        store.state.endpoints = [:]
        if let a = s?.dialedEndpoint { store.state.endpoints[inviter] = [a] }
        store.saveSoon()
        refreshAdvertisement()
        emit(.membersChanged(memberList()))
        emit(.nearbyChanged(nearbyList()))
        pruneRules()
        emit(.paired(groupId: store.state.groupId, peerId: inviter, peerName: accept.device.name, joined: s?.receivedOffer != true))
        dialMember(peerId: inviter, candidates: dialCandidates(for: inviter))
        for d in discovered.values where d.gt == groupTag && d.id != inviter { considerDial(d) }
    }
}

