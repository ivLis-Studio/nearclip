import AppIntents

/// Siri and Spotlight phrases for the Shortcuts actions (DESIGN.md §7.4). Korean phrases are in AppShortcuts.xcstrings.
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
        AppShortcut(intent: SendCodeIntent(), phrases: [
            "Send verification code with \(.applicationName)",
        ], shortTitle: "Send Verification Code", systemImageName: "number")
    }

    static let shortcutTileColor = ShortcutTileColor.blue
}
