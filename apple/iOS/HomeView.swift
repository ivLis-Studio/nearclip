import EventKitUI
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

struct RootView: View {
    @Bindable var env: AppEnvironment

    var body: some View {
        HomeView(env: env)
            .fullScreenCover(isPresented: $env.showOnboarding) { OnboardingView(env: env) }
            .sheet(isPresented: $env.showAddDevice) { AddDeviceView(env: env) }
            .sheet(isPresented: $env.showSettings) { SettingsView(env: env) }
            .onAppear { if UIApplication.shared.applicationState != .background { env.setLockVisible(true) } }
    }
}

struct HomeView: View {
    @Bindable var env: AppEnvironment
    @State private var showTransfers = false
    @State private var query = ""
    /// The search field is in use. The results have the room of everything that has nothing to do with them (DESIGN.md §10.2).
    @State private var isSearching = false
    @State private var filter: HistoryFilter = .all
    /// So many rows are made (DESIGN.md §11.2).
    @State private var room = HistoryList.firstRoom
    /// The whole history shows around an item that was found, which is lit up for a moment (DESIGN.md §11.7).
    @State private var before: FoundBefore?
    @State private var glowing: Marked?
    /// This row is to stay in the middle until the list stands still or is touched.
    @State private var centered: Marked?
    /// Where the list stands. It changes with every frame, so no view looks at it.
    @State private var stand = Stand()
    /// The rule that fills a folder, in a sheet (DESIGN.md §11.4).
    @State private var rule: RuleDraft?
    /// "New snippet" (nil item) or Edit, in a sheet (DESIGN.md §7.1).
    @State private var snippet: SnippetSheet?
    @State private var dropTargeted = false
    /// Files dropped on the history, waiting for the user to pick where they go.
    @State private var droppedFiles: [URL]?
    /// Items picked for "Copy together", a folder or Delete, in that order; nil while not selecting (DESIGN.md §8.2).
    @State private var picked: [String]?
    @State private var qrText: QRText?
    @State private var event: EventDraft?
    /// The item in the large view, and the folder that is being named (DESIGN.md §9.3, §9.5).
    @State private var large: LargeItem?
    @State private var naming: FolderNaming?
    /// The item whose keywords are being changed, in a sheet (DESIGN.md §10.1).
    @State private var keywords: KeywordDraft?

    private struct SnippetSheet: Identifiable {
        let id = UUID()
        var item: ClipItem?
    }

    /// A row, each time another one, also when it is the same row again.
    private struct Marked: Equatable {
        let id: String
        private let time = UUID()
        init(_ id: String) { self.id = id }
    }

    private final class Stand {
        var offset: CGFloat = 0
        var isAtTop: Bool { offset < 1 }
    }

    private struct QRText: Identifiable {
        let id: String
    }

    private struct LargeItem: Identifiable {
        let id: String
    }

    var body: some View {
        let pickedItems = pickedItems(env.model)
        NavigationStack(path: $env.path) {
            sheets(list)
                .navigationTitle(picked == nil ? Text(verbatim: "Nearclip") : Text("\(String(pickedItems.count)) selected"))
                .navigationBarTitleDisplayMode(picked == nil ? .automatic : .inline)
                .toolbar {
                    if picked != nil { pickToolbar(pickedItems) } else { toolbar }
                }
                .safeAreaInset(edge: .bottom) { bottom(pickedItems) }
        }
    }

    private var list: some View {
        let model = env.model, shown = shown(model)
        return ScrollViewReader { proxy in
            rows(shown, model) { center($0, proxy) }
                .modifier(ScrollWatch(stand: stand, touched: { centered = nil }, backAtTop: { if let centered { proxy.scrollTo(centered.id, anchor: .center) } }))
        }
    }

    /// The field of the search opens or closes meanwhile. Until that is done the list does not move, which takes a slow phone several seconds, and at the end iOS can put it back to its
    /// top. So this goes on until the list has stood still for a while.
    private func center(_ row: Marked, _ proxy: ScrollViewProxy) {
        let most = ScrollWatch.isPossible ? 40 : 2
        centered = row
        func bring(_ step: Int, stoodAt last: CGFloat?, for still: Int) {
            guard centered == row else { return }
            withAnimation(step == 0 ? nil : .snappy(duration: 0.25)) { proxy.scrollTo(row.id, anchor: .center) }
            let offset = stand.offset, still = !stand.isAtTop && offset == last ? still + 1 : 0
            guard step < most, still < 8 else { centered = nil; return }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { bring(step + 1, stoodAt: offset, for: still) }
        }
        DispatchQueue.main.async { bring(0, stoodAt: nil, for: 0) }
    }

    /// Before iOS 18 a view does not hear when its list is touched.
    private struct ScrollWatch: ViewModifier {
        let stand: Stand
        let touched: () -> Void
        let backAtTop: () -> Void

