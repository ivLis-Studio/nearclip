import XCTest
@testable import NearclipKit

/// PROTOCOL.md §15.2 and §15.4: the search in the history, and keywords as they are stored.
final class SearchTests: XCTestCase {
    private func cases(_ name: String) throws -> [[String: Any]] { try XCTUnwrap(specVectors("search.json")[name] as? [[String: Any]]) }

    func testWords() throws {
        for c in try cases("find") {
            let word = c["word"] as? String ?? "", text = c["text"] as? String ?? ""
            XCTAssertEqual(HistorySearch.find(word, in: text), c["out"] as? String, "\(word) in \(text)")
        }
    }

    func testRank() throws {
        for c in try cases("rank") {
            let query = c["query"] as? String ?? "", keywords = c["keywords"] as? [String] ?? [], fields = c["fields"] as? [String] ?? []
            XCTAssertEqual(HistorySearch(query).rank(keywords: keywords, fields: fields)?.rawValue, c["out"] as? Int, "\(query) in \(keywords), \(fields)")
        }
    }

    func testKeywords() throws {
        for c in try cases("keywords") { XCTAssertEqual(HistorySearch.cleanKeywords(c["in"] as? [String] ?? []), c["out"] as? [String]) }
        XCTAssertEqual(HistorySearch.cleanKeywords([String(repeating: "e\u{301}", count: 50_000)]), [String(repeating: "é", count: 20)])
    }

    func testFoundKeywords() {
        let search = HistorySearch("#국민 계ㅈ")
        XCTAssertEqual(["계좌", "국민은행", "여행"].map(search.finds), [true, true, false])
        XCTAssertTrue(HistorySearch("모임 통").finds(keyword: "모임 통장"))
    }

    /// The text a piece was found in is the composed one, in which its place can be looked up.
    func testPlaces() throws {
        let found = try XCTUnwrap(HistorySearch("없음 ㅈㅁ").found(in: "사진 제목.png".decomposedStringWithCanonicalMapping))
        XCTAssertEqual(String(found.text[found.range]), "제목")
        XCTAssertEqual(found.text.distance(from: found.text.startIndex, to: found.range.lowerBound), 3)
        let plain = "가나다 👨‍👩‍👧 abc", place = try XCTUnwrap(HistorySearch("B").found(in: plain))
        XCTAssertEqual(String(plain[place.range]), "b")
        XCTAssertNil(HistorySearch("").found(in: plain))
        XCTAssertFalse(HistorySearch(" ").finds(keyword: "가나다"))
        XCTAssertNil(HistorySearch(" \n").rank(keywords: ["a"], fields: ["a"]))
    }

    /// The time grows with the length of a text and no faster. Tests are not optimized, so a tenth of the longest text has to do.
    func testLongTexts() {
        let plain = String(repeating: "The quick brown fox jumps over the lazy dog. ", count: 9_300), korean = String(repeating: "다람쥐 헌 쳇바퀴에 타고파. ", count: 11_000)
        for (word, text) in [("zebra", plain), ("ㅎㅊㅂㅎ", korean), ("다람쥬", korean), ("the lazy cat", plain)] {
            let start = Date()
            XCTAssertNil(HistorySearch.find(word, in: text))
            XCTAssertLessThan(Date().timeIntervalSince(start), 3, word)
        }
        XCTAssertNotNil(HistorySearch.find("끝", in: korean.decomposedStringWithCanonicalMapping + "끝"))
    }
}
