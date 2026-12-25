import Foundation
import LocalAuthentication
import NearclipKit
import Network
import Observation
import SwiftUI
import UniformTypeIdentifiers

enum JoinState: Equatable {
    case idle
    case reviewLink(link: String, name: String)
    case connecting(String)
    case confirm(code: String, peer: String)
    case confirmOffer(code: String, peer: String, merge: Bool)
    case success(name: String, peerID: String)
    case failed(String)

    var isBusy: Bool {
        switch self {
        case .connecting, .confirm, .confirmOffer: return true
        default: return false
        }
    }
}

struct Notice: Identifiable, Equatable {
    enum Tone { case info, success, warning }
    let id = UUID()
    var text: String
    var symbol: String
    var tone: Tone = .info
}

@MainActor
protocol ClipboardWriter: AnyObject {
    /// Writes a clip to the system clipboard, marked so Nearclip does not pick it up again. False when nothing was
    /// written because the clipboard already holds the same content. `always` writes it anyway: the user chose it, and
    /// the same text can be there with or without its formats.
    @discardableResult func write(_ clip: Clip, blob: Data?, always: Bool) -> Bool
    /// Whether the clipboard still holds what Nearclip last read from it or wrote to it.
    var isKnown: Bool { get }
    /// Leaves nothing on it, after something was taken back (DESIGN.md §11.11).
    func clear()
}

/// What was on the clipboard until a clip from another device took its place (DESIGN.md §8.3).
struct ReplacedClip: Equatable {
    /// The history item that was there, and the one that took its place.
    var earlier: String
    var by: String
    /// Name of the device the new one came from.
    var device: String
}

/// The UI-facing state of the engine. Shared by the macOS and iOS apps.
@MainActor
@Observable
final class AppModel {
    @ObservationIgnored var onPolicyChanged: (() -> Void)?
    @ObservationIgnored let node: NearclipNode
    let settings: AppSettings
    @ObservationIgnored weak var clipboard: ClipboardWriter?
    /// A live clip from another device was written to the system clipboard.
    @ObservationIgnored var onReceive: ((StoredClip) -> Void)?
    @ObservationIgnored var onPairPrompt: ((PairPrompt) -> Void)?
    /// Something was sent or received (status-icon pulse).
    @ObservationIgnored var onActivity: (() -> Void)?
    /// The live image shown as "Receiving…" changed (nil: none). See `shownTransfer`.
    @ObservationIgnored var onShownTransfer: ((IncomingTransfer?) -> Void)?
    /// A shown transfer arrived but was not copied to the clipboard (auto-copy off, or an older clip).
    @ObservationIgnored var onReceivedQuietly: ((StoredClip) -> Void)?
    /// A shown transfer ended without the image (the sender cancelling it is not reported).
    @ObservationIgnored var onTransferFailed: ((IncomingTransfer) -> Void)?
    /// A verification code from another device's messages (PROTOCOL.md §6.7), to offer with "Copy it?". Codes are never
    /// copied on their own.
    @ObservationIgnored var onCode: ((StoredClip) -> Void)?
    /// Every file of a batch copied on another computer arrived and should go to the clipboard (PROTOCOL.md §12.7).
    @ObservationIgnored var onFileBatch: ((FileBatch) -> Void)?
    /// Opens a link another device sent (PROTOCOL.md §13.2); false when the system could not.
    @ObservationIgnored var openLink: ((URL) async -> Bool)?
    /// A link another device sent was opened: the link and the sending device.
    @ObservationIgnored var onLinkOpened: ((URL, String) -> Void)?
    /// iOS shows notices as its own toast.
    @ObservationIgnored var onNotice: ((Notice) -> Void)?
    @ObservationIgnored private var offeredCodes = Set<String>()

    private(set) var deviceId: String
    private(set) var deviceName: String
    private(set) var platform: String
    private(set) var members: [MemberRecord] = [] { didSet { itemsChanged() } }
    private(set) var online: Set<String> = []
    private(set) var lastSeen: [String: Int64] = [:]
    @ObservationIgnored private var groupId = ""
    private(set) var history: [StoredClip] = [] { didSet { itemsChanged() } }
    /// Goes up with everything the lists of items depend on.
    private(set) var version = 0
    @ObservationIgnored private var overview: Overview?
    @ObservationIgnored let finder = HistoryFinder()
    private(set) var fileTransfers: [FileTransfer] = []
    private(set) var nearby: [NearbyDevice] = []
    private(set) var port: UInt16 = 0
    private(set) var addresses: [String] = []
    /// Route of every connected device (same network / remote).
    private(set) var routes: [String: PeerRoute] = [:]
    /// Battery levels of connected devices (PROTOCOL.md §13.3).
    private(set) var batteries: [String: BatteryStatus] = [:]
    /// The embedded Tailscale node (remote connection).
    private(set) var tailnet: TailnetStatus = .off
    /// Devices that need pairing again (PROTOCOL.md §12.8): id → `rekey` or `mismatch`.
    private(set) var repair: [String: String] = [:]
    /// What devices get (PROTOCOL.md §14.5): id → rule, for the ones that have one.
    private(set) var rules: [String: DeviceRule] = [:]
    /// Folders that fill themselves (PROTOCOL.md §16.4), the first ones first.
    private(set) var autoFolders: [AutoFolder] = []
    /// It joined its devices without their earlier history, which it can still get (DESIGN.md §11.3).
    private(set) var lacksHistory = false
    /// The history of other devices while it comes in, and for a moment that all of it is here.
    private(set) var historyProgress: HistoryProgress?
    private(set) var isHistoryHere = false
    @ObservationIgnored private var catchingUp = CatchingUp()
    /// Received files and images in history on this device (§12.9); refreshed by `refreshStorage()`.
    private(set) var storage: StorageUsage?
    @ObservationIgnored private var storageTask: Task<Void, Never>?
    /// Sensitive items the user chose to show (DESIGN.md §7.1).
    private(set) var revealed = Set<String>() { didSet { itemsChanged() } }
    /// App lock (DESIGN.md §7.3): history, settings and toast contents stay hidden until the user unlocks.
    private(set) var locked = false
    private(set) var unlocking = false
    @ObservationIgnored private var hiddenSince: Date?
    @ObservationIgnored private var shownSurfaces = 0
    /// Waiting for the Tailscale sign-in page (button pressed, page opened).
    private(set) var tailnetSigningIn = false
    /// iOS shows this sign-in page in an in-app Safari sheet; cleared once the node runs.
    var tailnetLoginURL: URL?
    /// macOS opens sign-in pages in the default browser.
    @ObservationIgnored var onOpenTailnetLogin: ((URL) -> Void)?
    private(set) var ticket: PairingTicket?
    var pairPrompt: PairPrompt?
    var joinState: JoinState = .idle
    private enum PairAttempt {
        case link(String, Bool)
        case nearby(NearbyDevice, Bool)
        case address(String, UInt16, Bool)
    }
    @ObservationIgnored private var pairAttempt: PairAttempt?
    var notice: Notice?
    /// A live image on its way from another device (PROTOCOL.md §6.6): the newest transfer still running 0.3 s after it
    /// started, so quick ones go straight to "Copied from …".
    private(set) var shownTransfer: IncomingTransfer?
    @ObservationIgnored private var transfers: [String: IncomingTransfer] = [:]
    @ObservationIgnored private var transferOrder: [String] = []
    @ObservationIgnored private var visibleTransfers = Set<String>()
    /// What the newest clip from another device replaced here, while it can be put back (DESIGN.md §8.3).
    private(set) var replaced: ReplacedClip?
    @ObservationIgnored private var replacedTask: Task<Void, Never>?
    /// The history item this device's clipboard holds, as far as Nearclip knows.
    @ObservationIgnored private var onClipboard: String?
    /// What was sent last as a copy from here.
    @ObservationIgnored private(set) var lastSent: String?
    @ObservationIgnored private var pauseTask: Task<Void, Never>?
    @ObservationIgnored private(set) lazy var imageReader = ImageReader(model: self)
    @ObservationIgnored private lazy var previewReader = LinkPreviewReader(model: self)
    /// Where received files go (DESIGN.md §9.13).
    let filesFolder: ReceivedFilesFolder
    /// Members that are close but share no network (DESIGN.md §11.12).
    let nearbyDevices: NearbyDevices
    /// What a section of Settings has opened on top of it.
    var settingsDialog: SettingsDialog?
    @ObservationIgnored private let network = NWPathMonitor()
    /// The filters by device and date (DESIGN.md §9.4).
    var scope = HistoryScope()
    /// What was deleted a moment ago and can still be taken back (DESIGN.md §9.9). It is hidden everywhere already.
    private(set) var pendingDeletion: PendingDeletion? { didSet { itemsChanged() } }
    @ObservationIgnored private var deletionTask: Task<Void, Never>?
    /// Name of a device that just joined through this one (inviter side).
    var justJoined: String?
    @ObservationIgnored private var ticketDemand = 0
    @ObservationIgnored private var noticeTask: Task<Void, Never>?
    /// Newest clip time written to (or copied from) this device's clipboard.
    @ObservationIgnored var lastAppliedTs: Int64 = Int64(UserDefaults.standard.double(forKey: "clipboardOrderingTs")) {
        didSet { UserDefaults.standard.set(Double(lastAppliedTs), forKey: "clipboardOrderingTs") }
    }
    /// When files last went to the other computers from here or came onto this clipboard from them (PROTOCOL.md §12.7).
    /// Copied files are not history clips, so after them the newest clip is no longer what the clipboards hold.
    @ObservationIgnored private var lastFilesAt: Int64 = 0
    @ObservationIgnored private var catchUpDeadline: Date?
    @ObservationIgnored private var catchUpCandidate: StoredClip?
    @ObservationIgnored private var catchUpTask: Task<Void, Never>?

