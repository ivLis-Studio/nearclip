import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.2, §14.5 and §14.6: what the devices of a group agree on.
final class GroupRulesTests: XCTestCase {
    private func cases(_ name: String) throws -> [[String: Any]] { try XCTUnwrap(specVectors("group-rules.json")[name] as? [[String: Any]]) }

    func testNameVectors() throws {
        for c in try cases("folderNames") {
            let text = try XCTUnwrap(c["in"] as? String), want = try XCTUnwrap(c["out"] as? String)
            XCTAssertEqual(Array(GroupRules.folderName(text).unicodeScalars), Array(want.unicodeScalars), text.debugDescription)
        }
        for c in try cases("links") {
            let text = try XCTUnwrap(c["in"] as? String)
            XCTAssertEqual(GroupRules.isLink(text), c["out"] as? Bool, String(text.prefix(80)))
        }
    }

    func testRuleVectors() throws {
        for c in try cases("clean") {
            let item = try XCTUnwrap(c["in"] as? [String: Any])
            let want = (c["out"] as? [String: Any]).map { NSDictionary(dictionary: $0) }
            let got = try GroupRules.cleanRule(item).flatMap { try JSONSerialization.jsonObject(with: JSONEncoder().encode($0)) as? NSDictionary }
            XCTAssertEqual(got, want, "\(item)")
        }
        for c in try cases("keys") {
            XCTAssertEqual(GroupRules.cleanRule(try XCTUnwrap(c["rule"] as? [String: Any]))?.key, c["key"] as? String)
        }
        for c in try cases("allows") {
            let rule = try XCTUnwrap(GroupRules.cleanRule(XCTUnwrap(c["rule"] as? [String: Any])))
            let kind = try XCTUnwrap(RuleKind(rawValue: XCTUnwrap(c["kind"] as? String)))
            let weekday = try XCTUnwrap(c["weekday"] as? Int), minute = try XCTUnwrap(c["minute"] as? Int)
            XCTAssertEqual(GroupRules.allows(rule, kind, weekday: weekday, minute: minute), c["out"] as? Bool, "\(c)")
            XCTAssertEqual(GroupRules.allows(rule, kind, weekday: weekday, minute: minute, slack: 2), c["slack2"] as? Bool, "\(c)")
        }
        for c in try cases("older") {
            XCTAssertEqual(GroupRules.isOlder(c["app"] as? String, than: try XCTUnwrap(c["than"] as? String)), c["out"] as? Bool, "\(c)")
        }
    }

    func testReceptionVectors() throws {
        for c in try cases("reception") {
            let got = GroupRules.reception(size: try XCTUnwrap(c["size"] as? Int64), metered: try XCTUnwrap(c["metered"] as? Bool),
                                           wifi: c["wifi"] as? Int64, mobile: c["mobile"] as? Int64)
            XCTAssertEqual(got.rawValue, c["out"] as? String, "\(c)")
        }
    }

