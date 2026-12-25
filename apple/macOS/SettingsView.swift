import AppKit
import NearclipKit
import SwiftUI

struct SettingsView: View {
    let model: AppModel
    @Bindable var nav: SettingsNavigation
    let windows: WindowManager

    var body: some View {
        NavigationSplitView {
            List(SettingsPage.allCases, selection: $nav.page) { page in
                Label {
                    Text(page.title)
                } icon: {
                    Image(systemName: page.symbol)
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(.white)
                        .frame(width: 22, height: 22)
                        .background(RoundedRectangle(cornerRadius: 6, style: .continuous).fill(page.tint.gradient))
                }
                .tag(page)
                .padding(.vertical, 2)
            }
            .navigationSplitViewColumnWidth(min: 190, ideal: 200, max: 240)
            .toolbar(removing: .sidebarToggle)
        } detail: {
            Group {
                switch nav.page ?? .general {
                case .general: GeneralSettings(model: model, windows: windows)
                case .devices: DevicesSettings(model: model, windows: windows)
                case .privacy: PrivacySettings(model: model)
                case .history: HistorySettings(model: model, nav: nav)
                case .about: AboutSettings()
                }
            }
            .navigationTitle(Text((nav.page ?? .general).title))
        }
        .frame(minWidth: 700, minHeight: 480)
    }
}

// MARK: - General

private struct GeneralSettings: View {
    let model: AppModel
    let windows: WindowManager
    @State private var name = ""
    @State private var opensAtLogin = MacSystem.opensAtLogin
    @State private var loginError = false
    @State private var axTrusted = MacSystem.isAccessibilityTrusted

    var body: some View {
        @Bindable var settings = model.settings
        Form {
            Section {
                TextField("Name", text: $name)
                    .onSubmit { model.rename(name) }
            } header: {
                Text("This Mac")
            } footer: {
                Text("Your other devices see this name.").foregroundStyle(.secondary)
            }
            Section("Sync") {
                Toggle(isOn: Binding(get: { settings.paused }, set: { model.setPaused($0) })) {
                    Text("Pause syncing")
                    if model.pauseEnd != nil { Text(verbatim: model.pausedText) }
                }
                Toggle("Copy incoming clips automatically", isOn: $settings.autoApply)
                Toggle("Sync images", isOn: Binding(get: { settings.syncImages }, set: { model.setSyncImages($0) }))
                CopiedFilesToggles(model: model)
                LinkAndPhotoToggles(model: model)
            }
            ReceiveSettings(model: model)
            if model.remoteAvailable { RemoteSection(model: model) }
            Section("Mac") {
                Toggle("Open at login", isOn: Binding(get: { opensAtLogin }, set: { on in
                    if MacSystem.setOpensAtLogin(on) { opensAtLogin = on } else { loginError = true }
                }))
                LabeledContent("Show history") {
                    ShortcutRecorder(shortcuts: windows.shortcuts, owner: .history)
                }
                LabeledContent {
                    ShortcutRecorder(shortcuts: windows.shortcuts, owner: .queue, isOptional: true)
                } label: {
                    Text("Shortcut for pasting in order")
                    Text("Press it, copy several things, then paste as usual. Each paste takes the next one.")
                }
                // macOS only offers a share extension after the user turned it on (DESIGN.md §9.15).
                LabeledContent {
                    Button("Open System Settings") { MacSystem.openShareExtensions() }
                        .accessibilityIdentifier("settings.shareMenu")
                } label: {
                    Text("Share menu")
                    Text("Turn on Nearclip there once, then you can send from any app.")
                }
                Toggle("Show a notification when a clip arrives", isOn: $settings.showToasts)
                #if !APPSTORE
                Toggle(isOn: $settings.pasteAfterChoosing) {
                    Text("Paste after choosing from history")
                    Text("Nearclip presses ⌘V for you in the app you were using.")
                }
                if settings.pasteAfterChoosing && !axTrusted {
                    HStack {
                        Label("Needs Accessibility permission", systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(Brand.warning)
                        Spacer()
                        Button("Grant…") {
                            MacSystem.requestAccessibility()
                            MacSystem.openPrivacyPane("Privacy_Accessibility")
                        }
                    }
                }
                #endif
            }
        }
        .formStyle(.grouped)
        .onAppear { name = model.deviceName; axTrusted = MacSystem.isAccessibilityTrusted }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            axTrusted = MacSystem.isAccessibilityTrusted
            opensAtLogin = MacSystem.opensAtLogin
        }
        .onDisappear { model.rename(name) }
        .alert("Couldn't change the login item", isPresented: $loginError) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Move Nearclip to the Applications folder and try again.")
        }
    }
}

