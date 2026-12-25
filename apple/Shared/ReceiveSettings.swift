import NearclipKit
import SwiftUI

/// "Can’t save to Downloads…"
struct MissingFolderNote: View {
    let name: String

    var body: some View {
        Label {
            Text("Can’t save to \(name). New files stay in Nearclip until it works again.")
        } icon: {
            Image(systemName: "exclamationmark.triangle.fill")
        }
        .font(.callout)
        .foregroundStyle(Brand.warning)
        .accessibilityIdentifier("settings.filesFolderMissing")
    }
}

struct FilesFolderMenu: View {
    let model: AppModel

    var body: some View {
        Menu {
            Button("In Nearclip") { model.filesFolder.remove() }
            Button("Choose a folder…") { model.settingsDialog = .chooseFolder }
            #if os(macOS)
            if model.filesFolder.name != nil {
                Divider()
                Button("Open folder", action: open)
            }
            #endif
        } label: {
            HStack(spacing: 4) {
                if let name = model.filesFolder.name { Text(verbatim: name) } else { Text("In Nearclip") }
                #if os(iOS)
                // Like the pickers below. A Mac draws it itself.
                Image(systemName: "chevron.up.chevron.down").font(.footnote)
                #endif
            }
        }
        .fixedSize()
        .accessibilityIdentifier("settings.filesFolder")
    }

    #if os(macOS)
    private func open() {
        Task { if let folder = await model.filesFolder.open() { NSWorkspace.shared.open(folder) } }
    }
    #endif
}

/// The largest files that are taken without asking, on Wi-Fi or on a connection that costs something.
struct ReceiveLimitPicker: View {
    let model: AppModel
    let isMetered: Bool
    private static let megabyte: Int64 = 1_000_000

    var body: some View {
        if isMetered {
            Picker(Self.meteredTitle, selection: limit(\.receiveMobile)) {
                Text("Wait for Wi-Fi").tag(0 as Int64)
                sizes([10, 30, 100])
                Text("Same as on Wi-Fi").tag(-1 as Int64)
            }
            .accessibilityIdentifier("settings.receiveMobile")
        } else {
            Picker("On Wi-Fi or Ethernet", selection: limit(\.receiveWifi)) {
                Text("Always ask").tag(0 as Int64)
                sizes([10, 30, 100, 1000])
                Text("Any size").tag(-1 as Int64)
            }
            .accessibilityIdentifier("settings.receiveWifi")
        }
    }

    #if os(macOS)
    private static let meteredTitle: LocalizedStringKey = "On a hotspot or metered connection"
    #else
    private static let meteredTitle: LocalizedStringKey = "On mobile data"
    #endif

    private func sizes(_ megabytes: [Int64]) -> some View {
        ForEach(megabytes, id: \.self) { n in
            Text("Up to \(ByteCountFormatter.string(fromByteCount: n * Self.megabyte, countStyle: .file))").tag(n * Self.megabyte)
        }
    }

    /// -1 stands for any size, because a picker cannot tell nil from nothing chosen.
    private func limit(_ key: ReferenceWritableKeyPath<AppSettings, Int64?>) -> Binding<Int64> {
        Binding {
            model.settings[keyPath: key] ?? -1
        } set: { value in
            model.settings[keyPath: key] = value < 0 ? nil : value
            model.setReceiveLimits(wifi: model.settings.receiveWifi, mobile: model.settings.receiveMobile)
        }
    }
}
