import AppKit
import Observation

/// What happens behind the window of the share extension: it reads what is shared, asks Nearclip for the devices, and hands over what
/// the user sends (DESIGN.md §9.15).
@MainActor
@Observable
final class Sharing {
    enum Step: Equatable {
        /// Reading what is shared, and waiting for Nearclip, which may have to start.
        case preparing
        /// It cannot be sent at all, and why.
        case unsupported(String)
        case unreachable
        case choosing
        /// How much of it Nearclip has, when it takes long enough to be worth a bar.
        case sending(Double?)
        /// With what the window says about it before it goes.
        case sent(String)
    }

    private(set) var step = Step.preparing
    /// What is shared, for the eyes.
    private(set) var preview: SharedItem.Preview?
    private(set) var state: ShareHandover.State?
    /// Why the last attempt did not work.
    private(set) var problem: String?
    /// The devices the user picked; nil: all of them.
    private(set) var picked: Set<String>?

    var ending: String? { if case .sent(let text) = step { text } else { nil } }

    /// The window can go. True when something was sent.
    @ObservationIgnored var onClose: (Bool) -> Void = { _ in }
    @ObservationIgnored private var item: SharedItem?
    @ObservationIgnored private var channel: ShareHandover.Channel?
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-share-" + UUID().uuidString, isDirectory: true)

    var devices: [ShareHandover.Device] { state?.devices ?? [] }
    var canSend: Bool {
        guard step == .choosing, let state, state.paused == nil else { return false }
        return picked.map { !$0.isEmpty } ?? devices.contains(where: \.isAble)
    }

    func start(_ items: [NSExtensionItem]) {
        task = Task {
            let item = await SharedItem.load(items, scratch: scratch)
            self.item = item
            preview = await item?.preview()
            if let obstacle = Self.obstacle(item) { step = .unsupported(obstacle) } else { await connect() }
        }
    }

    private static func obstacle(_ item: SharedItem?) -> String? {
        switch item {
        case nil: return String(localized: "This item is not supported")
        case .text(let text, _, _)? where text.utf8.count > ShareHandover.Request.maxText: return String(localized: "Too large to sync")
        case .files(let files)? where files.count > ShareHandover.Request.maxFiles: return String(localized: "Too large to sync")
        default: return nil
        }
    }

    /// Meets Nearclip and listens to it for as long as the window is open, because the devices can change.
    private func connect() async {
        guard let item else { return }
        step = .preparing
        if let (channel, state) = try? await ShareHandover.offer(item.kind, open: { Self.open($0.url, failed: $1) }) {
            self.channel = channel
            show(state)
            step = .choosing
            while let message = try? await channel.message() {
                switch message {
                case .state(let state):
                    show(state)
                case .failed(let why):
                    problem = why
                    step = .choosing
                case .sent(let note):
                    step = .sent(note ?? String(localized: "Sent"))
                    try? await Task.sleep(for: .seconds(note == nil ? 1.1 : 2.5))
                    return close(sent: true)
                default:
                    break
                }
            }
        }
        // It did not start, or it was quit.
        if !Task.isCancelled { step = .unreachable }
    }

    private func show(_ state: ShareHandover.State) {
        self.state = state
        picked?.formIntersection(state.devices.filter(\.isAble).map(\.id))
    }

    /// Opens a link with the app this extension is a part of. In the background nothing of it is seen.
    nonisolated private static func open(_ link: URL, inFront: Bool = false, failed: @escaping @Sendable () -> Void = {}) {
        let app = Bundle.main.bundleURL.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = inFront
        configuration.addsToRecentItems = false
        NSWorkspace.shared.open([link], withApplicationAt: app, configuration: configuration) { _, error in
            if error != nil { failed() }
        }
    }

    // MARK: What the user does

    func tryAgain() { task = Task { await connect() } }
    func resume() { Task { [channel] in try? await channel?.send(.resume) } }
    func addDevice() { Self.open(ShareHandover.addDevice, inFront: true) }

    /// Either all of them, or the ones that are picked.
    func pickAll(_ on: Bool) { picked = on ? nil : [] }

    func pick(_ device: ShareHandover.Device, _ on: Bool) {
        guard device.isAble else { return }
        var devices = picked ?? []
        if on { devices.insert(device.id) } else { devices.remove(device.id) }
        picked = devices
    }

    func send() {
        guard canSend, let item, let channel else { return }
        problem = nil
        step = .sending(nil)
        let devices = picked.map(Array.init), scratch = scratch
        let failed = String(localized: "Couldn’t send the file. Check storage and whether the other device supports file transfers.")
        Task {
            guard let sources = await Task.detached(operation: { try? item.sources(scratch: scratch) }).value else {
                problem = failed
                step = .choosing
                return
            }
            do {
                try await Self.hand(over: sources, to: devices, channel) { if case .sending = self.step { self.step = .sending($0) } }
                // The answer comes to connect() like every other message.
            } catch is CocoaError {
                // A file went away while it was read. Nearclip has only a part of it, so the two start over.
                task?.cancel()
                channel.close()
                problem = failed
                tryAgain()
            } catch {
                channel.close()
            }
        }
    }

    /// `progress` hears of every percent of something large, and nil when Nearclip has all of it.
    nonisolated private static func hand(over sources: [SharedItem.Source], to devices: [String]?, _ channel: ShareHandover.Channel,
                                         progress: @escaping @MainActor (Double?) -> Void) async throws {
        try await channel.send(.send(.init(devices: devices, parts: sources.map(\.part))))
        let total = sources.reduce(0) { $0 + $1.part.size }
        var done: Int64 = 0, shown: Int64 = 0
        for source in sources {
            try await channel.send(source.part.size) { count in
                guard let piece = try? source.read(count), !piece.isEmpty else { throw CocoaError(.fileReadUnknown) }
                done += Int64(piece.count)
                if total > 20_000_000, (done - shown) * 100 >= total {
                    shown = done
                    let part = Double(done) / Double(total)
                    Task { await progress(part) }
                }
                return piece
            }
        }
        await progress(nil)
    }

    func cancel() { close(sent: false) }

    private func close(sent: Bool) {
        task?.cancel()
        channel?.close()
        try? FileManager.default.removeItem(at: scratch)
        onClose(sent)
    }
}
