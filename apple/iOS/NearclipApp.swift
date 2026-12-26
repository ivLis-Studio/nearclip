import NearclipKit
import SwiftUI
import UIKit
import UniformTypeIdentifiers

@main
struct NearclipApp: App {
    /// Shared with "Send Verification Code" (SendCodeIntent), which can run while Nearclip is in the background.
    @State private var env = AppEnvironment.shared
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            RootView(env: env)
                .onOpenURL { env.open($0) }
                .tint(Brand.iris)
        }
        .onChange(of: phase) { _, p in env.phaseChanged(p) }
    }
}

enum IOSSystem {
    static var appVersion: String { Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0" }

    static var machine: String {
        if let sim = ProcessInfo.processInfo.environment["SIMULATOR_MODEL_IDENTIFIER"] { return sim }
        var u = utsname()
        uname(&u)
        return withUnsafeBytes(of: &u.machine) { raw in
            String(decoding: raw.prefix { $0 != 0 }, as: UTF8.self)
        }
    }

    static var isPad: Bool { UIDevice.current.userInterfaceIdiom == .pad }
    static var model: String { (isPad ? "iPad" : "iPhone") + " (" + machine + ")" }
    static var defaultName: String { UIDevice.current.name }
}

enum ClipboardKind { case text, link, image }

enum AppRoute: Hashable { case devices }

struct Toast: Identifiable, Equatable {
    enum Action: Equatable {
        /// Puts back what the arriving clip replaced (DESIGN.md §8.3).
        case undo
        /// Takes back what was just sent (DESIGN.md §11.11).
        case takeBack(String)
    }

    let id = UUID()
    var text: String
    var symbol: String
    var tint: Color = Brand.iris
    var action: Action?
}

/// App-wide state that is specific to iOS (sheets, lifecycle, clipboard detection).
@MainActor
@Observable
final class AppEnvironment {
    static let shared = AppEnvironment()

    let settings = AppSettings()
    let model: AppModel
    let clipboard: IOSClipboard
    private(set) var started = false
    var showAddDevice = false
    var path: [AppRoute] = []
    var showSettings = false
    var showOnboarding: Bool
    /// The system clipboard has something new that was not sent yet.
    var pendingClipboard: ClipboardKind?
    var toast: Toast?
    /// A verification code from another device, offered with "Copy it?" (PROTOCOL.md §6.7).
    private(set) var codeOffer: StoredClip?
    @ObservationIgnored private var toastTask: Task<Void, Never>?
    @ObservationIgnored private var sentTask: Task<Void, Never>?
    @ObservationIgnored private var codeOfferTask: Task<Void, Never>?
    @ObservationIgnored private var lastForwarded: (code: String, at: Date)?
    @ObservationIgnored private var pauseTask: Task<Void, Never>?
    @ObservationIgnored private var leftAt: Date?
    @ObservationIgnored private var bgTask: UIBackgroundTaskIdentifier = .invalid
    @ObservationIgnored private var clipboardLoads = 0
    @ObservationIgnored private var activeCodeSends = 0
    @ObservationIgnored private let prompts = PromptPresenter()
    /// Whether the app counts as shown for App lock (DESIGN.md §7.3).
    @ObservationIgnored private var lockVisible = false
    @ObservationIgnored private let lockCover = LockCover()
    @ObservationIgnored private let captureCover = CaptureCover()

