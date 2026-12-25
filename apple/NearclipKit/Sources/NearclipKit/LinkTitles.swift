import Foundation

/// Which copied links a device opens by itself, and the title and the picture that the page has for previews (PROTOCOL.md §14.4 and
/// §15.3; spec/link_titles.py is the reference, spec/link-titles.json the cases every app passes).
public enum LinkTitles {
    private typealias Scalars = [Unicode.Scalar]

    private static func regex(_ pattern: String, _ options: NSRegularExpression.Options = []) -> NSRegularExpression {
        try! NSRegularExpression(pattern: pattern, options: options)
    }

    private static func firstMatch(_ regex: NSRegularExpression, _ text: String) -> [String?]? {
        let ns = text as NSString
        guard let m = regex.firstMatch(in: text, range: NSRange(location: 0, length: ns.length)) else { return nil }
        return (0..<m.numberOfRanges).map { m.range(at: $0).location == NSNotFound ? nil : ns.substring(with: m.range(at: $0)) }
    }

    // MARK: Which links

    /// Names that only exist inside a network. Asking for them would tell the network about the link.
    private static let privateNames: Set<Substring> = [
        "local", "localhost", "localdomain", "internal", "intranet", "lan", "home", "corp", "private", "test", "invalid", "onion", "arpa",
    ]
    /// Words of links that do something when they are opened, or that open only once.
    private static let once = Set("""
        accept activate activation approve auth callback cancel checkout confirm confirmation decline delete download invite \
        invitation login logout magic magiclink oauth optout otp passcode passwd password pay payment recover recovery reject remove reset \
        rsvp saml secret session sessions signature signin signout sso subscribe ticket token tokens unsubscribe verification verify
        """.split(separator: " "))
    /// Names of query values that carry a secret when the value looks like one.
    private static let secretNames: Set<String> = ["apikey", "code", "credential", "hash", "hmac", "jwt", "key", "pwd", "sid", "sig", "state"]
    private static let space = TextTools.space
    private static let address = regex("\\A([A-Za-z]{5})://([^/?#\(space)]++)([^?#\(space)]*+)(?:\\?([^#\(space)]*+))?(?:#[^\(space)]*+)?\\z")
    private static let uuid = regex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", .caseInsensitive)

    /// The address a device opens for a copied link, without tracking parameters; nil when it leaves the link alone.
    public static func addressToRead(_ text: String) -> String? {
        guard GroupRules.isLink(text) else { return nil }
        let url = TextTools.cleanLink(text) ?? text.trimmingCharacters(in: CharacterSet(charactersIn: " \t\r\n"))
        return isReadable(url) ? url : nil
    }

    /// Whether a device may open this address by itself, also when a page sends it there: https on a public name, and nothing
    /// in it looks as if it worked only once.
    public static func isReadable(_ url: String) -> Bool {
        guard url.utf8.count <= 2048, let parts = firstMatch(address, url), parts[1]?.lowercased() == "https" else { return false }
        // As it is written and as the system asks for it: that turns full-width digits, for one, into the ones of an address.
        guard isPublic(parts[2] ?? ""), let asked = URLComponents(string: url)?.encodedHost, isPublic(asked) else { return false }

        let query = parts[4] ?? "", rest = (parts[3] ?? "") + "?" + query
        let words = rest.lowercased().split { !("a"..."z").contains($0) }
        guard !words.contains(where: once.contains) else { return false }
        for pair in query.split(separator: "&") {
            let halves = pair.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            if halves.count == 2, secretNames.contains(halves[0].lowercased()), halves[1].unicodeScalars.count >= 8, isMixed(halves[1].utf8) { return false }
        }
        // A long run of letters and digits is a key rather than a name. Words of a title are separated.
        let runs = rest.utf8.split { !isDigit($0) && !isLetter($0) }
        guard !runs.contains(where: { $0.count >= 20 && isMixed($0) }) else { return false }
        return firstMatch(uuid, rest) == nil
    }

    /// A name of the public internet on the usual port, rather than an address or a name inside a network.
    private static func isPublic(_ authority: String) -> Bool {
        var host = authority.lowercased()
        if host.hasSuffix(":443") { host.removeLast(4) }
        if host.hasSuffix(".") { host.removeLast() }
        guard !host.unicodeScalars.contains(where: { "@:[]%\\".unicodeScalars.contains($0) || $0.value <= 0x20 }) else { return false }
        let labels = host.split(separator: ".", omittingEmptySubsequences: false)
        guard labels.count >= 2, !labels.contains(where: \.isEmpty), let last = labels.last else { return false }
        return !privateNames.contains(last) && labels.suffix(2) != ["ts", "net"] && !last.utf8.allSatisfy(isDigit) && !last.hasPrefix("0x")
    }

