import AppKit
import NearclipKit
import SwiftUI

@MainActor
final class WindowManager: NSObject, NSWindowDelegate {
    let model: AppModel
    let monitor: PasteboardMonitor
    let shortcuts: Shortcuts
    let macSettings: MacSettings
    #if !APPSTORE
    let updater: Updater
    #endif
    let nav = SettingsNavigation()
    /// Shows the history as the settings say (DESIGN.md §10.4).
    var openHistory: () -> Void = {}
    private var transfersWindow: NSWindow?
    private var settingsWindow: NSWindow?
    private var addWindow: NSWindow?
    private var onboardingWindow: NSWindow?
    private var promptPanel: NSPanel?
    /// Settings and Transfers windows on screen: App lock counts them like the panel (DESIGN.md §7.3).
    private var lockedWindows = Set<ObjectIdentifier>()

    init(model: AppModel, monitor: PasteboardMonitor, shortcuts: Shortcuts, macSettings: MacSettings) {
        self.model = model
        self.monitor = monitor
        self.shortcuts = shortcuts
        self.macSettings = macSettings
        #if !APPSTORE
        updater = Updater(settings: macSettings)
        #endif
        super.init()
        observeChanges { [weak self] in
            guard let self else { return }
            if self.model.pairPrompt == nil, let p = self.promptPanel { p.orderOut(nil); self.promptPanel = nil }
        }
    }

    /// `page`: nil for the last one.
    func showSettings(_ page: SettingsPage? = nil) {
        if let page { nav.show(page) }
        if settingsWindow == nil {
            let view = LockGate(model: model) { SettingsView(model: model, nav: nav, windows: self) }
                .frame(minWidth: 780, minHeight: 520)
            let w = makeWindow(view, title: String(localized: "Nearclip Settings"), size: NSSize(width: 900, height: 660), resizable: true)
            w.titleVisibility = .hidden
            w.titlebarAppearsTransparent = true
            w.isMovableByWindowBackground = true
            // Another name than before 1.8: that window was too small for these pages.
            w.setFrameAutosaveName("NearclipSettingsWindow")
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

    /// A rule for a folder, from the menu of that folder (DESIGN.md §11.4).
    func showRule(_ draft: RuleDraft) {
        showSettings(.keeping)
        nav.rule = draft
    }

    /// A backup that was opened in Finder (DESIGN.md §9.11).
    func showRestore(_ file: URL) {
        showSettings(.keeping)
        // A window that is locked asks by itself and shows the sheet after that. Once is enough.
        let isAsking = model.locked
        Task {
            if !isAsking { guard await model.confirmOwner() else { return } }
            nav.restoring = BackupSource(url: file)
        }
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