    init() {
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Nearclip", isDirectory: true)
        // Remote connection: embedded Tailscale node. NC_TAILNET_CONTROL points it at a test control server.
        let env = ProcessInfo.processInfo.environment
        let tailnet = TailnetOptions(directory: dir.appendingPathComponent("tailnet", isDirectory: true),
                                     controlURL: env["NC_TAILNET_CONTROL"], testMode: env["NC_TAILNET_CONTROL"] != nil)
        let retention = (settings.retentionText, settings.retentionImages)
        func makeNode(_ store: SecretStore) throws -> NearclipNode {
            try NearclipNode(config: .init(stateDirectory: dir, deviceName: IOSSystem.defaultName, platform: "ios",
                                           model: IOSSystem.model, appVersion: IOSSystem.appVersion, port: 45821,
                                           bonjour: true, secretStore: store, tailnet: tailnet, liveRetry: 60_000,
                                           retention: retention))
        }
        let node: NearclipNode
        if let n = try? makeNode(KeychainSecretStore()) {
            node = n
        } else {
            node = try! makeNode(FileSecretStore(directory: dir.appendingPathComponent("secrets")))
        }
        model = AppModel(node: node, settings: settings)
        showOnboarding = !settings.onboardingDone
        clipboard = IOSClipboard(settings: settings)
        model.clipboard = clipboard
        // Nothing is left to send once Nearclip has changed the clipboard itself.
        clipboard.onChange = { [weak self] in self?.pendingClipboard = nil }
        model.onReceive = { [weak self] sc in
            guard let self else { return }
            self.show(Toast(text: String(localized: "Copied from \(self.model.sourceName(sc))"), symbol: "arrow.down.doc.fill",
                            action: self.model.replaced?.by == sc.id ? .undo : nil))
        }
        model.onNotice = { [weak self] notice in
            let tint = notice.tone == .warning ? Brand.warning : (notice.tone == .success ? Brand.online : Brand.iris)
            self?.show(Toast(text: notice.text, symbol: notice.symbol, tint: tint))
        }
        // Links other devices send (PROTOCOL.md §13.2). iOS asks by itself before it dials a number.
        model.openLink = { url in
            guard ["http", "https", "tel"].contains(url.scheme?.lowercased()) else { return false }
            return await UIApplication.shared.open(url)
        }
        model.onReceivedQuietly = { [weak self] sc in
            guard let self else { return }
            let text = String(localized: "Image from \(self.model.sourceName(sc))") + " · " + String(localized: "Saved to history")
            self.show(Toast(text: text, symbol: "photo.fill"))
        }
        model.onTransferFailed = { [weak self] t in
            guard let self else { return }
            let text = String(localized: "Couldn't receive the image") + " · "
                + String(localized: "Copy it again on \(self.model.deviceName(t.from)).")
            self.show(Toast(text: text, symbol: "exclamationmark.triangle.fill", tint: Brand.warning))
        }
        model.onPairPrompt = { [weak self] prompt in
            guard let self else { return }
            self.prompts.present(model: self.model, prompt: prompt)
        }
        model.onCode = { [weak self] sc in self?.offerCode(sc) }
        model.onPolicyChanged = { [weak self] in self?.exportShareContext() }
        observeLock()
        // Widget feed and "send the clipboard" requests (DESIGN.md §7.4). The widget never shows codes, sensitive or
        // expired clips, and shows nothing while App lock is on.
        QuickAccessApp.start(self, locked: { [settings] in settings.appLock },
                             hide: { $0.clip.isSensitive || $0.isExpired(at: nowMs()) })
        watchBattery()
        captureCover.start(settings)
        if settings.onboardingDone { startEngine() }
    }

    /// This device's battery level for the device lists of the others (PROTOCOL.md §13.3).
    private func watchBattery() {
        let device = UIDevice.current, node = model.node
        device.isBatteryMonitoringEnabled = true
        let report = {
            let level = Int((device.batteryLevel * 100).rounded())
            node.setBattery(level < 0 ? nil : BatteryStatus(level: min(100, level), charging: [.charging, .full].contains(device.batteryState)))
        }
        for name in [UIDevice.batteryLevelDidChangeNotification, UIDevice.batteryStateDidChangeNotification] {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { _ in MainActor.assumeIsolated(report) }
        }
        report()
    }

    func exportShareContext() {
        guard let seed = try? model.node.shareSeed(paused: settings.paused, pausedUntil: model.pauseEnd.map { Int64($0.timeIntervalSince1970 * 1000) },
                                                   images: settings.syncImages),
              let data = try? JSONEncoder().encode(seed) else { return }
        try? KeychainSecretStore(service: "studio.ivlis.nearclip.share").save(data, account: "context")
    }

    func startEngine() {
        guard !started else { return }
        started = true
        // What an earlier run did not get to tidy up.
        for name in ["nearclip-export", "nearclip-backup"] {
            try? FileManager.default.removeItem(at: FileManager.default.temporaryDirectory.appendingPathComponent(name, isDirectory: true))
        }
        let inBackground = UIApplication.shared.applicationState == .background
        model.start(pausedForBackground: inBackground)
        exportShareContext()
        // Launched in the background for a Shortcuts automation: the clipboard is left alone until Nearclip is opened.
        guard !inBackground else { return }
        model.armCopyNewest()
        checkClipboard()
        model.imageReader.active = true
    }

