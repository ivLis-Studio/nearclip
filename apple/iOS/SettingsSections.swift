import NearclipKit
import SwiftUI

// Rows of the settings that explain themselves.

/// "Receive copied files automatically" (PROTOCOL.md §12.7).
struct CopiedFilesToggle: View {
    let model: AppModel

    var body: some View {
        Toggle(isOn: Binding(get: { model.settings.receiveCopiedFiles }, set: { model.setReceiveCopiedFiles($0) })) {
            Text("Receive copied files automatically")
            Text("Files copied on a computer arrive here automatically.")
        }
        .accessibilityIdentifier("settings.receiveCopiedFiles")
    }
}

/// "Open links from my devices", "Remove location from photos" and "Remove tracking from links" (DESIGN.md §8.8).
struct LinkAndPhotoToggles: View {
    let model: AppModel

    var body: some View {
        @Bindable var settings = model.settings
        Toggle(isOn: Binding(get: { settings.openLinks }, set: { model.setOpenLinks($0) })) {
            Text("Open links from my devices")
            Text("Only when you choose “Open on…” on another device.")
        }
        .accessibilityIdentifier("settings.openLinks")
        Toggle(isOn: Binding(get: { settings.removePhotoLocation }, set: { model.setRemovePhotoLocation($0) })) {
            Text("Remove location from photos")
            Text("Copied photos reach your other devices without the place they were taken. Files stay unchanged.")
        }
        .accessibilityIdentifier("settings.removePhotoLocation")
        Toggle(isOn: $settings.cleanLinks) {
            Text("Remove tracking from links")
            Text("Links you copy here reach your other devices without parts like utm_source or fbclid.")
        }
        .accessibilityIdentifier("settings.cleanLinks")
    }
}

/// Where received files go and which ones come without asking (DESIGN.md §9.13, §9.14).
struct ReceiveSections: View {
    let model: AppModel

    var body: some View {
        Section {
            LabeledContent {
                FilesFolderMenu(model: model)
            } label: {
                Text("Save received files to")
                Text("Files other devices send are saved there right away.")
            }
            if model.filesFolder.isMissing, let name = model.filesFolder.name { MissingFolderNote(name: name) }
        }
        .onAppear { model.filesFolder.tryAgain(model.fileTransfers) }
        Section {
            ReceiveLimitPicker(model: model, isMetered: false)
            ReceiveLimitPicker(model: model, isMetered: true)
        } header: {
            Text("Receive files without asking")
        } footer: {
            Text("Larger files wait until you accept them. Devices on the same network use no mobile data.")
        }
    }
}

/// "Detect sensitive info", "App lock" (DESIGN.md §7.3) and "Hide Nearclip in screen sharing" (§8.8).
struct PrivacySection: View {
    let model: AppModel

    var body: some View {
        @Bindable var settings = model.settings
        let canLock = model.lockAvailable
        Section {
            Toggle(isOn: $settings.detectSensitive) {
                Text("Detect sensitive info")
                Text("Card numbers, API keys and private keys you copy are hidden in history and deleted from every device after 10 minutes.")
            }
            .accessibilityIdentifier("settings.detectSensitive")
            Toggle(isOn: $settings.clearSensitive) {
                Text("Clear them from the clipboard too")
                Text("3 minutes after copying, unless you copied something else.")
            }
            .disabled(!settings.detectSensitive)
            .accessibilityIdentifier("settings.clearSensitive")
            Toggle(isOn: Binding(get: { settings.appLock && canLock }, set: { model.setAppLock($0) })) {
                Text("App lock")
                Text(model.lockExplanation(available: canLock))
            }
            .disabled(!canLock)
            .accessibilityIdentifier("settings.appLock")
            if settings.appLock && canLock { LockAfterPicker(model: model) }
            Toggle(isOn: $settings.hideInCapture) {
                Text("Hide Nearclip in screen sharing")
                Text("Your clips don’t show up in calls, recordings or screenshots.")
            }
            .accessibilityIdentifier("settings.hideInCapture")
        }
    }
}

/// "Search text in images" (DESIGN.md §8.6) and "Show previews of links" (§10.3).
struct HistoryToggles: View {
    let model: AppModel

    var body: some View {
        @Bindable var settings = model.settings
        Toggle(isOn: Binding(get: { settings.searchImages }, set: { model.setSearchImages($0) })) {
            Text("Search text in images")
            Text("Reads the text in copied images on your devices. Nothing is uploaded.")
        }
        .accessibilityIdentifier("settings.searchImages")
        Toggle(isOn: $settings.linkTitles) {
            Text("Show previews of links")
            Text("When you copy a link on this device, Nearclip opens the page once for its title and picture. Sign-in links and others that may work only once are left alone.")
        }
        .accessibilityIdentifier("settings.linkPreviews")
    }
}

/// "Back up…" and "Restore…" (DESIGN.md §9.11).
struct BackupSection: View {
    let model: AppModel

    var body: some View {
        Section {
            Button("Back up…") { open(.backup) }
                .disabled(model.items.isEmpty)
                .accessibilityIdentifier("backup.create")
            Button("Restore…") { open(.chooseBackup) }
                .accessibilityIdentifier("backup.restore")
        } header: {
            Text("Backup")
        } footer: {
            Text("Keeps history and pinned items in one file, locked with a password.")
        }
    }

    private func open(_ dialog: SettingsDialog) { Task { if await model.confirmOwner() { model.settingsDialog = dialog } } }
}
