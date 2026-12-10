import Foundation
import WidgetKit

/// The App Group of the app, the share extension and the widget extension (DESIGN.md §7.4).
enum AppGroup {
    static let id = "group.studio.ivlis.nearclip"
    static var container: URL? { FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: id) }
}

/// What the "Recent" widget shows (DESIGN.md §7.4): `widget-feed.json` in the App Group container,
///
///     {"v":1,"updatedAt":<ms>,"locked":<bool>,"items":[{"id":"…","kind":"text|image","text":"…","from":"…","ts":<ms>}]}
///
/// with the newest history items first, at most three, `text` cut to 300 characters (null for images). The app leaves
/// out verification codes and sensitive items (PROTOCOL.md §12.6). `locked` mirrors App lock; a locked feed has no items.
struct WidgetFeed: Codable, Equatable, Sendable {
    static let maxItems = 3
    static let maxText = 300
    static var fileURL: URL? { AppGroup.container?.appendingPathComponent("widget-feed.json") }

    struct Item: Codable, Equatable, Identifiable, Sendable {
        static let text = "text"
        static let image = "image"

        /// The clip id; `nearclip://copy?id=` copies it (QuickLinks).
        var id: String
        /// `text` or `image`.
        var kind: String
        var text: String?
        /// Name of the device it was copied on.
        var from: String
        /// Local ordering time (PROTOCOL.md §6.1).
        var ts: Int64

        init(id: String, kind: String, text: String?, from: String, ts: Int64) {
            self.id = id; self.kind = kind; self.text = text; self.from = from; self.ts = ts
        }

        var isImage: Bool { kind == Self.image }
        var date: Date { Date(timeIntervalSince1970: TimeInterval(ts) / 1000) }

        private enum CodingKeys: String, CodingKey { case id, kind, text, from, ts }

        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            id = try c.decode(String.self, forKey: .id)
            kind = try c.decodeIfPresent(String.self, forKey: .kind) ?? Self.text
            text = try c.decodeIfPresent(String.self, forKey: .text)
            from = try c.decodeIfPresent(String.self, forKey: .from) ?? ""
            ts = try c.decodeIfPresent(Int64.self, forKey: .ts) ?? 0
        }

        /// `text` is written as null for images, as the feed has it.
        func encode(to encoder: Encoder) throws {
            var c = encoder.container(keyedBy: CodingKeys.self)
            try c.encode(id, forKey: .id)
            try c.encode(kind, forKey: .kind)
            try c.encode(text, forKey: .text)
            try c.encode(from, forKey: .from)
            try c.encode(ts, forKey: .ts)
        }
    }

    var v = 1
    var updatedAt: Int64
    var locked: Bool
    var items: [Item]

    /// The feed the app published last; nil before it published one.
    static func read(from url: URL? = fileURL) -> WidgetFeed? {
        guard let url, let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONDecoder().decode(WidgetFeed.self, from: data)
    }

    /// The feed last written to (or found in) each file, so an unchanged feed is neither written nor reloaded.
    @MainActor private static var published: [URL: WidgetFeed] = [:]

    /// Publishes `items` (newest first, without verification codes and sensitive items) and whether App lock is on.
    /// Writes the file atomically and reloads the widget only when the items or `locked` changed; returns whether they did.
    @MainActor @discardableResult
    static func publish(items: [Item], locked: Bool, to url: URL? = fileURL,
                        reload: () -> Void = { WidgetCenter.shared.reloadAllTimelines() }) -> Bool {
        guard let url else { return false }
        let shown: [Item] = locked ? [] : items.prefix(maxItems).map { item in
            var item = item
            item.text = item.isImage ? nil : item.text.map { String($0.prefix(maxText)) }
            return item
        }
        if let last = published[url] ?? read(from: url), last.locked == locked, last.items == shown {
            published[url] = last
            return false
        }
        let feed = WidgetFeed(updatedAt: Int64((Date().timeIntervalSince1970 * 1000).rounded()), locked: locked, items: shown)
        do {
            try JSONEncoder().encode(feed).write(to: url, options: .atomic)
        } catch {
            return false
        }
        published[url] = feed
        reload()
        return true
    }
}