        static var isPossible: Bool { if #available(iOS 18.0, *) { true } else { false } }

        func body(content: Content) -> some View {
            if #available(iOS 18.0, *) {
                content
                    .onScrollPhaseChange { _, phase in if phase == .tracking || phase == .interacting { touched() } }
                    .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.y + $0.contentInsets.top } action: { _, offset in
                        let wasAtTop = stand.isAtTop
                        stand.offset = offset
                        if stand.isAtTop, !wasAtTop { backAtTop() }
                    }
            } else {
                content
            }
        }
    }

    private func shown(_ model: AppModel) -> HistoryList {
        let order: HistoryList.Order = before != nil ? .days : query.isEmpty ? .usual : .plain(filter == .pinned ? String(localized: "Pinned") : String(localized: "Results"))
        return HistoryList(before == nil ? model.items(filter: filter, query: query) : model.items, order, onlyPinned: filter == .pinned, room: room, of: model)
    }

    private func rows(_ shown: HistoryList, _ model: AppModel, center: @escaping (Marked) -> Void) -> some View {
        List {
            if !isSearching {
                if EarlierHistoryNote.isNeeded(model) {
                    Section { EarlierHistoryNote(model: model).font(.subheadline) }
                }
                if model.replaced != nil {
                    Section {
                        ReplacedNote(model: model) { env.undoReplaced() }
                            .font(.subheadline)
                    }
                }
                Section {
                    StatusCard(env: env)
                        .listRowInsets(EdgeInsets(top: 12, leading: 16, bottom: 12, trailing: 16))
                }
            }
            Section {
                VStack(alignment: .leading, spacing: 8) {
                    FilterChips(model: model, filter: $filter)
                    if before != nil {
                        Button(action: goBack) { Label("Back to the results", systemImage: "chevron.left").font(.subheadline.weight(.semibold)) }
                            .buttonStyle(.bordered)
                            .buttonBorderShape(.capsule)
                            .padding(.horizontal, 16)
                            .accessibilityIdentifier("history.back")
                    }
                }
                .listRowInsets(EdgeInsets())
                .listRowBackground(Color.clear)
            }
            if shown.sections.isEmpty {
                Section {
                    emptyHistory
                        .listRowBackground(Color.clear)
                }
            }
            ForEach(Card.all(shown.sections)) { card in
                Section {
                    ForEach(card.section.items) { item in
                        row(item, isInFolder: false).onAppear { if item.id == shown.nearEnd { room += HistoryList.moreRoom } }
                    }
                    ForEach(card.folders) { folder($0) }
                } header: {
                    HStack {
                        Text(card.section.title)
                        if card.id == "pinned" {
                            Spacer()
                            newSnippetButton
                        }
                    }
                }
            }
            if shown.hasMore {
                ProgressView()
                    .frame(maxWidth: .infinity)
                    .listRowBackground(Color.clear)
                    .id(shown.flat.count)
                    .onAppear { room += HistoryList.moreRoom }
            }
        }
        // Another list begins at its top, and with it the way back ends.
        .onChange(of: query) { if before == nil || !query.isEmpty { startOver() } }
        .onChange(of: filter) { if before == nil || filter != .all { startOver() } }
        .onChange(of: model.scope) { if before == nil || model.scope.isActive { startOver() } }
        .onChange(of: glowing) {
            guard let row = glowing else { return }
            center(row)
            // From now on, because a slow phone may have taken longer than this to get here.
            DispatchQueue.main.asyncAfter(deadline: .now() + 2.2) { withAnimation(.easeOut(duration: 0.5)) { if glowing == row { glowing = nil } } }
        }
        .listStyle(.insetGrouped)
        .listSectionSpacing(.compact)
        // While the bar below changes its height, iOS does not draw the list behind it.
        .background(Color(uiColor: .systemGroupedBackground).ignoresSafeArea())
        .navigationDestination(for: AppRoute.self) { route in
            switch route {
            case .devices: DevicesView(env: env, embedded: true)
            }
        }
        .searchable(text: $query, isPresented: $isSearching, prompt: Text("Search (phone, yesterday…)"))
        .refreshable { model.refresh() }
        .overlay {
            if dropTargeted { DropOverlay() }
        }
        // Text and images dropped here are sent like a new copy; files go to the devices the user picks.
        .onDrop(of: [.fileURL, .image, .plainText, .url, .item], isTargeted: $dropTargeted) { providers in
            Task {
                guard let dropped = await Dropped.load(providers) else { return }
                model.send(dropped) { urls in droppedFiles = urls }
            }
            return true
        }
    }

    /// Everything that opens from the history.
    private func sheets(_ content: some View) -> some View {
        let model = env.model
        return content
            .confirmationDialog(Text("Send to Device"), isPresented: Binding(get: { droppedFiles != nil }, set: { if !$0 { droppedFiles = nil } }),
                                titleVisibility: .visible, presenting: droppedFiles) { urls in
                if model.otherMembers.count > 1 {
                    Button("All devices") { sendDropped(urls, to: model.otherMembers.map(\.id)) }
                }
                ForEach(model.otherMembers) { member in
                    Button(member.name) { sendDropped(urls, to: [member.id]) }
                }
            }
            .sheet(item: $snippet) { s in
                SnippetEditor(model: model, editing: s.item) { snippet = nil }
                    .presentationDetents([.medium, .large])
            }
            .sheet(item: $qrText) { QRSheet(text: $0.id) }
            .sheet(item: $keywords) {
                KeywordsSheet(model: model, draft: $0)
                    .presentationDetents([.medium, .large])
            }
            .sheet(item: $event) { EventEditor(event: $0) { event = nil }.ignoresSafeArea() }
            .sheet(item: $rule) { AutoFolderEditor(model: model, draft: $0) }
            .sheet(isPresented: $showTransfers) { FileTransferView(model: model) }
            .fullScreenCover(item: $large) { LargeView(env: env, id: $0.id) }
            .folderNaming($naming, model: model) { picked = nil }
    }

    /// The bar at the bottom, and what comes and goes above it.
    private func bottom(_ pickedItems: [ClipItem]) -> some View {
        let model = env.model
        return VStack(spacing: 10) {
            if let sc = env.codeOffer {
                CodeOfferBanner(
                    title: String(localized: "A verification code arrived from \(model.sourceName(sc)). Copy it?"),
                    code: sc.clip.text ?? "", symbol: model.sourceSymbol(sc),
                    onCopy: { env.copyOfferedCode() }, onDismiss: { env.dismissCodeOffer() })
            }
            if env.toast == nil, let t = model.shownTransfer {
                TransferOverlay(transfer: t, name: model.deviceName(t.from), symbol: model.deviceSymbol(t.from))
            }
            if picked != nil { copyTogetherButton(pickedItems) } else if !isSearching { SendBar(env: env) }
        }
        // On top of the history: as part of the bar, it would move the whole screen when it comes and goes.
        .background(alignment: .top) {
            VStack(spacing: 8) {
                DeletionBanner(model: model)
                ToastOverlay(toast: env.toast) { env.act(on: $0) }
            }
            .fixedSize(horizontal: false, vertical: true)
            .alignmentGuide(.top) { $0[.bottom] + 10 }
        }
        .animation(.spring(duration: 0.35), value: model.shownTransfer?.id)
        .animation(.spring(duration: 0.35), value: model.pendingDeletion)
        .animation(.spring(duration: 0.4), value: env.codeOffer?.id)
        .animation(.snappy, value: picked == nil)
        .animation(.snappy, value: isSearching)
        .padding(.horizontal, 12)
        .padding(.bottom, 6)
    }

    // MARK: Rows

    private func row(_ item: ClipItem, isInFolder: Bool) -> some View {
        ClipRowView(env: env, item: item, picked: picked.map { $0.contains(where: item.ids.contains) }, query: query, namesFolder: !isInFolder, actions: menuActions,
                    onTap: { if picked == nil { env.copy(item) } else { togglePick(item) } })
            .listRowBackground(glowing?.id == item.id ? Brand.iris.opacity(0.3) : nil)
    }

    /// A folder with the number of its items. Each device remembers which ones are closed (DESIGN.md §9.5).
    @ViewBuilder
    private func folder(_ section: HistoryList.Section) -> some View {
        if let folder = section.folder { self.folder(folder, showing: section.items) }
    }

    private func folder(_ folder: PinnedFolder, showing items: [ClipItem]) -> some View {
        let model = env.model
        return DisclosureGroup(isExpanded: Binding(get: { model.isOpen(folder.name) }, set: { model.setOpen(folder.name, $0) })) {
            ForEach(items) { row($0, isInFolder: true) }
        } label: {
            HStack(spacing: 12) {
                HStack(spacing: 12) {
                    Image(systemName: "folder.fill").foregroundStyle(Brand.iris).frame(width: 44)
                    Text(verbatim: folder.name).font(.body.weight(.medium)).lineLimit(2)
                    Text(verbatim: "\(folder.items.count)").font(.subheadline.monospacedDigit()).foregroundStyle(.secondary)
                    Spacer(minLength: 0)
                }
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(Text("Folder") + Text(verbatim: ", " + folder.name))
                .accessibilityValue(Text(verbatim: "\(folder.items.count)"))
                .accessibilityAction(named: Text("Rename folder…")) { naming = .rename(folder.name) }
                .accessibilityAction(named: Text("Delete folder")) { model.deleteFolder(folder.name) }
                .accessibilityIdentifier("folder.header")
                if picked == nil {
                    Menu {
                        folderActions(folder.name)
                    } label: {
                        Image(systemName: "ellipsis").foregroundStyle(Color.secondary).frame(width: 36, height: 36).contentShape(Rectangle())
                    }
                    // The row is one element, and these are its actions.
                    .accessibilityHidden(true)
                }
            }
            .frame(minHeight: 36)
            .contextMenu { folderActions(folder.name) }
        }
    }

    private func folderActions(_ name: String) -> some View {
        FolderActions(model: env.model, name: name, fill: { rule = $0 }) { naming = .rename(name) }
    }

    private var emptyHistory: some View {
        let model = env.model
        return VStack(spacing: 18) {
            EmptyHistory(filtered: !query.isEmpty || filter != .all || model.scope.isActive, hasDevices: !model.otherMembers.isEmpty,
                         clearFilters: model.scope.isActive ? { model.scope = HistoryScope() } : nil) {
                env.showAddDevice = true
            }
            if filter == .pinned && query.isEmpty && !model.scope.isActive {
                newSnippetButton
                    .buttonStyle(.bordered)
            }
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 44)
    }

    /// A section of the list on one card. The folders are on the one of the pinned items.
    private struct Card: Identifiable {
        var section: HistoryList.Section
        var folders: [HistoryList.Section] = []
        var id: String { section.id }

        static func all(_ sections: [HistoryList.Section]) -> [Card] {
            var out: [Card] = []
            for section in sections { if section.folder == nil { out.append(Card(section: section)) } else { out[out.count - 1].folders.append(section) } }
            return out
        }
    }

    // MARK: Around an item (DESIGN.md §11.7)

    private func startOver() { (room, before, centered) = (HistoryList.firstRoom, nil, nil) }

    private func showAround(_ item: ClipItem) {
        let model = env.model
        guard let place = model.place(of: item) else { return }
        before = FoundBefore(query: query, filter: filter, folder: nil, scope: model.scope, item: item.id, room: room)
        (query, isSearching, filter, room) = ("", false, .all, place + HistoryList.firstRoom)
        model.scope = HistoryScope()
        glow(model.items[place].id)
    }

    private func goBack() {
        guard let back = before else { return }
        // Until the list has changed, so that it does not begin at its top.
        DispatchQueue.main.async { (before, room) = (nil, back.room) }
        (query, isSearching, filter) = (back.query, !back.query.isEmpty, back.filter)
        env.model.scope = back.scope
        glow(back.item)
    }

    /// Brings a row into the middle and lights it up.
    private func glow(_ id: String) {
        DispatchQueue.main.async { withAnimation(.easeOut(duration: 0.2)) { glowing = Marked(id) } }
    }

    @ToolbarContentBuilder
    private var toolbar: some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            Button { showTransfers = true } label: {
                Image(systemName: env.model.fileTransfers.contains { $0.status == .offered } ? "arrow.left.arrow.right.circle.fill" : "arrow.left.arrow.right.circle")
            }
            .accessibilityLabel(Text("Transfers"))
        }
        ToolbarItem(placement: .topBarTrailing) {
            Button {
                env.showAddDevice = true
            } label: {
                Image(systemName: "plus")
            }
            .accessibilityLabel(Text("Add Device"))
            .accessibilityIdentifier("home.addDevice")
        }
        ToolbarItem(placement: .topBarTrailing) {
            Button {
                env.showSettings = true
            } label: {
                Image(systemName: "gearshape")
            }
            .accessibilityLabel(Text("Settings"))
            .accessibilityIdentifier("home.settings")
        }
    }

    // MARK: Several items at once (DESIGN.md §8.2)

    @ToolbarContentBuilder
    private func pickToolbar(_ items: [ClipItem]) -> some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            Button("Cancel") { picked = nil }.accessibilityIdentifier("pick.cancel")
        }
        ToolbarItem(placement: .topBarTrailing) {
            FolderMenu(model: env.model, items: items) { naming = .new($0) } moved: { picked = nil }
                .disabled(!items.contains { $0.clip.clip.isPinnable })
                .accessibilityIdentifier("pick.folder")
        }
        ToolbarItem(placement: .topBarTrailing) {
            Button(role: .destructive) {
                env.model.deleteWithUndo(items)
                picked = nil
            } label: {
                Image(systemName: "trash")
            }
            .disabled(items.isEmpty)
            .accessibilityLabel(Text("Delete from All Devices"))
            .accessibilityIdentifier("pick.delete")
        }
    }

    private func copyTogetherButton(_ items: [ClipItem]) -> some View {
        Button {
            env.copyTogether(items)
            picked = nil
        } label: {
            Label("Copy together", systemImage: "doc.on.doc").frame(maxWidth: .infinity)
        }
        .buttonStyle(.borderedProminent)
        .buttonBorderShape(.capsule)
        .controlSize(.large)
        .disabled(!items.contains { $0.clip.clip.isText })
        .accessibilityIdentifier("pick.copy")
    }

    private func togglePick(_ item: ClipItem) {
        guard env.model.canSelect(item) else { return }
        var ids = picked ?? []
        if let i = ids.firstIndex(where: item.ids.contains) { ids.remove(at: i) } else { ids.append(item.id) }
        picked = ids
    }

    /// The picked items that are still in the history, in the order they were picked.
    private func pickedItems(_ model: AppModel) -> [ClipItem] {
        guard let picked, !picked.isEmpty else { return [] }
        // By any of its copies: with a filter, a row stands for the newest one that fits.
        let wanted = Set(picked)
        var items: [String: ClipItem] = [:]
        for item in model.items { for id in item.ids where wanted.contains(id) { items[id] = item } }
        return picked.compactMap { items[$0] }.filter(model.canSelect)
    }

    private var menuActions: ClipMenuActions {
        ClipMenuActions(copy: { env.copy($0) }, copyOther: { _, run in env.copy(run) }, edit: { snippet = SnippetSheet(item: $0) },
                        showQR: { qrText = env.model.qrText($0).map(QRText.init) }, select: { togglePick($0) },
                        open: { UIApplication.shared.open($0) }, addEvent: { event = $0 },
                        viewLarge: { large = LargeItem(id: $0.id) }, newFolder: { naming = .new($0) },
                        editKeywords: { keywords = KeywordDraft($0, in: env.model) },
                        showAround: { before == nil && picked == nil && (!query.isEmpty || filter != .all || env.model.scope.isActive) ? showAround : nil })
    }

    private var newSnippetButton: some View {
        Button {
            snippet = SnippetSheet(item: nil)
        } label: {
            Label("New snippet", systemImage: "plus")
                .font(.footnote.weight(.semibold))
                .textCase(nil)
        }
        .accessibilityIdentifier("history.newSnippet")
    }

    private func sendDropped(_ urls: [URL], to peers: [String]) {
        droppedFiles = nil
        Task {
            let queued = await env.model.sendFiles(urls, to: peers)
            if queued > 0 {
                let text = peers.count == 1 ? String(localized: "Queued for \(env.model.deviceName(peers[0]))")
                                            : String(localized: "Queued for \(peers.count) devices")
                env.show(Toast(text: text, symbol: "paperplane.fill"))
            } else {
                env.show(Toast(text: String(localized: "Couldn’t send the file. Check storage and whether the other device supports file transfers."),
                               symbol: "exclamationmark.triangle.fill", tint: Brand.warning))
            }
        }
    }
}

