import XCTest
@testable import NearclipKit

/// Every case in spec/sensitive-vectors.json (PROTOCOL.md §12.6; the other apps check the same file).
final class SensitiveTextTests: XCTestCase {
    func testVectors() throws {
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("spec/sensitive-vectors.json")
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let cases = try XCTUnwrap(root["cases"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 60)
        var failures: [String] = []
        for c in cases {
            let want = c["kind"] as? String
            let got = SensitiveText.detect(c["text"] as! String)
            if got != want { failures.append("\(c["name"] ?? ""): want \(want ?? "nil"), got \(got ?? "nil")") }
        }
        XCTAssertEqual(failures, [])
    }

    func testLuhnAndPrefix() {
        XCTAssertTrue(SensitiveText.isCard("4111 1111 1111 1111"))
        XCTAssertFalse(SensitiveText.isCard("4111 1111 1111 1112"))
        XCTAssertFalse(SensitiveText.isCard("1234567812345670"))
        XCTAssertFalse(SensitiveText.luhn("12a4"))
    }
}
