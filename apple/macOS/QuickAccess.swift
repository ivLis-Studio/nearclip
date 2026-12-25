import AppIntents
import AppKit
import NearclipKit

/// What the Shortcuts actions in apple/iOS/QuickAccess use, by the names it has on iOS (DESIGN.md §7.4, §9.15). They run in the app,
/// also while it shows no window.
@MainActor
final class AppEnvironment {
    private static var started: AppEnvironment?
    private static var waiting: [CheckedContinuation<AppEnvironment, Never>] = []

    /// An action can be what starts Nearclip. It waits until the history is there.
    static var shared: AppEnvironment {
        get async {
            if let started { return started }
            return await withCheckedContinuation { waiting.append($0) }
        }
    }

    static func start(_ model: AppModel) {
        let environment = AppEnvironment(model)
        started = environment
        waiting.forEach { $0.resume(returning: environment) }
        waiting = []
    }

    let model: AppModel
    var settings: AppSettings { model.settings }

    private init(_ model: AppModel) { self.model = model }

    /// "Send Text to My Devices": a new copy from this Mac.
    func forwardText(_ text: String) async { _ = try? await model.share(.text(text)) }

    /// "Send Clipboard": what is there although Nearclip has not sent it, for example because syncing was paused.
    func sendClipboard() async throws {
        // NC_PASTEBOARD as in PasteboardMonitor.
        let pasteboard = ProcessInfo.processInfo.environment["NC_PASTEBOARD"].map { NSPasteboard(name: NSPasteboard.Name($0)) } ?? .general
        guard let content = SharedContent(pasteboard) else { throw QuickAccessError.nothingToSend }
        try await model.share(content)
    }

    /// "Get Latest Item": the newest text that is neither sensitive nor a verification code. Nothing while App lock is on.
    func latestText() throws -> String {
        guard !settings.appLock else { throw QuickAccessError.locked }
        let items = model.items.map(\.clip).filter { !$0.clip.isCode && !$0.clip.isSensitive && !$0.isExpired(at: nowMs()) }
        guard !items.isEmpty else { throw QuickAccessError.noItems }
        guard let text = items.lazy.compactMap(\.clip.text).first else { throw QuickAccessError.noText }
        return text
    }
}

/// Shortcuts shows it.
extension ShareProblem: CustomLocalizedStringResourceConvertible {
    var localizedStringResource: LocalizedStringResource { LocalizedStringResource(String.LocalizationValue(stringLiteral: text)) }
}

/// "Send Clipboard" as on iOS, where Nearclip has to open for it. A Mac app may read the clipboard in the background.
struct SendClipboardIntent: AppIntent {
    static let title = LocalizedStringResource("Send Clipboard", table: "QuickAccess")
    static let description = IntentDescription("Sends what you copied to your other devices.")
    static let openAppWhenRun = false

    @available(macOS 26.0, *)
    static var supportedModes: IntentModes { .background }

    static var parameterSummary: some ParameterSummary {
        Summary("Send clipboard", table: "QuickAccess")
    }

    func perform() async throws -> some IntentResult {
        try await AppEnvironment.shared.sendClipboard()
        return .result()
    }
}