    func phaseChanged(_ phase: ScenePhase) {
        switch phase {
        case .active:
            setLockVisible(true)
            pauseTask?.cancel()
            endBackgroundTask()
            clipboard.clearSensitive()
            // Filters are for what the user is looking for now (DESIGN.md §9.4).
            if let leftAt, Date().timeIntervalSince(leftAt) >= 600 { model.scope = HistoryScope() }
            leftAt = nil
            guard started else { return }
            model.checkPause()
            model.node.setPaused(settings.paused)
            model.node.nudge()
            model.nearbyDevices.run(settings.nearby)
            model.refresh()
            model.armCopyNewest()
            checkClipboard()
            model.imageReader.active = true
        case .background:
            setLockVisible(false)
            leftAt = Date()
            guard started else { return }
            model.commitDeletion()
            model.imageReader.active = false
            model.nearbyDevices.run(false)
            exportShareContext()
            // The share extension can borrow the remote route. Keep it briefly when leaving the UI.
            let needsRemoteGrace = settings.remoteEnabled && (model.tailnet.isRunning || model.tailnetSigningIn)
            scheduleBackgroundPause(keepRemoteRoute: needsRemoteGrace)
        default:
            break
        }
    }

    /// App lock covers the app; "Lock after" counts from the moment it went to the background.
    func setLockVisible(_ visible: Bool) {
        guard visible != lockVisible else { return }
        lockVisible = visible
        if visible { model.noteShown() } else { model.noteHidden() }
        lockCover.update(model)
    }

    private func observeLock() {
        withObservationTracking {
            _ = model.locked
        } onChange: { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                self.lockCover.update(self.model)
                self.observeLock()
            }
        }
    }

    private func scheduleBackgroundPause(keepRemoteRoute: Bool = false) {
        pauseTask?.cancel()
        if bgTask == .invalid {
            bgTask = UIApplication.shared.beginBackgroundTask(withName: "nearclip-finish") { [weak self] in
                MainActor.assumeIsolated {
                    guard let self else { return }
                    self.pauseTask?.cancel()
                    self.model.node.setPaused(true)
                    self.endBackgroundTask()
                }
            }
        }
        // An App Intent manages its own short connection window and schedules teardown when it finishes.
        guard activeCodeSends == 0 else { return }
        pauseTask = Task { [weak self] in
            guard let self else { return }
            let deadline = ContinuousClock.now + .seconds(8)
            while ContinuousClock.now < deadline &&
                (keepRemoteRoute || self.clipboardLoads > 0 || self.model.node.hasPendingTransferWork) {
                do {
                    if keepRemoteRoute { try await Task.sleep(until: deadline, clock: .continuous) }
                    else { try await Task.sleep(for: .milliseconds(250)) }
                } catch { return }
            }
            guard !Task.isCancelled else { return }
            await self.model.node.pauseForBackground()
            if !Task.isCancelled { self.endBackgroundTask() }
        }
    }

    private func endBackgroundTask() {
        if bgTask != .invalid { UIApplication.shared.endBackgroundTask(bgTask) }
        bgTask = .invalid
    }

