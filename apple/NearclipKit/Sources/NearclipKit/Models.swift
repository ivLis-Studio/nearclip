import Foundation

public func nowMs() -> Int64 { Int64((Date().timeIntervalSince1970 * 1000).rounded()) }
public func newNearclipId() -> String { UUID().uuidString.lowercased() }

public struct Endpoint: Codable, Hashable, Sendable {
    public var h: String
    public var p: Int
    public init(h: String, p: Int) { self.h = h; self.p = p }
}

/// A member of the group (PROTOCOL.md §1.1).
public struct MemberRecord: Codable, Hashable, Identifiable, Sendable {
    public var id: String
    public var name: String
    public var platform: String
    public var model: String?
    public var app: String?
    public var addedAt: Int64
    public var updatedAt: Int64
    public var removed: Bool
    public var historyToken: String?
    /// The public key of its identity (§16.2), b64u.
    var key: String?

    public init(id: String, name: String, platform: String, model: String? = nil, app: String? = nil,
                addedAt: Int64, updatedAt: Int64, removed: Bool = false, historyToken: String? = nil) {
        self.id = id; self.name = name; self.platform = platform; self.model = model; self.app = app
        self.addedAt = addedAt; self.updatedAt = updatedAt; self.removed = removed; self.historyToken = historyToken
    }

    enum CodingKeys: String, CodingKey { case id, name, platform, model, app, addedAt, updatedAt, removed, historyToken, key }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id).lowercased()
        // Every device of the group keeps a record and shows it. No device calls itself anything longer.
        func text(_ key: CodingKeys, _ limit: Int) throws -> String? {
            try c.decodeIfPresent(String.self, forKey: key).map { String(String.UnicodeScalarView($0.unicodeScalars.prefix(limit))) }
        }
        name = try text(.name, 256) ?? ""
        platform = try text(.platform, 64) ?? ""
        model = try text(.model, 256)
        app = try text(.app, 64)
        // 0 stands for a time that does not count.
        func time(_ key: CodingKeys) throws -> Int64 { try c.decodeIfPresent(Int64.self, forKey: key).flatMap { Wire.isTime($0) ? $0 : nil } ?? 0 }
        addedAt = try time(.addedAt)
        updatedAt = try time(.updatedAt)
        removed = try c.decodeIfPresent(Bool.self, forKey: .removed) ?? false
        historyToken = try c.decodeIfPresent(String.self, forKey: .historyToken)
            .flatMap { UUID(uuidString: $0)?.uuidString.lowercased() }
        key = ((try? c.decodeIfPresent(String.self, forKey: .key)) ?? nil).flatMap { Base64URL.decode($0).flatMap { $0.count == 65 ? Base64URL.encode($0) : nil } }
    }

    /// Which key counts when two records say something about it (§16.2): the one that was known first, unless the device was paired again.
    static func key(known: MemberRecord, new: MemberRecord) -> String? {
        new.addedAt > known.addedAt ? new.key ?? known.key : known.key ?? new.key
    }
}

/// Wire form of a clip (PROTOCOL.md §6.1). `otp`: a verification code a phone found in a message (§6.7), offered
/// rather than copied by the devices that receive it.
public struct Clip: Codable, Hashable, Identifiable, Sendable {
    public var id: String
    public var ts: Int64
    public var src: String
    public var kind: String
    public var text: String?
    public var mime: String?
    public var size: Int?
    public var sha: String?
    public var w: Int?
    public var h: Int?
    public var otp: Bool?
    public var recipients: [String]?
    var historyFor: [String]?
    public var receipt: Bool?
    /// The same text as HTML and as b64u RTF (§12.5).
    public var html: String?
    public var rtf: String?
    /// Kind of sensitive information the origin found (§12.6): card, token, privatekey, rrn (others: generic).
    public var sensitive: String?
    /// Text the user saved in the app rather than copied (§12.4).
    public var snippet: Bool?
    /// Name of the app it was copied from (§14.1).
    public var app: String?
    /// On a snippet: the id of the snippet this one is an edit of (§14.1).
    public var replaces: String?

