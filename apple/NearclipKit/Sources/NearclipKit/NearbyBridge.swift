import Foundation
import Network

/// A connection over Bluetooth: values of a few hundred bytes that arrive whole and in order (PROTOCOL.md §16.10).
public protocol NearbyLink: AnyObject {
    /// The most bytes in one value.
    var capacity: Int { get }
    /// `done` is called when the next value may follow, with false when nothing goes any more.
    func send(_ value: Data, done: @escaping (Bool) -> Void)
    func close()
}

/// Carries bytes between the engine and Bluetooth. To the engine it is like the bridge of the tailnet (§10.1): it listens on a port of the loopback address, where a line
/// asks for a member, and connects to the engine when another device has opened a connection. Everything runs on `queue`.
public final class NearbyBridge {
    public let queue: DispatchQueue
    /// Opens a connection to a member that was found.
    private let open: (_ member: String, _ done: @escaping (NearbyLink?) -> Void) -> Void
    /// Hears which member is at the other end of a connection that this one opened. It can be another one than was asked for, when there was no tag.
    public var met: ((NearbyLink, String) -> Void)?
    private let node: NearclipNode
    private let token = Base64URL.encode(NCCrypto.random(18))
    private var listener: NWListener?
    /// Where the engine takes connections that others open.
    private var enginePort: UInt16 = 0
    private var pipes: [ObjectIdentifier: Pipe] = [:]

    public init(node: NearclipNode, queue: DispatchQueue, open: @escaping (_ member: String, _ done: @escaping (NearbyLink?) -> Void) -> Void) {
        (self.node, self.queue, self.open) = (node, queue, open)
    }

    public func start() {
        guard listener == nil else { return }
        let params = FramedConnection.parameters()
        params.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: .any)
        guard let l = try? NWListener(using: params) else { return }
        listener = l
        l.newConnectionHandler = { [weak self] in self?.takeRequest($0) }
        l.stateUpdateHandler = { [weak self, weak l] state in
            guard let self, case .ready = state, let port = l?.port?.rawValue else { return }
            self.node.setNearby((port, self.token), met: { [weak self] port, member in self?.queue.async { self?.found(member, at: port) } }) { [weak self] port in
                self?.queue.async { self?.enginePort = port }
            }
        }
        l.start(queue: queue)
    }

    public func stop() {
        listener?.cancel()
        (listener, enginePort) = (nil, 0)
        node.setNearby(nil)
        for pipe in pipes.values { end(pipe) }
    }

    // MARK: From the engine

    /// "NCBT1 <token> <member id>", answered with one byte like in §10.1.
    private func takeRequest(_ tcp: NWConnection) {
        var line = Data()
        func answer(_ code: UInt8, then: @escaping () -> Void = {}) {
            tcp.send(content: Data([code]), completion: .contentProcessed { _ in if code == 0 { then() } else { tcp.cancel() } })
        }
        func read() {
            tcp.receive(minimumIncompleteLength: 1, maximumLength: 200) { [weak self] data, _, isOver, error in
                guard let self, let data, error == nil else { return tcp.cancel() }
                line.append(data)
                guard line.last == UInt8(ascii: "\n") else { return isOver || line.count > 200 ? tcp.cancel() : read() }
                let words = String(decoding: line.dropLast(), as: UTF8.self).split(separator: " ").map(String.init)
                guard words.count == 3, words[0] == "NCBT1", words[1] == self.token else { return answer(1) }
                self.open(words[2]) { link in
                    self.queue.async {
                        guard let link, self.listener != nil else {
                            link?.close()
                            return answer(2)
                        }
                        let pipe = self.join(tcp, link)
                        answer(0) { pipe.start() }
                    }
                }
            }
        }
        tcp.stateUpdateHandler = { state in if case .failed = state { tcp.cancel() } }
        tcp.start(queue: queue)
        read()
    }

    private func found(_ member: String, at port: UInt16) {
        let pipe = pipes.values.first { if case .hostPort(_, let its) = $0.tcp.endpoint { its.rawValue == port } else { false } }
        if let pipe { met?(pipe.link, member) }
    }

    // MARK: From Bluetooth

    /// Another device has opened this connection.
    public func accept(_ link: NearbyLink) {
        guard let port = NWEndpoint.Port(rawValue: enginePort), enginePort > 0 else { return link.close() }
        let tcp = NWConnection(host: .ipv4(.loopback), port: port, using: FramedConnection.parameters()), pipe = join(tcp, link)
        tcp.start(queue: queue)
        pipe.start()
    }

    public func received(_ value: Data, on link: NearbyLink) {
        guard let pipe = pipes[ObjectIdentifier(link)] else { return }
        if !pipe.take(value) { end(pipe) }
    }

    public func closed(_ link: NearbyLink) { pipes[ObjectIdentifier(link)].map(end) }

    private func join(_ tcp: NWConnection, _ link: NearbyLink) -> Pipe {
        let pipe = Pipe(tcp, link)
        pipes[ObjectIdentifier(link)] = pipe
        pipe.ended = { [weak self, weak pipe] in if let pipe { self?.end(pipe) } }
        tcp.stateUpdateHandler = { [weak pipe] state in
            switch state {
            case .failed, .cancelled, .waiting: pipe?.ended?()
            default: break
            }
        }
        return pipe
    }

    private func end(_ pipe: Pipe) {
        guard pipes.removeValue(forKey: ObjectIdentifier(pipe.link)) != nil else { return }
        pipe.ended = nil
        pipe.tcp.stateUpdateHandler = nil
        pipe.tcp.cancel()
        pipe.link.close()
    }

    /// The two ends of one connection. Every value begins with a counter: when one is missing, everything after it is worth nothing.
    private final class Pipe {
        let tcp: NWConnection
        let link: NearbyLink
        var ended: (() -> Void)?
        private var sent: UInt8 = 0
        private var expected: UInt8 = 0

        init(_ tcp: NWConnection, _ link: NearbyLink) { (self.tcp, self.link) = (tcp, link) }

        /// Takes as much from the engine as fits into a value, whenever the one before is gone.
        func start() {
            tcp.receive(minimumIncompleteLength: 1, maximumLength: max(1, link.capacity - 1)) { [weak self] data, _, isOver, error in
                guard let self, let data, !data.isEmpty, error == nil else {
                    self?.ended?()
                    return
                }
                let value = Data([self.sent]) + data
                self.sent &+= 1
                self.link.send(value) { [weak self] isThere in
                    guard let self else { return }
                    if isThere && !isOver { self.start() } else { self.ended?() }
                }
            }
        }

        func take(_ value: Data) -> Bool {
            guard value.count > 1, value.first == expected else { return false }
            expected &+= 1
            tcp.send(content: Data(value.dropFirst()), completion: .contentProcessed { [weak self] error in if error != nil { self?.ended?() } })
            return true
        }
    }
}
