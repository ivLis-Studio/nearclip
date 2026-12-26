import AppKit
import Carbon.HIToolbox
import NearclipKit
import SwiftUI

/// Takes the keys without making Nearclip the active app, so that the user stays where they were.
final class HistoryPanel: NSPanel {
    /// Not any more once it has given them back and only shows for a moment what was chosen.
    var takesKeys = true
    override var canBecomeKey: Bool { takesKeys }
    override var canBecomeMain: Bool { false }

    static func make() -> HistoryPanel {
        let p = HistoryPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = false
        p.isMovable = false
        p.level = .floating
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        return p
    }
}

/// The windows of the history: the popup, and the row of cards along the bottom of the screen (DESIGN.md §10.4). Only one of them is up.
@MainActor
final class HistoryPanelController {
    private let model: AppModel
    private let windows: WindowManager
    private let queue: PasteQueueController
    private let settings: MacSettings
    let state = PanelState()
    private let popup = HistoryPanel.make()
    /// Made when it is needed for the first time, with the view that slides in it.
    private lazy var bar = makeBar()
    private var panel: HistoryPanel { state.isBar ? bar.panel : popup }
    /// Takes the keys for an instant, see `giveKeysBack`.
    private let relay = HistoryPanel.make()
    private var actions: PanelActions!
    private let shortcuts: Shortcuts
    /// "View larger" (DESIGN.md §9.3).
    private(set) var large: LargeViewController!
    private var eventMonitor: Any?
    private var dropWait: Timer?
    private var leaving: DispatchWorkItem?
    /// The keys of the shortcut since it opened the window, until they are up, and how often they were found up (DESIGN.md §12.5).
    private var hold: (keys: KeyCombination, timer: Timer, looks: Int)?
    private var dragWatch: Timer?
    /// Something was chosen. The window only shows that for a moment, and the app in front has the keys already.
    private var isDone = false
    /// The row of cards made room for one that is being dragged to another app.
    private var isAside = false
    static let size = NSSize(width: 380, height: 540)

