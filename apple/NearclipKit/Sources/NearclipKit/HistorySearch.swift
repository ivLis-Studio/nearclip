import Foundation

/// The search in the history and the keywords of its items (PROTOCOL.md §15.2 and §15.4; spec/search.py is the reference,
/// spec/search.json the cases every app passes). Texts are looked through as they are, without a copy of one that is megabytes long.
public struct HistorySearch: Sendable {
    /// How well an item fits. Results come in this order, and within it as usual.
    public enum Rank: Int, CaseIterable, Sendable {
        /// A keyword is exactly this.
        case keyword
        /// A keyword begins with it.
        case beginning
        /// Every word is somewhere in the item.
        case content
        /// Some words only fit by what they mean (§16.7): the kind of the item or its day.
        case meaning
    }

    private let words: [Word]
    /// The words of the search without the # that keywords show in front.
    private let tags: [Word]
    private let whole: Word
    /// The words with what they mean; empty when none means anything. A day is the time from its beginning to its end.
    private let terms: [(words: [Word], kind: TextKind?, time: Range<Int64>?)]

    public init(_ query: String, now: Int64 = nowMs(), calendar: Calendar = .current) {
        let parts = query.unicodeScalars.split(whereSeparator: GroupRules.isSpace).map(String.init)
        words = parts.map(Word.init)
        tags = words.map(\.tag)
        whole = Word(parts.joined(separator: " ")).tag
        let today = CivilDay(Date(timeIntervalSince1970: Double(now) / 1000), in: calendar)
        let terms = SearchTerm.terms(parts, today: today, first: (calendar.firstWeekday + 5) % 7 + 1)
        self.terms = terms.allSatisfy { $0.meaning == nil } ? [] : terms.map { term in
            let words = term.words.map(Word.init)
            switch term.meaning {
            case .kind(let kind): return (words, kind, nil)
            case .days(let days): return (words, nil, days.lowerBound.start(in: calendar)..<days.upperBound.advanced(by: 1).start(in: calendar))
            case nil: return (words, nil, nil)
            }
        }
    }

    public var isEmpty: Bool { words.isEmpty }

    /// How well an item with these keywords and fields fits; nil when it does not. kinds: what it is, only asked for when the search is about
    /// that. at: its ordering time.
    public func rank(keywords: [String], fields: [String], kinds: @autoclosure () -> [TextKind] = [], at: Int64 = 0) -> Rank? {
        guard !isEmpty else { return nil }
        let names = keywords.map(Word.folded)
        if names.contains(whole.scalars) { return .keyword }
        if keywords.contains(where: { whole.begins($0) }) { return .beginning }
        func isIn(_ word: Word) -> Bool {
            let tag = word.tag
            return keywords.contains { tag.found(in: $0) != nil } || fields.contains { word.found(in: $0) != nil }
        }
        if words.allSatisfy(isIn) { return .content }
        guard !terms.isEmpty else { return nil }
        return terms.allSatisfy { $0.time?.contains(at) == true || $0.kind.map(kinds().contains) == true || $0.words.allSatisfy(isIn) } ? .meaning : nil
    }

    /// Whether a keyword is one of those that were looked for.
    public func finds(keyword: String) -> Bool { !isEmpty && (whole.begins(keyword) || tags.contains { $0.found(in: keyword) != nil }) }

    /// The first piece of a text that one of the words stands for, and the text it is in: the same one, with composed characters.
    public func found(in text: String) -> (text: String, range: Range<String.Index>)? { words.lazy.compactMap { $0.found(in: text) }.first }

    /// What one word stands for in a text; nil when it is not in there.
    public static func find(_ word: String, in text: String) -> String? { Word(word).found(in: text).map { String($0.text[$0.range]) } }

    /// A text as it is compared: composed, without capitals and with the usual letters and digits for full-width ones.
    static func fold(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for c in Word.folded(text) { Unicode.Scalar(c).map { out.append($0) } }
        return String(out)
    }

    // MARK: Keywords (§15.2)

    public static let mostKeywords = 8

