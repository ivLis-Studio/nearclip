import NearclipKit
import SafariServices
import SwiftUI

struct SettingsView: View {
    let env: AppEnvironment
    @Environment(\.dismiss) private var dismiss
    @State private var confirmClear = false
    /// The rule being made or changed (DESIGN.md §11.4).
    @State private var rule: RuleDraft?

    var body: some View {
        let model = env.model
        @Bindable var settings = model.settings
        NavigationStack {
            Form {
                Section {
                    Toggle("Pause syncing", isOn: Binding(get: { settings.paused }, set: { model.setPaused($0) }))
                    if settings.paused {
                        Menu {
                            PauseChoices(model: model)
                        } label: {
                            HStack {
                                if model.pauseEnd != nil { Text(verbatim: model.pausedText) } else { Text("Until I turn it back on") }
                                Spacer()
                                Image(systemName: "chevron.up.chevron.down").font(.footnote)
                            }
                        }
                        .accessibilityIdentifier("settings.pauseLength")
                    }
                    Toggle("Copy incoming clips automatically", isOn: $settings.autoApply)
                    Toggle("Sync images", isOn: Binding(get: { settings.syncImages }, set: { model.setSyncImages($0) }))
                    CopiedFilesToggle(model: model)
                    LinkAndPhotoToggles(model: model)
                } header: {
                    Text("Sync")
                } footer: {
                    Text("iPhone and iPad sync while Nearclip is open. Open the app to catch up.")
                }
                ReceiveSections(model: model)
                PrivacySection(model: model)
                if model.remoteAvailable { RemoteSection(model: model) }
                Section {
                    NearbyToggle(model: model)
                    if NearbyStatus.isNeeded(model) {
                        NearbyStatus(model: model) { if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) } }.font(.subheadline)
                    }
                }
                CodeSection()
                Section {
                    Toggle(isOn: $settings.copyLatestOnOpen) {
                        Text("Copy the newest clip")
                        Text("From another device, if it arrived in the last 10 minutes.")
                    }
                    Toggle(isOn: $settings.sendOnOpen) {
                        Text("Send what you copied automatically")
                        Text("Otherwise use the Paste button.")
                    }
                    if settings.sendOnOpen {
                        Button {
                            if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) }
                        } label: {
                            Label("Allow “Paste from Other Apps”", systemImage: "arrow.up.forward.app")
                        }
                    }
                } header: {
                    Text("When Nearclip opens")
                } footer: {
                    if settings.sendOnOpen {
                        // iOS 18 moved the settings of installed apps under Settings › Apps.
                        if #available(iOS 18, *) {
                            Text("In Settings › Apps › Nearclip › Paste from Other Apps, choose Allow — otherwise iOS asks every time.")
                        } else {
                            Text("In Settings › Nearclip › Paste from Other Apps, choose Allow — otherwise iOS asks every time.")
                        }
                    }
                }
                Section {
                    if EarlierHistoryNote.isNeeded(model, isInSettings: true) { EarlierHistoryNote(model: model, isInSettings: true).font(.subheadline) }
                    RetentionPicker(model: model, isForImages: false)
                    RetentionPicker(model: model, isForImages: true)
                    HistoryToggles(model: model)
                    Button("Clear History…", role: .destructive) { confirmClear = true }
                        .disabled(model.items.isEmpty)
                } header: {
                    Text("History")
                } footer: {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("Pinned items stay until you unpin them. The history keeps up to 10,000 texts and links and 1,000 images.")
                        Text("Clearing deletes unpinned clips on all of your devices.")
                    }
                }
                Section {
                    AutoFolderRows(model: model) { rule = $0 }
                } header: {
                    Text("Automatic folders")
                } footer: {
                    Text("What you copy goes into a folder by itself when it fits a rule. It gets pinned, so it stays until you delete it.")
                }
                BackupSection(model: model)
                StorageSection(model: model)
                Section {
                    LabeledContent("Version", value: IOSSystem.appVersion)
                    Label("Direct device-to-device", systemImage: "arrow.left.arrow.right")
                    Label("End-to-end encrypted", systemImage: "lock.fill")
                    NavigationLink("Open-source licenses") { LicensesView() }
                        .accessibilityIdentifier("about.licenses")
                } header: {
                    Text("About")
                } footer: {
                    Text(verbatim: "Nearclip · © 2026 ivLis Studio · MIT License")
                }
            }
            .navigationTitle("Settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("sheet.done") }
            }
            .confirmationDialog(Text("Clear history on all devices?"), isPresented: $confirmClear, titleVisibility: .visible) {
                Button("Clear", role: .destructive) { model.clearHistory() }
            } message: {
                Text("Pinned items stay.")
            }
            .sheet(isPresented: Binding(get: { model.tailnetLoginURL != nil }, set: { if !$0 { model.tailnetLoginURL = nil } })) {
                if let url = model.tailnetLoginURL { SafariView(url: url).ignoresSafeArea() }
            }
            .settingsDialogs(model)
            .sheet(item: $rule) { AutoFolderEditor(model: model, draft: $0) }
        }
    }
}

