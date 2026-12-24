import AppKit
import Carbon.HIToolbox
import NearclipKit
import Observation
import SwiftUI

/// The global shortcuts of the app: for the history, for "Paste in order" and for pinned items (DESIGN.md §9.1, §9.2).
@MainActor
@Observable
final class Shortcuts {
    enum Owner: Hashable {
        case history, queue
        /// A pinned item, by the id of its clip.
        case item(String)
    }

    enum Problem { case modifier, taken }

    /// How long the keys of an item wait when it disappears: its edit may not have arrived yet.
    private static let patience: Int64 = 7 * 86_400_000

    @ObservationIgnored private let model: AppModel
    @ObservationIgnored private let settings: AppSettings
    private let macSettings: MacSettings
    @ObservationIgnored private var hotKeys: [Owner: HotKey] = [:]
    @ObservationIgnored private var registered: [Owner: KeyCombination] = [:]
    @ObservationIgnored private var lastId: UInt32 = 0
    @ObservationIgnored var onPress: ((Owner) -> Void)?
    /// While keys are recorded nothing is registered: the keys would do their work instead of being recorded.
    @ObservationIgnored var isRecording = false { didSet { register() } }

    init(model: AppModel, settings: AppSettings, macSettings: MacSettings) {
        self.model = model
        self.settings = settings
        self.macSettings = macSettings
        observeChanges { [weak self] in
            guard let self else { return }
            self.follow(self.model.history)
            self.register()
        }
    }

    // MARK: Which keys

    func keys(of owner: Owner) -> KeyCombination? {
        switch owner {
        case .history: return KeyCombination(code: settings.hotKeyCode, modifiers: settings.hotKeyModifiers)
        case .queue: return macSettings.queueKeys
        case .item(let id): return macSettings.itemKeys.first { $0.clip == id }?.keys
        }
    }

    /// The keys of an item, whichever of its copies they belong to.
    func keys(of item: ClipItem) -> KeyCombination? {
        guard item.pinned, !macSettings.itemKeys.isEmpty else { return nil }
        return macSettings.itemKeys.first { item.ids.contains($0.clip) }?.keys
    }

    /// Nil takes the shortcut away. The history always has one.
    func set(_ keys: KeyCombination?, for owner: Owner) {
        switch owner {
        case .history:
            guard let keys else { return }
            settings.hotKeyCode = keys.code
            settings.hotKeyModifiers = keys.modifiers
        case .queue:
            macSettings.queueKeys = keys
        case .item(let id):
            // An item that disappeared gives its keys up when they are wanted again.
            macSettings.itemKeys.removeAll { $0.clip == id || $0.keys == keys }
            if let keys { macSettings.itemKeys.append(ItemKeys(clip: id, keys: keys)) }
        }
        register()
    }

    func set(_ keys: KeyCombination?, for item: ClipItem) {
        for id in item.ids where self.keys(of: .item(id)) != nil { set(nil, for: .item(id)) }
        if let keys, let id = pinnedId(item) { set(keys, for: .item(id)) }
    }

    /// The copy of an item that is pinned: it stays when the others go.
    private func pinnedId(_ item: ClipItem) -> String? {
        item.ids.first { id in model.history.contains { $0.id == id && $0.pinned } }
    }

    /// Why these keys cannot be used; nil when they can. Keys that another app shares with everybody look free.
    func problem(_ keys: KeyCombination, for owner: Owner) -> Problem? {
        guard keys.modifiers & (cmdKey | optionKey | controlKey) != 0 else { return .modifier }
        let here = [Owner.history, .queue] + macSettings.itemKeys.filter { $0.goneSince == nil }.map { .item($0.clip) }
        if here.contains(where: { $0 != owner && self.keys(of: $0) == keys }) { return .taken }
        return keys.isStandard || keys.isSystem || HotKey.isReserved(keys) ? .taken : nil
    }

    // MARK: Keeping up with the history

