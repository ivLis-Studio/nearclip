import Foundation
import Observation

/// User preferences (DESIGN.md §4.6), persisted in UserDefaults.
@MainActor
@Observable
final class AppSettings {
    @ObservationIgnored private let defaults: UserDefaults

    var autoApply: Bool { didSet { defaults.set(autoApply, forKey: "autoApply") } }
    var syncImages: Bool { didSet { defaults.set(syncImages, forKey: "syncImages") } }
    var showToasts: Bool { didSet { defaults.set(showToasts, forKey: "showToasts") } }
    var pasteAfterChoosing: Bool { didSet { defaults.set(pasteAfterChoosing, forKey: "pasteAfterChoosing") } }
    var retentionDays: Int { didSet { defaults.set(retentionDays, forKey: "retentionDays") } }
    var paused: Bool { didSet { defaults.set(paused, forKey: "paused") } }
    var onboardingDone: Bool { didSet { defaults.set(onboardingDone, forKey: "onboardingDone") } }
    var sendOnOpen: Bool { didSet { defaults.set(sendOnOpen, forKey: "sendOnOpen") } }
    var copyLatestOnOpen: Bool { didSet { defaults.set(copyLatestOnOpen, forKey: "copyLatestOnOpen") } }
    var hotKeyCode: Int { didSet { defaults.set(hotKeyCode, forKey: "hotKeyCode") } }
    var hotKeyModifiers: Int { didSet { defaults.set(hotKeyModifiers, forKey: "hotKeyModifiers") } }
    var ignoredApps: [String] { didSet { defaults.set(ignoredApps, forKey: "ignoredApps") } }
    /// Remote connection (embedded Tailscale, DESIGN.md §4.7).
    var remoteEnabled: Bool { didSet { defaults.set(remoteEnabled, forKey: "remoteEnabled") } }
    /// "Detect sensitive info" (DESIGN.md §7.3, PROTOCOL.md §12.6).
    var detectSensitive: Bool { didSet { defaults.set(detectSensitive, forKey: "detectSensitive") } }
    /// "App lock" and "Lock after" (seconds in the background or with the window closed; 0: immediately).
    var appLock: Bool { didSet { defaults.set(appLock, forKey: "appLock") } }
    var lockAfter: Int { didSet { defaults.set(lockAfter, forKey: "lockAfter") } }
    /// "Send copied files" (computers) and "Receive copied files automatically" (PROTOCOL.md §12.7).
    var sendCopiedFiles: Bool { didSet { defaults.set(sendCopiedFiles, forKey: "sendCopiedFiles") } }
    var receiveCopiedFiles: Bool { didSet { defaults.set(receiveCopiedFiles, forKey: "receiveCopiedFiles") } }
    /// When a timed pause ends (Unix ms); 0 while a pause lasts until the user resumes (DESIGN.md §8.4).
    var pausedUntil: Double { didSet { defaults.set(pausedUntil, forKey: "pausedUntil") } }
    /// "Open links from my devices", "Remove location from photos" and "Remove tracking from links" (PROTOCOL.md §13).
    var openLinks: Bool { didSet { defaults.set(openLinks, forKey: "openLinks") } }
    var removePhotoLocation: Bool { didSet { defaults.set(removePhotoLocation, forKey: "removePhotoLocation") } }
    var cleanLinks: Bool { didSet { defaults.set(cleanLinks, forKey: "cleanLinks") } }
    /// "Search text in images" and "Hide Nearclip in screen sharing" (DESIGN.md §8.6, §8.8).
    var searchImages: Bool { didSet { defaults.set(searchImages, forKey: "searchImages") } }
    var hideInCapture: Bool { didSet { defaults.set(hideInCapture, forKey: "hideInCapture") } }

    static let defaultIgnoredApps = [
        "com.1password.1password", "com.agilebits.onepassword7", "com.bitwarden.desktop",
        "org.keepassxc.keepassxc", "com.apple.keychainaccess", "com.apple.Passwords",
    ]

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        #if os(iOS)
        // Reading the clipboard programmatically makes iOS ask every time unless the user allowed it in Settings,
        // so automatic sending on open is opt-in on iOS (the Paste button never asks).
        let sendOnOpenDefault = false
        // Phones and tablets keep copied files in the received list until the user takes them.
        let receiveCopiedFilesDefault = false
        #else
        let sendOnOpenDefault = true
        let receiveCopiedFilesDefault = true
        #endif
        defaults.register(defaults: [
            "autoApply": true, "syncImages": true, "showToasts": true, "pasteAfterChoosing": false,
            "retentionDays": 30, "paused": false, "onboardingDone": false, "sendOnOpen": sendOnOpenDefault,
            "copyLatestOnOpen": true, "hotKeyCode": 9, "hotKeyModifiers": 4352, // ⌃⌘V (controlKey | cmdKey)
            "ignoredApps": Self.defaultIgnoredApps, "remoteEnabled": false,
            "detectSensitive": true, "appLock": false, "lockAfter": 300, "sendCopiedFiles": true,
            "receiveCopiedFiles": receiveCopiedFilesDefault, "pausedUntil": 0, "openLinks": true,
            "removePhotoLocation": true, "cleanLinks": false, "searchImages": true, "hideInCapture": false,
        ])
        autoApply = defaults.bool(forKey: "autoApply")
        syncImages = defaults.bool(forKey: "syncImages")
        showToasts = defaults.bool(forKey: "showToasts")
        pasteAfterChoosing = defaults.bool(forKey: "pasteAfterChoosing")
        retentionDays = defaults.integer(forKey: "retentionDays")
        paused = defaults.bool(forKey: "paused")
        onboardingDone = defaults.bool(forKey: "onboardingDone")
        sendOnOpen = defaults.bool(forKey: "sendOnOpen")
        copyLatestOnOpen = defaults.bool(forKey: "copyLatestOnOpen")
        hotKeyCode = defaults.integer(forKey: "hotKeyCode")
        hotKeyModifiers = defaults.integer(forKey: "hotKeyModifiers")
        ignoredApps = defaults.stringArray(forKey: "ignoredApps") ?? Self.defaultIgnoredApps
        remoteEnabled = defaults.bool(forKey: "remoteEnabled")
        detectSensitive = defaults.bool(forKey: "detectSensitive")
        appLock = defaults.bool(forKey: "appLock")
        lockAfter = defaults.integer(forKey: "lockAfter")
        sendCopiedFiles = defaults.bool(forKey: "sendCopiedFiles")
        receiveCopiedFiles = defaults.bool(forKey: "receiveCopiedFiles")
        pausedUntil = defaults.double(forKey: "pausedUntil")
        openLinks = defaults.bool(forKey: "openLinks")
        removePhotoLocation = defaults.bool(forKey: "removePhotoLocation")
        cleanLinks = defaults.bool(forKey: "cleanLinks")
        searchImages = defaults.bool(forKey: "searchImages")
        hideInCapture = defaults.bool(forKey: "hideInCapture")
    }
}

