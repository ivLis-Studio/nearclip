import CryptoKit
import Foundation
import Network

/// How the share extension of the Mac app hands something over to the app (DESIGN.md §9.15).
///
/// The two have no folder in common: that takes a signature which the download from the website may not have. So the extension waits on
/// a port that only this Mac can reach, and opens the app with a link that carries the port and a key for this one time. The app looks
/// at who sent the link and connects. From then on everything is sealed with the key:
///
///     extension   hello           what kind of thing it is
///     app         state           the devices and whether syncing is paused, again whenever that changes
///     extension   send            where it goes and the sizes of its parts, then their bytes
///     app         sent, failed
///
/// Anything that does not fit ends the connection without an answer. The extension is built with this file but without the rest of the
/// kit, so nothing of the kit is used here.
public enum ShareHandover {
    public enum Kind: String, Codable, Sendable { case text, image, files }

    public struct Ended: Error {}

    /// `nearclip://share?port=…&key=…`
    public struct Link: Equatable, Sendable {
        public let port: UInt16
        public let key: Data

        public init(port: UInt16, key: Data) { self.port = port; self.key = key }

        /// Whether a link belongs here, also when something is wrong with it.
        public static func isMeant(by url: URL) -> Bool { url.scheme?.lowercased() == "nearclip" && url.host()?.lowercased() == "share" }

        public init?(_ url: URL) {
            guard Self.isMeant(by: url), let items = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems, items.count == 2,
                  let port = items.first(where: { $0.name == "port" })?.value.flatMap(UInt16.init), port > 0,
                  let key = items.first(where: { $0.name == "key" })?.value.flatMap({ Data(base64Encoded: $0) }), key.count == 32 else { return nil }
            self.init(port: port, key: key)
        }

        public var url: URL {
            var c = URLComponents()
            c.scheme = "nearclip"
            c.host = "share"
            c.queryItems = [URLQueryItem(name: "port", value: String(port)), URLQueryItem(name: "key", value: key.base64EncodedString())]
            return c.url!
        }
    }

    /// What the window of the extension shows about the app.
    public struct State: Codable, Equatable, Sendable {
        /// "Syncing paused", with the time it ends when there is one; nil while syncing is on.
        public var paused: String?
        public var devices: [Device]
        public init(paused: String?, devices: [Device]) { self.paused = paused; self.devices = devices }
    }

    public struct Device: Codable, Equatable, Identifiable, Sendable {
        public var id: String
        public var name: String
        /// SF Symbol.
        public var symbol: String
        /// "Connected · Same network", or why it cannot get this.
        public var status: String
        public var isOnline: Bool
        /// It gets this now, or when it is back.
        public var isAble: Bool

        public init(id: String, name: String, symbol: String, status: String, isOnline: Bool, isAble: Bool) {
            self.id = id; self.name = name; self.symbol = symbol; self.status = status; self.isOnline = isOnline; self.isAble = isAble
        }
    }

    /// What the user sends. The bytes of its parts follow in the same order.
    public struct Request: Codable, Equatable, Sendable {
        public struct Part: Codable, Equatable, Sendable {
            public enum Content: String, Codable, Sendable { case text, html, rtf, image, file }
            public var content: Content
            public var size: Int64
            /// Of a file.
            public var name: String?
            public init(_ content: Content, size: Int64, name: String? = nil) { self.content = content; self.size = size; self.name = name }
        }

        /// The limits of a clip (PROTOCOL.md §7). A picture may be larger, because it can go as a file.
        public static let maxText: Int64 = 4 * 1_048_576
        public static let maxFormat: Int64 = 2 * 1_048_576
        public static let maxImage: Int64 = 256 * 1_048_576
        public static let maxFiles = 20
        static let maxFile: Int64 = 1 << 50

        /// nil: all devices.
        public var devices: [String]?
        public var parts: [Part]
        public init(devices: [String]?, parts: [Part]) { self.devices = devices; self.parts = parts }

