import Foundation

/// A readonly snapshot exported to the iOS extension's shared Keychain. No clipboard history is included.
public struct ShareSeed: Codable, Sendable {
    public var state: Data
    public var groupId: String
    public var groupKey: Data
    public var deviceName: String
    public var model: String?
    public var appVersion: String?
    public var members: [MemberRecord]
    public var paused: Bool
    public var images: Bool
    public var remote: TailnetStatus?
    /// When a timed pause ends (Unix ms); nil when it lasts until the user resumes.
    public var pausedUntil: Int64?
    /// "Remove location from photos" (PROTOCOL.md §13.5). Seeds from 1.5 do not have it: on.
    public var removesPhotoLocation: Bool?
    /// The key of the device's identity (PROTOCOL.md §16.2).
    var identity: Data?

    /// The seed is as old as the last time the app was open: a timed pause may be over by now.
    public var isPaused: Bool { paused && pausedUntil.map { $0 > nowMs() } ?? true }
}

public final class MemorySecretStore: SecretStore {
    private var values: [String: Data] = [:]
    public init() {}
    public func load(_ account: String) -> Data? { values[account] }
    public func save(_ data: Data, account: String) throws { values[account] = data }
    public func delete(_ account: String) { values[account] = nil }
}

public extension NearclipNode {
    /// The extension owns a separate temporary engine; it never opens the main app's live history files.
    static func shareNode(seed: ShareSeed, directory: URL) throws -> NearclipNode {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try seed.state.write(to: directory.appendingPathComponent("state.json"), options: [.atomic])
        let secrets = MemorySecretStore()
        try secrets.save(seed.groupKey, account: "group-key-" + seed.groupId)
        if let identity = seed.identity { try secrets.save(identity, account: "identity-key") }
        var config = Config(stateDirectory: directory, deviceName: seed.deviceName, platform: "ios", model: seed.model, appVersion: seed.appVersion,
                            port: 0, bonjour: true, secretStore: secrets)
        config.comparesHistory = false
        let node = try NearclipNode(config: config)
        if let remote = seed.remote { node.borrowShareRoute(remote) }
        node.setRemovesPhotoLocation(seed.removesPhotoLocation ?? true)
        // It is only there to send: nothing in it opens links or searches images.
        node.setOpensLinks(false)
        node.setReadsImageText(false)
        return node
    }
}