    init(model: AppModel, windows: WindowManager, queue: PasteQueueController, shortcuts: Shortcuts, settings: MacSettings) {
        self.model = model
        self.windows = windows
        self.queue = queue
        self.shortcuts = shortcuts
        self.settings = settings
        actions = PanelActions(
            menu: ClipMenuActions(
                copy: { [weak self] item in self?.take(item, pasting: false) },
                paste: MacSystem.offersPaste ? { [weak self] item in self?.take(item, pasting: true) } : nil,
                pastesAsRule: { [model] in MacSystem.offersPaste && model.settings.pasteAfterChoosing },
                copyOther: { [weak self] item, run in
                    guard let self else { return }
                    self.take(item, pasting: self.pastesAsRule, run)
                },
                edit: { [weak self] item in self?.state.snippetEditor = .edit(item) },
                showQR: { [weak self] item in self?.state.qrText = self?.model.qrText(item) },
                select: { [weak self] item in
                    guard let self else { return }
                    self.state.togglePick(item, self.model)
                },
                open: { NSWorkspace.shared.open($0) },
                addEvent: { CalendarFile.open($0) },
                viewLarge: { [weak self] item in self?.large.show(item) },
                newFolder: { [weak self] items in self?.state.naming = .new(items) },
                editKeywords: { [weak self] item in self?.editKeywords(of: item) },
                showAround: { [weak self] in
                    guard let self, self.state.isNarrowed(self.model), self.state.picked == nil else { return nil }
                    return { item in
                        self.large.close()
                        self.state.showAround(item, self.model)
                    }
                },
                split: { [weak self] item in self?.step(); self?.queue.start(splitting: item) }),
            choose: { [weak self] item, other in self?.choose(item, other: other) },
            copyTogether: { [weak self] in self?.copyTogether() },
            pasteInOrder: { [weak self] items in self?.step(); self?.queue.start(items) },
            toggleQueue: { [weak self] in self?.step(); self?.queue.toggle() },
            fill: { [weak self] draft in self?.hide(); self?.windows.showRule(draft) },
            addDevice: { [weak self] in self?.hide(); self?.windows.showAddDevice() },
            transfers: { [weak self] in self?.hide(); self?.windows.showTransfers() },
            settings: { [weak self] page in self?.hide(); self?.windows.showSettings(page) },
            close: { [weak self] in self?.hide() },
            endDrag: { [weak self] taken in self?.endDrag(taken: taken) },
            closeKeywords: { [weak self] in self?.endKeywords() })
        popup.hasShadow = true
        popup.animationBehavior = .utilityWindow
        popup.contentView = Self.surface(for: NSHostingView(rootView: HistoryView(model: model, state: state, queue: queue, shortcuts: shortcuts, settings: settings, actions: actions)), cornerRadius: 18)
        relay.alphaValue = 0
        relay.ignoresMouseEvents = true
        large = LargeViewController(model: model, state: state, actions: actions)
        large.onSelect = { [weak self] item in self?.state.selection = item.id }
        large.onClose = { [weak self] in
            guard let self, self.state.isUp, !self.isDone, !self.model.unlocking else { return }
            self.panel.makeKey()
        }
        large.area = { [weak self] in self?.areaAboveBar }
        if settings.look == .bar { _ = bar }
        NotificationCenter.default.addObserver(forName: NSWindow.didResignKeyNotification, object: nil, queue: .main) { [weak self] note in
            MainActor.assumeIsolated { self?.lostKeys(note.object as? NSWindow) }
        }
        // The search does not wait until a syllable is finished.
        NotificationCenter.default.addObserver(forName: NSText.didChangeNotification, object: nil, queue: nil) { [weak self] note in
            MainActor.assumeIsolated {
                guard let self, self.state.isUp, let editor = note.object as? NSTextView, editor === self.panel.firstResponder,
                      (editor.delegate as? NSTextField)?.hint == HistoryView.searchHint else { return }
                self.state.typed = editor.string
            }
        }
        // The App lock prompt takes the focus; the panel gets it back when the prompt is gone.
        observeChanges { [weak self] in
            guard let self else { return }
            let prompting = self.model.unlocking
            _ = self.model.locked
            if !prompting && self.state.isUp && !self.isDone && !self.panel.isKeyWindow { self.panel.makeKey() }
        }
        observeChanges { [weak self] in
            guard let self else { return }
            _ = (self.state.focusToken, self.state.keywords?.id, self.model.locked)
            if self.state.isUp { self.putCursor() }
        }
        // While it stays, a click on an item leaves the keys with the app in front, so that pasting there goes on without a detour. Only a field takes them.
        observeChanges { [weak self] in
            guard let self else { return }
            let stays = self.state.staysOpen
            self.popup.isMovable = stays
            for panel in [self.popup] + (self.settings.look == .bar ? [self.bar.panel] : []) { panel.becomesKeyOnlyIfNeeded = stays }
        }
        observeChanges { [weak self] in if self?.state.dragged != nil { self?.followDrag() } }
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

    // MARK: Coming and going

    var isVisible: Bool { state.isUp }

    /// The shortcut. Pressed again while its other keys are still down, it goes to the next item (DESIGN.md §12.5).
    func pressed(_ keys: KeyCombination) {
        guard hold == nil else { return browse(1) }
        toggle(anchor: nil)
        if state.isUp { startHold(keys) }
    }

    /// A window that stays without having the keys gets them back first (DESIGN.md §11.6).
    func toggle(anchor: NSView?) {
        guard state.isUp else { return show(anchor: anchor) }
        guard state.staysOpen, !hasKeys else { return hide() }
        panel.takesKeys = true
        panel.makeKeyAndOrderFront(nil)
        state.focusToken += 1
    }

    func show(anchor: NSView?) {
        let wasUp = state.isUp
        leaving?.cancel()
        leaving = nil
        if (settings.look == .bar) != state.isBar {
            panel.orderOut(nil)
            state.isBar = settings.look == .bar
        }
        (isDone, isAside) = (false, false)
        state.reset()
        state.openToken += 1
        state.isUp = true
        state.selectFirst(model)
        panel.takesKeys = true
        panel.hideInCapture(model.settings)
        if state.isBar { placeBar() } else { placePopup(anchor) }
        if !wasUp { model.noteShown() }
        if state.isBar && !wasUp { slide(in: true) }
        panel.makeKeyAndOrderFront(nil)
        state.focusToken += 1
        installEventMonitor()
    }

    func hide() {
        dropWait?.invalidate()
        dropWait = nil
        endHold()
        guard state.isUp else { return }
        // What is still in the field counts too.
        state.keywords?.add()
        state.isUp = false
        model.noteHidden()
        removeEventMonitor()
        guard state.isBar, !isAside else { return leave() }
        giveKeysBack()
        slide(in: false)
        let work = DispatchWorkItem { [weak self] in self?.leave() }
        leaving = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2, execute: work)
    }

