import Foundation

/// What an item of the history is (PROTOCOL.md §16.5), for the search, the filters and the folders that fill themselves.
public enum TextKind: String, Codable, CaseIterable, Sendable {
    case text, link, image, color, email, phone, address, date, account
}

/// What a text is, and the pieces it is pasted in (PROTOCOL.md §16.5 and §16.6; spec/kinds.py is the reference, spec/kinds.json the cases
/// every app passes).
public enum TextKinds {
    /// Something longer is a text that mentions a phone number, and not a phone number.
    private static let short = 300
    static let ends = CharacterSet(charactersIn: " \t\r\n")

    static func regex(_ pattern: String) -> NSRegularExpression { try! NSRegularExpression(pattern: pattern) }

    /// Banks of Korea write their numbers with hyphens in many ways, so the text has to say that it is about an account.
    private static let bank = regex("은행|뱅크|농협|신협|수협|축협|새마을금고|우체국|계좌|통장|입금|송금")
    /// The names of banks that are everyday words, too, count right before or after the number.
    private static let name = "(?:국민|신한|우리|하나|기업|산업|씨티|제일|대구|부산|경남|광주|전북|제주|저축|토스|KB|NH|IBK|SC|KDB)"
    private static let nameBefore = regex(name + #"[ :]{0,3}\z"#)
    private static let nameAfter = regex("[ (]{0,3}" + name)
    static let number = regex("(?<![0-9A-Za-z-])[0-9]{2,6}(?:-[0-9]{1,8}){1,3}(?![0-9A-Za-z-])|(?<![0-9A-Za-z-])[0-9]{10,16}(?![0-9A-Za-z-])")
    private static let iban = regex("(?<![0-9A-Za-z])[A-Z]{2}[0-9]{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?(?![0-9A-Za-z])")

    /// A link alone. Any other text is one, and can also be a color or have an address, a number or a date in it.
    public static func of(_ text: String) -> [TextKind] {
        if GroupRules.isLink(text) { return [.link] }
        var out: [TextKind] = [.text]
        // Long texts end here, before anything of them is copied.
        guard !isLong(text) else { return out }
        let t = text.trimmingCharacters(in: ends)
        if TextTools.color(t) != nil { return out + [.color] }
        let found = Set(TextTools.actions(in: t, today: DateComponents(year: 2000, month: 1, day: 1)).map(\.kind))
        out += [(.email, .email), (.phone, .phone), (.address, .address), (.date, .date)].compactMap { (a: TextTools.Action.Kind, k: TextKind) in found.contains(a) ? k : nil }
        if hasAccount(t) { out.append(.account) }
        return out
    }

    /// Without the white space around it.
    static func isLong(_ text: String) -> Bool {
        let all = text.unicodeScalars
        guard let first = all.firstIndex(where: { !ends.contains($0) }), let last = all.lastIndex(where: { !ends.contains($0) }) else { return false }
        return all[first...last].prefix(short + 1).count > short
    }

    /// Whether a short text has the number of a bank account in it.
    private static func hasAccount(_ text: String) -> Bool {
        let whole = NSRange(location: 0, length: (text as NSString).length)
        if iban.matches(in: text, range: whole).contains(where: { isIBAN((text as NSString).substring(with: $0.range)) }) { return true }
        // A phone number stays one, also next to the name of a bank.
        let rest = TextTools.withoutPhoneNumbers(text), ns = rest as NSString
        let said = bank.firstMatch(in: rest, range: whole) != nil
        return number.matches(in: rest, range: whole).contains { m in
            guard isNumber(ns.substring(with: m.range)) else { return false }
            return said || nameBefore.firstMatch(in: rest, range: NSRange(location: 0, length: m.range.location)) != nil
                || nameAfter.firstMatch(in: rest, options: .anchored, range: NSRange(location: m.range.upperBound, length: ns.length - m.range.upperBound)) != nil
        }
    }

    static func isNumber(_ text: String) -> Bool { (10...16).contains(text.utf8.filter { $0 != UInt8(ascii: "-") }.count) }

    private static func isIBAN(_ text: String) -> Bool {
        let s = text.utf8.filter { $0 != UInt8(ascii: " ") }
        guard (15...34).contains(s.count) else { return false }
        return (s[4...] + s[..<4]).reduce(0) { rest, c in
            let value = c < 65 ? Int(c) - 48 : Int(c) - 55
            return (rest * (value < 10 ? 10 : 100) + value) % 97
        } == 1
    }

    // MARK: Pieces to paste one after another (§16.6)

    /// The cells of a text with tabs in it, row by row, the way spreadsheets copy them, or else its lines. Without the white space around
    /// them and without empty ones.
    public static func pieces(_ text: String) -> [String] {
        var t: [Unicode.Scalar] = []
        t.reserveCapacity(text.utf8.count)
        for u in text.unicodeScalars {
            if u == "\n", t.last == "\r" { t[t.count - 1] = "\n" } else { t.append(u) }
        }
        let breaks: (Unicode.Scalar) -> Bool = { $0 == "\n" || $0 == "\r" }
        guard t.contains("\t") else { return t.split(whereSeparator: breaks).compactMap(trimmed) }
        var out: [String] = [], i = 0
        while i <= t.count {
            var end = t[i...].firstIndex { $0 == "\t" || breaks($0) } ?? t.count
            var cell = Array(t[i..<end])
            // A cell with a line break, a tab or a quotation mark stands in quotation marks, and those in it are doubled.
            if let quoted = quotedCell(t, at: i) { (cell, end) = quoted }
            if let piece = trimmed(cell[...]) { out.append(piece) }
            i = end + 1
        }
        return out
    }

    private static func quotedCell(_ t: [Unicode.Scalar], at start: Int) -> (cell: [Unicode.Scalar], end: Int)? {
        guard start < t.count, t[start] == "\"" else { return nil }
        var cell: [Unicode.Scalar] = [], i = start + 1
        while i < t.count {
            if t[i] == "\"" {
                guard i + 1 < t.count, t[i + 1] == "\"" else {
                    let end = i + 1
                    return end == t.count || t[end] == "\t" || t[end] == "\n" || t[end] == "\r" ? (cell, end) : nil
                }
                i += 1
            }
            cell.append(t[i] == "\r" ? "\n" : t[i])
            i += 1
        }
        return nil
    }

    private static func trimmed(_ part: ArraySlice<Unicode.Scalar>) -> String? {
        guard let first = part.firstIndex(where: { !GroupRules.isSpace($0) }), let last = part.lastIndex(where: { !GroupRules.isSpace($0) }) else { return nil }
        return String(String.UnicodeScalarView(part[first...last]))
    }
}

/// A rule that puts what is copied into a folder (PROTOCOL.md §16.4). Of every list that is there one thing has to fit.
public struct AutoFolder: Hashable, Identifiable, Sendable {
    public var id: String
    /// Empty when the rule was deleted.
    public var folder: String
    /// When it was made.
    public var at: Int64
    public var kinds: [TextKind]?
    public var words: [String]?
    public var apps: [String]?
    /// Devices it was copied on.
    public var src: [String]?

