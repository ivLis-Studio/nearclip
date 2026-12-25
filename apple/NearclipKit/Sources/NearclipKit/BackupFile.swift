import CommonCrypto
import CryptoKit
import Foundation

/// Why a backup cannot be read (PROTOCOL.md §14.7).
public enum BackupError: String, Error, Sendable {
    /// No backup file.
    case format
    /// Made by a newer Nearclip.
    case version
    case password
    /// Cut off or changed.
    case damaged
}

/// What a backup holds.
public struct BackupSummary: Hashable, Sendable {
    /// When it was made (Unix ms), and by which version on which platform.
    public var created: Int64
    public var app: String?
    public var platform: String?
    public var clips: Int
    public var pinned: Int
    public var images: Int
}

/// An item of a backup: the clip, what belongs to it on this device, and where it came from.
struct BackupItem: Codable {
    var t = "clip"
    var clip: Clip
    var at: Int64?
    var pin: PinState?
    var folder: FolderState?
    var keywords: KeywordState?
    var title: String?
    var imageText: String?
    var srcName: String?
    var srcPlatform: String?
}

private struct BackupManifest: Codable { var t = "backup"; var v: Int? = 1; var created: Int64?; var app: String?; var platform: String?; var clips: Int?; var pinned: Int?; var images: Int? }
private struct BackupEnd: Codable { var t = "end"; var clips: Int }

/// The backup file (PROTOCOL.md §14.7; spec/backup.py is the reference, spec/backup-vectors.json the files every app reads).
/// It is written and read record by record, so that a backup of many images needs no more memory than one of them.
enum BackupFile {
    static let magic = Data("NCBK".utf8)
    static let version: UInt8 = 1
    static let iterations = 600_000
    /// A file cannot keep a device busy for minutes.
    static let mostIterations = 5_000_000
    static let longestHeader = 4096

    struct Header: Codable { var kdf: String; var iterations: Int; var salt: String }