    /// Shortcuts stay for as long as their item is pinned, and follow a snippet that was edited (PROTOCOL.md §14.1).
    private func follow(_ history: [StoredClip]) {
        guard !macSettings.itemKeys.isEmpty else { return }
        let clips = Dictionary(history.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
        let now = nowMs()
        let kept = macSettings.itemKeys.compactMap { shortcut -> ItemKeys? in
            var shortcut = shortcut
            if let clip = clips[shortcut.clip] {
                shortcut.goneSince = nil
                return clip.pinned ? shortcut : nil
            }
            if let edited = history.first(where: { $0.clip.replaces == shortcut.clip }) {
                shortcut.clip = edited.id
                shortcut.goneSince = nil
                return shortcut
            }
            let since = shortcut.goneSince ?? now
            shortcut.goneSince = since
            return now - since < Self.patience ? shortcut : nil
        }
        if kept != macSettings.itemKeys { macSettings.itemKeys = kept }
    }

    private func register() {
        var wanted: [Owner: KeyCombination] = [:]
        if !isRecording {
            wanted[.history] = keys(of: .history)
            wanted[.queue] = keys(of: .queue)
            for item in macSettings.itemKeys where item.goneSince == nil { wanted[.item(item.clip)] = item.keys }
        }
        guard wanted != registered else { return }
        registered = wanted
        for key in hotKeys.values { key.unregister() }
        hotKeys = [:]
        for (owner, keys) in wanted {
            lastId += 1
            let key = HotKey(id: lastId)
            key.onPress = { [weak self] in self?.onPress?(owner) }
            if key.register(keys) { hotKeys[owner] = key }
        }
    }
}

/// The keys of a pinned item (DESIGN.md §9.2). They belong to this Mac and are not synced.
struct ItemKeys: Codable, Equatable {
    var clip: String
    var keys: KeyCombination
    /// Since when the item is not in the history any more (Unix ms).
    var goneSince: Int64?
}

/// Listens for the keys of a new shortcut in a window of the app.
@MainActor
@Observable
final class KeyRecorder {
    let owner: Shortcuts.Owner
    private(set) var isOn = false
    /// What was pressed last, and why it cannot be used.
    private(set) var keys: KeyCombination?
    private(set) var problem: Shortcuts.Problem?
    @ObservationIgnored private let shortcuts: Shortcuts
    @ObservationIgnored private var monitor: Any?

    init(_ owner: Shortcuts.Owner, _ shortcuts: Shortcuts) {
        self.owner = owner
        self.shortcuts = shortcuts
    }

    /// `pressed` gets every combination that can be used. A dialog passes `confirm` for Return instead, and Escape goes on to
    /// close it.
    func start(_ pressed: @escaping (KeyCombination) -> Void = { _ in }, confirm: (() -> Void)? = nil) {
        guard !isOn else { return }
        isOn = true
        (keys, problem) = (nil, nil)
        shortcuts.isRecording = true
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] e in
            guard let self else { return e }
            let keys = KeyCombination(code: Int(e.keyCode), modifiers: ShortcutFormat.carbonModifiers(from: e.modifierFlags))
            // Alone, these move around in the window.
            if keys.modifiers & ~shiftKey == 0, [kVK_Escape, kVK_Return, kVK_ANSI_KeypadEnter, kVK_Tab].contains(keys.code) {
                if keys.code == kVK_Escape { self.stop() } else if keys.code != kVK_Tab { confirm?() }
                return confirm == nil || keys.code == kVK_Return || keys.code == kVK_ANSI_KeypadEnter ? nil : e
            }
            self.keys = keys
            self.problem = self.shortcuts.problem(keys, for: self.owner)
            if self.problem == nil { pressed(keys) } else { NSSound.beep() }
            return nil
        }
    }

    func stop() {
        guard isOn else { return }
        isOn = false
        if let monitor { NSEvent.removeMonitor(monitor) }
        monitor = nil
        shortcuts.isRecording = false
    }

    var problemText: String? {
        switch problem {
        case .taken?: return String(localized: "These keys are already in use.")
        case .modifier?: return String(localized: "Use at least one of \("⌘ ⌃ ⌥").")
        case nil: return nil
        }
    }
}
