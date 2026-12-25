import Foundation

extension String {
    /// NFC. Taken apart first, because Foundation leaves a syllable and the final consonant after it (U+AC00 U+11A8) as they are. And in
    /// pieces, because it takes a time that grows with the square of the length. Nothing combines with an ASCII character after it, so
    /// a piece starts with one; a text that has none for thousands of characters is cut anywhere. U+11A7 combines with nothing either,
    /// but Foundation drops it after a syllable.
    var composed: String {
        guard utf8.contains(where: { $0 >= 0x80 }) else { return self }
        var out = "", piece = String.UnicodeScalarView(), length = 0
        func finish() {
            out += String(piece).decomposedStringWithCanonicalMapping.precomposedStringWithCanonicalMapping
            piece = String.UnicodeScalarView()
            length = 0
        }
        for u in unicodeScalars {
            if length >= 4000 || (length >= 1000 && u.isASCII) || u == "\u{11A7}" { finish() }
            piece.append(u)
            length += 1
        }
        finish()
        return out
    }
}

/// Clean links, color values, placeholders in snippets and things to act on in a text (PROTOCOL.md §13.7;
/// spec/text_tools.py is the reference, spec/text-tools.json the cases every app passes).
public enum TextTools {
    /// The characters Python's \s stands for; ICU's \s leaves some out.
    static let space = #"\x09-\x0D\x1C-\x20\x85\xA0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000"#
    private static let ends = CharacterSet(charactersIn: " \t\r\n")

    private static func regex(_ pattern: String, _ options: NSRegularExpression.Options = []) -> NSRegularExpression {
        try! NSRegularExpression(pattern: pattern, options: options)
    }

    private static func matches(_ regex: NSRegularExpression, _ text: NSString) -> [NSTextCheckingResult] {
        regex.matches(in: text as String, range: NSRange(location: 0, length: text.length))
    }

    private static func group(_ m: NSTextCheckingResult, _ i: Int, _ text: NSString) -> String? {
        m.range(at: i).location == NSNotFound ? nil : text.substring(with: m.range(at: i))
    }

    // MARK: Links

    private static let tracking: Set<String> = [
        "fbclid", "gclid", "gclsrc", "gbraid", "wbraid", "dclid", "msclkid", "yclid", "twclid", "ttclid", "igshid", "igsh",
        "mc_cid", "mc_eid", "_hsenc", "_hsmi", "__hstc", "__hssc", "__hsfp", "hsctatracking", "mkt_tok", "vero_id", "vero_conv",
        "oly_anon_id", "oly_enc_id", "li_fat_id", "wickedid", "s_cid", "srsltid", "napm", "n_media", "n_query", "n_rank",
        "n_ad_group", "n_ad", "n_keyword_id", "n_keyword", "n_campaign_type", "ref_src", "ref_url", "_branch_match_id",
        "_branch_referrer", "epik",
    ]
    private static let trackingPrefixes = ["utm_", "mtm_", "pk_", "hsa_"]
    private static let trackingByHost: [String: Set<String>] = [
        "youtube.com": ["si", "feature", "pp", "ab_channel"], "music.youtube.com": ["si", "feature"], "youtu.be": ["si", "feature"],
        "open.spotify.com": ["si"], "x.com": ["s", "t"], "twitter.com": ["s", "t"],
        "tiktok.com": ["_t", "_r", "is_from_webapp", "sender_device", "is_copy_url"],
        "coupang.com": ["traceid", "wpcid", "wref", "wtime"],
    ]
    /// Host, query and fragment of a text that is one link. The possessive parts keep a long text from being tried over and over.
    private static let link = regex(#"\Ahttps?://([^/?#"# + space + #"]++)[^?#"# + space + #"]*+\?([^#"# + space + #"]*+)(#[^"# + space + #"]*+)?\z"#,
                                    .caseInsensitive)

