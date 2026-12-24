import AppIntents

/// "Send Text to My Devices" (DESIGN.md §7.4): sends text from Shortcuts as a new copy from this device, without opening
/// Nearclip.
struct SendTextIntent: AppIntent {
    static let title = LocalizedStringResource("Send Text to My Devices", table: "QuickAccess")
    static let description = IntentDescription(LocalizedStringResource(
        "Sends the text to your other devices, as if you had copied it here.", table: "QuickAccess"))
    static let openAppWhenRun = false
    /// Not from a locked device: the text lands on the other devices' clipboards.
    static let authenticationPolicy = IntentAuthenticationPolicy.requiresAuthentication

    @available(iOS 26.0, macOS 26.0, *)
    static var supportedModes: IntentModes { .background }

    static var parameterSummary: some ParameterSummary {
        Summary("Send \(\.$text) to my devices", table: "QuickAccess")
    }

    @Parameter(title: LocalizedStringResource("Text", table: "QuickAccess"),
               inputOptions: String.IntentInputOptions(multiline: true),
               requestValueDialog: IntentDialog(LocalizedStringResource("What do you want to send?", table: "QuickAccess")))
    var text: String

    @MainActor
    func perform() async throws -> some IntentResult {
        try await AppEnvironment.shared.sendTextFromShortcut(text)
        return .result()
    }
}