    func open(_ url: URL) {
        if url.isFileURL {
            openBackup(url)
            return
        }
        guard url.scheme?.lowercased() == "nearclip" else { return }
        #if DEBUG
        func value(_ name: String) -> String? { URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == name }?.value }
        // Test hook (apple/tools/ios_code.py): runs "Send Verification Code" on a message, as a Shortcuts automation does.
        if url.host == "debug-send-code", let message = value("message") {
            Task {
                var intent = SendCodeIntent()
                intent.message = message
                _ = try? await intent.perform()
            }
            return
        }
        // Test hook (iOSUITests): a backup, as Files opens it.
        if url.host == "debug-open-backup", let path = value("path") {
            openBackup(URL(fileURLWithPath: path))
            return
        }
        #endif
        if let link = QuickLinks.parse(url) {
            handleQuickLink(link)
            return
        }
        if !started {
            settings.onboardingDone = true
            showOnboarding = false
            startEngine()
        }
        showAddDevice = true
        model.reviewPairingLink(url.absoluteString)
    }

    /// A .nearclip file from Files or another app (DESIGN.md §9.11).
    private func openBackup(_ url: URL) {
        Task {
            // The file arrives before Nearclip is in front. App lock then asks by itself when it is due, and once is enough.
            var asked = false
            while UIApplication.shared.applicationState != .active || model.isLockedNow {
                asked = asked || model.isLockedNow
                try? await Task.sleep(for: .milliseconds(100))
            }
            if !asked { guard await model.confirmOwner() else { return } }
            prompts.restore(model: model, from: url)
        }
    }

    // MARK: Clipboard

    /// Notices new clipboard content without reading it (no system prompt).
    func checkClipboard() {
        let pb = UIPasteboard.general
        guard clipboard.isNew else { pendingClipboard = nil; return }
        let kind: ClipboardKind?
        if pb.hasImages { kind = .image } else if pb.hasURLs { kind = .link } else if pb.hasStrings { kind = .text } else { kind = nil }
        guard let kind else { pendingClipboard = nil; return }
        if settings.sendOnOpen && !settings.paused {
            sendFromPasteboard()
        } else {
            pendingClipboard = kind
        }
    }

    /// Reads the clipboard directly (iOS may ask for permission unless allowed in Settings).
    func sendFromPasteboard() {
        let pb = UIPasteboard.general
        if pb.hasImages, let img = pb.image {
            // The picture Nearclip put there itself, brought back by Universal Clipboard, is not a new copy; it is not
            // even announced. A new one is: the other devices show "Receiving…" while it is encoded (PROTOCOL.md §6.6).
            let cg = img.cgImage
            let png = pb.data(forPasteboardType: UTType.png.identifier)
            let jpeg = png == nil ? pb.data(forPasteboardType: UTType.jpeg.identifier) : nil
            clipboardLoads += 1
            Task.detached(priority: .userInitiated) {
                defer { Task { @MainActor in self.clipboardLoads -= 1 } }
                let key = cg.flatMap { ContentKey.pixels(of: $0) }
                let start: (go: Bool, announced: String?) = await MainActor.run {
                    if let key, key == self.clipboard.lastKey { return (false, nil) }
                    self.clipboard.remember(key)
                    return (true, self.model.announceImage())
                }
                guard start.go else { return }
                let bytes = png ?? jpeg ?? img.pngData()
                await MainActor.run {
                    if let bytes {
                        self.sendImage(bytes, size: img.size, announced: start.announced, explicit: false,
                                       mime: jpeg == nil ? "image/png" : "image/jpeg")
                    } else {
                        self.model.cancelImage(start.announced)
                    }
                }
            }
        } else if let s = pb.string, !s.isEmpty {
            // The formats it was copied with travel along (PROTOCOL.md §12.5).
            let html = pb.data(forPasteboardType: UTType.html.identifier).flatMap { String(data: $0, encoding: .utf8) }
            sendText(s, html: html, rtf: pb.data(forPasteboardType: UTType.rtf.identifier), explicit: false)
        }
        clipboard.markSeen()
        pendingClipboard = nil
    }

    /// Handles content from the system Paste button.
    func sendPasted(_ providers: [NSItemProvider], recipient: String? = nil) {
        clipboard.markSeen()
        pendingClipboard = nil
        guard let p = providers.first else { return }
        clipboardLoads += 1
        if p.hasItemConformingToTypeIdentifier(UTType.image.identifier) {
            let announced = recipient == nil ? model.announceImage() : nil
            let preferred = [UTType.png, .jpeg].first { p.registeredTypeIdentifiers.contains($0.identifier) }
            p.loadDataRepresentation(forTypeIdentifier: preferred?.identifier ?? UTType.image.identifier) { data, _ in
                guard let data, let img = UIImage(data: data) else {
                    Task { @MainActor in
                        self.clipboardLoads -= 1
                        self.model.cancelImage(announced)
                    }
                    return
                }
                let key = img.cgImage.flatMap { ContentKey.pixels(of: $0) }
                let bytes = preferred != nil ? data : (img.pngData() ?? data)
                let mime = preferred == .jpeg ? "image/jpeg" : "image/png"
                Task { @MainActor in
                    defer { self.clipboardLoads -= 1 }
                    if let recipient {
                        self.model.sendImage(bytes, mime: mime, width: Int(img.size.width), height: Int(img.size.height), to: recipient)
                        return
                    }
                    if let key, key == self.clipboard.lastKey {
                        self.model.cancelImage(announced)
                        self.showAlreadySynced()
                        return
                    }
                    self.clipboard.remember(key)
                    self.sendImage(bytes, size: img.size, announced: announced, explicit: true, mime: mime)
                }
            }
        } else if p.canLoadObject(ofClass: URL.self) && !p.hasItemConformingToTypeIdentifier(UTType.plainText.identifier) {
            _ = p.loadObject(ofClass: URL.self) { url, _ in
                Task { @MainActor in
                    defer { self.clipboardLoads -= 1 }
                    if let url {
                        if let recipient { self.model.sendText(url.absoluteString, to: recipient) }
                        else { self.sendText(url.absoluteString, explicit: true) }
                    }
                }
            }
        } else {
            // Read once more for its formats after the text (the provider stays with this paste only).
            nonisolated(unsafe) let provider = p
            _ = p.loadObject(ofClass: String.self) { s, _ in
                Task { @MainActor in
                    defer { self.clipboardLoads -= 1 }
                    guard let s, !s.isEmpty else { return }
                    if let recipient {
                        self.model.sendText(s, to: recipient)
                        self.clearLaterIfSensitive(s)
                        return
                    }
                    let (html, rtf) = await Self.formats(provider)
                    self.sendText(s, html: html, rtf: rtf, explicit: true)
                }
            }
        }
    }

    /// HTML and RTF the pasted text came with, when the system offers them.
    private static func formats(_ p: NSItemProvider) async -> (String?, Data?) {
        func load(_ type: UTType) async -> Data? {
            guard p.hasItemConformingToTypeIdentifier(type.identifier) else { return nil }
            return await withCheckedContinuation { c in
                _ = p.loadDataRepresentation(forTypeIdentifier: type.identifier) { data, _ in c.resume(returning: data) }
            }
        }
        let html = await load(.html).flatMap { String(data: $0, encoding: .utf8) }
        return (html, await load(.rtf))
    }

    /// `explicit`: the user pressed Paste, so a clip that is already everywhere says so; sending on open stays quiet.
    private func sendText(_ text: String, html: String? = nil, rtf: Data? = nil, explicit: Bool) {
        guard !settings.paused else {
            show(Toast(text: String(localized: "Syncing paused"), symbol: "pause.circle.fill", tint: Brand.warning))
            return
        }
        // The text Nearclip put on the clipboard itself (brought back by Universal Clipboard), or the newest clip: it is
        // on the other devices already.
        let key = ContentKey.text(text)
        let again = key == clipboard.lastKey
        clipboard.remember(key)
        clearLaterIfSensitive(text)
        guard !again, model.localCopy(text: text, html: html, rtf: rtf, requestReceipt: explicit) else {
            if explicit { showAlreadySynced() }
            return
        }
        confirmSent()
    }

    /// Sensitive text that was copied here leaves the clipboard too, like the one from other devices (PROTOCOL.md §14.8).
    private func clearLaterIfSensitive(_ text: String) {
        if settings.detectSensitive, SensitiveText.detect(text) != nil { clipboard.clearLater() }
    }

    private func sendImage(_ data: Data, size: CGSize, announced: String?, explicit: Bool, mime: String) {
        guard !settings.paused else {
            model.cancelImage(announced)
            return
        }
        guard settings.syncImages else {
            model.cancelImage(announced)
            show(Toast(text: String(localized: "Image syncing is off"), symbol: "photo", tint: Brand.warning))
            return
        }
        guard model.localCopy(image: data, mime: mime, width: Int(size.width), height: Int(size.height), announced: announced, requestReceipt: explicit) else {
            if explicit { showAlreadySynced() }
            return
        }
        if data.count <= NearclipNode.automaticTransferLimit { confirmSent() }
    }

    private func showAlreadySynced() {
        show(Toast(text: String(localized: "Already on your devices"), symbol: "checkmark.circle.fill", tint: Brand.online))
    }

    private func confirmSent() {
        sentTask?.cancel()
        let action = model.lastSent.map(Toast.Action.takeBack)
        sentTask = Task { [weak self] in
            // When Nearclip has just opened, the other devices are only about to connect.
            for _ in 0..<12 where self?.model.connectedCount == 0 { try? await Task.sleep(for: .milliseconds(250)) }
            guard !Task.isCancelled, let self else { return }
            let n = self.model.connectedCount
            if n == 0 {
                self.show(Toast(text: String(localized: "Saved — it syncs when your devices are nearby"), symbol: "clock.arrow.circlepath", tint: .secondary, action: action))
            } else {
                self.show(Toast(text: n == 1 ? String(localized: "Sent to 1 device") : String(localized: "Sent to \(String(n)) devices"), symbol: "paperplane.fill", action: action))
            }
        }
    }

    func copy(_ item: ClipItem) {
        copy { [model] in model.copy(item) }
    }

    /// Runs one of the ways to copy to this clipboard and confirms it.
    func copy(_ run: () -> Void) {
        run()
        show(Toast(text: String(localized: "Copied"), symbol: "checkmark.circle.fill", tint: Brand.online))
    }

    /// A part of a text, marked in the large view: a new copy like any other (DESIGN.md §9.3).
    func copyPart(_ text: String) {
        copy { [model] in
            model.copyHere(text)
            model.localCopy(text: text)
        }
    }

    /// Copies several texts together; the model says how many (DESIGN.md §8.2).
    func copyTogether(_ items: [ClipItem]) { model.copyTogether(items) }

    /// The button of a notice.
    func act(on action: Toast.Action) {
        switch action {
        case .undo: undoReplaced()
        case .takeBack(let id): model.takeBack(ids: [id])
        }
    }

    /// Undo after "Copied from …" (DESIGN.md §8.3).
    func undoReplaced() {
        guard model.undoReplaced() else { return }
        show(Toast(text: String(localized: "Your earlier copy is back"), symbol: "checkmark.circle.fill", tint: Brand.online))
    }

    // MARK: Verification codes (PROTOCOL.md §6.7)

    private func offerCode(_ sc: StoredClip) {
        guard !sc.clip.isExpired() else { return }
        withAnimation(.spring(duration: 0.4)) { codeOffer = sc }
        codeOfferTask?.cancel()
        // Codes expire within minutes; so does the offer.
        codeOfferTask = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(min(90_000, max(0, sc.clip.ts + Clip.codeLifetime - nowMs()))))
            guard !Task.isCancelled else { return }
            self?.dismissCodeOffer()
        }
    }

    func copyOfferedCode() {
        guard let sc = codeOffer else { return }
        guard !sc.clip.isExpired() else { dismissCodeOffer(); return }
        model.copyCode(sc)
        dismissCodeOffer()
        show(Toast(text: String(localized: "Copied"), symbol: "checkmark.circle.fill", tint: Brand.online))
    }

    func dismissCodeOffer() {
        codeOfferTask?.cancel()
        withAnimation(.easeOut(duration: 0.25)) { codeOffer = nil }
    }

    /// "Send Verification Code" from a Shortcuts automation: sends a code found in a message to the other devices. It
    /// may run while Nearclip is in the background with syncing asleep: the connection wakes for it, waits up to 6 s for
    /// a device, sends, and goes back to sleep.
    func forwardCode(_ code: String) async {
        model.checkPause()
        guard settings.onboardingDone, !settings.paused, !model.otherMembers.isEmpty else { return }
        if let last = lastForwarded, last.code == code, Date().timeIntervalSince(last.at) < 300 { return }
        lastForwarded = (code, Date())
        await forward { self.model.node.sendText(code, otp: true) != nil }
    }

    /// "Send Text to My Devices" (DESIGN.md §7.4): the text goes out as a new copy from this device, the same way.
    func forwardText(_ text: String) async {
        model.checkPause()
        guard settings.onboardingDone, !settings.paused, !model.otherMembers.isEmpty else { return }
        await forward { self.model.keepingClipboard { self.model.localCopy(text: text) } }
    }

    private func forward(_ send: () -> Bool) async {
        activeCodeSends += 1
        defer {
            activeCodeSends -= 1
            if activeCodeSends == 0 && UIApplication.shared.applicationState == .background {
                scheduleBackgroundPause()
            }
        }
        startEngine()
        pauseTask?.cancel()
        model.node.setPaused(false)
        model.node.nudge()
        for _ in 0..<30 where model.connectedCount == 0 {
            try? await Task.sleep(for: .milliseconds(200))
        }
        let sent = send()
        // A moment for the connections to deliver it before iOS suspends Nearclip again.
        if sent, model.connectedCount > 0 { try? await Task.sleep(for: .seconds(1.5)) }
    }

    func show(_ t: Toast) {
        withAnimation(.spring(duration: 0.35)) { toast = t }
        toastTask?.cancel()
        toastTask = Task { [weak self] in
            // A warning has more to read.
            let seconds = switch t.action { case .undo: 5.0; case .takeBack: 10.0; case nil: t.tint == Brand.warning ? 4 : 2.2 }
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            withAnimation(.easeOut(duration: 0.25)) { self?.toast = nil }
        }
    }
}