// MARK: - Devices

/// Remote connection through the embedded Tailscale node (DESIGN.md §4.7).
private struct RemoteSection: View {
    let model: AppModel

    var body: some View {
        Section {
            Toggle(isOn: Binding(get: { model.settings.remoteEnabled }, set: { model.setRemoteEnabled($0) })) {
                Text("Sync across networks")
                Text("Keeps your devices connected on different networks — home, office or mobile data. Uses a free Tailscale account; clips stay end-to-end encrypted.")
            }
            .accessibilityIdentifier("remote.toggle")
            if model.settings.remoteEnabled {
                let st = RemoteStatus(model)
                HStack(alignment: .center, spacing: 10) {
                    Image(systemName: "globe")
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(st.color)
                        .frame(width: 22)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: st.title).font(.system(size: 13, weight: .medium))
                        if let d = st.detail {
                            Text(verbatim: d).font(.system(size: 11.5)).foregroundStyle(.secondary).textSelection(.enabled)
                        }
                        if let h = st.hint {
                            Text(verbatim: h).font(.system(size: 11.5)).foregroundStyle(.secondary)
                        }
                    }
                    Spacer()
                    if st.busy { ProgressView().controlSize(.small) }
                    switch st.action {
                    case .signIn:
                        Button("Sign in with Tailscale") { model.signInToTailscale() }
                            .buttonStyle(.borderedProminent)
                            .tint(Brand.iris)
                            .accessibilityIdentifier("remote.signin")
                    case .retry:
                        Button("Try again") { model.retryRemote() }
                    case .none:
                        EmptyView()
                    }
                }
                .padding(.vertical, 2)
                .accessibilityElement(children: .contain)
                .accessibilityIdentifier("remote.status")
                if st.canSignOut {
                    HStack {
                        Spacer()
                        Button("Sign out of Tailscale") { model.signOutOfTailscale() }
                    }
                }
            }
        } header: {
            Text("Remote connection")
        }
    }
}

struct DeviceRow: View {
    let model: AppModel
    let member: MemberRecord
    var isSelf = false

    var body: some View {
        let online = isSelf || model.isOnline(member.id)
        let repair = !isSelf && model.repair[member.id] != nil
        HStack(spacing: 12) {
            Image(systemName: DeviceStyle.symbol(platform: member.platform, model: member.model))
                .font(.system(size: 17, weight: .regular))
                .foregroundStyle(online ? Brand.iris : Color.secondary)
                .frame(width: 34, height: 34)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Brand.iris.opacity(online ? 0.12 : 0.05)))
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(verbatim: member.name.isEmpty ? DeviceStyle.platformName(member.platform, model: member.model) : member.name)
                        .font(.system(size: 13, weight: .medium))
                    if isSelf {
                        Text("This Mac")
                            .font(.system(size: 10.5, weight: .semibold))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 1)
                            .background(Capsule().fill(Color.primary.opacity(0.07)))
                    }
                }
                HStack(spacing: 5) {
                    if !isSelf {
                        Circle().fill(online ? Brand.online : (repair ? Brand.warning : Color.secondary.opacity(0.5))).frame(width: 6, height: 6)
                        if repair {
                            Text("Reconnect needed").foregroundStyle(Brand.warning)
                        } else {
                            Text(verbatim: model.connectionText(member.id))
                        }
                        if let battery = model.batteries[member.id] { BatteryLabel(battery: battery) }
                        if model.route(member.id) == .remote {
                            Image(systemName: "globe").font(.system(size: 10, weight: .semibold))
                        }
                    } else {
                        Text(verbatim: DeviceStyle.platformName(member.platform, model: member.model))
                    }
                }
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                RuleSummary(model: model, device: member)
            }
            Spacer()
            if !isSelf {
                Text(verbatim: DeviceStyle.platformName(member.platform, model: member.model))
                    .font(.system(size: 11.5))
                    .foregroundStyle(.tertiary)
            }
        }
        .padding(.vertical, 2)
        .accessibilityElement(children: .combine)
    }
}

