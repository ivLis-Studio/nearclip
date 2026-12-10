import NearclipKit
import Observation
import SwiftUI
import UIKit

/// Quick access in the app (DESIGN.md §7.4): quick links, the pending "send the clipboard" request, the widget feed and
/// "Send Text to My Devices".
extension AppEnvironment {
    /// `nearclip://copy` and `nearclip://send-clipboard` (QuickLinks). Other links go to `open(_:)` as before.
    func handleQuickLink(_ link: QuickLink) {
        switch link {
        case .copy(let id):
            // The widget showed this item; it may have been deleted since.
            guard started, let item = model.items.first(where: { $0.ids.contains(id) }) else { return }
            copy(item)
        case .sendClipboard:
            QuickRequests.requestSendClipboard()
            QuickAccessApp.sendClipboardWhenActive()
        }
    }

    /// Sends the clipboard when the control, the Shortcuts action or a link asked for it (QuickRequests). Runs whenever
    /// Nearclip becomes active (`QuickAccessApp.start`). Reading the clipboard may make iOS ask, as the Paste button does not.
    func performQuickRequests() {
        guard UIApplication.shared.applicationState == .active else { return }
        let requested = QuickRequests.takePendingSendClipboard()
        guard QuickAccessApp.takeInAppRequest() || requested, settings.onboardingDone else { return }
        let pb = UIPasteboard.general
        guard pb.hasStrings || pb.hasURLs || pb.hasImages else {
            show(Toast(text: String(localized: "Nothing to send", table: "QuickAccess"), symbol: "doc.on.clipboard", tint: .secondary))
            return
        }
        sendPasted(pb.itemProviders)
    }

    /// "Send Text to My Devices": the text goes to the other devices as a new copy from this device. It may run while
    /// Nearclip is in the background, like "Send Verification Code" (`forwardCode`).
    func sendTextFromShortcut(_ text: String) async throws {
        guard !text.isEmpty else { throw QuickAccessError.nothingToSend }
        guard settings.onboardingDone, !model.otherMembers.isEmpty else { throw QuickAccessError.noDevices }
        guard !settings.paused else { throw QuickAccessError.paused }
        await forwardShortcutText(text)
    }

    /// `forwardCode`'s steps for a text: wake the connection, wait up to 6 s for a device, send, let it sleep again. Its
    /// pause bookkeeping is private to NearclipApp.swift, so a background pause scheduled just before can still close the
    /// connection while this waits (the clip then syncs on the next connection); `forwardText` there avoids that.
    private func forwardShortcutText(_ text: String) async {
        startEngine()
        model.node.setPaused(false)
        model.node.nudge()
        for _ in 0..<30 where model.connectedCount == 0 {
            try? await Task.sleep(for: .milliseconds(200))
        }
        let sent = model.localCopy(text: text)
        // A moment for the connections to deliver it before iOS suspends Nearclip again.
        if sent, model.connectedCount > 0 { try? await Task.sleep(for: .seconds(1.5)) }
        if UIApplication.shared.applicationState == .background { phaseChanged(.background) }
    }
}

/// What the Shortcuts actions report when they cannot run.
enum QuickAccessError: Error, CustomLocalizedStringResourceConvertible {
    case locked, noItems, noText, paused, noDevices, nothingToSend

    var localizedStringResource: LocalizedStringResource {
        switch self {
        case .locked: return LocalizedStringResource("Nearclip is locked", table: "QuickAccess")
        case .noItems: return LocalizedStringResource("No items yet", table: "QuickAccess")
        case .noText: return LocalizedStringResource("No recent text", table: "QuickAccess")
        case .paused: return LocalizedStringResource("Syncing paused", table: "QuickAccess")
        case .noDevices: return LocalizedStringResource("No other devices yet", table: "QuickAccess")
        case .nothingToSend: return LocalizedStringResource("Nothing to send", table: "QuickAccess")
        }
    }
}

/// Starts quick access in the app; the intents shared with the widget extension reach the app through it.
@MainActor
enum QuickAccessApp {
    private static weak var env: AppEnvironment?
    private static var activation: NSObjectProtocol?
    /// The same request made in the app itself, for when the App Group is unavailable (a sideloaded build whose
    /// installer renamed the group).
    private static var inAppRequest: Date?

    /// Call once from `AppEnvironment.init`. `locked`: App lock is on. `hide`: history items the widget must not
    /// show besides verification codes (sensitive clips, PROTOCOL.md §12.6).
    static func start(_ env: AppEnvironment, locked: @escaping () -> Bool = { false },
                      hide: @escaping (StoredClip) -> Bool = { _ in false }) {
        self.env = env
        observeActivation()
        WidgetFeedPublisher.start(model: env.model, locked: locked, hide: hide)
    }

    /// Handles a pending "send the clipboard" request now when Nearclip is active, or once it becomes active.
    static func sendClipboardWhenActive() {
        inAppRequest = Date()
        observeActivation()
        if UIApplication.shared.applicationState == .active { (env ?? AppEnvironment.shared).performQuickRequests() }
    }

    static func takeInAppRequest() -> Bool {
        defer { inAppRequest = nil }
        guard let at = inAppRequest else { return false }
        return abs(at.timeIntervalSinceNow) <= QuickRequests.lifetime
    }

    private static func observeActivation() {
        guard activation == nil else { return }
        activation = NotificationCenter.default.addObserver(forName: UIApplication.didBecomeActiveNotification,
                                                            object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { (env ?? AppEnvironment.shared).performQuickRequests() }
        }
    }
}

/// Keeps `widget-feed.json` in step with history, device names and App lock (WidgetFeed).
@MainActor
enum WidgetFeedPublisher {
    private static var generation = 0

    static func start(model: AppModel, locked: @escaping () -> Bool, hide: @escaping (StoredClip) -> Bool) {
        generation += 1
        update(model: model, locked: locked, hide: hide, generation: generation)
    }

    /// Publishes, and again after anything it read changes.
    private static func update(model: AppModel, locked: @escaping () -> Bool, hide: @escaping (StoredClip) -> Bool, generation: Int) {
        guard generation == self.generation else { return }
        let state = withObservationTracking {
            (items: WidgetFeed.items(from: model, hide: hide), locked: locked())
        } onChange: {
            Task { @MainActor in update(model: model, locked: locked, hide: hide, generation: generation) }
        }
        WidgetFeed.publish(items: state.items, locked: state.locked)
    }
}

extension WidgetFeed {
    /// The newest history items the widget may show, in history order: never verification codes, nor what `hide` says.
    @MainActor
    static func items(from model: AppModel, hide: (StoredClip) -> Bool = { _ in false }) -> [Item] {
        var out: [Item] = []
        for item in model.items {
            let sc = item.clip
            guard !sc.clip.isCode, !hide(sc) else { continue }
            if sc.clip.isImage {
                out.append(Item(id: sc.id, kind: Item.image, text: nil, from: model.sourceName(sc), ts: sc.orderingTs))
            } else if let text = sc.clip.text {
                out.append(Item(id: sc.id, kind: Item.text, text: String(text.prefix(maxText)), from: model.sourceName(sc), ts: sc.orderingTs))
            }
            if out.count == maxItems { break }
        }
        return out
    }
}