@MainActor
final class IOSClipboard: ClipboardWriter {
    private let defaults = UserDefaults.standard
    private let settings: AppSettings
    /// Nearclip has put something on the pasteboard, or taken it away.
    var onChange: (() -> Void)?
    /// What the pasteboard holds as far as Nearclip knows (ContentKey: the text, or an image's pixels), the key of that
    /// image's file, and the changeCount at which that was true. iOS does not tell an app in the background about
    /// changes, so a clip is only taken to be there while the changeCount says nothing changed since.
    private(set) var lastKey: String?
    private var lastFileKey: String?
    private var lastKeyChange = -1
    private var clearing: Task<Void, Never>?

    init(settings: AppSettings) { self.settings = settings }

    var isNew: Bool { UIPasteboard.general.changeCount != defaults.integer(forKey: "seenChangeCount") }

    func markSeen() { defaults.set(UIPasteboard.general.changeCount, forKey: "seenChangeCount") }

    /// The pasteboard holds this content now (it was just read from it).
    func remember(_ key: String?, file: String? = nil) {
        lastKey = key
        lastFileKey = file
        lastKeyChange = UIPasteboard.general.changeCount
    }

    var isKnown: Bool { UIPasteboard.general.changeCount == lastKeyChange && (lastKey != nil || lastFileKey != nil) }

