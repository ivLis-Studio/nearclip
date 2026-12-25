import NearclipKit
import SwiftUI

struct DevicesView: View {
    let env: AppEnvironment
    /// Pushed inside the home navigation stack (no own stack / Done button).
    var embedded = false
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var confirmRemove: MemberRecord?
    @State private var confirmLeave = false
    @State private var syncMember: MemberRecord?
    @State private var showOwnRule = false
    @State private var checking = false

    var body: some View {
        if embedded {
            content
        } else {
            NavigationStack {
                content
                    .toolbar {
                        ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("sheet.done") }
                    }
            }
        }
    }

    private var content: some View {
        let model = env.model
        return List {
                Section {
                    HStack(spacing: 12) {
                        deviceIcon(DeviceStyle.symbol(platform: "ios", model: model.me?.model), online: true)
                        TextField("Name", text: $name)
                            .font(.body.weight(.medium))
                            .submitLabel(.done)
                            .onSubmit { model.rename(name) }
                    }
                } header: {
                    Text(verbatim: model.thisDeviceLabel)
                } footer: {
                    Text("Your other devices see this name.")
                }
                Section {
                    Button { showOwnRule = true } label: {
                        Label {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("What this device gets").foregroundStyle(Brand.iris)
                                if let rule = model.me.flatMap(model.ruleSummary) { Text(verbatim: rule).font(.caption).foregroundStyle(Color.secondary) }
                            }
                        } icon: {
                            Image(systemName: "line.3.horizontal.decrease").foregroundStyle(Brand.iris)
                        }
                    }
                    .accessibilityIdentifier("devices.ownRule")
                }
                Section {
                    if model.otherMembers.isEmpty {
                        Text("No other devices yet. Add your computer to start syncing.")
                            .foregroundStyle(.secondary)
                    }
                    ForEach(model.otherMembers) { m in
                        let online = model.isOnline(m.id)
                        let repair = model.repair[m.id] != nil
                        HStack(spacing: 12) {
                            deviceIcon(DeviceStyle.symbol(platform: m.platform, model: m.model), online: online)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(verbatim: m.name).font(.body.weight(.medium))
                                status(m, online: online, repair: repair)
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                RuleSummary(model: model, device: m)
                                // Missed a key rotation, or uses another key (PROTOCOL.md §12.8).
                                RepairNote(model: model, member: m) { env.showAddDevice = true }
                            }
                        }
                        .onTapGesture { syncMember = m }
                        .swipeActions {
                            Button("Remove", role: .destructive) { confirmRemove = m }
                        }
                        .contextMenu {
                            Button("Sync settings…", systemImage: "arrow.triangle.2.circlepath") { syncMember = m }
                            if !online { Button("Check connection", systemImage: "stethoscope") { checking = true } }
                            Button("Remove…", systemImage: "minus.circle", role: .destructive) { confirmRemove = m }
                        }
                    }
                    NavigationLink {
                        AddDevicePage(env: env)
                    } label: {
                        Label("Add Device", systemImage: "plus.circle.fill")
                            .font(.body.weight(.semibold))
                            .foregroundStyle(Brand.iris)
                    }
                    if !model.otherMembers.isEmpty {
                        Button { checking = true } label: {
                            Label("Check connection", systemImage: "stethoscope").foregroundStyle(Brand.iris)
                        }
                        .accessibilityIdentifier("devices.check")
                    }
                } header: {
                    Text("My devices")
                } footer: {
                    if model.suggestsRemote {
                        Button {
                            env.showSettings = true
                        } label: {
                            Text("On another network? Turn on Remote connection.")
                        }
                        .font(.footnote)
                    }
                }
                Section {
                    Button("Leave My Devices", role: .destructive) { confirmLeave = true }
                        .disabled(model.otherMembers.isEmpty)
                } footer: {
                    Text("This device stops syncing and starts over with a new, empty group. History stays on this device.")
                }
            }
            .sheet(item: $syncMember) { DeviceSyncSettings(model: model, member: $0) }
            .sheet(isPresented: $showOwnRule) { OwnRuleSettings(model: model) }
            .sheet(isPresented: $checking) {
                ConnectionCheckView(model: model,
                                    openSettings: { if let url = URL(string: UIApplication.openSettingsURLString) { UIApplication.shared.open(url) } },
                                    pairAgain: { env.showAddDevice = true })
            }
            .navigationTitle("Devices")
            .navigationBarTitleDisplayMode(.inline)
            .accessibilityIdentifier("devices.list")
            .onAppear { name = model.deviceName }
            .onDisappear { model.rename(name) }
            .confirmationDialog(Text("Remove ‘\(confirmRemove?.name ?? "")’?"), isPresented: Binding(get: { confirmRemove != nil }, set: { if !$0 { confirmRemove = nil } }), titleVisibility: .visible) {
                Button("Remove", role: .destructive) { if let m = confirmRemove { model.remove(m) } }
            } message: {
                Text("It stops syncing, and the encryption keys change. Your other devices get the new ones by themselves, even if they are off right now. Only versions before 1.9 have to be paired again.")
            }
            .confirmationDialog(Text("Leave your devices?"), isPresented: $confirmLeave, titleVisibility: .visible) {
                Button("Leave", role: .destructive) { model.leaveGroup() }
            } message: {
                Text("Your other devices will no longer sync with this one. You can add it again at any time.")
            }
    }

    /// "Connected · Same network · 82% · Windows PC", in two lines where one is too short for it.
    private func status(_ m: MemberRecord, online: Bool, repair: Bool) -> some View {
        let model = env.model
        let battery = model.batteries[m.id]
        let platform = DeviceStyle.platformName(m.platform, model: m.model)
        let connection = HStack(spacing: 5) {
            Circle().fill(online ? Brand.online : (repair ? Brand.warning : Color.secondary.opacity(0.5))).frame(width: 7, height: 7)
            if !repair { Text(verbatim: model.connectionText(m.id)) }
            if model.route(m.id) == .remote { Image(systemName: "globe") }
        }
        return ViewThatFits(in: .horizontal) {
            HStack(spacing: 5) {
                connection
                if let battery { BatteryLabel(battery: battery) }
                Text(verbatim: "· " + platform)
            }
            VStack(alignment: .leading, spacing: 2) {
                connection
                HStack(spacing: 5) {
                    if let battery { BatteryLabel(battery: battery, follows: false) }
                    Text(verbatim: (battery == nil ? "" : "· ") + platform)
                }
            }
        }
    }

    private func deviceIcon(_ symbol: String, online: Bool) -> some View {
        Image(systemName: symbol)
            .font(.system(size: 17))
            .foregroundStyle(online ? Brand.iris : Color.secondary)
            .frame(width: 38, height: 38)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(Brand.iris.opacity(online ? 0.13 : 0.06)))
    }
}

