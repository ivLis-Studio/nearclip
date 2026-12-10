import AppIntents
import Foundation

/// "Send Clipboard" (DESIGN.md §7.4) for Shortcuts, the Action button and the Control Center control. Only an app in
/// the foreground may read the clipboard, so this leaves a request (QuickRequests) and opens Nearclip, which sends the
/// clipboard once it is active. It runs in the widget extension for the control and in the app otherwise.
struct SendClipboardIntent: OpenIntent {
    static let title = LocalizedStringResource("Send Clipboard", table: "QuickAccess")
    static let description = IntentDescription(LocalizedStringResource(
        "Opens Nearclip and sends what you copied to your other devices.", table: "QuickAccess"))
    static let openAppWhenRun = true

    @available(iOS 26.0, *)
    static var supportedModes: IntentModes { .foreground(.immediate) }

    static var parameterSummary: some ParameterSummary {
        Summary("Send clipboard", table: "QuickAccess")
    }

    /// OpenIntent opens a target; there is one.
    @Parameter(title: LocalizedStringResource("Target", table: "QuickAccess"), default: .clipboard)
    var target: QuickTarget

    func perform() async throws -> some IntentResult {
        QuickRequests.requestSendClipboard()
        #if !WIDGET_EXTENSION
        await QuickAccessApp.sendClipboardWhenActive()
        #endif
        return .result()
    }
}

enum QuickTarget: String, AppEnum {
    case clipboard

    static let typeDisplayRepresentation = TypeDisplayRepresentation(name: LocalizedStringResource("Clipboard", table: "QuickAccess"))
    static let caseDisplayRepresentations: [QuickTarget: DisplayRepresentation] = [
        .clipboard: DisplayRepresentation(title: LocalizedStringResource("Clipboard", table: "QuickAccess")),
    ]
}
