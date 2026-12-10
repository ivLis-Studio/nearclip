import Foundation

/// A link from the widget, the control or the Shortcuts actions (DESIGN.md §7.4).
enum QuickLink: Equatable, Sendable {
    /// `nearclip://copy?id=<clip id>`: copy that history item on this device.
    case copy(id: String)
    /// `nearclip://send-clipboard`: send what is on the clipboard to the other devices.
    case sendClipboard
}

enum QuickLinks {
    /// The quick link in `url`, or nil for every other link (`nearclip://pair` keeps going to pairing, PROTOCOL.md §5.1).
    static func parse(_ url: URL) -> QuickLink? {
        guard url.scheme?.lowercased() == "nearclip",
              let comps = URLComponents(url: url, resolvingAgainstBaseURL: false),
              comps.path.isEmpty || comps.path == "/" else { return nil }
        switch comps.host?.lowercased() {
        case "copy":
            guard let id = comps.queryItems?.first(where: { $0.name == "id" })?.value?
                .trimmingCharacters(in: .whitespacesAndNewlines), !id.isEmpty else { return nil }
            // Clip ids are lowercase UUIDs (PROTOCOL.md §0).
            return .copy(id: id.lowercased())
        case "send-clipboard":
            return .sendClipboard
        default:
            return nil
        }
    }

    static func copyURL(id: String) -> URL {
        var c = URLComponents()
        c.scheme = "nearclip"
        c.host = "copy"
        c.queryItems = [URLQueryItem(name: "id", value: id)]
        return c.url ?? URL(string: "nearclip://copy")!
    }

    static let sendClipboardURL = URL(string: "nearclip://send-clipboard")!
}
