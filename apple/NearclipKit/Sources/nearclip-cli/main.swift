// Headless Nearclip peer for cross-implementation tests (PROTOCOL.md §9).
import Foundation
import NearclipKit

setvbuf(stdout, nil, _IOLBF, 0)

func errlog(_ s: String) { FileHandle.standardError.write(Data((s + "\n").utf8)) }

func usage() -> Never {
    errlog("usage: nearclip-cli --state <dir> --name <name> [--port <n>] [--tailnet <dir> [--tailnet-control <url>]]")
    exit(2)
}

var stateDir: String?
var name = "Nearclip CLI"
var port: UInt16 = 0
var platform = "cli"
var tailnetDir: String?
var tailnetControl: String?
var lanDial = true
var blobPace = 0
var args = CommandLine.arguments.dropFirst().makeIterator()
while let a = args.next() {
    switch a {
    case "--state": stateDir = args.next()
    case "--name": name = args.next() ?? name
    case "--port": port = UInt16(args.next() ?? "") ?? 0
    case "--platform": platform = args.next() ?? platform  // demos only: impersonate mac/win/android/ios
    case "--tailnet": tailnetDir = args.next()
    case "--tailnet-control": tailnetControl = args.next()
    case "--remote-only": lanDial = false  // demos: neither dial nor advertise LAN endpoints (like a phone on LTE)
    case "--pace": blobPace = Int(args.next() ?? "") ?? 0  // demos: send image chunks at this many bytes per second
    default: usage()
    }
}
guard let stateDir else { usage() }

let out = DispatchQueue(label: "nearclip.cli.out")

func emit(_ obj: [String: Any]) {
    guard var line = try? JSONSerialization.data(withJSONObject: obj, options: [.withoutEscapingSlashes]) else { return }
    line.append(0x0A)
    FileHandle.standardOutput.write(line)
}

@Sendable func clipJSON(_ c: Clip, live: Bool?) -> [String: Any] {
    var o: [String: Any] = ["id": c.id, "src": c.src, "kind": c.kind, "ts": c.ts]
    if let live { o["live"] = live }
    if let t = c.text { o["text"] = t }
    if let s = c.size { o["size"] = s }
    if let s = c.sha { o["sha"] = s }
    if let m = c.mime { o["mime"] = m }
    if c.isCode { o["otp"] = true }
    if let h = c.html { o["html"] = h }
    if let r = c.rtf { o["rtf"] = r }
    if let s = c.sensitive { o["sensitive"] = s }
    if c.isSnippet { o["snippet"] = true }
    return o
}

@Sendable func storedJSON(_ sc: StoredClip, live: Bool?) -> [String: Any] {
    var o = clipJSON(sc.clip, live: live)
    if sc.pinned { o["pinned"] = true }
    return o
}

@Sendable func memberJSON(_ m: MemberRecord) -> [String: Any] {
    var o: [String: Any] = ["id": m.id, "name": m.name, "platform": m.platform, "addedAt": m.addedAt,
                            "updatedAt": m.updatedAt, "removed": m.removed]
    if let v = m.model { o["model"] = v }
    if let v = m.app { o["app"] = v }
    return o
}

let stateURL = URL(fileURLWithPath: stateDir)
var tailnetOptions: TailnetOptions?
if let tailnetDir {
    let dir = URL(fileURLWithPath: tailnetDir)
    tailnetOptions = TailnetOptions(directory: dir, controlURL: tailnetControl,
                                    logPath: dir.appendingPathComponent("tailnet.log").path, testMode: tailnetControl != nil)
}
let node: NearclipNode
do {
    var config = NearclipNode.Config(stateDirectory: stateURL, deviceName: name, platform: platform, appVersion: "1.4.1",
                                     port: port, bonjour: false,
                                     secretStore: FileSecretStore(directory: stateURL.appendingPathComponent("secrets")),
                                     tailnet: tailnetOptions)
    config.lanDial = lanDial
    config.blobPace = blobPace
    // Tests see a member that missed a key rotation at once (PROTOCOL.md §12.8).
    config.repairGrace = 0
    node = try NearclipNode(config: config)
} catch {
    errlog("init failed: \(error)")
    exit(1)
}
if node.snapshot().deviceName != name { node.rename(name) }