/// Remote connection through the embedded Tailscale node (DESIGN.md §4.7).
private struct RemoteSection: View {
    let model: AppModel

    var body: some View {
        Section {
            Toggle("Sync across networks", isOn: Binding(get: { model.settings.remoteEnabled }, set: { model.setRemoteEnabled($0) }))
                .accessibilityIdentifier("remote.toggle")
            if model.settings.remoteEnabled {
                let st = RemoteStatus(model)
                HStack(spacing: 12) {
                    Image(systemName: "globe")
                        .font(.system(size: 17, weight: .semibold))
                        .foregroundStyle(st.color)
                        .frame(width: 26)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: st.title).font(.subheadline.weight(.medium))
                        if let d = st.detail { Text(verbatim: d).font(.caption).foregroundStyle(.secondary).textSelection(.enabled) }
                    }
                    Spacer()
                    if st.busy { ProgressView() }
                }
                .accessibilityElement(children: .combine)
                .accessibilityIdentifier("remote.status")
                switch st.action {
                case .signIn:
                    Button { model.signInToTailscale() } label: {
                        Label("Sign in with Tailscale", systemImage: "person.badge.key.fill").font(.body.weight(.semibold))
                    }
                    .accessibilityIdentifier("remote.signin")
                case .retry:
                    Button("Try again") { model.retryRemote() }
                case .none:
                    EmptyView()
                }
                if st.canSignOut {
                    Button("Sign out of Tailscale", role: .destructive) { model.signOutOfTailscale() }
                }
            }
        } header: {
            Text("Remote connection")
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                Text("Keeps your devices connected on different networks — home, office or mobile data. Uses a free Tailscale account; clips stay end-to-end encrypted.")
                if model.settings.remoteEnabled, let hint = RemoteStatus(model).hint { Text(verbatim: hint) }
            }
        }
    }
}

/// In-app Safari for the Tailscale sign-in page; closes by itself once the node runs.
struct SafariView: UIViewControllerRepresentable {
    let url: URL

    func makeUIViewController(context: Context) -> SFSafariViewController {
        let vc = SFSafariViewController(url: url)
        vc.preferredControlTintColor = UIColor(Brand.iris)
        vc.dismissButtonStyle = .close
        return vc
    }

    func updateUIViewController(_ vc: SFSafariViewController, context: Context) {}
}

/// The software inside the embedded Tailscale node and its licenses (tailnet/notices/THIRD_PARTY_NOTICES.txt).
private struct LicensesView: View {
    @State private var notices: [OpenSourceNotice] = []

    var body: some View {
        List {
            Section {
                ForEach(OpenSourceNotice.mainComponents, id: \.name) { c in
                    LabeledContent {
                        Text(verbatim: c.license)
                    } label: {
                        Text(verbatim: c.name)
                        Text(verbatim: c.owner)
                    }
                    .accessibilityElement(children: .combine)
                }
            } header: {
                Text("Remote connection (Tailscale)")
            } footer: {
                Text("Remote connection runs an embedded Tailscale node, which includes this open-source software.")
            }
            Section("License texts") {
                ForEach(notices) { n in
                    NavigationLink {
                        NoticeView(notice: n)
                    } label: {
                        Text(verbatim: n.id).font(.callout).lineLimit(2)
                    }
                }
            }
        }
        .navigationTitle("Open-source licenses")
        .navigationBarTitleDisplayMode(.inline)
        .task { notices = OpenSourceNotice.load() }
    }
}

private struct NoticeView: View {
    let notice: OpenSourceNotice

    var body: some View {
        ScrollView {
            Text(verbatim: notice.reflowed)
                .font(.footnote)
                .foregroundStyle(.secondary)
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding()
        }
        .navigationTitle(Text(verbatim: notice.name))
        .navigationBarTitleDisplayMode(.inline)
    }
}