private extension View {
    /// Asks for the name of a new folder, or for another name of one.
    func folderNaming(_ naming: Binding<FolderNaming?>, model: AppModel, saved: @escaping () -> Void = {}) -> some View {
        modifier(FolderNamePrompt(naming: naming, model: model, saved: saved))
    }
}

private struct FolderNamePrompt: ViewModifier {
    @Binding var naming: FolderNaming?
    let model: AppModel
    let saved: () -> Void
    @State private var name = ""

    func body(content: Content) -> some View {
        content
            .alert(naming?.title ?? "", isPresented: Binding(get: { naming != nil }, set: { if !$0 { naming = nil } }), presenting: naming) { naming in
                TextField("Folder name", text: $name).accessibilityIdentifier("folder.name")
                Button("Save") {
                    // Not disabled without a name: an alert does not update its buttons on every version of the system.
                    guard !GroupRules.folderName(name).isEmpty else { return }
                    naming.save(name, in: model)
                    saved()
                }
                Button("Cancel", role: .cancel) {}
            }
            .onChange(of: naming) { _, naming in name = naming?.name ?? "" }
    }
}

/// Connected devices at a glance; opens the Devices sheet.
struct StatusCard: View {
    let env: AppEnvironment

    var body: some View {
        let model = env.model
        let paused = model.settings.paused
        NavigationLink(value: AppRoute.devices) {
            HStack(spacing: 12) {
                ZStack {
                    Circle()
                        .fill((paused ? Brand.warning : (model.connectedCount > 0 ? Brand.online : Color.secondary)).opacity(0.15))
                    Image(systemName: paused ? "pause.fill" : (model.connectedCount > 0 ? "dot.radiowaves.left.and.right" : "wifi"))
                        .font(.system(size: 16, weight: .semibold))
                        .foregroundStyle(paused ? Brand.warning : (model.connectedCount > 0 ? Brand.online : Color.secondary))
                }
                .frame(width: 40, height: 40)
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: model.statusLine)
                        .font(.headline)
                        .foregroundStyle(.primary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                    Text(verbatim: subtitle(model))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                .layoutPriority(1)
                Spacer(minLength: 0)
                HStack(spacing: -8) {
                    ForEach(model.otherMembers.prefix(3)) { m in
                        Image(systemName: DeviceStyle.symbol(platform: m.platform, model: m.model))
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(model.isOnline(m.id) ? Brand.iris : Color.secondary)
                            .frame(width: 30, height: 30)
                            .background(Circle().fill(Color(.secondarySystemGroupedBackground)))
                            .background(Circle().fill(Brand.iris.opacity(model.isOnline(m.id) ? 0.18 : 0.06)).padding(-2))
                    }
                }
            }
        }
        .accessibilityHint(Text("Shows your devices"))
        .accessibilityIdentifier("home.devices")
    }

