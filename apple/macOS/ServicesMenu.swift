import AppKit
import NearclipKit

/// "Send with Nearclip" in the Services menu of other apps (DESIGN.md §9.15), to all devices. NSServices in the Info.plist says what it
/// is offered for, ServicesMenu.xcstrings what it is called.
@MainActor
final class ServicesMenu: NSObject {
    private let model: AppModel
    private let windows: WindowManager

    init(model: AppModel, windows: WindowManager) {
        self.model = model
        self.windows = windows
    }

    /// The other app waits until this returns, and what it offers is gone after that.
    @objc func sendWithNearclip(_ pasteboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>?) {
        guard let content = SharedContent(pasteboard) else { return }
        let app = SharedContent.source
        Task { await send(content, from: app, since: NSRunningApplication.current.launchDate) }
    }

    /// Quiet when it works, like a copy. Nothing else would tell that it did not.
    private func send(_ content: SharedContent, from app: String?, since start: Date?) async {
        do {
            try await model.share(content, from: app, since: start)
        } catch {
            let isPaused = model.settings.paused, isAlone = model.otherMembers.isEmpty
            let alert = NSAlert()
            alert.messageText = error.text
            if isPaused { alert.addButton(withTitle: String(localized: "Resume Syncing")) }
            if !isPaused && isAlone { alert.addButton(withTitle: String(localized: "Add Device…")) }
            alert.addButton(withTitle: isPaused || isAlone ? String(localized: "Cancel") : String(localized: "OK"))
            // Menu bar apps are usually inactive; the answer must still be seen.
            NSApp.activate()
            guard alert.runModal() == .alertFirstButtonReturn else { return }
            if isPaused {
                model.setPaused(false)
                await send(content, from: app, since: Date())
            } else if isAlone {
                windows.showAddDevice()
            }
        }
    }
}
