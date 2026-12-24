import AppKit
import Carbon.HIToolbox
import NearclipKit
import SwiftUI

final class HistoryPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

@MainActor
@Observable
final class PanelState {
    var query = ""
    var filter: HistoryFilter = .all
    var selection: String?
    /// The selection was moved with the arrow keys after the last typing: Space belongs to the list then.
    var isBrowsing = false
    var focusToken = 0
    /// Bumped whenever the panel opens so permission banners re-check the system state.
    var openToken = 0
    /// "New snippet" or Edit, shown over the list (DESIGN.md §7.1).
    var snippetEditor: SnippetEditing?
    /// Items picked for "Copy together" or Delete, in the order they were picked; nil while not selecting (DESIGN.md §8.2).
    private(set) var picked: [String]?
    /// Text shown as a QR code over the list (DESIGN.md §8.1).
    var qrText: String?
    /// The item that gets a shortcut, in a dialog over the list (DESIGN.md §9.2).
    var shortcutItem: ClipItem?
    /// The folder that is being named, in a dialog over the list (DESIGN.md §9.5).
    var naming: FolderNaming?

    /// Something over the list has the keys.
    var hasDialog: Bool { snippetEditor != nil || shortcutItem != nil || naming != nil }

    func closeDialog() { (snippetEditor, shortcutItem, naming) = (nil, nil, nil) }

    enum SnippetEditing: Equatable {
        case new
        case edit(ClipItem)
    }

    struct Section: Identifiable {
        var id: String
        var title: String
        /// The rows under the header; none for a folder that is closed.
        var items: [ClipItem]
        /// Pinned items in a folder (DESIGN.md §9.5).
        var folder: PinnedFolder?
    }

    func sections(_ model: AppModel) -> [Section] {
        let items = model.items(filter: filter, query: query)
        // A search shows every match, also in folders that are closed.
        if !query.isEmpty {
            return items.isEmpty ? [] : [Section(id: "results", title: filter == .pinned ? String(localized: "Pinned") : String(localized: "Results"), items: items)]
        }
        var out: [Section] = []
        let pinned = model.byFolder(items.filter(\.pinned))
        if !pinned.loose.isEmpty || !pinned.folders.isEmpty {
            out.append(Section(id: "pinned", title: String(localized: "Pinned"), items: pinned.loose))
            out += pinned.folders.map { Section(id: Self.stop($0.name), title: $0.name, items: model.isOpen($0.name) ? $0.items : [], folder: $0) }
        }
        var current: Section?
        for item in items where !item.pinned {
            let title = Format.daySection(item.clip.orderingTs)
            if current?.title != title {
                if let c = current { out.append(c) }
                current = Section(id: "day-\(title)", title: title, items: [])
            }
            current?.items.append(item)
        }
        if let c = current { out.append(c) }
        return out
    }

    func flat(_ model: AppModel) -> [ClipItem] { sections(model).flatMap(\.items) }

    // MARK: Folders between the rows

    /// The header of a folder is a stop of the arrow keys like a row, so that they can open and close it.
    private static func stop(_ folder: String) -> String { "folder/" + folder }

    static func stops(_ sections: [Section]) -> [String] {
        sections.flatMap { section in (section.folder == nil ? [] : [section.id]) + section.items.map(\.id) }
    }

    /// The folder whose header is selected.
    func selectedFolder(_ model: AppModel) -> String? { model.folders.first { Self.stop($0) == selection } }

    /// From a row to the header of its folder; false when it is in none.
    func selectFolder(ofSelectedIn model: AppModel) -> Bool {
        guard let section = sections(model).first(where: { $0.folder != nil && $0.items.contains { $0.id == selection } }) else { return false }
        selection = section.id
        return true
    }

    // MARK: Several items at once

    /// Which one of the picked items this is, by any of its copies: with a filter a row stands for the newest one that fits.
    func place(of item: ClipItem) -> Int? { picked?.firstIndex(where: item.ids.contains) }

    func togglePick(_ item: ClipItem, _ model: AppModel) {
        guard model.canSelect(item) else { return }
        if let i = place(of: item) { picked?.remove(at: i) } else { picked = (picked ?? []) + [item.id] }
        selection = item.id
    }

