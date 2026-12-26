import AppKit
import Carbon.HIToolbox
import NearclipKit
import SwiftUI

// The pages of the settings (DESIGN.md §10.6).

// MARK: - Devices

struct DevicesPage: View {
    let model: AppModel
    let windows: WindowManager
    @State private var confirmRemove: MemberRecord?
    @State private var syncMember: MemberRecord?
    @State private var showsOwnRule = false
    @State private var confirmLeave = false
    @State private var checking = false
    @State private var name = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            LazyVGrid(columns: [GridItem(.flexible(), spacing: 12), GridItem(.flexible())], alignment: .leading, spacing: 12) {
                if let me = model.me { DeviceTile(model: model, member: me, isSelf: true) { showsOwnRule = true } }
                ForEach(model.otherMembers) { m in
                    DeviceTile(model: model, member: m, isSelf: false) { syncMember = m }
                        .contextMenu {
                            Button("Sync settings…") { syncMember = m }
                            if !model.isOnline(m.id) { Button("Check connection") { checking = true } }
                            Button("Remove…", role: .destructive) { confirmRemove = m }
                        }
                }
                AddTile(action: windows.showAddDevice)
            }
            ForEach(model.otherMembers) { m in
                // Missed a key rotation, or uses another key (PROTOCOL.md §12.8).
                if let detail = model.repairDetail(m.id) {
                    HStack(alignment: .firstTextBaseline, spacing: 10) {
                        Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Brand.warning)
                        (Text(verbatim: m.name).fontWeight(.semibold) + Text(verbatim: "  " + detail)).fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 8)
                        Button("Pair again") { windows.showAddDevice() }.accessibilityIdentifier("device.pairAgain")
                    }
                    .font(.system(size: 12.5))
                    .padding(.horizontal, 16)
                    .padding(.vertical, 11)
                    .background(RoundedRectangle(cornerRadius: 13, style: .continuous).fill(Brand.warning.opacity(0.14)))
                }
            }
            if model.otherMembers.isEmpty {
                Text("No other devices yet. Add your phone or another computer to start syncing.").font(.system(size: 12)).foregroundStyle(.secondary).padding(.leading, 4)
            }
        }
        .anchored(.tiles, margin: 9, radius: 22)
        Block(title: "Connection") {
            if model.remoteAvailable { RemoteRows(model: model) }
            SettingRow(.nearby) {
                HStack(spacing: 8) {
                    BetaMark()
                    Toggle(isOn: Binding(get: { model.settings.nearby }, set: { model.setNearby($0) })) { Text("Nearby over Bluetooth") }
                        .labelsHidden()
                        .toggleStyle(.switch)
                        .controlSize(.small)
                        .tint(Brand.irisFill)
                        .accessibilityIdentifier("nearby.toggle")
                }
            }
            if NearbyStatus.isNeeded(model) {
                NearbyStatus(model: model) { MacSystem.openPrivacyPane("Privacy_Bluetooth") }
                    .font(.system(size: 12.5))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 16)
                    .padding(.vertical, 11)
                    .overlay(alignment: .bottom) { RowLine() }
            }
            SettingRow(.check) {
                Button("Check connection") { checking = true }
                    .disabled(model.otherMembers.isEmpty)
                    .accessibilityIdentifier("devices.check")
            }
        }
        Block(title: "This Mac") {
            SettingRow(.name) {
                TextField(text: $name) { Text("Name") }
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 210)
                    .onSubmit { model.rename(name) }
            }
            PlainRow(title: String(localized: "Address")) {
                Text(verbatim: model.addresses.first.map { "\($0) · \(model.port)" } ?? "—").font(.system(size: 13)).foregroundStyle(.secondary).textSelection(.enabled)
            }
            SettingRow(.ownRule) {
                Button("Sync settings…") { showsOwnRule = true }.accessibilityIdentifier("devices.ownRule")
            }
            SettingRow(.leave) {
                Button("Leave…", role: .destructive) { confirmLeave = true }.disabled(model.otherMembers.isEmpty)
            }
        }
        .onAppear { name = model.deviceName }
        .onDisappear { model.rename(name) }
        .sheet(item: $syncMember) { DeviceSyncSettings(model: model, member: $0) }
        .sheet(isPresented: $showsOwnRule) { OwnRuleSettings(model: model) }
        .sheet(isPresented: $checking) {
            ConnectionCheckView(model: model, openSettings: { MacSystem.openPrivacyPane("Privacy_LocalNetwork") }, pairAgain: { windows.showAddDevice() })
        }
        .alert(item: $confirmRemove) { m in
            Alert(title: Text("Remove ‘\(m.name)’?"),
                  message: Text("It stops syncing, and the encryption keys change. Your other devices get the new ones by themselves, even if they are off right now. Only versions before 1.9 have to be paired again."),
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

private struct DeviceTile: View {
    let model: AppModel
    let member: MemberRecord
    let isSelf: Bool
    let openRules: () -> Void

    var body: some View {
        let online = isSelf || model.isOnline(member.id), repair = !isSelf && model.repair[member.id] != nil
        HStack(spacing: 12) {
            Image(systemName: DeviceStyle.symbol(platform: member.platform, model: member.model))
                .font(.system(size: 18))
                .foregroundStyle(online ? Brand.iris : .secondary)
                .frame(width: 42, height: 42)
                .background(RoundedRectangle(cornerRadius: 11, style: .continuous).fill(Brand.iris.opacity(online ? 0.12 : 0.05)))
            VStack(alignment: .leading, spacing: 3) {
                Text(verbatim: member.name.isEmpty ? DeviceStyle.platformName(member.platform, model: member.model) : member.name).font(.system(size: 13, weight: .semibold))
                HStack(spacing: 5) {
                    if isSelf {
                        Text("This Mac")
                    } else {
                        Circle().fill(online ? Brand.online : (repair ? Brand.warning : Color.secondary.opacity(0.5))).frame(width: 6, height: 6)
                        if repair {
                            Text("Reconnect needed").foregroundStyle(Brand.warning)
                        } else {
                            // Only when, if there is no room for more.
                            ViewThatFits(in: .horizontal) {
                                Text(verbatim: model.connectionText(member.id))
                                if !online, let seen = model.lastSeen[member.id] { Text(verbatim: Format.relative(seen)) }
                            }
                        }
                        if let battery = model.batteries[member.id] { BatteryLabel(battery: battery) }
                        if model.route(member.id) == .remote { Image(systemName: "globe").font(.system(size: 10, weight: .semibold)) }
                    }
                }
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                RuleSummary(model: model, device: member)
            }
            .lineLimit(1)
            .accessibilityElement(children: .combine)
            Spacer(minLength: 0)
            Button(action: openRules) { Image(systemName: "slider.horizontal.3").foregroundStyle(.secondary).frame(width: 28, height: 28).contentShape(Rectangle()) }
                .buttonStyle(.plain)
                .help(isSelf ? Text("What this device gets") : Text("Sync settings…"))
                .accessibilityLabel(isSelf ? Text("What this device gets") : Text("Sync settings…"))
        }
        .padding(.leading, 12)
        .padding(.trailing, 8)
        .frame(maxWidth: .infinity, minHeight: 70)
        .settingsCard()
    }
}

private struct AddTile: View {
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 15, style: .continuous)
        Button(action: action) {
            Label("Add Device…", systemImage: "plus")
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(Brand.iris)
                .frame(maxWidth: .infinity, minHeight: 70)
                .background(shape.fill(Brand.iris.opacity(isHovered ? 0.12 : 0.06)))
                .overlay(shape.strokeBorder(Brand.iris.opacity(0.5), style: StrokeStyle(lineWidth: 1.2, dash: [5, 4])))
                .contentShape(shape)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
    }
}

/// Remote connection through the embedded Tailscale node (DESIGN.md §4.7).
private struct RemoteRows: View {
    let model: AppModel

    var body: some View {
        SettingRow(.remote) {
            Toggle(isOn: Binding(get: { model.settings.remoteEnabled }, set: { model.setRemoteEnabled($0) })) { Text("Sync across networks") }
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .tint(Brand.irisFill)
                .accessibilityIdentifier("remote.toggle")
        }
        if model.settings.remoteEnabled {
            let st = RemoteStatus(model)
            HStack(spacing: 12) {
                Image(systemName: "globe").font(.system(size: 15, weight: .semibold)).foregroundStyle(st.color).frame(width: 22)
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: st.title).font(.system(size: 13, weight: .medium))
                    ForEach([st.detail, st.hint].compactMap { $0 }, id: \.self) { Text(verbatim: $0).font(.system(size: 11.5)).foregroundStyle(.secondary).textSelection(.enabled) }
                }
                .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 8)
                if st.busy { ProgressView().controlSize(.small) }
                switch st.action {
                case .signIn:
                    Button("Sign in with Tailscale") { model.signInToTailscale() }
                        .buttonStyle(.borderedProminent)
                        .tint(Brand.irisFill)
                        .accessibilityIdentifier("remote.signin")
                case .retry: Button("Try again") { model.retryRemote() }
                case .none: EmptyView()
                }
                if st.canSignOut { Button("Sign out of Tailscale") { model.signOutOfTailscale() } }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 11)
            .overlay(alignment: .bottom) { RowLine() }
            .accessibilityElement(children: .contain)
            .accessibilityIdentifier("remote.status")
        }
    }
}

