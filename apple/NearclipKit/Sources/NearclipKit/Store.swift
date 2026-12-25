import Foundation
import Security

/// Where the group key lives. Apps use the Keychain, the CLI a file.
public protocol SecretStore: AnyObject {
    func load(_ account: String) -> Data?
    func loadChecked(_ account: String) throws -> Data?
    func save(_ data: Data, account: String) throws
    func delete(_ account: String)
}

public extension SecretStore {
    func loadChecked(_ account: String) throws -> Data? { load(account) }
}

public final class FileSecretStore: SecretStore {
    let directory: URL

    public init(directory: URL) {
        self.directory = directory
        try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    }

    private func url(_ account: String) -> URL { directory.appendingPathComponent(account + ".secret") }

    public func load(_ account: String) -> Data? { try? Data(contentsOf: url(account)) }

    public func save(_ data: Data, account: String) throws {
        let u = url(account)
        try data.write(to: u, options: [.atomic])
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: u.path)
    }

    public func delete(_ account: String) { try? FileManager.default.removeItem(at: url(account)) }
}

public final class KeychainSecretStore: SecretStore {
    let service: String

    public init(service: String = "studio.ivlis.nearclip") { self.service = service }

    private func base(_ account: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: service,
         kSecAttrAccount as String: account]
    }

    public func load(_ account: String) -> Data? {
        var q = base(account)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess else { return nil }
        return out as? Data
    }

    public func loadChecked(_ account: String) throws -> Data? {
        var q = base(account)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary, &out)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = out as? Data else { throw NearclipError.io("keychain \(status)") }
        return data
    }

    public func save(_ data: Data, account: String) throws {
        // Updating in place preserves the previous key if the Keychain is temporarily unavailable.
        let attributes: [String: Any] = [kSecValueData as String: data]
        let updated = SecItemUpdate(base(account) as CFDictionary, attributes as CFDictionary)
        if updated == errSecSuccess { return }
        guard updated == errSecItemNotFound else { throw NearclipError.io("keychain \(updated)") }
        var q = base(account)
        q[kSecValueData as String] = data
        q[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(q as CFDictionary, nil)
        guard status == errSecSuccess else { throw NearclipError.io("keychain \(status)") }
    }

    public func delete(_ account: String) { SecItemDelete(base(account) as CFDictionary) }
}

/// The newest "clear history" of the current group, `at` in this device's clock (PROTOCOL.md §12.2).
struct ClearMarker: Codable, Equatable {
    var id: String
    var at: Int64
    var group: String
}

/// A pin change for a clip that is not stored yet (§12.4); `at`: when it was remembered.
struct PendingPin: Codable, Equatable {
    var pinned: Bool
    var ts: Int64
    var at: Int64
}

/// The same for a folder (§14.3).
struct PendingFolder: Codable, Equatable {
    var name: String
    var ts: Int64
    var at: Int64
}

/// The same for keywords (§15.2).
struct PendingKeywords: Codable, Equatable {
    var words: [String]
    var ts: Int64
    var at: Int64
}

/// A key this device does not use any more: the one of a group it merged out of (PROTOCOL.md §5.3), or an earlier one of its group (§16.2). It
/// stays in the secret store for a while, so that members that were away can still be handed the current one.
struct PreviousGroup: Codable, Equatable {
    var id: String
    var mergedAt: Int64
    /// Everyone who knows the key. Once one of them is removed, knowing it is not enough any more.
    var members: [String]
    /// Members not seen with the current key yet.
    var waiting: [String]
    /// The tag of the key, for one that was replaced by another one of the same group.
    var replaced: String?
    /// Its members have to show who they are.
    var needsProof: Bool?
    /// The members that were removed with this key.
    var gone: [String]?

    static let lifetime: Int64 = 30 * 86_400_000
    /// With a proof it does not matter how long somebody was away.
    static let lifetimeWithProof: Int64 = 365 * 86_400_000
    static let limit = 16

    /// Where the key is in the secret store.
    var account: String { replaced.map { "old-key-" + $0 } ?? "group-key-" + id }
}

struct PersistedState: Codable {
    var deviceId: String
    var deviceName: String
    var groupId: String
    var joinedAt: Int64
    var members: [MemberRecord]
    var endpoints: [String: [Endpoint]]
    var lastSeen: [String: Int64]
    /// Until 1.8. Now the deletions have a file of their own, and this stays empty.
    var tombstones: [String: Int64]
    var clipboardOrder: Int64?
    var policies: [String: SyncPolicy]?
    var clear: ClearMarker?
    var pendingPins: [String: PendingPin]?
    var clearTombstones: Set<String>?
    /// When this device installed a rotated group key (§12.8).
    var rekeyedAt: Int64?
    /// When each member last opened a session with this device (§12.8).
    var sessionAt: [String: Int64]?
    /// Groups this device merged out of whose members have not all followed yet, oldest first (§5.3).
    var previous: [PreviousGroup]?
    /// The members that this very device was paired with, and the identity key each had then, empty for none (§16.2).
    var paired: [String: String]?
    /// The identity keys that members have shown themselves on a session with the current key of the group (§16.2).
    var shown: [String: String]?
    /// Members whose identity took the place of another one, and when. Until it counts, it is no reason to give one the key.
    var doubted: [String: Int64]?
    var pendingFolders: [String: PendingFolder]?
    /// What the members of the group get (§14.5).
    var rules: [RuleItem]?
    var pendingKeywords: [String: PendingKeywords]?
    /// Folders that fill themselves (§16.4).
    var autoFolders: [AutoFolderItem]?
}