    init(node: NearclipNode, settings: AppSettings) {
        self.node = node
        self.settings = settings
        filesFolder = ReceivedFilesFolder(node: node, settings: settings)
        nearbyDevices = NearbyDevices(node: node)
        let snap = node.snapshot()
        deviceId = snap.deviceId
        deviceName = snap.deviceName
        platform = snap.platform
        apply(snap)
        ClipFacts.shared.prepare(history)
        fileTransfers = node.fileTransferList()
        locked = settings.appLock
        node.eventQueue = .main
        node.onEvent = { [weak self] event in
            MainActor.assumeIsolated { self?.handle(event) }
        }
    }

    func start(pausedForBackground: Bool = false) {
        node.setRetention(textDays: settings.retentionText, imageDays: settings.retentionImages)
        checkPause()
        node.setPaused(settings.paused || pausedForBackground)
        node.setRemoteEnabled(settings.remoteEnabled)
        node.setSyncImages(settings.syncImages)
        node.setAutoReceiveCopiedFiles(settings.receiveCopiedFiles)
        node.setOpensLinks(settings.openLinks)
        node.setRemovesPhotoLocation(settings.removePhotoLocation)
        node.setReadsImageText(settings.searchImages)
        node.setAutoReceive(wifi: settings.receiveWifi, mobile: settings.receiveMobile)
        // Mobile data and hotspots: files wait for Wi-Fi there (PROTOCOL.md §14.6).
        network.pathUpdateHandler = { [node] path in node.setMetered(path.isExpensive) }
        network.start(queue: .global(qos: .utility))
        node.start()
        nearbyDevices.run(settings.nearby && !pausedForBackground)
        filesFolder.update(fileTransfers)
    }

    func refresh() {
        apply(node.snapshot())
        fileTransfers = node.fileTransferList()
        filesFolder.tryAgain(fileTransfers)
    }

    func send(_ item: ClipItem, to peer: String) {
        let clip = filled(item.clip.clip)
        guard !clip.isCode else { return }
        if let text = clip.text { _ = sendText(text, to: peer) }
        else if let blob = node.blobData(for: clip.id) {
            _ = sendImage(blob, mime: clip.mime ?? "image/png", width: clip.w, height: clip.h, to: peer)
        }
    }

    @discardableResult
    func sendText(_ text: String, to peer: String) -> Bool {
        guard canTarget(peer),
              node.sendText(cleaned(text) ?? text, recipients: [peer], requestReceipt: true, detectSensitive: settings.detectSensitive) != nil else { return false }
        show(String(localized: "Queued for \(deviceName(peer))"), symbol: "paperplane")
        return true
    }

    @discardableResult
    func sendImage(_ data: Data, mime: String, width: Int?, height: Int?, to peer: String) -> Bool {
        guard canTarget(peer), settings.syncImages, node.policy(for: peer).images else { return false }
        if data.count > NearclipNode.automaticTransferLimit {
            queueLargeImage(data, mime: mime, target: peer)
        } else {
            guard node.sendImage(data, mime: mime, width: width, height: height, recipients: [peer], requestReceipt: true) != nil else { return false }
            show(String(localized: "Queued for \(deviceName(peer))"), symbol: "paperplane")
        }
        return true
    }

    func receiptStatus(_ sc: StoredClip, peer: String) -> String {
        let name = deviceName(peer)
        if sc.delivered == true { return String(localized: "Received by \(name)") }
        // The recipient's own settings kept it out (PROTOCOL.md §12.3).
        switch sc.refused {
        case "policy"?: return String(localized: "Not received · \(name) turned off receiving from this device")
        case "images"?: return String(localized: "Not received · Image sync is off on \(name)")
        case .some: return String(localized: "Not received by \(name)")
        case nil: break
        }
        if online.contains(peer), node.supportsClipReceipts(peer) == false {
            return String(localized: "Delivery status unavailable for \(name)")
        }
        return String(localized: "Waiting for \(name)")
    }

    func canRetryClip(_ sc: StoredClip, peer: String) -> Bool {
        sc.delivered != true && !settings.paused && online.contains(peer) && node.supportsClipReceipts(peer) == true
    }

    func retryClip(_ sc: StoredClip) {
        if !node.retryClip(sc.id) {
            show(String(localized: "Couldn’t retry the send."), symbol: "exclamationmark.circle", tone: .warning)
        }
    }

    private func canTarget(_ peer: String) -> Bool {
        guard !settings.paused, otherMembers.contains(where: { $0.id == peer }), node.policy(for: peer).send else { return false }
        if online.contains(peer), !node.supportsTargeting(peer) {
            show(String(localized: "Update Nearclip on the other device."), symbol: "exclamationmark.circle", tone: .warning)
            return false
        }
        return true
    }

    private func queueLargeImage(_ image: Data, mime: String, target: String? = nil) {
        let node = node
        // By hand it goes there whatever the rule of the device says; a copy keeps to it (PROTOCOL.md §14.5).
        let peers = otherMembers.filter {
            (target == nil || $0.id == target) && node.policy(for: $0.id).send && node.policy(for: $0.id).images
                && (target != nil || node.gets(.image, device: $0.id))
        }.map(\.id)
        let name = mime == "image/jpeg" ? "Nearclip.jpg" : "Nearclip.png"
        Task {
            let count = await Task.detached(priority: .utility) {
                peers.filter { (try? node.queueFile(image, name: name, to: $0)) != nil }.count
            }.value
            if count == 0 { show(String(localized: "Couldn’t queue the image. Check Transfers and your devices."), symbol: "exclamationmark.circle", tone: .warning) }
            else { show(String(localized: "Image queued. Accept it on the other device."), symbol: "arrow.left.arrow.right") }
        }
    }

    private func apply(_ snap: NodeSnapshot) {
        deviceName = snap.deviceName
        members = snap.members
        online = snap.online
        lastSeen = snap.lastSeen
        groupId = snap.groupId
        history = snap.history
        nearby = snap.nearby
        port = snap.port
        addresses = snap.addresses
        routes = snap.routes
        batteries = snap.batteries
        tailnet = snap.tailnet
        repair = snap.repair
        rules = snap.rules
        autoFolders = snap.autoFolders
        lacksHistory = snap.lacksHistory
    }

    // MARK: - Derived

    var me: MemberRecord? { members.first { $0.id == deviceId } }
    var otherMembers: [MemberRecord] { members.filter { !$0.removed && $0.id != deviceId } }
    var connectedMembers: [MemberRecord] { otherMembers.filter { online.contains($0.id) } }
    var connectedCount: Int { connectedMembers.count }
    func isOnline(_ id: String) -> Bool { online.contains(id) }
    func route(_ id: String) -> PeerRoute? { online.contains(id) ? routes[id] : nil }

    /// "Connected · Same network" / "Connected · Remote" (DESIGN.md §4.7).
    func connectionText(_ id: String) -> String {
        guard isOnline(id) else { return Format.lastSeen(lastSeen[id]) }
        switch route(id) {
        case .remote: return String(localized: "Connected · Remote")
        case .lan: return String(localized: "Connected · Same network")
        case .nearby: return String(localized: "Connected · Bluetooth")
        case nil: return String(localized: "Connected")
        }
    }

    /// Remote connection is off and a device is out of reach: suggest turning it on.
    var suggestsRemote: Bool {
        node.isTailnetAvailable && !settings.remoteEnabled && otherMembers.contains { !online.contains($0.id) }
    }

    var thisDeviceLabel: String {
        switch platform {
        case "mac": return String(localized: "This Mac")
        case "ios": return (me?.model ?? "").hasPrefix("iPad") ? String(localized: "This iPad") : String(localized: "This iPhone")
        default: return String(localized: "This device")
        }
    }

    var statusLine: String {
        if settings.paused { return pausedText }
        let n = connectedCount
        if otherMembers.isEmpty { return String(localized: "No other devices yet") }
        if n == 0 { return String(localized: "Waiting for your devices") }
        return n == 1 ? String(localized: "Connected to 1 device") : String(localized: "Connected to \(n) devices")
    }

    func sourceName(_ sc: StoredClip) -> String {
        if sc.clip.src == deviceId { return thisDeviceLabel }
        if let m = members.first(where: { $0.id == sc.clip.src }), !m.name.isEmpty { return m.name }
        return sc.srcName ?? String(localized: "Another device")
    }