    /// The window is gone. Until then it looks as it did.
    private func leave() {
        leaving = nil
        panel.orderOut(nil)
        if state.isBar { bar.content.layer?.removeAnimation(forKey: "slide") }
        state.reset()
        model.scope = HistoryScope()
    }

    /// The app in front has the keys while this window is still there: whoever types on or pastes right away does so there. Only a window that goes
    /// gives its keys back, so an invisible one takes them over and goes.
    private func giveKeysBack() {
        guard panel.isKeyWindow else { return }
        panel.takesKeys = false
        relay.setFrame(NSRect(origin: panel.frame.origin, size: NSSize(width: 1, height: 1)), display: false)
        relay.makeKeyAndOrderFront(nil)
        relay.orderOut(nil)
        guard state.staysOpen else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { [weak self] in self?.panel.takesKeys = true }
    }

    /// Out of the way for something else, unless it is to stay.
    private func step() { if state.staysOpen { giveKeysBack() } else { hide() } }

    /// The history closes when the user turns to something else.
    private func lostKeys(_ window: NSWindow?) {
        // The Touch ID or password prompt of App lock takes the focus for a moment.
        guard state.isUp, !isDone, !model.unlocking, !state.staysOpen else { return }
        // A drag may be starting in another app: stay until the button is up, so it can be dropped here (DESIGN.md §7.1).
        if NSEvent.pressedMouseButtons & 1 != 0 || state.dragged != nil {
            dropWait?.invalidate()
            dropWait = Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { [weak self] timer in
                MainActor.assumeIsolated {
                    guard let self, NSEvent.pressedMouseButtons & 1 == 0, self.state.dragged == nil else { return }
                    timer.invalidate()
                    self.dropWait = nil
                    if !self.hasKeys, !self.isDone, !self.state.staysOpen { self.hide() }
                }
            }
            return
        }
        // The window that gets the keys has them a moment later. The list may have to wait until its calendar has faded out.
        let wait = window?.parent === panel ? 0.5 : 0
        DispatchQueue.main.asyncAfter(deadline: .now() + wait) { [weak self] in
            if let self, !self.hasKeys, !self.isDone, !self.model.unlocking, !self.state.staysOpen { self.hide() }
        }
    }

    /// The list stays behind the large view, which shows its items, and behind the calendar of its filters.
    private var hasKeys: Bool { panel.isKeyWindow || large.isKey || panel.childWindows?.contains { $0.isKeyWindow } == true }

    // MARK: Places