// MARK: - The history window

struct WindowPage: View {
    let model: AppModel
    @Bindable var settings: MacSettings
    let tryIt: () -> Void
    /// Nearclip may press ⌘V in other apps.
    @State private var mayPaste = MacSystem.canPaste

    var body: some View {
        @Bindable var shared = model.settings
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                BlockTitle(title: "Look")
                Spacer()
                Button("Try it", action: tryIt).accessibilityIdentifier("settings.try")
            }
            HStack(spacing: 12) {
                PictureChoice(title: "Popup", detail: "A list in a small window", isOn: settings.look == .popup) { settings.look = .popup } picture: { DesktopPicture(look: .popup) }
                    .accessibilityIdentifier("settings.look.popup")
                PictureChoice(title: "Bottom of the screen", detail: "Cards in one wide row", isOn: settings.look == .bar) { settings.look = .bar } picture: { DesktopPicture(look: .bar) }
                    .accessibilityIdentifier("settings.look.bar")
            }
            .fixedSize(horizontal: false, vertical: true)
        }
        .anchored(.look, margin: 10, radius: 24)
        if MacSystem.offersPaste {
            let pastes = shared.pasteAfterChoosing
            VStack(alignment: .leading, spacing: 8) {
                BlockTitle(title: "When you choose an item")
                HStack(spacing: 12) {
                    PictureChoice(title: "Copy", detail: "Press \("⌘V") where you want it", isOn: !pastes) { shared.pasteAfterChoosing = false } picture: { ChoicePicture(pastes: false) }
                        .accessibilityIdentifier("settings.choose.copy")
                    PictureChoice(title: "Paste right away", detail: "Goes straight into the app you were using", isOn: pastes) { shared.pasteAfterChoosing = true } picture: { ChoicePicture(pastes: true) }
                        .accessibilityIdentifier("settings.choose.paste")
                }
                .fixedSize(horizontal: false, vertical: true)
                if pastes && !mayPaste { permission.transition(.opacity.combined(with: .move(edge: .top))) }
                Group { if pastes { Text("\("⌥↩") only copies, just that once.") } else { Text("\("⌥↩") pastes right away, just that once.") } }
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .padding(.leading, 4)
                    .padding(.top, 2)
            }
            .animation(.snappy(duration: 0.22), value: pastes)
            .anchored(.choose, margin: 10, radius: 24)
        }
        Block {
            SettingRow(.cardSize, detail: settings.look == .popup ? String(localized: "For the row at the bottom of the screen.") : String(localized: "You can also drag the upper edge of the bar.")) {
                Picker(selection: $settings.smallCards) {
                    Text("Large").tag(false)
                    Text("One line").tag(true)
                } label: { Text("Card size") }
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
                .disabled(settings.look == .popup)
                .accessibilityIdentifier("settings.cardSize")
            }
            SwitchRow(.linkPreviews, isOn: $shared.linkTitles)
            SwitchRow(.rememberApp, isOn: $shared.rememberApp)
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in mayPaste = MacSystem.canPaste }
    }

    /// What macOS calls it depends on its version, so this does not name it. Since macOS 27 there is a list with a + instead of switches.
    private var permission: some View {
        HStack(spacing: 12) {
            Image(systemName: "hand.raised.fill").font(.system(size: 16)).foregroundStyle(Brand.warning)
            VStack(alignment: .leading, spacing: 2) {
                Text("macOS has to allow this once").font(.system(size: 12.5, weight: .semibold))
                Group {
                    if ProcessInfo.processInfo.isOperatingSystemAtLeast(OperatingSystemVersion(majorVersion: 27, minorVersion: 0, patchVersion: 0)) {
                        Text("Click + under the list that opens and choose Nearclip. macOS warns that it can control this Mac. Nearclip only uses that to paste. Until then it just copies.")
                    } else {
                        Text("Turn on Nearclip in the list that opens. macOS warns that it can control this Mac. Nearclip only uses that to paste. Until then it just copies.")
                    }
                }
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
            Button("Allow…") {
                MacSystem.requestAccessibility()
                MacSystem.openPrivacyPane("Privacy_Accessibility")
            }
            .buttonStyle(.borderedProminent)
            .tint(Brand.irisFill)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .background(RoundedRectangle(cornerRadius: 13, style: .continuous).fill(Brand.warning.opacity(0.14)))
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("settings.permission")
    }
}

// MARK: - Sending and receiving

struct ExchangePage: View {
    let model: AppModel

    var body: some View {
        @Bindable var settings = model.settings
        Block {
            SwitchRow(.pause, detail: model.pauseEnd == nil ? nil : model.pausedText, isOn: Binding(get: { settings.paused }, set: { model.setPaused($0) }))
            SwitchRow(.images, isOn: Binding(get: { settings.syncImages }, set: { model.setSyncImages($0) }))
        }
        Block(title: "When you copy something") {
            SwitchRow(.sendFiles, isOn: $settings.sendCopiedFiles)
            SwitchRow(.photoLocation, isOn: Binding(get: { settings.removePhotoLocation }, set: { model.setRemovePhotoLocation($0) }))
            SwitchRow(.cleanLinks, isOn: $settings.cleanLinks)
        }
        Block(title: "When something arrives") {
            SwitchRow(.autoApply, isOn: $settings.autoApply)
            SwitchRow(.toasts, isOn: $settings.showToasts)
            SwitchRow(.openLinks, isOn: Binding(get: { settings.openLinks }, set: { model.setOpenLinks($0) }))
            SwitchRow(.receiveFiles, isOn: Binding(get: { settings.receiveCopiedFiles }, set: { model.setReceiveCopiedFiles($0) }))
        }
        Block(title: "Receive files without asking", footer: "Larger files wait until you accept them. Devices on the same network use no mobile data.") {
            SettingRow(.receiveWifi) { ReceiveLimitPicker(model: model, isMetered: false).labelsHidden().fixedSize() }
            SettingRow(.receiveMobile) { ReceiveLimitPicker(model: model, isMetered: true).labelsHidden().fixedSize() }
        }
        VStack(alignment: .leading, spacing: 8) {
            Block { SettingRow(.filesFolder) { FilesFolderMenu(model: model) } }
            if model.filesFolder.isMissing, let name = model.filesFolder.name { MissingFolderNote(name: name).padding(.leading, 4) }
        }
        .settingsDialogs(model)
        .onAppear { model.filesFolder.tryAgain(model.fileTransfers) }
    }
}

// MARK: - Storage and backup

struct KeepingPage: View {
    let model: AppModel
    @Bindable var nav: SettingsNavigation
    @State private var confirmClear = false

    var body: some View {
        StorageCard(model: model).anchored(.storage, margin: 7, radius: 21)
        if EarlierHistoryNote.isNeeded(model, isInSettings: true) {
            EarlierHistoryNote(model: model, isInSettings: true).font(.system(size: 13)).padding(16).frame(maxWidth: .infinity, alignment: .leading).settingsCard()
        }
        Block(title: "How long to keep it", footer: "Pinned items stay until you unpin them. The history keeps up to 10,000 texts and links and 1,000 images.") {
            SettingRow(.retentionText) { RetentionPicker(model: model, isForImages: false).labelsHidden().fixedSize() }
            SettingRow(.retentionImages) { RetentionPicker(model: model, isForImages: true).labelsHidden().fixedSize() }
        }
        Block(title: "Automatic folders", footer: "What you copy goes into a folder by itself when it fits a rule. It gets pinned, so it stays until you delete it.") {
            AutoFolderRows(model: model) { nav.rule = $0 }
        }
        .anchored(.sorting, margin: 7, radius: 21)
        .sheet(item: $nav.rule) { AutoFolderEditor(model: model, draft: $0) }
        Block(title: "Search") {
            SwitchRow(.searchImages, isOn: Binding(get: { model.settings.searchImages }, set: { model.setSearchImages($0) }))
        }
        Block(title: "Backup") {
            SettingRow(.backup) {
                HStack(spacing: 7) {
                    Button("Back up…") { open(.backup) }.disabled(model.items.isEmpty).accessibilityIdentifier("backup.create")
                    Button("Restore…") { open(.chooseBackup) }.accessibilityIdentifier("backup.restore")
                }
            }
            SettingRow(.clear) { Button("Clear…", role: .destructive) { confirmClear = true }.disabled(model.items.isEmpty) }
        }
        .settingsDialogs(model)
        .sheet(item: $nav.restoring) { RestoreSheet(model: model, source: $0) }
        .alert("Clear history on all devices?", isPresented: $confirmClear) {
            Button("Clear", role: .destructive) { model.clearHistory() }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Pinned items stay.")
        }
    }

    private func open(_ dialog: SettingsDialog) { Task { if await model.confirmOwner() { model.settingsDialog = dialog } } }
}

/// How much there is of what, as a bar and in numbers.
private struct StorageCard: View {
    let model: AppModel
    @State private var confirmDelete = false

    private struct Part: Identifiable {
        let id: String
        let bytes: Int64
        let color: Color
    }

    private var parts: [Part] {
        return [Part(id: String(localized: "Images in history"), bytes: model.storage?.imageBytes ?? 0, color: Brand.iris),
                Part(id: String(localized: "Received files"), bytes: model.storage?.fileBytes ?? 0, color: Brand.online),
                Part(id: String(localized: "Text"), bytes: model.storage?.textBytes ?? 0, color: Brand.warning)]
    }

    var body: some View {
        let parts = parts
        VStack(alignment: .leading, spacing: 13) {
            HStack(alignment: .firstTextBaseline) {
                Text("\(StorageSection.size(parts.reduce(0) { $0 + $1.bytes })) used").font(.system(size: 19, weight: .bold, design: .rounded))
                Spacer()
                Text("Items: \(model.items.count.formatted()) · Pinned: \(model.items.lazy.filter(\.pinned).count.formatted())").font(.system(size: 12)).foregroundStyle(.secondary)
            }
            GeometryReader { bar(parts.filter { $0.bytes > 0 }, width: $0.size.width) }
                .frame(height: 9)
                .accessibilityHidden(true)
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 18) {
                    names(parts).fixedSize()
                    Spacer(minLength: 0)
                    deleteButton
                }
                VStack(alignment: .leading, spacing: 13) {
                    names(parts)
                    deleteButton.frame(maxWidth: .infinity, alignment: .trailing)
                }
            }
            .font(.system(size: 12))
            .lineLimit(1)
        }
        .padding(16)
        .settingsCard()
        .alert("Delete all received files from this device? Other devices keep theirs.", isPresented: $confirmDelete) {
            Button("Delete", role: .destructive) { model.deleteAllReceivedFiles() }
            Button("Cancel", role: .cancel) {}
        }
        .onAppear { model.refreshStorage() }
        .onChange(of: model.fileTransfers.count) { _, _ in model.refreshStorage() }
        .onChange(of: model.history.count) { _, _ in model.refreshStorage() }
    }

    private func bar(_ parts: [Part], width: CGFloat) -> some View {
        let gap: CGFloat = 3, widths = Self.widths(parts.map(\.bytes), in: width - gap * CGFloat(parts.count - 1))
        return HStack(spacing: gap) {
            if parts.isEmpty { Capsule().fill(Color.primary.opacity(0.08)) }
            ForEach(Array(zip(parts, widths)), id: \.0.id) { part, width in Capsule().fill(part.color).frame(width: width) }
        }
    }

    /// A very small part can still be seen.
    private static func widths(_ bytes: [Int64], in room: CGFloat) -> [CGFloat] {
        let least: CGFloat = 9, all = CGFloat(bytes.reduce(0, +)), large = bytes.filter { CGFloat($0) * room >= least * all }
        let rest = CGFloat(large.reduce(0, +)), left = max(room - least * CGFloat(bytes.count - large.count), 0)
        return bytes.map { CGFloat($0) * room >= least * all ? left * CGFloat($0) / rest : least }
    }

    private func names(_ parts: [Part]) -> some View {
        HStack(spacing: 18) {
            ForEach(parts) { part in
                HStack(spacing: 6) {
                    Circle().fill(part.color).frame(width: 8, height: 8)
                    Text(verbatim: part.id)
                    Text(verbatim: StorageSection.size(part.bytes)).foregroundStyle(.secondary)
                }
                .accessibilityElement(children: .combine)
            }
        }
    }

    private var deleteButton: some View {
        Button("Delete received files…", role: .destructive) { confirmDelete = true }
            .disabled((model.storage?.files ?? 0) == 0)
            .fixedSize()
            .accessibilityIdentifier("storage.deleteFiles")
    }
}

