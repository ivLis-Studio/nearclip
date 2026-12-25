import AppKit
import Carbon.HIToolbox

/// A global shortcut via Carbon's RegisterEventHotKey (no Accessibility permission needed).
final class HotKey {
    private var ref: EventHotKeyRef?
    private let id: UInt32
    var onPress: (() -> Void)?

    private static var installed = false
    private static var registry: [UInt32: HotKey] = [:]

    init(id: UInt32) {
        self.id = id
        Self.installHandler()
    }

    @discardableResult
    func register(_ keys: KeyCombination) -> Bool {
        unregister()
        var hotKeyRef: EventHotKeyRef?
        let hkID = EventHotKeyID(signature: Self.signature, id: id)
        let status = RegisterEventHotKey(UInt32(keys.code), UInt32(keys.modifiers), hkID, GetApplicationEventTarget(), 0, &hotKeyRef)
        guard status == noErr, let hotKeyRef else { return false }
        ref = hotKeyRef
        Self.registry[id] = self
        return true
    }

    func unregister() {
        if let ref { UnregisterEventHotKey(ref) }
        ref = nil
        Self.registry[id] = nil
    }

    /// Whether another app has these keys for itself alone.
    static func isReserved(_ keys: KeyCombination) -> Bool {
        var ref: EventHotKeyRef?
        let status = RegisterEventHotKey(UInt32(keys.code), UInt32(keys.modifiers), EventHotKeyID(signature: signature, id: 0),
                                         GetApplicationEventTarget(), OptionBits(kEventHotKeyExclusive), &ref)
        if let ref { UnregisterEventHotKey(ref) }
        return status != noErr
    }

    private static let signature = OSType(0x4E43_4C50) // "NCLP"

    private static func installHandler() {
        guard !installed else { return }
        installed = true
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, _ -> OSStatus in
            var hk = EventHotKeyID()
            GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                              MemoryLayout<EventHotKeyID>.size, nil, &hk)
            let id = hk.id
            DispatchQueue.main.async { HotKey.registry[id]?.onPress?() }
            return noErr
        }, 1, &spec, nil, nil)
    }
}

/// Keys with their modifiers, in the values Carbon uses.
struct KeyCombination: Codable, Hashable {
    var code: Int
    var modifiers: Int

    /// ⌃⌘C (DESIGN.md §9.1).
    static let queueDefault = KeyCombination(code: kVK_ANSI_C, modifiers: controlKey | cmdKey)

    var text: String { ShortcutFormat.string(keyCode: code, modifiers: modifiers) }

    /// One of the shortcuts in System Settings that are turned on.
    var isSystem: Bool {
        var list: Unmanaged<CFArray>?
        guard CopySymbolicHotKeys(&list) == noErr, let all = list?.takeRetainedValue() as? [[String: Any]] else { return false }
        // The system also notes the fn key, which function and arrow keys bring along.
        let known = cmdKey | shiftKey | optionKey | controlKey
        return all.contains {
            $0[kHISymbolicHotKeyEnabled] as? Bool == true && $0[kHISymbolicHotKeyCode] as? Int == code
                && ($0[kHISymbolicHotKeyModifiers] as? Int ?? 0) & known == modifiers
        }
    }

    /// A command that nearly every app has: as a global shortcut it would no longer reach any of them.
    var isStandard: Bool {
        let letters = [kVK_ANSI_A, kVK_ANSI_C, kVK_ANSI_F, kVK_ANSI_H, kVK_ANSI_M, kVK_ANSI_N, kVK_ANSI_O, kVK_ANSI_P, kVK_ANSI_Q, kVK_ANSI_S,
                       kVK_ANSI_T, kVK_ANSI_V, kVK_ANSI_W, kVK_ANSI_X, kVK_ANSI_Z, kVK_ANSI_Comma]
        return modifiers == cmdKey && letters.contains(code) || modifiers == cmdKey | shiftKey && code == kVK_ANSI_Z
    }
}

