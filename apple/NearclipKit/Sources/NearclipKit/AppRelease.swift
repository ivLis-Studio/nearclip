#if os(macOS)
import CryptoKit
import Foundation

/// A version of Nearclip: three numbers that are compared one by one, so that 1.10.0 is newer than 1.9.1 (PROTOCOL.md §17.2).
public struct AppVersion: Comparable, Hashable, Codable, Sendable, CustomStringConvertible {
    private let numbers: [Int]

    /// "1.10.0" and nothing else.
    public init?(_ text: String) {
        let parts = text.split(separator: ".", omittingEmptySubsequences: false)
        let numbers = parts.compactMap { (1...6).contains($0.utf8.count) && $0.utf8.allSatisfy((48...57).contains) ? Int($0) : nil }
        guard parts.count == 3, numbers.count == 3 else { return nil }
        self.numbers = numbers
    }

    public static func < (a: AppVersion, b: AppVersion) -> Bool { a.numbers.lexicographicallyPrecedes(b.numbers) }
    public var description: String { numbers.map(String.init).joined(separator: ".") }
}

/// The newest version on GitHub, for the apps that replace themselves (PROTOCOL.md §17.2).
public struct AppRelease: Codable, Equatable, Sendable {
    public var version: AppVersion
    /// What is new in it, for people.
    public var page: URL
    public var file: URL
    public var size: Int64
    /// SHA256SUMS.txt and its signature.
    public var sums: URL
    public var signature: URL

    public static let feed = URL(string: "https://api.github.com/repos/ivLis-Studio/nearclip/releases/latest")!
    /// Whoever has the other half of this key makes the versions. It is the same one in the Windows app.
    public static let key = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEEwKLvhi0av7zbLtu0e5vPw/YMOaOlUmVIS+Lpv2ML8EwBq+r2C/x72CDtYuujYS13cZRka9sS/n0D6DYCbLqbw=="
    /// Nobody has to download more than this before it turns out to be something else.
    static let mostBytes: Int64 = 1 << 30

    /// The answer of GitHub. Nil when it is not a version for everybody, or when something of it is missing.
    public init?(_ answer: Data, file name: String, from feed: URL = AppRelease.feed) {
        guard let o = try? JSONSerialization.jsonObject(with: answer) as? [String: Any], o["draft"] as? Bool != true, o["prerelease"] as? Bool != true,
              let tag = o["tag_name"] as? String, tag.hasPrefix("v"), let version = AppVersion(String(tag.dropFirst())),
              let page = (o["html_url"] as? String).flatMap(URL.init), Self.isAllowed(page, from: feed) else { return nil }
        let assets = (o["assets"] as? [Any] ?? []).compactMap { $0 as? [String: Any] }
        func asset(_ name: String) -> (url: URL, size: Int64)? {
            guard let found = assets.first(where: { $0["name"] as? String == name }), let url = (found["browser_download_url"] as? String).flatMap(URL.init),
                  Self.isAllowed(url, from: feed), let size = (found["size"] as? NSNumber)?.int64Value, (1...Self.mostBytes).contains(size) else { return nil }
            return (url, size)
        }
        guard let file = asset(name), let sums = asset("SHA256SUMS.txt"), let signature = asset("SHA256SUMS.txt.sig") else { return nil }
        (self.version, self.page, self.file, self.size, self.sums, self.signature) = (version, page, file.url, file.size, sums.url, signature.url)
    }

    /// Only https, also after a redirect. A test server on this computer has no certificate.
    public static func isAllowed(_ url: URL, from feed: URL) -> Bool { url.scheme == "https" || url.scheme == "http" && url.host == "127.0.0.1" && feed.host == "127.0.0.1" }

    /// Whether the file with this name and this SHA-256 is one of the version: the list of sums is signed and has it, once.
    public static func isGenuine(_ digest: SHA256Digest, name: String, sums: Data, signature: Data, key: String = AppRelease.key) -> Bool {
        guard let key = Data(base64Encoded: key).flatMap({ try? P256.Signing.PublicKey(derRepresentation: $0) }),
              let signature = Data(base64Encoded: signature, options: .ignoreUnknownCharacters).flatMap({ try? P256.Signing.ECDSASignature(derRepresentation: $0) }),
              key.isValidSignature(signature, for: sums) else { return false }
        let lines = String(decoding: sums, as: UTF8.self).split(whereSeparator: \.isNewline).filter { $0.hasSuffix("  " + name) || $0.hasSuffix(" *" + name) }
        return lines.count == 1 && lines[0].dropLast(name.count + 2) == digest.map { String(format: "%02x", $0) }.joined()
    }
}
#endif