    public init(id: String, ts: Int64, src: String, kind: String, text: String? = nil, mime: String? = nil,
                size: Int? = nil, sha: String? = nil, w: Int? = nil, h: Int? = nil, otp: Bool? = nil, recipients: [String]? = nil, receipt: Bool? = nil) {
        self.id = id; self.ts = ts; self.src = src; self.kind = kind; self.text = text; self.mime = mime
        self.size = size; self.sha = sha; self.w = w; self.h = h; self.otp = otp; self.recipients = recipients; self.receipt = receipt
    }

    enum CodingKeys: String, CodingKey {
        case id, ts, src, kind, text, mime, size, sha, w, h, otp, recipients, historyFor, receipt, html, rtf, sensitive, snippet, app, replaces
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        // Within what can be calculated with, whoever wrote it.
        ts = max(0, min(try c.decode(Int64.self, forKey: .ts), Wire.maxTime))
        src = try c.decode(String.self, forKey: .src)
        kind = try c.decode(String.self, forKey: .kind)
        text = try c.decodeIfPresent(String.self, forKey: .text)
        mime = try c.decodeIfPresent(String.self, forKey: .mime)
        size = try c.decodeIfPresent(Int.self, forKey: .size)
        sha = try c.decodeIfPresent(String.self, forKey: .sha)
        w = try c.decodeIfPresent(Int.self, forKey: .w)
        h = try c.decodeIfPresent(Int.self, forKey: .h)
        otp = try c.decodeIfPresent(Bool.self, forKey: .otp)
        recipients = try c.decodeIfPresent([String].self, forKey: .recipients)
        historyFor = try c.decodeIfPresent([String].self, forKey: .historyFor)
        receipt = try c.decodeIfPresent(Bool.self, forKey: .receipt)
        // Malformed optional fields since 1.4 are ignored; the clip itself is kept (§12.5).
        html = (try? c.decodeIfPresent(String.self, forKey: .html)) ?? nil
        rtf = (try? c.decodeIfPresent(String.self, forKey: .rtf)) ?? nil
        sensitive = (try? c.decodeIfPresent(String.self, forKey: .sensitive)) ?? nil
        snippet = (try? c.decodeIfPresent(Bool.self, forKey: .snippet)) ?? nil
        app = (try? c.decodeIfPresent(String.self, forKey: .app)) ?? nil
        replaces = (try? c.decodeIfPresent(String.self, forKey: .replaces)) ?? nil
    }

    public var isImage: Bool { kind == "image" }
    public var isText: Bool { kind == "text" }
    public var isCode: Bool { otp == true && isText }
    public var isSensitive: Bool { isText && sensitive != nil }
    public var isSnippet: Bool { isText && snippet == true && !isCode }
    /// Verification codes and sensitive text are never pinned (§12.4).
    public var isPinnable: Bool { !isCode && !isSensitive }
    public var rtfData: Data? { rtf.flatMap(Base64URL.decode) }
    /// One http(s) address and nothing else (§14.5).
    public var isLink: Bool { isText && !isCode && GroupRules.isLink(text ?? "") }

    /// More pixels than a picture has on one side.
    private static let maxSide = 1_000_000