        /// One text with each of its formats at most once, or one picture, or files. The app asks before it takes the first byte.
        public var isValid: Bool {
            if let devices {
                guard (1...256).contains(devices.count), devices.allSatisfy({ UUID(uuidString: $0) != nil }) else { return false }
            }
            guard let first = parts.first, parts.allSatisfy(Self.fits) else { return false }
            let contents = Set(parts.map(\.content))
            switch first.content {
            case .text: return contents.count == parts.count && contents.isSubset(of: [.text, .html, .rtf])
            case .image: return parts.count == 1
            case .file: return parts.count <= Self.maxFiles && contents == [.file]
            case .html, .rtf: return false
            }
        }

        private static func fits(_ part: Part) -> Bool {
            switch part.content {
            case .text: return (1...maxText).contains(part.size)
            case .html, .rtf: return (1...maxFormat).contains(part.size)
            case .image: return (1...maxImage).contains(part.size)
            case .file: return (0...maxFile).contains(part.size) && isFileName(part.name ?? "")
            }
        }

        /// The name of a file in a folder, and no way out of it. By bytes, because a mark after a slash makes another character of it.
        private static func isFileName(_ name: String) -> Bool {
            (1...255).contains(name.utf8.count) && name != "." && name != ".." && !name.utf8.contains { $0 == UInt8(ascii: "/") || $0 == 0 }
        }
    }

    public enum Message: Codable, Equatable, Sendable {
        // From the extension.
        case hello(Kind)
        case resume
        case send(Request)
        // From the app.
        case state(State)
        /// With what there is to say other than that.
        case sent(String?)
        case failed(String)
    }

    // MARK: - Meeting

    /// Opens "Add Device". It is a link because the system brings the app to the front with it, which the app cannot do by itself.
    public static let addDevice = URL(string: "nearclip://share/add-device")!

    private static let queue = DispatchQueue(label: "studio.ivlis.nearclip.share")

    private static var parameters: NWParameters {
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        return NWParameters(tls: nil, tcp: tcp)
    }

