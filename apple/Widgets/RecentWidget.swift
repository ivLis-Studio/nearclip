import SwiftUI
import WidgetKit

/// "Recent" (DESIGN.md §7.4): the newest item (small, Lock Screen) or the three newest (medium) from the feed the app
/// publishes (WidgetFeed). Tapping an item opens `nearclip://copy?id=…`, which copies it on this device.
struct RecentWidget: Widget {
    static let kind = "studio.ivlis.nearclip.recent"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: Self.kind, provider: RecentProvider()) { entry in
            RecentWidgetView(entry: entry)
        }
        .configurationDisplayName(Text("Recent", bundle: .widget))
        .description(Text("Your newest items. Tap one to copy it.", bundle: .widget))
        .supportedFamilies([.systemSmall, .systemMedium, .accessoryRectangular])
    }
}

struct RecentEntry: TimelineEntry {
    var date: Date
    /// nil until the app publishes a feed.
    var feed: WidgetFeed?
}

struct RecentProvider: TimelineProvider {
    func placeholder(in context: Context) -> RecentEntry {
        RecentEntry(date: Date(), feed: .sample(now: Date()))
    }

    func getSnapshot(in context: Context, completion: @escaping (RecentEntry) -> Void) {
        let now = Date()
        var feed = WidgetFeed.read()
        // The widget gallery shows examples until there is something to show.
        if context.isPreview, feed.map({ !$0.locked && $0.items.isEmpty }) ?? true { feed = .sample(now: now) }
        completion(RecentEntry(date: now, feed: feed))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<RecentEntry>) -> Void) {
        let feed = WidgetFeed.read()
        let dates = RecentEntry.dates(for: feed, from: Date())
        // The app reloads the widget when the feed changes; until then the entries keep "2 min ago" current.
        completion(Timeline(entries: dates.map { RecentEntry(date: $0, feed: feed) }, policy: dates.count > 1 ? .atEnd : .never))
    }
}

extension RecentEntry {
    /// When the times shown change: every minute while the newest item is under an hour old, every 15 minutes up to a
    /// day, hourly after that; for six hours.
    static func dates(for feed: WidgetFeed?, from now: Date, span: TimeInterval = 6 * 3600) -> [Date] {
        guard let feed, !feed.locked, let newest = feed.items.map(\.date).max() else { return [now] }
        var dates = [now]
        var t = now
        while true {
            let age = t.timeIntervalSince(newest)
            t += age < 3600 ? 60 : age < 86_400 ? 900 : 3600
            guard t.timeIntervalSince(now) <= span else { return dates }
            dates.append(t)
        }
    }
}

extension WidgetFeed {
    /// Examples for the widget gallery.
    static func sample(now: Date) -> WidgetFeed {
        let ms = Int64(now.timeIntervalSince1970 * 1000)
        return WidgetFeed(updatedAt: ms, locked: false, items: [
            Item(id: "sample-text", kind: Item.text, text: String(localized: "Copy here. Paste there.", bundle: .widget),
                 from: "Mac", ts: ms - 60_000),
            Item(id: "sample-link", kind: Item.text, text: "https://ivlis-studio.github.io/nearclip/", from: "iPad", ts: ms - 900_000),
            Item(id: "sample-image", kind: Item.image, text: nil, from: "Windows PC", ts: ms - 10_800_000),
        ])
    }
}
