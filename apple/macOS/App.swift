import AppKit
import NearclipKit
import SwiftUI

@main
@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        app.run()
    }

    private(set) var model: AppModel!
    private var settings: AppSettings!
    private var macSettings: MacSettings!
    private var monitor: PasteboardMonitor!
    private var status: StatusItemController!
    private var panel: HistoryPanelController!
    private var toast: ToastController!
    private var windows: WindowManager!
    private var queue: PasteQueueController!
    private var queueCard: PasteQueueCard!
    private var shortcuts: Shortcuts!
    private let shares = ShareReceiver()
    /// What Nearclip was started with, until it is ready.
    private var opened: [URL] = []

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Development hooks (screenshots, local multi-instance tests):
        //   NC_STATE_DIR, NC_PORT, NC_DEFAULTS_SUITE, NC_TICKET_FILE, NC_SHOW=panel|add|onboarding|settings:<page>, NC_DARK=1|0
        let env = ProcessInfo.processInfo.environment
        if let dark = env["NC_DARK"] { NSApp.appearance = NSAppearance(named: dark == "1" ? .darkAqua : .aqua) }
        let defaults = env["NC_DEFAULTS_SUITE"].flatMap { UserDefaults(suiteName: $0) } ?? .standard
        settings = AppSettings(defaults: defaults)
        macSettings = MacSettings(defaults: defaults)
        let dir = env["NC_STATE_DIR"].map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
                .appendingPathComponent("Nearclip", isDirectory: true)
        let port = env["NC_PORT"].flatMap(UInt16.init) ?? 45821
        // Remote connection: embedded Tailscale node. NC_TAILNET_CONTROL points it at a test control server.
        let tailnetDir = dir.appendingPathComponent("tailnet", isDirectory: true)
        let tailnet = TailnetOptions(directory: tailnetDir, controlURL: env["NC_TAILNET_CONTROL"],
                                     logPath: env["NC_TAILNET_LOG"], testMode: env["NC_TAILNET_CONTROL"] != nil)
        let node: NearclipNode
        do {
            node = try NearclipNode(config: .init(stateDirectory: dir, deviceName: MacSystem.computerName, platform: "mac",
                                                  model: MacSystem.model, appVersion: MacSystem.appVersion, port: port,
                                                  bonjour: true, secretStore: MacSystem.secretStore(dir), tailnet: tailnet, liveRetry: 60_000,
                                                  retention: (settings.retentionText, settings.retentionImages)))
        } catch {
            let alert = NSAlert()
            alert.messageText = String(localized: "Nearclip couldn't start")
            alert.informativeText = "\(error)"
            alert.runModal()
            NSApp.terminate(nil)
            return
        }
        model = AppModel(node: node, settings: settings)
        model.onOpenTailnetLogin = { NSWorkspace.shared.open($0) }
        MainMenu.install()
        monitor = PasteboardMonitor(settings: settings)
        model.clipboard = monitor
        monitor.onCopy = { [weak self] content, app in
            guard let self else { return }
            switch content {
            case .text(let t, let html, let rtf): self.model.localCopy(text: t, html: html, rtf: rtf, app: app)
            case .image(let data, let mime, let w, let h, let announced):
                self.model.localCopy(image: data, mime: mime, width: w, height: h, announced: announced, app: app)
            case .files(let urls): self.model.sendCopiedFiles(urls)
            }
        }
        // Large images: the other devices show "Receiving…" while this Mac is still encoding (PROTOCOL.md §6.6).
        monitor.onImageStart = { [weak self] in self?.model.announceImage() }
        monitor.onImageCancel = { [weak self] id in self?.model.cancelImage(id) }

        queue = PasteQueueController(model: model, monitor: monitor)
        queueCard = PasteQueueCard(model: model, controller: queue, settings: macSettings)
        shortcuts = Shortcuts(model: model, settings: settings, macSettings: macSettings)
        windows = WindowManager(model: model, monitor: monitor, shortcuts: shortcuts, macSettings: macSettings)
        toast = ToastController(model: model)
        toast.isQuiet = { [weak self] in self?.queue.isOpen == true }
        panel = HistoryPanelController(model: model, windows: windows, queue: queue, shortcuts: shortcuts, settings: macSettings)
        windows.openHistory = { [weak self] in self?.panel.show(anchor: nil) }
        queueCard.areaAboveBar = { [weak self] screen in self?.panel.areaAboveBar.flatMap { screen.frame.intersects($0) ? $0 : nil } }
        status = StatusItemController(model: model, panel: panel, windows: windows, queue: queue, shortcuts: shortcuts)
        model.onReceive = { [weak self] sc in self?.toast.show(sc) }
        model.onShownTransfer = { [weak self] t in self?.toast.transfer(t) }
        model.onReceivedQuietly = { [weak self] sc in self?.toast.received(sc) }
        model.onTransferFailed = { [weak self] t in self?.toast.failed(t) }
        model.onCode = { [weak self] sc in self?.toast.code(sc) }
        model.onFileBatch = { [weak self] batch in self?.pasteFiles(batch) }
        toast.onClick = { [weak self] in self?.panel.show(anchor: self?.status.anchorView) }
        model.onActivity = { [weak self] in self?.status.pulse() }
        model.onPairPrompt = { [weak self] prompt in self?.windows.showPairPrompt(prompt) }
        // Links other devices send (PROTOCOL.md §13.2); the engine lets only web links through to a computer.
        model.openLink = { url in
            guard ["http", "https"].contains(url.scheme?.lowercased()) else { return false }
            return (try? await NSWorkspace.shared.open(url, configuration: NSWorkspace.OpenConfiguration())) != nil
        }
        model.onLinkOpened = { [weak self] url, device in self?.toast.opened(url, from: device) }
        shortcuts.onPress = { [weak self] owner in
            switch owner {
            case .history: self?.shortcuts.keys(of: .history).map { self?.panel.pressed($0) }
            case .queue: self?.queue.toggle()
            case .item(let id): self?.paste(item: id)
            }
        }
        model.start()
        monitor.start()
        node.setBattery(MacSystem.battery)
        MacSystem.watchBattery { node.setBattery(MacSystem.battery) }
        model.imageReader.active = true
        watchWindows()
        finishSyllablesOnClicks()
        // Reconnect quickly after the Mac wakes up or the network changes.
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.model.checkPause()
                DispatchQueue.main.asyncAfter(deadline: .now() + 2) { self?.model.node.nudge() }
            }
        }
        if let file = env["NC_TICKET_FILE"] {
            observeChanges { [weak self] in
                if let uri = self?.model.ticket?.uri { try? uri.write(toFile: file, atomically: true, encoding: .utf8) }
            }
        }
        if let show = env["NC_SHOW"] {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { [weak self] in self?.debugShow(show) }
        } else if !settings.onboardingDone, !shares.isAwaited {
            windows.showOnboarding()
        }
        #if !APPSTORE
        // How an update went shows where it was started (DESIGN.md §12.3).
        if windows.updater.state != .idle { windows.showSettings(.general) }
        windows.updater.start()
        #endif
        // Sending from other apps (DESIGN.md §9.15).
        shares.start(model: model, windows: windows)
        NSApp.servicesProvider = ServicesMenu(model: model, windows: windows)
        AppEnvironment.start(model)
        application(NSApp, open: opened)
        opened = []
        #if DEBUG
        // NC_SNAPSHOT=<file.png> (with NC_SHOW): the app draws its largest window itself, no screen recording needed.
        if let file = env["NC_SNAPSHOT"] {
            DispatchQueue.main.asyncAfter(deadline: .now() + 4) { Self.snapshot(to: file) }
        }
        // NC_DEBUG_PAIR_NEARBY=<name substring>: start code pairing with the first matching nearby device.
        // NC_DEBUG_AUTO_ACCEPT_AFTER=<seconds>: accept incoming code-pairing prompts after a delay.
        if let target = env["NC_DEBUG_PAIR_NEARBY"] {
            var started = false
            observeChanges { [weak self] in
                guard let self, !started, let d = self.model.nearby.first(where: { $0.name.contains(target) }) else { return }
                started = true
                DispatchQueue.main.async { self.model.pair(with: d) }
            }
        }
        if let delay = env["NC_DEBUG_AUTO_ACCEPT_AFTER"].flatMap(Double.init) {
            observeChanges { [weak self] in
                guard let self, self.model.pairPrompt != nil else { return }
                DispatchQueue.main.asyncAfter(deadline: .now() + delay) { self.model.answerPrompt(true) }
            }
        }
        #endif
    }

    #if DEBUG
    private static func snapshot(to file: String) {
        let shown = NSApp.windows.filter { $0.isVisible && $0.frame.width > 200 && $0.frame.height > 200 }
        guard let window = shown.max(by: { $0.frame.width * $0.frame.height < $1.frame.width * $1.frame.height }),
              let view = window.contentView, let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        view.cacheDisplay(in: view.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: file))
    }
    #endif

    private func debugShow(_ what: String) {
        switch what {
        case "panel": panel.show(anchor: status.anchorView)
        case "panel-centered": panel.show(anchor: nil)
        case "panel-preview":
            panel.show(anchor: nil)
            if let item = panel.state.flat(model).first { panel.large.show(item) }
        case "add": windows.showAddDevice()
        case "onboarding": windows.showOnboarding()
        default:
            if what.hasPrefix("settings") {
                let page = SettingsPage(rawValue: String(what.dropFirst("settings:".count)))
                windows.showSettings(page)
            }
        }
    }

    /// The shortcut of a pinned item (DESIGN.md §9.2): copies it like choosing it in the history, and pastes it where Nearclip
    /// can. In a list of "Paste in order" it comes before the rest.
    private func paste(item id: String) {
        guard !model.isLockedNow else { return panel.show(anchor: nil) }
        guard let item = model.items.first(where: { $0.ids.contains(id) }) else { return }
        if queue.isOpen { queue.insert(item) } else { model.copy(item) }
        guard MacSystem.canPaste else { return toast.shortcutCopied() }
        MacSystem.pasteIntoFrontAppWhenReleased { [weak self] in self?.queue.pressed() }
    }

    /// "Hide Nearclip in screen sharing" applies to every window, also to sheets and alerts opened later (DESIGN.md §8.8).
    /// The menu bar icon stays visible.
    private func watchWindows() {
        observeChanges { [weak self] in self?.prepareWindows() }
        NotificationCenter.default.addObserver(forName: NSApplication.didUpdateNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.prepareWindows() }
        }
    }

    private func prepareWindows() {
        for window in NSApp.windows where String(describing: type(of: window)) != "NSStatusBarWindow" {
            window.hideInCapture(settings)
            // While a sheet or an alert is open the system refuses to quit without asking anybody, and a restart fails as well.
            // Each of them can be cancelled at any time.
            window.preventsApplicationTerminationWhenModal = false
        }
    }

    /// SwiftUI only hears of a syllable of Korean when it is finished. A click does that first, or a button like Save would leave it out, and the one
    /// that empties a search field would leave it there.
    private func finishSyllablesOnClicks() {
        NSEvent.addLocalMonitorForEvents(matching: .leftMouseDown) { event in
            MainActor.assumeIsolated {
                if let editor = event.window?.firstResponder as? NSTextView, editor.hasMarkedText(), !editor.bounds.contains(editor.convert(event.locationInWindow, from: nil)) {
                    editor.finishSyllable()
                }
            }
            return event
        }
    }

    /// Files copied on another computer arrive ready to paste: exported to a folder of the app's own and put on the
    /// clipboard as files (PROTOCOL.md §12.7). Only the newest batch is kept there.
    private func pasteFiles(_ batch: FileBatch) {
        // They would take the place of the next item of the list. They wait in Transfers (DESIGN.md §9.1).
        guard !queue.isOpen else { return }
        let node = model.node
        Task {
            let urls: [URL] = await Task.detached(priority: .userInitiated) {
                let root = FileManager.default.temporaryDirectory.appendingPathComponent("Nearclip Copied Files", isDirectory: true)
                try? FileManager.default.removeItem(at: root)
                let folder = root.appendingPathComponent(batch.id, isDirectory: true)
                guard (try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)) != nil else { return [] }
                var out: [URL] = []
                for file in batch.files {
                    let name = file.name as NSString
                    var url = folder.appendingPathComponent(file.name)
                    var n = 2
                    while FileManager.default.fileExists(atPath: url.path) {
                        let base = name.deletingPathExtension + " \(n)"
                        url = folder.appendingPathComponent(name.pathExtension.isEmpty ? base : base + "." + name.pathExtension)
                        n += 1
                    }
                    guard (try? node.exportReceivedFile(file.id, to: url)) != nil else { return [] }
                    out.append(url)
                }
                return out
            }.value
            guard !urls.isEmpty, monitor.writeFiles(urls) else { return }
            model.noteFilesOnClipboard()
            toast.files(batch)
        }
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        let urls = urls.filter { !shares.take($0) }
        // A file that starts Nearclip comes before it has finished launching.
        guard windows != nil else { return opened += urls }
        for url in urls {
            if url.isFileURL {
                windows.showRestore(url)
            } else if url.scheme?.lowercased() == "nearclip" {
                windows.showAddDevice()
                model.reviewPairingLink(url.absoluteString)
            }
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        panel.show(anchor: status.anchorView)
        return false
    }

    func applicationWillTerminate(_ notification: Notification) {
        // The clipboard gets back what it held: nobody answers the promise of the next item any more.
        queue?.end()
        // Nobody can take it back any more (DESIGN.md §9.9).
        model?.commitDeletion()
        model?.node.stop()
    }
}

extension NSWindow {
    /// Leaves the window out of screen sharing, recordings and screenshots when the user wants that (DESIGN.md §8.8). New
    /// windows call it themselves, so that they never show up first.
    @MainActor
    func hideInCapture(_ settings: AppSettings) {
        let wanted: SharingType = settings.hideInCapture ? .none : .readOnly
        if sharingType != wanted { sharingType = wanted }
    }
}

extension NSTextView {
    /// What an input method is still putting together stays as it is.
    func finishSyllable() {
        inputContext?.discardMarkedText()
        unmarkText()
    }
}