    func sourceSymbol(_ sc: StoredClip) -> String {
        if sc.clip.src == deviceId { return DeviceStyle.symbol(platform: platform, model: me?.model) }
        let m = members.first { $0.id == sc.clip.src }
        return DeviceStyle.symbol(platform: m?.platform ?? sc.srcPlatform ?? "", model: m?.model)
    }

    /// Name and symbol of the device an image is coming from.
    func deviceName(_ id: String) -> String {
        if let m = members.first(where: { $0.id == id }), !m.name.isEmpty { return m.name }
        return String(localized: "Another device")
    }

    func deviceSymbol(_ id: String) -> String {
        let m = members.first { $0.id == id }
        return DeviceStyle.symbol(platform: m?.platform ?? "", model: m?.model)
    }

    /// The items of a filter. Of a search the ones that fit, the best ones first (PROTOCOL.md §15.4).
    func items(filter: HistoryFilter, query: String) -> [ClipItem] {
        finder.items(HistoryFinder.Question(filter: filter, query: query, scope: scope), of: self)
    }

    var sourceNames: SourceNames {
        let names = members.filter { !$0.name.isEmpty }.map { ($0.id, $0.name) }
        return SourceNames(own: thisDeviceLabel, ownId: deviceId, members: Dictionary(names) { first, _ in first })
    }

    /// The line of an image's recognized text with the first word of a search that is in it (DESIGN.md §8.6).
    func foundInImage(_ item: ClipItem, query: String) -> String? {
        guard settings.searchImages, let text = item.clip.imageText, let found = HistorySearch(query).found(in: text) else { return nil }
        return Format.excerpt(found.text, around: found.range)
    }

    /// What the history comes down to. It is worked out when somebody asks for it after a change, and not for each of a hundred changes in a row.
    private struct Overview {
        /// One row per content.
        var items: [ClipItem]
        /// The folders with pinned items by name, and how many each one has.
        var folders: [String]
        var counts: [String: Int]
        /// When the next verification code or sensitive text is over.
        var firstEnd: Int64?
    }

    private func itemsChanged() {
        version += 1
        overview = nil
    }

    private var current: Overview {
        _ = version
        if let overview { return overview }
        var made = Overview(items: rows(), folders: [], counts: [:])
        for item in made.items {
            if let folder = item.folder { made.counts[folder, default: 0] += 1 }
            if let end = item.clip.end { made.firstEnd = min(end, made.firstEnd ?? end) }
        }
        made.folders = made.counts.keys.sorted { $0.localizedStandardCompare($1) == .orderedAscending }
        overview = made
        return made
    }

    var items: [ClipItem] { current.items }
    var firstEnd: Int64? { current.firstEnd }

    /// One row per content: its newest copy, with the ids of all of them. With filters the newest copy that fits, so that the
    /// row says what was asked for.
    func rows(in scope: HistoryScope? = nil) -> [ClipItem] {
        var index: [Int: Int] = [:]
        var out: [ClipItem] = []
        var fits: [Bool] = []
        /// When the keywords of each row were changed. The latest change of all copies counts.
        var changed: [Int64] = []
        out.reserveCapacity(history.count)
        index.reserveCapacity(history.count)
        for sc in history where pendingDeletion?.clips.contains(sc.id) != true {
            let receiptPeer = sc.groupId == groupId && sc.clip.receipt == true && sc.clip.src == deviceId
                ? sc.clip.recipients?.first : nil
            let folder = sc.pinned && sc.folder != pendingDeletion?.folder ? sc.folder : nil
            if let i = index[sc.contentId] {
                out[i].ids.append(sc.id)
                if let receiptPeer, out[i].receipts[receiptPeer] == nil { out[i].receipts[receiptPeer] = sc }
                if sc.pinned { out[i].pinned = true }
                if out[i].folder == nil { out[i].folder = folder }
                if let ts = sc.keywordsTs, ts > changed[i] { (out[i].keywords, changed[i]) = (sc.keywords ?? [], ts) }
                if !fits[i], scope?.contains(sc) == true {
                    out[i].clip = sc
                    fits[i] = true
                }
                continue
            }
            index[sc.contentId] = out.count
            out.append(ClipItem(clip: sc, ids: [sc.id], pinned: sc.pinned, folder: folder, keywords: sc.keywords ?? [], receipts: receiptPeer.map { [$0: sc] } ?? [:]))
            fits.append(scope?.contains(sc) ?? true)
            changed.append(sc.keywordsTs ?? 0)
        }
        guard scope != nil else { return out }
        return zip(out, fits).filter(\.1).map(\.0).sorted { $0.clip.orderingTs > $1.clip.orderingTs }
    }

    // MARK: - Clip actions

    /// Writes a history item to this device’s clipboard.
    func copy(_ item: ClipItem) {
        guard !item.clip.isExpired(at: nowMs()) else { return }
        if item.clip.clip.isCode { copyCode(item.clip) } else { put(item.clip) }
    }

    /// Writes a clip of the history to this device's clipboard only, a snippet with its tokens filled in.
    @discardableResult
    private func put(_ sc: StoredClip) -> Bool {
        let blob = sc.clip.isImage ? node.blobData(for: sc.id) : nil
        if sc.clip.isImage && blob == nil { return false }
        clipboard?.write(filled(node.complete(sc)), blob: blob, always: true)
        noteOwnWrite(sc.id)
        return true
    }

    /// The user put something on this clipboard from Nearclip: `id` when it is an item of the history.
    private func noteOwnWrite(_ id: String?) {
        lastAppliedTs = nowMs()
        node.noteClipboardWritten()
        noteClipboard(id)
    }

    /// The user's own copy is on the clipboard now: nothing is left to put back.
    private func noteClipboard(_ id: String?) {
        onClipboard = id
        replaced = nil
    }

    /// Something was copied on this device.
    /// Returns false when it was not sent because it is the newest clip already (see `isNewest`).
    @discardableResult
    func localCopy(text: String, html: String? = nil, rtf: Data? = nil, app: String? = nil, requestReceipt: Bool = false) -> Bool {
        noteClipboard(nil)
        guard !settings.paused else { return true }
        // A cleaned link goes without its formats, which still carry the original (PROTOCOL.md §13.7).
        let clean = cleaned(text)
        guard !isNewest(ContentKey.text(clean ?? text)) else {
            noteClipboard(history.first?.id)
            return false
        }
        if let sc = node.sendText(clean ?? text, requestReceipt: requestReceipt, html: clean == nil ? html : nil, rtf: clean == nil ? rtf : nil,
                                  detectSensitive: settings.detectSensitive, app: app) {
            lastAppliedTs = max(lastAppliedTs, sc.orderingTs)
            lastSent = sc.id
            noteClipboard(sc.id)
            onActivity?()
        }
        return true
    }

    func localCopy(image: Data, mime: String, width: Int?, height: Int?) {
        localCopy(image: image, mime: mime, width: width, height: height, announced: nil)
    }

    /// `announced`: from `announceImage()`, called before the image was encoded.
    /// Returns false when it was not sent because it is the newest clip already (see `isNewest`).
    @discardableResult
    func localCopy(image: Data, mime: String, width: Int?, height: Int?, announced: String?, app: String? = nil, requestReceipt: Bool = false) -> Bool {
        noteClipboard(nil)
        guard !settings.paused, settings.syncImages else {
            if let announced { node.cancelImage(announced) }
            return true
        }
        // Compared and sent without the place a photo was taken (PROTOCOL.md §13.5).
        let image = settings.removePhotoLocation ? ImageLocation.removed(from: image) : image
        guard !isNewest(image: image) else {
            noteClipboard(history.first?.id)
            if let announced { node.cancelImage(announced) }
            return false
        }
        if image.count > NearclipNode.automaticTransferLimit {
            cancelImage(announced)
            queueLargeImage(image, mime: mime)
            return true
        }
        if let sc = node.sendImage(image, mime: mime, width: width, height: height, id: announced, requestReceipt: requestReceipt, app: app) {
            lastAppliedTs = max(lastAppliedTs, sc.orderingTs)
            lastSent = sc.id
            noteClipboard(sc.id)
            onActivity?()
        }
        return true
    }

    /// The same content as the newest clip in history, if that one is recent: it is on the other devices already, so
    /// copying it again here (or another sync app putting it back) is not a new clip (DESIGN.md §4.3). What came back from a
    /// backup is only here.
    func isNewest(_ key: String) -> Bool {
        guard let newest = history.first, newest.restoredAt == nil, nowMs() - newest.receivedAt < 600_000, lastFilesAt < newest.receivedAt else { return false }
        return ContentKey.of(newest.clip) == key
    }

    /// A file batch was put on this device's clipboard: copying the newest clip again sends it again.
    func noteFilesOnClipboard() {
        lastFilesAt = nowMs()
        noteClipboard(nil)
    }

