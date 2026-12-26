import NearclipKit
import SwiftUI

// Folders that fill themselves (PROTOCOL.md §16.4, DESIGN.md §11.4).

/// A rule that is being made or changed.
struct RuleDraft: Identifiable, Equatable {
    var rule: AutoFolder
    var isNew: Bool
    var id: String { rule.id }

    /// A new one, for a folder that is there already or for one that gets its name in the editor.
    init(folder: String = "") { (rule, isNew) = (AutoFolder(folder: folder), true) }
    init(_ rule: AutoFolder) { (self.rule, isNew) = (rule, false) }
}

extension AppModel {
    /// The rule of a folder, or a new one for it.
    func draft(for folder: String) -> RuleDraft { autoFolders.first { $0.folder == folder }.map(RuleDraft.init) ?? RuleDraft(folder: folder) }

    /// `items`: what is there already and goes into the folder now.
    func save(_ rule: AutoFolder, sorting items: [String]) {
        node.setAutoFolder(rule)
        if !items.isEmpty { node.sort(items, into: rule) }
    }

    /// The apps that things in the history were copied in, the ones used most first.
    var historyApps: [String] {
        var counts: [String: Int] = [:]
        for sc in history { if let app = sc.clip.app { counts[app, default: 0] += 1 } }
        return counts.sorted { ($1.value, $0.key) < ($0.value, $1.key) }.map(\.key)
    }

    /// What a rule asks for in one line: "Links · github.com · Safari".
    func summary(_ rule: AutoFolder) -> String {
        let devices = rule.src?.map { $0 == deviceId ? thisDeviceLabel : deviceName($0) }
        return [rule.kinds?.map(\.title), rule.words, rule.apps, devices].compactMap { $0 }.map { $0.joined(separator: ", ") }.joined(separator: " · ")
    }
}

/// The rules, for the settings: a row each, and the button for a new one.
struct AutoFolderRows: View {
    let model: AppModel
    let open: (RuleDraft) -> Void

    var body: some View {
        if model.autoFolders.isEmpty {
            row(VStack(alignment: .leading, spacing: 2) {
                Text("No rules yet")
                Text("For example, colors into “Colors” and links with github.com into “Work”.").font(.caption).foregroundStyle(.secondary)
            })
        }
        ForEach(model.autoFolders) { rule in
            Button { open(RuleDraft(rule)) } label: {
                row(HStack(spacing: 10) {
                    Image(systemName: "folder.fill").foregroundStyle(Brand.iris)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: rule.folder).fontWeight(.semibold)
                        Text(verbatim: model.summary(rule)).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                    }
                    Spacer(minLength: 8)
                    Image(systemName: "chevron.right").font(.caption.weight(.semibold)).foregroundStyle(.tertiary)
                })
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityIdentifier("sorting.rule")
        }
        row(Button("New rule", systemImage: "plus") { open(RuleDraft()) }.accessibilityIdentifier("sorting.new"))
    }

    #if os(macOS)
    private func row(_ content: some View) -> some View {
        content
            .font(.system(size: 13))
            .frame(maxWidth: .infinity, minHeight: 26, alignment: .leading)
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .overlay(alignment: .bottom) { RowLine() }
    }
    #else
    private func row(_ content: some View) -> some View { content }
    #endif
}

/// Which folder, and what goes into it.
struct AutoFolderEditor: View {
    let model: AppModel
    let draft: RuleDraft
    @Environment(\.dismiss) private var dismiss
    @State private var folder = ""
    /// The name of a folder that is not there yet, while it is being typed.
    @State private var newFolder: String?
    @State private var kinds = Set<TextKind>()
    @State private var words = ""
    @State private var apps = Set<String>()
    @State private var devices = Set<String>()
    /// What is there already and follows the rule.
    @State private var existing: [String] = []
    @State private var sortsExisting = false
    /// The apps and devices there are to choose from, in an order that stays.
    @State private var appChoices: [String] = []
    @FocusState private var isNaming: Bool

    private static let kindChoices: [TextKind] = [.text, .link, .image] + TextKind.special