    private func placePopup(_ anchor: NSView?) {
        let size = Self.size
        // The status item can be hidden (notch, menu bar managers); then fall back to a centred panel.
        if let anchor, let win = anchor.window, win.isVisible, win.occlusionState.contains(.visible),
           let screen = win.screen, win.frame.width > 0, NSIntersectsRect(win.frame, screen.frame) {
            let r = win.convertToScreen(anchor.convert(anchor.bounds, to: nil))
            let vf = screen.visibleFrame
            let x = min(max(r.midX - size.width / 2, vf.minX + 8), vf.maxX - size.width - 8)
            let y = max(min(r.minY, vf.maxY) - size.height - 6, vf.minY + 8)
            popup.setFrame(NSRect(x: x, y: y, width: size.width, height: size.height), display: false)
        } else {
            guard let vf = Self.screen?.visibleFrame else { return }
            var y = vf.minY + vf.height * 0.6 - size.height / 2
            y = min(max(y, vf.minY + 8), vf.maxY - size.height - 8)
            popup.setFrame(NSRect(x: vf.midX - size.width / 2, y: y, width: size.width, height: size.height), display: false)
        }
    }

    /// The one the pointer is on.
    private static var screen: NSScreen? {
        let mouse = NSEvent.mouseLocation
        return NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main
    }

    /// Over the whole width of the screen, above the Dock. The window is higher than what shows of it: there is room for the shadow, for making
    /// the cards larger, and for the dialogs.
    private func placeBar() {
        guard let frame = Self.screen?.frame else { return }
        bar.panel.setFrame(NSRect(x: frame.minX, y: frame.minY, width: frame.width, height: min(HistoryBar.room, frame.height)), display: true)
    }

    /// Nothing while the row of cards is not open.
    var areaAboveBar: NSRect? {
        guard state.isUp, state.isBar, let area = bar.panel.screen?.visibleFrame else { return nil }
        let top = bar.panel.frame.minY + HistoryBar.height(settings) + 12
        return NSRect(x: area.minX, y: top, width: area.width, height: max(area.maxY - top, 300))
    }

    private func makeBar() -> (panel: HistoryPanel, content: NSView) {
        let panel = HistoryPanel.make(), window = NSView()
        let content = NSHostingView(rootView: HistoryBar(model: model, state: state, queue: queue, shortcuts: shortcuts, settings: settings, actions: actions))
        panel.level = .statusBar
        panel.animationBehavior = .none
        content.sizingOptions = []
        // It moves within its window, so that nothing of it shows on a screen that is below this one.
        window.wantsLayer = true
        content.wantsLayer = true
        content.autoresizingMask = [.width, .height]
        window.addSubview(content)
        panel.contentView = window
        content.frame = window.bounds
        return (panel, content)
    }

    /// The system draws this by itself, so it goes evenly even while the cards are still being made. With "Reduce motion" the row fades.
    private func slide(in isIn: Bool) {
        guard let layer = bar.content.layer else { return }
        let isStill = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let key = isStill ? "opacity" : "transform.translation.y"
        let below = -HistoryBar.height(settings) - 60, away: CGFloat = isStill ? 0 : below, here: CGFloat = isStill ? 1 : 0
        let isMoving = layer.animation(forKey: "slide") != nil
        let animation = CABasicAnimation(keyPath: key)
        animation.fromValue = isMoving ? layer.presentation()?.value(forKeyPath: key) ?? here : isIn ? away : here
        animation.toValue = isIn ? here : away
        animation.duration = isIn ? 0.34 : 0.18
        animation.timingFunction = isIn ? CAMediaTimingFunction(controlPoints: 0.16, 1, 0.3, 1) : CAMediaTimingFunction(name: .easeIn)
        animation.fillMode = .both
        // It stays away until its window is.
        animation.isRemovedOnCompletion = isIn
        layer.add(animation, forKey: "slide")
    }

    // MARK: Keyboard and wheel

