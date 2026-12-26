import Foundation

/// An account at a Korean bank, as it stands in a text, to send money to (PROTOCOL.md §17.1; spec/kinds.py is the reference, spec/kinds.json the
/// cases every phone app passes).
public struct BankAccount: Hashable, Sendable {
    /// The code that the banks use among themselves: "088" for 신한.
    public var bank: String
    /// As it is written, with its hyphens.
    public var number: String

    public var digits: String { number.replacingOccurrences(of: "-", with: "") }
    /// What Toss calls the bank. With "국민은행" or "K뱅크" its page stays empty.
    public var bankName: String { Self.banks[bank]?.name ?? bank }

    /// The pages for sending money, with the bank and the number filled in.
    public var tossLink: URL? {
        bankName.addingPercentEncoding(withAllowedCharacters: .alphanumerics).flatMap { URL(string: "supertoss://send?bank=\($0)&accountNo=\(digits)&origin=qr") }
    }
    public var kakaoPayLink: URL? { URL(string: "https://link.kakaopay.com/t/money/to/bank?bank_code=\(bank)&bank_account_number=\(digits)") }

    // MARK: Finding them

    /// How people write the name of a bank.
    private struct Bank {
        let name: String
        let before: NSRegularExpression, after: NSRegularExpression, anywhere: NSRegularExpression

        /// `clear` means the bank wherever it stands. `short` is an everyday word, too, and only counts right before or after the number.
        init(_ name: String, _ clear: String, _ short: String = "") {
            let letter = "[가-힣A-Za-z]", gap = #"[ \t\r\n:;,.()|/\\\[\]-]{0,4}"#
            let names = "(?:" + clear + (short.isEmpty ? "" : "|(?<!\(letter))(?:\(short))(?!\(letter))") + ")"
            self.name = name
            before = TextKinds.regex(names + gap + #"\z"#)
            after = TextKinds.regex(gap + names)
            anywhere = TextKinds.regex(clear)
        }
    }

    private static let banks: [String: Bank] = [
        "002": Bank("산업", "KDB산업(?:은행)?|산업은행", "산업|KDB"), "003": Bank("기업", "IBK기업(?:은행)?|기업은행", "기업|IBK"), "004": Bank("국민", "KB국민(?:은행)?|국민은행", "국민|KB"),
        "007": Bank("수협", "(?:Sh)?수협(?:은행)?"), "011": Bank("농협", "(?:NH)?농협(?:은행)?", "NH"), "020": Bank("우리", "우리은행", "우리"),
        "023": Bank("SC제일", "SC제일(?:은행)?|제일은행", "제일|SC"), "027": Bank("씨티", "한국씨티(?:은행)?|씨티은행", "씨티"), "031": Bank("대구", "iM뱅크|아이엠뱅크|DGB대구(?:은행)?|대구은행", "대구|iM"),
        "032": Bank("부산", "BNK부산(?:은행)?|부산은행", "부산"), "034": Bank("광주", "광주은행", "광주"), "035": Bank("제주", "제주은행", "제주"), "037": Bank("전북", "전북은행", "전북"),
        "039": Bank("경남", "BNK경남(?:은행)?|경남은행", "경남"), "045": Bank("새마을", "새마을금고", "새마을|MG"), "048": Bank("신협", "신협"), "071": Bank("우체국", "우체국(?! ?(?:택배|등기|소포|쇼핑))"),
        "081": Bank("하나", "KEB하나(?:은행)?|하나은행", "하나|KEB"), "088": Bank("신한", "신한은행", "신한"), "089": Bank("케이뱅크", "케이뱅크|K뱅크|케뱅"), "090": Bank("카카오뱅크", "카카오뱅크|카뱅", "카카오"),
        "092": Bank("토스뱅크", "토스뱅크|토뱅", "토스"),
    ]

    /// The accounts in a short text, in reading order and at most three. The bank is the one right before or after the number, or else the only one that
    /// the text names.
    public static func find(in text: String) -> [BankAccount] {
        guard !TextKinds.isLong(text) else { return [] }
        let rest = TextTools.withoutPhoneNumbers(text.trimmingCharacters(in: TextKinds.ends)), ns = rest as NSString
        let numbers = TextKinds.number.matches(in: rest, range: NSRange(location: 0, length: ns.length)).map(\.range).filter { TextKinds.isNumber(ns.substring(with: $0)) }
        guard !numbers.isEmpty else { return [] }
        let named = banks.filter { $0.value.anywhere.firstMatch(in: rest, range: NSRange(location: 0, length: ns.length)) != nil }.keys
        var out: [BankAccount] = [], taken = 0
        for number in numbers {
            // The name behind a number belongs to it, and not to the next one. Of two names the one closer to the number counts.
            let front = NSRange(location: taken, length: number.location - taken), back = NSRange(location: number.upperBound, length: ns.length - number.upperBound)
            let before = banks.compactMap { code, bank in bank.before.firstMatch(in: rest, options: .withTransparentBounds, range: front).map { ($0.range.location, code) } }
            let after = banks.compactMap { code, bank in bank.after.firstMatch(in: rest, options: [.anchored, .withTransparentBounds], range: back).map { ($0.range.upperBound, code) } }
            var bank = before.max(by: <)?.1
            if bank == nil, let behind = after.min(by: <) { (taken, bank) = behind }
            guard let bank = bank ?? (named.count == 1 ? named.first : nil) else { continue }
            let account = BankAccount(bank: bank, number: ns.substring(with: number))
            if !out.contains(account) { out.append(account) }
        }
        return Array(out.prefix(3))
    }
}