// MARK: - Privacy

struct PrivacyPage: View {
    let model: AppModel
    @State private var access = MacSystem.clipboardAccess

    var body: some View {
        @Bindable var settings = model.settings
        let canLock = model.lockAvailable
        Block(title: "Sensitive content") {
            SwitchRow(.sensitive, isOn: $settings.detectSensitive)
            SwitchRow(.clearSensitive, isEnabled: settings.detectSensitive, isOn: $settings.clearSensitive)
            SwitchRow(.hideInCapture, isOn: $settings.hideInCapture)
        }
        Block {
            SwitchRow(.appLock, detail: model.lockExplanation(available: canLock), isEnabled: canLock, isOn: Binding(get: { settings.appLock && canLock }, set: { model.setAppLock($0) }))
            if settings.appLock && canLock { SettingRow(.lockAfter) { LockAfterPicker(model: model).labelsHidden().fixedSize() } }
        }
        Block(title: "Ignore copies from these apps", footer: "Items that password managers mark as private are never recorded or synced.") {
            ForEach(settings.ignoredApps, id: \.self) { bundleId in
                HStack(spacing: 11) {
                    AppIconView(bundleId: bundleId)
                    Text(verbatim: AppIconView.name(for: bundleId)).font(.system(size: 13))
                    Spacer()
                    Button {
                        withAnimation(.snappy(duration: 0.2)) { settings.ignoredApps.removeAll { $0 == bundleId } }
                    } label: {
                        Image(systemName: "minus.circle.fill").foregroundStyle(.secondary)
                    }
                    .buttonStyle(.borderless)
                    .accessibilityLabel(Text("Remove"))
                }
                .padding(.horizontal, 16)
                .frame(height: 42)
                .overlay(alignment: .bottom) { RowLine() }
            }
            HStack {
                Button("Add App…", systemImage: "plus", action: addApp)
                Spacer()
            }
            .padding(.horizontal, 16)
            .frame(height: 48)
            .anchored(.ignored)
        }
        Block(title: "Clipboard access") {
            HStack(spacing: 12) {
                Image(systemName: accessLook.symbol).font(.system(size: 18)).foregroundStyle(accessLook.color).frame(width: 24)
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: accessLook.title).font(.system(size: 13))
                    Text("macOS asks before apps read the clipboard. Choose Always Allow for Nearclip in System Settings › Privacy & Security › Paste from Other Apps so your copies sync automatically.")
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                }
                .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 8)
                Button("Open System Settings") { MacSystem.openPrivacyPane("Privacy_Pasteboard") }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
            .anchored(.access)
        }
        Block { SettingRow(.encryption) { Image(systemName: "lock.shield.fill").font(.system(size: 18)).foregroundStyle(Brand.iris) } }
            .onAppear { access = MacSystem.clipboardAccess }
            .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in access = MacSystem.clipboardAccess }
    }

    private var accessLook: (title: String, symbol: String, color: Color) {
        switch access {
        case .allowed: return (String(localized: "Nearclip can read what you copy"), "checkmark.circle.fill", Brand.online)
        case .denied: return (String(localized: "Clipboard access is blocked"), "xmark.octagon.fill", .red)
        case .ask: return (String(localized: "macOS asks every time"), "exclamationmark.circle.fill", Brand.warning)
        case .notAsked: return (String(localized: "Not set up yet"), "exclamationmark.circle.fill", Brand.warning)
        }
    }

    private func addApp() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.application]
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        panel.allowsMultipleSelection = true
        guard panel.runModal() == .OK else { return }
        for url in panel.urls {
            if let id = Bundle(url: url)?.bundleIdentifier, !model.settings.ignoredApps.contains(id) { model.settings.ignoredApps.append(id) }
        }
    }
}

