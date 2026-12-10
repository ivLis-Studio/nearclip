import SwiftUI
import WidgetKit

extension Color {
    /// Iris, the accent (DESIGN.md §2).
    static let iris = Color(UIColor { traits in
        traits.userInterfaceStyle == .dark
            ? UIColor(red: 0x8B / 255, green: 0x96 / 255, blue: 1, alpha: 1)
            : UIColor(red: 0x4C / 255, green: 0x5B / 255, blue: 0xF5 / 255, alpha: 1)
    })
}

private final class WidgetBundleToken {}

extension Bundle {
    /// The widget extension (the render tests build these views into their own bundle).
    static let widget = Bundle(for: WidgetBundleToken.self)
}

struct RecentWidgetView: View {
    @Environment(\.widgetFamily) private var family
    var entry: RecentEntry

    var body: some View {
        RecentContent(family: family, entry: entry)
            .containerBackground(for: .widget) {
                if family != .accessoryRectangular { Color(.secondarySystemGroupedBackground) }
            }
    }
}

/// The widget for one family, without its container background. Item contents are privacy sensitive, so they are
/// redacted while the device is locked (Lock Screen, StandBy).
struct RecentContent: View {
    var family: WidgetFamily
    var entry: RecentEntry

    var body: some View {
        if entry.feed?.locked == true {
            RecentMessage(family: family, locked: true)
        } else if let items = entry.feed?.items, let newest = items.first {
            switch family {
            case .systemMedium:
                RecentList(items: Array(items.prefix(WidgetFeed.maxItems)), now: entry.date)
            case .accessoryRectangular:
                RecentLockScreenItem(item: newest)
                    .widgetURL(QuickLinks.copyURL(id: newest.id))
            default:
                RecentCard(item: newest, now: entry.date)
                    .widgetURL(QuickLinks.copyURL(id: newest.id))
            }
        } else {
            RecentMessage(family: family, locked: false)
        }
    }
}

/// "No items yet", or "Nearclip is locked" without any contents.
struct RecentMessage: View {
    var family: WidgetFamily
    var locked: Bool

    private var message: Text {
        locked ? Text("Nearclip is locked", bundle: .widget) : Text("No items yet", bundle: .widget)
    }

    var body: some View {
        if family == .accessoryRectangular {
            VStack(alignment: .leading, spacing: 1) {
                if locked {
                    Image(systemName: "lock.fill")
                        .font(.headline)
                        .widgetAccentable()
                } else {
                    RecentLockScreenHeader()
                }
                message
                    .font(.body)
                    .lineLimit(2)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        } else {
            VStack(spacing: 8) {
                if locked {
                    // Locked surfaces show the app icon (DESIGN.md §7.3).
                    Image("BrandMark", bundle: .widget)
                        .resizable()
                        .frame(width: 40, height: 40)
                        .clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
                } else {
                    Image(systemName: "doc.on.clipboard")
                        .font(.title2)
                        .foregroundStyle(Color.iris)
                        .widgetAccentable()
                }
                message
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }
}

struct RecentHeader: View {
    var body: some View {
        HStack(spacing: 4) {
            Image(systemName: "doc.on.clipboard.fill")
            Text("Recent", bundle: .widget)
        }
        .font(.caption.weight(.semibold))
        .foregroundStyle(Color.iris)
        .lineLimit(1)
        .widgetAccentable()
    }
}

/// systemSmall: the newest item.
struct RecentCard: View {
    var item: WidgetFeed.Item
    var now: Date

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            RecentHeader()
            Group {
                if item.isImage {
                    VStack(alignment: .leading, spacing: 4) {
                        Image(systemName: "photo")
                            .font(.title2)
                            .foregroundStyle(.secondary)
                        Text("Image", bundle: .widget)
                            .font(.subheadline.weight(.medium))
                    }
                } else if let url = item.link {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: url.host(percentEncoded: false) ?? url.absoluteString)
                            .font(.subheadline.weight(.semibold))
                            .lineLimit(1)
                            .minimumScaleFactor(0.8)
                            .truncationMode(.middle)
                        if url.path(percentEncoded: false).count > 1 {
                            Text(verbatim: url.path(percentEncoded: false))
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                                .lineLimit(3)
                        }
                    }
                } else {
                    Text(verbatim: item.preview(lines: 5))
                        .font(.subheadline)
                        .lineLimit(5)
                }
            }
            .privacySensitive()
            Spacer(minLength: 0)
            RecentSource(item: item, now: now)
                .privacySensitive()
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .accessibilityElement(children: .combine)
        .accessibilityHint(Text("Copies to the clipboard", bundle: .widget))
    }
}

/// systemMedium: the three newest items; each opens `nearclip://copy`.
struct RecentList: View {
    var items: [WidgetFeed.Item]
    var now: Date

    var body: some View {
        VStack(alignment: .leading, spacing: 7) {
            RecentHeader()
            ForEach(items) { item in
                Link(destination: QuickLinks.copyURL(id: item.id)) {
                    RecentRow(item: item, now: now)
                }
            }
            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
    }
}

struct RecentRow: View {
    var item: WidgetFeed.Item
    var now: Date

