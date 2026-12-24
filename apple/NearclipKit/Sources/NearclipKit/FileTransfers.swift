import CryptoKit
import Foundation

public struct FileTransfer: Codable, Identifiable, Sendable {
    public enum Status: String, Codable, Sendable {
        case waiting, offered, active, completed, declined, cancelled, failed
    }

    public let id: String
    public let peer: String
    public let group: String
    public let name: String
    public let size: Int64
    public let sha: String
    public let outgoing: Bool
    public let created: Date
    public var status: Status
    public var bytes: Int64
    public var hidden: Bool? = nil
    public var savedLocally: Bool? = nil
    var payloadID: String? = nil
    var storageID: String { payloadID ?? id }
    public var waitReason: String? = nil
    /// Files copied together on a computer (PROTOCOL.md §12.7): batch id, number of files and their total size.
    public var batch: String? = nil
    public var batchCount: Int? = nil
    public var batchTotal: Int64? = nil
    /// When the batch was copied, in this device's clock.
    public var copiedAt: Int64? = nil
    /// The user took it while it would use mobile data, so it goes on there (§14.6).
    var overMobile: Bool? = nil
    /// Where it went: Nearclip keeps no copy of a file in the folder the user chose for received files (DESIGN.md §9.13).
    public var savedTo: String? = nil
    /// When it was complete.
    public var arrived: Date? = nil
    public var inLibrary: Bool { !outgoing && status == .completed && savedLocally != false && bytes >= 0 }
    public var terminal: Bool { [.completed, .declined, .cancelled, .failed].contains(status) }
}

/// `file_offer.clip`: the offer is part of a copied batch (§12.7).
struct FileClipInfo: Codable {
    var batch: String
    var count: Int
    var total: Int64
    var ageMs: Int64?
}

struct FileMessage: Codable {
    var t: String
    var id: String
    var name: String? = nil
    var size: Int64? = nil
    var sha: String? = nil
    var index: UInt32? = nil
    var status: FileTransfer.Status? = nil
    var count: Int? = nil
    var clip: FileClipInfo? = nil
}

/// The node queue owns the journal. The filesystem holds the verified prefix, so a reconnect
/// or app restart can request the next chunk without keeping a connection or a file in memory.
final class FileTransfers {
    private let root: URL
    private let manager = FileManager.default
    private let vault: LocalVault
    let payloads: TransferPayload
    private(set) var items: [String: FileTransfer] = [:]
    static let maximumSize = (Int64(UInt32.max) + 1) * Int64(Wire.chunkSize)
    static let automaticLimit = 30_000_000
    private static let capacity = 200
    private static let retainedReceipts = 800

    init(_ root: URL, secrets: SecretStore) throws {
        self.root = root
        self.vault = try LocalVault(secrets: secrets)
        self.payloads = TransferPayload(root: root, key: vault.transferKey())
        try manager.createDirectory(at: root, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        var url = root
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try? url.setResourceValues(values)
        for path in (try? manager.contentsOfDirectory(at: root, includingPropertiesForKeys: nil)) ?? [] where path.pathExtension == "json" {
            guard let data = try? vault.read(path),
                  let item = try? JSONDecoder().decode(FileTransfer.self, from: data),
                  Self.validID(item.id), item.id == path.deletingPathExtension().lastPathComponent else { continue }
            guard Self.validID(item.storageID) else { continue }
            items[item.id] = item
        }
    }

    static func validID(_ id: String) -> Bool {
        id.count == 36 && UUID(uuidString: id) != nil
    }

    static func name(_ value: String) -> String {
        let base = value.split(whereSeparator: { $0 == "/" || $0 == "\\" }).last ?? "File"
        // Composed (NFC): macOS file URLs carry decomposed names, which other systems show as loose jamo.
        let safe = String(String(base).composed.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) })
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return safe.isEmpty || safe == "." || safe == ".." ? "File" : String(safe.unicodeScalars.prefix(160))
    }

    func hasCapacity(group: String) -> Bool {
        let receipts = items.values.filter { ($0.bytes < 0 || $0.hidden == true || $0.savedTo != nil) && !$0.inLibrary }.sorted { $0.created > $1.created }
        for old in receipts.dropFirst(Self.retainedReceipts) { remove(old) }
        return items.values.filter { $0.group == group && !$0.terminal }.count < Self.capacity
    }

    func save(_ item: FileTransfer) throws {
        try vault.write(JSONEncoder().encode(item), to: root.appendingPathComponent(item.id + ".json"))
        items[item.id] = item
    }

    func updateProgress(_ item: FileTransfer) { items[item.id] = item }

    func remove(_ item: FileTransfer) {
        try? manager.removeItem(at: root.appendingPathComponent(item.id + ".json"))
        deletePayload(item)
        items[item.id] = nil
    }

    func deletePayload(_ item: FileTransfer) {
        // A copied batch shares one staged file between its recipients (§12.7).
        if !items.values.contains(where: { $0.id != item.id && $0.storageID == item.storageID && Self.needsPayload($0) }) {
            payloads.delete(item.storageID)
        }
    }

    /// A pending or retryable send, or a received file, still reads its payload.
    static func needsPayload(_ t: FileTransfer) -> Bool {
        t.outgoing ? (!t.terminal || t.status == .failed) : (t.inLibrary || !t.terminal)
    }

    func canStore(_ size: Int64) -> Bool {
        let attrs = try? manager.attributesOfFileSystem(forPath: root.path)
        guard let free = attrs?[.systemFreeSize] as? NSNumber else { return false }
        let records = (size + Int64(Wire.chunkSize) - 1) / Int64(Wire.chunkSize)
        return size + records * 28 <= free.int64Value
    }
}