    /// `isNewest` for an image file (hashed only when the newest clip is an image of the same size).
    func isNewest(image: Data) -> Bool {
        guard let newest = history.first, newest.clip.isImage, newest.clip.size == image.count else { return false }
        return isNewest(ContentKey.file(image))
    }

    /// An image was just copied here and is about to be encoded: lets the other devices show it arriving right away
    /// (PROTOCOL.md §6.6). Pass the id to `localCopy(image:…announced:)` or `cancelImage`.
    func announceImage() -> String? {
        noteClipboard(nil)
        guard !settings.paused, settings.syncImages, connectedCount > 0 else { return nil }
        return node.announceImage()
    }

    func cancelImage(_ id: String?) {
        if let id { node.cancelImage(id) }
    }

    /// Mobile "copy the newest clip when Nearclip opens": for a short window after the app becomes active, the newest
    /// clip that arrives through catch-up (from another device, at most 10 minutes old) goes to the clipboard.
    func armCopyNewest(window: TimeInterval = 12) {
        guard settings.copyLatestOnOpen else { return }
        catchUpDeadline = Date().addingTimeInterval(window)
        catchUpCandidate = nil
        // A clip that arrived while we were away may already be in history (e.g. received just before backgrounding).
        if let newest = history.first(where: { $0.clip.src != deviceId }) { considerCatchUp(newest) }
    }

