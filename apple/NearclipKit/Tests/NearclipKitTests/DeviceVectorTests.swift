import XCTest
@testable import NearclipKit

/// The cases of spec/devices.json (PROTOCOL.md §16.2, §16.3, §16.9 and §16.10).
final class DeviceVectorTests: XCTestCase {
    func testProof() throws {
        let v = try XCTUnwrap(specVectors("devices.json")["identity"] as? [String: String])
        func hex(_ key: String) throws -> Data { try XCTUnwrap(Hex.decode(XCTUnwrap(v[key]))) }
        func b64u(_ key: String) throws -> Data { try XCTUnwrap(Base64URL.decode(XCTUnwrap(v[key]))) }
        let identity = try EphemeralKey(raw: hex("private")), ephemeral = try EphemeralKey(raw: hex("ephemeral_private")), transcript = try hex("transcript")
        XCTAssertEqual(identity.publicX963, try b64u("public_b64u"))
        XCTAssertEqual(try identity.proof(to: b64u("ephemeral_public_b64u"), transcript: transcript), try b64u("proof_b64u"))
        XCTAssertEqual(try ephemeral.proof(to: b64u("public_b64u"), transcript: transcript), try b64u("proof_b64u"), "the other side gets the same")
        XCTAssertNotEqual(try EphemeralKey().proof(to: b64u("ephemeral_public_b64u"), transcript: transcript), try b64u("proof_b64u"))
    }

    func testDays() throws {
        for v in try XCTUnwrap(specVectors("devices.json")["days"] as? [[String: Any]]) {
            let clips = try XCTUnwrap(v["clips"] as? [[String: Any]]).map { (id: $0["id"] as! String, ts: ($0["ts"] as! NSNumber).int64Value) }
            let days = HistoryDays(clips), out = try XCTUnwrap(v["out"] as? [String: Any])
            XCTAssertEqual(days.all, out["all"] as? String)
            XCTAssertEqual(try JSONSerialization.jsonObject(with: JSONEncoder().encode(days.items)) as? NSArray, out["items"] as? NSArray)
        }
    }

    func testLinks() throws {
        let links = try XCTUnwrap(specVectors("devices.json")["links"] as? [String: [[String: Any]]])
        for v in links["read"]! {
            let text = try XCTUnwrap(v["in"] as? String)
            XCTAssertEqual(PairingInvite.fields(text), v["out"] as? [String: String], text)
        }
        for v in links["make"]! {
            let invite = try XCTUnwrap(PairingInvite(uri: XCTUnwrap(v["in"] as? String)))
            XCTAssertEqual(PairingInvite.fields(invite.link), PairingInvite.fields(try XCTUnwrap(v["out"] as? String)))
            XCTAssertEqual(PairingInvite(uri: invite.link), invite)
            XCTAssertEqual(PairingInvite(uri: invite.uri), invite)
        }
        XCTAssertNil(PairingInvite(uri: "https://ivlis-studio.github.io/nearclip/pair/#v=1&id=a&p=0&s=AAECAwQFBgcICQoLDA0ODw"))
    }

    func testNamesOverBluetooth() throws {
        for v in try XCTUnwrap(specVectors("devices.json")["nearby"] as? [[String: Any]]) {
            let key = try XCTUnwrap(Hex.decode(XCTUnwrap(v["key"] as? String))), day = Int64(try XCTUnwrap(v["day"] as? Int))
            XCTAssertEqual(NearbyNames.service(key, day: day).uuidString.lowercased(), v["service"] as? String)
            XCTAssertEqual(NearbyNames.tag(key, day: day, device: try XCTUnwrap(v["device"] as? String)), v["tag"] as? String)
        }
    }
}