    @discardableResult
    func write(_ clip: Clip, blob: Data?, always: Bool) -> Bool {
        guard !clip.isExpired() else { return false }
        let unchanged = !always && UIPasteboard.general.changeCount == lastKeyChange
        if clip.isImage, let blob {
            let file = ContentKey.of(clip)
            if unchanged, file != nil, file == lastFileKey { return false }
            let type = clip.mime == "image/jpeg" ? UTType.jpeg.identifier : UTType.png.identifier
            UIPasteboard.general.setItems([[type: blob]])
            remember(nil, file: file)
            // The pixels, so the same picture coming back from Universal Clipboard is recognised.
            let written = lastKeyChange
            Task.detached(priority: .utility) {
                let key = ContentKey.pixels(ofImageData: blob)
                await MainActor.run { [weak self] in
                    guard let self, self.lastKeyChange == written, self.lastKey == nil else { return }
                    self.lastKey = key
                }
            }
        } else if let text = clip.text {
            let key = ContentKey.text(text)
            if unchanged, key == lastKey { return false }
            if clip.isCode {
                UIPasteboard.general.setItems([[UTType.utf8PlainText.identifier: text]], options: [
                    .expirationDate: Date(timeIntervalSince1970: Double(clip.ts + Clip.codeLifetime) / 1000), .localOnly: true])
            } else if clip.isSensitive, settings.clearSensitive {
                // iOS clears it when the time is over, also while Nearclip is asleep (PROTOCOL.md §14.8).
                UIPasteboard.general.setItems([[UTType.utf8PlainText.identifier: text]], options: [
                    .expirationDate: Date(timeIntervalSinceNow: Double(SensitiveText.clipboardLifetime) / 1000)])
            } else if clip.html != nil || clip.rtf != nil {
                // The plain text with every format it came with (PROTOCOL.md §12.5).
                var item: [String: Any] = [UTType.utf8PlainText.identifier: text]
                if let html = clip.html { item[UTType.html.identifier] = Data(html.utf8) }
                if let rtf = clip.rtfData { item[UTType.rtf.identifier] = rtf }
                UIPasteboard.general.setItems([item])
            } else { UIPasteboard.general.string = text }
            remember(key)
        } else {
            return false
        }
        markSeen()
        onChange?()
        return true
    }