    private func subtitle(_ model: AppModel) -> String {
        if model.settings.paused { return String(localized: "Tap to manage your devices") }
        if model.otherMembers.isEmpty { return String(localized: "Add a computer or phone to start") }
        let names = model.connectedMembers.map(\.name)
        if names.isEmpty { return String(localized: "Make sure they're on the same Wi-Fi") }
        return ListFormatter.localizedString(byJoining: names)
    }
}

/// The filters under the search field, by kind and by device and date (DESIGN.md §9.4).
struct FilterChips: View {
    let model: AppModel
    @Binding var filter: HistoryFilter

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            row {
                HistoryScopeButton(model: model)
                ForEach(HistoryFilter.allCases) { f in
                    let on = filter == f
                    Button {
                        withAnimation(.snappy(duration: 0.2)) { filter = f }
                    } label: {
                        Label(f.title, systemImage: f.symbol)
                            .font(.subheadline.weight(on ? .semibold : .regular))
                            .padding(.horizontal, 12)
                            .padding(.vertical, 7)
                            .foregroundStyle(on ? Color.white : Color.primary)
                            .background(Capsule().fill(on ? Brand.irisFill : Color(.secondarySystemGroupedBackground)))
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(on ? .isSelected : [])
                    .accessibilityIdentifier("filter.\(f)")
                }
            }
            if model.scope.isActive {
                row { HistoryScopeChips(model: model) }
                    .font(.subheadline.weight(.medium))
            }
        }
        .animation(.snappy(duration: 0.2), value: model.scope)
        .sensoryFeedback(.selection, trigger: filter)
    }

    private func row(@ViewBuilder _ chips: () -> some View) -> some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8, content: chips)
                .padding(.horizontal, 16)
                .padding(.vertical, 2)
        }
    }
}

