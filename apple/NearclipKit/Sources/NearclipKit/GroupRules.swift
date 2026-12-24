import Foundation

/// A kind of thing a device can get (PROTOCOL.md §14.5): copied text, one link, an image, copied files (§12.7) and
/// verification codes (§6.7).
public enum RuleKind: String, Codable, CaseIterable, Sendable {
    case text, link, image, file, code
}

/// Days (1 = Monday) and the minutes of the day between which something has to be copied, `to` not included. `to` before
/// `from` ends on the next day, and equal values mean 24 hours.
public struct RuleTimes: Codable, Hashable, Sendable {
    public var days: [Int]
    public var from: Int
    public var to: Int
    public init(days: [Int], from: Int, to: Int) { self.days = days; self.from = from; self.to = to }
}

/// Which kinds one device of the group gets and at what times (PROTOCOL.md §14.5).
public struct DeviceRule: Codable, Hashable, Sendable {
    /// nil: every kind. Empty: nothing.
    public var kinds: [RuleKind]?
    /// nil: at any time.
    public var when: RuleTimes?
    /// Gets everything at any time, like a device without a rule.
    public var isEmpty: Bool { kinds == nil && when == nil }

    public init(kinds: [RuleKind]? = nil, when: RuleTimes? = nil) { self.kinds = kinds; self.when = when }

    enum CodingKeys: String, CodingKey { case kinds, when }

    /// A kind a later version stored is left out, so that the rest of the state still loads.
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        kinds = try c.decodeIfPresent([String].self, forKey: .kinds)?.compactMap(RuleKind.init)
        when = try c.decodeIfPresent(RuleTimes.self, forKey: .when)
    }

    /// `rule_key` in spec/group_rules.py: "link,image|1,5 540-1080", with "*" for every kind.
    var key: String {
        let hours = when.map { "\($0.days.map(String.init).joined(separator: ",")) \($0.from)-\($0.to)" } ?? ""
        return (kinds.map { $0.map(\.rawValue).joined(separator: ",") } ?? "*") + "|" + hours
    }
}

/// A rule as it is kept and sent: for one device, with the time of its last change. An empty one says that the device has no
/// rule any more.
public struct RuleItem: Codable, Hashable, Sendable {
    public var device: String
    public var ts: Int64
    public var rule: DeviceRule

    init(device: String, ts: Int64, rule: DeviceRule) { self.device = device; self.ts = ts; self.rule = rule }

    /// The newer change wins. Of two at the same moment it is the one with the greater key, so that all devices end up with the same.
    func wins(over other: RuleItem) -> Bool { ts > other.ts || (ts == other.ts && GroupRules.isGreater(rule.key, than: other.rule.key)) }

    enum CodingKeys: String, CodingKey { case device, ts }

    /// The fields of the rule stand next to the others.
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        device = try c.decode(String.self, forKey: .device)
        ts = try c.decode(Int64.self, forKey: .ts)
        rule = try DeviceRule(from: decoder)
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(device, forKey: .device)
        try c.encode(ts, forKey: .ts)
        try rule.encode(to: encoder)
    }
}

/// What the devices of a group agree on (PROTOCOL.md §14.2, §14.5 and §14.6; spec/group_rules.py is the reference,
/// spec/group-rules.json the cases every app passes).
public enum GroupRules {
    // MARK: Names (§14.2)

    private static func isSpace(_ u: Unicode.Scalar) -> Bool {
        switch u.value {
        case 0x09...0x0D, 0x20, 0x85, 0xA0, 0x1680, 0x2000...0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000: return true
        default: return false
        }
    }

    /// Marks that hide or reorder text. The joiner that holds an emoji together is none of them.
    private static func isHidden(_ u: Unicode.Scalar) -> Bool {
        switch u.value {
        case 0x200B, 0x200E, 0x200F, 0xFEFF, 0x202A...0x202E, 0x2060...0x2064, 0x2066...0x2069: return true
        default: return false
        }
    }

    /// Neither a control character nor hidden.
    private static func isShown(_ u: Unicode.Scalar) -> Bool { u.value >= 0x20 && !(0x7F...0x9F).contains(u.value) && !isHidden(u) }

    /// NFC, every run of white space as one space, without control characters and hidden marks, cut to `limit` code
    /// points, without spaces at the ends.
    public static func oneLine(_ text: String, _ limit: Int) -> String {
        var out = String.UnicodeScalarView()
        var count = 0, gap = false
        for u in beginning(of: text, limit).composed.unicodeScalars where count < limit {
            if isSpace(u) {
                gap = count > 0
            } else if isShown(u) {
                if gap {
                    out.append(" ")
                    count += 1
                    gap = false
                    guard count < limit else { break }
                }
                out.append(u)
                count += 1
            }
        }
        if out.last == " " { out.removeLast() }
        return String(out)
    }

    /// As much of a text as `limit` composed characters can need. NFC takes a time that grows with the square of a run of
    /// combining marks, and names come from any page and any device.
    private static func beginning(of text: String, _ limit: Int) -> String {
        var left = limit * 8
        return String(String.UnicodeScalarView(text.unicodeScalars.prefix { u in
            if !isSpace(u), isShown(u) { left -= 1 }
            return left >= 0
        }))
    }

    /// The name of a folder as it is stored, compared and sent. Empty: no folder.
    public static func folderName(_ text: String) -> String { oneLine(text, 40) }

    /// The name of the app something was copied from. Empty: not known.
    public static func appName(_ text: String) -> String { oneLine(text, 60) }