private struct DevicesSettings: View {
    let model: AppModel
    let windows: WindowManager
    @State private var confirmRemove: MemberRecord?
    @State private var syncMember: MemberRecord?
    @State private var showsOwnRule = false
    @State private var confirmLeave = false
    @State private var checking = false

    var body: some View {
        Form {
            Section("This Mac") {
                if let me = model.me {
                    HStack {
                        DeviceRow(model: model, member: me, isSelf: true)
                        Button { showsOwnRule = true } label: { Image(systemName: "slider.horizontal.3") }
                            .help(Text("What this device gets"))
                            .accessibilityLabel(Text("What this device gets"))
                            .accessibilityIdentifier("devices.ownRule")
                    }
                }
                LabeledContent("Address") {
                    Text(verbatim: model.addresses.first.map { "\($0) · \(model.port)" } ?? "—")
                        .textSelection(.enabled)
                        .foregroundStyle(.secondary)
                }
            }
            Section {
                if model.otherMembers.isEmpty {
                    HStack {
                        Image(systemName: "laptopcomputer.and.iphone").foregroundStyle(.tertiary)
                        Text("No other devices yet. Add your phone or another computer to start syncing.")
                            .foregroundStyle(.secondary)
                    }
                    .padding(.vertical, 4)
                }
                ForEach(model.otherMembers) { m in
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            DeviceRow(model: model, member: m)
                            Button { syncMember = m } label: { Image(systemName: "slider.horizontal.3") }
                                .help("Sync settings…")
                        }
                        // Missed a key rotation, or uses another key (PROTOCOL.md §12.8).
                        if let detail = model.repairDetail(m.id) {
                            HStack(alignment: .firstTextBaseline) {
                                Text(verbatim: detail)
                                    .font(.callout)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                                Spacer()
                                Button("Pair again") { windows.showAddDevice() }
                                    .accessibilityIdentifier("device.pairAgain")
                            }
                            .padding(.leading, 46)
                        }
                    }
                        .contextMenu {
                            Button("Sync settings…") { syncMember = m }
                            if !model.isOnline(m.id) { Button("Check connection") { checking = true } }
                            Button("Remove…", role: .destructive) { confirmRemove = m }
                        }
                        .swipeActions {
                            Button("Remove", role: .destructive) { confirmRemove = m }
                        }
                }
            } header: {
                Text("My devices")
            } footer: {
                HStack(alignment: .firstTextBaseline) {
                    if model.suggestsRemote {
                        Text("On another network? Turn on Remote connection.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                        Button("General…") { windows.nav.page = .general }
                            .buttonStyle(.link)
                    }
                    Spacer()
                    Button("Check connection") { checking = true }
                        .disabled(model.otherMembers.isEmpty)
                        .accessibilityIdentifier("devices.check")
                    Button {
                        windows.showAddDevice()
                    } label: {
                        Label("Add Device…", systemImage: "plus")
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.iris)
                }
                .padding(.top, 6)
            }
            Section {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Leave my devices")
                        Text("This Mac stops syncing and starts over with a new, empty group. History stays on this Mac.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button("Leave…", role: .destructive) { confirmLeave = true }
                        .disabled(model.otherMembers.isEmpty)
                }
            } header: {
                Text("Advanced")
            }
        }
        .formStyle(.grouped)
        .sheet(item: $syncMember) { DeviceSyncSettings(model: model, member: $0) }
        .sheet(isPresented: $showsOwnRule) { OwnRuleSettings(model: model) }
        .sheet(isPresented: $checking) {
            ConnectionCheckView(model: model, openSettings: { MacSystem.openPrivacyPane("Privacy_LocalNetwork") },
                                pairAgain: { windows.showAddDevice() })
        }
        .alert(item: $confirmRemove) { m in
            Alert(title: Text("Remove ‘\(m.name)’?"),
                  message: Text("It will stop syncing. Encryption keys will change. Devices that are offline or running an older version must be paired again."),
                  primaryButton: .destructive(Text("Remove")) { model.remove(m) },
                  secondaryButton: .cancel())
        }
        .alert("Leave your devices?", isPresented: $confirmLeave) {
            Button("Leave", role: .destructive) { model.leaveGroup() }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Your other devices will no longer sync with this Mac. You can add it again at any time.")
        }
    }
}