    static func key(_ password: String, salt: Data, iterations: Int) -> SymmetricKey {
        // Composed: some keyboards and dialogs write a password with loose accents.
        let password = password.composed.utf8.map { CChar(bitPattern: $0) }
        var key = [UInt8](repeating: 0, count: 32)
        let status = CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), password + [0], password.count, [UInt8](salt), salt.count,
                                          CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), UInt32(iterations), &key, key.count)
        precondition(status == kCCSuccess, "PBKDF2 failed")
        return SymmetricKey(data: key)
    }

    private static func bigEndian(_ n: Int) -> Data { withUnsafeBytes(of: UInt32(n).bigEndian) { Data($0) } }

    // MARK: Writing

    /// Writes the records in order. Nothing is a backup until `finish`.
    struct Writer {
        private let file: FileHandle
        private let header: Data
        private let key: SymmetricKey
        private var counter: UInt64 = 0
        private(set) var clips = 0

        init(_ file: FileHandle, password: String, summary: BackupSummary, salt: Data = NCCrypto.random(16), iterations: Int = BackupFile.iterations) throws {
            self.file = file
            header = try Wire.encoder.encode(Header(kdf: "pbkdf2-sha256", iterations: iterations, salt: Base64URL.encode(salt)))
            key = BackupFile.key(password, salt: salt, iterations: iterations)
            try file.write(contentsOf: magic + [version] + bigEndian(header.count) + header)
            try write(json: Wire.encoder.encode(BackupManifest(created: summary.created, app: summary.app, platform: summary.platform,
                                                               clips: summary.clips, pinned: summary.pinned, images: summary.images)))
        }

        private mutating func write(_ plain: Data) throws {
            let box = try AES.GCM.seal(plain, using: key, nonce: AES.GCM.Nonce(data: NCCrypto.nonce(counter)), authenticating: header)
            counter += 1
            try file.write(contentsOf: bigEndian(box.ciphertext.count + box.tag.count) + box.ciphertext + box.tag)
        }

        private mutating func write(json: Data) throws { try write(Data([Wire.typeJSON]) + json) }

        /// False when the item does not fit into a record, not even without its formats.
        mutating func add(_ item: BackupItem, blob: Data?) throws -> Bool {
            var item = item, json = try Wire.encoder.encode(item)
            if json.count + 17 > Wire.maxFrame {
                item.clip.html = nil
                item.clip.rtf = nil
                json = try Wire.encoder.encode(item)
                guard json.count + 17 <= Wire.maxFrame else { return false }
            }
            try write(json: json)
            clips += 1
            guard let blob else { return true }
            for (index, start) in stride(from: 0, to: blob.count, by: Wire.chunkSize).enumerated() {
                let chunk = blob.dropFirst(start).prefix(Wire.chunkSize)
                try write(Data([Wire.typeChunk]) + Data(item.clip.id.utf8) + bigEndian(index) + chunk)
            }
            return true
        }

        mutating func finish() throws {
            try write(json: Wire.encoder.encode(BackupEnd(clips: clips)))
            try file.synchronize()
        }
    }

    // MARK: Reading

    enum Part {
        case item(BackupItem)
        /// A piece of the picture of the item before it.
        case chunk(Data)
    }

    struct Opened: Sendable {
        let url: URL
        let header: Data
        let key: SymmetricKey
    }

    /// Checks the start of the file and derives the key. Whether the password is right shows with the first record.
    static func open(_ url: URL, password: String) throws -> Opened {
        let file = try FileHandle(forReadingFrom: url)
        defer { try? file.close() }
        let start = try file.read(upToCount: 9) ?? Data()
        guard start.count == 9, start.starts(with: magic) else { throw BackupError.format }
        guard start[4] == version else { throw BackupError.version }
        let length = start.suffix(4).reduce(0) { $0 << 8 | Int($1) }
        guard (2...longestHeader).contains(length), let header = try file.read(upToCount: length), header.count == length,
              let info = try? Wire.decoder.decode(Header.self, from: header), info.kdf == "pbkdf2-sha256", (1...mostIterations).contains(info.iterations),
              let salt = Base64URL.decode(info.salt), (8...64).contains(salt.count) else { throw BackupError.damaged }
        return Opened(url: url, header: header, key: key(password, salt: salt, iterations: info.iterations))
    }

    /// Goes through the whole file and hands out its parts. Whoever keeps them must wait for the end: only then the file has
    /// proved to be complete.
    @discardableResult
    static func read(_ backup: Opened, progress: ((Double) -> Void)? = nil, each: (Part) throws -> Void = { _ in }) throws -> BackupSummary {
        let file = try FileHandle(forReadingFrom: backup.url)
        defer { try? file.close() }
        let size = try file.seekToEnd()
        var at = UInt64(9 + backup.header.count)
        try file.seek(toOffset: at)
        var counter: UInt64 = 0
        var summary: BackupSummary?
        var ended = false
        var picture: (id: Data, size: Int, sha: String, received: Int, hash: SHA256)?

        func finishPicture() throws {
            guard let p = picture else { return }
            guard p.received == p.size, Hex.encode(Data(p.hash.finalize())) == p.sha else { throw BackupError.damaged }
            picture = nil
        }

        while at < size {
            try Task.checkCancellation()
            // Every record is a large piece of memory that Foundation would only release at the end.
            try autoreleasepool {
                guard let prefix = try file.read(upToCount: 4), prefix.count == 4 else { throw BackupError.damaged }
                let length = prefix.reduce(0) { $0 << 8 | Int($1) }
                guard (17...Wire.maxFrame).contains(length), let sealed = try file.read(upToCount: length), sealed.count == length else { throw BackupError.damaged }
                guard let box = try? AES.GCM.SealedBox(nonce: AES.GCM.Nonce(data: NCCrypto.nonce(counter)), ciphertext: sealed.dropLast(16), tag: sealed.suffix(16)),
                      let plain = try? AES.GCM.open(box, using: backup.key, authenticating: backup.header) else {
                    throw counter == 0 ? BackupError.password : .damaged
                }
                counter += 1
                at += UInt64(4 + length)
                guard !ended else { throw BackupError.damaged }
                let content = plain.dropFirst()
                switch plain.first {
                case Wire.typeChunk:
                    let chunk = content.dropFirst(40), index = content.dropFirst(36).prefix(4).reduce(0) { $0 << 8 | Int($1) }
                    guard content.count > 40, chunk.count <= Wire.chunkSize, picture != nil, content.prefix(36) == picture!.id,
                          index * Wire.chunkSize == picture!.received, picture!.received + chunk.count <= picture!.size else { throw BackupError.damaged }
                    picture!.received += chunk.count
                    picture!.hash.update(data: chunk)
                    try each(.chunk(chunk))
                case Wire.typeJSON:
                    let json = Data(content)
                    switch Wire.type(of: json) {
                    case "backup"? where summary == nil:
                        guard let m = try? Wire.decoder.decode(BackupManifest.self, from: json) else { throw BackupError.damaged }
                        // The numbers are counted below. What a file says about itself is no proof.
                        summary = BackupSummary(created: max(0, min(m.created ?? 0, Wire.maxTime)), app: m.app.map(GroupRules.appName),
                                                platform: m.platform.map(GroupRules.appName), clips: 0, pinned: 0, images: 0)
                    case "clip"? where summary != nil:
                        try finishPicture()
                        guard let item = try? Wire.decoder.decode(BackupItem.self, from: json) else { throw BackupError.damaged }
                        if item.clip.isImage {
                            guard let size = item.clip.size, size >= 0, let sha = item.clip.sha else { throw BackupError.damaged }
                            picture = (Data(item.clip.id.utf8), size, sha, 0, SHA256())
                            summary!.images += 1
                        }
                        summary!.clips += 1
                        if item.pin?.pinned == true { summary!.pinned += 1 }
                        try each(.item(item))
                    case "end"?:
                        try finishPicture()
                        guard let end = try? Wire.decoder.decode(BackupEnd.self, from: json), end.clips == summary?.clips else { throw BackupError.damaged }
                        ended = true
                    case nil: throw BackupError.damaged
                    default: break
                    }
                default: break
                }
            }
            progress?(Double(at) / Double(size))
        }
        guard ended, let summary else { throw BackupError.damaged }
        return summary
    }
}

/// A backup that was opened with its password and read from start to end once, to be restored with `restoreBackup`.
public struct CheckedBackup: Sendable {
    let file: BackupFile.Opened
    public let summary: BackupSummary
}
