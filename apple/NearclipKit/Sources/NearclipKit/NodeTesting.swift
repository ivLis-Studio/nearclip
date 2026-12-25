import Foundation

/// What the test harness asks the engine for (PROTOCOL.md §9). No app uses it.
public extension NearclipNode {
    /// Stores short texts as if they had been copied here, spread evenly over the last days. Nothing is sent.
    func fill(_ count: Int, days: Int) {
        queue.sync {
            let now = currentMs(), step = Int64(max(1, days)) * 86_400_000 / Int64(max(1, count))
            store.add(contentsOf: (0..<max(0, count)).map { i in
                let at = now - Int64(i) * step
                var clip = Clip(id: newNearclipId(), ts: at, src: deviceId, kind: "text", text: "filled \(i) of \(count), \(newNearclipId().prefix(8))")
                address(&clip, order: at)
                return StoredClip(clip: clip, groupId: store.state.groupId, pinned: false, receivedAt: at, srcName: deviceName, srcPlatform: platform)
            })
        }
    }

    /// Something that is stored as if it had been copied at a time and on a device of the group.
    struct Filling {
        public var text = "", image: Data?, mime: String?, width: Int?, height: Int?, app: String?
        public var at: Int64
        /// The id of the device; nil for this one.
        public var src: String?

        public init(at: Int64) { self.at = at }
    }

    /// Stores these items. Nothing is sent. Returns their ids.
    func fill(_ items: [Filling]) -> [String] {
        queue.sync {
            let clips = items.map { item in
                let src = item.src ?? deviceId, member = store.members[src]
                var clip = Clip(id: newNearclipId(), ts: item.at, src: src, kind: "text", text: item.text)
                if let image = item.image {
                    clip = Clip(id: clip.id, ts: item.at, src: src, kind: "image", mime: item.mime ?? "image/png", size: image.count, sha: Hex.encode(NCCrypto.sha256(image)), w: item.width, h: item.height)
                    try? store.storeBlob(image, for: clip.id)
                }
                clip.app = item.app
                address(&clip, order: item.at)
                return StoredClip(clip: clip, groupId: store.state.groupId, pinned: false, receivedAt: item.at, srcName: member?.name ?? deviceName, srcPlatform: member?.platform ?? platform)
            }
            store.add(contentsOf: clips)
            return clips.map(\.id)
        }
    }

    /// How many texts and images without a pin there are, how many pinned items, and one value for all of them (§16.3).
    func historyCount() -> (texts: Int, images: Int, pinned: Int, digest: String) {
        let history = snapshot().history, unpinned = history.filter { !$0.pinned }
        return (unpinned.filter { !$0.clip.isImage }.count, unpinned.filter(\.clip.isImage).count, history.count - unpinned.count,
                HistoryDays(history.map { (id: $0.id, ts: $0.clip.ts) }).all)
    }

    /// Runs a function of §16; nil for another one. NSNull stands for no result.
    static func vector(_ fn: String, _ o: [String: Any]) -> Any? {
        func json(_ value: some Encodable) -> Any { (try? JSONSerialization.jsonObject(with: JSONEncoder().encode(value))) ?? NSNull() }
        func rule(_ raw: Any?) -> AutoFolder? { (raw as? [String: Any]).flatMap(AutoFolder.clean) }
        let text = o["text"] as? String ?? ""
        var item: AutoFolder.Item {
            let i = o["item"] as? [String: Any] ?? [:]
            return AutoFolder.Item(kinds: (i["kinds"] as? [String] ?? []).compactMap(TextKind.init), texts: i["texts"] as? [String] ?? [], app: i["app"] as? String, src: i["src"] as? String ?? "")
        }
        func day(_ name: String) -> CivilDay { CivilDay(iso: o[name] as? String ?? "") ?? CivilDay(number: 0) }
        switch fn {
        case "kinds": return TextKinds.of(text).map(\.rawValue)
        case "pieces": return TextKinds.pieces(text)
        case "clean_autofolder":
            guard var out = rule(o["rule"]).map({ json(AutoFolderItem(ts: 1, rule: $0)) }) as? [String: Any] else { return NSNull() }
            out["ts"] = nil
            return out
        case "autofolder_key": return rule(o["rule"])?.key ?? ""
        case "choose_autofolder": return AutoFolder.choose((o["rules"] as? [Any] ?? []).compactMap(rule), for: item)?.id ?? NSNull()
        case "terms":
            let words = (o["query"] as? String ?? "").unicodeScalars.split(whereSeparator: GroupRules.isSpace).map(String.init)
            return SearchTerm.terms(words, today: day("today"), first: o["first"] as? Int ?? 1).map { term -> [String: Any] in
                switch term.meaning {
                case .kind(let kind): return ["words": term.words, "kind": kind.rawValue]
                case .days(let days): return ["words": term.words, "from": days.lowerBound.iso, "to": days.upperBound.iso]
                case nil: return ["words": term.words]
                }
            }
        case "rank_item":
            var calendar = Calendar(identifier: .gregorian)
            calendar.timeZone = TimeZone(identifier: "UTC")!
            calendar.firstWeekday = (o["first"] as? Int ?? 1) % 7 + 1
            let i = o["item"] as? [String: Any] ?? [:], noon: Int64 = 43_200_000
            return HistorySearch(o["query"] as? String ?? "", now: day("today").start(in: calendar) + noon, calendar: calendar)
                .rank(keywords: i["keywords"] as? [String] ?? [], fields: i["fields"] as? [String] ?? [], kinds: (i["kinds"] as? [String] ?? []).compactMap(TextKind.init),
                      at: (CivilDay(iso: i["day"] as? String ?? "") ?? CivilDay(number: 0)).start(in: calendar) + noon)?.rawValue ?? NSNull()
        case "digests":
            let days = HistoryDays((o["clips"] as? [[String: Any]] ?? []).map { (id: $0["id"] as? String ?? "", ts: $0["ts"] as? Int64 ?? 0) })
            return ["all": days.all, "items": json(days.items)]
        case "proof":
            guard let key = (o["private"] as? String).flatMap(Hex.decode).flatMap({ try? EphemeralKey(raw: $0) }), let peer = (o["ephemeral"] as? String).flatMap(Base64URL.decode),
                  let transcript = (o["transcript"] as? String).flatMap(Hex.decode), let proof = try? key.proof(to: peer, transcript: transcript) else { return NSNull() }
            return Base64URL.encode(proof)
        case "pairing_link": return PairingInvite(uri: o["uri"] as? String ?? "")?.link ?? NSNull()
        case "read_pairing_link": return PairingInvite.fields(text) ?? NSNull()
        case "nearby":
            guard let key = (o["key"] as? String).flatMap(Hex.decode), let day = o["day"] as? Int64 else { return NSNull() }
            return ["service": NearbyNames.service(key, day: day).uuidString.lowercased(), "tag": NearbyNames.tag(key, day: day, device: o["device"] as? String ?? "")]
        default: return nil
        }
    }
}
