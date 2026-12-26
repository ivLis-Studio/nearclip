// Headless Nearclip peer for cross-implementation tests (PROTOCOL.md §9).
import Foundation
import NearclipKit

setvbuf(stdout, nil, _IOLBF, 0)

func errlog(_ s: String) { FileHandle.standardError.write(Data((s + "\n").utf8)) }

func usage() -> Never {
    errlog("usage: nearclip-cli --state <dir> --name <name> [--port <n>] [--live-retry <seconds>] [--local-time <weekday,minute,second>] [--retention <text,images>] [--tailnet <dir> [--tailnet-control <url>]]")
    exit(2)
}

/// The local time this peer believes in (§14.5): the real one, or one a test sets, running on from there.
final class LocalClock: @unchecked Sendable {
    private let lock = NSLock()
    /// Seconds of the week, from Monday 0:00, at a moment in Unix ms.
    private var set: (second: Int64, at: Int64)?

    func say(_ time: (weekday: Int, minute: Int, second: Int)?) {
        lock.lock()
        set = time.map { (Int64((($0.weekday - 1) * 1440 + $0.minute) * 60 + $0.second), nowMs()) }
        lock.unlock()
    }

    /// Weekday and minute of a moment; nil for the real ones.
    func time(_ ms: Int64) -> (weekday: Int, minute: Int)? {
        lock.lock(); defer { lock.unlock() }
        guard let set else { return nil }
        let week: Int64 = 7 * 86_400_000
        let now = ((set.second * 1000 + ms - set.at) % week + week) % week
        return (Int(now / 86_400_000) + 1, Int(now % 86_400_000 / 60_000))
    }
}