/// Bottom bar: send what's on the clipboard with the system Paste button (never triggers a permission prompt).
struct SendBar: View {
    let env: AppEnvironment
    @State private var recipient: String?

    var body: some View {
        let pending = env.pendingClipboard
        HStack(spacing: 12) {
            ZStack(alignment: .topTrailing) {
                Image(systemName: icon(pending))
                    .font(.system(size: 17, weight: .semibold))
                    .foregroundStyle(pending != nil ? Color.white : Brand.iris)
                    .frame(width: 40, height: 40)
                    .background(Circle().fill(pending != nil ? Brand.iris : Brand.iris.opacity(0.14)))
            }
            VStack(alignment: .leading, spacing: 1) {
                Text(pending != nil ? title(pending!) : String(localized: "Send what you copied"))
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
                Text(pending != nil ? String(localized: "Tap Paste to send it to your devices") : String(localized: "Copy in any app, then tap Paste"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.85)
            }
            Spacer(minLength: 4)
            if env.model.otherMembers.count > 1 {
                Menu {
                    Button("All devices") { recipient = nil }
                    ForEach(env.model.otherMembers) { member in
                        Button {
                            recipient = member.id
                        } label: {
                            if recipient == member.id { Label(member.name, systemImage: "checkmark") }
                            else { Text(member.name) }
                        }
                    }
                } label: {
                    Image(systemName: recipient == nil ? "iphone.and.arrow.forward" : "paperplane.fill")
                        .foregroundStyle(Brand.iris)
                }
                .accessibilityLabel(Text("Destination device"))
                .accessibilityValue(recipient.map(env.model.deviceName) ?? String(localized: "All devices"))
            }
            PasteButton(supportedContentTypes: [.image, .url, .plainText]) { providers in
                let target = recipient
                Task { @MainActor in env.sendPasted(providers, recipient: target) }
            }
            .buttonBorderShape(.capsule)
            .labelStyle(.titleAndIcon)
            .tint(Brand.iris)
            .accessibilityIdentifier("send.paste")
        }
        .padding(.leading, 10)
        .padding(.trailing, 10)
        .padding(.vertical, 10)
        .background {
            RoundedRectangle(cornerRadius: 26, style: .continuous)
                .fill(.regularMaterial)
                .shadow(color: .black.opacity(0.12), radius: 14, y: 4)
        }
        .overlay {
            RoundedRectangle(cornerRadius: 26, style: .continuous)
                .strokeBorder(pending != nil ? Brand.iris.opacity(0.6) : Color.primary.opacity(0.06), lineWidth: pending != nil ? 1.5 : 1)
        }
        .animation(.snappy, value: pending)
    }

    private func icon(_ k: ClipboardKind?) -> String {
        switch k {
        case .image: return "photo"
        case .link: return "link"
        case .text: return "text.alignleft"
        case nil: return "paperplane.fill"
        }
    }

    private func title(_ k: ClipboardKind) -> String {
        switch k {
        case .image: return String(localized: "New image on your clipboard")
        case .link: return String(localized: "New link on your clipboard")
        case .text: return String(localized: "New text on your clipboard")
        }
    }
}

struct EmptyHistory: View {
    let filtered: Bool
    let hasDevices: Bool
    /// Set while the filters by device or date are on (DESIGN.md §9.4).
    var clearFilters: (() -> Void)?
    let addDevice: () -> Void