    /// Adds everything from the last picked item to this one.
    func extendPick(to item: ClipItem, _ model: AppModel) {
        let flat = flat(model), last = picked?.last ?? selection
        guard let from = flat.firstIndex(where: { item in last.map(item.ids.contains) ?? false }),
              let to = flat.firstIndex(where: { $0.id == item.id }) else { return togglePick(item, model) }
        pick(from <= to ? Array(flat[from...to]) : flat[to...from].reversed(), model)
        selection = item.id
    }

    func pick(_ items: [ClipItem], _ model: AppModel) {
        picked = (picked ?? []) + items.filter { model.canSelect($0) && place(of: $0) == nil }.map(\.id)
    }

    func endPicking() { picked = nil }

    /// The picked items that are still in the history, in the order they were picked.
    func pickedItems(_ model: AppModel) -> [ClipItem] {
        guard let picked else { return [] }
        let items = Dictionary(model.items.flatMap { item in item.ids.map { ($0, item) } }, uniquingKeysWith: { a, _ in a })
        return picked.compactMap { items[$0] }.filter(model.canSelect)
    }
}

struct PanelActions {
    var menu: ClipMenuActions
    var copyTogether: () -> Void
    /// Starts "Paste in order" with the picked items, or with an empty list; ends it when it is on.
    var pasteInOrder: ([ClipItem]) -> Void
    var toggleQueue: () -> Void
    var addDevice: () -> Void
    var transfers: () -> Void
    var settings: (SettingsPage) -> Void
    var close: () -> Void
}

@MainActor
final class HistoryPanelController {
    private let model: AppModel
    private let windows: WindowManager
    private let monitor: PasteboardMonitor
    private let queue: PasteQueueController
    private let shortcuts: Shortcuts
    let state = PanelState()
    private var panel: HistoryPanel!
    /// "View larger" (DESIGN.md §9.3).
    private(set) var large: LargeViewController!
    private var keyMonitor: Any?
    private var dropWait: Timer?
    static let size = NSSize(width: 380, height: 540)

    init(model: AppModel, windows: WindowManager, monitor: PasteboardMonitor, queue: PasteQueueController, shortcuts: Shortcuts) {
        self.model = model
        self.windows = windows
        self.monitor = monitor
        self.queue = queue
        self.shortcuts = shortcuts
        let p = HistoryPanel(contentRect: NSRect(origin: .zero, size: Self.size),
                             styleMask: [.borderless, .nonactivatingPanel],
                             backing: .buffered, defer: false)
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.isMovable = false
        p.level = .floating
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        p.animationBehavior = .utilityWindow
        let actions = PanelActions(
            menu: ClipMenuActions(
                copy: { [weak self] item in self?.copy(item) },
                copyOther: { [weak self] run in self?.copy(run) },
                edit: { [weak self] item in self?.state.snippetEditor = .edit(item) },
                showQR: { [weak self] item in self?.state.qrText = self?.model.qrText(item) },
                select: { [weak self] item in
                    guard let self else { return }
                    self.state.togglePick(item, self.model)
                },
                open: { NSWorkspace.shared.open($0) },
                addEvent: { CalendarFile.open($0) },
                viewLarge: { [weak self] item in self?.large.show(item) },
                newFolder: { [weak self] items in self?.state.naming = .new(items) }),
            copyTogether: { [weak self] in self?.copyTogether() },
            pasteInOrder: { [weak self] items in self?.hide(); self?.queue.start(items) },
            toggleQueue: { [weak self] in self?.hide(); self?.queue.toggle() },
            addDevice: { [weak self] in self?.hide(); self?.windows.showAddDevice() },
            transfers: { [weak self] in self?.hide(); self?.windows.showTransfers() },
            settings: { [weak self] page in self?.hide(); self?.windows.showSettings(page) },
            close: { [weak self] in self?.hide() })
        let host = NSHostingView(rootView: HistoryView(model: model, state: state, queue: queue, shortcuts: shortcuts, actions: actions))
        p.contentView = Self.surface(for: host, cornerRadius: 18)
        panel = p
        large = LargeViewController(model: model, actions: actions.menu) { [state, model] in state.flat(model) }
        large.onSelect = { [weak self] item in self?.state.selection = item.id }
        large.onClose = { [weak self] in
            guard let self, self.panel.isVisible, !self.model.unlocking else { return }
            self.panel.makeKey()
        }
        NotificationCenter.default.addObserver(forName: NSWindow.didResignKeyNotification, object: nil, queue: .main) { [weak self] note in
            MainActor.assumeIsolated { self?.lostKeys(note.object as? NSWindow) }
        }
        // The App lock prompt takes the focus; the panel gets it back when the prompt is gone.
        observeChanges { [weak self] in
            guard let self else { return }
            let prompting = self.model.unlocking
            _ = self.model.locked
            if !prompting && self.panel.isVisible && !self.panel.isKeyWindow { self.panel.makeKey() }
        }
    }

