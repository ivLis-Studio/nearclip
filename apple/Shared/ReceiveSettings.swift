import NearclipKit
import SwiftUI

/// Where received files go and which ones come without asking (DESIGN.md §9.13, §9.14).
struct ReceiveSettings: View {
    let model: AppModel

    private static let megabyte: Int64 = 1_000_000

    var body: some View {
        Section {
            folderRow
                #if os(macOS)
                .settingsDialogs(model)
                #endif
            if model.filesFolder.isMissing, let name = model.filesFolder.name {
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
        .onAppear { model.filesFolder.tryAgain(model.fileTransfers) }
        Section {
            Picker("On Wi-Fi or Ethernet", selection: limit(\.receiveWifi)) {
                Text("Always ask").tag(0 as Int64)
                sizes([10, 30, 100, 1000])
                Text("Any size").tag(-1 as Int64)
            }
            .accessibilityIdentifier("settings.receiveWifi")
            Picker(Self.meteredTitle, selection: limit(\.receiveMobile)) {
                Text("Wait for Wi-Fi").tag(0 as Int64)
                sizes([10, 30, 100])
                Text("Same as on Wi-Fi").tag(-1 as Int64)
            }
            .accessibilityIdentifier("settings.receiveMobile")
        } header: {
            Text("Receive files without asking")
        } footer: {
            Text("Larger files wait until you accept them. Devices on the same network use no mobile data.")
        }
    }

    #if os(macOS)
    private static let meteredTitle: LocalizedStringKey = "On a hotspot or metered connection"
    #else
    private static let meteredTitle: LocalizedStringKey = "On mobile data"
    #endif

    private var folderRow: some View {
        LabeledContent {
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
        } label: {
            Text("Save received files to")
            Text("Files other devices send are saved there right away.")
        }
    }

    #if os(macOS)
    private func open() {
        Task { if let folder = await model.filesFolder.open() { NSWorkspace.shared.open(folder) } }
    }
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
