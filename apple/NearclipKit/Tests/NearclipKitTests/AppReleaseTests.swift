#if os(macOS)
import CryptoKit
import XCTest
@testable import NearclipKit

/// Updates of the direct download (PROTOCOL.md §17.2).
final class AppReleaseTests: XCTestCase {
    func testVersionsAreComparedNumberByNumber() throws {
        let sorted = try ["1.0.0", "1.9.1", "1.9.10", "1.10.0", "1.10.1", "2.0.0", "10.0.0"].map { try XCTUnwrap(AppVersion($0)) }
        for (i, a) in sorted.enumerated() { for (j, b) in sorted.enumerated() { XCTAssertEqual(a < b, i < j, "\(a) \(b)") } }
        XCTAssertEqual(AppVersion("1.10.0")?.description, "1.10.0")
        for text in ["", "1", "1.10", "1.10.0.1", "v1.10.0", "1.10.0 ", "1..0", "1.-1.0", "1.+1.0", "1.1e3.0", "1.10.0-beta", "1.1234567.0", "１.２.３"] { XCTAssertNil(AppVersion(text), text) }
    }

    private let files = "https://github.com/ivLis-Studio/nearclip/releases/download/v1.10.1/"

    private func answer(_ change: (inout [String: Any]) -> Void = { _ in }) throws -> Data {
        var o: [String: Any] = ["tag_name": "v1.10.1", "draft": false, "prerelease": false, "html_url": "https://github.com/ivLis-Studio/nearclip/releases/tag/v1.10.1"]
        o["assets"] = [("Nearclip-macOS.zip", 26_475_459), ("Nearclip-Windows-x64.zip", 106_755_879), ("SHA256SUMS.txt", 439), ("SHA256SUMS.txt.sig", 97)].map { name, size -> [String: Any] in
            ["name": name, "size": size, "browser_download_url": files + name]
        }
        change(&o)
        return try JSONSerialization.data(withJSONObject: o)
    }

    /// Changes one thing about a file of the answer; nil takes it away.
    private func asset(_ name: String, _ key: String, _ value: Any?) throws -> Data {
        try answer { o in
            o["assets"] = (o["assets"] as? [[String: Any]] ?? []).map { asset in
                var asset = asset
                if asset["name"] as? String == name { asset[key] = value }
                return asset
            }
        }
    }

    func testWhatGitHubSays() throws {
        let release = try XCTUnwrap(AppRelease(answer(), file: "Nearclip-macOS.zip"))
        XCTAssertEqual(release.version, AppVersion("1.10.1"))
        XCTAssertEqual(release.size, 26_475_459)
        XCTAssertEqual(release.file.absoluteString, files + "Nearclip-macOS.zip")
        XCTAssertEqual(release.signature.absoluteString, files + "SHA256SUMS.txt.sig")
        XCTAssertEqual(try JSONDecoder().decode(AppRelease.self, from: JSONEncoder().encode(release)), release)

        XCTAssertNil(AppRelease(try answer(), file: "Nearclip-Linux.zip"))
        for (key, value) in [("draft", true), ("prerelease", true), ("tag_name", "1.10.1"), ("tag_name", "v1.10"), ("tag_name", 1), ("html_url", "http://github.com/x"), ("html_url", "file:///etc/hosts"), ("assets", "none")] as [(String, Any)] {
            XCTAssertNil(AppRelease(try answer { $0[key] = value }, file: "Nearclip-macOS.zip"), "\(key) \(value)")
        }
        for name in ["Nearclip-macOS.zip", "SHA256SUMS.txt", "SHA256SUMS.txt.sig"] {
            for (key, value) in [("name", "other"), ("size", 0), ("size", -1), ("size", 1 << 31), ("size", "1"), ("browser_download_url", "http://github.com/a"), ("browser_download_url", "http://127.0.0.1/a"),
                                 ("browser_download_url", "file:///tmp/a"), ("browser_download_url", nil)] as [(String, Any?)] {
                XCTAssertNil(AppRelease(try asset(name, key, value), file: "Nearclip-macOS.zip"), "\(name) \(key) \(value ?? "nothing")")
            }
        }
        for text in ["", "[]", "null", "{}", "<html>"] { XCTAssertNil(AppRelease(Data(text.utf8), file: "Nearclip-macOS.zip"), text) }
    }

    /// A server on this computer only counts when the feed is one, too.
    func testServersForTests() throws {
        let here = try XCTUnwrap(URL(string: "http://127.0.0.1:8080/latest")), there = try XCTUnwrap(URL(string: "http://192.168.0.2/a"))
        XCTAssertTrue(AppRelease.isAllowed(here, from: here))
        XCTAssertFalse(AppRelease.isAllowed(here, from: AppRelease.feed))
        XCTAssertFalse(AppRelease.isAllowed(there, from: here))
        XCTAssertFalse(AppRelease.isAllowed(try XCTUnwrap(URL(string: "http://127.0.0.1.example.com/a")), from: here))
        XCTAssertTrue(AppRelease.isAllowed(AppRelease.feed, from: here))
    }

    func testOnlyWhatIsSignedCounts() throws {
        let own = P256.Signing.PrivateKey(), key = own.publicKey.derRepresentation.base64EncodedString()
        let file = Data("the app".utf8), digest = SHA256.hash(data: file), hex = digest.map { String(format: "%02x", $0) }.joined()
        let name = "Nearclip-macOS.zip", other = String(repeating: "0", count: 64)
        func genuine(_ lines: String, by signer: P256.Signing.PrivateKey? = nil, of signed: String? = nil, name: String = name) throws -> Bool {
            let signature = try (signer ?? own).signature(for: Data((signed ?? lines).utf8)).derRepresentation.base64EncodedData(options: .lineLength64Characters)
            return AppRelease.isGenuine(digest, name: name, sums: Data(lines.utf8), signature: signature + Data("\n".utf8), key: key)
        }
        let good = "\(other)  Nearclip-Android.apk\n\(hex)  \(name)\n"
        XCTAssertTrue(try genuine(good))
        XCTAssertTrue(try genuine("\(hex) *\(name)\n"))
        XCTAssertFalse(try genuine(good, by: P256.Signing.PrivateKey()), "signed by somebody else")
        XCTAssertFalse(try genuine(good, of: good + " "), "signed something else")
        XCTAssertFalse(try genuine("\(other)  \(name)\n"), "another file")
        XCTAssertFalse(try genuine("\(hex)  Nearclip-Android.apk\n"), "the sum of another name")
        XCTAssertFalse(try genuine("\(hex)  old/\(name)\n"))
        XCTAssertFalse(try genuine("\(hex)  \(name)\n\(other)  \(name)\n"), "twice")
        XCTAssertFalse(try genuine(""))
        XCTAssertFalse(AppRelease.isGenuine(digest, name: name, sums: Data(good.utf8), signature: Data("AAAA".utf8), key: key))
        XCTAssertFalse(AppRelease.isGenuine(digest, name: name, sums: Data(good.utf8), signature: Data(), key: key))
        XCTAssertNotNil(Data(base64Encoded: AppRelease.key).flatMap { try? P256.Signing.PublicKey(derRepresentation: $0) })
    }
}
#endif
