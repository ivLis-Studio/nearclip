import CryptoKit
import Foundation

/// Device-local storage key, independent of the sync group. File names are authenticated as AAD.
final class LocalVault {
    private let key: SymmetricKey
    private let lock = NSRecursiveLock()
    private static let magic = Data("NCV1".utf8)
    init(secrets: SecretStore) throws {
        let account = "local-history-v1"
        if let bytes = try secrets.loadChecked(account) {
            guard bytes.count == 32 else { throw NearclipError.crypto("invalid local history key") }
            key = SymmetricKey(data: bytes)
        } else {
            let bytes = NCCrypto.random(32)
            try secrets.save(bytes, account: account)
            key = SymmetricKey(data: bytes)
        }
    }
    func transferKey() -> SymmetricKey {
        HKDF<SHA256>.deriveKey(inputKeyMaterial: key, info: Data("nearclip-transfer-v1".utf8), outputByteCount: 32)
    }
    func read(_ url: URL) throws -> Data {
        let data = try Data(contentsOf: url)
        if data.starts(with: Self.magic) {
            let box = try AES.GCM.SealedBox(combined: data.dropFirst(4))
            return try AES.GCM.open(box, using: key, authenticating: Data(url.lastPathComponent.utf8))
        }
        // Upgrade only after a successful atomic encrypted write; never discard the old content on failure.
        lock.lock(); defer { lock.unlock() }
        guard try !Data(contentsOf: url).starts(with: Self.magic) else { return try read(url) }
        try write(data, to: url)
        return data
    }
    /// Encrypts a file that is not yet.
    func upgrade(_ url: URL) {
        guard let file = try? FileHandle(forReadingFrom: url) else { return }
        let start = try? file.read(upToCount: Self.magic.count)
        try? file.close()
        if start != Self.magic { _ = try? read(url) }
    }
    func write(_ data: Data, to url: URL) throws {
        lock.lock(); defer { lock.unlock() }
        let box = try AES.GCM.seal(data, using: key, authenticating: Data(url.lastPathComponent.utf8))
        try (Self.magic + box.combined!).write(to: url, options: [.atomic])
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }
}
