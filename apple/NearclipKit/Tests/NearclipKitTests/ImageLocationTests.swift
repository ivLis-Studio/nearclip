import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import XCTest
@testable import NearclipKit

/// PROTOCOL.md §13.5: every case in spec/image-location-vectors.json, a photo as the system writes it, and where the
/// engine applies it.
final class ImageLocationTests: PeerTestCase {
    private func vector(_ name: String) throws -> (original: Data, clean: Data) {
        let cases = try XCTUnwrap(specVectors("image-location-vectors.json")["cases"] as? [[String: Any]])
        let c = try XCTUnwrap(cases.first { $0["name"] as? String == name })
        return (try XCTUnwrap(Data(base64Encoded: c["in"] as! String)), try XCTUnwrap(Data(base64Encoded: c["out"] as! String)))
    }

    func testVectors() throws {
        let cases = try XCTUnwrap(specVectors("image-location-vectors.json")["cases"] as? [[String: Any]])
        XCTAssertGreaterThanOrEqual(cases.count, 17)
        for c in cases {
            let name = c["name"] as! String
            let original = try XCTUnwrap(Data(base64Encoded: c["in"] as! String))
            let clean = ImageLocation.removed(from: original)
            XCTAssertEqual(clean.base64EncodedString(), c["out"] as? String, name)
            XCTAssertEqual(clean != original, c["changed"] as? Bool, name)
            XCTAssertEqual(Hex.encode(NCCrypto.sha256(clean)), c["sha256"] as? String, name)
            XCTAssertEqual(ImageLocation.removed(from: clean), clean, name)
        }
    }

    func testDataThatDoesNotStartAtZero() throws {
        let (original, clean) = try vector("png exif")
        let slice = (Data([1, 2, 3]) + original)[3...]
        XCTAssertEqual(slice.startIndex, 3)
        XCTAssertEqual(ImageLocation.removed(from: slice), clean)
    }

    /// Damaged files must neither crash nor grow.
    func testDamagedFiles() throws {
        for name in ["jpeg exif little endian", "jpeg exif and xmp", "png exif", "png xmp"] {
            let original = try vector(name).original
            for i in original.indices {
                XCTAssertLessThanOrEqual(ImageLocation.removed(from: original.prefix(i)).count, i)
                for value: UInt8 in [0, 0x7F, 0xFF] {
                    var damaged = original
                    damaged[i] = value
                    XCTAssertLessThanOrEqual(ImageLocation.removed(from: damaged).count, original.count)
                }
            }
        }
    }

    /// A PNG may carry an EXIF block of any size: 60,000 entries that each cover 18 MB of it are not worked off one by one.
    func testHostileDirectoryIsDropped() throws {
        func be(_ n: Int) -> [UInt8] { [24, 16, 8, 0].map { UInt8(truncatingIfNeeded: n >> $0) } }
        var tiff = Data("MM".utf8) + Data([0, 42] + be(8) + [0, 1, 0x88, 0x25, 0, 4] + be(1) + be(26) + be(0) + [0xEA, 0x60])
        for _ in 0..<60_000 { tiff += [0, 1, 0, 1] + be(18_000_000) + be(780_000) }
        tiff += Data(count: 18_780_000 - tiff.count)
        let png = try vector("png no metadata").original
        let file = png.prefix(33) + Data(be(tiff.count)) + Data("eXIf".utf8) + tiff + Data(count: 4) + png.dropFirst(33)
        let started = Date()
        XCTAssertEqual(ImageLocation.removed(from: file), png)
        XCTAssertLessThan(Date().timeIntervalSince(started), 10)
    }

    /// A photo as the system writes it keeps its picture and orientation, and loses where it was taken.
    func testPhotoWrittenByTheSystem() throws {
        for type in [UTType.jpeg, .png] {
            let photo = try photo(type)
            XCTAssertNotNil(try latitude(photo), type.identifier)
            let clean = ImageLocation.removed(from: photo)
            XCTAssertNil(try latitude(clean), type.identifier)
            XCTAssertEqual(try properties(clean)[kCGImagePropertyOrientation] as? Int, 6, type.identifier)
            XCTAssertEqual(ContentKey.pixels(ofImageData: clean), ContentKey.pixels(ofImageData: photo), type.identifier)
        }
    }

    /// Files with flaws that readers forgive still show where they were taken, so it has to go from them as well.
    func testFlawedFilesThatStillOpen() throws {
        let jpeg = try photo(.jpeg), png = try photo(.png)
        let exif = try XCTUnwrap(jpeg.range(of: Data([0xFF, 0xE1]))).lowerBound
        let end = exif + 2 + (Int(jpeg[exif + 2]) << 8 | Int(jpeg[exif + 3]))
        var stray = jpeg
        stray.insert(0, at: end)
        let files: [String: Data] = ["stray byte after the EXIF block": stray, "cut off": png.dropLast(20)]
        for (what, file) in files {
            XCTAssertNotNil(try latitude(file), what)
            let clean = ImageLocation.removed(from: file)
            XCTAssertNil(try latitude(clean), what)
            XCTAssertNotNil(ContentKey.pixels(ofImageData: clean), what)
        }
        // The system does not look behind a stray byte before the block, but other readers do.
        stray = jpeg
        stray.insert(0, at: exif)
        var clean = ImageLocation.removed(from: stray)
        XCTAssertEqual(clean.remove(at: exif), 0)
        XCTAssertEqual(clean, ImageLocation.removed(from: jpeg))
    }