    /// The end of the extension. `open` opens the app with the link, and calls its second argument when that does not work.
    public static func offer(_ kind: Kind, patience: TimeInterval = 20,
                             open: @escaping @Sendable (Link, @escaping @Sendable () -> Void) -> Void) async throws -> (Channel, State) {
        let key = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0) }
        let parameters = parameters
        parameters.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: .any)
        let listener = try NWListener(using: parameters)
        defer { listener.cancel() }
        let (callers, calls) = AsyncStream.makeStream(of: NWConnection.self)
        listener.newConnectionHandler = { calls.yield($0) }
        listener.stateUpdateHandler = { [weak listener] state in
            switch state {
            case .ready: if let port = listener?.port { open(Link(port: port.rawValue, key: key)) { calls.finish() } }
            case .failed, .cancelled: calls.finish()
            default: break
            }
        }
        listener.start(queue: queue)
        queue.asyncAfter(deadline: .now() + patience) { calls.finish() }
        for await caller in callers {
            // Every program on this Mac can call. Only the app has the key.
            let channel = Channel(caller, key: key, end: .shareExtension)
            if (try? await channel.send(.hello(kind))) != nil, case .state(let state)? = try? await channel.message(within: 5) { return (channel, state) }
            channel.close()
        }
        throw Ended()
    }

    /// The end of the app: connects to where the link says and learns what kind of thing waits there.
    public static func answer(_ link: Link) async throws -> (Channel, Kind) {
        guard let port = NWEndpoint.Port(rawValue: link.port) else { throw Ended() }
        let channel = Channel(NWConnection(host: .ipv4(.loopback), port: port, using: parameters), key: link.key, end: .app)
        guard case .hello(let kind)? = try? await channel.message(within: 10) else {
            channel.close()
            throw Ended()
        }
        return (channel, kind)
    }

    // MARK: - Talking

    /// One end of the connection. A frame is its length and AES-256-GCM, with a key for each direction and the number of the frame as
    /// the nonce, so one that is missing, repeated or from somebody else does not open.
    public final class Channel: @unchecked Sendable {
        enum End: String { case app, shareExtension }

        static let chunk = 1 << 20
        private static let tag = 16

        private let connection: NWConnection
        private let own: SymmetricKey
        private let other: SymmetricKey
        /// The app sends its state while it does other things: a frame gets its number and leaves in one step.
        private let lock = NSLock()
        private var sent: UInt64 = 0
        private var received: UInt64 = 0

        init(_ connection: NWConnection, key: Data, end: End) {
            func derived(_ end: End) -> SymmetricKey {
                HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: key), info: Data(end.rawValue.utf8), outputByteCount: 32)
            }
            self.connection = connection
            own = derived(end)
            other = derived(end == .app ? .shareExtension : .app)
            connection.stateUpdateHandler = { [weak connection] state in
                switch state {
                // Nobody there now means nobody there later.
                case .waiting, .failed: connection?.cancel()
                default: break
                }
            }
            connection.start(queue: ShareHandover.queue)
        }

        /// Whoever still waits for the other side gets an error.
        public func close() { connection.cancel() }

        public func send(_ message: Message) async throws { try await send(JSONEncoder().encode(message)) }

        /// The next message. The connection ends when it takes too long.
        public func message(within seconds: TimeInterval? = nil) async throws -> Message {
            let alarm = DispatchWorkItem { [weak self] in self?.close() }
            if let seconds { ShareHandover.queue.asyncAfter(deadline: .now() + seconds, execute: alarm) }
            defer { alarm.cancel() }
            return try await JSONDecoder().decode(Message.self, from: receive())
        }

        /// The bytes of a part. `read` is asked for at most so many at a time.
        public func send(_ size: Int64, from read: (Int) throws -> Data?) async throws {
            var left = size
            while left > 0 {
                guard let piece = try read(Int(min(left, Int64(Self.chunk)))), !piece.isEmpty, piece.count <= left else { throw Ended() }
                try await send(piece)
                left -= Int64(piece.count)
            }
        }

        public func receive(_ size: Int64, to write: (Data) throws -> Void) async throws {
            var left = size
            while left > 0 {
                let piece = try await receive()
                guard !piece.isEmpty, piece.count <= left else { throw Ended() }
                try write(piece)
                left -= Int64(piece.count)
            }
        }

        /// Returns when the system has taken it, so a slow reader slows the writer down.
        private func send(_ data: Data) async throws {
            guard data.count <= Self.chunk else { throw Ended() }
            try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
                lock.withLock {
                    do {
                        let box = try AES.GCM.seal(data, using: own, nonce: Self.nonce(sent))
                        sent += 1
                        var frame = withUnsafeBytes(of: UInt32(data.count + Self.tag).bigEndian) { Data($0) }
                        frame.append(box.ciphertext)
                        frame.append(box.tag)
                        connection.send(content: frame, completion: .contentProcessed { error in
                            if let error { done.resume(throwing: error) } else { done.resume() }
                        })
                    } catch {
                        done.resume(throwing: error)
                    }
                }
            }
        }

        private func receive() async throws -> Data {
            let length = try await read(4).reduce(0) { $0 << 8 | Int($1) }
            guard (Self.tag...Self.chunk + Self.tag).contains(length) else { throw Ended() }
            let frame = try await read(length)
            let box = try AES.GCM.SealedBox(nonce: Self.nonce(received), ciphertext: frame.dropLast(Self.tag), tag: frame.suffix(Self.tag))
            received += 1
            return try AES.GCM.open(box, using: other)
        }

        private func read(_ count: Int) async throws -> Data {
            try await withCheckedThrowingContinuation { done in
                connection.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, error in
                    if let data, data.count == count { done.resume(returning: data) } else { done.resume(throwing: error ?? Ended()) }
                }
            }
        }

        private static func nonce(_ number: UInt64) throws -> AES.GCM.Nonce {
            try AES.GCM.Nonce(data: Data(count: 4) + withUnsafeBytes(of: number.bigEndian) { Data($0) })
        }
    }
}