extension NSMenuItem {
    /// Shows a global shortcut next to the title.
    func show(_ keys: KeyCombination) {
        let name = ShortcutFormat.keyName(keys.code)
        guard name.count == 1 else { return }
        keyEquivalent = name.lowercased()
        keyEquivalentModifierMask = ShortcutFormat.flags(from: keys.modifiers)
    }
}

enum ShortcutFormat {
    static func carbonModifiers(from flags: NSEvent.ModifierFlags) -> Int {
        var m = 0
        if flags.contains(.command) { m |= cmdKey }
        if flags.contains(.option) { m |= optionKey }
        if flags.contains(.control) { m |= controlKey }
        if flags.contains(.shift) { m |= shiftKey }
        return m
    }

    static func flags(from modifiers: Int) -> NSEvent.ModifierFlags {
        var f: NSEvent.ModifierFlags = []
        if modifiers & cmdKey != 0 { f.insert(.command) }
        if modifiers & optionKey != 0 { f.insert(.option) }
        if modifiers & controlKey != 0 { f.insert(.control) }
        if modifiers & shiftKey != 0 { f.insert(.shift) }
        return f
    }

    static func string(keyCode: Int, modifiers: Int) -> String {
        var s = ""
        if modifiers & controlKey != 0 { s += "⌃" }
        if modifiers & optionKey != 0 { s += "⌥" }
        if modifiers & shiftKey != 0 { s += "⇧" }
        if modifiers & cmdKey != 0 { s += "⌘" }
        return s + keyName(keyCode)
    }

    static func keyName(_ code: Int) -> String {
        let special: [Int: String] = [
            kVK_Space: "Space", kVK_Return: "↩", kVK_Tab: "⇥", kVK_Delete: "⌫", kVK_Escape: "⎋",
            kVK_LeftArrow: "←", kVK_RightArrow: "→", kVK_UpArrow: "↑", kVK_DownArrow: "↓",
            kVK_F1: "F1", kVK_F2: "F2", kVK_F3: "F3", kVK_F4: "F4", kVK_F5: "F5", kVK_F6: "F6",
            kVK_F7: "F7", kVK_F8: "F8", kVK_F9: "F9", kVK_F10: "F10", kVK_F11: "F11", kVK_F12: "F12",
        ]
        if let s = special[code] { return s }
        let letters: [Int: String] = [
            kVK_ANSI_A: "A", kVK_ANSI_B: "B", kVK_ANSI_C: "C", kVK_ANSI_D: "D", kVK_ANSI_E: "E", kVK_ANSI_F: "F",
            kVK_ANSI_G: "G", kVK_ANSI_H: "H", kVK_ANSI_I: "I", kVK_ANSI_J: "J", kVK_ANSI_K: "K", kVK_ANSI_L: "L",
            kVK_ANSI_M: "M", kVK_ANSI_N: "N", kVK_ANSI_O: "O", kVK_ANSI_P: "P", kVK_ANSI_Q: "Q", kVK_ANSI_R: "R",
            kVK_ANSI_S: "S", kVK_ANSI_T: "T", kVK_ANSI_U: "U", kVK_ANSI_V: "V", kVK_ANSI_W: "W", kVK_ANSI_X: "X",
            kVK_ANSI_Y: "Y", kVK_ANSI_Z: "Z", kVK_ANSI_0: "0", kVK_ANSI_1: "1", kVK_ANSI_2: "2", kVK_ANSI_3: "3",
            kVK_ANSI_4: "4", kVK_ANSI_5: "5", kVK_ANSI_6: "6", kVK_ANSI_7: "7", kVK_ANSI_8: "8", kVK_ANSI_9: "9",
            kVK_ANSI_Period: ".", kVK_ANSI_Comma: ",", kVK_ANSI_Slash: "/", kVK_ANSI_Semicolon: ";",
            kVK_ANSI_Quote: "'", kVK_ANSI_LeftBracket: "[", kVK_ANSI_RightBracket: "]", kVK_ANSI_Backslash: "\\",
            kVK_ANSI_Minus: "-", kVK_ANSI_Equal: "=", kVK_ANSI_Grave: "\u{60}",
        ]
        return letters[code] ?? "#\(code)"
    }
}