var stateDir: String?
var name = "Nearclip CLI"
var port: UInt16 = 0
var platform = "cli"
var model: String?
var tailnetDir: String?
var tailnetControl: String?
var lanDial = true
var blobPace = 0
var liveRetry: Int64 = 0
var retention = (textDays: 30, imageDays: 30)
let localClock = LocalClock()
var args = CommandLine.arguments.dropFirst().makeIterator()
while let a = args.next() {
    switch a {
    case "--state": stateDir = args.next()
    case "--name": name = args.next() ?? name
    case "--port": port = UInt16(args.next() ?? "") ?? 0
    case "--platform": platform = args.next() ?? platform  // demos only: impersonate mac/win/android/ios
    case "--model": model = args.next()  // demos only: "iPad", "iMac"
    case "--tailnet": tailnetDir = args.next()
    case "--tailnet-control": tailnetControl = args.next()
    case "--remote-only": lanDial = false  // demos: neither dial nor advertise LAN endpoints (like a phone on LTE)
    case "--pace": blobPace = Int(args.next() ?? "") ?? 0  // demos: send image chunks at this many bytes per second
    case "--live-retry": liveRetry = Int64(args.next() ?? "") ?? 0
    case "--local-time":
        let time = (args.next() ?? "").split(separator: ",").compactMap { Int($0) }
        guard time.count == 3 else { usage() }
        localClock.say((time[0], time[1], time[2]))
    case "--retention":
        let days = (args.next() ?? "").split(separator: ",").compactMap { Int($0) }
        guard days.count == 2 else { usage() }
        retention = (days[0], days[1])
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
    if let a = c.app { o["app"] = a }
    if let r = c.replaces { o["replaces"] = r }
    return o
}

@Sendable func storedJSON(_ sc: StoredClip, live: Bool?) -> [String: Any] {
    var o = clipJSON(node.complete(sc), live: live)
    if sc.pinned { o["pinned"] = true }
    if let f = sc.folder { o["folder"] = f }
    if let t = sc.title { o["title"] = t }
    if let k = sc.keywords { o["keywords"] = k }
    if let p = pictureSha(sc) { o["linkPicture"] = p }
    return o
}

/// The picture of a link, by its checksum (§15.3).
@Sendable func pictureSha(_ sc: StoredClip) -> String? {
    sc.linkPicture == true ? node.linkPicture(for: sc.id).map { Hex.encode(NCCrypto.sha256($0)) } : nil
}

/// A value of the engine in the form it has in the messages.
@Sendable func json<T: Encodable>(_ value: T) -> Any {
    (try? JSONSerialization.jsonObject(with: JSONEncoder().encode(value))) ?? NSNull()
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
    var config = NearclipNode.Config(stateDirectory: stateURL, deviceName: name, platform: platform, appVersion: "1.10.0",
                                     port: port, bonjour: false,
                                     secretStore: FileSecretStore(directory: stateURL.appendingPathComponent("secrets")),
                                     tailnet: tailnetOptions, liveRetry: liveRetry * 1000)
    config.lanDial = lanDial
    config.model = model
    config.blobPace = blobPace
    config.retention = retention
    // Tests see a member that missed a key rotation at once (PROTOCOL.md §12.8).
    config.repairGrace = 0
    let realTime = config.localTime
    config.localTime = { localClock.time($0) ?? realTime($0) }
    // Sessions of tests are local, and `metered` means every one (§9).
    config.metersLan = true
    node = try NearclipNode(config: config)
} catch {
    errlog("init failed: \(error)")
    exit(1)
}
if node.snapshot().deviceName != name { node.rename(name) }

/// Members with `repair` when they need pairing again (§12.8), and `waiting` when they come back by themselves (§5.3, §16.2).
@Sendable func membersJSON(_ list: [MemberRecord]) -> [[String: Any]] {
    let repair = node.repairStatus(), waiting = node.snapshot().waiting
    return list.map { m in
        var o = memberJSON(m)
        if let r = repair[m.id] { o["repair"] = r }
        if waiting.contains(m.id) { o["waiting"] = true }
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
/// Texts of images, folders, titles, keywords and pictures of links as they were reported last, to tell which of them changed (§13.4, §14.3,
/// §14.4, §15.2, §15.3).
nonisolated(unsafe) var imageTexts: [String: String] = [:]
nonisolated(unsafe) var folders: [String: String] = [:]
nonisolated(unsafe) var titles: [String: String] = [:]
nonisolated(unsafe) var keywords: [String: [String]] = [:]
nonisolated(unsafe) var pictures = Set<String>()

@Sendable func remember(_ sc: StoredClip) {
    imageTexts[sc.id] = sc.imageText
    folders[sc.id] = sc.folder
    titles[sc.id] = sc.title
    keywords[sc.id] = sc.keywords
    if sc.linkPicture == true { pictures.insert(sc.id) }
}
node.snapshot().history.forEach(remember)

node.eventQueue = out
node.onEvent = { ev in
    switch ev {
    case .ready(let p, let g, let gt):
        emit(["ev": "ready", "id": node.deviceId, "port": Int(p), "group": g, "gt": gt])
    case .ticket(let t):
        emit(["ev": "ticket", "uri": t.uri, "link": t.link])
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
        remember(sc)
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
        if let text = sc.imageText, text != imageTexts[sc.id] { emit(["ev": "image_text", "id": sc.id, "text": text]) }
        if sc.folder != folders[sc.id] { emit(["ev": "folder", "id": sc.id, "name": sc.folder ?? ""]) }
        if let title = sc.title, title != titles[sc.id] { emit(["ev": "title", "id": sc.id, "title": title]) }
        if sc.keywords != keywords[sc.id] { emit(["ev": "keywords", "id": sc.id, "words": sc.keywords ?? []]) }
        if !pictures.contains(sc.id), let sha = pictureSha(sc) { emit(["ev": "link_picture", "id": sc.id, "sha": sha]) }
        remember(sc)
    case .clipsRestored(let clips):
        clips.forEach(remember)
    case .clipsCaughtUp(let clips):
        for sc in clips {
            remember(sc)
            var o = storedJSON(sc, live: false)
            o["ev"] = "clip"
            o["apply"] = false
            emit(o)
        }
    case .historyProgress(let peer, let progress):
        if let progress { emit(["ev": "history_progress", "peer": peer, "received": progress.received, "total": progress.total]) }
    case .historyCaughtUp(let peer, let added):
        emit(["ev": "history_progress", "peer": peer, "received": added, "total": added, "done": true])
    case .takenBack(let ids):
        emit(["ev": "taken_back", "ids": ids])
    case .autoFoldersChanged:
        emit(["ev": "autofolders", "items": json(node.autoFolderItems())])
    case .rulesChanged:
        emit(["ev": "rules", "items": json(node.ruleItems())])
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

/// Runs a function of §14.2 to §14.6, §15.2 to §15.4 or §16; nil for one that does not exist.
@Sendable func vector(_ fn: String, _ o: [String: Any]) -> Any? {
    if let result = NearclipNode.vector(fn, o) { return result }
    let text = o["text"] as? String ?? "", rule = (o["rule"] as? [String: Any]).flatMap(GroupRules.cleanRule)
    switch fn {
    case "folder_name": return GroupRules.folderName(text)
    case "is_link": return GroupRules.isLink(text)
    case "to_read": return LinkTitles.addressToRead(text) ?? NSNull()
    case "clean_rule": return rule.map(json) ?? NSNull()
    case "allows":
        guard let rule, let kind = (o["kind"] as? String).flatMap(RuleKind.init) else { return NSNull() }
        return GroupRules.allows(rule, kind, weekday: o["weekday"] as? Int ?? 1, minute: o["minute"] as? Int ?? 0, slack: o["slack"] as? Int ?? 0)
    case "reception":
        return GroupRules.reception(size: o["size"] as? Int64 ?? 0, metered: o["metered"] as? Bool ?? false,
                                    wifi: o["wifi"] as? Int64, mobile: o["mobile"] as? Int64).rawValue
    case "older": return GroupRules.isOlder(o["app"] as? String, than: o["than"] as? String ?? "")
    case "page_title":
        return LinkTitles.page(Data(base64Encoded: o["body"] as? String ?? "") ?? Data(), contentType: o["type"] as? String ?? "").title
    case "page_picture":
        return LinkTitles.page(Data(base64Encoded: o["body"] as? String ?? "") ?? Data(), contentType: o["type"] as? String ?? "")
            .picture(from: o["page"] as? String ?? "") ?? NSNull()
    case "picture_address": return LinkTitles.pictureAddress(text, on: o["page"] as? String ?? "") ?? NSNull()
    case "legible": return LinkTitles.legible(text)
    case "clean_keywords": return HistorySearch.cleanKeywords(o["words"] as? [String] ?? [])
    case "find": return HistorySearch.find(o["word"] as? String ?? "", in: text) ?? NSNull()
    case "rank": return HistorySearch(o["query"] as? String ?? "").rank(keywords: o["keywords"] as? [String] ?? [], fields: o["fields"] as? [String] ?? [])?.rawValue ?? NSNull()
    default: return nil
    }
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
                      rtf: (o["rtf"] as? String).flatMap(Base64URL.decode), detectSensitive: true, app: o["app"] as? String)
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
    case "edit_snippet":
        guard let id = o["id"] as? String, let t = o["text"] as? String, let sc = node.replaceSnippet(id, with: t) else {
            out.async { emit(["ev": "error", "msg": "cannot edit snippet"]) }
            return
        }
        out.async { emit(["ev": "snippet", "id": sc.id]) }
    case "folder":
        node.setFolder(o["ids"] as? [String] ?? [], o["name"] as? String ?? "")
    case "title":
        if let id = o["id"] as? String, let t = o["title"] as? String { node.setTitle(id, t) }
    case "keywords":
        node.setKeywords(o["ids"] as? [String] ?? [], o["words"] as? [String] ?? [])
    case "link_picture":
        if let id = o["id"] as? String, let data = (o["data"] as? String).flatMap({ Data(base64Encoded: $0) }) { node.setLinkPicture(id, data) }
    case "rule":
        guard let device = o["device"] as? String, let rule = GroupRules.cleanRule(o) else {
            out.async { emit(["ev": "error", "msg": "bad rule"]) }
            return
        }
        node.setRule(rule, for: device)
    case "rules":
        let items = json(node.ruleItems())
        out.async { emit(["ev": "rules", "items": items]) }
    case "local_time":
        if let weekday = o["weekday"] as? Int, let minute = o["minute"] as? Int { localClock.say((weekday, minute, o["second"] as? Int ?? 0)) }
        else { localClock.say(nil) }
    case "retention":
        node.setRetention(textDays: o["text"] as? Int ?? 30, imageDays: o["images"] as? Int ?? 30)
    case "whole_history":
        node.getWholeHistory()
    case "autofolder":
        guard let rule = (o["rule"] as? [String: Any]).flatMap(AutoFolder.clean) else {
            out.async { emit(["ev": "error", "msg": "bad rule"]) }
            return
        }
        if rule.folder.isEmpty { node.deleteAutoFolder(rule.id) } else { node.setAutoFolder(rule) }
    case "autofolders":
        let items = json(node.autoFolderItems())
        out.async { emit(["ev": "autofolders", "items": items]) }
    case "sort_history":
        let rules = node.autoFolders()
        guard let rule = rules.first(where: { $0.id == o["id"] as? String }) else { return }
        let ids = NearclipNode.items(of: node.snapshot().history, following: rule.id, of: rules)
        node.sort(ids, into: rule)
        out.async { emit(["ev": "sorted", "count": ids.count]) }
    case "fill" where o["items"] is [[String: Any]]:
        let ids = node.fill((o["items"] as? [[String: Any]] ?? []).map { item in
            var filling = NearclipNode.Filling(at: (item["ts"] as? NSNumber)?.int64Value ?? 0)
            (filling.text, filling.app, filling.src) = (item["text"] as? String ?? "", item["app"] as? String, item["src"] as? String)
            if let path = item["path"] as? String {
                (filling.image, filling.mime) = (FileManager.default.contents(atPath: path), item["mime"] as? String)
                (filling.width, filling.height) = (item["w"] as? Int, item["h"] as? Int)
            }
            return filling
        })
        out.async { emit(["ev": "filled", "count": ids.count, "ids": ids]) }
    case "fill":
        let count = o["count"] as? Int ?? 0
        node.fill(count, days: o["days"] as? Int ?? 1)
        out.async { emit(["ev": "filled", "count": count]) }
    case "count":
        let c = node.historyCount()
        out.async { emit(["ev": "count", "texts": c.texts, "images": c.images, "pinned": c.pinned, "x": c.digest]) }
    case "auto_receive":
        node.setAutoReceive(wifi: o["wifi"] as? Int64, mobile: o["mobile"] as? Int64)
    case "metered":
        node.setMetered(o["on"] as? Bool ?? true)
    case "backup":
        do {
            let made = try node.writeBackup(to: URL(fileURLWithPath: o["path"] as? String ?? ""), password: o["password"] as? String ?? "",
                                            includeImages: o["images"] as? Bool ?? true)
            out.async { emit(["ev": "backup", "clips": made.clips, "images": made.images]) }
        } catch {
            let msg = error.localizedDescription
            out.async { emit(["ev": "backup", "error": msg]) }
        }
    case "restore":
        do {
            let backup = try node.readBackup(from: URL(fileURLWithPath: o["path"] as? String ?? ""), password: o["password"] as? String ?? "")
            let done = try node.restoreBackup(backup)
            out.async { emit(["ev": "restored", "added": done.added, "known": done.known, "skipped": done.skipped]) }
        } catch {
            let msg = (error as? BackupError)?.rawValue ?? error.localizedDescription
            out.async { emit(["ev": "restored", "error": msg]) }
        }
    case "vector":
        guard let result = vector(o["fn"] as? String ?? "", o) else {
            out.async { emit(["ev": "error", "msg": "vector needs fn"]) }
            return
        }
        out.async { emit(["ev": "vector", "out": result]) }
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
                                                   "hidden": $0.hidden ?? false, "wait": $0.waitReason.map { $0 as Any } ?? NSNull(),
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
        guard let id = o["id"] as? String else { return }
        if o["back"] as? Bool == true { node.takeBack(ids: [id]) } else { node.delete(ids: [id]) }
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
            if sc.restoredAt != nil { entry["restored"] = true }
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

