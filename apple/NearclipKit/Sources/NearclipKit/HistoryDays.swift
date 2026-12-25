import Foundation

/// One day of a history: how many clips it has and what they are (PROTOCOL.md §16.3).
struct DayDigest: Codable, Hashable {
    /// Days since 1970, from the time of the clips at their origin.
    var d: Int64
    var n: Int
    var x: String
}

/// What two devices compare to find out what one of them lacks (PROTOCOL.md §16.3; spec/devices.py is the reference).
struct HistoryDays: Equatable {
    /// Newest first.
    var items: [DayDigest]
    /// One value for all of it.
    var all: String

    static func of(_ ts: Int64) -> Int64 { ts / 86_400_000 }

    init(_ clips: some Sequence<(id: String, ts: Int64)>) {
        var days: [Int64: [String]] = [:]
        for clip in clips { days[Self.of(clip.ts), default: []].append(clip.id) }
        items = days.keys.sorted(by: >).map { d in DayDigest(d: d, n: days[d]!.count, x: Self.short(days[d]!.sorted().joined(separator: "\n"))) }
        all = Self.short(items.map { "\($0.d) \($0.x)" }.joined(separator: "\n"))
    }

    private static func short(_ text: String) -> String { Hex.encode(NCCrypto.sha256(Data(text.utf8)).prefix(8)) }
}
