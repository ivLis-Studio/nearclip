import XCTest
@testable import NearclipKit

/// PROTOCOL.md §13.7: every case in spec/text-tools.json, and what the vectors leave open.
final class TextToolsTests: XCTestCase {
    private let today = DateComponents(year: 2026, month: 12, day: 24)

    func testLinkVectors() throws {
        let cases = try XCTUnwrap(specVectors("text-tools.json")["links"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 24)
        for c in cases {
            let text = c["in"] as! String
            XCTAssertEqual(TextTools.cleanLink(text), c["out"] as? String, text)
        }
    }

    func testColorVectors() throws {
        let cases = try XCTUnwrap(specVectors("text-tools.json")["colors"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 28)
        for c in cases {
            let text = c["in"] as! String
            XCTAssertEqual(TextTools.color(text).map { ["hex": $0.hex, "rgb": $0.rgb, "hsl": $0.hsl] }, c["out"] as? [String: String], text)
        }
    }

    func testPlaceholderVectors() throws {
        let section = try XCTUnwrap(specVectors("text-tools.json")["placeholders"] as? [String: Any])
        let values = try XCTUnwrap(section["values"] as? [String: String])
        let cases = try XCTUnwrap(section["cases"] as? [[String: String]])
        XCTAssertGreaterThanOrEqual(cases.count, 8)
        for c in cases {
            XCTAssertEqual(TextTools.fill(c["in"]!, values: values), c["out"], c["in"]!)
            XCTAssertEqual(TextTools.hasPlaceholder(c["in"]!), c["in"] != c["out"], c["in"]!)
        }
    }

    func testActionVectors() throws {
        let section = try XCTUnwrap(specVectors("text-tools.json")["actions"] as? [String: Any])
        let day = try XCTUnwrap(section["today"] as? String).split(separator: "-").compactMap { Int($0) }
        let cases = try XCTUnwrap(section["cases"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 37)
        for c in cases {
            let text = c["in"] as! String
            let found = TextTools.actions(in: text, today: DateComponents(year: day[0], month: day[1], day: day[2]))
            XCTAssertEqual(found.map { ["kind": $0.kind.rawValue, "value": $0.value] }, c["out"] as? [[String: String]], text)
        }
    }

    func testColorChannels() throws {
        let c = try XCTUnwrap(TextTools.color("rgba(76, 91, 245, 0.5)"))
        XCTAssertEqual([c.red, c.green, c.blue, c.alpha], [76, 91, 245, 128])
        XCTAssertEqual(TextTools.color("#fff")?.alpha, 255)
    }

    func testMissingValuesLeaveNothing() {
        XCTAssertEqual(TextTools.fill("{date}, {time}", values: ["date": "today"]), "today, ")
        XCTAssertEqual(TextTools.fill("{clipboard}", values: ["clipboard": "{date}", "date": "no"]), "{date}", "a value is not filled in again")
    }

    func testDatesWithoutAYearAreTheNextOnes() {
        func date(_ text: String, _ today: DateComponents) -> String? { TextTools.actions(in: text, today: today).first?.value }
        XCTAssertEqual(date("12월 23일", today), "2027-12-23")
        XCTAssertEqual(date("12월 24일", today), "2026-12-24")
        XCTAssertNil(date("2월 29일", today), "neither 2026 nor 2027 has one")
        XCTAssertEqual(date("2월 29일", DateComponents(year: 2028, month: 1, day: 1)), "2028-02-29")
        XCTAssertNil(date("2월 29일", DateComponents(year: 2028, month: 3, day: 1)))
    }

    func testActionsStopAtFiveAndAtLongTexts() {
        let numbers = (0..<8).map { "010-1234-000\($0)" }
        XCTAssertEqual(TextTools.actions(in: numbers.joined(separator: " "), today: today).map(\.value),
                       numbers.prefix(5).map { $0.replacingOccurrences(of: "-", with: "") })
        let mail = "a@example.com"
        XCTAssertEqual(TextTools.actions(in: mail + String(repeating: " ", count: 10_000 - mail.count), today: today).count, 1)
        XCTAssertEqual(TextTools.actions(in: mail + String(repeating: " ", count: 10_001 - mail.count), today: today), [])
    }

    /// Texts come from other devices: no input may take long.
    func testHostileTextsAreQuick() {
        let started = Date()
        XCTAssertNil(TextTools.cleanLink("http://" + String(repeating: "a", count: 2_000_000) + "?utm_source=x y"))
        XCTAssertNil(TextTools.color("rgb(" + String(repeating: ",", count: 1_000_000) + ")"))
        for unit in ["시시 ", "(", "+1", "a@a.", "Jan 1 ", "https://a.b/c......"] {
            _ = TextTools.actions(in: String(repeating: unit, count: 10_000 / unit.utf8.count), today: today)
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 5)
    }
}