    public init(id: String = newNearclipId(), folder: String, at: Int64 = nowMs(), kinds: [TextKind]? = nil, words: [String]? = nil, apps: [String]? = nil, src: [String]? = nil) {
        self.id = id; self.folder = folder; self.at = at; self.kinds = kinds; self.words = words; self.apps = apps; self.src = src
    }

    public static let most = 10

    /// What is known of an item when a rule looks at it.
    public struct Item {
        var kinds: [TextKind]
        var texts: [String]
        var app: String?
        var src: String

        public init(kinds: [TextKind], texts: [String], app: String?, src: String) { self.kinds = kinds; self.texts = texts; self.app = app; self.src = src }

        /// A clip with what was found out about it: the title of a link and the text in an image.
        public init(_ sc: StoredClip, kinds: [TextKind]? = nil) {
            self.init(kinds: kinds ?? Self.kinds(sc), texts: [sc.clip.text, sc.title, sc.imageText].compactMap { $0 }, app: sc.clip.app, src: sc.clip.src)
        }

        public static func kinds(_ sc: StoredClip) -> [TextKind] { sc.clip.isImage ? [.image] : TextKinds.of(sc.clip.text ?? "") }
    }

    /// A rule without what this version does not know, or nil when it is malformed. A list that is there but has nothing left that is known
    /// stays as an empty one, which no item fits.
    public static func clean(_ item: [String: Any]) -> AutoFolder? {
        func given(_ key: String) -> Any? { item[key].flatMap { $0 is NSNull ? nil : $0 } }
        guard let id = (item["id"] as? String).flatMap(uuid) else { return nil }
        let folder = GroupRules.folderName(item["folder"] as? String ?? "")
        var rule = AutoFolder(id: id, folder: folder, at: 0)
        guard !folder.isEmpty else { return rule }
        if let at = item["at"] as? NSNumber, CFGetTypeID(at) != CFBooleanGetTypeID(), !CFNumberIsFloatType(at), Wire.isTime(at.int64Value) { rule.at = at.int64Value }
        if let value = given("kinds") {
            guard let list = value as? [Any] else { return nil }
            let names = Set(list.compactMap { $0 as? String })
            rule.kinds = TextKind.allCases.filter { names.contains($0.rawValue) }
        }
        for (key, path, clean) in [("words", \AutoFolder.words, { GroupRules.oneLine($0, 60) }), ("apps", \.apps, GroupRules.appName), ("src", \.src, { uuid($0) ?? "" })]
            as [(String, WritableKeyPath<AutoFolder, [String]?>, (String) -> String)] {
            guard let value = given(key) else { continue }
            guard let list = value as? [String] else { return nil }
            rule[keyPath: path] = distinct(list.map(clean))
        }
        return rule.lists > 0 ? rule : nil
    }

