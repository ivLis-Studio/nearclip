import AppKit
import ImageIO
import NearclipKit
import UniformTypeIdentifiers

/// What another Mac app gives to Nearclip without the clipboard: with the share extension, the Services menu or Shortcuts
/// (DESIGN.md §9.15).
enum SharedContent {
    /// With the HTML and RTF it comes with (PROTOCOL.md §12.5).
    case text(String, html: String? = nil, rtf: Data? = nil)
    /// In any format the system can read.
    case image(Data)
    case files([URL])

    /// Files first, then the text or the picture, whichever the other app put first. nil when there is nothing, or something that
    /// is never sent (PROTOCOL.md §8).
    @MainActor
    init?(_ pasteboard: NSPasteboard) {
        let types = pasteboard.types ?? []
        guard !types.contains(where: { PasteboardMonitor.skipTypes.contains($0.rawValue) }) else { return nil }
        if types.contains(.fileURL), let urls = pasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL], !urls.isEmpty {
            self = .files(urls)
            return
        }
        let imageFirst = types.first.map(PasteboardMonitor.imageTypes.contains) ?? false
        if !imageFirst, let text = pasteboard.string(forType: .string), !text.isEmpty {
            self = .text(text, html: pasteboard.string(forType: .html), rtf: pasteboard.data(forType: .rtf))
        } else if let image = PasteboardMonitor.imageTypes.first(where: types.contains).flatMap(pasteboard.data) {
            self = .image(image)
        } else {
            return nil
        }
    }

    /// The name of the app it comes from, which is the one in front (DESIGN.md §9.6). Never Nearclip or its extension.
    static var source: String? {
        let app = NSWorkspace.shared.frontmostApplication
        return app?.bundleURL?.path.hasPrefix(Bundle.main.bundlePath) == true ? nil : app?.localizedName
    }
}

/// Why something could not be sent, in words for the user.
struct ShareProblem: Error {
    let text: String
    static var failed: Self { .init(text: String(localized: "Couldn’t send the file. Check storage and whether the other device supports file transfers.")) }
    static var tooLarge: Self { .init(text: String(localized: "Too large to sync")) }
}

extension AppModel {
    /// Sends it without touching this Mac's clipboard: to all devices like a new copy, to single ones by hand. Returns what there is to
    /// say other than that it was sent, and throws a ShareProblem. `start` is when Nearclip was started, or syncing went on.
    @discardableResult
    func share(_ content: SharedContent, with devices: [String]? = nil, from app: String? = nil,
               since start: Date? = NSRunningApplication.current.launchDate) async throws(ShareProblem) -> String? {
        checkPause()
        // A copy only reaches the clipboards of devices that are connected, which takes a moment when this is what started Nearclip.
        while connectedCount == 0, !settings.paused, !otherMembers.isEmpty, let start, Date().timeIntervalSince(start) < 4 {
            try? await Task.sleep(for: .milliseconds(100))
        }
        guard !settings.paused else { throw ShareProblem(text: pausedText) }
        guard !otherMembers.isEmpty else { throw ShareProblem(text: String(localized: "No other devices yet")) }
        let app = settings.rememberApp ? app : nil, node = node
        var isNew = true
        switch content {
        case .text(let text, let html, let rtf):
            guard text.utf8.count <= ShareHandover.Request.maxText else { throw .tooLarge }
            if let devices {
                guard devices.filter({ !sendText(text, to: $0) }).isEmpty else { throw .failed }
            } else {
                isNew = keepingClipboard { localCopy(text: text, html: html, rtf: rtf, app: app) }
            }
        case .image(let data):
            guard let (image, mime, width, height) = await Task.detached(priority: .userInitiated, operation: { Self.picture(data) }).value else { throw .failed }
            if !settings.syncImages {
                // A picture that is sent anyway goes as a file.
                let targets = devices ?? otherMembers.filter { obstacle(for: $0, .files) == nil }.map(\.id)
                guard await queue([image], to: targets, { try node.queueFile($0, name: mime == "image/jpeg" ? "Nearclip.jpg" : "Nearclip.png", to: $1) }) else { throw .failed }
            } else if let devices {
                guard devices.filter({ !sendImage(image, mime: mime, width: width, height: height, to: $0) }).isEmpty else { throw .failed }
            } else {
                isNew = keepingClipboard { localCopy(image: image, mime: mime, width: width, height: height, announced: nil, app: app) }
            }
        case .files(let urls):
            if let devices {
                guard await queue(urls, to: devices, { try node.queueFile($0, to: $1) }) else { throw .failed }
            } else {
                try await offer(urls)
            }
        }
        guard isNew else { return String(localized: "Already on your devices") }
        return (devices ?? otherMembers.map(\.id)).contains(where: isOnline) ? nil : String(localized: "Saved — it syncs when your devices are nearby")
    }