    /// The keywords of an item as they are stored and sent: one line of at most 20 characters without a # in front, none twice, and at
    /// most 8.
    public static func cleanKeywords(_ list: [String]) -> [String] {
        var out: [String] = [], known: [[UInt32]] = []
        for text in list where out.count < mostKeywords {
            let bare = GroupRules.oneLine(text, 40).unicodeScalars.drop { $0 == "#" || $0 == " " }
            let word = GroupRules.oneLine(String(String.UnicodeScalarView(bare)), 20), folded = Word.folded(word)
            guard !word.isEmpty, !known.contains(folded) else { continue }
            out.append(word)
            known.append(folded)
        }
        return out
    }

    /// Decides between two changes of the same moment.
    static func key(_ keywords: [String]) -> String { keywords.joined(separator: "\n") }
}

/// The letters of a syllable of Korean, and what becomes of them with the next keys.
private enum Hangul {
    static let leads = scalars("ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ")
    private static let vowels = scalars("ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ")
    private static let tails = scalars(" ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ")
    static let none: UInt32 = 0x20
    /// Consonants of two keys. Keyboards make one letter of them when no vowel comes in between.
    static let pairs = Dictionary(uniqueKeysWithValues: ["ㄳㄱㅅ", "ㄵㄴㅈ", "ㄶㄴㅎ", "ㄺㄹㄱ", "ㄻㄹㅁ", "ㄼㄹㅂ", "ㄽㄹㅅ", "ㄾㄹㅌ", "ㄿㄹㅍ", "ㅀㄹㅎ", "ㅄㅂㅅ"].map(scalars).map { ($0[0], ($0[1], $0[2])) })
    /// Vowels that become another one with one more key.
    private static let growing = Dictionary(uniqueKeysWithValues: ["ㅗㅘㅙㅚ", "ㅜㅝㅞㅟ", "ㅡㅢ"].map(scalars).map { ($0[0], $0.dropFirst()) })

    private static func scalars(_ text: String) -> [UInt32] { text.unicodeScalars.map(\.value) }

    static func syllable(_ c: UInt32) -> (lead: UInt32, vowel: UInt32, tail: UInt32)? {
        guard (0xAC00...0xD7A3).contains(c) else { return nil }
        let n = Int(c - 0xAC00)
        return (leads[n / 588], vowels[n % 588 / 28], tails[n % 28])
    }

    /// Whether this is the consonant or a syllable that begins with it.
    static func begins(_ c: UInt32?, with consonant: UInt32) -> Bool { c.map { $0 == consonant || syllable($0)?.lead == consonant } ?? false }

    /// How many characters, one or two, a syllable stands for that can still become these with the next keys: "조" is on the way to "좌",
    /// "달" to "닭" and "각" to "가구". nil when they are something else.
    static func grown(_ syllable: UInt32, _ first: UInt32?, _ second: () -> UInt32?) -> Int? {
        guard let want = Self.syllable(syllable), let have = first.flatMap(Self.syllable), want.lead == have.lead else { return nil }
        if want.tail == none { return have.vowel == want.vowel || growing[want.vowel]?.contains(have.vowel) == true ? 1 : nil }
        guard have.vowel == want.vowel else { return nil }
        if have.tail == want.tail || pairs[have.tail]?.0 == want.tail { return 1 }
        // The last consonant can also be the first one of the next syllable.
        let (stays, goes) = pairs[want.tail] ?? (none, want.tail)
        return have.tail == stays && second().flatMap(Self.syllable)?.lead == goes ? 2 : nil
    }
}

/// One word of a search.
private struct Word: Sendable {
    let scalars: [UInt32]

    init(_ text: String) { scalars = Self.folded(text) }
    private init(scalars: [UInt32]) { self.scalars = scalars }

    var tag: Word { scalars.count > 1 && scalars[0] == 0x23 ? Word(scalars: Array(scalars.dropFirst())) : self }

    static func folded(_ text: String) -> [UInt32] { text.composed.unicodeScalars.map { fold($0.value) } }

    /// Full-width letters and digits as the usual ones, and lower case where that is one character too.
    private static func fold(_ value: UInt32) -> UInt32 {
        let c = (0xFF01...0xFF5E).contains(value) ? value - 0xFEE0 : value
        if c < 0x80 { return (0x41...0x5A).contains(c) ? c + 0x20 : c }
        // Korean, Chinese and Japanese have no capitals.
        guard !(0x2E80...0xD7A3).contains(c), let lower = Unicode.Scalar(c)?.properties.lowercaseMapping.unicodeScalars, lower.count == 1 else { return c }
        return lower.first!.value
    }