    var body: some View {
        HStack(spacing: 10) {
            RecentTile(item: item)
            VStack(alignment: .leading, spacing: 1) {
                RecentTitle(item: item)
                    .font(.subheadline)
                    .lineLimit(1)
                RecentSource(item: item, now: now)
            }
            .privacySensitive()
            Spacer(minLength: 0)
        }
        // A Link would tint its label.
        .foregroundStyle(Color.primary)
        .accessibilityElement(children: .combine)
        .accessibilityHint(Text("Copies to the clipboard", bundle: .widget))
    }
}

/// The kind of an item, as the history list shows it.
struct RecentTile: View {
    var item: WidgetFeed.Item

    var body: some View {
        let link = item.link != nil
        RoundedRectangle(cornerRadius: 8, style: .continuous)
            .fill(link ? Color.iris.opacity(0.13) : Color(.tertiarySystemFill))
            .frame(width: 30, height: 30)
            .overlay {
                Image(systemName: item.isImage ? "photo" : link ? "link" : "text.alignleft")
                    .font(.system(size: 13, weight: .medium))
                    .foregroundStyle(link ? Color.iris : Color.secondary)
                    .widgetAccentable()
            }
    }
}

/// One line: the text, a link without its scheme, or "Image".
struct RecentTitle: View {
    var item: WidgetFeed.Item

    var body: some View {
        if item.isImage {
            Text("Image", bundle: .widget)
        } else if let url = item.link {
            let path = url.path(percentEncoded: false)
            Text(verbatim: url.host(percentEncoded: false) ?? "").fontWeight(.semibold)
                + Text(verbatim: path.count > 1 ? path : "").foregroundStyle(.secondary)
        } else {
            Text(verbatim: item.preview(lines: 3, separator: " "))
        }
    }
}

/// "MacBook Pro · 2 min. ago".
struct RecentSource: View {
    var item: WidgetFeed.Item
    var now: Date
    @Environment(\.locale) private var locale

    var body: some View {
        HStack(spacing: 3) {
            if !item.from.isEmpty {
                Text(verbatim: item.from).lineLimit(1)
                Text(verbatim: "·")
            }
            RecentTime.text(item.date, now: now, locale: locale)
                .lineLimit(1)
                .layoutPriority(1)
        }
        .font(.caption2)
        .foregroundStyle(.secondary)
    }
}

struct RecentLockScreenHeader: View {
    var body: some View {
        HStack(spacing: 3) {
            Image(systemName: "doc.on.clipboard.fill")
            Text(verbatim: "Nearclip")
        }
        .font(.headline)
        .lineLimit(1)
        .widgetAccentable()
    }
}

/// accessoryRectangular: the newest item on the Lock Screen (no time: "Nearclip" keeps the line).
struct RecentLockScreenItem: View {
    var item: WidgetFeed.Item

    var body: some View {
        VStack(alignment: .leading, spacing: 1) {
            RecentLockScreenHeader()
            Group {
                if item.isImage {
                    Label { Text("Image", bundle: .widget) } icon: { Image(systemName: "photo") }
                } else if let url = item.link {
                    VStack(alignment: .leading, spacing: 0) {
                        Text(verbatim: url.host(percentEncoded: false) ?? "")
                            .fontWeight(.semibold)
                            .lineLimit(1)
                            .truncationMode(.middle)
                        if url.path(percentEncoded: false).count > 1 {
                            Text(verbatim: url.path(percentEncoded: false))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                    }
                } else {
                    Text(verbatim: item.preview(lines: 2))
                }
            }
            .font(.body)
            .lineLimit(2)
            .privacySensitive()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
        .accessibilityHint(Text("Copies to the clipboard", bundle: .widget))
    }
}

enum RecentTime {
    /// "Just now", "2 min. ago", "yesterday": times as history shows them.
    static func text(_ date: Date, now: Date, locale: Locale) -> Text {
        guard now.timeIntervalSince(date) >= 45 else { return Text("Just now", bundle: .widget) }
        let f = RelativeDateTimeFormatter()
        f.unitsStyle = .short
        f.dateTimeStyle = .named
        f.locale = shownLocale(locale)
        return Text(verbatim: f.localizedString(for: date, relativeTo: now))
    }

    /// Times in the widget's language (English or Korean).
    private static func shownLocale(_ locale: Locale) -> Locale {
        if let code = locale.language.languageCode?.identifier, code == "en" || code == "ko" { return locale }
        return Locale(identifier: Bundle.widget.preferredLocalizations.first ?? "en")
    }
}

extension WidgetFeed.Item {
    /// The first non-empty lines, trimmed, as history previews a text.
    func preview(lines: Int, separator: String = "\n") -> String {
        (text ?? "").split(omittingEmptySubsequences: true, whereSeparator: \.isNewline)
            .prefix(lines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .joined(separator: separator)
    }

    /// An http(s) link reads as a link.
    var link: URL? {
        guard let t = text?.trimmingCharacters(in: .whitespacesAndNewlines), !t.contains(where: \.isWhitespace),
              let url = URL(string: t), let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https",
              url.host(percentEncoded: false) != nil else { return nil }
        return url
    }
}
