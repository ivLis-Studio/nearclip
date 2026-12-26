import XCTest
@testable import NearclipKit

/// The cases of spec/kinds.json and spec/meaning.json (PROTOCOL.md §16.4 to §16.7, §17.1).
final class TextKindsTests: XCTestCase {
    func testKindsAndPieces() throws {
        let spec = try specVectors("kinds.json")
        for v in try XCTUnwrap(spec["kinds"] as? [[String: Any]]) {
            let text = try XCTUnwrap(v["in"] as? String)
            XCTAssertEqual(TextKinds.of(text).map(\.rawValue), v["out"] as? [String], text)
        }
        for v in try XCTUnwrap(spec["pieces"] as? [[String: Any]]) {
            let text = try XCTUnwrap(v["in"] as? String)
            XCTAssertEqual(TextKinds.pieces(text), v["out"] as? [String], text)
        }
    }

    func testAccounts() throws {
        for v in try XCTUnwrap(specVectors("kinds.json")["accounts"] as? [[String: Any]]) {
            let text = try XCTUnwrap(v["in"] as? String)
            let found = BankAccount.find(in: text).map { ["bank": $0.bank, "number": $0.number, "toss": $0.tossLink?.absoluteString ?? "", "kakaopay": $0.kakaoPayLink?.absoluteString ?? ""] }
            XCTAssertEqual(found, v["out"] as? [[String: String]], text)
        }
    }

    func testRulesOfFolders() throws {
        let spec = try specVectors("kinds.json")
        func item(_ o: Any?) throws -> AutoFolder.Item {
            let o = try XCTUnwrap(o as? [String: Any])
            return AutoFolder.Item(kinds: (o["kinds"] as? [String] ?? []).compactMap(TextKind.init), texts: o["texts"] as? [String] ?? [], app: o["app"] as? String, src: o["src"] as? String ?? "")
        }
        for v in try XCTUnwrap(spec["clean"] as? [[String: Any]]) {
            let given = try XCTUnwrap(v["in"] as? [String: Any]), rule = AutoFolder.clean(given)
            let out = try rule.map { try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(AutoFolderItem(ts: 1, rule: $0))) as? [String: Any]) }.map { $0.filter { $0.key != "ts" } }
            XCTAssertEqual(out as NSDictionary?, (v["out"] as? [String: Any]) as NSDictionary?, "\(given)")
            XCTAssertEqual(rule?.key ?? "", v["key"] as? String, "\(given)")
        }
        // The rules of these cases are clean, apart from an id that says nothing about them.
        func rule(_ o: Any?) throws -> AutoFolder {
            var o = try XCTUnwrap(o as? [String: Any])
            if o["id"] == nil { o["id"] = newNearclipId() }
            return try XCTUnwrap(AutoFolder.clean(o))
        }
        for v in try XCTUnwrap(spec["fits"] as? [[String: Any]]) { XCTAssertEqual(try rule(v["rule"]).fits(item(v["item"])), v["out"] as? Bool, "\(v)") }
        for v in try XCTUnwrap(spec["choose"] as? [[String: Any]]) {
            let rules = try XCTUnwrap(v["rules"] as? [Any]).map(rule)
            XCTAssertEqual(AutoFolder.choose(rules, for: try item(v["item"]))?.id, v["out"] as? String)
        }
    }

    func testWordsThatMeanSomething() throws {
        let spec = try specVectors("meaning.json"), today = try XCTUnwrap(CivilDay(iso: XCTUnwrap(spec["today"] as? String)))
        for (kind, words) in try XCTUnwrap(spec["words"] as? [String: [String]]) {
            for word in words { XCTAssertEqual(SearchTerm.terms(word.components(separatedBy: " "), today: today, first: 1).map(\.meaning), [TextKind(rawValue: kind).map { .kind($0) }], word) }
        }
        for v in try XCTUnwrap(spec["days"] as? [[String: String]]) {
            let days = try XCTUnwrap(CivilDay(iso: v["from"]!))...XCTUnwrap(CivilDay(iso: v["to"]!))
            XCTAssertEqual(SearchTerm.terms(v["word"]!.components(separatedBy: " "), today: today, first: 1).map(\.meaning), [.days(days)], v["word"]!)
        }
        for v in try XCTUnwrap(spec["terms"] as? [[String: Any]]) {
            let query = try XCTUnwrap(v["query"] as? String), today = try XCTUnwrap(CivilDay(iso: XCTUnwrap(v["today"] as? String)))
            let words = query.unicodeScalars.split(whereSeparator: GroupRules.isSpace).map(String.init)
            let out = SearchTerm.terms(words, today: today, first: try XCTUnwrap(v["first"] as? Int)).map { term -> NSDictionary in
                switch term.meaning {
                case .kind(let kind): return ["words": term.words, "kind": kind.rawValue]
                case .days(let days): return ["words": term.words, "from": days.lowerBound.iso, "to": days.upperBound.iso]
                case nil: return ["words": term.words]
                }
            }
            XCTAssertEqual(out, v["out"] as? [NSDictionary], query)
        }
    }

    func testRankWithMeaning() throws {
        let spec = try specVectors("meaning.json")
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try XCTUnwrap(TimeZone(identifier: "Asia/Seoul"))
        calendar.firstWeekday = 2
        /// Noon of a day.
        func time(_ day: Any?) throws -> Int64 { try XCTUnwrap(CivilDay(iso: XCTUnwrap(day as? String))).start(in: calendar) + 43_200_000 }
        let now = try time(spec["today"])
        for v in try XCTUnwrap(spec["rank"] as? [[String: Any]]) {
            let query = try XCTUnwrap(v["query"] as? String), item = try XCTUnwrap(v["item"] as? [String: Any])
            let rank = HistorySearch(query, now: now, calendar: calendar).rank(keywords: item["keywords"] as? [String] ?? [], fields: item["fields"] as? [String] ?? [],
                                                                             kinds: (item["kinds"] as? [String] ?? []).compactMap(TextKind.init), at: try time(item["day"]))
            XCTAssertEqual(rank?.rawValue, v["out"] as? Int, query)
        }
    }

    func testDaysOfTheCalendar() {
        var day = CivilDay(1899, 12, 31)!
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        for _ in 0..<80_000 {
            let c = calendar.dateComponents([.year, .month, .day, .weekday], from: Date(timeIntervalSince1970: Double(day.number) * 86_400))
            guard c.year == day.year, c.month == day.month, c.day == day.day, (c.weekday! + 5) % 7 + 1 == day.weekday, CivilDay(day.year, day.month, day.day) == day else { return XCTFail(day.iso) }
            day = day.advanced(by: 1)
        }
        XCTAssertNil(CivilDay(2026, 2, 29))
        XCTAssertNil(CivilDay(2026, 4, 31))
        XCTAssertNotNil(CivilDay(2024, 2, 29))
    }
}