    private static func isDigit(_ b: UInt8) -> Bool { (0x30...0x39).contains(b) }
    private static func isLetter(_ b: UInt8) -> Bool { (0x41...0x5A).contains(b) || (0x61...0x7A).contains(b) }
    private static func isMixed<S: Sequence>(_ bytes: S) -> Bool where S.Element == UInt8 {
        bytes.contains(where: isDigit) && bytes.contains(where: isLetter)
    }

    /// A title that says more than the link itself; nil when there is none.
    public static func usable(_ title: String, for link: String) -> String? {
        func bare(_ text: String) -> String {
            var s = Substring(text.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
            for prefix in ["https://", "http://", "www."] where s.hasPrefix(prefix) { s = s.dropFirst(prefix.count) }
            return String(s.hasSuffix("/") ? s.dropLast() : s)
        }
        let title = GroupRules.oneLine(title, 200), said = bare(title), address = bare(link)
        return said.isEmpty || said == address || said == address.prefix(while: { !"/?#:".contains($0) }) ? nil : title
    }

    // MARK: Pages

    /// How much of a page is read.
    public static let maxPage = 2_097_152

    private enum Charset {
        case utf8, utf16le, utf16be
        case other(String.Encoding)

        static func system(_ encoding: CFStringEncodings) -> Charset {
            .other(String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(encoding.rawValue))))
        }
    }

    private static let charsets: [String: Charset] = {
        let known: [(Charset, String)] = [
            (.utf8, "utf-8 utf8 unicode-1-1-utf-8"), (.utf16le, "utf-16 utf-16le"), (.utf16be, "utf-16be"),
            (.system(.dosKorean), "euc-kr euckr ks_c_5601-1987 ks_c_5601-1989 ksc5601 ksc_5601 korean cp949 ms949 windows-949"),
            (.system(.dosJapanese), "shift_jis shift-jis sjis x-sjis windows-31j ms932 cp932"), (.system(.EUC_JP), "euc-jp x-euc-jp"),
            (.system(.GB_18030_2000), "gb2312 gb_2312-80 gbk x-gbk gb18030 chinese"), (.system(.big5_HKSCS_1999), "big5 big5-hkscs x-x-big5 cn-big5"),
            (.other(.windowsCP1252), "iso-8859-1 iso8859-1 latin1 l1 us-ascii ascii windows-1252 cp1252"), (.system(.isoLatin9), "iso-8859-15 latin-9"),
            (.other(.windowsCP1251), "windows-1251 cp1251"), (.system(.KOI8_R), "koi8-r koi8"),
        ]
        var out: [String: Charset] = [:]
        for (charset, names) in known {
            for name in names.split(separator: " ") { out[String(name)] = charset }
        }
        return out
    }()
    private static let inHeader = regex("charset[\(space)]*=[\(space)]*[\"']?([^\"';,\(space)]+)", .caseInsensitive)
    private static let inPage = regex("<meta[^>]{0,400}?charset[\(space)]*=[\(space)]*[\"']?[\(space)]*([^\"'/>;\(space)]+)", .caseInsensitive)

    private static func charset(_ regex: NSRegularExpression, _ text: String) -> Charset? {
        firstMatch(regex, text)?[1].flatMap { charsets[$0.trimmingCharacters(in: CharacterSet(charactersIn: " \t\"'")).lowercased()] }
    }

    /// The text of a page: byte order mark, then the charset of the Content-Type, then the one in the first 4 KB, else UTF-8.
    private static func decode(_ page: Data, _ contentType: String) -> Scalars {
        let marks: [([UInt8], Charset)] = [([0xEF, 0xBB, 0xBF], .utf8), ([0xFF, 0xFE], .utf16le), ([0xFE, 0xFF], .utf16be)]
        if let (mark, charset) = marks.first(where: { page.starts(with: $0.0) }) { return decode(page.dropFirst(mark.count), as: charset) }
        if let named = charset(inHeader, contentType) { return decode(page, as: named) }
        // A page that says UTF-16 about itself is wrong: that could be read.
        if case .other(let encoding)? = charset(inPage, String(data: page.prefix(4096), encoding: .isoLatin1) ?? "") { return decode(page, as: .other(encoding)) }
        return decode(page, as: .utf8)
    }

    /// Bytes that do not fit become U+FFFD.
    private static func decode(_ data: Data, as charset: Charset) -> Scalars {
        switch charset {
        case .utf8: return Scalars(String(decoding: data, as: UTF8.self).unicodeScalars)
        case .utf16le: return utf16(data) { UInt16($0) | UInt16($1) << 8 }
        case .utf16be: return utf16(data) { UInt16($0) << 8 | UInt16($1) }
        case .other(let encoding):
            // The system gives up on a text with one bad byte, such as a character that is cut in two at the end. "<" is never
            // part of a longer character in these encodings, so only the piece between two of them suffers.
            var out = Scalars()
            var start = data.startIndex
            while start < data.endIndex {
                let end = data[(start + 1)...].firstIndex(of: 0x3C) ?? data.endIndex
                let piece = data[start..<end]
                out += String(data: piece, encoding: encoding).map { Scalars($0.unicodeScalars) } ?? salvage(piece, encoding)
                start = end
            }
            return out
        }
    }

    private static func utf16(_ data: Data, _ unit: (UInt8, UInt8) -> UInt16) -> Scalars {
        let bytes = [UInt8](data)
        let units = stride(from: 0, to: bytes.count - 1, by: 2).map { unit(bytes[$0], bytes[$0 + 1]) }
        return Scalars(String(decoding: units, as: UTF16.self).unicodeScalars) + (bytes.count % 2 == 1 ? ["\u{FFFD}"] : [])
    }

    /// Character by character, for a piece with bytes that do not fit.
    private static func salvage(_ piece: Data, _ encoding: String.Encoding) -> Scalars {
        let bytes = [UInt8](piece)
        var out = Scalars()
        var i = 0
        next: while i < bytes.count {
            if bytes[i] < 0x80 {
                out.append(Unicode.Scalar(bytes[i]))
                i += 1
                continue
            }
            for n in 1...4 where i + n <= bytes.count {
                guard let text = String(bytes: bytes[i..<(i + n)], encoding: encoding), !text.isEmpty else { continue }
                out += text.unicodeScalars
                i += n
                continue next
            }
            out.append("\u{FFFD}")
            i += 1
        }
        return out
    }

    private static let entities: [String: UInt32] = [
        "amp": 0x26, "lt": 0x3C, "gt": 0x3E, "quot": 0x22, "apos": 0x27, "nbsp": 0xA0, "iexcl": 0xA1, "cent": 0xA2, "pound": 0xA3, "yen": 0xA5,
        "sect": 0xA7, "copy": 0xA9, "laquo": 0xAB, "reg": 0xAE, "deg": 0xB0, "middot": 0xB7, "raquo": 0xBB, "iquest": 0xBF, "times": 0xD7,
        "agrave": 0xE0, "aacute": 0xE1, "auml": 0xE4, "ccedil": 0xE7, "egrave": 0xE8, "eacute": 0xE9, "iacute": 0xED, "ntilde": 0xF1,
        "oacute": 0xF3, "ouml": 0xF6, "uacute": 0xFA, "uuml": 0xFC, "szlig": 0xDF, "ndash": 0x2013, "mdash": 0x2014, "lsquo": 0x2018,
        "rsquo": 0x2019, "ldquo": 0x201C, "rdquo": 0x201D, "bull": 0x2022, "hellip": 0x2026, "euro": 0x20AC, "trade": 0x2122,
    ]
    private static let entity = regex("&(?:#([0-9]{1,7})|#[xX]([0-9a-fA-F]{1,6})|([a-z]{2,6}));")

    private static func unescape(_ text: String) -> String {
        let ns = text as NSString
        var out = "", end = 0
        for m in entity.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
            func group(_ i: Int) -> String? { m.range(at: i).location == NSNotFound ? nil : ns.substring(with: m.range(at: i)) }
            guard let value = group(1).flatMap({ UInt32($0) }) ?? group(2).flatMap({ UInt32($0, radix: 16) }) ?? group(3).flatMap({ entities[$0] }) else { continue }
            out += ns.substring(with: NSRange(location: end, length: m.range.location - end))
            out.unicodeScalars.append((value == 0 ? nil : Unicode.Scalar(value)) ?? "\u{FFFD}")
            end = m.range.upperBound
        }
        return out + ns.substring(from: end)
    }

    private static func isBlank(_ u: Unicode.Scalar) -> Bool { u == " " || u == "\t" || u == "\r" || u == "\n" || u == "\u{0C}" }
    private static let skipped: Set<String> = ["script", "style", "svg", "noscript", "template", "textarea", "iframe"]

    /// Where a word (ASCII, lower case) starts at or after an index, in any case.
    private static func find(_ word: String, in t: Scalars, from start: Int) -> Int? {
        let word = word.unicodeScalars.map(\.value)
        guard start + word.count <= t.count else { return nil }
        return (start...(t.count - word.count)).first { i in
            word.indices.allSatisfy { k in
                let v = t[i + k].value
                return v == word[k] || ((0x41...0x5A).contains(v) && v + 0x20 == word[k])
            }
        }
    }

    private static func text(_ t: Scalars, _ range: Range<Int>) -> String { String(String.UnicodeScalarView(t[range])) }

    /// Reads the tag that starts at t[start] == "<": its name, its attributes and where it ends. nil when this is no opening tag.
    private static func tag(_ t: Scalars, at start: Int) -> (name: String, attributes: [String: String], end: Int)? {
        let n = t.count
        func isLetterOrDigit(_ u: Unicode.Scalar) -> Bool { u.isASCII && (isLetter(UInt8(u.value)) || isDigit(UInt8(u.value))) }
        var j = start + 1
        while j < n, isLetterOrDigit(t[j]) { j += 1 }
        guard j > start + 1, isLetter(UInt8(t[start + 1].value)) else { return nil }
        let name = text(t, (start + 1)..<j).lowercased()
        var attributes: [String: String] = [:]
        while j < n, t[j] != ">" {
            if isBlank(t[j]) || t[j] == "/" {
                j += 1
                continue
            }
            let k = j
            while j < n, !isBlank(t[j]), t[j] != "=", t[j] != "/", t[j] != ">" { j += 1 }
            let key = text(t, k..<j).lowercased()
            while j < n, isBlank(t[j]) { j += 1 }
            var value = ""
            if j < n, t[j] == "=" {
                j += 1
                while j < n, isBlank(t[j]) { j += 1 }
                if j < n, t[j] == "\"" || t[j] == "'" {
                    let end = t[(j + 1)...].firstIndex(of: t[j]) ?? n
                    value = text(t, (j + 1)..<end)
                    j = min(end + 1, n)
                } else {
                    let k = j
                    while j < n, !isBlank(t[j]), t[j] != ">" { j += 1 }
                    value = text(t, k..<j)
                }
            }
            if attributes[key] == nil { attributes[key] = value }
        }
        return (name, attributes, min(j + 1, n))
    }

    /// What an HTML page says about itself.
    public struct Page: Sendable {
        fileprivate static let titles = ["og:title", "twitter:title", "title"]
        fileprivate static let pictures = ["og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src"]
        /// The first value of each of these names, as it is written there.
        fileprivate var said: [String: String] = [:]

        /// og:title, else twitter:title, else <title>. Empty when it has none.
        public var title: String { Self.titles.lazy.map { GroupRules.oneLine(unescape(said[$0] ?? ""), 200) }.first { !$0.isEmpty } ?? "" }

        /// The address of its picture, og:image or else twitter:image; nil when it has none that can be asked for. `address`: where the page
        /// came from after all redirects.
        public func picture(from address: String) -> String? {
            Self.pictures.lazy.compactMap { said[$0].flatMap { pictureAddress(unescape($0), on: address) } }.first
        }

        /// Nothing better can follow, so the rest of the page need not be read.
        public var isComplete: Bool { said["og:title"] != nil && Self.pictures.contains { said[$0] != nil } }
    }

    public static func page(_ page: Data, contentType: String) -> Page {
        let t = decode(page.prefix(maxPage), contentType)
        func tagStart(from i: Int) -> Int? { t[i...].firstIndex(of: "<") }
        var found: [String: String] = [:]
        // Not looked for again: a page full of titles without an end would be gone through for each of them.
        var titlesEnd = true
        var next = tagStart(from: 0)
        while let start = next {
            if t[start...].starts(with: "<!--".unicodeScalars) {
                next = find("-->", in: t, from: start + 4).flatMap { tagStart(from: $0 + 3) }
                continue
            }
            guard let tag = tag(t, at: start) else {
                next = tagStart(from: start + 1)
                continue
            }
            var i = tag.end
            if tag.name == "body", Page.titles.contains(where: { found[$0] != nil }) {
                break
            } else if tag.name == "title" {
                let end = titlesEnd ? find("</title", in: t, from: i) : nil
                titlesEnd = end != nil
                if found["title"] == nil { found["title"] = text(t, i..<(end ?? i)) }
                i = end ?? i
            } else if skipped.contains(tag.name) {
                guard let end = find("</" + tag.name, in: t, from: i) else { break }
                i = end
            } else if tag.name == "meta" {
                let named = [tag.attributes["property"], tag.attributes["name"]].lazy.compactMap { $0 }.first { !$0.isEmpty } ?? ""
                let key = named.trimmingCharacters(in: CharacterSet(charactersIn: " \t\r\n\u{0C}")).lowercased()
                if (key != "title" && Page.titles.contains(key)) || Page.pictures.contains(key), found[key] == nil, let content = tag.attributes["content"], !content.isEmpty {
                    found[key] = content
                }
            }
            next = tagStart(from: i)
        }
        return Page(said: found)
    }

    // MARK: The picture of a page

    private static let ownAddress = regex("\\Ahttps://([^/?#]+)([^?#]*)", .caseInsensitive)
    private static let withScheme = regex("\\A([A-Za-z][A-Za-z0-9+.-]*):(.*)\\z")
    private static let withHost = regex("\\A//([^/?]+)")

    /// The address a device asks for a picture that a page names, completed with the address of the page; nil when it does not ask. Like the
    /// page it has to be https on a public name, but it may look like a key: every visitor gets it. http becomes https.
    public static func pictureAddress(_ value: String, on page: String) -> String? {
        let trimmed = value.trimmingCharacters(in: CharacterSet(charactersIn: " \t\r\n\u{0C}"))
        var rest = String(String.UnicodeScalarView(trimmed.unicodeScalars.prefix { $0 != "#" }))
        guard let first = rest.unicodeScalars.first, first != "?", !rest.unicodeScalars.contains(where: { $0 == "\\" || $0.value <= 0x20 || $0.value == 0x7F }),
              let own = firstMatch(ownAddress, page), let host = own[1], let path = own[2] else { return nil }
        if let parts = firstMatch(withScheme, rest) {
            guard ["http", "https"].contains(parts[1]?.lowercased()) else { return nil }
            rest = parts[2] ?? ""
        } else if first != "/" {
            rest = "//" + host + (path.lastIndex(of: "/").map { String(path[...$0]) } ?? "/") + rest
        } else if !rest.utf8.starts(with: "//".utf8) {
            rest = "//" + host + rest
        }
        let address = "https:" + rest
        guard address.utf8.count <= 4096, let authority = firstMatch(withHost, rest)?[1], isPublic(authority),
              let asked = URLComponents(string: address)?.encodedHost, isPublic(asked) else { return nil }
        return address
    }

    /// Whether a device may ask this address for a picture, also when the one before sends it there.
    public static func isPictureAddress(_ address: String) -> Bool { address.lowercased().hasPrefix("https:") && pictureAddress(address, on: address) != nil }

    // MARK: An address to look at

    private static let codes = regex("(?:%[89A-Fa-f][0-9A-Fa-f])+")
    private static let unseen: Set<Unicode.GeneralCategory> = [
        .control, .format, .surrogate, .privateUse, .unassigned, .lineSeparator, .paragraphSeparator, .spaceSeparator,
    ]

    /// An address with its letters of other languages in place of their codes: "/wiki/%EB%8C%80…" is "/wiki/대…". What is no UTF-8, or has something
    /// in it that cannot be seen, stays as it is, and so does everything that means something in an address.
    public static func legible(_ address: String) -> String {
        let ns = address as NSString
        var out = "", end = 0
        for m in codes.matches(in: address, range: NSRange(location: 0, length: ns.length)) {
            let bytes = ns.substring(with: m.range).split(separator: "%").compactMap { UInt8($0, radix: 16) }
            guard let letters = String(bytes: bytes, encoding: .utf8), !letters.unicodeScalars.contains(where: { unseen.contains($0.properties.generalCategory) }) else { continue }
            out += ns.substring(with: NSRange(location: end, length: m.range.location - end)) + letters
            end = m.range.upperBound
        }
        return end == 0 ? address : out + ns.substring(from: end)
    }
}
