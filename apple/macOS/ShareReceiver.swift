import AppKit
import NearclipKit

/// Answers the share extension (DESIGN.md §9.15, ShareHandover): tells it the devices, and sends what the user picked there.
@MainActor
final class ShareReceiver {
    private static let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-share", isDirectory: true)

    private var model: AppModel?
    private var windows: WindowManager?
    /// Links that came before Nearclip was ready. One of them may be what started it.
    private var waiting: [ShareHandover.Link] = []
    private var used = Set<Data>()

    /// Nearclip was started for the extension, whose window is in front: none of its own gets in the way.
    var isAwaited: Bool { !waiting.isEmpty }

    func start(model: AppModel, windows: WindowManager) {
        self.model = model
        self.windows = windows
        // What an earlier run did not get to tidy up.
        try? FileManager.default.removeItem(at: Self.scratch)
        waiting.forEach(answer)
        waiting = []
    }

    /// Takes a link that belongs here; false for every other one. Any app and any web page can open such a link, so only the extension
    /// inside this very app gets an answer. Who sent the link is only known while the event that brought it is being handled.
    func take(_ url: URL) -> Bool {
        guard ShareHandover.Link.isMeant(by: url) else { return false }
        guard Self.isFromExtension(NSAppleEventManager.shared().currentAppleEvent) else { return true }
        if url == ShareHandover.addDevice { windows?.showAddDevice() }
        guard let link = ShareHandover.Link(url), used.insert(link.key).inserted else { return true }
        if model == nil { waiting.append(link) } else { answer(link) }
        return true
    }

    /// The system adds the process that sent an event. A sandboxed app may ask where the program of a process is, but not for its signature.
    private static func isFromExtension(_ event: NSAppleEventDescriptor?) -> Bool {
        guard let sender = event?.attributeDescriptor(forKeyword: AEKeyword(keySenderAuditTokenAttr))?.data, sender.count == MemoryLayout<audit_token_t>.size,
              let own = Bundle.main.builtInPlugInsURL?.appendingPathComponent("NearclipShare.appex/Contents/MacOS/NearclipShare") else { return false }
        var token = sender.withUnsafeBytes { $0.loadUnaligned(as: audit_token_t.self) }
        var path = [CChar](repeating: 0, count: 4 * Int(MAXPATHLEN))
        guard proc_pidpath_audittoken(&token, &path, UInt32(path.count)) > 0 else { return false }
        // The same file, however the two paths are written.
        var a = stat(), b = stat()
        return stat(path, &a) == 0 && stat(own.path, &b) == 0 && a.st_dev == b.st_dev && a.st_ino == b.st_ino
    }

    private func answer(_ link: ShareHandover.Link) {
        guard let model else { return }
        let app = SharedContent.source
        Task {
            guard let (channel, kind) = try? await ShareHandover.answer(link) else { return }
            defer { channel.close() }
            try? await Session(model: model, channel: channel, kind: kind, app: app).run()
        }
    }

    /// One window of the extension, until it is closed.
    @MainActor
    private final class Session {
        private let model: AppModel
        private let channel: ShareHandover.Channel
        private let kind: ShareHandover.Kind
        private let app: String?
        private var shown: ShareHandover.State?
        private var showing: Task<Void, Never>?
        private var start = NSRunningApplication.current.launchDate

        init(model: AppModel, channel: ShareHandover.Channel, kind: ShareHandover.Kind, app: String?) {
            self.model = model
            self.channel = channel
            self.kind = kind
            self.app = app
        }

        func run() async throws {
            model.checkPause()
            observeChanges { [weak self] in self?.show() }
            while true {
                switch try await channel.message() {
                case .resume:
                    start = Date()
                    model.setPaused(false)
                case .send(let request):
                    guard request.isValid, let answer = try await send(request) else { return }
                    try await channel.send(answer)
                default:
                    return
                }
            }
        }

        /// The devices as they are now, connected ones first, and whether syncing is paused.
        private func show() {
            let devices = model.otherMembers.sorted { (model.isOnline($0.id) ? 0 : 1, $0.addedAt) < (model.isOnline($1.id) ? 0 : 1, $1.addedAt) }.map { device in
                let obstacle = model.obstacle(for: device, kind)
                return ShareHandover.Device(id: device.id, name: model.deviceName(device.id), symbol: DeviceStyle.symbol(platform: device.platform, model: device.model),
                                            status: obstacle ?? model.connectionText(device.id), isOnline: model.isOnline(device.id), isAble: obstacle == nil)
            }
            let state = ShareHandover.State(paused: model.settings.paused ? model.pausedText : nil, devices: devices)
            guard state != shown else { return }
            shown = state
            showing = Task { [showing, channel] in
                await showing?.value
                try? await channel.send(.state(state))
            }
        }

        /// Takes what follows a request and sends it. nil when the request asks for something the window did not offer.
        private func send(_ request: ShareHandover.Request) async throws -> ShareHandover.Message? {
            let able = model.otherMembers.filter { model.obstacle(for: $0, kind) == nil }.map(\.id)
            guard request.devices.map(Set(model.otherMembers.map(\.id)).isSuperset) ?? true else { return nil }
            let folder = ShareReceiver.scratch.appendingPathComponent(UUID().uuidString, isDirectory: true)
            defer { try? FileManager.default.removeItem(at: folder) }
            guard let content = try await ShareReceiver.receive(request.parts, from: channel, into: folder) else { return .failed(ShareProblem.failed.text) }
            // Files go to every device the user sees there, not only to the ones that are connected.
            var devices = request.devices
            if case .files = content { devices = devices ?? able }
            do {
                return .sent(try await model.share(content, with: devices, from: app, since: start))
            } catch {
                return .failed(error.text)
            }
        }
    }

    /// Files are written into a folder of their own each, so that all of them keep their names. nil when that does not work.
    nonisolated private static func receive(_ parts: [ShareHandover.Request.Part], from channel: ShareHandover.Channel, into folder: URL) async throws -> SharedContent? {
        var data: [ShareHandover.Request.Part.Content: Data] = [:], files: [URL] = [], isWhole = true
        for (number, part) in parts.enumerated() {
            guard part.content == .file else {
                var bytes = Data()
                try await channel.receive(part.size) { bytes.append($0) }
                data[part.content] = bytes
                continue
            }
            let place = folder.appendingPathComponent(String(number), isDirectory: true).appendingPathComponent(part.name ?? "")
            try? FileManager.default.createDirectory(at: place.deletingLastPathComponent(), withIntermediateDirectories: true)
            FileManager.default.createFile(atPath: place.path, contents: nil, attributes: [.posixPermissions: 0o600])
            var file = try? FileHandle(forWritingTo: place)
            try await channel.receive(part.size) { piece in
                do {
                    try file?.write(contentsOf: piece)
                } catch {
                    // The disk is full. The rest still comes, because the extension listens for the answer when it has sent everything.
                    file = nil
                    try? FileManager.default.removeItem(at: folder)
                }
            }
            isWhole = isWhole && file != nil
            files.append(place)
        }
        guard isWhole else { return nil }
        if let image = data[.image] { return .image(image) }
        guard let text = data[.text] else { return .files(files) }
        return String(data: text, encoding: .utf8).map { .text($0, html: data[.html].flatMap { String(data: $0, encoding: .utf8) }, rtf: data[.rtf]) }
    }
}