    /// One made on this device in the same form; nil without a condition.
    func cleaned() -> AutoFolder? {
        var item: [String: Any] = ["id": id, "folder": folder, "at": at]
        item["kinds"] = kinds?.map(\.rawValue)
        item["words"] = words
        item["apps"] = apps
        item["src"] = src
        return Self.clean(item)
    }

    private static func uuid(_ text: String) -> String? { FileTransfers.validID(text) ? text.lowercased() : nil }

    private static func distinct(_ list: [String]) -> [String] {
        var known = Set<String>()
        return Array(list.filter { !$0.isEmpty && known.insert(HistorySearch.fold($0)).inserted }.prefix(most))
    }

    /// How many things it asks for.
    private var lists: Int { [kinds != nil, words != nil, apps != nil, src != nil].filter { $0 }.count }

    /// Decides between two changes of the same moment.
    var key: String {
        let lists = [("kinds", kinds?.map(\.rawValue)), ("words", words), ("apps", apps), ("src", src)]
        return ([folder] + lists.compactMap { name, list in list.map { name + "=" + $0.joined(separator: "\t") } }).joined(separator: "\n")
    }

    public func fits(_ item: Item) -> Bool {
        guard !folder.isEmpty else { return false }
        if let kinds, !kinds.contains(where: item.kinds.contains) { return false }
        if let src, !src.contains(item.src) { return false }
        if let apps, !apps.map(HistorySearch.fold).contains(HistorySearch.fold(item.app ?? "")) { return false }
        guard let words else { return true }
        let texts = item.texts.map(HistorySearch.fold)
        return words.map(HistorySearch.fold).contains { word in texts.contains { Self.has(word, in: $0) } }
    }

    /// By code points. A `Character` can hide the ones it is made of.
    private static func has(_ word: String, in text: String) -> Bool {
        var word = word, text = text
        return text.withUTF8 { t in word.withUTF8 { w in memmem(t.baseAddress, t.count, w.baseAddress, w.count) != nil } }
    }

    /// The rule that an item follows: of those that fit the one that names more, then the one that was made first.
    public static func choose(_ rules: [AutoFolder], for item: Item) -> AutoFolder? {
        rules.filter { $0.fits(item) }.min { ($1.lists, $0.at, $0.id) < ($0.lists, $1.at, $1.id) }
    }
}

/// A rule as it is kept and sent, with the time of its last change.
public struct AutoFolderItem: Codable, Hashable, Sendable {
    public var ts: Int64
    public var rule: AutoFolder

    init(ts: Int64, rule: AutoFolder) { self.ts = ts; self.rule = rule }

    /// The newer change wins. Of two at the same moment it is the one with the greater key, so that all devices end up with the same.
    func wins(over other: AutoFolderItem) -> Bool { ts > other.ts || (ts == other.ts && GroupRules.isGreater(rule.key, than: other.rule.key)) }

    enum CodingKeys: String, CodingKey { case id, ts, at, folder, kinds, words, apps, src }

    /// The fields of the rule stand next to the others.
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        ts = try c.decode(Int64.self, forKey: .ts)
        rule = AutoFolder(id: try c.decode(String.self, forKey: .id), folder: try c.decodeIfPresent(String.self, forKey: .folder) ?? "", at: try c.decodeIfPresent(Int64.self, forKey: .at) ?? 0,
                          kinds: try c.decodeIfPresent([String].self, forKey: .kinds)?.compactMap(TextKind.init), words: try c.decodeIfPresent([String].self, forKey: .words),
                          apps: try c.decodeIfPresent([String].self, forKey: .apps), src: try c.decodeIfPresent([String].self, forKey: .src))
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(rule.id, forKey: .id)
        try c.encode(ts, forKey: .ts)
        guard !rule.folder.isEmpty else { return }
        try c.encode(rule.at, forKey: .at)
        try c.encode(rule.folder, forKey: .folder)
        try c.encodeIfPresent(rule.kinds, forKey: .kinds)
        try c.encodeIfPresent(rule.words, forKey: .words)
        try c.encodeIfPresent(rule.apps, forKey: .apps)
        try c.encodeIfPresent(rule.src, forKey: .src)
    }
}