    private func properties(_ data: Data) throws -> [CFString: Any] {
        let source = try XCTUnwrap(CGImageSourceCreateWithData(data as CFData, nil))
        return try XCTUnwrap(CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any])
    }

    private func latitude(_ data: Data) throws -> Any? {
        (try properties(data)[kCGImagePropertyGPSDictionary] as? [CFString: Any])?[kCGImagePropertyGPSLatitude]
    }

    /// Taken in Seoul with the camera turned.
    private func photo(_ type: UTType) throws -> Data {
        var px = [UInt8](repeating: 255, count: 64 * 48 * 4)
        for i in 0..<(64 * 48) { px[i * 4] = UInt8(i % 251); px[i * 4 + 1] = UInt8(i / 48 % 256) }
        let picture = try XCTUnwrap(CGImage(width: 64, height: 48, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: 64 * 4,
                                            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipLast.rawValue),
                                            provider: CGDataProvider(data: Data(px) as CFData)!, decode: nil, shouldInterpolate: false, intent: .defaultIntent))
        let gps: [CFString: Any] = [kCGImagePropertyGPSLatitude: 37.5665, kCGImagePropertyGPSLatitudeRef: "N",
                                    kCGImagePropertyGPSLongitude: 126.978, kCGImagePropertyGPSLongitudeRef: "E"]
        let out = NSMutableData()
        let destination = try XCTUnwrap(CGImageDestinationCreateWithData(out, type.identifier as CFString, 1, nil))
        CGImageDestinationAddImage(destination, picture, [kCGImagePropertyGPSDictionary: gps, kCGImagePropertyOrientation: 6] as CFDictionary)
        XCTAssertTrue(CGImageDestinationFinalize(destination))
        return out as Data
    }

    // MARK: In the engine

    func testClipsLeaveWithoutTheirLocationBeforeTheyAreHashed() throws {
        let (original, clean) = try vector("jpeg exif big endian")
        let a = try peer("Phone"), b = try peer("Mac")
        pair(a, b)
        let sent = try XCTUnwrap(a.node.sendImage(original, mime: "image/jpeg"))
        XCTAssertEqual(sent.clip.sha, Hex.encode(NCCrypto.sha256(clean)))
        XCTAssertEqual(sent.clip.size, clean.count)
        XCTAssertEqual(a.node.blobData(for: sent.id), clean, "the history here does not keep it either")
        XCTAssertEqual(arrived(b, sent.id)?.0.clip.sha, sent.clip.sha)
        XCTAssertEqual(b.node.blobData(for: sent.id), clean)
        a.node.setRemovesPhotoLocation(false)
        let whole = try XCTUnwrap(a.node.sendImage(original, mime: "image/jpeg"))
        XCTAssertEqual(whole.clip.sha, Hex.encode(NCCrypto.sha256(original)))
        _ = arrived(b, whole.id)
        XCTAssertEqual(b.node.blobData(for: whole.id), original, "images from other devices are left alone")
    }

    /// An image too large for a clip goes as a file. Other files are never changed.
    func testLargeImagesQueuedAsFiles() throws {
        let (original, clean) = try vector("jpeg exif and xmp")
        let a = try peer("Phone"), b = try peer("Mac")
        pair(a, b)
        let file = a.dir.appendingPathComponent("Photo.jpg")
        try original.write(to: file)
        let image = try a.node.queueFile(original, name: "Nearclip.jpg", to: b.node.deviceId)
        let chosen = try a.node.queueFile(file, to: b.node.deviceId)
        a.node.setRemovesPhotoLocation(false)
        let whole = try a.node.queueFile(original, name: "Nearclip.jpg", to: b.node.deviceId)
        for (id, content) in [(image, clean), (chosen, original), (whole, original)] {
            b.waitUntil("received") { b.node.fileTransferList().first { $0.id == id }?.inLibrary == true }
            let out = b.dir.appendingPathComponent(id)
            try b.node.exportReceivedFile(id, to: out)
            XCTAssertEqual(try Data(contentsOf: out), content)
        }
    }

    /// The share extension on the iPhone sends with the setting of the app; a seed written by 1.5 does not have it.
    func testShareExtensionFollowsTheSetting() throws {
        let (original, clean) = try vector("jpeg xmp with gps")
        let main = try peer("iPhone")
        func share(_ seed: ShareSeed) throws -> String? {
            let dir = main.dir.appendingPathComponent("share-" + newNearclipId())
            let node = try NearclipNode.shareNode(seed: seed, directory: dir)
            defer { node.stop() }
            return node.sendImage(original, mime: "image/jpeg")?.clip.sha
        }
        XCTAssertEqual(try share(main.node.shareSeed(paused: false, images: true)), Hex.encode(NCCrypto.sha256(clean)))
        main.node.setRemovesPhotoLocation(false)
        let off = try main.node.shareSeed(paused: false, images: true)
        XCTAssertEqual(try share(off), Hex.encode(NCCrypto.sha256(original)))
        var fields = try XCTUnwrap(JSONSerialization.jsonObject(with: JSONEncoder().encode(off)) as? [String: Any])
        XCTAssertNotNil(fields.removeValue(forKey: "removesPhotoLocation"))
        let old = try JSONDecoder().decode(ShareSeed.self, from: JSONSerialization.data(withJSONObject: fields))
        XCTAssertNil(old.removesPhotoLocation)
        XCTAssertEqual(try share(old), Hex.encode(NCCrypto.sha256(clean)))
    }
}
