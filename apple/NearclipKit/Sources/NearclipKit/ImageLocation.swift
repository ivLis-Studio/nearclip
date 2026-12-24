import Foundation

/// Takes the place a photo was taken out of JPEG and PNG data (PROTOCOL.md §13.5; spec/image_location.py is the reference,
/// spec/image-location-vectors.json the cases every app passes). Only metadata changes; the picture is copied as it is.
public enum ImageLocation {
    /// Metadata that cannot be parsed is dropped as a whole.
    private struct Malformed: Error {}
    /// Bytes to put in the place of a part of the file; none drops it.
    private typealias Edit = (range: Range<Int>, bytes: [UInt8])

    private static let png: [UInt8] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]
    private static let exif = Array("Exif\0\0".utf8)
    private static let xmp = [Array("http://ns.adobe.com/xap/1.0/\0".utf8), Array("http://ns.adobe.com/xmp/extension/\0".utf8)]
    private static let pngXMP = Array("XML:com.adobe.xmp\0".utf8)
    private static let rawProfiles = ["exif", "APP1", "xmp"].map { Array("Raw profile type \($0)\0".utf8) }
    private static let gps = Array("GPS".utf8)
    /// TIFF field types 1 to 12.
    private static let typeSizes = [1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8]

    /// The image without its location, or the same bytes when there is nothing to remove or it is neither JPEG nor PNG.
    public static func removed(from data: Data) -> Data {
        data.withUnsafeBytes { d -> Data? in
            let edits: [Edit]
            if d.starts(with: [0xFF, 0xD8, 0xFF]) { edits = jpegEdits(d) }
            else if d.starts(with: png) { edits = pngEdits(d) }
            else { return nil }
            guard !edits.isEmpty else { return nil }
            var out = Data(capacity: d.count)
            var copied = 0
            for e in edits {
                out.append(contentsOf: UnsafeRawBufferPointer(rebasing: d[copied..<e.range.lowerBound]))
                out.append(contentsOf: e.bytes)
                copied = e.range.upperBound
            }
            out.append(contentsOf: UnsafeRawBufferPointer(rebasing: d[copied...]))
            return out
        } ?? data
    }

    // MARK: Containers

    private static func jpegEdits(_ d: UnsafeRawBufferPointer) -> [Edit] {
        var edits: [Edit] = []
        var i = 2
        while i + 4 <= d.count {
            // Readers skip stray bytes and show a cut-off picture, so a flaw in the file must not keep its location. The
            // reference returns such files as they are.
            guard d[i] == 0xFF else { i += 1; continue }
            let marker = d[i + 1]
            if marker == 0xFF { i += 1; continue }                                            // fill byte
            if marker == 0xDA || marker == 0xD9 { break }                                     // the picture starts
            if marker == 0x01 || (0xD0...0xD7).contains(marker) { i += 2; continue }          // no content
            let end = i + 2 + (Int(d[i + 2]) << 8 | Int(d[i + 3]))
            guard end >= i + 4, end <= d.count else { break }
            let body = UnsafeRawBufferPointer(rebasing: d[(i + 4)..<end])
            if marker == 0xE1, body.starts(with: exif) {
                do {
                    let tiff = UnsafeRawBufferPointer(rebasing: body[exif.count...])
                    if let cleared = try withoutGPS(tiff) { edits.append((i + 4 + exif.count..<end, cleared)) }
                } catch { edits.append((i..<end, [])) }
            } else if marker == 0xE1, xmp.contains(where: { body.starts(with: $0) }), contains(gps, body) {
                edits.append((i..<end, []))
            }
            i = end
        }
        return edits
    }

    private static func pngEdits(_ d: UnsafeRawBufferPointer) -> [Edit] {
        var edits: [Edit] = []
        var i = png.count
        while i + 12 <= d.count {
            let size = d[i..<(i + 4)].reduce(0) { $0 << 8 | Int($1) }
            let end = i + 12 + size
            guard end <= d.count else { break }
            let kind = String(decoding: d[(i + 4)..<(i + 8)], as: UTF8.self)
            let body = UnsafeRawBufferPointer(rebasing: d[(i + 8)..<(i + 8 + size)])
            if kind == "eXIf" {
                do {
                    if let cleared = try withoutGPS(body) {
                        let sum = crc32(Array(kind.utf8) + cleared)
                        edits.append((i + 8..<end, cleared + [24, 16, 8, 0].map { UInt8(truncatingIfNeeded: sum >> $0) }))
                    }
                } catch { edits.append((i..<end, [])) }
            } else if ["tEXt", "zTXt", "iTXt"].contains(kind) {
                // The byte after the keyword says that the packet is compressed: it cannot be searched, so it goes.
                let packet = kind == "iTXt" && body.starts(with: pngXMP)
                let compressed = packet && body.count > pngXMP.count && body[pngXMP.count] == 1
                if compressed || (packet && contains(gps, body)) || rawProfiles.contains(where: { body.starts(with: $0) }) { edits.append((i..<end, [])) }
            }
            i = end
        }
        return edits
    }

    private static func contains(_ word: [UInt8], _ d: UnsafeRawBufferPointer) -> Bool {
        guard let base = d.baseAddress else { return false }
        return memmem(base, d.count, word, word.count) != nil
    }

    // MARK: EXIF

    /// The TIFF block with an empty GPS directory and zeroed coordinates, at the same length. Nil when it has none.
    private static func withoutGPS(_ tiff: UnsafeRawBufferPointer) throws -> [UInt8]? {
        var b = [UInt8](tiff)
        guard b.count >= 8, b[0] == b[1], b[0] == 0x49 || b[0] == 0x4D else { throw Malformed() }
        let little = b[0] == 0x49
        func number(_ at: Int, _ size: Int) throws -> Int {
            guard at + size <= b.count else { throw Malformed() }
            let bytes = b[at..<(at + size)]
            return little ? bytes.reversed().reduce(0) { $0 << 8 | Int($1) } : bytes.reduce(0) { $0 << 8 | Int($1) }
        }
        func clear(_ at: Int, _ size: Int) { b.withUnsafeMutableBytes { _ = memset($0.baseAddress! + at, 0, size) } }
        guard try number(2, 2) == 42 else { throw Malformed() }
        let first = try number(4, 4)
        var directory: Int?
        for i in 0..<(try number(first, 2)) {
            let entry = first + 2 + 12 * i
            let tag = try number(entry, 2), value = try number(entry + 8, 4)
            if tag == 0x8825 { directory = value; break }
        }
        guard let start = directory else { return nil }
        let count = try number(start, 2), end = start + 2 + 12 * count
        guard end <= b.count else { throw Malformed() }
        if count == 0 { return nil }
        var cleared = 0
        for i in 0..<count {
            let entry = start + 2 + 12 * i
            let type = try number(entry + 2, 2)
            let size = (typeSizes.indices.contains(type - 1) ? typeSizes[type - 1] : 1) * (try number(entry + 4, 4))
            guard size > 4 else { continue }                                                  // the value is in the entry
            let at = try number(entry + 8, 4)
            guard at + size <= b.count else { throw Malformed() }
            // Many entries that all cover a large block would take minutes. No camera writes that.
            cleared += size
            guard cleared <= 1 << 29 else { throw Malformed() }
            clear(at, size)
        }
        clear(start, end - start)
        return b
    }

    private static let crcTable: [UInt32] = (0..<256).map { n in
        var c = UInt32(n)
        for _ in 0..<8 { c = c & 1 == 1 ? 0xEDB8_8320 ^ (c >> 1) : c >> 1 }
        return c
    }

    private static func crc32(_ bytes: [UInt8]) -> UInt32 {
        ~bytes.reduce(~UInt32(0)) { c, b in crcTable[Int(UInt8(truncatingIfNeeded: c) ^ b)] ^ (c >> 8) }
    }
}