    /// Formats travel only with ordinary text, within their limits (§12.5); other fields only on the kinds they belong to.
    mutating func normalizeExtensions() {
        if !isText { text = nil; otp = nil; sensitive = nil; snippet = nil }
        // The apps lay pictures out by their size.
        if !(1...Self.maxSide).contains(w ?? 0) || !(1...Self.maxSide).contains(h ?? 0) { (w, h) = (nil, nil) }
        if !isText || isCode { html = nil; rtf = nil }
        if isCode { snippet = nil }
        // What the user saved is kept, whatever is in it (§12.4).
        if isCode || isSnippet { sensitive = nil }
        if let s = html, s.isEmpty || s.utf8.count > Wire.maxFormat { html = nil }
        if let r = rtf {
            let decoded = Base64URL.decode(r)?.count ?? 0
            if decoded == 0 || decoded > Wire.maxFormat { rtf = nil }
        }
        if let s = sensitive, s.isEmpty || s.utf8.count > 64 { sensitive = nil }
        if snippet != true { snippet = nil }
        app = isCode || isSensitive || isSnippet ? nil : app.map(GroupRules.appName).flatMap { $0.isEmpty ? nil : $0 }
        replaces = isSnippet ? replaces.flatMap { UUID(uuidString: $0)?.uuidString.lowercased() } : nil
        if replaces == id.lowercased() { replaces = nil }
        if (mime?.utf8.count ?? 0) > 64 { mime = nil }
    }
}

/// A clip in local history.
public struct StoredClip: Codable, Hashable, Identifiable, Sendable {
    public var clip: Clip
    public var groupId: String
    public var pinned: Bool
    public var receivedAt: Int64
    /// Name of the origin device when the clip arrived (members may later be removed or renamed).
    public var srcName: String?
    public var srcPlatform: String?
    /// Large texts are kept in a side file on disk (in memory the text is always present).
    var textFile: Bool?

    var localOrder: Int64?
    public var delivered: Bool?
    /// Time of the last pin change (PROTOCOL.md §12.4); nil when never changed.
    public var pinTs: Int64?
    /// Why the addressed recipient did not take this manual clip (§12.3): `policy`, `images` or another value.
    public var refused: String?
    /// Text recognized in an image, for searching (§13.4). nil: not read yet; empty: read, nothing usable in it.
    public var imageText: String?
    /// `html` and `rtf` are in a side file, which is only read when they are needed (`NearclipNode.complete`).
    var formatFile: Bool?
    /// The folder it is in while it is pinned (§14.3); nil for none. `folderTs`: the time of the last change, nil when never
    /// changed.
    public var folder: String?
    public var folderTs: Int64?
    /// The title of the page behind a link (§14.4).
    public var title: String?
    /// Words the search finds it by (§15.2); nil for none. `keywordsTs`: the time of the last change, nil when never changed.
    public var keywords: [String]?
    public var keywordsTs: Int64?
    /// Whether the picture of the page behind a link is stored here (§15.3). false: the page has none; nil: not known.
    public var linkPicture: Bool?
    /// When it came back from a backup, in this device's clock (§14.7).
    public var restoredAt: Int64?
    /// Restored without a pin and never pinned since: it stays on this device (§14.7).
    var staysHere: Bool?
    /// It got a new id when it was restored or later. Nobody knew that one before, so a deletion of it always counts (§14.7).
    var renewed: Bool?
    /// The content of the largest QR code in an image (DESIGN.md §9.8). nil: not looked for yet; empty: there is none.
    public var qrText: String?
    /// `contentId`, worked out once: a text can have megabytes to go through. Two items are equal with and without it.
    struct ContentKey: Hashable, Sendable {
        var value: Int?
        static func == (a: Self, b: Self) -> Bool { true }
        func hash(into hasher: inout Hasher) {}
    }
    var contentKey = ContentKey()

    enum CodingKeys: String, CodingKey {
        case clip, groupId, pinned, receivedAt, srcName, srcPlatform, textFile, localOrder, delivered, pinTs, refused, imageText, formatFile, folder, folderTs, title,
             keywords, keywordsTs, linkPicture, restoredAt, staysHere, renewed, qrText
    }