    private func considerCatchUp(_ sc: StoredClip) {
        // Snippets are never written to another device's clipboard (PROTOCOL.md §12.4).
        guard let deadline = catchUpDeadline, Date() < deadline, settings.copyLatestOnOpen, !settings.paused, !sc.clip.isCode,
              !sc.clip.isSnippet, sc.restoredAt == nil, !sc.isExpired(at: nowMs()),
              sc.clip.src != deviceId, sc.orderingTs > lastAppliedTs, nowMs() - sc.orderingTs < 600_000,
              !(sc.clip.isImage && !settings.syncImages) else { return }
        if let c = catchUpCandidate, c.orderingTs >= sc.orderingTs { return }
        catchUpCandidate = sc
        catchUpTask?.cancel()
        catchUpTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(700))
            guard !Task.isCancelled, let self, let c = self.catchUpCandidate, c.orderingTs > self.lastAppliedTs, !self.settings.paused else { return }
            let blob = c.clip.isImage ? self.node.blobData(for: c.id) : nil
            if c.clip.isImage && blob == nil { return }
            let written = self.apply(c, blob: blob)
            self.lastAppliedTs = c.orderingTs
            self.node.noteClipboardWritten()
            if written { self.onReceive?(c) }
        }
    }

    /// Writes a clip from another device to the clipboard and remembers what it replaced. False when it was there already.
    private func apply(_ sc: StoredClip, blob: Data?) -> Bool {
        let earlier = clipboard?.isKnown == true ? onClipboard : nil
        let written = clipboard?.write(node.complete(sc), blob: blob, always: false) ?? true
        onClipboard = sc.id
        guard written else { return false }
        replacedTask?.cancel()
        guard let earlier, earlier != sc.id, let before = history.first(where: { $0.id == earlier }),
              !before.clip.isCode, !before.isExpired(at: nowMs()) else {
            replaced = nil
            return true
        }
        replaced = ReplacedClip(earlier: earlier, by: sc.id, device: sourceName(sc))
        replacedTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(120))
            guard !Task.isCancelled else { return }
            self?.replaced = nil
        }
        return true
    }

    /// "Undo": puts back what a clip from another device replaced, on this device only.
    @discardableResult
    func undoReplaced() -> Bool {
        guard let earlier = replaced?.earlier, let sc = history.first(where: { $0.id == earlier }), !sc.isExpired(at: nowMs()) else {
            replaced = nil
            return false
        }
        return put(sc)
    }

    // MARK: - Taking back (DESIGN.md §11.11)

    /// The copies of an item from the last hour, wherever they were made.
    func recentCopies(of item: ClipItem) -> [String] {
        let since = nowMs() - 3_600_000, ids = Set(item.ids)
        return history.prefix { $0.orderingTs > since }.map(\.id).filter(ids.contains)
    }

    /// Deletes what was copied a moment ago on all devices and takes it off their clipboards.
    func takeBack(_ item: ClipItem) { takeBack(ids: recentCopies(of: item)) }

    func takeBack(ids: [String]) {
        guard !ids.isEmpty else { return }
        node.takeBack(ids: ids)
        let old = otherMembers.filter(\.isOlder).map(\.name)
        show(old.isEmpty ? String(localized: "Taken back, from the clipboards too")
            : String(localized: "Taken back. \(old.formatted(.list(type: .and))) may still have it on the clipboard."),
             symbol: "arrow.uturn.backward.circle.fill", tone: old.isEmpty ? .success : .warning)
    }

    /// Something was taken back, here or elsewhere. When the clipboard still holds it, what was there before comes back, or nothing stays there.
    private func tookBack(_ ids: Set<String>) {
        guard let held = onClipboard, ids.contains(held) else { return }
        guard clipboard?.isKnown == true else { return }
        if replaced?.by == held, undoReplaced() { return }
        clipboard?.clear()
        noteClipboard(nil)
    }

    func togglePin(_ item: ClipItem) {
        guard item.clip.clip.isPinnable else { return }
        for id in item.ids { node.setPinned(!item.pinned, id: id) }
    }

    // MARK: - Verification codes (PROTOCOL.md §6.7)

    /// Offers a code from another device: when it arrives, or later (catch-up) while it can still be used.
    func offerCode(_ sc: StoredClip, live: Bool) {
        guard sc.clip.isCode, !sc.clip.isExpired(), sc.clip.src != deviceId, !settings.paused else { return }
        guard live || nowMs() - sc.clip.ts < 180_000 else { return }
        guard offeredCodes.insert(sc.id).inserted else { return }
        onCode?(sc)
    }

    /// "Copy" on a code offer: to this device's clipboard only.
    func copyCode(_ sc: StoredClip) {
        guard !sc.clip.isExpired() else { return }
        clipboard?.write(sc.clip, blob: nil, always: true)
        noteOwnWrite(sc.id)
    }

    func clearHistory() { node.clearHistory() }

    // MARK: - Deleting (DESIGN.md §9.9)

    /// How long a deletion can be taken back, in seconds.
    static let undoTime: TimeInterval = 5

    /// Hides the items at once and deletes them on every device when nobody has taken it back.
    func deleteWithUndo(_ items: [ClipItem]) {
        guard !items.isEmpty else { return }
        begin(PendingDeletion(clips: Set(items.flatMap(\.ids)), count: items.count))
    }

    /// Its items stay pinned, without a folder.
    func deleteFolder(_ name: String) { begin(PendingDeletion(folder: name)) }

    private func begin(_ deletion: PendingDeletion) {
        commitDeletion()
        pendingDeletion = deletion
        deletionTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(Self.undoTime))
            guard !Task.isCancelled else { return }
            self?.commitDeletion()
        }
    }

    func undoDeletion() {
        deletionTask?.cancel()
        pendingDeletion = nil
    }

    /// Carries out the deletion: when its time is over, before another one, and when the app quits or leaves the screen.
    func commitDeletion() {
        guard let deletion = pendingDeletion else { return }
        deletionTask?.cancel()
        // Gone here before the engine says so, or the rows would come back for a moment.
        if let folder = deletion.folder {
            let ids = clips(in: folder)
            node.setFolder(ids, "")
            for i in history.indices where history[i].folder == folder { history[i].folder = nil }
            settings.closedFolders.remove(folder)
        } else {
            node.delete(ids: Array(deletion.clips))
            history.removeAll { deletion.clips.contains($0.id) }
        }
        pendingDeletion = nil
    }

    // MARK: - Folders (PROTOCOL.md §14.3, DESIGN.md §9.5)

    /// The folders with pinned items, sorted by name.
    var folders: [String] { current.folders }
    func count(in folder: String) -> Int { current.counts[folder] ?? 0 }

    /// Also the ones that are not pinned at the moment: pinned again, they return to it.
    private func clips(in folder: String) -> [String] { history.filter { $0.folder == folder }.map(\.id) }

    /// Puts items into a folder, or out of theirs with an empty name, and pins what is not pinned yet.
    func move(_ items: [ClipItem], to name: String) {
        if pendingDeletion?.folder != nil { commitDeletion() }
        let name = GroupRules.folderName(name), items = items.filter(\.clip.clip.isPinnable)
        if !folders.contains(name) { settings.closedFolders.remove(name) }
        node.setFolder(items.flatMap(\.ids), name)
        for item in items where !item.pinned { togglePin(item) }
    }

    func renameFolder(_ old: String, to name: String) {
        let name = GroupRules.folderName(name)
        guard !name.isEmpty, name != old else { return }
        if pendingDeletion?.folder != nil { commitDeletion() }
        node.setFolder(clips(in: old), name)
        if settings.closedFolders.remove(old) != nil, !folders.contains(name) { settings.closedFolders.insert(name) }
    }

    func isOpen(_ folder: String) -> Bool { !settings.closedFolders.contains(folder) }

    func setOpen(_ folder: String, _ open: Bool) {
        if open { settings.closedFolders.remove(folder) } else { settings.closedFolders.insert(folder) }
    }

    /// A folder that comes into being through a rule is closed at first (DESIGN.md §11.4).
    private func take(_ rules: [AutoFolder]) {
        let known = Set(folders + autoFolders.map(\.folder))
        settings.closedFolders.formUnion(Set(rules.map(\.folder)).subtracting(known))
        autoFolders = rules
    }

    // MARK: - The whole history (PROTOCOL.md §16.3, DESIGN.md §11.3)

    /// What other devices have from before this one was added.
    func getWholeHistory() {
        guard !connectedMembers.isEmpty else {
            show(String(localized: "Connect one of your other devices first."), symbol: "wifi.slash", tone: .warning)
            return
        }
        guard node.getWholeHistory() else {
            show(String(localized: "Update Nearclip on the other device."), symbol: "exclamationmark.circle", tone: .warning)
            return
        }
        lacksHistory = false
        catchingUp.isWanted = true
    }

    /// How far each device is with what it sends.
    private struct CatchingUp {
        var devices: [String: HistoryProgress] = [:]
        var since = Date()
        /// The user asked for it. Otherwise it only shows when it takes a moment.
        var isWanted = false
        var hide: Task<Void, Never>?
    }

    private func noteProgress(_ progress: HistoryProgress?, from device: String) {
        if catchingUp.devices.isEmpty { catchingUp.since = Date() }
        catchingUp.devices[device] = progress
        let all = catchingUp.devices.values
        guard !all.isEmpty, catchingUp.isWanted || Date().timeIntervalSince(catchingUp.since) > 1 else {
            // Known a moment longer for what comes next.
            if all.isEmpty, historyProgress != nil { catchingUp.isWanted = true }
            historyProgress = nil
            return
        }
        isHistoryHere = false
        historyProgress = HistoryProgress(received: all.reduce(0) { $0 + $1.received }, total: all.reduce(0) { $0 + $1.total })
    }

    private func caughtUp() {
        guard catchingUp.devices.isEmpty, catchingUp.isWanted else { return }
        catchingUp.isWanted = false
        isHistoryHere = true
        catchingUp.hide?.cancel()
        catchingUp.hide = Task { [weak self] in
            try? await Task.sleep(for: .seconds(5))
            guard !Task.isCancelled else { return }
            self?.isHistoryHere = false
        }
    }

    // MARK: - Snippets (PROTOCOL.md §12.4)

    @discardableResult
    func saveSnippet(_ text: String, folder: String = "", keywords: [String] = []) -> Bool {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !t.isEmpty else { return false }
        return node.saveSnippet(t, folder: folder, keywords: keywords) != nil
    }

    /// Editing saves a new snippet and deletes the old one. `folder`: where it goes, empty for none. `keywords`: all of them.
    @discardableResult
    func editSnippet(_ item: ClipItem, text: String, folder: String, keywords: [String]) -> Bool {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !t.isEmpty, item.clip.clip.isSnippet else { return false }
        if t == item.clip.clip.text {
            node.setFolder(item.ids, folder)
            node.setKeywords(item.ids, keywords)
            return true
        }
        return node.replaceSnippet(item.clip.id, with: t, folder: folder, keywords: keywords) != nil
    }

    /// Words the search finds an item by, whatever is in it (DESIGN.md §10.1). It gets pinned with them.
    func setKeywords(_ item: ClipItem, _ words: [String]) { node.setKeywords(item.ids, words) }

    // MARK: - Sensitive items (PROTOCOL.md §12.6, DESIGN.md §7.1)

    func isMasked(_ item: ClipItem) -> Bool { item.clip.clip.isSensitive && !revealed.contains(item.id) }

    func setRevealed(_ item: ClipItem, _ shown: Bool) {
        if shown { revealed.insert(item.id) } else { revealed.remove(item.id) }
    }

    /// The masked title: "Card number •••• 4242", "API key or token", …
    nonisolated static func maskedTitle(_ clip: Clip) -> String {
        switch clip.sensitive {
        case "card"?:
            let digits = clip.text.flatMap { SensitiveText.cardNumber(in: $0) } ?? String((clip.text ?? "").filter { ("0"..."9").contains($0) })
            return String(localized: "Card number •••• \(String(digits.suffix(4)))")
        case "token"?: return String(localized: "API key or token")
        case "privatekey"?: return String(localized: "Private key")
        case "rrn"?: return String(localized: "Registration number")
        default: return String(localized: "Sensitive info")
        }
    }

    /// "Deleted in 7 min" under a sensitive item.
    static func deletionText(_ sc: StoredClip, now: Int64 = nowMs()) -> String? {
        guard let deadline = sc.sensitiveDeadline else { return nil }
        let left = deadline - now
        if left < 60_000 { return String(localized: "Deleted in under a minute") }
        return String(localized: "Deleted in \((left + 59_999) / 60_000) min")
    }

    // MARK: - App lock (DESIGN.md §7.3)

    /// Whether this device can ask for biometrics or its passcode/password.
    var lockAvailable: Bool { LAContext().canEvaluatePolicy(.deviceOwnerAuthentication, error: nil) }

    /// The App lock setting's explanation, written out per method so every language can use its own grammar.
    func lockExplanation(available: Bool) -> String {
        #if os(macOS)
        return available ? String(localized: "Ask for Touch ID or your password before showing history.")
            : String(localized: "Set up Touch ID or a password first.")
        #else
        let context = LAContext()
        _ = context.canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: nil)
        if context.biometryType == .touchID {
            return available ? String(localized: "Ask for Touch ID or your passcode before showing history.")
                : String(localized: "Set up Touch ID or a passcode first.")
        }
        return available ? String(localized: "Ask for Face ID or your passcode before showing history.")
            : String(localized: "Set up Face ID or a passcode first.")
        #endif
    }

    func setAppLock(_ on: Bool) {
        settings.appLock = on
        if !on { locked = false }
        hiddenSince = nil
    }

    /// A locked surface went away (panel or window closed, app in the background). "Lock after" counts from the moment
    /// the last one is gone.
    func noteHidden() {
        shownSurfaces = max(0, shownSurfaces - 1)
        if shownSurfaces == 0 && hiddenSince == nil { hiddenSince = Date() }
    }

    /// Whether a surface that shows now would be locked.
    var isLockedNow: Bool { locked || (shownSurfaces == 0 && lockIsDue) }

    private var lockIsDue: Bool {
        guard settings.appLock, let since = hiddenSince else { return false }
        return Date().timeIntervalSince(since) >= Double(settings.lockAfter)
    }

    /// A locked surface is about to show: it is locked when App lock is on and the "Lock after" time has passed; then
    /// the system asks for Touch ID, Face ID or the password at once.
    func noteShown() {
        if shownSurfaces == 0 {
            if !settings.appLock {
                locked = false
            } else if lockIsDue {
                locked = true
            }
            hiddenSince = nil
        }
        shownSurfaces += 1
        if locked { unlock() }
    }

    func unlock() {
        guard locked, !unlocking else { return }
        let context = LAContext()
        guard context.canEvaluatePolicy(.deviceOwnerAuthentication, error: nil) else {
            // Nothing to ask for any more (passcode removed): the lock cannot be opened otherwise.
            locked = false
            return
        }
        unlocking = true
        context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: String(localized: "Unlock Nearclip")) { [weak self] ok, _ in
            Task { @MainActor in
                guard let self else { return }
                self.unlocking = false
                if ok {
                    self.locked = false
                    self.hiddenSince = nil
                }
            }
        }
    }

    /// Asks once more before all of the history goes into a file or comes out of one (DESIGN.md §9.11). True without App lock.
    func confirmOwner() async -> Bool {
        let context = LAContext()
        guard settings.appLock, context.canEvaluatePolicy(.deviceOwnerAuthentication, error: nil) else { return true }
        let confirmed = (try? await context.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: String(localized: "Unlock Nearclip"))) ?? false
        if confirmed { locked = false }
        return confirmed
    }

    // MARK: - Copy text (DESIGN.md §7.1)

    /// Recognizes the text in an image item on this device; nil when it could not be read.
    func recognizeText(_ item: ClipItem) async -> [String]? {
        guard item.clip.clip.isImage, let data = node.blobData(for: item.clip.id) else { return nil }
        return await Task.detached(priority: .userInitiated) { Picture.load(data).flatMap(TextRecognition.lines) }.value
    }

    /// Writes text to this device's clipboard only, marked as Nearclip's own write so it is not sent.
    func copyHere(_ text: String) {
        let clip = Clip(id: newNearclipId(), ts: nowMs(), src: deviceId, kind: "text", text: text)
        clipboard?.write(clip, blob: nil, always: true)
        noteOwnWrite(nil)
    }

    /// "Copy text" on an image: "Reading text…", then "Copied 3 lines" or "No text found" in place. \`done\` gets the
    /// result line for surfaces without a notice banner.
    func copyText(from item: ClipItem, done: ((String, Bool) -> Void)? = nil) {
        let reading = String(localized: "Reading text…")
        if let done { done(reading, true) } else { show(reading, symbol: "text.viewfinder") }
        Task {
            let lines = await recognizeText(item) ?? []
            let result: String
            if lines.isEmpty {
                result = String(localized: "No text found")
            } else {
                copyHere(lines.joined(separator: "\n"))
                result = lines.count == 1 ? String(localized: "Copied 1 line") : String(localized: "Copied \(lines.count) lines")
            }
            if let done { done(result, !lines.isEmpty) } else {
                show(result, symbol: lines.isEmpty ? "text.viewfinder" : "checkmark.circle.fill", tone: lines.isEmpty ? .warning : .success)
            }
        }
    }

    // MARK: - Drag and drop (DESIGN.md §7.1)

    /// An item dragged out of history into another app: its text, or the image as a file.
    func dragProvider(_ item: ClipItem) -> NSItemProvider {
        let clip = filled(item.clip.clip)
        if let text = clip.text { return NSItemProvider(object: text as NSString) }
        let jpeg = clip.mime == "image/jpeg"
        let provider = NSItemProvider()
        provider.suggestedName = "Nearclip"
        let node = node, id = clip.id
        provider.registerFileRepresentation(forTypeIdentifier: (jpeg ? UTType.jpeg : .png).identifier, fileOptions: [], visibility: .all) { done in
            let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-drag/" + UUID().uuidString, isDirectory: true)
            guard let data = node.blobData(for: id),
                  (try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)) != nil else {
                done(nil, false, CocoaError(.fileReadNoSuchFile))
                return nil
            }
            let url = folder.appendingPathComponent(jpeg ? "Nearclip.jpg" : "Nearclip.png")
            do {
                try data.write(to: url)
                done(url, false, nil)
            } catch {
                done(nil, false, error)
            }
            return nil
        }
        return provider
    }

    // MARK: - Copied files (PROTOCOL.md §12.7)

    /// Dropped on the history: sent like a new copy (DESIGN.md §7.1). Files go as a copied batch from a computer; a
    /// phone passes them to `chooseDevices`, which sends them to the devices the user picks.
    func send(_ dropped: Dropped, chooseDevices: (([URL]) -> Void)? = nil) {
        keepingClipboard {
            switch dropped {
            case .text(let text):
                localCopy(text: text)
            case .image(let data, let mime, let width, let height):
                localCopy(image: data, mime: mime, width: width, height: height)
            case .files(let urls):
                if let chooseDevices { chooseDevices(urls) } else { sendCopiedFiles(urls) }
            }
        }
    }

    /// Sends something like a copy that is not on this clipboard: dropped here, or handed over by a Shortcut.
    func keepingClipboard<T>(_ send: () -> T) -> T {
        let held = (onClipboard, replaced)
        defer { (onClipboard, replaced) = held }
        return send()
    }

    /// Files copied or dropped here: one batch to the connected computers (folders go as `<name>.zip`).
    func sendCopiedFiles(_ urls: [URL]) {
        noteClipboard(nil)
        guard !settings.paused, settings.sendCopiedFiles, !urls.isEmpty else { return }
        let node = node
        Task {
            let sent: Bool? = await Task.detached(priority: .userInitiated) {
                let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-copied-" + UUID().uuidString, isDirectory: true)
                defer { try? FileManager.default.removeItem(at: scratch) }
                guard let files = try? CopiedFiles.prepare(urls, in: scratch) else { return false }
                guard (try? node.offerCopiedFiles(files)) != nil else { return nil }
                return true
            }.value
            switch sent {
            case true?:
                lastFilesAt = nowMs()
                onActivity?()
            case nil: show(String(localized: "Too large to sync"), symbol: "exclamationmark.triangle.fill", tone: .warning)
            default: break
            }
        }
    }

    /// Files dropped on a phone go to the devices the user picks as ordinary transfers (DESIGN.md §7.1). Returns how
    /// many transfers were queued.
    func sendFiles(_ urls: [URL], to peers: [String]) async -> Int {
        let node = node
        let targets = peers.filter { canTarget($0) }
        guard !targets.isEmpty, !urls.isEmpty else { return 0 }
        return await Task.detached(priority: .userInitiated) {
            let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-drop-" + UUID().uuidString, isDirectory: true)
            defer { try? FileManager.default.removeItem(at: scratch) }
            let files = (try? CopiedFiles.prepare(urls, in: scratch, limit: false)) ?? []
            var count = 0
            for peer in targets {
                for file in files where (try? node.queueFile(file, to: peer)) != nil { count += 1 }
            }
            // Copies of dropped data are staged now; the originals stay where they were.
            for url in urls where url.path.hasPrefix(Dropped.scratch.path) {
                try? FileManager.default.removeItem(at: url.deletingLastPathComponent())
            }
            return count
        }.value
    }

    func acceptBatch(_ batch: String) -> Bool {
        let answers = node.acceptBatch(batch)
        fileTransfers = node.fileTransferList()
        return !answers.isEmpty && answers.allSatisfy(\.accepted)
    }

    func declineBatch(_ batch: String) {
        node.declineBatch(batch)
        fileTransfers = node.fileTransferList()
    }

    // MARK: - Storage (PROTOCOL.md §12.9)

    func refreshStorage() {
        storageTask?.cancel()
        storageTask = Task { [weak self, node] in
            let usage = await Task.detached(priority: .userInitiated) { node.storageUsage() }.value
            if !Task.isCancelled { self?.storage = usage }
        }
    }

    func deleteAllReceivedFiles() {
        node.deleteAllReceivedFiles()
        fileTransfers = node.fileTransferList()
        refreshStorage()
    }

    // MARK: - Widgets (DESIGN.md §7.4)

    /// The newest items a widget may show, never sensitive items or codes, and whether App lock is on.
    func recentForWidget(limit: Int = 3) -> RecentFeed {
        let now = nowMs()
        let recent = items.lazy
            .filter { !$0.clip.clip.isCode && !$0.clip.clip.isSensitive && !$0.clip.isExpired(at: now) }
            .prefix(max(0, limit))
            .map { item in
                RecentItem(id: item.id, kind: item.clip.clip.kind,
                           preview: item.clip.clip.text.map { Format.preview($0, maxLines: 2) },
                           source: self.sourceName(item.clip), time: item.clip.orderingTs)
            }
        return RecentFeed(items: Array(recent), appLock: settings.appLock)
    }

    // MARK: - Devices & settings

    func rename(_ name: String) {
        let t = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !t.isEmpty, t != deviceName else { return }
        deviceName = t
        node.rename(t)
    }

    func remove(_ member: MemberRecord) { node.removeMember(member.id) }
    func leaveGroup() { node.leaveGroup() }

    /// `seconds`: resumes by itself after that time (DESIGN.md §8.4); nil pauses until the user resumes.
    func setPaused(_ paused: Bool, for seconds: TimeInterval? = nil) {
        settings.pausedUntil = paused ? seconds.map { (Date().timeIntervalSince1970 + $0) * 1000 } ?? 0 : 0
        settings.paused = paused
        node.setPaused(paused)
        if paused { online = []; routes = [:]; batteries = [:] }
        watchPause()
    }

    /// When a timed pause ends.
    var pauseEnd: Date? {
        settings.paused && settings.pausedUntil > 0 ? Date(timeIntervalSince1970: settings.pausedUntil / 1000) : nil
    }

    /// "Paused · resumes at 5:30 PM" or "Syncing paused".
    var pausedText: String {
        guard let end = pauseEnd else { return String(localized: "Syncing paused") }
        return String(localized: "Paused · resumes at \(end.formatted(date: .omitted, time: .shortened))")
    }

    /// Resumes when a timed pause is over. Also called at launch, on wake and when the app opens.
    func checkPause() {
        if let end = pauseEnd, end <= Date() { setPaused(false) } else { watchPause() }
    }

    private func watchPause() {
        pauseTask?.cancel()
        guard let end = pauseEnd else { return }
        pauseTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(0, end.timeIntervalSinceNow) + 0.2))
            guard !Task.isCancelled else { return }
            self?.checkPause()
        }
    }

    /// Days to keep texts with links, and images; 0 for ever (DESIGN.md §9.10).
    func setRetention(text: Int? = nil, images: Int? = nil) {
        if let text { settings.retentionText = text }
        if let images { settings.retentionImages = images }
        node.setRetention(textDays: settings.retentionText, imageDays: settings.retentionImages)
    }

    /// The largest files taken without asking, on an ordinary connection and over mobile data (DESIGN.md §9.14).
    func setReceiveLimits(wifi: Int64?, mobile: Int64?) {
        settings.receiveWifi = wifi
        settings.receiveMobile = mobile
        node.setAutoReceive(wifi: wifi, mobile: mobile)
    }

    /// What a device gets (PROTOCOL.md §14.5), this one included.
    func rule(for device: String) -> DeviceRule { rules[device] ?? DeviceRule() }

    func setRule(_ rule: DeviceRule, for device: String) {
        // Shown at once: the engine answers a moment later.
        rules[device] = rule.isEmpty ? nil : rule
        node.setRule(rule, for: device)
    }

    /// "Sync images": off also refuses images other devices send (PROTOCOL.md §12.3).
    func setSyncImages(_ on: Bool) {
        settings.syncImages = on
        node.setSyncImages(on)
    }

    func setReceiveCopiedFiles(_ on: Bool) {
        settings.receiveCopiedFiles = on
        node.setAutoReceiveCopiedFiles(on)
    }

    func setOpenLinks(_ on: Bool) {
        settings.openLinks = on
        node.setOpensLinks(on)
    }

    func setRemovePhotoLocation(_ on: Bool) {
        settings.removePhotoLocation = on
        node.setRemovesPhotoLocation(on)
    }

    /// Off also deletes what was recognized on this device (DESIGN.md §8.6).
    func setSearchImages(_ on: Bool) {
        settings.searchImages = on
        node.setReadsImageText(on)
        refresh()
        imageReader.update()
    }

    /// "Reconnect needed" and why (DESIGN.md §7.2).
    func repairDetail(_ id: String) -> String? {
        switch repair[id] {
        case "rekey"?: return String(localized: "It was off when the security key changed. Pair it again.")
        case "mismatch"?: return String(localized: "It uses a different security key. Pair it again.")
        default: return nil
        }
    }

    // MARK: - Remote connection (embedded Tailscale)

    var remoteAvailable: Bool { node.isTailnetAvailable }

    /// "Nearby over Bluetooth" (DESIGN.md §11.12).
    func setNearby(_ on: Bool) {
        settings.nearby = on
        nearbyDevices.run(on)
    }

    func setRemoteEnabled(_ on: Bool) {
        settings.remoteEnabled = on
        node.setRemoteEnabled(on)
        if !on {
            tailnet = .off
            tailnetSigningIn = false
            tailnetLoginURL = nil
        }
    }

    /// Opens Tailscale's sign-in page (asks the node for one first when needed).
    func signInToTailscale() {
        if let s = tailnet.authURL, let url = URL(string: s) {
            openTailnetLogin(url)
            return
        }
        tailnetSigningIn = true
        node.tailnetLogin { [weak self] st in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.tailnet = st
                if let s = st.authURL, let url = URL(string: s) {
                    self.openTailnetLogin(url)
                } else {
                    self.tailnetSigningIn = false
                }
            }
        }
    }

    private func openTailnetLogin(_ url: URL) {
        tailnetSigningIn = true
        if let open = onOpenTailnetLogin { open(url) } else { tailnetLoginURL = url }
    }

    func signOutOfTailscale() {
        tailnetSigningIn = false
        node.tailnetLogout()
    }

    /// Restarts the node after an error.
    func retryRemote() {
        node.setRemoteEnabled(false)
        node.setRemoteEnabled(true)
    }

    // MARK: - Pairing

    /// Call while an Add-device surface is visible: keeps a fresh QR ticket and advertises pairing mode.
    func beginAddDevice() {
        ticketDemand += 1
        node.setPairingMode(true)
        if ticket == nil || ticket!.expiresAt < Date().addingTimeInterval(30) { requestTicket() }
    }

    func endAddDevice() {
        ticketDemand = max(0, ticketDemand - 1)
        guard ticketDemand == 0 else { return }
        node.setPairingMode(false)
        node.cancelTicket()
        ticket = nil
    }

    private func requestTicket() {
        guard port > 0 else { return }
        ticket = node.createTicket()
    }

    func reviewPairingLink(_ link: String) {
        guard !joinState.isBusy else { return }
        guard let invite = PairingInvite(uri: link) else { joinState = .failed("bad_uri"); return }
        joinState = .reviewLink(link: link, name: invite.name)
    }

    @discardableResult
    func join(link: String, includeHistory: Bool = false) -> Bool {
        pairAttempt = nil
        guard let invite = PairingInvite(uri: link) else { return false }
        pairAttempt = .link(link, includeHistory)
        joinState = .connecting(invite.name)
        node.join(invite: invite, includeHistory: includeHistory)
        return true
    }

    func pair(with device: NearbyDevice, includeHistory: Bool = false) {
        pairAttempt = .nearby(device, includeHistory)
        joinState = .connecting(device.name)
        node.pairWithCode(nearbyId: device.id, includeHistory: includeHistory)
    }

    func pair(host: String, port: UInt16, includeHistory: Bool = false) {
        pairAttempt = .address(host, port, includeHistory)
        joinState = .connecting(host)
        node.pairWithCode(host: host, port: port, includeHistory: includeHistory)
    }

    func connect(host: String, port: UInt16) { node.connect(host: host, port: port) }

    func confirmOffer(_ code: String) { node.confirmOffer(code: code) }

    func cancelJoin() {
        node.cancelJoin()
        dismissPairing()
    }

    func dismissPairing() {
        pairAttempt = nil
        joinState = .idle
    }

    var canRetryPairing: Bool {
        guard case .failed(let reason) = joinState, pairAttempt != nil else { return false }
        return ["busy", "timeout", "unreachable", "io"].contains(reason)
    }

    var canPairByAddressAfterFailure: Bool {
        guard case .failed(let reason) = joinState, ["unreachable", "io"].contains(reason) else { return false }
        if case .address? = pairAttempt { return false }
        return true
    }

    func retryPairing() {
        guard canRetryPairing else { return }
        switch pairAttempt {
        case .link(let url, let includeHistory):
            if !join(link: url, includeHistory: includeHistory) { joinState = .failed("bad_uri") }
        case .nearby(let device, let includeHistory):
            pair(with: nearby.first { $0.id == device.id } ?? device, includeHistory: includeHistory)
        case .address(let host, let port, let includeHistory):
            pair(host: host, port: port, includeHistory: includeHistory)
        case nil: break
        }
    }

    func sendPairingTest(to peerID: String) async -> Bool {
        guard !settings.paused else { return false }
        let deadline = ContinuousClock.now + .seconds(4)
        while !isOnline(peerID) && ContinuousClock.now < deadline && !settings.paused {
            do { try await Task.sleep(for: .milliseconds(150)) } catch { return false }
        }
        guard !Task.isCancelled, !settings.paused,
              let sent = node.sendPairingTest(String(localized: "Hello from Nearclip! This is a test clip."), to: peerID) else { return false }
        lastAppliedTs = max(lastAppliedTs, sent.orderingTs)
        onActivity?()
        return true
    }

    func answerPrompt(_ accept: Bool) {
        node.answerPairPrompt(accept: accept)
        if !accept { pairPrompt = nil }
    }

    static func failureText(_ reason: String) -> String {
        switch reason {
        case "invite_here": return String(localized: "Your devices are still connected. On the new device, scan this device’s QR code or select it in Nearby.")
        case "group_conflict": return String(localized: "Nothing was changed. The other device has an older Nearclip. Update it there, then try again.")
        case "group_changed": return String(localized: "A device was added or removed in the meantime. Please try again.")
        case "declined": return String(localized: "The other device declined.")
        case "no_ticket": return String(localized: "That code expired. Show a new one on the other device.")
        case "unreachable", "io":
            return String(localized: "Couldn't reach the device. Make sure both devices are on the same Wi-Fi, or turn on Remote connection on both.")
        case "timeout": return String(localized: "The other device didn't answer in time.")
        case "busy": return String(localized: "The other device is pairing with someone else. Try again in a moment.")
        case "self": return String(localized: "That's this device.")
        case "bad_uri": return String(localized: "That isn't a Nearclip pairing code.")
        default: return String(localized: "Pairing didn't work. Please try again.")
        }
    }

    // MARK: - Notices

    func show(_ text: String, symbol: String, tone: Notice.Tone = .info) {
        let n = Notice(text: text, symbol: symbol, tone: tone)
        notice = n
        onNotice?(n)
        noticeTask?.cancel()
        noticeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(3))
            guard !Task.isCancelled else { return }
            self?.notice = nil
        }
    }

    // MARK: - Engine events

    private func insert(_ sc: StoredClip) {
        guard !history.contains(where: { $0.id == sc.id }) else { return }
        let i = history.firstIndex { $0.orderingTs <= sc.orderingTs } ?? history.count
        history.insert(sc, at: i)
        if sc.clip.isImage { imageReader.update() }
    }

    private func handle(_ event: NodeEvent) {
        switch event {
        case .ready(let p, _, _):
            port = p
            addresses = node.snapshot().addresses
            if ticketDemand > 0 { requestTicket() }
        case .ticket(let t):
            ticket = t
        case .ticketExpired:
            ticket = nil
            if ticketDemand > 0 { requestTicket() }
        case .pairCode(let code, let peer, let offer, let merge):
            guard joinState.isBusy else { return }
            if offer {
                joinState = .confirmOffer(code: code, peer: peer, merge: merge)
            } else if case .connecting(let name) = joinState {
                joinState = .confirm(code: code, peer: peer.isEmpty ? name : peer)
            } else {
                joinState = .confirm(code: code, peer: peer)
            }
        case .pairPrompt(let p):
            pairPrompt = p
            onPairPrompt?(p)
        case .pairPromptDismissed:
            pairPrompt = nil
        case .paired(_, let peerID, let name, let joined):
            pairAttempt = nil
            if joined {
                settings.historyOfferClosed = false
                joinState = .success(name: name, peerID: peerID)
            } else {
                pairPrompt = nil
                justJoined = name
                show(String(localized: "‘\(name)’ is now one of your devices."), symbol: "checkmark.circle.fill", tone: .success)
                if ticketDemand > 0 { requestTicket() }
                if platform == "ios" && ticketDemand > 0 {
                    joinState = .success(name: name, peerID: peerID)
                }
            }
            refresh()
        case .pairFailed(let reason):
            joinState = .failed(reason)
        case .peerUp(let rec, let route):
            online.insert(rec.id)
            routes[rec.id] = route
            repair[rec.id] = nil
            if let i = members.firstIndex(where: { $0.id == rec.id }) { members[i] = rec } else { members.append(rec) }
        case .peerDown(let id):
            online.remove(id)
            routes[id] = nil
            batteries[id] = nil
            lastSeen[id] = nowMs()
        case .peerStatus(let id, let battery):
            batteries[id] = battery
        case .openRequest(let request):
            openRequested(request)
        case .clipAdded(let sc, let live, let apply, let local):
            insert(sc)
            guard !local else {
                previewReader.read(sc)
                return
            }
            if sc.clip.isCode {
                onActivity?()
                offerCode(sc, live: live)
                return
            }
            let wasShown = transfers[sc.id] != nil && endTransfer(sc.id)
            onActivity?()
            var copied = false
            if apply, settings.autoApply, !settings.paused, !(sc.clip.isImage && !settings.syncImages) {
                let blob = sc.clip.isImage ? node.blobData(for: sc.id) : nil
                if !sc.clip.isImage || blob != nil {
                    // Already on the clipboard (copied here too, or brought by another sync app): not written again
                    // and no toast, unless its progress was showing.
                    let written = self.apply(sc, blob: blob)
                    lastAppliedTs = max(lastAppliedTs, sc.orderingTs)
                    if written || wasShown { onReceive?(sc) }
                    copied = true
                }
            } else if !live {
                considerCatchUp(sc)
            }
            if wasShown && !copied { onReceivedQuietly?(sc) }
            updateShownTransfer()
        case .fileTransfersChanged:
            fileTransfers = node.fileTransferList()
            filesFolder.update(fileTransfers)
        case .fileBatch(let batch):
            fileTransfers = node.fileTransferList()
            onActivity?()
            if batch.apply, settings.autoApply, !settings.paused { onFileBatch?(batch) }
        case .repairChanged(let states):
            repair = states
        case .transfer(let t):
            handleTransfer(t)
        case .clipsDeleted(let ids):
            let set = Set(ids)
            history.removeAll { set.contains($0.id) }
            revealed.subtract(set)
            if let r = replaced, set.contains(r.earlier) { replaced = nil }
        case .clipUpdated(let sc):
            if let i = history.firstIndex(where: { $0.id == sc.id }) { history[i] = sc }
        case .clipsRestored(let clips), .clipsCaughtUp(let clips):
            let known = Set(history.map(\.id))
            history = (history + clips.filter { !known.contains($0.id) }).sorted { $0.orderingTs > $1.orderingTs }
            ClipFacts.shared.prepare(clips)
            imageReader.update()
        case .historyProgress(let device, let progress):
            noteProgress(progress, from: device)
        case .historyCaughtUp:
            caughtUp()
        case .takenBack(let ids):
            tookBack(Set(ids))
        case .autoFoldersChanged(let changed):
            take(changed)
        case .rulesChanged(let changed):
            rules = changed
        case .membersChanged(let list):
            members = list
            lacksHistory = me?.historyToken != nil
        case .nearbyChanged(let list):
            nearby = list
        case .left(let reason):
            refresh()
            online = []
            routes = [:]
            batteries = [:]
            if reason == "removed" {
                show(String(localized: "This device was removed from your devices."), symbol: "person.crop.circle.badge.xmark", tone: .warning)
            }
        case .tooLarge:
            show(String(localized: "Too large to sync"), symbol: "exclamationmark.triangle.fill", tone: .warning)
        case .tailnetChanged(let st):
            tailnet = st
            if st.isRunning || st.state == "off" {
                tailnetSigningIn = false
                tailnetLoginURL = nil
            }
        case .log(let s):
            #if DEBUG
            print("[nearclip]", s)
            #endif
            _ = s
        }
    }

    // MARK: - Live images on their way (PROTOCOL.md §6.6)

    private func handleTransfer(_ t: IncomingTransfer) {
        guard settings.syncImages else { return }
        if t.state == .failed {
            let wasShown = endTransfer(t.id)
            if wasShown && t.reason != "cancelled" { onTransferFailed?(t) }
            updateShownTransfer()
            return
        }
        let isNew = transfers[t.id] == nil
        transfers[t.id] = t
        guard isNew else { updateShownTransfer(); return }
        transferOrder.append(t.id)
        Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(300))
            guard let self, self.transfers[t.id] != nil else { return }
            self.visibleTransfers.insert(t.id)
            self.updateShownTransfer()
        }
    }

    /// Forgets a transfer; returns whether it was the one shown.
    @discardableResult
    private func endTransfer(_ id: String) -> Bool {
        let wasShown = shownTransfer?.id == id
        transfers[id] = nil
        transferOrder.removeAll { $0 == id }
        visibleTransfers.remove(id)
        return wasShown
    }

    private func updateShownTransfer() {
        let next = transferOrder.last(where: { visibleTransfers.contains($0) }).flatMap { transfers[$0] }
        guard next != shownTransfer else { return }
        shownTransfer = next
        onShownTransfer?(next)
    }
}

