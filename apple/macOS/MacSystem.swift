import AppKit
import ApplicationServices
import Carbon.HIToolbox
import IOKit.ps
import NearclipKit
import ServiceManagement

enum MacSystem {
    static var computerName: String { Host.current().localizedName ?? "Mac" }

    static var appVersion: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "1.0"
    }

    static var hardwareModel: String {
        var size = 0
        sysctlbyname("hw.model", nil, &size, nil, 0)
        var buf = [CChar](repeating: 0, count: max(size, 1))
        sysctlbyname("hw.model", &buf, &size, nil, 0)
        return buf.withUnsafeBufferPointer { String(cString: $0.baseAddress!) }
    }

    static var hasInternalBattery: Bool { battery != nil }

    /// Level and charging state of the built-in battery; nil on a Mac without one.
    static var battery: BatteryStatus? {
        guard let info = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(),
              let list = IOPSCopyPowerSourcesList(info)?.takeRetainedValue() as? [CFTypeRef] else { return nil }
        for ps in list {
            if let d = IOPSGetPowerSourceDescription(info, ps)?.takeUnretainedValue() as? [String: Any],
               d[kIOPSTypeKey] as? String == kIOPSInternalBatteryType {
                let level = d[kIOPSCurrentCapacityKey] as? Int ?? 0, full = d[kIOPSMaxCapacityKey] as? Int ?? 100
                return BatteryStatus(level: min(100, max(0, level * 100 / max(1, full))),
                                     charging: d[kIOPSPowerSourceStateKey] as? String == kIOPSACPowerValue)
            }
        }
        return nil
    }

    /// Calls back on the main thread whenever the battery level or the power source changes.
    static func watchBattery(_ changed: @escaping @MainActor () -> Void) {
        let context = Unmanaged.passRetained(Callback(run: changed)).toOpaque()
        guard let source = IOPSNotificationCreateRunLoopSource({ context in
            guard let context else { return }
            let callback = Unmanaged<Callback>.fromOpaque(context).takeUnretainedValue()
            MainActor.assumeIsolated { callback.run() }
        }, context)?.takeRetainedValue() else { return }
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .defaultMode)
    }

    private final class Callback {
        let run: @MainActor () -> Void
        init(run: @escaping @MainActor () -> Void) { self.run = run }
    }

    /// "MacBook (Mac15,7)" or "Mac (Mac14,13)" — the prefix drives the laptop/desktop glyph on other devices.
    static var model: String {
        #if DEBUG
        if let model = ProcessInfo.processInfo.environment["NC_MODEL"] { return model }
        #endif
        return (hasInternalBattery ? "MacBook" : "Mac") + " (" + hardwareModel + ")"
    }

    static var teamIdentifier: String? {
        var code: SecCode?
        guard SecCodeCopySelf([], &code) == errSecSuccess, let code else { return nil }
        var staticCode: SecStaticCode?
        guard SecCodeCopyStaticCode(code, [], &staticCode) == errSecSuccess, let staticCode else { return nil }
        var info: CFDictionary?
        guard SecCodeCopySigningInformation(staticCode, SecCSFlags(rawValue: kSecCSSigningInformation), &info) == errSecSuccess,
              let dict = info as? [String: Any] else { return nil }
        return dict[kSecCodeInfoTeamIdentifier as String] as? String
    }

    /// Team-signed builds keep the group key in the Keychain; ad-hoc builds (whose signature changes on every
    /// build, which would make the Keychain prompt each time) use a 0600 file in Application Support.
    static func secretStore(_ dir: URL) -> SecretStore {
        teamIdentifier != nil ? KeychainSecretStore() : FileSecretStore(directory: dir.appendingPathComponent("secrets"))
    }

    // MARK: Permissions

    static var isAccessibilityTrusted: Bool { AXIsProcessTrusted() }

    /// Whether this edition presses ⌘V in other apps. The Mac App Store build is sandboxed and does not.
    static var offersPaste: Bool {
        #if APPSTORE
        return false
        #else
        return true
        #endif
    }

    /// Whether this edition looks for new versions of itself. The App Store takes care of its own (DESIGN.md §12.3).
    static var updatesItself: Bool { offersPaste }

    /// Whether it may do so now.
    static var canPaste: Bool { offersPaste && (isAccessibilityTrusted || CGPreflightPostEventAccess()) }

    static func requestAccessibility() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }

    static func openPrivacyPane(_ anchor: String) {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?\(anchor)") {
            NSWorkspace.shared.open(url)
        }
    }

    /// The list of share extensions, or the pane with all kinds of them where macOS does not know the way to one kind.
    static func openShareExtensions() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.ExtensionsPreferences?extensionPointIdentifier=com.apple.share-services") {
            NSWorkspace.shared.open(url)
        }
    }

    enum ClipboardAccess { case allowed, ask, denied, notAsked }

    static var clipboardAccess: ClipboardAccess {
        if #available(macOS 15.4, *) {
            switch NSPasteboard.general.accessBehavior {
            case .alwaysAllow: return .allowed
            case .alwaysDeny: return .denied
            case .ask: return .ask
            default: return .notAsked
            }
        }
        return .allowed
    }

    /// Reads the clipboard once so macOS shows its permission prompt.
    static func triggerClipboardPrompt() {
        _ = NSPasteboard.general.string(forType: .string)
    }

    /// The key that is V together with ⌘, which is not everywhere the same one: Dvorak has it elsewhere, and with a Korean or Japanese
    /// input method the Latin keyboard counts.
    @MainActor private(set) static var pasteKey = CGKeyCode(kVK_ANSI_V)

    /// Looks for it again. Keyboards rarely change.
    @MainActor
    static func findPasteKey() {
        pasteKey = TISCopyCurrentASCIICapableKeyboardLayoutInputSource().map { key(for: "v", on: $0.takeRetainedValue()) } ?? CGKeyCode(kVK_ANSI_V)
    }

    private static func key(for letter: String, on keyboard: TISInputSource) -> CGKeyCode {
        let data = TISGetInputSourceProperty(keyboard, kTISPropertyUnicodeKeyLayoutData).map { Unmanaged<CFData>.fromOpaque($0).takeUnretainedValue() as Data }
        return data?.withUnsafeBytes { bytes in
            let layout = bytes.bindMemory(to: UCKeyboardLayout.self).baseAddress
            return (0..<128).first { code in
                var dead: UInt32 = 0, count = 0, letters = [UniChar](repeating: 0, count: 4)
                let error = UCKeyTranslate(layout, code, UInt16(kUCKeyActionDown), UInt32(cmdKey >> 8), UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysMask),
                                           &dead, letters.count, &count, &letters)
                return error == noErr && String(utf16CodeUnits: letters, count: count) == letter
            }
        } ?? CGKeyCode(kVK_ANSI_V)
    }

    /// Sends ⌘V to the frontmost app (needs Accessibility).
    @MainActor
    static func pasteIntoFrontApp() {
        findPasteKey()
        let src = CGEventSource(stateID: .combinedSessionState)
        let down = CGEvent(keyboardEventSource: src, virtualKey: pasteKey, keyDown: true)
        down?.flags = .maskCommand
        let up = CGEvent(keyboardEventSource: src, virtualKey: pasteKey, keyDown: false)
        up?.flags = .maskCommand
        down?.post(tap: .cgAnnotatedSessionEventTap)
        up?.post(tap: .cgAnnotatedSessionEventTap)
    }

    /// The same once the keys of a shortcut are released, because held down they would be a part of it. Waits a second at most.
    @MainActor
    static func pasteIntoFrontAppWhenReleased(patience: Int = 50, then done: @escaping @MainActor () -> Void) {
        whenReleased(patience) {
            pasteIntoFrontApp()
            done()
        }
    }

    @MainActor
    private static func whenReleased(_ patience: Int = 50, _ go: @escaping @MainActor () -> Void) {
        let held = NSEvent.modifierFlags.intersection([.command, .option, .control, .shift])
        guard !held.isEmpty, patience > 0 else { return go() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.02) { whenReleased(patience - 1, go) }
    }

    /// The digits of a verification code with the keys of the number pad, which are the same on every keyboard, into the app in front (DESIGN.md §11.9). One after
    /// another, because many pages have a field for each. Needs Accessibility.
    @MainActor
    static func type(digits: String, then done: @escaping @MainActor () -> Void) {
        let pad = [kVK_ANSI_Keypad0, kVK_ANSI_Keypad1, kVK_ANSI_Keypad2, kVK_ANSI_Keypad3, kVK_ANSI_Keypad4, kVK_ANSI_Keypad5, kVK_ANSI_Keypad6, kVK_ANSI_Keypad7,
                   kVK_ANSI_Keypad8, kVK_ANSI_Keypad9]
        let keys = digits.compactMap(\.wholeNumberValue).map { CGKeyCode(pad[$0]) }
        func press(_ i: Int) {
            guard i < keys.count else { return done() }
            let source = CGEventSource(stateID: .combinedSessionState)
            for isDown in [true, false] {
                let event = CGEvent(keyboardEventSource: source, virtualKey: keys[i], keyDown: isDown)
                event?.flags = .maskNumericPad
                event?.post(tap: .cgAnnotatedSessionEventTap)
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.02) { press(i + 1) }
        }
        whenReleased { press(0) }
    }

    // MARK: Login item

    static var opensAtLogin: Bool { SMAppService.mainApp.status == .enabled }

    static func setOpensAtLogin(_ on: Bool) -> Bool {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
            return true
        } catch {
            return false
        }
    }
}