    /// Not before 1970. Versions before 1.7 could store any time a device sent.
    public var orderingTs: Int64 { max(0, localOrder ?? min(clip.ts, receivedAt > 0 ? receivedAt : clip.ts)) }
    /// What its age counts from: a restored item starts anew (§14.7).
    var keptSince: Int64 { max(orderingTs, restoredAt ?? 0) }
    public var id: String { clip.id }
    /// The same for every copy of the same text or image, as long as the app runs: the history shows them as one item.
    public var contentId: Int {
        if let known = contentKey.value { return known }
        var hasher = Hasher()
        hasher.combine(clip.isImage)
        hasher.combine(clip.isImage ? clip.sha ?? id : clip.text ?? "")
        return hasher.finalize()
    }
    mutating func keepContentKey() { contentKey.value = contentId }
    /// The same text is there as HTML or RTF, too.
    public var hasFormats: Bool { clip.html != nil || clip.rtf != nil || formatFile == true }

    /// When a sensitive clip is deleted (§12.6); nil for other clips.
    public var sensitiveDeadline: Int64? { clip.isSensitive ? orderingTs + SensitiveText.lifetime : nil }

    /// Verification codes after 3 minutes (§11), sensitive text 10 minutes after its ordering time (§12.6).
    public func isExpired(at now: Int64 = nowMs()) -> Bool {
        clip.isExpired(at: now) || (sensitiveDeadline.map { $0 <= now } ?? false)
    }
}

public struct NearbyDevice: Hashable, Identifiable, Sendable {
    public var id: String
    public var name: String
    public var platform: String
    public var pairingMode: Bool
}

public struct PairPrompt: Hashable, Sendable {
    public var peerId: String
    public var name: String
    public var platform: String
    public var code: String
    public var merge = false
    /// Merging: names of this group's members that are away and follow when they reconnect (PROTOCOL.md §5.3).
    public var waiting: [String] = []
}

/// What the QR code holds: `nearclip://pair?…` (PROTOCOL.md §5.1), or the address of a page with the same values (§16.9).
public struct PairingInvite: Hashable, Sendable {
    public var inviterId: String
    public var name: String
    public var platform: String
    public var hosts: [String]
    public var port: UInt16
    public var secret: Data

    public init(inviterId: String, name: String, platform: String, hosts: [String], port: UInt16, secret: Data) {
        self.inviterId = inviterId; self.name = name; self.platform = platform
        self.hosts = hosts; self.port = port; self.secret = secret
    }

    public init?(uri: String) {
        guard let q = Self.fields(uri), q["v"] == "1", let id = q["id"], !id.isEmpty, let p = q["p"].flatMap(UInt16.init), p > 0,
              let s = q["s"].flatMap(Base64URL.decode), s.count >= 16 else { return nil }
        inviterId = id.lowercased()
        name = q["nm"] ?? ""
        platform = q["pf"] ?? ""
        hosts = (q["h"] ?? "").split(separator: ",").map { String($0).trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        port = p
        secret = s
    }

    private static let page = "https://ivlis-studio.github.io/nearclip/pair"

    /// The values in what was scanned or opened, in either form; nil when it is something else.
    static func fields(_ text: String) -> [String: String]? {
        let t = text.trimmingCharacters(in: CharacterSet(charactersIn: " \t\r\n"))
        guard let start = ["nearclip://pair?", "nearclip://pair/?", page + "#", page + "/#"].first(where: { t.lowercased().hasPrefix($0) }) else { return nil }
        var out: [String: String] = [:]
        for part in t.dropFirst(start.count).split(separator: "&") {
            let pair = part.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false).map(String.init), value = pair.count == 2 ? pair[1] : ""
            if ["v", "id", "nm", "pf", "h", "p", "s"].contains(pair[0]) { out[pair[0]] = value.removingPercentEncoding ?? value }
        }
        return out
    }

    /// The content of the QR code. A phone without Nearclip opens the page, which has the app for it. The values stand where no server gets them.
    public var link: String { Self.page + "/#" + (uri.split(separator: "?", maxSplits: 1).last ?? "") }

