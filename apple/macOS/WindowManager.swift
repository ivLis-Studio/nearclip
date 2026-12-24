import AppKit
import NearclipKit
import SwiftUI

enum SettingsPage: String, CaseIterable, Identifiable {
    case general, devices, privacy, history, about
    var id: String { rawValue }

    var title: LocalizedStringKey {
        switch self {
        case .general: return "General"
        case .devices: return "Devices"
        case .privacy: return "Privacy"
        case .history: return "History"
        case .about: return "About"
        }
    }

    var symbol: String {
        switch self {
        case .general: return "gearshape"
        case .devices: return "laptopcomputer.and.iphone"
        case .privacy: return "hand.raised"
        case .history: return "clock.arrow.circlepath"
        case .about: return "info.circle"
        }
    }

    var tint: Color {
        switch self {
        case .general: return .gray
        case .devices: return Brand.iris
        case .privacy: return .blue
        case .history: return .orange
        case .about: return .secondary
        }
    }
}

@MainActor
@Observable
final class SettingsNavigation {
    var page: SettingsPage? = .general
}

@MainActor
final class WindowManager: NSObject, NSWindowDelegate {
    let model: AppModel
    let monitor: PasteboardMonitor
    var onShortcutChange: (() -> Void)?
    let nav = SettingsNavigation()
    private var transfersWindow: NSWindow?
    private var settingsWindow: NSWindow?
    private var addWindow: NSWindow?
    private var onboardingWindow: NSWindow?
    private var promptPanel: NSPanel?
    /// Settings and Transfers windows on screen: App lock counts them like the panel (DESIGN.md §7.3).
    private var lockedWindows = Set<ObjectIdentifier>()

    init(model: AppModel, monitor: PasteboardMonitor) {
        self.model = model
        self.monitor = monitor
        super.init()
        observeChanges { [weak self] in
            guard let self else { return }
            if self.model.pairPrompt == nil, let p = self.promptPanel { p.orderOut(nil); self.promptPanel = nil }
        }
    }

    func showSettings(_ page: SettingsPage = .general) {
        nav.page = page
        if settingsWindow == nil {
            let view = LockGate(model: model) { SettingsView(model: model, nav: nav, windows: self) }
                .frame(minWidth: 700, minHeight: 480)
            let w = makeWindow(view, title: String(localized: "Nearclip Settings"), size: NSSize(width: 760, height: 540), resizable: true)
            w.setFrameAutosaveName("NearclipSettings")
            settingsWindow = w
        }
        present(settingsWindow!)
    }

    func showTransfers() {
        if transfersWindow == nil {
            let view = LockGate(model: model) {
                FileTransferView(model: model, onClose: { [weak self] in self?.transfersWindow?.close() })
            }
            .frame(minWidth: 360, minHeight: 420)
            let window = makeWindow(view, title: String(localized: "Transfers"),
                                    size: NSSize(width: 500, height: 580), resizable: true)
            transfersWindow = window
        }
        present(transfersWindow!)
    }

    func showAddDevice() {
        if addWindow == nil {
            // Adding a device shares the history with it: App lock covers this window too.
            let view = LockGate(model: model) { AddDeviceWindowContent(model: model) }
                .frame(minWidth: 680, minHeight: 470)
            addWindow = makeWindow(view, title: String(localized: "Add Device"), size: NSSize(width: 680, height: 470), resizable: false)
        }
        present(addWindow!)
    }

    func showOnboarding() {
        if onboardingWindow == nil {
            let view = OnboardingView(model: model, windows: self)
            let w = makeWindow(view, title: "", size: NSSize(width: 600, height: 640), resizable: false)
            w.titlebarAppearsTransparent = true
            w.titleVisibility = .hidden
            onboardingWindow = w
        }
        present(onboardingWindow!)
    }

    func closeOnboarding() {
        onboardingWindow?.close()
    }

    func showPairPrompt(_ prompt: PairPrompt) {
        promptPanel?.orderOut(nil)
        // The panel takes the size of its content, also when unlocking replaces the lock screen: a merge lists more
        // devices than the request of a single one. A minimum size here would become the panel's size and cut it off.
        let host = NSHostingController(rootView: LockGate(model: model) { PairPromptView(model: model, prompt: prompt) }
            .frame(width: PairPromptView.width).frame(minHeight: 200).fixedSize())
        host.sizingOptions = [.preferredContentSize]
        let p = NSPanel(contentViewController: host)
        p.styleMask = [.titled, .fullSizeContentView]
        p.titleVisibility = .hidden
        p.titlebarAppearsTransparent = true
        p.isMovableByWindowBackground = true
        p.level = .floating
        // Menu bar apps are usually inactive; the request must still be seen.
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        p.hideInCapture(model.settings)
        host.view.layoutSubtreeIfNeeded()
        p.setContentSize(host.view.fittingSize)
        p.center()
        promptPanel = p
        NSApp.activate()
        p.makeKeyAndOrderFront(nil)
        p.orderFrontRegardless()
        NSSound(named: "Glass")?.play()
    }

    private func makeWindow<V: View>(_ view: V, title: String, size: NSSize, resizable: Bool) -> NSWindow {
        let host = NSHostingController(rootView: view)
        let w = NSWindow(contentViewController: host)
        w.title = title
        var mask: NSWindow.StyleMask = [.titled, .closable, .miniaturizable, .fullSizeContentView]
        if resizable { mask.insert(.resizable) }
        w.styleMask = mask
        w.setContentSize(size)
        w.isReleasedWhenClosed = false
        w.delegate = self
        w.hideInCapture(model.settings)
        w.center()
        return w
    }

    private func present(_ w: NSWindow) {
        if w === settingsWindow || w === transfersWindow || w === addWindow, lockedWindows.insert(ObjectIdentifier(w)).inserted {
            model.noteShown()
        }
        NSApp.activate()
        w.makeKeyAndOrderFront(nil)
    }

    func windowWillClose(_ notification: Notification) {
        guard let w = notification.object as? NSWindow, lockedWindows.remove(ObjectIdentifier(w)) != nil else { return }
        model.noteHidden()
    }
}

struct ShortcutRecorder: View {
    @Binding var keyCode: Int
    @Binding var modifiers: Int
    var onChange: () -> Void
    @State private var recording = false
    @State private var monitor: Any?

    var body: some View {
        Button {
            recording ? stop() : start()
        } label: {
            Text(verbatim: recording ? String(localized: "Type a shortcut…") : ShortcutFormat.string(keyCode: keyCode, modifiers: modifiers))
                .font(.system(size: 13, weight: .medium, design: .rounded))
                .frame(minWidth: 120)
        }
        .buttonStyle(.bordered)
        .tint(recording ? Brand.iris : nil)
        .onDisappear { stop() }
        .accessibilityLabel(Text("Shortcut"))
    }

    private func start() {
        recording = true
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { e in
            if Int(e.keyCode) == 53 { stop(); return nil }
            let mods = ShortcutFormat.carbonModifiers(from: e.modifierFlags)
            guard mods & (256 | 4096 | 2048) != 0 else { NSSound.beep(); return nil }
            keyCode = Int(e.keyCode)
            modifiers = mods
            stop()
            onChange()
            return nil
        }
    }

    private func stop() {
        recording = false
        if let m = monitor { NSEvent.removeMonitor(m) }
        monitor = nil
    }
}