    var body: some View {
        let rule = rule, isReady = !rule.folder.isEmpty && (rule.kinds != nil || rule.words != nil || rule.apps != nil || rule.src != nil)
        NavigationStack {
            Form {
                Section { folderRow } footer: {
                    Group {
                        if isReady { Text("An item has to fit everything you choose here.") } else { Text("Choose a folder and at least one condition.").foregroundStyle(Brand.warning) }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                kindSection
                wordSection(rule)
                appSection
                deviceSection
                lastSection(isReady)
            }
            .formStyle(.grouped)
            .navigationTitle(draft.isNew ? Text("New rule") : Text("Edit rule"))
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save") {
                        model.save(rule, sorting: sortsExisting ? existing : [])
                        dismiss()
                    }
                    .disabled(!isReady)
                    .accessibilityIdentifier("sorting.save")
                }
            }
        }
        #if os(macOS)
        .frame(width: 500, height: 600)
        #endif
        .tint(Brand.iris)
        .onAppear(perform: begin)
        .task(id: rule) { await count(rule) }
    }

    private var kindSection: some View {
        Section {
            choices(Self.kindChoices, chosen: $kinds) { ($0.title, $0.symbol) }.accessibilityIdentifier("sorting.kinds")
        } header: {
            heading("Kind", isAny: kinds.isEmpty)
        }
    }

    private func wordSection(_ rule: AutoFolder) -> some View {
        Section {
            TextField("Contains", text: $words, prompt: Text("github.com, receipt"))
                .labelsHidden()
                .autocorrectionDisabled()
                #if os(iOS)
                .textInputAutocapitalization(.never)
                #endif
                .accessibilityIdentifier("sorting.words")
        } header: {
            heading("Contains", isAny: rule.words == nil)
        } footer: {
            Text("Separate them with commas").frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    @ViewBuilder
    private var appSection: some View {
        if !appChoices.isEmpty {
            Section {
                choices(appChoices, chosen: $apps) { ($0, nil) }
            } header: {
                heading("Copied in", isAny: apps.isEmpty)
            }
        }
    }

    @ViewBuilder
    private var deviceSection: some View {
        let known = deviceChoices
        if known.count > 1 {
            Section {
                choices(known.map(\.id), chosen: $devices) { id in
                    let device = known.first { $0.id == id }
                    return (device?.name ?? "", device?.symbol)
                }
            } header: {
                heading("Copied on", isAny: devices.isEmpty)
            }
        }
    }

    private func lastSection(_ isReady: Bool) -> some View {
        Section {
            if !existing.isEmpty && isReady {
                Toggle("Sort what is already here, too (\(existing.count.formatted()))", isOn: $sortsExisting).accessibilityIdentifier("sorting.existing")
            }
            if !draft.isNew {
                Button("Delete rule", role: .destructive) {
                    model.node.deleteAutoFolder(draft.id)
                    dismiss()
                }
                .accessibilityIdentifier("sorting.delete")
            }
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                if !draft.isNew { Text("What is in the folder stays there.") }
                if let old = model.olderDevices { Text("What you copy on \(old) is sorted once it has Nearclip 1.9.") }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func begin() {
        folder = draft.rule.folder
        kinds = Set(draft.rule.kinds ?? [])
        words = KeywordDraft.joined(draft.rule.words ?? [])
        apps = Set(draft.rule.apps ?? [])
        devices = Set(draft.rule.src ?? [])
        let used = model.historyApps
        appChoices = (draft.rule.apps ?? []).filter { !used.contains($0) } + used.prefix(16)
        // The first folder needs a name right away.
        if folder.isEmpty && model.folders.isEmpty {
            newFolder = ""
            DispatchQueue.main.async { isNaming = true }
        }
    }

    /// As it would be saved now.
    private var rule: AutoFolder {
        var rule = draft.rule
        let said = KeywordDraft.split(words).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        rule.folder = GroupRules.folderName(newFolder ?? folder)
        rule.kinds = kinds.isEmpty ? nil : Self.kindChoices.filter(kinds.contains)
        rule.words = said.isEmpty ? nil : said
        rule.apps = apps.isEmpty ? nil : apps.sorted()
        rule.src = devices.isEmpty ? nil : devices.sorted()
        return rule
    }

    /// The devices of the group and the ones the rule names.
    private var deviceChoices: [HistoryDevice] {
        let ids = model.members.filter { !$0.removed }.map(\.id)
        return (ids + (draft.rule.src ?? []).filter { !ids.contains($0) }).map { id in
            HistoryDevice(id: id, name: id == model.deviceId ? model.thisDeviceLabel : model.deviceName(id), symbol: model.deviceSymbol(id))
        }
    }

    /// Looks through the history in the background, a moment after the last change.
    private func count(_ rule: AutoFolder) async {
        try? await Task.sleep(for: .milliseconds(250))
        guard !Task.isCancelled else { return }
        let history = model.history, rules = model.autoFolders.filter { $0.id != rule.id } + [rule]
        let found = await Task.detached(priority: .userInitiated) { NearclipNode.items(of: history, following: rule.id, of: rules) { ClipFacts.shared.kinds(of: $0) } }.value
        if !Task.isCancelled { existing = found }
    }

    private func heading(_ title: LocalizedStringKey, isAny: Bool) -> some View {
        HStack(spacing: 5) {
            Text(title)
            if isAny { Text("Any").fontWeight(.regular).foregroundStyle(.secondary) }
        }
    }

    /// Buttons that go on and off, as many in a line as there is room for.
    private func choices<Choice: Hashable>(_ all: [Choice], chosen: Binding<Set<Choice>>, look: @escaping (Choice) -> (title: String, symbol: String?)) -> some View {
        WrappingRow(spacing: 7) {
            ForEach(all, id: \.self) { choice in
                let isOn = chosen.wrappedValue.contains(choice), (title, symbol) = look(choice)
                Button { if isOn { chosen.wrappedValue.remove(choice) } else { chosen.wrappedValue.insert(choice) } } label: {
                    HStack(spacing: 5) {
                        if let symbol { Image(systemName: symbol).imageScale(.small) }
                        Text(verbatim: title).lineLimit(1)
                    }
                    .font(.callout.weight(isOn ? .semibold : .regular))
                    .foregroundStyle(isOn ? Color.white : Color.primary)
                    .padding(.horizontal, 11)
                    .padding(.vertical, Self.chipPadding)
                    .background(Capsule().fill(isOn ? Brand.irisFill : Color.primary.opacity(0.07)))
                    .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(isOn ? .isSelected : [])
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 2)
    }

    #if os(iOS)
    private static let chipPadding: CGFloat = 8
    #else
    private static let chipPadding: CGFloat = 5
    #endif

    private var folderRow: some View {
        HStack(spacing: 8) {
            Text("Folder")
            Spacer(minLength: 8)
            if newFolder != nil {
                TextField("Folder name", text: Binding(get: { newFolder ?? "" }, set: { newFolder = $0 }), prompt: Text("Folder name"))
                    .labelsHidden()
                    .multilineTextAlignment(.trailing)
                    .focused($isNaming)
                    .accessibilityIdentifier("sorting.folderName")
                if !model.folders.isEmpty {
                    Button { newFolder = nil } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                        .buttonStyle(.plain)
                        .accessibilityLabel(Text("Cancel"))
                }
            } else {
                Menu {
                    ForEach(folder.isEmpty || model.folders.contains(folder) ? model.folders : [folder] + model.folders, id: \.self) { name in
                        Toggle(isOn: Binding(get: { folder == name }, set: { _ in folder = name })) { Text(verbatim: name) }
                    }
                    Divider()
                    Button("New folder…", systemImage: "folder.badge.plus") {
                        newFolder = ""
                        DispatchQueue.main.async { isNaming = true }
                    }
                } label: {
                    if folder.isEmpty { Text("No folder") } else { Text(verbatim: folder).lineLimit(1) }
                }
                .fixedSize()
                .accessibilityIdentifier("sorting.folder")
            }
        }
    }
}

extension AppModel {
    /// The other devices with a version from before 1.9, by name; nil when there are none.
    var olderDevices: String? {
        let names = otherMembers.filter(\.isOlder).map(\.name)
        return names.isEmpty ? nil : names.formatted(.list(type: .and))
    }
}