    public var uri: String {
        var c = URLComponents()
        c.scheme = "nearclip"
        c.host = "pair"
        c.queryItems = [
            URLQueryItem(name: "v", value: "1"),
            URLQueryItem(name: "id", value: inviterId),
            URLQueryItem(name: "nm", value: name),
            URLQueryItem(name: "pf", value: platform),
            URLQueryItem(name: "h", value: hosts.joined(separator: ",")),
            URLQueryItem(name: "p", value: String(port)),
            URLQueryItem(name: "s", value: Base64URL.encode(secret)),
        ]
        // URLComponents leaves "+" alone in queries; encode it so other platforms never read it as a space.
        c.percentEncodedQuery = c.percentEncodedQuery?.replacingOccurrences(of: "+", with: "%2B")
        return c.string ?? ""
    }
}

public struct PairingTicket: Hashable, Sendable {
    public var invite: PairingInvite
    public var expiresAt: Date
    public var uri: String { invite.uri }
    public var link: String { invite.link }
}

/// A live image arriving from another device (PROTOCOL.md §6.6), for progress UI. A transfer ends with the clip's
/// `clipAdded` event, or with `state == .failed`.
public struct IncomingTransfer: Hashable, Sendable {
    public enum State: String, Sendable {
        /// Announced: the other device is still encoding the image (`total` is 0).
        case preparing
        case receiving
        /// Ended without the clip: `reason` is cancelled, disconnected, corrupt or timeout.
        case failed
    }

    /// Id of the clip being transferred.
    public var id: String
    /// The device the image was copied on.
    public var from: String
    public var state: State
    public var received: Int
    public var total: Int
    public var reason: String?

    public init(id: String, from: String, state: State, received: Int, total: Int, reason: String? = nil) {
        self.id = id; self.from = from; self.state = state; self.received = received; self.total = total; self.reason = reason
    }

    /// 0…1, or nil while the size is unknown.
    public var fraction: Double? { total > 0 ? min(1, Double(received) / Double(total)) : nil }
}

/// Every file of a batch copied on another computer arrived (PROTOCOL.md §12.7).
public struct FileBatch: Sendable {
    public var id: String
    /// The device the files were copied on.
    public var from: String
    /// Copied at least as recently as this device's last clipboard action: computers put the files on the clipboard.
    public var apply: Bool
    /// When they were copied, in this device's clock.
    public var copiedAt: Int64
    public var files: [FileTransfer]
}

/// Local storage used by received files and by images in history (§12.9).
public struct StorageUsage: Equatable, Sendable {
    public var files: Int
    public var fileBytes: Int64
    public var images: Int
    public var imageBytes: Int64
    /// Texts with their HTML and RTF.
    public var textBytes: Int64 = 0
}

/// What became of a link sent to another device (PROTOCOL.md §13.2).
public enum OpenResult: String, Sendable {
    case opened
    /// The user has to tap a notification there first.
    case tap
    /// The device does not open this link, or none from here.
    case refused
    /// The system there could not open it, or no answer came.
    case failed
}

/// Another device asks this one to open a link. The engine has checked it; the app answers with `answerOpen` (§13.2).
public struct OpenRequest: Hashable, Identifiable, Sendable {
    public var id, url, from: String
}

/// Battery level in percent (§13.3).
public struct BatteryStatus: Hashable, Sendable {
    public var level: Int
    public var charging: Bool
    public init(level: Int, charging: Bool) { self.level = level; self.charging = charging }
}

/// How a device is connected, or why it is not (§13.6).
public struct ConnectionCheck: Hashable, Identifiable, Sendable {
    public enum State: String, Sendable {
        case connected
        /// Follows a merge the next time it connects.
        case waiting
        /// Uses another key: it needs pairing again.
        case pairing
        /// Seen on this network, but no connection opens.
        case blocked
        case missing
    }

    public var id: String
    public var state: State
    /// Set when connected.
    public var route: PeerRoute?
}