    /// Liquid Glass on macOS 26+, vibrancy before that.
    static func surface(for content: NSView, cornerRadius: CGFloat) -> NSView {
        if #available(macOS 26.0, *) {
            let glass = NSGlassEffectView()
            glass.cornerRadius = cornerRadius
            glass.style = .regular
            glass.contentView = content
            return glass
        }
        let effect = NSVisualEffectView()
        effect.material = .popover
        effect.blendingMode = .behindWindow
        effect.state = .active
        effect.wantsLayer = true
        effect.layer?.cornerRadius = cornerRadius - 4
        effect.layer?.masksToBounds = true
        content.translatesAutoresizingMaskIntoConstraints = false
        effect.addSubview(content)
        NSLayoutConstraint.activate([
            content.leadingAnchor.constraint(equalTo: effect.leadingAnchor),
            content.trailingAnchor.constraint(equalTo: effect.trailingAnchor),
            content.topAnchor.constraint(equalTo: effect.topAnchor),
            content.bottomAnchor.constraint(equalTo: effect.bottomAnchor),
        ])
        return effect
    }

    var isVisible: Bool { panel.isVisible }

    func toggle(anchor: NSView?) {
        if panel.isVisible { hide() } else { show(anchor: anchor) }
    }

    func show(anchor: NSView?) {
        let wasVisible = panel.isVisible
        state.query = ""
        state.isBrowsing = false
        state.qrText = nil
        state.closeDialog()
        state.endPicking()
        state.openToken += 1
        state.selection = state.flat(model).first?.id
        position(anchor)
        if !wasVisible { model.noteShown() }
        panel.makeKeyAndOrderFront(nil)
        state.focusToken += 1
        installKeyMonitor()
    }

    func hide() {
        dropWait?.invalidate()
        dropWait = nil
        guard panel.isVisible else { return }
        panel.orderOut(nil)
        state.qrText = nil
        state.closeDialog()
        state.endPicking()
        model.scope = HistoryScope()
        model.noteHidden()
        removeKeyMonitor()
    }

    /// The list closes when the user turns to something else.
    private func lostKeys(_ window: NSWindow?) {
        // The Touch ID or password prompt of App lock takes the focus for a moment.
        guard panel.isVisible, !model.unlocking else { return }
        // A drag may be starting in another app: stay until the button is up, so it can be dropped here (DESIGN.md §7.1).
        if NSEvent.pressedMouseButtons & 1 != 0 {
            dropWait?.invalidate()
            dropWait = Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { [weak self] timer in
                MainActor.assumeIsolated {
                    guard let self, NSEvent.pressedMouseButtons & 1 == 0 else { return }
                    timer.invalidate()
                    self.dropWait = nil
                    if !self.hasKeys { self.hide() }
                }
            }
            return
        }
        // The window that gets the keys has them a moment later. The list may have to wait until its calendar has faded out.
        let wait = window?.parent === panel ? 0.5 : 0
        DispatchQueue.main.asyncAfter(deadline: .now() + wait) { [weak self] in
            if let self, !self.hasKeys, !self.model.unlocking { self.hide() }
        }
    }

    /// The list stays behind the large view, which shows its items, and behind the calendar of its filters.
    private var hasKeys: Bool { panel.isKeyWindow || large.isKey || panel.childWindows?.contains { $0.isKeyWindow } == true }

    private func position(_ anchor: NSView?) {
        let size = Self.size
        // The status item can be hidden (notch, menu bar managers); then fall back to a centred panel.
        if let anchor, let win = anchor.window, win.isVisible, win.occlusionState.contains(.visible),
           let screen = win.screen, win.frame.width > 0, NSIntersectsRect(win.frame, screen.frame) {
            let r = win.convertToScreen(anchor.convert(anchor.bounds, to: nil))
            let vf = screen.visibleFrame
            let x = min(max(r.midX - size.width / 2, vf.minX + 8), vf.maxX - size.width - 8)
            let y = max(min(r.minY, vf.maxY) - size.height - 6, vf.minY + 8)
            panel.setFrame(NSRect(x: x, y: y, width: size.width, height: size.height), display: false)
        } else {
            let mouse = NSEvent.mouseLocation
            let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main
            guard let vf = screen?.visibleFrame else { return }
            var y = vf.minY + vf.height * 0.6 - size.height / 2
            y = min(max(y, vf.minY + 8), vf.maxY - size.height - 8)
            panel.setFrame(NSRect(x: vf.midX - size.width / 2, y: y, width: size.width, height: size.height), display: false)
        }
    }

    // MARK: Keyboard

    private func installKeyMonitor() {
        guard keyMonitor == nil else { return }
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            // The calendar of the filters has keys of its own.
            guard let self, event.window === self.panel else { return event }
            return self.handle(event) ? nil : event
        }
    }

    private func removeKeyMonitor() {
        if let m = keyMonitor { NSEvent.removeMonitor(m) }
        keyMonitor = nil
    }

    private func handle(_ e: NSEvent) -> Bool {
        let flags = e.modifierFlags.intersection([.command, .option, .control, .shift])
        #if DEBUG
        if ProcessInfo.processInfo.environment["NC_DEBUG_KEYS"] != nil {
            FileHandle.standardError.write(Data("key \(e.keyCode) flags \(flags.rawValue) query '\(state.query)'\n".utf8))
        }
        #endif
        // While locked only Escape works; dialogs keep their own keys.
        if model.locked || state.hasDialog {
            guard Int(e.keyCode) == kVK_Escape else { return false }
            if state.hasDialog { state.closeDialog() } else { hide() }
            return true
        }
        if state.qrText != nil {
            guard Int(e.keyCode) == kVK_Escape else { return !flags.contains(.command) }
            state.qrText = nil
            return true
        }
        if isOnControl, [kVK_Space, kVK_Return, kVK_ANSI_KeypadEnter].contains(Int(e.keyCode)) { return false }
        if let folder = state.selectedFolder(model), handle(e, flags, folder: folder) { return true }
        if state.picked != nil, handlePicking(e, flags) { return true }
        let wasBrowsing = state.isBrowsing
        state.isBrowsing = false
        switch Int(e.keyCode) {
        case kVK_DownArrow: move(1); state.isBrowsing = true; return true
        case kVK_UpArrow: move(-1); state.isBrowsing = true; return true
        case kVK_LeftArrow where flags.isEmpty && state.query.isEmpty:
            return state.selectFolder(ofSelectedIn: model)
        case kVK_Return, kVK_ANSI_KeypadEnter:
            guard let item = selectedItem else { return true }
            // ⇧↩ leaves out the formats (DESIGN.md §8.1).
            let formatted = item.clip.clip.html != nil || item.clip.clip.rtf != nil
            if flags == .shift && formatted { copy { [model] in model.copyPlain(item) } } else { copy(item) }
            return true
        case kVK_Escape:
            if !state.query.isEmpty { state.query = "" } else { hide() }
            return true
        case kVK_Space where flags.isEmpty && (state.query.isEmpty || wasBrowsing):
            state.isBrowsing = wasBrowsing
            if let item = selectedItem { large.show(item) }
            return true
        case kVK_Delete where flags == .command:
            if let item = selectedItem { model.deleteWithUndo([item]) }
            return true
        default:
            break
        }
        guard flags == .command, let ch = e.commandKey else { return false }
        if let n = Int(ch), (1...9).contains(n) {
            let flat = state.flat(model)
            if n - 1 < flat.count { copy(flat[n - 1]) }
            return true
        }
        switch ch {
        case "p":
            if let item = selectedItem { model.togglePin(item) }
            return true
        case "z" where model.pendingDeletion != nil:
            model.undoDeletion()
            return true
        case "f":
            state.focusToken += 1
            return true
        case ",":
            hide()
            windows.showSettings()
            return true
        case "w":
            hide()
            return true
        default:
            return false
        }
    }

    private var selectedItem: ClipItem? {
        let flat = state.flat(model)
        return flat.first { $0.id == state.selection } ?? (state.selectedFolder(model) == nil ? flat.first : nil)
    }

    /// The user went to a button with Tab ("Keyboard navigation" in System Settings), where these keys press it.
    private var isOnControl: Bool {
        NSApp.isFullKeyboardAccessEnabled && panel.firstResponder !== panel && !(panel.firstResponder is NSTextView)
    }

    /// Keys while the header of a folder is selected: the arrows open and close it like in Finder, ⌘⌫ deletes it (DESIGN.md §9.5).
    private func handle(_ e: NSEvent, _ flags: NSEvent.ModifierFlags, folder: String) -> Bool {
        switch Int(e.keyCode) {
        case kVK_Space, kVK_Return, kVK_ANSI_KeypadEnter: model.setOpen(folder, !model.isOpen(folder))
        case kVK_LeftArrow: model.setOpen(folder, false)
        case kVK_RightArrow: model.setOpen(folder, true)
        case kVK_Delete where flags == .command: model.deleteFolder(folder)
        default: return false
        }
        return true
    }

    /// Keys while items are being picked: Space picks the item under the selection, ⌘A all of them, ↩ copies them
    /// together, ⌘⌫ deletes them and Escape ends it. Everything else works as usual.
    private func handlePicking(_ e: NSEvent, _ flags: NSEvent.ModifierFlags) -> Bool {
        switch Int(e.keyCode) {
        case kVK_Escape:
            state.endPicking()
        case kVK_Space where flags.isEmpty && state.query.isEmpty:
            if let item = selectedItem { state.togglePick(item, model) }
        case kVK_Return, kVK_ANSI_KeypadEnter:
            copyTogether()
        case kVK_Delete where flags == .command:
            model.deleteWithUndo(state.pickedItems(model))
            state.endPicking()
        case kVK_ANSI_A where flags == .command:
            state.pick(state.flat(model), model)
        default:
            return false
        }
        return true
    }

    private func move(_ delta: Int) {
        let stops = PanelState.stops(state.sections(model))
        guard !stops.isEmpty else { return }
        let i = stops.firstIndex { $0 == state.selection } ?? -1
        state.selection = stops[min(max(i + delta, 0), stops.count - 1)]
    }

    private func copy(_ item: ClipItem) {
        copy { [model] in model.copy(item) }
    }

    /// Runs one of the ways to copy, then gets out of the way.
    private func copy(_ run: () -> Void) {
        run()
        hide()
        pasteIfWanted()
    }

    /// The panel stays, so that the notice about what was copied can be read.
    private func copyTogether() {
        let items = state.pickedItems(model)
        guard items.contains(where: { $0.clip.clip.isText }) else { return }
        model.copyTogether(items)
        state.endPicking()
        if model.settings.pasteAfterChoosing {
            hide()
            pasteIfWanted()
        }
    }

    private func pasteIfWanted() {
        #if !APPSTORE // the Mac App Store build is sandboxed and cannot send ⌘V to another app
        // What is chosen for a list waits there for its turn.
        if model.settings.pasteAfterChoosing && !queue.isOpen && MacSystem.isAccessibilityTrusted {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.08) { MacSystem.pasteIntoFrontApp() }
        }
        #endif
    }
}