    /// The link without its tracking parameters; nil when the text is not one http(s) link or has nothing to remove.
    public static func cleanLink(_ text: String) -> String? {
        let url = text.trimmingCharacters(in: ends) as NSString
        guard let m = matches(link, url).first else { return nil }
        let authority = url.substring(with: m.range(at: 1)).unicodeScalars
        var host = String(authority.split(separator: "@", omittingEmptySubsequences: false).last!.prefix { $0 != ":" }).lowercased()
        for prefix in ["www.", "m."] where host.hasPrefix(prefix) { host.removeFirst(prefix.count) }
        let own = trackingByHost[host] ?? []
        let query = m.range(at: 2)
        let pieces = url.substring(with: query).unicodeScalars.split(separator: "&", omittingEmptySubsequences: false)
        let kept = pieces.filter { piece in
            let name = String(piece.prefix { $0 != "=" }).lowercased()
            return !tracking.contains(name) && !own.contains(name) && !trackingPrefixes.contains { name.hasPrefix($0) }
        }.map { String($0) }
        guard kept.count < pieces.count else { return nil }
        return url.substring(to: query.location - 1) + (kept.contains { !$0.isEmpty } ? "?" + kept.joined(separator: "&") : "")
            + (group(m, 3, url) ?? "")
    }

    // MARK: Colors

    /// A color as the three texts to copy, and its channels from 0 to 255.
    public struct ColorValues: Hashable, Sendable {
        public var hex, rgb, hsl: String
        public var red, green, blue, alpha: Int
    }

    /// The values of a text that is one CSS color: a hex code, rgb(), rgba(), hsl() or hsla(). Otherwise nil.
    public static func color(_ text: String) -> ColorValues? {
        guard let (r, g, b, a) = channels(text) else { return nil }
        let hi = max(r, g, b), lo = min(r, g, b)
        let l = Double(hi + lo) / 510, d = Double(hi - lo) / 255
        let s = hi == lo ? 0 : d / (1 - abs(2 * l - 1))
        let h: Double
        if hi == lo { h = 0 }
        else if hi == r { h = 60 * remainder(Double(g - b) / Double(hi - lo), 6) }
        else if hi == g { h = 60 * (Double(b - r) / Double(hi - lo) + 2) }
        else { h = 60 * (Double(r - g) / Double(hi - lo) + 4) }
        let hsl = "\(nearest(h) % 360), \(nearest(s * 100))%, \(nearest(l * 100))%"
        var hex = String(format: "#%02X%02X%02X", r, g, b)
        guard a < 255 else { return ColorValues(hex: hex, rgb: "rgb(\(r), \(g), \(b))", hsl: "hsl(\(hsl))", red: r, green: g, blue: b, alpha: a) }
        hex += String(format: "%02X", a)
        let percent = nearest(Double(a) / 255 * 100)
        let alpha = percent % 100 == 0 ? "\(percent / 100)" : "\(Double(percent) / 100)"
        return ColorValues(hex: hex, rgb: "rgba(\(r), \(g), \(b), \(alpha))", hsl: "hsla(\(hsl), \(alpha))", red: r, green: g, blue: b, alpha: a)
    }

    private static func nearest(_ x: Double) -> Int { Int((x + 0.5).rounded(.down)) }

    /// Never negative, like Python's %.
    private static func remainder(_ x: Double, _ n: Double) -> Double {
        let r = x.truncatingRemainder(dividingBy: n)
        return r < 0 ? r + n : r
    }

    private static func channels(_ text: String) -> (Int, Int, Int, Int)? {
        let t = text.trimmingCharacters(in: ends).lowercased()
        if t.hasPrefix("#") {
            var digits = Array(t.utf8.dropFirst())
            guard (3...8).contains(digits.count), digits.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else { return nil }
            if digits.count <= 4 { digits = digits.flatMap { [$0, $0] } }
            if digits.count == 6 { digits += Array("ff".utf8) }
            guard digits.count == 8, let v = Int(String(decoding: digits, as: UTF8.self), radix: 16) else { return nil }
            return (v >> 24, v >> 16 & 255, v >> 8 & 255, v & 255)
        }
        guard t.hasSuffix(")"), let name = ["rgb(", "rgba(", "hsl(", "hsla("].first(where: { t.hasPrefix($0) }) else { return nil }
        let body = t.dropFirst(name.count).dropLast()
        guard !body.unicodeScalars.contains(where: { $0 == "(" || $0 == ")" }), let parts = components(body), let a = alpha(parts) else { return nil }
        if name.hasPrefix("rgb") {
            let c = parts.prefix(3).map { x -> Int? in
                if x.hasSuffix("%") { return number(x.dropLast(), upTo: 100).map { nearest($0 * 255 / 100) } }
                return number(x, upTo: 255).map { nearest($0) }
            }
            guard let r = c[0], let g = c[1], let b = c[2] else { return nil }
            return (r, g, b, a)
        }
        guard let hue = number(parts[0].hasSuffix("deg") ? parts[0].dropLast(3) : parts[0], upTo: 360),
              parts[1].hasSuffix("%"), let s = number(parts[1].dropLast(), upTo: 100).map({ $0 / 100 }),
              parts[2].hasSuffix("%"), let l = number(parts[2].dropLast(), upTo: 100).map({ $0 / 100 }) else { return nil }
        func channel(_ n: Double) -> Int {
            let k = remainder(n + remainder(hue, 360) / 30, 12)
            return nearest((l - s * min(l, 1 - l) * max(-1, min(k - 3, 9 - k, 1))) * 255)
        }
        return (channel(0), channel(8), channel(4), a)
    }