    var body: some View {
        VStack(spacing: 10) {
            Image(systemName: filtered ? "magnifyingglass" : "doc.on.clipboard")
                .font(.system(size: 40, weight: .light))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
            Text(filtered ? "No matches" : "Nothing here yet")
                .font(.title3.weight(.semibold))
            Text(filtered ? "Try a different search or filter." : "Copy something on any of your devices.")
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
            if let clearFilters {
                Button("Clear filters", action: clearFilters)
                    .buttonStyle(.bordered)
                    .buttonBorderShape(.capsule)
                    .padding(.top, 6)
                    .accessibilityIdentifier("history.scope.clear")
            }
            if !filtered && !hasDevices {
                Button(action: addDevice) {
                    Label("Add Device", systemImage: "plus")
                        .font(.headline)
                        .padding(.horizontal, 6)
                }
                .buttonStyle(.borderedProminent)
                .buttonBorderShape(.capsule)
                .controlSize(.large)
                .padding(.top, 6)
            }
        }
        .padding(.horizontal, 24)
    }
}

/// The shape of the notices above the bar at the bottom.
private struct NoticeCapsule: ViewModifier {
    func body(content: Content) -> some View {
        content
            .padding(.horizontal, 16)
            .padding(.vertical, 11)
            .background(Capsule().fill(.regularMaterial).shadow(color: .black.opacity(0.15), radius: 12, y: 4))
            .transition(.move(edge: .bottom).combined(with: .opacity))
    }
}

struct ToastOverlay: View {
    let toast: Toast?
    var act: (Toast.Action) -> Void = { _ in }

    var body: some View {
        if let t = toast {
            HStack(spacing: 8) {
                Image(systemName: t.symbol).foregroundStyle(t.tint)
                Text(verbatim: t.text)
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(2)
                if let action = t.action {
                    Button { act(action) } label: { if case .takeBack = action { Text("Take back") } else { Text("Undo") } }
                        .font(.subheadline.weight(.semibold))
                        .buttonStyle(.bordered)
                        .buttonBorderShape(.capsule)
                        .controlSize(.small)
                        .fixedSize()
                        .accessibilityIdentifier(action == .undo ? "toast.undo" : "toast.takeBack")
                }
            }
            .modifier(NoticeCapsule())
            .id(t.id)
            .accessibilityElement(children: t.action != nil ? .contain : .combine)
            .accessibilityIdentifier("toast")
            .sensoryFeedback(.success, trigger: t.id)
        }
    }
}

/// "Deleted" with Undo, for as long as it can be taken back (DESIGN.md §9.9).
struct DeletionBanner: View {
    let model: AppModel

    var body: some View {
        Group {
            if let deletion = model.pendingDeletion {
                HStack(spacing: 10) {
                    Image(systemName: "trash").foregroundStyle(.secondary).accessibilityHidden(true)
                    Text(verbatim: deletion.text).lineLimit(2)
                    Button("Undo") { withAnimation(.snappy) { model.undoDeletion() } }
                        .buttonStyle(.bordered)
                        .buttonBorderShape(.capsule)
                        .controlSize(.small)
                        .fixedSize()
                        .keyboardShortcut("z", modifiers: .command)
                        .accessibilityIdentifier("deletion.undo")
                }
                .font(.subheadline.weight(.semibold))
                .modifier(NoticeCapsule())
                .id(deletion.id)
                .accessibilityElement(children: .contain)
                .accessibilityIdentifier("deletion")
            }
        }
        // Nobody would look for it at the bottom in five seconds without seeing it.
        .onChange(of: model.pendingDeletion) { _, deletion in
            if let deletion { AccessibilityNotification.Announcement(deletion.text).post() }
        }
    }
}

/// "Receiving an image from MacBook Pro…" with a progress bar while a large image comes in (PROTOCOL.md §6.6). The
/// "Copied from MacBook Pro" toast takes its place when the image is in.
struct TransferOverlay: View {
    let transfer: IncomingTransfer
    let name: String
    let symbol: String
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 14, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 32, height: 32)
                .background(Circle().fill(Brand.iris))
            VStack(alignment: .leading, spacing: 6) {
                Text("Receiving an image from \(name)…")
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                HStack(spacing: 8) {
                    bar
                        .frame(height: 4)
                    Text(verbatim: detail)
                        .font(.caption.monospacedDigit())
                        .foregroundStyle(.secondary)
                        .fixedSize()
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .frame(maxWidth: 420)
        .background(RoundedRectangle(cornerRadius: 20, style: .continuous).fill(.regularMaterial).shadow(color: .black.opacity(0.15), radius: 12, y: 4))
        .transition(.move(edge: .bottom).combined(with: .opacity))
        .accessibilityElement(children: .combine)
        .accessibilityValue(transfer.fraction.map { Text($0, format: .percent.precision(.fractionLength(0))) } ?? Text(verbatim: ""))
        .accessibilityIdentifier("transfer")
    }

    private var detail: String {
        guard transfer.total > 0 else { return String(localized: "Preparing…") }
        if transfer.total >= 1_000_000 {
            return String(format: "%.1f / %.1f MB", Double(transfer.received) / 1_000_000, Double(transfer.total) / 1_000_000)
        }
        return String(format: "%d / %d KB", transfer.received / 1000, max(1, transfer.total / 1000))
    }

    private var bar: some View {
        GeometryReader { g in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.12))
                if let f = transfer.fraction {
                    Capsule().fill(Brand.iris)
                        .frame(width: max(4, g.size.width * f))
                        .animation(.easeOut(duration: 0.3), value: f)
                } else if reduceMotion {
                    Capsule().fill(Brand.iris.opacity(0.55)).frame(width: g.size.width * 0.3)
                } else {
                    TimelineView(.animation) { timeline in
                        let phase = timeline.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1.3) / 1.3
                        let w = g.size.width * 0.32
                        Capsule().fill(Brand.iris).frame(width: w).offset(x: -w + (g.size.width + w) * phase)
                    }
                }
            }
            .clipShape(Capsule())
        }
    }
}

struct ClipRowView: View {
    let env: AppEnvironment
    let item: ClipItem
    /// Whether this item is picked; nil while nothing is being picked.
    let picked: Bool?
    /// What is being searched for, empty for nothing.
    let query: String
    /// Says which folder it is in, because it does not stand there.
    var namesFolder = true
    let actions: ClipMenuActions
    let onTap: () -> Void
    /// So much of a name can still be recognized.
    @ScaledMetric(relativeTo: .caption) private var shortName: CGFloat = 48

