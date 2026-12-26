#if !APPSTORE
import SwiftUI

/// A new version, as the first thing on the page General, and how far it has come (DESIGN.md §12.3).
struct UpdateCard: View {
    let updater: Updater

    var body: some View {
        if updater.release != nil || updater.state == .done || problem != nil {
            HStack(spacing: 14) {
                Image(systemName: symbol.name).font(.system(size: 26)).foregroundStyle(symbol.color).accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 4) {
                    title.font(.system(size: 13.5, weight: .semibold)).accessibilityIdentifier("update.title")
                    detail.font(.system(size: 11.5)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                button
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 14)
            .settingsCard()
        }
    }

    private var problem: Updater.Problem? { if case .failed(let problem) = updater.state { return problem } else { return nil } }

    private var symbol: (name: String, color: Color) {
        if updater.state == .done { return ("checkmark.circle.fill", Brand.online) }
        return problem == nil ? ("arrow.down.circle.fill", Brand.iris) : ("exclamationmark.triangle.fill", Brand.warning)
    }

    private var title: Text {
        if updater.state == .done { return Text("Updated to \(MacSystem.appVersion)") }
        return updater.release.map { Text("Nearclip \($0.version.description) is available") } ?? Text("Check for updates")
    }

    @ViewBuilder
    private var detail: some View {
        switch updater.state {
        case .loading(let received):
            let size = updater.release?.size ?? received
            Text("Downloading… \(Format.bytes(Int(received)) + " / " + Format.bytes(Int(size)))").monospacedDigit()
            ProgressView(value: Double(min(received, size)), total: Double(max(size, 1))).tint(Brand.iris)
        case .installing:
            Text("Installing…")
            ProgressView().progressViewStyle(.linear).tint(Brand.iris)
        case .failed(let problem):
            switch problem {
            case .untrusted: Text("The download couldn’t be verified, so it was deleted.")
            case .place: Text("Move Nearclip to the Applications folder and try again.")
            case .other: Text("The update didn’t work. This version stays as it is.")
            }
            page("Download it yourself")
        case .done:
            page("What’s new")
        default:
            Text("Nearclip downloads and checks it, then starts again.")
            page("What’s new")
        }
    }

    private func page(_ title: LocalizedStringKey) -> some View { Link(title, destination: updater.page).foregroundStyle(Brand.iris) }

    @ViewBuilder
    private var button: some View {
        switch updater.state {
        case .loading: Button("Cancel") { updater.cancel() }.accessibilityIdentifier("update.cancel")
        case .installing, .done: EmptyView()
        case .failed: if updater.release != nil { Button("Try again") { updater.update() }.accessibilityIdentifier("update.again") }
        default: Button("Update") { updater.update() }.buttonStyle(.borderedProminent).tint(Brand.irisFill).accessibilityIdentifier("update.now")
        }
    }
}

/// Looks for a new version when the page opens and when the user asks for it.
struct UpdateStatus: View {
    let updater: Updater

    var body: some View {
        VStack(spacing: 8) {
            Button("Check for updates") { updater.look() }.disabled(updater.state == .looking)
            if updater.state == .unknown {
                Text("Couldn’t check for updates. Try again later.").font(.caption).foregroundStyle(.secondary)
            } else if updater.state == .current, updater.release == nil {
                Text("You’re up to date").font(.caption).foregroundStyle(.secondary)
            }
        }
        // Here and not at the card, which is not there before something is found.
        .onAppear(perform: updater.lookAgain)
    }
}
#endif