    // MARK: Sensitive text that was copied on this device (PROTOCOL.md §14.8)

    /// The pasteboard holds sensitive text of another app. That one cannot be given an end, so Nearclip clears it itself.
    func clearLater() {
        defaults.set(UIPasteboard.general.changeCount, forKey: "sensitiveChangeCount")
        defaults.set(Double(nowMs() + SensitiveText.clipboardLifetime), forKey: "sensitiveUntil")
        clearSensitive()
    }

    /// Clears it when its time is over and nothing was copied since. Only an app in front may look, so this is called again
    /// when Nearclip is opened.
    func clearSensitive() {
        clearing?.cancel()
        let until = defaults.double(forKey: "sensitiveUntil"), left = until - Double(nowMs())
        guard until > 0, UIApplication.shared.applicationState != .background else { return }
        let isThere = UIPasteboard.general.changeCount == defaults.integer(forKey: "sensitiveChangeCount")
        if isThere, settings.clearSensitive, left > 0 {
            clearing = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(Int64(left) + 1))
                if !Task.isCancelled { self?.clearSensitive() }
            }
            return
        }
        defaults.removeObject(forKey: "sensitiveUntil")
        guard isThere, settings.clearSensitive else { return }
        clear()
    }

    /// Leaves nothing there.
    func clear() {
        UIPasteboard.general.items = []
        remember(nil)
        markSeen()
        onChange?()
    }
}