    /// UTF-8 byte order, which decides between two changes of the same moment (§14.3, §14.5).
    static func isGreater(_ a: String, than b: String) -> Bool { b.utf8.lexicographicallyPrecedes(a.utf8) }

    // MARK: What a device gets (§14.5)

    private static let ends = CharacterSet(charactersIn: " \t\r\n")
    /// Upper case spelled out: a case-insensitive match would take a long s (U+017F) for an s.
    private static let link = try! NSRegularExpression(pattern: "\\A[Hh][Tt][Tt][Pp][Ss]?://[^/?#\(TextTools.space)][^\(TextTools.space)]*+\\z")

    /// A text that is one http(s) address of at most 8,192 bytes, apart from spaces around it.
    public static func isLink(_ text: String) -> Bool {
        // Most texts are none, and some are megabytes long.
        guard let first = text.unicodeScalars.first(where: { !ends.contains($0) }), first == "h" || first == "H" else { return false }
        let t = text.trimmingCharacters(in: ends)
        guard t.utf8.count <= 8192 else { return false }
        return link.firstMatch(in: t, range: NSRange(location: 0, length: (t as NSString).length)) != nil
    }

    /// A received rule without what this version does not know, or nil when it is malformed.
    public static func cleanRule(_ item: [String: Any]) -> DeviceRule? {
        func given(_ key: String) -> Any? { item[key].flatMap { $0 is NSNull ? nil : $0 } }
        var rule = DeviceRule()
        if let value = given("kinds") {
            guard let list = value as? [Any] else { return nil }
            let names = Set(list.compactMap { $0 as? String })
            rule.kinds = kinds(RuleKind.allCases.filter { names.contains($0.rawValue) })
        }
        if let value = given("when") {
            guard let when = value as? [String: Any], let list = when["days"] as? [Any], !list.isEmpty,
                  let from = whole(when["from"], 0...1439), let to = whole(when["to"], 0...1439) else { return nil }
            let days = list.compactMap { whole($0, 1...7) }
            guard days.count == list.count else { return nil }
            rule.when = RuleTimes(days: Set(days).sorted(), from: from, to: to)
        }
        return rule
    }

    /// A rule set on this device in the same form; nil when its times make no sense.
    static func cleanRule(_ rule: DeviceRule) -> DeviceRule? {
        var out = DeviceRule(kinds: rule.kinds.flatMap { chosen in kinds(RuleKind.allCases.filter(chosen.contains)) })
        if let when = rule.when {
            guard !when.days.isEmpty, when.days.allSatisfy((1...7).contains), (0...1439).contains(when.from), (0...1439).contains(when.to) else { return nil }
            out.when = RuleTimes(days: Set(when.days).sorted(), from: when.from, to: when.to)
        }
        return out
    }

    /// All of them are the same as no restriction.
    private static func kinds(_ list: [RuleKind]) -> [RuleKind]? { list.count == RuleKind.allCases.count ? nil : list }

    private static func whole(_ value: Any?, _ range: ClosedRange<Int>) -> Int? {
        guard let number = value as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID(), !CFNumberIsFloatType(number),
              range.contains(number.intValue) else { return nil }
        return number.intValue
    }

    /// Whether a device with this rule gets something of `kind` that was copied on `weekday` (1 = Monday) at `minute` of the
    /// day, both in local time. `slack` widens the time by that many minutes at both ends.
    public static func allows(_ rule: DeviceRule, _ kind: RuleKind, weekday: Int, minute: Int, slack: Int = 0) -> Bool {
        if let kinds = rule.kinds, !kinds.contains(kind) { return false }
        guard let when = rule.when else { return true }
        let day = 1440, week = 7 * day
        let length = when.to > when.from ? when.to - when.from : when.to - when.from + day
        let now = (weekday - 1) * day + minute
        return when.days.contains { d in
            let since = now - ((d - 1) * day + when.from - slack)
            return (since % week + week) % week < length + 2 * slack
        }
    }

    // MARK: Files that arrive by themselves (§14.6)

    public enum Reception: String, Sendable {
        case accept
        /// Waits for a connection that is not mobile data.
        case wifi
        /// Waits for the user.
        case ask
    }

    /// What to do with `size` offered bytes. `wifi` and `mobile` are the largest sizes taken without asking: nil takes any
    /// size, 0 none.
    public static func reception(size: Int64, metered: Bool, wifi: Int64?, mobile: Int64?) -> Reception {
        func fits(_ limit: Int64?) -> Bool { limit.map { $0 > 0 && size <= $0 } ?? true }
        guard fits(wifi) else { return .ask }
        return !metered || fits(mobile) ? .accept : .wifi
    }

    private static let version = try! NSRegularExpression(pattern: "\\A([0-9]{1,6})\\.([0-9]{1,6})(?:\\.([0-9]{1,6}))?")

    /// Whether an app version such as "1.6.0" is older than another. An unknown one is.
    public static func isOlder(_ app: String?, than other: String) -> Bool {
        guard let own = numbers(app ?? "") else { return true }
        return own.lexicographicallyPrecedes(numbers(other) ?? [])
    }

    private static func numbers(_ version: String) -> [Int]? {
        let ns = version as NSString
        guard let m = Self.version.firstMatch(in: version, range: NSRange(location: 0, length: ns.length)) else { return nil }
        return (1...3).map { m.range(at: $0).location == NSNotFound ? 0 : Int(ns.substring(with: m.range(at: $0))) ?? 0 }
    }
}
