import Foundation

/// "Send the clipboard", asked for by the control, the Shortcuts action or a `nearclip://send-clipboard` link. Only an
/// app in the foreground may read the clipboard, so the request waits in the App Group until Nearclip is active and
/// takes it. A request that waited longer than `lifetime` (Nearclip did not open for it) is dropped.
enum QuickRequests {
    static let lifetime: TimeInterval = 120
    static var fileURL: URL? { AppGroup.container?.appendingPathComponent("send-clipboard-request") }

    static func requestSendClipboard(now: Date = Date(), at url: URL? = fileURL) {
        guard let url else { return }
        try? Data(String(Int64(now.timeIntervalSince1970 * 1000)).utf8).write(to: url, options: .atomic)
    }

    /// True once for a request that is still fresh; the request is cleared either way.
    static func takePendingSendClipboard(now: Date = Date(), at url: URL? = fileURL) -> Bool {
        guard let url, let data = try? Data(contentsOf: url) else { return false }
        try? FileManager.default.removeItem(at: url)
        guard let ms = Int64(String(decoding: data, as: UTF8.self)) else { return false }
        return abs(now.timeIntervalSince1970 - TimeInterval(ms) / 1000) <= lifetime
    }
}