/// Presents the code-pairing prompt above whatever is on screen (sheets included).
@MainActor
final class PromptPresenter {
    private weak var presented: UIViewController?

    func present(model: AppModel, prompt: PairPrompt) {
        presented?.dismiss(animated: false)
        guard let top = Self.topViewController() else { return }
        let content = PairPromptSheet(model: model, prompt: prompt)
        let host = UIHostingController(rootView: ScrollView { content }.scrollBounceBehavior(.basedOnSize))
        if let sheet = host.sheetPresentationController {
            // As tall as its content: merging names more devices, and small phones or large text need more than half
            // of the screen.
            let width = min(top.view.bounds.width, 540)
            sheet.detents = [.custom { context in
                let needed = UIHostingController(rootView: content).sizeThatFits(in: CGSize(width: width, height: .greatestFiniteMagnitude)).height
                return min(needed, context.maximumDetentValue)
            }]
            sheet.prefersGrabberVisible = true
        }
        host.isModalInPresentation = true
        top.present(host, animated: true)
        presented = host
        observeDismissal(model)
    }

    /// A backup that was opened from outside, on top of whatever is on screen.
    func restore(model: AppModel, from url: URL) {
        let sheet = RestoreSheet(model: model, source: BackupSource(url: url))
        Self.topViewController()?.present(UIHostingController(rootView: sheet.tint(Brand.iris)), animated: true)
    }

    private func observeDismissal(_ model: AppModel) {
        withObservationTracking {
            _ = model.pairPrompt
        } onChange: { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                if model.pairPrompt == nil { self.presented?.dismiss(animated: true) } else { self.observeDismissal(model) }
            }
        }
    }

    static func topViewController() -> UIViewController? {
        let scene = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first { $0.activationState == .foregroundActive }
            ?? UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first
        // The app's own window, under the App lock cover: a pairing request waits until the app is unlocked.
        var top = (scene?.windows.first { $0.windowLevel == .normal && !$0.isHidden } ?? scene?.keyWindow)?.rootViewController
        while let next = top?.presentedViewController { top = next }
        return top
    }
}

/// App lock covers every screen, sheets included, from a window of its own (DESIGN.md §7.3).
@MainActor
final class LockCover {
    private var window: UIWindow?

    func update(_ model: AppModel) {
        if model.locked { show(model) } else { hide() }
    }

    private func show(_ model: AppModel) {
        guard window == nil, let scene = UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }).first else { return }
        let host = UIHostingController(rootView: LockedView(model: model).tint(Brand.iris))
        host.view.backgroundColor = .systemBackground
        let w = UIWindow(windowScene: scene)
        w.rootViewController = host
        w.windowLevel = .alert + 1
        w.makeKeyAndVisible()
        window = w
    }

    private func hide() {
        guard let w = window else { return }
        w.isHidden = true
        window = nil
        w.windowScene?.windows.first { $0 !== w && !$0.isHidden }?.makeKey()
    }
}

/// "Hide Nearclip in screen sharing": iOS cannot leave an app out of a recording, so while the screen is recorded or
/// mirrored a cover hides the content (DESIGN.md §8.8).
@MainActor
final class CaptureCover {
    private var window: UIWindow?
    private var settings: AppSettings?

    func start(_ settings: AppSettings) {
        self.settings = settings
        for name in [UIScreen.capturedDidChangeNotification, UIApplication.didBecomeActiveNotification, UIScene.didActivateNotification] {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.update() }
            }
        }
        observe()
    }

    private func observe() {
        withObservationTracking {
            _ = settings?.hideInCapture
        } onChange: { [weak self] in
            Task { @MainActor in
                self?.update()
                self?.observe()
            }
        }
    }

    private func update() {
        let scene = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first
        guard let scene, settings?.hideInCapture == true, scene.screen.isCaptured else {
            window?.isHidden = true
            window = nil
            return
        }
        guard window == nil else { return }
        let w = UIWindow(windowScene: scene)
        w.rootViewController = UIHostingController(rootView: ContentUnavailableView {
            Label("Hidden while the screen is shared", systemImage: "eye.slash")
        }.frame(maxWidth: .infinity, maxHeight: .infinity).background(Color(.systemBackground)))
        w.windowLevel = .alert + 2
        w.isHidden = false
        window = w
    }
}