    var body: some View {
        let model = env.model
        let sc = item.clip
        let content = ClipContent.of(sc.clip)
        let masked = model.isMasked(item)
        let picture = LinkPicture.of(sc, in: model, side: 220)
        Button(action: onTap) {
            HStack(spacing: 12) {
                if let picked {
                    Image(systemName: picked ? "checkmark.circle.fill" : "circle")
                        .font(.title3)
                        .foregroundStyle(picked ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.tertiary))
                        .opacity(model.canSelect(item) ? 1 : 0)
                        .accessibilityHidden(true)
                }
                leading(content, sc, picture)
                    .frame(width: picture?.isWide == true ? 70 : 44, height: 44)
                VStack(alignment: .leading, spacing: 4) {
                    if masked {
                        // Sensitive text stays masked until it is shown (DESIGN.md §7.1).
                        Text(verbatim: AppModel.maskedTitle(sc.clip))
                            .font(.body.weight(.medium))
                            .lineLimit(1)
                    } else {
                        title(content, sc)
                    }
                    source(sc)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    if namesFolder, let folder = item.folder {
                        HStack(spacing: 4) {
                            Image(systemName: "folder.fill").font(.caption2).accessibilityHidden(true)
                            Text(verbatim: folder).lineLimit(1)
                        }
                        .font(.caption.weight(.medium))
                        .foregroundStyle(Brand.iris)
                    }
                    if !item.keywords.isEmpty { keywords }
                    if sc.clip.isSensitive { SensitiveCountdown(clip: sc) }
                    ClipReceiptLabels(item: item, model: model)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                if item.pinned {
                    Image(systemName: "pin.fill")
                        .font(.caption)
                        .foregroundStyle(Brand.iris)
                        .accessibilityLabel(Text("Pinned"))
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityIdentifier("clip.row")
        .accessibilityAddTraits(picked == true ? .isSelected : [])
        .swipeActions(edge: .trailing) {
            Button(role: .destructive) {
                model.deleteWithUndo([item])
            } label: {
                Label("Delete", systemImage: "trash")
            }
        }
        .swipeActions(edge: .leading) {
            if sc.clip.isPinnable {
                Button {
                    model.togglePin(item)
                } label: {
                    Label(item.pinned ? "Unpin" : "Pin", systemImage: item.pinned ? "pin.slash" : "pin")
                }
                .tint(Brand.iris)
            } else if sc.clip.isSensitive {
                Button {
                    model.setRevealed(item, masked)
                } label: {
                    Label(masked ? "Show" : "Hide", systemImage: masked ? "eye" : "eye.slash")
                }
                .tint(Brand.warning)
            }
        }
        .onDrag { model.dragProvider(item) }
        .contextMenu {
            ClipMenu(model: model, item: item, actions: actions) { ShareClipLink(model: model, clip: sc) }
        } preview: {
            ClipPreview(env: env, item: item)
        }
        .accessibilityHint(picked == nil ? Text("Copies to the clipboard") : Text("Select"))
    }

    /// "MacBook Pro · Safari · 3 min ago". The name of the app is the first to be shortened (DESIGN.md §9.6). Where one line would
    /// leave nothing of the names, on a narrow screen or with large text, there are more.
    private func source(_ sc: StoredClip) -> some View {
        let model = env.model
        let device = HStack(spacing: 4) {
            Image(systemName: model.sourceSymbol(sc)).font(.caption2)
            Text(verbatim: model.sourceName(sc)).lineLimit(1).frame(idealWidth: shortName)
        }
        let app = sc.clip.app.map { Text(verbatim: $0).lineLimit(1).frame(idealWidth: shortName) }
        let time = Text(verbatim: Format.relative(sc.orderingTs)).lineLimit(1)
        let dot = Text(verbatim: "·").fixedSize().accessibilityHidden(true)
        let tag = sc.clip.isSnippet ? SnippetTag() : nil
        return ViewThatFits(in: .horizontal) {
            HStack(spacing: 4) {
                device.layoutPriority(1)
                if let app { dot; app }
                dot
                time.layoutPriority(2)
                tag
            }
            VStack(alignment: .leading, spacing: 2) {
                device
                HStack(spacing: 4) {
                    if let app { app; dot }
                    time.layoutPriority(2)
                    tag
                }
            }
            VStack(alignment: .leading, spacing: 2) {
                device
                app
                time
                tag
            }
        }
    }

    @ViewBuilder
    private func leading(_ content: ClipContent, _ sc: StoredClip, _ picture: LinkPicture.Shown?) -> some View {
        let shape = RoundedRectangle(cornerRadius: 10, style: .continuous)
        switch content {
        case _ where sc.clip.isSensitive: tile("lock.fill", Brand.warning)
        case .image:
            if let img = Thumbs.shared.image(id: sc.id, url: env.model.node.blobURL(for: sc.id)) {
                Image(uiImage: img).resizable().scaledToFill().frame(width: 44, height: 44).clipShape(shape)
                    .overlay(shape.strokeBorder(Color.primary.opacity(0.08)))
            } else {
                tile("photo", Color.secondary)
            }
        case .link:
            LinkPictureView(picture: picture, symbolSize: 17).clipShape(shape)
                .overlay { if picture != nil { shape.strokeBorder(Color.primary.opacity(0.08)) } }
        case .color(let hex):
            shape.fill(Format.color(hex) ?? .gray)
                .overlay(shape.strokeBorder(Color.primary.opacity(0.12)))
                .padding(5)
        case .text: tile("text.alignleft", Color.secondary)
        }
    }

    private func tile(_ symbol: String, _ tint: Color) -> some View {
        RoundedRectangle(cornerRadius: 10, style: .continuous)
            .fill(tint == Brand.iris || tint == Brand.warning ? tint.opacity(0.13) : Color(.tertiarySystemFill))
            .overlay(Image(systemName: symbol).font(.system(size: 17, weight: .medium)).foregroundStyle(tint))
    }

    @ViewBuilder
    private func title(_ content: ClipContent, _ sc: StoredClip) -> some View {
        switch content {
        case .text(let t):
            (sc.clip.isSnippet ? Text(SnippetTokens.highlighted(Format.preview(t, maxLines: 2))) : Text(verbatim: Format.preview(t, maxLines: 2)))
                .font(.body)
                .lineLimit(2)
                .foregroundStyle(.primary)
        case .link(let url):
            let (host, path) = url.legible
            VStack(alignment: .leading, spacing: 1) {
                if let title = sc.title {
                    Text(verbatim: title).font(.body.weight(.semibold)).lineLimit(2)
                    Text(verbatim: host + path).font(.subheadline).foregroundStyle(.secondary).lineLimit(1)
                } else {
                    Text(verbatim: host).font(.body.weight(.semibold)).lineLimit(1)
                    if !path.isEmpty { Text(verbatim: path).font(.subheadline).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle) }
                }
            }
        case .color(let hex):
            Text(verbatim: Format.colorTitle(hex)).font(.body.monospaced()).lineLimit(1)
        case .image:
            if let found = env.model.foundInImage(item, query: query) {
                Text("In the image: \(found)").font(.body).lineLimit(2)
            } else {
                let dims = (sc.clip.w ?? 0) > 0 ? "\(sc.clip.w!)×\(sc.clip.h ?? 0) · " : ""
                (Text("Image").font(.body) + Text(verbatim: "  " + dims + Format.bytes(sc.clip.size ?? 0)).font(.subheadline).foregroundColor(.secondary))
                    .lineLimit(1)
            }
        }
    }
}

private extension ClipRowView {
    /// As many as there is room for, and at least one (DESIGN.md §10.1).
    var keywords: some View {
        ViewThatFits(in: .horizontal) {
            keywords(4).fixedSize()
            keywords(3).fixedSize()
            keywords(2).fixedSize()
            keywords(1)
        }
        .font(.caption)
    }

    private func keywords(_ count: Int) -> some View {
        HStack(spacing: 6) { KeywordLabels(words: item.keywords, query: query, count: count) }
    }
}

/// "Share" in the menu of an item; the image is only read when the menu opens.
private struct ShareClipLink: View {
    let model: AppModel
    let clip: StoredClip

    var body: some View {
        if clip.clip.isImage, let img = UIImage(contentsOfFile: model.node.blobURL(for: clip.id).path) {
            ShareLink(item: Image(uiImage: img), preview: SharePreview(Text("Image"), image: Image(uiImage: img))) {
                Label("Share", systemImage: "square.and.arrow.up")
            }
        } else if let text = model.filled(clip.clip).text {
            ShareLink(item: text) { Label("Share", systemImage: "square.and.arrow.up") }
        }
    }
}

/// A text or link as a QR code, on a bright screen while it is open (DESIGN.md §8.1).
private struct QRSheet: View {
    let text: String
    @Environment(\.dismiss) private var dismiss
    @State private var brightness: CGFloat?

    var body: some View {
        NavigationStack {
            ScrollView {
                ClipQRCode(text: text, size: 300)
                    .padding(20)
                    .frame(maxWidth: .infinity)
            }
            .scrollBounceBehavior(.basedOnSize)
            .navigationTitle("Show QR code")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("sheet.done") } }
        }
        .onAppear {
            guard let screen = Self.screen else { return }
            brightness = screen.brightness
            screen.brightness = 1
        }
        .onDisappear { if let brightness { Self.screen?.brightness = brightness } }
    }

