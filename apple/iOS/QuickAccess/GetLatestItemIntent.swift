import AppIntents
import NearclipKit

/// "Get Latest Item" (DESIGN.md §7.4): the newest text the "Recent" widget may show, so never a sensitive item or a
/// verification code. The widget feed has its first 300 characters; history in the app has all of it.
struct GetLatestItemIntent: AppIntent {
    static let title = LocalizedStringResource("Get Latest Item", table: "QuickAccess")
    static let description = IntentDescription(LocalizedStringResource(
        "Gets the text of your newest item in Nearclip. Sensitive info and verification codes are skipped.", table: "QuickAccess"))
    static let openAppWhenRun = false
    /// History stays behind the device lock, and behind App lock (the feed is locked then).
    static let authenticationPolicy = IntentAuthenticationPolicy.requiresAuthentication

    @available(iOS 26.0, macOS 26.0, *)
    static var supportedModes: IntentModes { .background }

    @MainActor
    func perform() async throws -> some IntentResult & ReturnsValue<String> {
        #if os(macOS)
        // The Mac has no widget and no feed for one.
        return .result(value: try await AppEnvironment.shared.latestText())
        #else
        guard let feed = WidgetFeed.read() else { throw QuickAccessError.noItems }
        if feed.locked { throw QuickAccessError.locked }
        guard !feed.items.isEmpty else { throw QuickAccessError.noItems }
        guard let item = feed.items.first(where: { !$0.isImage }), let text = item.text else { throw QuickAccessError.noText }
        let full = AppEnvironment.shared.model.history.first { $0.id == item.id }?.clip.text
        return .result(value: full ?? text)
        #endif
    }
}
