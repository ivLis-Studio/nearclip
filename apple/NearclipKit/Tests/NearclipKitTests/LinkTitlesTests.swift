import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.4: which links are opened, and the title of a page.
final class LinkTitlesTests: XCTestCase {
    func testLinkVectors() throws {
        for c in try XCTUnwrap(specVectors("link-titles.json")["links"] as? [[String: Any]]) {
            let link = try XCTUnwrap(c["in"] as? String)
            XCTAssertEqual(LinkTitles.addressToRead(link), c["open"] as? String, link)
        }
    }

    /// The system turns a host into ASCII before it asks for it, and then it can be one inside the network.
    func testHostsThatAreSomethingElseForTheSystem() {
        for host in ["192.168.0.\u{FF11}", "192\u{3002}168\u{3002}0\u{3002}1", "192.168.0.1\u{AD}", "127.0.0.\u{2460}", "router.\u{FF4C}ocal", "router.l\u{AD}ocal", "nas.\u{24C1}an",
                     "local\u{AD}host.", "router.local\u{FE0F}"] {
            XCTAssertFalse(LinkTitles.isReadable("https://\(host)/x"), host.debugDescription)
        }
        for link in ["https://예시.kr/길", "https://www.예시.kr:443/a?b=길", "https://bücher.example/a|b", "https://例え.テスト"] {
            XCTAssertTrue(LinkTitles.isReadable(link), link)
        }
    }

    func testPageVectors() throws {
        for c in try XCTUnwrap(specVectors("link-titles.json")["pages"] as? [[String: Any]]) {
            let page = try XCTUnwrap(Data(base64Encoded: XCTUnwrap(c["body"] as? String))), type = try XCTUnwrap(c["type"] as? String)
            XCTAssertEqual(LinkTitles.pageTitle(page, contentType: type), c["title"] as? String, String(decoding: page.prefix(120), as: UTF8.self))
        }
    }

    /// A page is cut off somewhere, often within a character, and some have a bad byte. That must not cost the title.
    func testBrokenPagesInOldEncodings() throws {
        func encoding(_ e: CFStringEncodings) -> String.Encoding { String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(e.rawValue))) }
        for (name, e, title) in [("euc-kr", CFStringEncodings.dosKorean, "네이버 뉴스"), ("shift_jis", .dosJapanese, "日本語のページ"),
                                 ("gb18030", .GB_18030_2000, "中文网页"), ("big5", .big5, "中文網頁"), ("euc-jp", .EUC_JP, "日本語のページ")] {
            let text = try XCTUnwrap(title.data(using: encoding(e)))
            let page = Data("<title>".utf8) + text + Data("</title><p>".utf8) + text.dropLast()
            XCTAssertEqual(LinkTitles.pageTitle(page, contentType: "text/html; charset=" + name), title, name)
            let bad = Data("<title>".utf8) + text + Data([0xFF, 0x20]) + text + Data("</title>".utf8)
            XCTAssertEqual(LinkTitles.pageTitle(bad, contentType: "text/html; charset=" + name), title + "\u{FFFD} " + title, name)
        }
        // What browsers read as Big5 has more than its name says, also characters that are common in Taiwan and Hong Kong.
        for (bytes, title) in [([0xAB, 0xED, 0xA5, 0xCD], "恆生"), ([0xF9, 0xDA, 0xA5, 0xCD], "恒生"), ([0xAD, 0xBB, 0xB4, 0xE4, 0xAA, 0xBA, 0xFB, 0x40], "香港的\u{289BC}")] as [([UInt8], String)] {
            XCTAssertEqual(LinkTitles.pageTitle(Data("<title>".utf8) + Data(bytes) + Data("</title>".utf8), contentType: "text/html; charset=big5"), title)
        }
    }

    func testHostilePagesAreQuick() {
        let start = Date()
        for (first, piece) in [("", "<title>"), ("", "<!--"), ("", "<a \""), ("", "<meta name='x"), ("", "<"), ("", "<script>"), ("", "<svg><title>"),
                               ("", "<meta property=og:title content='"), ("", "&amp;"), ("", "<title></title"), ("", "\u{3042}<"),
                               ("<meta property=og:title content='e", "\u{0301}\u{0316}")] {
            let page = Data((first + String(repeating: piece, count: LinkTitles.maxPage / piece.utf8.count + 1)).utf8)
            XCTAssertLessThanOrEqual(LinkTitles.pageTitle(page, contentType: "text/html").unicodeScalars.count, 200, piece)
        }
        // Nothing but bytes that fit nowhere, in an encoding of several bytes.
        _ = LinkTitles.pageTitle(Data(repeating: 0xFF, count: LinkTitles.maxPage), contentType: "text/html; charset=gb18030")
        // Seconds in a debug build. A parser that looks for something again and again would need hours.
        XCTAssertLessThan(Date().timeIntervalSince(start), 60)
    }

    func testATitleThatSaysNoMoreThanTheLinkIsNone() {
        for title in ["", " \n", "example.com", "Example.com", "www.example.com", "https://example.com/a", "example.com/a", "https://example.com/a/"] {
            XCTAssertNil(LinkTitles.usable(title, for: "https://www.example.com/a"), title)
        }
        XCTAssertEqual(LinkTitles.usable(" An  Example ", for: "https://www.example.com/a"), "An Example")
        XCTAssertEqual(LinkTitles.usable("a", for: "https://www.example.com/a"), "a")
    }
}
