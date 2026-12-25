import AppIntents

/// Siri and Spotlight phrases for the Shortcuts actions (DESIGN.md §7.4, §9.15). Their translations are in AppShortcuts.xcstrings, here
/// for iOS and in apple/macOS for the Mac, because each has to hold exactly the phrases its app has.
struct NearclipShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(intent: SendClipboardIntent(), phrases: [
            "Send clipboard with \(.applicationName)",
            "Send my clipboard with \(.applicationName)",
        ], shortTitle: LocalizedStringResource("Send Clipboard", table: "QuickAccess"), systemImageName: "arrow.up.doc.on.clipboard")
        AppShortcut(intent: SendTextIntent(), phrases: [
            "Send text to my devices with \(.applicationName)",
            "Send text with \(.applicationName)",
        ], shortTitle: LocalizedStringResource("Send Text", table: "QuickAccess"), systemImageName: "paperplane")
        AppShortcut(intent: GetLatestItemIntent(), phrases: [
            "Get the latest item from \(.applicationName)",
            "Get latest item from \(.applicationName)",
        ], shortTitle: LocalizedStringResource("Latest Item", table: "QuickAccess"), systemImageName: "doc.on.clipboard")
        #if os(iOS)
        AppShortcut(intent: SendCodeIntent(), phrases: [
            "Send verification code with \(.applicationName)",
        ], shortTitle: "Send Verification Code", systemImageName: "number")
        #endif
    }

    static let shortcutTileColor = ShortcutTileColor.blue
}
