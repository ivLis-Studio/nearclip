import CryptoKit
import Foundation

/// Independent authenticated records support random access without decrypting unrelated chunks.
/// The final record may be short. A torn record is discarded before requesting more data.
final class TransferPayload: @unchecked Sendable {
    private let root: URL
    private let key: SymmetricKey
    private let migration = NSLock()
    private static let chunk = Int64(Wire.chunkSize)
    private static let overhead: Int64 = 28
    private static let record = chunk + overhead

    init(root: URL, key: SymmetricKey) {
        self.root = root
        self.key = key
    }

    func sealed(_ id: String) -> URL { root.appendingPathComponent(id + ".sealed") }
    func legacy(_ id: String) -> URL { root.appendingPathComponent(id + ".data") }

    func exists(_ id: String) -> Bool {
        FileManager.default.fileExists(atPath: sealed(id).path) || FileManager.default.fileExists(atPath: legacy(id).path)
    }

    func delete(_ id: String) {
        migration.lock(); defer { migration.unlock() }
        try? FileManager.default.removeItem(at: sealed(id))
        try? FileManager.default.removeItem(at: legacy(id))
    }

    private func auth(_ id: String, _ index: Int64) -> Data {
        Data("nearclip-transfer-v1:\(id):\(index)".utf8)
    }

    private func encode(_ data: Data, id: String, index: Int64) throws -> Data {
        guard let content = try AES.GCM.seal(data, using: key, authenticating: auth(id, index)).combined else {
            throw CocoaError(.fileWriteUnknown)
        }
        return content
    }

    private func decode(_ data: Data, id: String, index: Int64) throws -> Data {
        try AES.GCM.open(AES.GCM.SealedBox(combined: data), using: key, authenticating: auth(id, index))
    }

    private func makeFile(_ url: URL) throws {
        guard FileManager.default.createFile(atPath: url.path, contents: nil, attributes: [.posixPermissions: 0o600]) else {
            throw CocoaError(.fileWriteUnknown)
        }
    }

    func stage(source: URL, id: String) throws -> (Int64, String) {
        let resolved = source.resolvingSymlinksInPath()
        let values = try resolved.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
        guard values.isRegularFile == true, let size = values.fileSize, size >= 0,
              Int64(size) <= FileTransfers.maximumSize else { throw CocoaError(.fileReadUnsupportedScheme) }
        return (Int64(size), try sealFile(resolved, id: id, length: Int64(size)))
    }

    func stage(data: Data, id: String) throws -> (Int64, String) {
        let length = Int64(data.count)
        return (length, try seal(length: length, id: id) { offset, count in
            let start = data.index(data.startIndex, offsetBy: Int(offset))
            return Data(data[start..<data.index(start, offsetBy: count)])
        })
    }

    private func sealFile(_ source: URL, id: String, length: Int64) throws -> String {
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        return try seal(length: length, id: id) { _, want in
            guard let bytes = try input.read(upToCount: want), bytes.count == want else {
                throw CocoaError(.fileReadCorruptFile)
            }
            return bytes
        }
    }

    private func seal(length: Int64, id: String, read: (Int64, Int) throws -> Data) throws -> String {
        let temp = root.appendingPathComponent(UUID().uuidString + ".part")
        defer { try? FileManager.default.removeItem(at: temp) }
        try makeFile(temp)
        var hash = SHA256()
        let output = try FileHandle(forWritingTo: temp)
        defer { try? output.close() }
        var offset: Int64 = 0
        while offset < length {
            let want = Int(min(Self.chunk, length - offset))
            let bytes = try read(offset, want)
            hash.update(data: bytes)
            try output.write(contentsOf: encode(bytes, id: id, index: offset / Self.chunk))
            offset += Int64(bytes.count)
        }
        try output.synchronize()
        try FileManager.default.moveItem(at: temp, to: sealed(id))
        return Hex.encode(Data(hash.finalize()))
    }

    func migrate(_ item: FileTransfer) throws {
        let id = item.storageID
        let old = legacy(id)
        guard FileManager.default.fileExists(atPath: old.path) else { return }
        migration.lock(); defer { migration.unlock() }
        guard FileManager.default.fileExists(atPath: old.path) else { return }
        if !FileManager.default.fileExists(atPath: sealed(id).path) {
            let bytes = Int64(try old.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0)
            guard bytes <= item.size else { throw CocoaError(.fileReadCorruptFile) }
            // During a write, the old process might have closed with half a network chunk on disk.
            let length = bytes == item.size ? bytes : bytes / Self.chunk * Self.chunk
            _ = try sealFile(old, id: id, length: length)
        }
        try FileManager.default.removeItem(at: old)
    }

    func length(_ item: FileTransfer, recover: Bool = false) throws -> Int64 {
        try migrate(item)
        let id = item.storageID
        let url = sealed(id)
        guard FileManager.default.fileExists(atPath: url.path) else { return 0 }
        let bytes = Int64(try url.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0)
        let prefix = bytes / Self.record * Self.chunk
        let remainder = bytes % Self.record
        let final = item.size - prefix
        let full = min(prefix, item.size)
        let length = final > 0 && final < Self.chunk && remainder == final + Self.overhead ? item.size : full
        guard recover && length > 0 else { return length }
        let lastIndex = (length - 1) / Self.chunk
        do {
            let input = try FileHandle(forReadingFrom: url)
            defer { try? input.close() }
            _ = try read(input, id: id, index: lastIndex, length: length)
            return length
        } catch {
            return lastIndex * Self.chunk
        }
    }

    private func read(_ file: FileHandle, id: String, index: Int64, length: Int64) throws -> Data {
        let offset = index * Self.chunk
        guard offset < length else { throw CocoaError(.fileReadCorruptFile) }
        try file.seek(toOffset: UInt64(index * Self.record))
        let expected = Int(min(Self.chunk, length - offset) + Self.overhead)
        guard let bytes = try file.read(upToCount: expected), bytes.count == expected else { throw CocoaError(.fileReadCorruptFile) }
        return try decode(bytes, id: id, index: index)
    }

    func read(_ item: FileTransfer, index: UInt32) throws -> Data {
        try migrate(item)
        let input = try FileHandle(forReadingFrom: sealed(item.storageID))
        defer { try? input.close() }
        return try read(input, id: item.storageID, index: Int64(index), length: item.size)
    }

    func append(_ item: FileTransfer, bytes: Data, index: UInt32) throws {
        let id = item.storageID
        let url = sealed(id)
        if !FileManager.default.fileExists(atPath: url.path) { try makeFile(url) }
        let output = try FileHandle(forWritingTo: url)
        defer { try? output.close() }
        let offset = UInt64(Int64(index) * Self.record)
        try output.truncate(atOffset: offset)
        try output.seek(toOffset: offset)
        try output.write(contentsOf: encode(bytes, id: id, index: Int64(index)))
    }

    func hash(_ item: FileTransfer) throws -> String {
        var hash = SHA256()
        try stream(item) { hash.update(data: $0) }
        return Hex.encode(Data(hash.finalize()))
    }

    func stream(_ item: FileTransfer, write: (Data) throws -> Void) throws {
        try migrate(item)
        guard item.size > 0 else { return }
        let input = try FileHandle(forReadingFrom: sealed(item.storageID))
        defer { try? input.close() }
        var offset: Int64 = 0
        while offset < item.size {
            let data = try read(input, id: item.storageID, index: offset / Self.chunk, length: item.size)
            try write(data)
            offset += Int64(data.count)
        }
    }
}