// MARK: - Privacy

private struct PrivacySettings: View {
    let model: AppModel
    @State private var access = MacSystem.clipboardAccess

    var body: some View {
        @Bindable var settings = model.settings
        Form {
            Section {
                SensitiveToggle(model: model)
                HideInCaptureToggle(model: model)
            }
            Section {
                AppLockSettings(model: model)
            }
            Section {
                HStack(alignment: .top, spacing: 12) {
                    Image(systemName: accessSymbol)
                        .font(.system(size: 20))
                        .foregroundStyle(accessColor)
                        .frame(width: 28)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(accessTitle).font(.system(size: 13, weight: .semibold))
                        Text("macOS asks before apps read the clipboard. Choose Always Allow for Nearclip in System Settings › Privacy & Security › Paste from Other Apps so your copies sync automatically.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Spacer()
                    Button("Open System Settings") { MacSystem.openPrivacyPane("Privacy_Pasteboard") }
                }
                .padding(.vertical, 4)
            } header: {
                Text("Clipboard access")
            }
            Section {
                Toggle(isOn: .constant(true)) {
                    Text("Skip passwords and private items")
                    Text("Items that password managers mark as private are never recorded or synced.")
                }
                .disabled(true)
            } header: {
                Text("Password managers")
            }
            Section {
                ForEach(settings.ignoredApps, id: \.self) { bundleId in
                    HStack(spacing: 10) {
                        AppIconView(bundleId: bundleId)
                        Text(verbatim: AppIconView.name(for: bundleId))
                        Spacer()
                        Button {
                            settings.ignoredApps.removeAll { $0 == bundleId }
                        } label: {
                            Image(systemName: "minus.circle.fill").foregroundStyle(.secondary)
                        }
                        .buttonStyle(.borderless)
                        .accessibilityLabel(Text("Remove"))
                    }
                }
                Button {
                    addApp()
                } label: {
                    Label("Add App…", systemImage: "plus")
                }
            } header: {
                Text("Ignore copies from these apps")
            }
            Section {
                Label {
                    Text("Your devices talk to each other directly on your local network. Everything is end-to-end encrypted with keys that only your devices hold — there is no server and no account.")
                        .foregroundStyle(.secondary)
                } icon: {
                    Image(systemName: "lock.shield.fill").foregroundStyle(Brand.iris)
                }
            } header: {
                Text("Encryption")
            }
        }
        .formStyle(.grouped)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            access = MacSystem.clipboardAccess
        }
        .onAppear { access = MacSystem.clipboardAccess }
    }

    private var accessTitle: String {
        switch access {
        case .allowed: return String(localized: "Nearclip can read what you copy")
        case .denied: return String(localized: "Clipboard access is blocked")
        case .ask: return String(localized: "macOS asks every time")
        case .notAsked: return String(localized: "Not set up yet")
        }
    }

    private var accessSymbol: String {
        switch access {
        case .allowed: return "checkmark.circle.fill"
        case .denied: return "xmark.octagon.fill"
        default: return "exclamationmark.circle.fill"
        }
    }

    private var accessColor: Color {
        switch access {
        case .allowed: return Brand.online
        case .denied: return .red
        default: return Brand.warning
        }
    }

    private func addApp() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.application]
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        panel.allowsMultipleSelection = true
        guard panel.runModal() == .OK else { return }
        for url in panel.urls {
            if let id = Bundle(url: url)?.bundleIdentifier, !model.settings.ignoredApps.contains(id) {
                model.settings.ignoredApps.append(id)
            }
        }
    }
}

struct AppIconView: View {
    let bundleId: String

    var body: some View {
        if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) {
            Image(nsImage: NSWorkspace.shared.icon(forFile: url.path))
                .resizable()
                .frame(width: 20, height: 20)
        } else {
            Image(systemName: "app.dashed").frame(width: 20, height: 20).foregroundStyle(.tertiary)
        }
    }

    static func name(for bundleId: String) -> String {
        guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) else { return bundleId }
        return FileManager.default.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: "")
    }
}