    /// Whether a text with this character may have to be composed first (NFC): marks that belong to the character before, the single letters in
    /// Korean file names of a Mac, and everything from scripts where that cannot be told at a glance.
    private static func isLoose(_ c: UInt32) -> Bool {
        switch c {
        case 0..<0x0300, 0x0370..<0x0590, 0x1E00..<0x2126: return false
        case ..<0x212C, 0x2329, 0x232A, 0x3099, 0x309A, 0xA960..<0xA980, 0xAA00..<0xAC00, 0xD7B0..<0xFB50, 0xFE20..<0xFE30, 0x11000..<0x1F000: return true
        default: return false
        }
    }

    func begins(_ text: String) -> Bool {
        let text = text.composed
        return Self.withBytes(text) { match($0, at: 0) } != nil
    }

    func found(in text: String) -> (text: String, range: Range<String.Index>)? {
        guard !scalars.isEmpty else { return nil }
        switch Self.withBytes(text, { search($0, composed: false) }) {
        case .none: return nil
        case .at(let range): return (text, Self.indices(range, in: text))
        case .loose:
            let text = text.composed
            guard case .at(let range) = Self.withBytes(text, { search($0, composed: true) }) else { return nil }
            return (text, Self.indices(range, in: text))
        }
    }

    private enum Outcome { case none, at(Range<Int>), loose }

    private static func withBytes<T>(_ text: String, _ body: (UnsafeBufferPointer<UInt8>) -> T) -> T {
        var text = text
        return text.withUTF8(body)
    }

    private static func indices(_ range: Range<Int>, in text: String) -> Range<String.Index> {
        text.utf8.index(text.startIndex, offsetBy: range.lowerBound)..<text.utf8.index(text.startIndex, offsetBy: range.upperBound)
    }

    private func search(_ bytes: UnsafeBufferPointer<UInt8>, composed: Bool) -> Outcome {
        var i = 0
        while i < bytes.count {
            let start = i
            let c = Self.next(bytes, &i)
            if !composed, Self.isLoose(c) { return .loose }
            // Most places are out of the question after one character.
            guard couldBegin(Self.fold(c)), let end = match(bytes, at: start) else { continue }
            // What was matched ends before a mark that changes its last character.
            var after = end
            if !composed, after < bytes.count, Self.isLoose(Self.next(bytes, &after)) { return .loose }
            return .at(start..<end)
        }
        return .none
    }

    private func couldBegin(_ c: UInt32) -> Bool { c == scalars[0] || scalars[0] >= 0x3131 && c >= 0x3131 }

    /// The character at a place in valid UTF-8. The place moves on to the next one.
    private static func next(_ bytes: UnsafeBufferPointer<UInt8>, _ i: inout Int) -> UInt32 {
        let first = UInt32(bytes[i])
        let more = first < 0x80 ? 0 : first < 0xE0 ? 1 : first < 0xF0 ? 2 : 3
        var c = more == 0 ? first : first & (0x3F >> UInt32(more))
        for k in 1..<(more + 1) { c = c << 6 | UInt32(bytes[i + k] & 0x3F) }
        i += more + 1
        return c
    }

    /// Where the match ends that begins at a place; nil when there is none.
    private func match(_ bytes: UnsafeBufferPointer<UInt8>, at start: Int) -> Int? {
        var i = start
        func peek() -> (c: UInt32, end: Int)? {
            guard i < bytes.count else { return nil }
            var end = i
            let c = Self.fold(Self.next(bytes, &end))
            return (c, end)
        }
        for (k, wanted) in scalars.enumerated() {
            let here = peek()
            if let here, here.c == wanted {
                i = here.end
            } else if let (first, second) = Hangul.pairs[wanted] {
                guard let here, Hangul.begins(here.c, with: first) else { return nil }
                i = here.end
                guard let there = peek(), Hangul.begins(there.c, with: second) else { return nil }
                i = there.end
            } else if let here, Hangul.leads.contains(wanted), Hangul.begins(here.c, with: wanted) {
                i = here.end
            } else {
                guard let here, k == scalars.count - 1 else { return nil }
                i = here.end
                let count = Hangul.grown(wanted, here.c) { peek()?.c }
                return count == 2 ? peek()?.end : count == nil ? nil : i
            }
        }
        return i
    }
}