/// A history item a widget may show (DESIGN.md §7.4).
struct RecentItem: Identifiable, Hashable, Sendable {
    var id: String
    /// `text` or `image`.
    var kind: String
    /// The first lines of a text; nil for images.
    var preview: String?
    /// Name of the device it was copied on ("This iPhone" for this one).
    var source: String
    /// Local ordering time (Unix ms).
    var time: Int64
}

struct RecentFeed: Hashable, Sendable {
    var items: [RecentItem]
    /// Lock-screen widgets stay redacted while App lock is on.
    var appLock: Bool
}

/// A deletion that can still be taken back (DESIGN.md §9.9): of history items, or of a folder.
struct PendingDeletion: Identifiable, Equatable {
    let id = UUID()
    /// Every copy of the items.
    var clips: Set<String> = []
    var count = 0
    var folder: String?

    var text: String {
        if folder != nil { return String(localized: "Folder deleted") }
        return count == 1 ? String(localized: "Deleted") : String(localized: "\(String(count)) deleted")
    }
}

/// Files for a copied batch or a drop (PROTOCOL.md §12.7): a folder goes as `<name>.zip`, packed by the system.
enum CopiedFiles {
    struct TooLarge: Error {}

    /// Regular files stay where they are; folders are packed into `scratch`. With `limit`, more than 20 items, or a
    /// folder far over the batch limit, is refused before anything is packed.
    static func prepare(_ urls: [URL], in scratch: URL, limit: Bool = true) throws -> [URL] {
        if limit && urls.count > NearclipNode.copiedBatchMaxFiles { throw TooLarge() }
        var out: [URL] = []
        for url in urls {
            guard (try url.resourceValues(forKeys: [.isDirectoryKey])).isDirectory == true else {
                out.append(url)
                continue
            }
            if limit && size(of: url) > 5 * NearclipNode.copiedBatchMaxBytes { throw TooLarge() }
            out.append(try zip(url, in: scratch))
        }
        return out
    }

    private static func size(of folder: URL) -> Int64 {
        var total: Int64 = 0
        let keys: [URLResourceKey] = [.fileSizeKey, .isRegularFileKey]
        guard let walk = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: keys) else { return 0 }
        for case let url as URL in walk {
            guard let v = try? url.resourceValues(forKeys: Set(keys)), v.isRegularFile == true else { continue }
            total += Int64(v.fileSize ?? 0)
        }
        return total
    }

    private static func zip(_ folder: URL, in scratch: URL) throws -> URL {
        try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: true)
        var name = folder.lastPathComponent + ".zip"
        var n = 2
        while FileManager.default.fileExists(atPath: scratch.appendingPathComponent(name).path) {
            name = folder.lastPathComponent + " \(n).zip"
            n += 1
        }
        let destination = scratch.appendingPathComponent(name)
        var coordination: NSError?
        var failure: Error?
        NSFileCoordinator().coordinate(readingItemAt: folder, options: .forUploading, error: &coordination) { zipped in
            do { try FileManager.default.copyItem(at: zipped, to: destination) } catch { failure = error }
        }
        if let error = coordination ?? failure { throw error }
        return destination
    }
}

