import SwiftUI
import WidgetKit
import XCTest

/// Renders the "Recent" widget (DESIGN.md §7.4) for review: small, medium and Lock Screen, in light and dark, English and
/// Korean, with items, empty, locked, and redacted as on a locked device. Set NC_WIDGET_RENDERS to the folder for the
/// PNGs (TEST_RUNNER_NC_WIDGET_RENDERS with xcodebuild); without it the test is skipped.
@MainActor
final class WidgetRenderTests: XCTestCase {
    private let now = Date(timeIntervalSince1970: 1_792_800_000)

    func testRenderRecentWidget() throws {
        guard let path = ProcessInfo.processInfo.environment["NC_WIDGET_RENDERS"], !path.isEmpty else {
            throw XCTSkip("Set NC_WIDGET_RENDERS to a folder to render the widget.")
        }
        let out = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        for lang in ["en", "ko"] {
            for scheme in [ColorScheme.light, .dark] {
                let renderer = ImageRenderer(content: sheet(lang)
                    .environment(\.locale, Locale(identifier: lang))
                    .environment(\.colorScheme, scheme))
                renderer.scale = 2
                let png = try XCTUnwrap(renderer.uiImage?.pngData(), "nothing rendered")
                try png.write(to: out.appendingPathComponent("recent-\(lang)-\(scheme == .dark ? "dark" : "light").png"))
            }
        }
    }

    /// Items 0 (a text, 70 s old), 1 (a link, 15 min) and 2 (an image, 3 h) in the given order.
    private func entry(_ lang: String, _ order: [Int] = [0, 1, 2], locked: Bool = false) -> RecentEntry {
        let ms = Int64(now.timeIntervalSince1970 * 1000)
        let text = lang == "ko"
            ? "목요일 회의 메모\n4분기 슬라이드와 서명한 계약서를 챙기고, 회의실은 3층 큰 방으로 예약해 주세요."
            : "Notes for Thursday\nBring the Q4 slides and the signed contract, and book the big room on the third floor."
        let all = [
            WidgetFeed.Item(id: "1", kind: WidgetFeed.Item.text, text: text, from: "MacBook Pro", ts: ms - 70_000),
            WidgetFeed.Item(id: "2", kind: WidgetFeed.Item.text, text: "https://ivlis-studio.github.io/nearclip/privacy.html",
                            from: "iPad", ts: ms - 900_000),
            WidgetFeed.Item(id: "3", kind: WidgetFeed.Item.image, text: nil, from: "Windows PC", ts: ms - 10_800_000),
        ]
        return RecentEntry(date: now, feed: WidgetFeed(updatedAt: ms, locked: locked, items: locked ? [] : order.map { all[$0] }))
    }

    private func sheet(_ lang: String) -> some View {
        let full = entry(lang)
        let empty = RecentEntry(date: now, feed: nil)
        let locked = entry(lang, locked: true)
        return VStack(alignment: .leading, spacing: 20) {
            HStack(alignment: .top, spacing: 20) {
                home(.systemSmall, full)
                home(.systemSmall, entry(lang, [1, 2, 0]))
                home(.systemSmall, entry(lang, [2, 0, 1]))
                home(.systemSmall, empty)
                home(.systemSmall, locked)
            }
            HStack(alignment: .top, spacing: 20) {
                home(.systemMedium, full)
                home(.systemMedium, entry(lang, [1]))
            }
            HStack(alignment: .top, spacing: 20) {
                home(.systemMedium, locked)
                home(.systemMedium, empty)
            }
            HStack(alignment: .top, spacing: 20) {
                home(.systemSmall, full, redacted: true)
                home(.systemMedium, full, redacted: true)
            }
            HStack(alignment: .top, spacing: 14) {
                lockScreen(full)
                lockScreen(entry(lang, [1, 0, 2]))
                lockScreen(entry(lang, [2, 0, 1]))
                lockScreen(full, redacted: true)
            }
            HStack(alignment: .top, spacing: 14) {
                lockScreen(empty)
                lockScreen(locked)
            }
        }
        .padding(24)
        .background(Color(.systemGroupedBackground))
    }

    /// A Home Screen widget on a 6.1" iPhone (158 pt small, 338 pt medium, 16 pt margins).
    private func home(_ family: WidgetFamily, _ entry: RecentEntry, redacted: Bool = false) -> some View {
        RecentContent(family: family, entry: entry)
            .padding(16)
            .frame(width: family == .systemMedium ? 338 : 158, height: 158)
            .background(Color(.secondarySystemGroupedBackground))
            .clipShape(RoundedRectangle(cornerRadius: 22, style: .continuous))
            .redacted(reason: redacted ? .privacy : [])
    }

    /// The Lock Screen draws accessory widgets in white over the wallpaper.
    private func lockScreen(_ entry: RecentEntry, redacted: Bool = false) -> some View {
        RecentContent(family: .accessoryRectangular, entry: entry)
            .frame(width: 160, height: 72)
            .redacted(reason: redacted ? .privacy : [])
            .foregroundStyle(.white)
            .environment(\.colorScheme, .dark)
            .padding(10)
            .background(LinearGradient(colors: [Color(red: 0.16, green: 0.2, blue: 0.45), Color(red: 0.35, green: 0.25, blue: 0.5)],
                                       startPoint: .topLeading, endPoint: .bottomTrailing),
                        in: RoundedRectangle(cornerRadius: 14, style: .continuous))
    }
}