struct AppIconView: View {
    let bundleId: String

    var body: some View {
        if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) {
            Image(nsImage: NSWorkspace.shared.icon(forFile: url.resolvingSymlinksInPath().path))
                .resizable()
                .frame(width: 22, height: 22)
        } else {
            Image(systemName: "app.dashed").frame(width: 22, height: 22).foregroundStyle(.tertiary)
        }
    }

    /// Ignored from the beginning, also when they are not on this Mac.
    private static let known = ["com.1password.1password": "1Password", "com.agilebits.onepassword7": "1Password 7", "com.bitwarden.desktop": "Bitwarden", "org.keepassxc.keepassxc": "KeePassXC"]

    static func name(for bundleId: String) -> String {
        guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) else { return known[bundleId] ?? bundleId }
        return FileManager.default.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: "")
    }
}

// MARK: - Shortcuts

struct KeysPage: View {
    let model: AppModel
    let settings: MacSettings
    let shortcuts: Shortcuts

    var body: some View {
        let pastes = MacSystem.offersPaste && model.settings.pasteAfterChoosing, isBar = settings.look == .bar
        Block(title: "Anywhere", footer: "To change one, click it and press the new keys. Esc cancels.") {
            SettingRow(.historyKeys, detail: holdInfo) { ShortcutRecorder(shortcuts: shortcuts, owner: .history) }
            SettingRow(.queueKeys) { ShortcutRecorder(shortcuts: shortcuts, owner: .queue, isOptional: true) }
        }
        Block(title: "In the history window") {
            line(String(localized: "Move to an item"), isBar ? ["←", "→"] : ["↑", "↓"])
            line(pastes ? String(localized: "Paste right away") : String(localized: "Copy"), ["↩"])
            if MacSystem.offersPaste { line(pastes ? String(localized: "Copy") : String(localized: "Paste right away"), ["⌥", "↩"]) }
            line(String(localized: "Copy as plain text"), ["⇧", "↩"])
            line(String(localized: "Take an item by its number"), ["⌘", "1 – 9"])
            line(String(localized: "View larger"), ["Space"])
            line(String(localized: "Keywords"), ["⌘", "K"])
            line(String(localized: "Pin"), ["⌘", "P"])
            line(String(localized: "Delete from All Devices"), ["⌘", "⌫"])
            line(String(localized: "Next or previous filter"), ["⌘", "→", "←"])
            line(String(localized: "Settings"), ["⌘", ","])
        }
        let items = model.items.filter { shortcuts.keys(of: $0) != nil }
        if !items.isEmpty {
            Block(title: "Pinned items") {
                ForEach(items) { item in
                    HStack(spacing: 12) {
                        Text(verbatim: model.shortTitle(item)).font(.system(size: 13)).lineLimit(1)
                        Spacer(minLength: 8)
                        ShortcutRecorder(shortcuts: shortcuts, owner: .item(item.id), isOptional: true)
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                    .overlay(alignment: .bottom) { RowLine() }
                }
            }
            .anchored(.itemKeys, margin: 7, radius: 21)
        }
    }

    /// Going through the items while the keys are held (DESIGN.md §12.5).
    private var holdInfo: String? {
        shortcuts.keys(of: .history).map { keys in
            let all = keys.text, letter = ShortcutFormat.keyName(keys.code)
            return String(localized: "Hold \(String(all.dropLast(letter.count))) and press \(letter) again to go to the next item. Let go to choose it.")
        }
    }

    private func line(_ what: String, _ keys: [String]) -> some View {
        HStack {
            Text(verbatim: what).font(.system(size: 13))
            Spacer()
            KeyCaps(keys: keys)
        }
        .padding(.horizontal, 16)
        .frame(height: 40)
        .overlay(alignment: .bottom) { RowLine() }
        .accessibilityElement(children: .combine)
    }
}

// MARK: - General

struct GeneralPage: View {
    let model: AppModel
    let windows: WindowManager
    @State private var opensAtLogin = MacSystem.opensAtLogin
    @State private var loginError = false
    @State private var showLicenses = false