    private static var screen: UIScreen? { UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.first?.screen }
}

/// A new calendar event, filled in from a date in a text. The system's own editor saves it; Nearclip never reads the calendar.
private struct EventEditor: UIViewControllerRepresentable {
    let event: EventDraft
    let onFinish: () -> Void

    final class Coordinator: NSObject, EKEventEditViewDelegate {
        let onFinish: () -> Void
        init(_ onFinish: @escaping () -> Void) { self.onFinish = onFinish }
        func eventEditViewController(_ controller: EKEventEditViewController, didCompleteWith action: EKEventEditViewAction) { onFinish() }
    }

    func makeCoordinator() -> Coordinator { Coordinator(onFinish) }

    func makeUIViewController(context: Context) -> EKEventEditViewController {
        let store = EKEventStore()
        let new = EKEvent(eventStore: store)
        new.title = event.title
        new.startDate = event.start
        // The last day of an all-day event counts as part of it here.
        new.endDate = event.allDay ? event.start : event.end
        new.isAllDay = event.allDay
        let editor = EKEventEditViewController()
        editor.eventStore = store
        editor.event = new
        editor.editViewDelegate = context.coordinator
        return editor
    }

    func updateUIViewController(_ controller: EKEventEditViewController, context: Context) {}
}

struct ClipPreview: View {
    let env: AppEnvironment
    let item: ClipItem

    var body: some View {
        let sc = item.clip
        Group {
            if sc.clip.isImage, let img = UIImage(contentsOfFile: env.model.node.blobURL(for: sc.id).path) {
                Image(uiImage: img).resizable().scaledToFit()
            } else if env.model.isMasked(item) {
                VStack(spacing: 10) {
                    Image(systemName: "lock.fill").font(.title2).foregroundStyle(Brand.warning)
                    Text(verbatim: AppModel.maskedTitle(sc.clip)).font(.headline)
                    SensitiveCountdown(clip: sc)
                }
                .padding(30)
            } else {
                ScrollView {
                    if let picture = LinkPicture.of(sc, in: env.model), picture.isWide {
                        Image(decorative: picture.image, scale: 1).resizable().scaledToFit()
                    }
                    Text(verbatim: sc.clip.text ?? "")
                        .font(.body)
                        .padding(18)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
        .frame(width: 340)
        .frame(maxHeight: 420)
    }
}