/// Members with `repair` when they need pairing again (§12.8).
@Sendable func membersJSON(_ list: [MemberRecord]) -> [[String: Any]] {
    let repair = node.repairStatus()
    return list.map { m in
        var o = memberJSON(m)
        if let r = repair[m.id] { o["repair"] = r }
        return o
    }
}

/// Decrypted copies of a copied batch's files in --state, for the harness to compare (§12.7).
@Sendable func batchJSON(_ b: FileBatch) -> [String: Any] {
    var files: [[String: Any]] = []
    for f in b.files {
        let dir = stateURL.appendingPathComponent("batches/\(b.id)/\(f.id)", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent(f.name)
        let path = (try? node.exportReceivedFile(f.id, to: url)) != nil ? url.path : ""
        files.append(["id": f.id, "name": f.name, "size": f.size, "sha": f.sha, "path": path])
    }
    return ["ev": "file_batch", "batch": b.id, "from": b.from, "apply": b.apply, "files": files]
}

@Sendable func tailnetJSON(_ st: TailnetStatus) -> [String: Any] {
    var o: [String: Any] = ["ev": "tailnet", "state": st.state, "ip": st.ip ?? "", "peers": st.peers.count]
    if let a = st.account { o["account"] = a }
    if let u = st.authURL { o["authURL"] = u }
    if let e = st.error { o["error"] = e }
    return o
}
nonisolated(unsafe) var lastTailnet = ""
/// How requests to open a link are answered (§13.2). Like the texts below, only used on `out`.
nonisolated(unsafe) var openAnswer = OpenResult.opened
/// Texts of images that were reported, to tell a new one from another change of the clip (§13.4).
nonisolated(unsafe) var imageTexts = Dictionary(node.snapshot().history.compactMap { sc in sc.imageText.map { (sc.id, $0) } }, uniquingKeysWith: { a, _ in a })

node.eventQueue = out
node.onEvent = { ev in
    switch ev {
    case .ready(let p, let g, let gt):
        emit(["ev": "ready", "id": node.deviceId, "port": Int(p), "group": g, "gt": gt])
    case .ticket(let t):
        emit(["ev": "ticket", "uri": t.uri])
    case .pairCode(let code, _, let confirm, let merge):
        emit(["ev": "pair_sas", "sas": code, "confirmOffer": confirm, "merge": merge])
    case .pairPrompt(let p):
        emit(["ev": "pair_prompt", "peer": p.peerId, "name": p.name, "sas": p.code, "waiting": p.waiting])
    case .paired(let g, let peer, _, _):
        emit(["ev": "paired", "group": g, "peer": peer])
    case .pairFailed(let reason):
        emit(["ev": "pair_failed", "reason": reason])
    case .peerUp(let rec, let route):
        emit(["ev": "peer_up", "id": rec.id, "name": rec.name, "route": route.rawValue])
    case .peerDown(let id):
        emit(["ev": "peer_down", "id": id])
    case .clipAdded(let sc, let live, let apply, let local):
        if !local {
            var o = storedJSON(sc, live: live)
            o["ev"] = "clip"
            o["apply"] = apply
            emit(o)
        }
    case .clipsDeleted(let ids):
        for id in ids { emit(["ev": "deleted", "id": id]) }
    case .transfer(let t):
        var o: [String: Any] = ["ev": "transfer", "id": t.id, "from": t.from, "state": t.state.rawValue,
                                "received": t.received, "total": t.total]
        if let r = t.reason { o["reason"] = r }
        emit(o)
    case .membersChanged(let list):
        emit(["ev": "members", "members": membersJSON(list)])
    case .repairChanged:
        emit(["ev": "members", "members": membersJSON(node.snapshot().members)])
    case .fileBatch(let b):
        emit(batchJSON(b))
    case .left(let reason):
        emit(["ev": "left", "reason": reason])
    case .tooLarge(let kind):
        emit(["ev": "error", "msg": "too large: \(kind)"])
    case .tailnetChanged(let st):
        let key = "\(st.state)|\(st.ip ?? "")|\(st.peers.count)|\(st.authURL ?? "")"
        if key != lastTailnet {
            lastTailnet = key
            emit(tailnetJSON(st))
        }
    case .openRequest(let r):
        emit(["ev": "open_request", "from": r.from, "url": r.url])
        node.answerOpen(r.id, openAnswer)
    case .peerStatus(let id, let battery):
        if let battery { emit(["ev": "peer_status", "id": id, "battery": battery.level, "charging": battery.charging]) }
        else { emit(["ev": "peer_status", "id": id, "battery": NSNull()]) }
    case .clipUpdated(let sc):
        if let text = sc.imageText, imageTexts.updateValue(text, forKey: sc.id) != text { emit(["ev": "image_text", "id": sc.id, "text": text]) }
    case .log(let s):
        errlog(s)
    default:
        break
    }
}
if tailnetOptions != nil { node.setRemoteEnabled(true) }
node.start()

func quit() -> Never {
    node.stop()
    Thread.sleep(forTimeInterval: 0.3)
    out.sync {}
    exit(0)
}

func handle(_ cmd: String, _ o: [String: Any]) {
    switch cmd {
    case "ticket":
        node.createTicket()
    case "pair_qr":
        guard let uri = o["uri"] as? String, let invite = PairingInvite(uri: uri) else {
            out.async { emit(["ev": "pair_failed", "reason": "bad_uri"]) }
            return
        }
        node.join(invite: invite, includeHistory: o["includeHistory"] as? Bool ?? true)
    case "pair_code":
        guard let host = o["host"] as? String, let p = o["port"] as? Int, let p16 = UInt16(exactly: p) else {
            out.async { emit(["ev": "error", "msg": "pair_code needs host and port"]) }
            return
        }
        node.pairWithCode(host: host, port: p16, includeHistory: o["includeHistory"] as? Bool ?? true)
    case "confirm_offer":
        if let code = o["sas"] as? String { node.confirmOffer(code: code) }
    case "cancel_join": node.cancelJoin()
    case "leave": node.leaveGroup()
    case "accept":
        node.answerPairPrompt(accept: true)
    case "decline":
        node.answerPairPrompt(accept: false)
    case "connect":
        guard let host = o["host"] as? String, let p = o["port"] as? Int, let p16 = UInt16(exactly: p) else { return }
        node.connect(host: host, port: p16)
    case "policy":
        if let id = o["peer"] as? String {
            node.setPolicy(SyncPolicy(send: o["send"] as? Bool ?? true, receive: o["receive"] as? Bool ?? true,
                                      images: o["images"] as? Bool ?? true, codes: o["codes"] as? Bool ?? true), for: id)
            out.async { emit(["ev": "policy", "peer": id]) }
        }
    case "send_text":
        guard let t = o["text"] as? String else { return }
        // Formats travel with the clip (§12.5); the CLI always runs the sensitive-text detector (§12.6).
        node.sendText(t, otp: (o["otp"] as? Bool) ?? false, recipients: (o["peer"] as? String).map { [$0] },
                      requestReceipt: o["receipt"] as? Bool ?? false, html: o["html"] as? String,
                      rtf: (o["rtf"] as? String).flatMap(Base64URL.decode), detectSensitive: true)
    case "clear":
        node.clearHistory()
    case "pin":
        if let id = o["id"] as? String { node.setPinned(o["pinned"] as? Bool ?? true, id: id) }
    case "snippet":
        guard let t = o["text"] as? String, let sc = node.saveSnippet(t) else {
            out.async { emit(["ev": "error", "msg": "cannot save snippet"]) }
            return
        }
        out.async { emit(["ev": "snippet", "id": sc.id]) }
    case "copy_files":
        guard let paths = o["paths"] as? [String] else {
            out.async { emit(["ev": "error", "msg": "copy_files needs paths"]) }
            return
        }
        do {
            let queued = try node.offerCopiedFiles(paths.map { URL(fileURLWithPath: $0) })
            out.async { emit(["ev": "batch_queued", "batch": queued.batch, "ids": queued.ids]) }
        } catch {
            let msg = error.localizedDescription
            out.async { emit(["ev": "error", "msg": msg]) }
        }
    case "accept_batch":
        if let batch = o["batch"] as? String {
            let answers = node.acceptBatch(batch)
            out.async { for a in answers { emit(["ev": "file_answered", "id": a.id, "accepted": a.accepted]) } }
        }
    case "usage":
        let u = node.storageUsage()
        out.async { emit(["ev": "usage", "files": u.files, "fileBytes": u.fileBytes, "images": u.images, "imageBytes": u.imageBytes]) }
    case "detect":
        let kind = SensitiveText.detect(o["text"] as? String ?? "")
        out.async { emit(["ev": "detected", "kind": kind.map { $0 as Any } ?? NSNull()]) }
    case "open":
        guard let peer = o["peer"] as? String, let url = o["url"] as? String else {
            out.async { emit(["ev": "error", "msg": "open needs peer and url"]) }
            return
        }
        node.openLink(url, on: peer) { emit(["ev": "open_result", "result": $0.rawValue]) }
    case "open_answer":
        let answer = (o["result"] as? String).flatMap(OpenResult.init) ?? .opened
        out.async { openAnswer = answer }
    case "open_links":
        node.setOpensLinks(o["on"] as? Bool ?? true)
    case "battery":
        node.setBattery((o["level"] as? Int).map { BatteryStatus(level: $0, charging: o["charging"] as? Bool ?? false) })
    case "image_text":
        if let id = o["id"] as? String, let t = o["text"] as? String { node.storeImageText(t, for: id) }
    case "photo_location":
        node.setRemovesPhotoLocation(o["remove"] as? Bool ?? true)
    case "check":
        node.checkConnections { found in
            emit(["ev": "check", "members": found.map { c in
                var m: [String: Any] = ["id": c.id, "state": c.state.rawValue]
                if let r = c.route { m["route"] = r.rawValue }
                return m
            }])
        }
    case "text_tools":
        let t = o["text"] as? String ?? ""
        let result: Any?
        switch o["fn"] as? String {
        case "link": result = TextTools.cleanLink(t)
        case "color": result = TextTools.color(t).map { ["hex": $0.hex, "rgb": $0.rgb, "hsl": $0.hsl] }
        case "fill": result = TextTools.fill(t, values: o["values"] as? [String: String] ?? [:])
        case "actions":
            let day = (o["today"] as? String ?? "").split(separator: "-").compactMap { Int($0) }
            let today = day.count == 3 ? DateComponents(year: day[0], month: day[1], day: day[2]) : DateComponents()
            result = TextTools.actions(in: t, today: today).map { ["kind": $0.kind.rawValue, "value": $0.value] }
        default:
            out.async { emit(["ev": "error", "msg": "text_tools needs fn"]) }
            return
        }
        out.async { emit(["ev": "text_tools", "out": result ?? NSNull()]) }
    case "send_image":
        guard let path = o["path"] as? String, let data = FileManager.default.contents(atPath: path) else {
            out.async { emit(["ev": "error", "msg": "cannot read image"]) }
            return
        }
        node.sendImage(data, mime: (o["mime"] as? String) ?? "image/png", id: o["id"] as? String, recipients: (o["peer"] as? String).map { [$0] }, requestReceipt: o["receipt"] as? Bool ?? false)
    case "retry_clip":
        let ok = (o["id"] as? String).map(node.retryClip) ?? false
        out.async { emit(["ev": "clip_retried", "ok": ok]) }
    case "send_file":
        guard let path = o["path"] as? String, let peer = o["peer"] as? String else { return }
        do {
            let id = try node.queueFile(URL(fileURLWithPath: path), to: peer)
            out.async { emit(["ev": "file_queued", "id": id]) }
        } catch {
            let msg = error.localizedDescription
            out.async { emit(["ev": "error", "msg": msg]) }
        }
    case "list_files":
        let files = node.fileTransferList().map { ["id": $0.id, "peer": $0.peer, "size": $0.size, "bytes": $0.bytes,
                                                   "status": $0.status.rawValue, "name": $0.name, "inLibrary": $0.inLibrary,
                                                   "hidden": $0.hidden ?? false, "wait": $0.waitReason ?? "",
                                                   "batch": $0.batch ?? ""] as [String: Any] }
        out.async { emit(["ev": "files", "files": files]) }
    case "accept_file":
        if let id = o["id"] as? String {
            let accepted = node.acceptFile(id)
            out.async { emit(["ev": "file_answered", "id": id, "accepted": accepted]) }
        }
    case "cancel_file":
        if let id = o["id"] as? String { node.declineOrCancelFile(id) }
    case "hide_file":
        if let id = o["id"] as? String { node.removeFinishedFile(id) }
    case "delete_file":
        if let id = o["id"] as? String { _ = node.deleteReceivedFile(id) }
    case "received_file":
        if let id = o["id"] as? String {
            let url = stateURL.appendingPathComponent("nearclip-test-export-" + UUID().uuidString)
            let path = (try? node.exportReceivedFile(id, to: url)) != nil ? url.path : ""
            out.async { emit(["ev": "file_path", "id": id, "path": path]) }
        }
    case "announce_image":
        let id = node.announceImage()
        out.async { emit(["ev": "announced", "id": id]) }
    case "cancel_image":
        if let id = o["id"] as? String { node.cancelImage(id) }
    case "delete":
        if let id = o["id"] as? String { node.delete(ids: [id]) }
    case "remove":
        if let peer = o["peer"] as? String { node.removeMember(peer) }
    case "rename":
        if let n = o["name"] as? String { node.rename(n) }
    case "list":
        let snap = node.snapshot()
        let clips = snap.history.filter { $0.groupId == snap.groupId }.map { sc in
            var entry = storedJSON(sc, live: nil)
            if sc.delivered == true { entry["delivered"] = true }
            if let r = sc.refused { entry["refused"] = r }
            if let t = sc.imageText { entry["imageText"] = t }
            return entry
        }
        out.async { emit(["ev": "history", "clips": clips]) }
    case "members":
        let snap = node.snapshot()
        let list = membersJSON(snap.members)
        out.async { emit(["ev": "members", "members": list]) }
    case "tailnet":
        let st = node.snapshot().tailnet
        out.async { emit(tailnetJSON(st)) }
    case "tailnet_login":
        node.tailnetLogin { st in emit(tailnetJSON(st)) }
    case "tailnet_logout":
        node.tailnetLogout()
    case "quit":
        quit()
    default:
        out.async { emit(["ev": "error", "msg": "unknown command \(cmd)"]) }
    }
}

Thread.detachNewThread {
    while let line = readLine(strippingNewline: true) {
        let trimmed = line.trimmingCharacters(in: .whitespaces)
        if trimmed.isEmpty { continue }
        guard let obj = (try? JSONSerialization.jsonObject(with: Data(trimmed.utf8))) as? [String: Any],
              let cmd = obj["cmd"] as? String else {
            out.async { emit(["ev": "error", "msg": "bad command"]) }
            continue
        }
        handle(cmd, obj)
    }
    quit()
}

dispatchMain()