    private func installEventMonitor() {
        guard eventMonitor == nil else { return }
        eventMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .scrollWheel]) { [weak self] event in
            // The calendar of the filters has keys of its own.
            guard let self, event.window === self.panel else { return event }
            return (event.type == .keyDown ? self.handle(event) : self.turn(event)) ? nil : event
        }
    }

    private func removeEventMonitor() {
        if let m = eventMonitor { NSEvent.removeMonitor(m) }
        eventMonitor = nil
    }

    /// The wheel of a mouse only knows up and down. A trackpad moves the cards and the folders sideways by itself.
    private func turn(_ e: NSEvent) -> Bool {
        guard !state.hasDialog, e.phase.isEmpty, e.momentumPhase.isEmpty, abs(e.scrollingDeltaY) > abs(e.scrollingDeltaX) else { return false }
        let turned = -e.scrollingDeltaY * (e.hasPreciseScrollingDeltas ? 1 : 46), folders = state.folderLine
        if state.isBar ? e.locationInWindow.y > HistoryBar.height(settings) - HistoryBar.upperLine : folders.contains(e.locationInWindow), folders.end > 0 {
            folders.move(to: min(max(folders.offset + turned, 0), folders.end))
            return true
        }
        if state.isBar { state.wheel += turned }
        return state.isBar
    }

    /// True when nobody else is to get the key.
    private func handle(_ e: NSEvent) -> Bool {
        let flags = e.modifierFlags.intersection([.command, .option, .control, .shift])
        #if DEBUG
        if ProcessInfo.processInfo.environment["NC_DEBUG_KEYS"] != nil {
            FileHandle.standardError.write(Data("key \(e.keyCode) flags \(flags.rawValue) query '\(state.typed)'\n".utf8))
        }
        #endif
        // While locked only Escape works; dialogs keep their own keys.
        if model.locked || state.hasDialog {
            endHold()
            guard Int(e.keyCode) == kVK_Escape else { return false }
            if state.hasDialog { state.closeDialog() } else { hide() }
            return true
        }
        if state.qrText != nil {
            guard Int(e.keyCode) == kVK_Escape else { return !flags.contains(.command) }
            state.qrText = nil
            return true
        }
        if hold != nil, let by = steps(e, flags) {
            if by != 0 { browse(by) }
            return true
        }
        if isOnControl, [kVK_Space, kVK_Return, kVK_ANSI_KeypadEnter].contains(Int(e.keyCode)) { return false }
        guard finishSyllable(before: Int(e.keyCode)) else { return false }
        if let draft = state.keywords { return handle(e, flags, draft) }
        if let folder = state.selectedFolder(model), handle(e, flags, folder: folder) { return true }
        if state.picked != nil, handlePicking(e, flags) { return true }
        let wasBrowsing = state.isBrowsing
        state.isBrowsing = false
        switch Int(e.keyCode) {
        case kVK_LeftArrow where flags == .command: state.changePlace(-1, model); return true
        case kVK_RightArrow where flags == .command: state.changePlace(1, model); return true
        case kVK_DownArrow where !state.isBar, kVK_RightArrow where state.isBar && flags.isEmpty: move(1); state.isBrowsing = true; return true
        case kVK_UpArrow where !state.isBar, kVK_LeftArrow where state.isBar && flags.isEmpty: move(-1); state.isBrowsing = true; return true
        case kVK_LeftArrow where !state.isBar && flags.isEmpty && state.typed.isEmpty:
            return state.selectFolder(ofSelectedIn: model)
        case kVK_Return, kVK_ANSI_KeypadEnter:
            // ⇧↩ leaves out the formats (DESIGN.md §8.1), ⌥↩ does the other one of copying and pasting (§10.5).
            if let item = selectedItem { choose(item, other: flags.contains(.option), plain: flags.contains(.shift)) }
            return true
        case kVK_Escape:
            if state.around != nil { state.endAround(model) } else if !state.typed.isEmpty { state.query = "" } else { hide() }
            return true
        case kVK_Space where flags.isEmpty && (state.typed.isEmpty || wasBrowsing):
            state.isBrowsing = wasBrowsing
            if let item = selectedItem { large.show(item) }
            return true
        case kVK_Delete where flags == .command:
            if let item = selectedItem { model.deleteWithUndo([item]) }
            return true
        default:
            break
        }
        guard flags.contains(.command), let ch = e.commandKey else { return false }
        if let n = Int(ch), (1...9).contains(n), flags.subtracting(.option) == .command {
            let flat = settled
            if n - 1 < flat.count { choose(flat[n - 1], other: flags.contains(.option)) }
            return true
        }
        guard flags == .command else { return false }
        switch ch {
        case "p":
            if let item = selectedItem { model.togglePin(item) }
            return true
        case "k":
            if let item = selectedItem { editKeywords(of: item) }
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

    /// Korean that is still being put together stays as it is when a key does something here. Other input methods need these keys for
    /// themselves, to choose what was meant: false.
    private func finishSyllable(before key: Int) -> Bool {
        guard let editor = panel.firstResponder as? NSTextView, editor.hasMarkedText() else { return true }
        let marked = (editor.string as NSString).substring(with: editor.markedRange())
        guard marked.unicodeScalars.allSatisfy({ (0x1100...0x11FF).contains($0.value) || (0x3130...0x318F).contains($0.value) || (0xAC00...0xD7A3).contains($0.value) }) else { return false }
        if [kVK_Return, kVK_ANSI_KeypadEnter, kVK_LeftArrow, kVK_RightArrow, kVK_UpArrow, kVK_DownArrow, kVK_Escape].contains(key) {
            editor.finishSyllable()
        }
        return true
    }

    private var selectedItem: ClipItem? {
        let flat = settled
        return flat.first { $0.id == state.selection } ?? (state.selectedFolder(model) == nil ? flat.first : nil)
    }

    /// The list for what has been typed by now. A long search is waited for before something is taken from it.
    private var settled: [ClipItem] {
        let flat = state.flat(model)
        guard model.finder.settle() else { return flat }
        if !state.isBrowsing { state.selectFirst(model) }
        return state.flat(model)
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
        case kVK_Space where flags.isEmpty && state.typed.isEmpty:
            if let item = selectedItem { state.togglePick(item, model) }
        case kVK_Return, kVK_ANSI_KeypadEnter:
            copyTogether(other: flags.contains(.option))
        case kVK_Delete where flags == .command:
            model.deleteWithUndo(state.pickedItems(model))
            state.endPicking()
        case kVK_ANSI_A where flags == .command:
            state.pick(state.all(model), model)
        default:
            return false
        }
        return true
    }

    private func move(_ delta: Int) {
        var shown = state.shown(model)
        let i = shown.stops.firstIndex { $0 == state.selection } ?? -1
        // The next ones are made before they are needed.
        if shown.hasMore, i + delta + 20 > shown.stops.count {
            state.makeMore()
            shown = state.shown(model)
        }
        let stops = shown.stops
        guard !stops.isEmpty else { return }
        state.selection = stops[min(max(i + delta, 0), stops.count - 1)]
    }

    // MARK: Choosing with the keys held (DESIGN.md §12.5)

    /// How far this key goes while the ones of the shortcut are down: ⇧ goes back, and so do two of the arrows.
    private func steps(_ e: NSEvent, _ flags: NSEvent.ModifierFlags) -> Int? {
        switch Int(e.keyCode) {
        case hold?.keys.code: return e.isARepeat ? 0 : flags.contains(.shift) ? -1 : 1
        case kVK_DownArrow, kVK_RightArrow: return 1
        case kVK_UpArrow, kVK_LeftArrow: return -1
        default: return nil
        }
    }

    /// The next item, or the one before. From now on letting go chooses.
    private func browse(_ by: Int) {
        guard state.isUp, !isDone, !model.locked, !state.hasDialog, state.qrText == nil, state.keywords == nil, state.picked == nil else { return }
        move(by)
        state.isBrowsing = true
        state.willChoose = selectedItem != nil
    }

    /// Looks at the keys many times a second. A window that is only being made does not get every event.
    private func startHold(_ keys: KeyCombination) {
        let timer = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.lookAtHold() } }
        RunLoop.main.add(timer, forMode: .common)
        hold = (keys, timer, 0)
    }

    private func lookAtHold() {
        guard let hold else { return }
        // The mouse chooses by itself.
        guard NSEvent.pressedMouseButtons == 0 else { return endHold() }
        self.hold?.looks = NSEvent.modifierFlags.isSuperset(of: ShortcutFormat.flags(from: hold.keys.modifiers)) ? 0 : hold.looks + 1
        // Somebody quick has let go before the window was there, and the second press is still on its way.
        guard let looks = self.hold?.looks, looks > (state.willChoose ? 0 : 3) else { return }
        let item = state.willChoose ? selectedItem : nil
        // Whoever only opened the window goes on in it as always.
        endHold()
        if let item { choose(item, other: false) }
    }

    private func endHold() {
        hold?.timer.invalidate()
        hold = nil
        if state.willChoose { state.willChoose = false }
    }

    // MARK: Keywords (DESIGN.md §10.1)

    private func editKeywords(of item: ClipItem) {
        guard item.clip.clip.isPinnable else { return }
        state.selection = item.id
        state.keywords = KeywordDraft(item, in: model)
    }

    /// Return adds what was typed, and in an empty field it ends the editor like Escape. What is still in the field counts too.
    private func handle(_ e: NSEvent, _ flags: NSEvent.ModifierFlags, _ draft: KeywordDraft) -> Bool {
        let isEmpty = (panel.firstResponder as? NSTextView)?.string.isEmpty ?? draft.text.isEmpty
        switch Int(e.keyCode) {
        case kVK_Return, kVK_ANSI_KeypadEnter:
            guard !draft.isEmpty else {
                endKeywords()
                break
            }
            draft.add()
            // SwiftUI empties the field a moment later. Whoever types on quickly would do so behind the old word.
            (panel.firstResponder as? NSTextView)?.string = ""
        case kVK_Escape:
            endKeywords()
        case kVK_Delete where flags.isEmpty && isEmpty:
            // Held down, it only empties the field.
            if !e.isARepeat, let last = draft.words.last { draft.remove(last) }
        default:
            guard flags == .command, e.commandKey == "k" else { return false }
            endKeywords()
        }
        return true
    }

    private func endKeywords() {
        state.keywords?.add()
        state.keywords = nil
        state.focusToken += 1
    }

    /// Into the search field, or into the one for keywords while that is there. SwiftUI leaves the cursor out when it believes that it is there
    /// already, as after a click on a card, so this looks at the window itself.
    private func putCursor(patience: Int = 12) {
        guard !model.locked, !state.hasDialog else { return }
        let hints = state.keywords.map { [KeywordEditor.hint, $0.fullNote] } ?? [HistoryView.searchHint]
        func field(in view: NSView) -> NSTextField? {
            if let field = view as? NSTextField, field.isEditable, hints.contains(field.hint) { return field }
            return view.subviews.lazy.compactMap(field).first
        }
        if let field = panel.contentView.flatMap(field) {
            if field.currentEditor() == nil || field.currentEditor() !== panel.firstResponder { panel.makeFirstResponder(field) }
        } else if patience > 0 {
            // It is only being made.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.015) { [weak self] in if self?.state.isUp == true { self?.putCursor(patience: patience - 1) } }
        }
    }

    // MARK: Copying and pasting (DESIGN.md §10.5)

    private var pastesAsRule: Bool { MacSystem.offersPaste && model.settings.pasteAfterChoosing }

    private func choose(_ item: ClipItem, other: Bool, plain: Bool = false) {
        take(item, pasting: MacSystem.offersPaste && pastesAsRule != other) { [model] in if plain && item.clip.hasFormats { model.copyPlain(item) } else { model.copy(item) } }
    }

    private func take(_ item: ClipItem, pasting: Bool) { take(item, pasting: pasting) { [model] in model.copy(item) } }

    /// Runs one of the ways to copy, then gets out of the way.
    private func take(_ item: ClipItem, pasting: Bool, _ copy: () -> Void) {
        guard !isDone else { return }
        copy()
        // What is chosen for a list waits there for its turn.
        guard !queue.isOpen else { return state.staysOpen ? say(on: item, nil) : hide() }
        if pasting, MacSystem.canPaste { return paste() }
        say(on: item, pasting ? String(localized: "Copied. Press \("⌘V") to paste.") + " " + String(localized: "To paste right away, allow it in Settings.") : nil)
    }

    private func paste() {
        step()
        // The app in front has the keys again by then. Those of the shortcut may still be on their way up.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.08) { MacSystem.pasteIntoFrontAppWhenReleased {} }
    }

    /// The item says that it was copied, while the app in front has the keys already. Then the window goes.
    private func say(on item: ClipItem, _ detail: String?) {
        guard state.isUp else { return }
        isDone = true
        withAnimation(.snappy(duration: 0.16)) { state.said = PanelState.Said(id: item.id, detail: detail) }
        giveKeysBack()
        DispatchQueue.main.asyncAfter(deadline: .now() + (detail == nil ? 0.45 : 2)) { [weak self] in
            guard let self, self.isDone else { return }
            guard self.state.staysOpen else { return self.hide() }
            self.isDone = false
            withAnimation(.easeOut(duration: 0.2)) { self.state.said = nil }
        }
    }

    /// The panel stays when nothing is pasted, so that the notice about what was copied can be read.
    private func copyTogether(other: Bool = false) {
        let items = state.pickedItems(model)
        guard items.contains(where: { $0.clip.clip.isText }) else { return }
        model.copyTogether(items)
        state.endPicking()
        if MacSystem.canPaste, pastesAsRule != other, !queue.isOpen { paste() }
    }

    // MARK: Dragging a card to another app (DESIGN.md §10.4)

    /// A card that leaves the row is on its way to another app. The place for it may be under this window, like the text field of a chat at the lower
    /// edge of the screen, so the window goes out of the way. The popup stays where it is.
    private func followDrag() {
        guard dragWatch == nil, state.isUp else { return }
        let timer = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] timer in
            MainActor.assumeIsolated {
                guard let self else { return timer.invalidate() }
                let isHeld = NSEvent.pressedMouseButtons & 1 != 0
                if isHeld, self.state.isBar, !self.isAside, self.state.dragged != nil, !self.barPlace.insetBy(dx: -26, dy: -26).contains(NSEvent.mouseLocation) { self.stepAside() }
                guard !isHeld else { return }
                timer.invalidate()
                self.dragWatch = nil
                // Before macOS 26 nobody says how it ended.
                DispatchQueue.main.asyncAfter(deadline: .now() + (self.state.isBar ? 1.2 : 0.3)) { if self.dragWatch == nil, self.state.dragged != nil || self.isAside { self.endDrag(taken: nil) } }
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) { self.takeKeysAgain() }
            }
        }
        // Also while the system is busy with the drag.
        RunLoop.main.add(timer, forMode: .common)
        dragWatch = timer
    }

    /// What can be seen of the window.
    private var barPlace: NSRect {
        let frame = bar.panel.frame
        return NSRect(x: frame.minX, y: frame.minY, width: frame.width, height: HistoryBar.height(settings))
    }

    private func stepAside() {
        isAside = true
        large.close()
        slide(in: false)
    }

    /// Before macOS 26 the app in front has the keys after a drag, while this window still counts as the one that has them, so that not even a click brings them back.
    private func takeKeysAgain() {
        if #available(macOS 26.0, *) { return }
        guard dragWatch == nil, state.isUp, !isAside, panel.isKeyWindow else { return }
        giveKeysBack()
        panel.takesKeys = true
        panel.makeKeyAndOrderFront(nil)
    }

    /// Taken by another app, the card has been pasted and the window is done. Otherwise it comes back.
    private func endDrag(taken: Bool?) {
        state.dragged = nil
        guard isAside else { return lostKeys(nil) }
        if taken ?? true, !state.staysOpen { return hide() }
        isAside = false
        slide(in: true)
        if state.isUp, !state.staysOpen { bar.panel.makeKey() }
    }
}