    /// What JSON has besides the numbers and lists a rule is made of.
    func testMalformedRules() throws {
        func clean(_ json: String) throws -> DeviceRule? {
            GroupRules.cleanRule(try XCTUnwrap(JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any]))
        }
        for bad in [#"{"kinds":{"link":true}}"#, #"{"when":{"days":[true],"from":0,"to":5}}"#, #"{"when":{"days":[1],"from":0.5,"to":5}}"#,
                    #"{"when":{"days":[1],"from":"0","to":5}}"#, #"{"when":{"days":[1],"from":false,"to":5}}"#, #"{"when":{"days":[[1]],"from":0,"to":5}}"#,
                    #"{"when":{"days":[1],"from":9223372036854775807,"to":5}}"#, #"{"when":"always"}"#, #"{"when":{"days":[1e300],"from":0,"to":5}}"#] {
            XCTAssertNil(try clean(bad), bad)
        }
        XCTAssertEqual(try clean(#"{"kinds":["link",7,null,["text"]]}"#), DeviceRule(kinds: [.link]))
        // A rule set here has the same form.
        XCTAssertEqual(GroupRules.cleanRule(DeviceRule(kinds: [.code, .link, .code], when: RuleTimes(days: [7, 1, 7], from: 5, to: 5))),
                       DeviceRule(kinds: [.link, .code], when: RuleTimes(days: [1, 7], from: 5, to: 5)))
        XCTAssertEqual(GroupRules.cleanRule(DeviceRule(kinds: RuleKind.allCases.reversed())), DeviceRule())
        XCTAssertNil(GroupRules.cleanRule(DeviceRule(when: RuleTimes(days: [], from: 0, to: 0))))
    }

    /// The state of the app must load after a later version was here and went away again.
    func testAStoredRuleWithAKindFromALaterVersionLoads() throws {
        let item = try JSONDecoder().decode(RuleItem.self, from: Data(#"{"device":"x","ts":5,"kinds":["link","video"],"when":{"days":[1],"from":0,"to":9}}"#.utf8))
        XCTAssertEqual(item, RuleItem(device: "x", ts: 5, rule: DeviceRule(kinds: [.link], when: RuleTimes(days: [1], from: 0, to: 9))))
        XCTAssertEqual(try JSONDecoder().decode(RuleItem.self, from: JSONEncoder().encode(item)), item)
    }

    func testLongTextsAreQuick() {
        let start = Date()
        let long = String(repeating: "a", count: 4_000_000)
        XCTAssertFalse(GroupRules.isLink("https://example.com/" + long))
        XCTAssertFalse(GroupRules.isLink(String(repeating: " ", count: 4_000_000) + "x"))
        XCTAssertEqual(GroupRules.folderName(String(repeating: " \u{200B}", count: 1_000_000) + long).count, 40)
        // Putting the marks of one letter in order takes the system a time that grows with the square of their number.
        XCTAssertEqual(GroupRules.folderName("e" + String(repeating: "\u{0301}\u{0316}", count: 500_000)).unicodeScalars.count, 40)
        XCTAssertLessThan(Date().timeIntervalSince(start), 5)
    }

    // MARK: Composed text

    /// The system leaves a syllable and the final consonant after it as they are.
    func testHangulIsComposedHoweverItWasTyped() {
        for typed in ["\u{1100}\u{1161}\u{11A8}", "\u{AC00}\u{11A8}", "\u{AC01}"] {
            XCTAssertEqual(Array(GroupRules.folderName(typed).unicodeScalars), ["\u{AC01}"])
            XCTAssertEqual(ContentKey.text(typed), ContentKey.text("각"))
        }
        XCTAssertEqual(Array("\u{1E0B}\u{0323}".composed.unicodeScalars), ["\u{1E0D}", "\u{0307}"])
        XCTAssertEqual(Array("\u{1107}\u{116C}\u{11A7}/".composed.unicodeScalars), ["\u{BD48}", "\u{11A7}", "/"])
    }

    /// Taken in pieces, a text gives the same as at once.
    func testLongTextsAreComposedInPieces() {
        let parts = ["a", " ", "\n", "é", "e\u{0301}", "e\u{0316}\u{0301}", "가", "\u{AC00}\u{11A8}", "\u{1100}\u{1161}\u{11A8}", "\u{1112}", "漢", "か\u{3099}", "👩\u{200D}💻", "\u{0301}"]
        var random = SystemRandomNumberGenerator()
        for _ in 0..<20 {
            let text = (0..<3000).map { _ in parts.randomElement(using: &random)! }.joined()
            XCTAssertEqual(Array(text.composed.unicodeScalars), Array(text.decomposedStringWithCanonicalMapping.precomposedStringWithCanonicalMapping.unicodeScalars))
        }
        XCTAssertEqual("".composed, "")
        let start = Date()
        for hard in ["가나다 ".decomposedStringWithCanonicalMapping, "가나다".decomposedStringWithCanonicalMapping, "\u{0301}\u{0316}"] {
            _ = ContentKey.text(String(repeating: hard, count: 4_000_000 / hard.utf8.count))
        }
        XCTAssertLessThan(Date().timeIntervalSince(start), 60)
    }
}