// MARK: - History

private struct HistorySettings: View {
    let model: AppModel
    @Bindable var nav: SettingsNavigation
    @State private var confirmClear = false

    var body: some View {
        Form {
            Section {
                RetentionPickers(model: model)
                LabeledContent("Clips") {
                    Text(verbatim: "\(model.items.count)").foregroundStyle(.secondary)
                }
                LabeledContent("Pinned") {
                    Text(verbatim: "\(model.items.filter(\.pinned).count)").foregroundStyle(.secondary)
                }
            } footer: {
                Text("Pinned clips are kept until you unpin them. History keeps at most 1,000 clips.").foregroundStyle(.secondary)
            }
            Section {
                ImageSearchToggle(model: model)
                LinkTitleAndAppToggles(model: model)
            }
            StorageSection(model: model)
            BackupSettings(model: model)
            Section {
                HStack {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Clear history")
                        Text("Deletes unpinned clips on all of your devices.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button("Clear…", role: .destructive) { confirmClear = true }
                        .disabled(model.items.isEmpty)
                }
            }
        }
        .formStyle(.grouped)
        .sheet(item: $nav.restoring) { RestoreSheet(model: model, source: $0) }
        .alert("Clear history on all devices?", isPresented: $confirmClear) {
            Button("Clear", role: .destructive) { model.clearHistory() }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Pinned items stay.")
        }
    }
}

// MARK: - About

private struct AboutSettings: View {
    @State private var showLicenses = false

    var body: some View {
        VStack(spacing: 14) {
            Spacer()
            Image("BrandMark")
                .resizable()
                .frame(width: 96, height: 96)
                .clipShape(RoundedRectangle(cornerRadius: 22, style: .continuous))
                .shadow(color: .black.opacity(0.15), radius: 10, y: 4)
            Text(verbatim: "Nearclip").font(.system(size: 26, weight: .bold))
            Text("Copy here. Paste there.").font(.title3).foregroundStyle(.secondary)
            Text(verbatim: String(localized: "Version \(MacSystem.appVersion)"))
                .font(.callout)
                .foregroundStyle(.tertiary)
            HStack(spacing: 18) {
                Label("Direct device-to-device", systemImage: "arrow.left.arrow.right")
                Label("End-to-end encrypted", systemImage: "lock.fill")
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.top, 6)
            #if !APPSTORE
            UpdateView()
            #endif
            Button("Open-source licenses…") { showLicenses = true }
                .buttonStyle(.link)
                .font(.callout)
            Spacer()
            Text(verbatim: "© 2026 ivLis Studio · MIT License")
                .font(.footnote)
                .foregroundStyle(.tertiary)
                .padding(.bottom, 18)
        }
        .frame(maxWidth: .infinity)
        .sheet(isPresented: $showLicenses) { LicensesSheet() }
    }
}

/// The software inside the embedded Tailscale node and its licenses (tailnet/notices/THIRD_PARTY_NOTICES.txt).
private struct LicensesSheet: View {
    @Environment(\.dismiss) private var dismiss
    @State private var notices: [OpenSourceNotice] = []
    @State private var expanded: Set<String> = []

    var body: some View {
        VStack(spacing: 0) {
            Form {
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
                        .foregroundStyle(.secondary)
                }
                Section("License texts") {
                    ForEach(notices) { n in
                        DisclosureGroup(isExpanded: isExpanded(n.id)) {
                            Text(verbatim: n.text)
                                .font(.system(size: 11, design: .monospaced))
                                .foregroundStyle(.secondary)
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.vertical, 4)
                        } label: {
                            // The whole row toggles, not only the chevron.
                            Text(verbatim: n.id)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .contentShape(Rectangle())
                                .onTapGesture { withAnimation(.snappy) { isExpanded(n.id).wrappedValue.toggle() } }
                        }
                    }
                }
            }
            .formStyle(.grouped)
            Divider()
            HStack {
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding(12)
        }
        .frame(width: 640, height: 620)
        .task { notices = OpenSourceNotice.load() }
    }

    private func isExpanded(_ id: String) -> Binding<Bool> {
        Binding(get: { expanded.contains(id) }, set: { if $0 { expanded.insert(id) } else { expanded.remove(id) } })
    }
}

