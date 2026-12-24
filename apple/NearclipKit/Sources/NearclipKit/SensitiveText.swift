import Foundation

/// Finds card numbers, API keys and tokens, private keys and Korean registration numbers in copied text
/// (PROTOCOL.md §12.6; spec/sensitive.py is the reference, spec/sensitive-vectors.json the cases every app passes).
/// Patterns are case-sensitive and use ASCII [0-9] only.
public enum SensitiveText {
    /// Sensitive clips are deleted this long after their local ordering time on every device.
    public static let lifetime: Int64 = 600_000
    /// They leave a clipboard this long after they came onto it (§14.8).
    public static let clipboardLifetime: Int64 = 180_000
    static let maxBytes = 8192
    private static let trim = CharacterSet(charactersIn: "\t\n\u{0B}\u{0C}\r ")

    private static let privateKey = regex("-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----")
    private static let tokenAlternatives = [
        "sk-[A-Za-z0-9_-]{20,}",
        "gh[pousr]_[A-Za-z0-9]{36,}",
        "github_pat_[A-Za-z0-9_]{22,}",
        "glpat-[A-Za-z0-9_-]{20,}",
        "xox[abprs]-[A-Za-z0-9-]{10,}",
        "(?:AKIA|ASIA)[A-Z0-9]{16}",
        "AIza[A-Za-z0-9_-]{35}",
        "ya29\\.[A-Za-z0-9_-]{20,}",
        "(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}",
        "npm_[A-Za-z0-9]{36}",
        "pypi-[A-Za-z0-9_-]{50,}",
        "hf_[A-Za-z0-9]{30,}",
        "SG\\.[A-Za-z0-9_-]{16,}\\.[A-Za-z0-9_-]{16,}",
        "eyJ[A-Za-z0-9_-]{8,}\\.eyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}",
        "[0-9]{8,10}:AA[A-Za-z0-9_-]{33}",
    ]
    private static let token = regex("(?<![A-Za-z0-9_-])(?:" + tokenAlternatives.joined(separator: "|") + ")(?![A-Za-z0-9_-])")
    private static let cardCandidates: [NSRegularExpression] = {
        var out = [regex("(?<![0-9A-Za-z])[0-9]{13,19}(?![0-9A-Za-z])")]
        for s in [" ", "-"] {
            out.append(regex("(?<![0-9A-Za-z])[0-9]{4}(?:\(s)[0-9]{4}){2,3}(?:\(s)[0-9]{1,4})?(?![0-9A-Za-z])"))
            out.append(regex("(?<![0-9A-Za-z])[0-9]{4}\(s)[0-9]{6}\(s)[0-9]{4,5}(?![0-9A-Za-z])"))
        }
        return out
    }()
    private static let cardPrefix = regex("^(?:4|5[1-5]|2[2-7]|3|6|9)")
    private static let rrn = regex("(?<![0-9])[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])-[1-8][0-9]{6}(?![0-9])")

    private static func regex(_ pattern: String) -> NSRegularExpression {
        try! NSRegularExpression(pattern: pattern)
    }

    /// `card`, `token`, `privatekey`, `rrn`, or nil. The first matching rule wins.
    public static func detect(_ text: String) -> String? {
        let t = text.trimmingCharacters(in: trim)
        guard !t.isEmpty, t.utf8.count <= maxBytes else { return nil }
        let ns = t as NSString
        let all = NSRange(location: 0, length: ns.length)
        if privateKey.firstMatch(in: t, range: all) != nil { return "privatekey" }
        if token.firstMatch(in: t, range: all) != nil { return "token" }
        for pattern in cardCandidates {
            for m in pattern.matches(in: t, range: all) where isCard(ns.substring(with: m.range)) { return "card" }
        }
        if rrn.firstMatch(in: t, range: all) != nil { return "rrn" }
        return nil
    }

    /// The digits of the first card number in a text, for "Card number •••• 4242"; nil when there is none.
    public static func cardNumber(in text: String) -> String? {
        let t = text.trimmingCharacters(in: trim)
        let ns = t as NSString
        let all = NSRange(location: 0, length: ns.length)
        for pattern in cardCandidates {
            for m in pattern.matches(in: t, range: all) {
                let candidate = ns.substring(with: m.range)
                if isCard(candidate) { return candidate.filter { $0 != " " && $0 != "-" } }
            }
        }
        return nil
    }

    static func isCard(_ candidate: String) -> Bool {
        let digits = candidate.filter { $0 != " " && $0 != "-" }
        guard (13...19).contains(digits.count), luhn(digits) else { return false }
        return cardPrefix.firstMatch(in: digits, range: NSRange(location: 0, length: (digits as NSString).length)) != nil
    }

    static func luhn(_ digits: String) -> Bool {
        var total = 0
        for (i, ch) in digits.unicodeScalars.reversed().enumerated() {
            var d = Int(ch.value) - 48
            guard (0...9).contains(d) else { return false }
            if i % 2 == 1 {
                d *= 2
                if d > 9 { d -= 9 }
            }
            total += d
        }
        return total % 10 == 0
    }
}