    /// Three values, or four with the alpha value: "1, 2, 3, .5" or "1 2 3 / .5".
    private static func components(_ body: Substring) -> [Substring]? {
        var parts: [Substring]
        if body.contains(",") {
            parts = body.split(separator: ",", maxSplits: 4, omittingEmptySubsequences: false).map(trimmed)
        } else {
            let halves = body.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false)
            parts = trimmed(halves.first ?? "").split(maxSplits: 4, whereSeparator: \.isWhitespace)
            if halves.count == 2, case let last = trimmed(halves[1]), !last.isEmpty { parts.append(last) }
        }
        return parts.count == 3 || parts.count == 4 ? parts : nil
    }

    private static func trimmed(_ s: Substring) -> Substring {
        var s = s.drop(while: \.isWhitespace)
        while s.last?.isWhitespace == true { s.removeLast() }
        return s
    }

    private static func alpha(_ parts: [Substring]) -> Int? {
        guard parts.count == 4 else { return 255 }
        if parts[3].hasSuffix("%") { return number(parts[3].dropLast(), upTo: 100).map { nearest($0 / 100 * 255) } }
        return number(parts[3], upTo: 1).map { nearest($0 * 255) }
    }

    private static let decimal = regex(#"\A(?:[0-9]{1,3}(?:\.[0-9]{1,4})?|\.[0-9]{1,4})\z"#)

    private static func number(_ s: Substring, upTo limit: Double) -> Double? {
        guard s.utf8.count <= 8, !matches(decimal, String(s) as NSString).isEmpty, let v = Double("0\(s)"), v <= limit else { return nil }
        return v
    }

    // MARK: Placeholders in snippets

    private static let placeholder = regex(#"\{\{(date|time|weekday|clipboard)\}\}|\{(date|time|weekday|clipboard)\}"#)

    /// Whether fill changes the text.
    public static func hasPlaceholder(_ text: String) -> Bool {
        placeholder.firstMatch(in: text, range: NSRange(location: 0, length: (text as NSString).length)) != nil
    }

    /// Replaces {date}, {time}, {weekday} and {clipboard}. Doubled braces keep the word: {{date}} becomes {date}.
    public static func fill(_ text: String, values: [String: String]) -> String {
        let ns = text as NSString
        var out = "", end = 0
        for m in matches(placeholder, ns) {
            out += ns.substring(with: NSRange(location: end, length: m.range.location - end))
            out += group(m, 1, ns).map { "{" + $0 + "}" } ?? group(m, 2, ns).flatMap { values[$0] } ?? ""
            end = m.range.location + m.range.length
        }
        return out + ns.substring(from: end)
    }

    // MARK: Things to act on

    /// The same text with dots in place of the phone numbers in it.
    static func withoutPhoneNumbers(_ text: String) -> String {
        let out = NSMutableString(string: text)
        for m in matches(phone, text as NSString) { out.replaceCharacters(in: m.range, with: String(repeating: ".", count: m.range.length)) }
        return out as String
    }

    /// The day that a text means which is one date and nothing else. Without a year it is the last such day.
    static func day(in text: String, today: CivilDay) -> CivilDay? {
        let ns = text as NSString, whole = NSRange(location: 0, length: ns.length)
        for d in dates {
            guard let m = d.pattern.firstMatch(in: text, options: .anchored, range: whole), m.range.length == ns.length else { continue }
            guard let written = group(m, d.month, ns), let month = Int(written) ?? months.firstIndex(of: written.prefix(3).lowercased()).map({ $0 + 1 }),
                  let day = group(m, d.day, ns).flatMap({ Int($0) }) else { return nil }
            if let year = group(m, d.year, ns).flatMap({ Int($0) }) { return CivilDay(year, month, day) }
            // February 29 can be a few years back.
            return (0...8).lazy.compactMap { CivilDay(today.year - $0, month, day) }.first { $0 <= today }
        }
        return nil
    }

    /// A link, an email address, a phone number, a Korean road address or a date ("2026-12-31", "2026-12-31T15:30") in a text.
    public struct Action: Hashable, Sendable {
        public enum Kind: String, Sendable { case url, email, phone, address, date }
        public var kind: Kind
        public var value: String
        public init(kind: Kind, value: String) { self.kind = kind; self.value = value }
    }

    private static let url = regex(#"https?://[^<>"'`"# + space + #"]{4,2000}"#, .caseInsensitive)
    private static let email = regex(#"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\.[A-Za-z0-9-]{1,63})*\.[A-Za-z]{2,24}(?![A-Za-z0-9-])"#)
    private static let phone = regex([
        #"(?<![0-9A-Za-z+])\+[1-9](?:[ .()-]{0,3}[0-9]){7,14}(?![0-9A-Za-z])"#,
        #"(?<![0-9A-Za-z+.-])\(?0[0-9]{1,2}\)?[ .-]?[0-9]{3,4}[ .-]?[0-9]{4}(?![0-9A-Za-z-])"#,
        #"(?<![0-9A-Za-z+.-])1[568][0-9]{2}-[0-9]{4}(?![0-9A-Za-z-])"#,
        #"(?<![0-9A-Za-z+.-])\(?[2-9][0-9]{2}\)?[ .-][2-9][0-9]{2}[ .-][0-9]{4}(?![0-9A-Za-z-])"#,
    ].joined(separator: "|"))
    private static let address = regex(
        #"(?<![가-힣])(?:[가-힣]{2,7}(?:특별자치시|특별자치도|특별시|광역시|도|시)[ ]+)?(?:[가-힣]{1,6}[시군구][ ]+){1,2}"#
            + #"(?:[가-힣]{1,6}[읍면][ ]+)?[가-힣0-9·.]{1,20}(?:로|길)(?:[ ]?[0-9]{1,4}번?길)?[ ]?[0-9]{1,5}(?:-[0-9]{1,5})?(?![0-9])"#)

    private static let months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"]
    private static let monthName = #"(Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?"#
        + #"|Nov(?:ember)?|Dec(?:ember)?)\.?"#
    /// Each with the groups that hold the year (may be missing), the month and the day.
    private static let dates: [(pattern: NSRegularExpression, year: Int, month: Int, day: Int)] = [
        (regex(#"(?<![0-9])(20[0-9]{2})[ ]?[./-][ ]?(1[0-2]|0?[1-9])[ ]?[./-][ ]?(3[01]|[12][0-9]|0?[1-9])(?![0-9])\.?"#), 1, 2, 3),
        (regex(#"(?<![0-9])(?:(20[0-9]{2})[ ]?[년年][ ]?)?(1[0-2]|0?[1-9])[ ]?[월月][ ]?(3[01]|[12][0-9]|0?[1-9])[ ]?[일日号號]"#), 1, 2, 3),
        (regex(#"(?<![A-Za-z])"# + monthName + #"[ ](3[01]|[12][0-9]|0?[1-9])(?:st|nd|rd|th)?(?![0-9])(?:,?[ ](20[0-9]{2})(?![0-9]))?"#, .caseInsensitive), 3, 1, 2),
        (regex(#"(?<![0-9])(3[01]|[12][0-9]|0?[1-9])(?:st|nd|rd|th)?[ ]"# + monthName + #"(?![A-Za-z])(?:,?[ ](20[0-9]{2})(?![0-9]))?"#, .caseInsensitive), 3, 2, 1),
    ]
    private static let clock = regex(
        #"(?:[ ]?\([^()]{1,4}\))?[ ,T]{0,3}(?:at[ ])?(?:(오전|오후|午前|午後|上午|下午)[ ]?)?([01]?[0-9]|2[0-3])"#
            + #"(?::([0-5][0-9])|[ ]?[시時时点點](?:[ ]?([0-5]?[0-9])[ ]?[분分])?)(?:[ ]?(AM|PM)(?![A-Za-z]))?"#, .caseInsensitive)
    private static let afternoon: Set<String> = ["오후", "午後", "下午", "pm"]
    private static let morning: Set<String> = ["오전", "午前", "上午", "am"]

    /// What a text offers to do, in reading order and at most five. today (year, month, day) decides the year of a date without one.
    public static func actions(in text: String, today: DateComponents) -> [Action] {
        guard text.utf8.count <= 10_000 else { return [] }
        let ns = text as NSString
        var found: [(start: Int, end: Int, action: Action)] = []
        // Earlier kinds win where two overlap.
        func add(_ start: Int, _ end: Int, _ kind: Action.Kind, _ value: String) {
            guard found.allSatisfy({ end <= $0.start || start >= $0.end }) else { return }
            found.append((start, end, Action(kind: kind, value: value)))
        }
        for m in matches(url, ns) {
            let link = withoutPunctuation(ns.substring(with: m.range))
            if link.unicodeScalars.count > 10 { add(m.range.location, m.range.location + link.utf16.count, .url, link) }
        }
        for m in matches(email, ns) { add(m.range.location, m.range.upperBound, .email, ns.substring(with: m.range)) }
        for m in matches(phone, ns) {
            let written = ns.substring(with: m.range)
            let digits = String(decoding: written.utf8.filter { (48...57).contains($0) }, as: UTF8.self)
            add(m.range.location, m.range.upperBound, .phone, (written.hasPrefix("+") ? "+" : "") + digits)
        }
        for m in matches(address, ns) { add(m.range.location, m.range.upperBound, .address, ns.substring(with: m.range)) }
        for d in dates {
            for m in matches(d.pattern, ns) {
                guard let day = date(year: group(m, d.year, ns), month: group(m, d.month, ns), day: group(m, d.day, ns), today: today) else { continue }
                let hour = time(after: m.range.upperBound, in: ns)
                add(m.range.location, hour.end, .date, day + hour.text)
            }
        }
        var out: [Action] = []
        for f in found.sorted(by: { $0.start < $1.start }) where !out.contains(f.action) { out.append(f.action) }
        return Array(out.prefix(5))
    }

    /// A link in running text ends before the punctuation after it, and before a bracket that it did not open.
    private static func withoutPunctuation(_ link: String) -> String {
        var u = Substring(link).unicodeScalars
        let opened = u.reduce(0) { $0 + ($1 == "(" ? 1 : 0) }
        var closed = u.reduce(0) { $0 + ($1 == ")" ? 1 : 0) }
        while let c = u.last {
            if c == ")" && opened < closed { closed -= 1 }
            else if !".,;:!?'\"`»”’…]}".unicodeScalars.contains(c) { break }
            u.removeLast()
        }
        return String(u)
    }

    /// "2026-12-31". Without a year it is the next such day, today included. Nil when there is no such day.
    private static func date(year: String?, month: String?, day: String?, today: DateComponents) -> String? {
        guard let month, let m = Int(month) ?? months.firstIndex(of: month.prefix(3).lowercased()).map({ $0 + 1 }), let d = day.flatMap({ Int($0) }) else { return nil }
        func exists(_ y: Int) -> Bool {
            let leap = y % 4 == 0 && (y % 100 != 0 || y % 400 == 0)
            return y > 0 && d <= [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31][m - 1]
        }
        var y = year.flatMap { Int($0) } ?? today.year ?? 0
        guard exists(y) else { return nil }
        if year == nil, (m, d) < (today.month ?? 1, today.day ?? 1) {
            y += 1
            guard exists(y) else { return nil }
        }
        return String(format: "%04d-%02d-%02d", y, m, d)
    }

    /// "T15:30" for a time right after a date, otherwise nothing, and where the date with it ends.
    private static func time(after end: Int, in ns: NSString) -> (text: String, end: Int) {
        guard let m = clock.firstMatch(in: ns as String, options: .anchored, range: NSRange(location: end, length: ns.length - end)),
              var hour = group(m, 2, ns).flatMap({ Int($0) }) else { return ("", end) }
        let minute = (group(m, 3, ns) ?? group(m, 4, ns)).flatMap { Int($0) } ?? 0
        let half = (group(m, 1, ns) ?? group(m, 5, ns) ?? "").lowercased()
        if afternoon.contains(half) && hour < 12 { hour += 12 }
        if morning.contains(half) && hour == 12 { hour = 0 }
        return (String(format: "T%02d:%02d", hour, minute), m.range.upperBound)
    }
}
