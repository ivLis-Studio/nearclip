import CryptoKit
import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.7: the backup file itself.
final class BackupFileTests: XCTestCase {
    private var folder = URL(fileURLWithPath: "/")

    override func setUp() {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-backup-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDown() { try? FileManager.default.removeItem(at: folder) }

    private func file(_ data: Data) throws -> URL {
        let url = folder.appendingPathComponent(UUID().uuidString + ".nearclip")
        try data.write(to: url)
        return url
    }

    /// What reading gives: the items with their pictures, or the error.
    private func read(_ data: Data, _ password: String) throws -> (error: BackupError?, summary: BackupSummary?, items: [(BackupItem, Data?)]) {
        var items: [(BackupItem, Data?)] = []
        do {
            let summary = try BackupFile.read(BackupFile.open(file(data), password: password), progress: nil) { part in
                switch part {
                case .item(let item): items.append((item, item.clip.isImage ? Data() : nil))
                case .chunk(let data): items[items.count - 1].1?.append(data)
                }
            }
            return (nil, summary, items)
        } catch let error as BackupError {
            return (error, nil, [])
        }
    }

    /// Few iterations: these tests are not about how hard the password is to guess.
    private func write(_ items: [(BackupItem, Data?)], password: String = "a") throws -> Data {
        let url = try file(Data()), output = try FileHandle(forWritingTo: url)
        var writer = try BackupFile.Writer(output, password: password, summary: BackupSummary(created: 5, clips: items.count, pinned: 0, images: 0), iterations: 10)
        for (item, blob) in items { XCTAssertTrue(try writer.add(item, blob: blob)) }
        try writer.finish()
        try output.close()
        return try Data(contentsOf: url)
    }

    private func text(_ text: String) -> (BackupItem, Data?) {
        (BackupItem(clip: Clip(id: newNearclipId(), ts: 1, src: newNearclipId(), kind: "text", text: text), at: 1), nil)
    }

    private func image(_ blob: Data) -> (BackupItem, Data?) {
        (BackupItem(clip: Clip(id: newNearclipId(), ts: 1, src: newNearclipId(), kind: "image", mime: "image/png", size: blob.count,
                               sha: Hex.encode(NCCrypto.sha256(blob))), at: 1), blob)
    }

    /// Where the records of a file start, and its end.
    private func records(_ data: Data) -> [Int] {
        func length(_ at: Int) -> Int { data[at..<(at + 4)].reduce(0) { $0 << 8 | Int($1) } }
        var out = [9 + length(5)]
        while let at = out.last, at < data.count { out.append(at + 4 + length(at)) }
        return out
    }

    func testVectors() throws {
        for c in try XCTUnwrap(specVectors("backup-vectors.json")["cases"] as? [[String: Any]]) {
            let name = try XCTUnwrap(c["name"] as? String), want = try XCTUnwrap(c["out"] as? [String: Any])
            let got = try read(XCTUnwrap(Data(base64Encoded: XCTUnwrap(c["file"] as? String))), XCTUnwrap(c["password"] as? String))
            XCTAssertEqual(got.error?.rawValue, want["error"] as? String, name)
            guard let clips = want["clips"] as? [[String: Any]], let manifest = want["manifest"] as? [String: Any] else { continue }
            XCTAssertEqual(got.items.count, clips.count, name)
            for ((item, blob), clip) in zip(got.items, clips) {
                // Written again, an item is what it was.
                var again = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(item)) as? [String: Any])
                again["t"] = nil
                again["blob"] = blob?.base64EncodedString()
                XCTAssertEqual(again as NSDictionary, clip as NSDictionary, name)
            }
            XCTAssertEqual(got.summary, BackupSummary(created: manifest["created"] as? Int64 ?? 0, app: manifest["app"] as? String, platform: manifest["platform"] as? String,
                                                      clips: manifest["clips"] as? Int ?? 0, pinned: manifest["pinned"] as? Int ?? 0, images: manifest["images"] as? Int ?? 0), name)
        }
    }

    func testWhatIsWrittenIsRead() throws {
        let large = NCCrypto.random(2 * Wire.chunkSize + 77)
        let items = [text("one"), image(large), image(NCCrypto.random(Wire.chunkSize)), text("한글 \"quoted\"\n")]
        let got = try read(write(items), "a")
        XCTAssertNil(got.error)
        XCTAssertEqual(got.items.map(\.0.clip), items.map(\.0.clip))
        XCTAssertEqual(got.items.map(\.1), items.map(\.1))
        XCTAssertEqual(got.summary?.clips, 4)
        XCTAssertEqual(got.summary?.images, 2)
        XCTAssertNil(try read(write([]), "a").error)
    }

    /// Keyboards and dialogs differ in how they put accents and syllables together.
    func testThePasswordIsTheSameHoweverItWasTyped() throws {
        let data = try write([text("one")], password: "각é")
        for typed in ["\u{1100}\u{1161}\u{11A8}e\u{0301}", "\u{AC00}\u{11A8}é"] { XCTAssertNil(try read(data, typed).error) }
        XCTAssertEqual(try read(data, "가é").error, .password)
    }

    func testCutOffOrChangedAnywhereItIsDamaged() throws {
        let data = try write([text("one"), image(NCCrypto.random(Wire.chunkSize + 5)), text("two")])
        let starts = records(data)
        XCTAssertEqual(starts.count, 8, "manifest, text, image with two chunks, text, end")
        for at in starts.dropLast() {
            XCTAssertEqual(try read(data.prefix(at), "a").error, .damaged, "without what follows byte \(at)")
            XCTAssertEqual(try read(data.prefix(at + 2), "a").error, .damaged, "in a length")
            XCTAssertEqual(try read(data.prefix(at + 9), "a").error, .damaged, "in a record")
        }
        // Another order, a record twice, one left out, and one more after the end.
        let pieces = zip(starts, starts.dropFirst()).map { data[$0..<$1] }
        let head = data.prefix(starts[0])
        for order in [[0, 2, 1, 3, 4, 5, 6], [0, 1, 1, 2, 3, 4, 5, 6], [0, 1, 2, 4, 5, 6], [0, 1, 2, 3, 4, 5, 6, 6]] {
            XCTAssertEqual(try read(order.reduce(head) { $0 + pieces[$1] }, "a").error, .damaged, "\(order)")
        }
        for at in starts.dropFirst().dropLast() {
            var changed = data
            changed[at + 20] ^= 1
            XCTAssertEqual(try read(changed, "a").error, .damaged)
        }
        // The first record tells whether the password is right, so a change there looks like a wrong one.
        XCTAssertEqual(try read(data, "b").error, .password)
        // The header is part of every record.
        var other = data
        let place = try XCTUnwrap(other.range(of: Data(#""iterations":10"#.utf8)))
        other.replaceSubrange(place, with: Data(#""iterations":11"#.utf8))
        XCTAssertEqual(try read(other, "a").error, .password)
    }

    /// A file somebody made to do harm, with the right password.
    func testContentThatDoesNotFitTogether() throws {
        func sealed(_ plain: [Data]) throws -> Data {
            let header = try JSONEncoder().encode(BackupFile.Header(kdf: "pbkdf2-sha256", iterations: 10, salt: Base64URL.encode(Data(count: 16))))
            let key = BackupFile.key("a", salt: Data(count: 16), iterations: 10).withUnsafeBytes { Data($0) }
            func size(_ n: Int) -> Data { withUnsafeBytes(of: UInt32(n).bigEndian) { Data($0) } }
            var out = BackupFile.magic + [1] + size(header.count) + header
            for (i, p) in plain.enumerated() {
                let box = try AESBox.seal(p, key: key, counter: UInt64(i), header: header)
                out += size(box.count) + box
            }
            return out
        }
        func json(_ s: String) -> Data { Data([1]) + Data(s.utf8) }
        let manifest = json(#"{"t":"backup","v":1}"#), id = "0b7f6a0e-1111-4a6b-8c2d-000000000003"
        func picture(_ size: Int, _ sha: String = String(repeating: "0", count: 64)) -> Data {
            json(#"{"t":"clip","clip":{"id":"\#(id)","ts":1,"src":"\#(id)","kind":"image","mime":"image/png","size":\#(size),"sha":"\#(sha)"}}"#)
        }
        func chunk(_ index: UInt32, _ data: Data, of id: String = id) -> Data { Data([2]) + Data(id.utf8) + withUnsafeBytes(of: index.bigEndian) { Data($0) } + data }
        let three = Data([1, 2, 3]), sha = Hex.encode(NCCrypto.sha256(three))
        XCTAssertNil(try read(sealed([manifest, picture(3, sha), chunk(0, three), json(#"{"t":"end","clips":1}"#)]), "a").error)
        // What a later version adds is passed over.
        XCTAssertNil(try read(sealed([manifest, json(#"{"t":"settings"}"#), Data([9, 9]), json(#"{"t":"end","clips":0}"#)]), "a").error)
        let end = json(#"{"t":"end","clips":1}"#)
        for (what, records) in [("another checksum", [manifest, picture(3), chunk(0, three), end]), ("too short", [manifest, picture(4, sha), chunk(0, three), end]),
                                ("too long", [manifest, picture(2, sha), chunk(0, three), end]), ("no picture", [manifest, picture(3, sha), end]),
                                ("a chunk of another item", [manifest, picture(3, sha), chunk(0, three, of: newNearclipId()), end]),
                                ("a chunk that skips one", [manifest, picture(3, sha), chunk(1, three), end]),
                                ("a chunk of nothing", [manifest, chunk(0, three), json(#"{"t":"end","clips":0}"#)]),
                                ("a negative size", [manifest, picture(-1, sha), end]), ("a size as text", [manifest, json(#"{"t":"clip","clip":{"id":"x","size":"3"}}"#), end]),
                                ("an item without a clip", [manifest, json(#"{"t":"clip"}"#), end]), ("another number of items", [manifest, json(#"{"t":"end","clips":1}"#)]),
                                ("no manifest", [json(#"{"t":"end","clips":0}"#)]), ("no JSON", [manifest, json("nothing"), end]), ("an empty file", [])] as [(String, [Data])] {
            XCTAssertEqual(try read(sealed(records), "a").error, .damaged, what)
        }
    }

    func testHeadersThatMakeNoSense() throws {
        let good = try write([])
        func with(_ header: String) -> Data {
            BackupFile.magic + [1] + withUnsafeBytes(of: UInt32(header.utf8.count).bigEndian) { Data($0) } + Data(header.utf8) + good.dropFirst(records(good)[0])
        }
        for header in ["", "{}", "[]", #"{"kdf":"scrypt","iterations":10,"salt":"AAAAAAAAAAAAAAAAAAAAAA"}"#, #"{"kdf":"pbkdf2-sha256","iterations":0,"salt":"AAAAAAAAAAAAAAAAAAAAAA"}"#,
                       #"{"kdf":"pbkdf2-sha256","iterations":5000001,"salt":"AAAAAAAAAAAAAAAAAAAAAA"}"#, #"{"kdf":"pbkdf2-sha256","iterations":10,"salt":"AAAA"}"#,
                       #"{"kdf":"pbkdf2-sha256","iterations":-5,"salt":"AAAAAAAAAAAAAAAAAAAAAA"}"#, #"{"kdf":"pbkdf2-sha256","iterations":10.5,"salt":"AAAAAAAAAAAAAAAAAAAAAA"}"#] {
            XCTAssertEqual(try read(with(header), "a").error, .damaged, header)
        }
        XCTAssertEqual(try read(with(String(repeating: " ", count: 5000)), "a").error, .damaged)
        XCTAssertEqual(try read(Data("NCBK".utf8), "a").error, .format)
        XCTAssertEqual(try read(Data(repeating: 0x20, count: 100), "a").error, .format)
    }
}

private enum AESBox {
    static func seal(_ plain: Data, key: Data, counter: UInt64, header: Data) throws -> Data {
        let box = try AES.GCM.seal(plain, using: SymmetricKey(data: key), nonce: AES.GCM.Nonce(data: NCCrypto.nonce(counter)), authenticating: header)
        return box.ciphertext + box.tag
    }
}