    /// Why a device cannot get something like this; nil when it can. One that is away gets it later.
    func obstacle(for device: MemberRecord, _ kind: ShareHandover.Kind) -> String? {
        if repair[device.id] != nil { return String(localized: "Reconnect needed") }
        let policy = node.policy(for: device.id)
        if !policy.send || (kind == .image && !policy.images) { return String(localized: "Paused by this device’s sync settings") }
        let isOld = isOnline(device.id) && (kind == .files ? node.supportsFiles(device.id) == false : !node.supportsTargeting(device.id))
        return isOld ? String(localized: "Update Nearclip on the other device") : nil
    }

    /// One batch for the devices that are connected, like files copied in Finder (PROTOCOL.md §12.7), except that the user hears when
    /// it does not work.
    private func offer(_ files: [URL]) async throws(ShareProblem) {
        guard connectedCount > 0 else { throw ShareProblem(text: statusLine) }
        let node = node
        let isOffered: Result<Bool, ShareProblem> = await Task.detached(priority: .userInitiated) {
            let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-copied-" + UUID().uuidString, isDirectory: true)
            defer { try? FileManager.default.removeItem(at: scratch) }
            do {
                return .success(try !node.offerCopiedFiles(CopiedFiles.prepare(files, in: scratch)).ids.isEmpty)
            } catch is CopiedFiles.TooLarge {
                return .failure(.tooLarge)
            } catch CocoaError.fileReadTooLarge {
                return .failure(.tooLarge)
            } catch {
                return .failure(.failed)
            }
        }.value
        guard try isOffered.get() else {
            throw otherMembers.lazy.compactMap { self.obstacle(for: $0, .files) }.first.map { ShareProblem(text: $0) } ?? .failed
        }
        onActivity?()
    }

    /// Transfers to every device, all of them or none, because the user is going to try again.
    private func queue<T: Sendable>(_ things: [T], to devices: [String], _ stage: @escaping @Sendable (T, String) throws -> String) async -> Bool {
        let node = node
        return await Task.detached(priority: .userInitiated) {
            var queued: [String] = []
            do {
                for device in devices {
                    for thing in things { queued.append(try stage(thing, device)) }
                }
                return true
            } catch {
                queued.forEach(node.declineOrCancelFile)
                return false
            }
        }.value
    }

    /// As a clip carries it: PNG and JPEG stay as they are. A photo in a newer format becomes a JPEG, which is small and keeps its
    /// orientation, and everything else a PNG.
    nonisolated private static func picture(_ data: Data) -> (Data, mime: String, width: Int, height: Int)? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil), let type = CGImageSourceGetType(source).flatMap({ UTType($0 as String) }),
              let info = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = info[kCGImagePropertyPixelWidth] as? Int, let height = info[kCGImagePropertyPixelHeight] as? Int else { return nil }
        if type == .png { return (data, "image/png", width, height) }
        if type == .jpeg { return (data, "image/jpeg", width, height) }
        let isPhoto = [.heic, .heif].contains(type), out = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(out, (isPhoto ? UTType.jpeg : .png).identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImageFromSource(destination, source, 0, [kCGImageDestinationLossyCompressionQuality: 0.9] as CFDictionary)
        return CGImageDestinationFinalize(destination) ? (out as Data, isPhoto ? "image/jpeg" : "image/png", width, height) : nil
    }
}