    var body: some View {
        #if !APPSTORE
        UpdateCard(updater: windows.updater).onAppear(perform: windows.updater.lookAgain)
        #endif
        Block {
            SwitchRow(.atLogin, isOn: Binding(get: { opensAtLogin }, set: { on in if MacSystem.setOpensAtLogin(on) { opensAtLogin = on } else { loginError = true } }))
            // macOS only offers a share extension after the user turned it on (DESIGN.md §9.15).
            SettingRow(.shareMenu) { Button("Open System Settings") { MacSystem.openShareExtensions() }.accessibilityIdentifier("settings.shareMenu") }
            if MacSystem.updatesItself { SwitchRow(.looksForUpdates, isOn: Bindable(windows.macSettings).looksForUpdates) }
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in opensAtLogin = MacSystem.opensAtLogin }
        .alert("Couldn't change the login item", isPresented: $loginError) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Move Nearclip to the Applications folder and try again.")
        }
        VStack(spacing: 12) {
            Image("BrandMark")
                .resizable()
                .frame(width: 84, height: 84)
                .clipShape(RoundedRectangle(cornerRadius: 20, style: .continuous))
                .shadow(color: .black.opacity(0.15), radius: 10, y: 4)
                .accessibilityHidden(true)
            VStack(spacing: 3) {
                Text(verbatim: "Nearclip").font(.system(size: 20, weight: .bold))
                Text("Copy here. Paste there.").font(.system(size: 13)).foregroundStyle(.secondary)
                Text(verbatim: String(localized: "Version \(MacSystem.appVersion)")).font(.system(size: 12)).foregroundStyle(.tertiary)
            }
            #if !APPSTORE
            UpdateStatus(updater: windows.updater)
            #endif
            HStack(spacing: 18) {
                Label("Direct device-to-device", systemImage: "arrow.left.arrow.right")
                Label("End-to-end encrypted", systemImage: "lock.fill")
            }
            .font(.system(size: 12))
            .foregroundStyle(.secondary)
            Button("Open-source licenses…") { showLicenses = true }.buttonStyle(.link).font(.system(size: 12))
            Text(verbatim: "© 2026 ivLis Studio · MIT License").font(.system(size: 11)).foregroundStyle(.tertiary)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 26)
        .anchored(.about, radius: 20)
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