public enum NodeEvent: Sendable {
    case fileTransfersChanged
    /// Every file of a copied batch arrived (§12.7).
    case fileBatch(FileBatch)
    case ready(port: UInt16, groupId: String, groupTag: String)
    case ticket(PairingTicket)
    case ticketExpired
    /// Joiner side of code pairing: show this code and wait.
    case pairCode(code: String, peerName: String, confirmOffer: Bool, merge: Bool)
    /// Inviter side of code pairing: ask the user.
    case pairPrompt(PairPrompt)
    case pairPromptDismissed
    case paired(groupId: String, peerId: String, peerName: String, joined: Bool)
    case pairFailed(reason: String)
    case peerUp(MemberRecord, PeerRoute)
    case peerDown(String)
    /// `local`: produced on this device. `apply`: a live clip from another device that should go to the system clipboard.
    case clipAdded(StoredClip, live: Bool, apply: Bool, local: Bool)
    /// Progress of a live image from another device (PROTOCOL.md §6.6).
    case transfer(IncomingTransfer)
    case clipsDeleted([String])
    case clipUpdated(StoredClip)
    /// Items of a backup that are in the history now (§14.7).
    case clipsRestored([StoredClip])
    /// Earlier items from another device (§16.3). Nothing about them is new.
    case clipsCaughtUp([StoredClip])
    /// How far the earlier history of another device is; nil when it is all here or the device is gone.
    case historyProgress(String, HistoryProgress?)
    /// All of it is here now.
    case historyCaughtUp(String, added: Int)
    /// These items were taken back (§16.8), on this device or another one: a clipboard that still holds one of them is cleared.
    case takenBack([String])
    /// The folders that fill themselves (§16.4).
    case autoFoldersChanged([AutoFolder])
    case membersChanged([MemberRecord])
    /// What devices get, from here or from another device (§14.5): device id → rule.
    case rulesChanged([String: DeviceRule])
    /// Members that need pairing again (§12.8): id → `rekey` or `mismatch`.
    case repairChanged([String: String])
    case nearbyChanged([NearbyDevice])
    case left(reason: String)
    case tooLarge(kind: String)
    /// Another device wants a link opened here (§13.2): open it and call `answerOpen`.
    case openRequest(OpenRequest)
    /// Battery level of a connected device (§13.3); nil when it is no longer known.
    case peerStatus(String, BatteryStatus?)
    /// The embedded Tailscale node changed state (remote connection).
    case tailnetChanged(TailnetStatus)
    case log(String)
}

public struct NodeSnapshot: Sendable {
    public var deviceId: String
    public var deviceName: String
    public var platform: String
    public var groupId: String
    public var members: [MemberRecord]
    public var online: Set<String>
    public var lastSeen: [String: Int64]
    public var history: [StoredClip]
    public var nearby: [NearbyDevice]
    public var port: UInt16
    public var paused: Bool
    public var addresses: [String]
    /// Route of every connected member.
    public var routes: [String: PeerRoute]
    public var remoteEnabled: Bool
    public var tailnet: TailnetStatus
    /// Members that need pairing again (§12.8): id → `rekey` or `mismatch`.
    public var repair: [String: String]
    /// Battery levels of connected members that have a battery (§13.3).
    public var batteries: [String: BatteryStatus]
    /// Members that still have to follow a merge (§5.3).
    public var waiting: Set<String>
    /// What devices get (§14.5): device id → rule, for the ones that have one.
    public var rules: [String: DeviceRule]
    /// Folders that fill themselves (§16.4), the first ones first.
    public var autoFolders: [AutoFolder]
    /// It joined its group without the earlier history (§6.2), which it can still get (§16.3).
    public var lacksHistory: Bool
}

/// How many of the earlier items of another device came in, and how many there are.
public struct HistoryProgress: Hashable, Sendable {
    public var received: Int
    public var total: Int
    public init(received: Int, total: Int) { (self.received, self.total) = (received, total) }
}

