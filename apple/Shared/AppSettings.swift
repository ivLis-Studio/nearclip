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
    /// "Keep text and links for" and "Keep images for" in days, 0 for ever (DESIGN.md §9.10).
    var retentionText: Int { didSet { defaults.set(retentionText, forKey: "retentionText") } }
    var retentionImages: Int { didSet { defaults.set(retentionImages, forKey: "retentionImages") } }
    /// "Clear them from the clipboard too", "Show previews of links" and, on computers, "Remember which app it came from"
    /// (DESIGN.md §9.18, §10.3, §9.6).
    var clearSensitive: Bool { didSet { defaults.set(clearSensitive, forKey: "clearSensitive") } }
    var linkTitles: Bool { didSet { defaults.set(linkTitles, forKey: "linkTitles") } }
    var rememberApp: Bool { didSet { defaults.set(rememberApp, forKey: "rememberApp") } }
    /// The largest files taken without asking, on an ordinary connection and over mobile data: nil for any size, 0 for none
    /// (DESIGN.md §9.14).
    var receiveWifi: Int64? { didSet { defaults.set(receiveWifi ?? -1, forKey: "receiveWifi") } }
    var receiveMobile: Int64? { didSet { defaults.set(receiveMobile ?? -1, forKey: "receiveMobile") } }
    /// Folders of pinned items that are closed on this device (DESIGN.md §9.5).
    var closedFolders: Set<String> { didSet { defaults.set(Array(closedFolders), forKey: "closedFolders") } }
    /// The offer to get the earlier history of the other devices was closed (DESIGN.md §11.3).
    var historyOfferClosed: Bool { didSet { defaults.set(historyOfferClosed, forKey: "historyOfferClosed") } }
    /// "Nearby over Bluetooth" (DESIGN.md §11.12).
    var nearby: Bool { didSet { defaults.set(nearby, forKey: "nearby") } }
    /// Where received files go (DESIGN.md §9.13): a bookmark of the folder, nil to keep them in Nearclip, its name, and since
    /// when files go to a folder (Unix ms).
    var filesFolder: Data? { didSet { defaults.set(filesFolder, forKey: "filesFolder") } }
    var filesFolderName: String { didSet { defaults.set(filesFolderName, forKey: "filesFolderName") } }
    var filesFolderSince: Double { didSet { defaults.set(filesFolderSince, forKey: "filesFolderSince") } }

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
            "clearSensitive": true, "linkTitles": false, "rememberApp": true, "receiveWifi": 30_000_000, "receiveMobile": 10_000_000,
        ])
        autoApply = defaults.bool(forKey: "autoApply")
        syncImages = defaults.bool(forKey: "syncImages")
        showToasts = defaults.bool(forKey: "showToasts")
        pasteAfterChoosing = defaults.bool(forKey: "pasteAfterChoosing")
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
        // Up to 1.6 there was one retention for everything. Both start with it.
        let retention = defaults.integer(forKey: "retentionDays")
        retentionText = defaults.object(forKey: "retentionText") as? Int ?? retention
        retentionImages = defaults.object(forKey: "retentionImages") as? Int ?? retention
        clearSensitive = defaults.bool(forKey: "clearSensitive")
        linkTitles = defaults.bool(forKey: "linkTitles")
        rememberApp = defaults.bool(forKey: "rememberApp")
        func limit(_ key: String) -> Int64? { let n = Int64(defaults.integer(forKey: key)); return n < 0 ? nil : n }
        receiveWifi = limit("receiveWifi")
        receiveMobile = limit("receiveMobile")
        closedFolders = Set(defaults.stringArray(forKey: "closedFolders") ?? [])
        historyOfferClosed = defaults.bool(forKey: "historyOfferClosed")
        nearby = defaults.bool(forKey: "nearby")
        filesFolder = defaults.data(forKey: "filesFolder")
        filesFolderName = defaults.string(forKey: "filesFolderName") ?? ""
        filesFolderSince = defaults.double(forKey: "filesFolderSince")
    }
}

