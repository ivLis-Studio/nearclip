import NearclipKit
import SwiftUI

/// "Get the earlier history" for a device that was added without it, and how far that is (DESIGN.md §11.3). It stands above the history and in the
/// settings, and is nothing at all as a rule.
struct EarlierHistoryNote: View {
    let model: AppModel
    /// There it cannot be closed.
    var isInSettings = false
    /// In one line, above the row of cards.
    var isLow = false

    /// Whether there is anything to show.
    @MainActor
    static func isNeeded(_ model: AppModel, isInSettings: Bool = false) -> Bool {
        model.historyProgress != nil || model.isHistoryHere || model.lacksHistory && (isInSettings || !model.settings.historyOfferClosed)
    }

    var body: some View {
        if let progress = model.historyProgress {
            let layout = isLow ? AnyLayout(HStackLayout(spacing: 10)) : AnyLayout(VStackLayout(alignment: .leading, spacing: 6))
            layout {
                Text("Getting the history… \(progress.received.formatted()) of \(progress.total.formatted())").monospacedDigit()
                ProgressView(value: Double(progress.received), total: Double(max(progress.total, progress.received, 1)))
                    .progressViewStyle(.linear)
                    .tint(Brand.iris)
                    .frame(maxWidth: isLow ? 110 : nil)
            }
            .accessibilityElement(children: .combine)
            .accessibilityIdentifier("history.getting")
        } else if model.isHistoryHere {
            Label { Text("The whole history is here") } icon: { Image(systemName: "checkmark.circle.fill").foregroundStyle(Brand.online) }
                .accessibilityIdentifier("history.got")
        } else if Self.isNeeded(model, isInSettings: isInSettings) {
            HStack(spacing: 10) {
                Button(action: model.getWholeHistory) {
                    HStack(spacing: 10) {
                        Image(systemName: "arrow.down.circle.fill").imageScale(.large).foregroundStyle(Brand.iris)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Get the earlier history").fontWeight(.semibold)
                            if !isLow { Text("Everything your other devices still have from before this one was added.").foregroundStyle(.secondary) }
                        }
                        .multilineTextAlignment(.leading)
                        .fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 0)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(isLow ? Text("Everything your other devices still have from before this one was added.") : Text(verbatim: ""))
                .accessibilityIdentifier("history.get")
                if !isInSettings {
                    Button { withAnimation(.snappy(duration: 0.2)) { model.settings.historyOfferClosed = true } } label: {
                        Image(systemName: "xmark").imageScale(.small).foregroundStyle(.secondary).padding(4).contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(Text("Close"))
                }
            }
        }
    }
}
