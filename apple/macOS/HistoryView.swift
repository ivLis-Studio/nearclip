import AppKit
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

struct HistoryView: View {
    let model: AppModel
    @Bindable var state: PanelState
    let queue: PasteQueueController
    let shortcuts: Shortcuts
    let actions: PanelActions
    @FocusState private var searchFocused: Bool
    @State private var dropTargeted = false

    var body: some View {
        // App lock (DESIGN.md §7.3): nothing of the history shows until the user unlocks.
        if model.locked {
            LockedView(model: model)
                .frame(width: HistoryPanelController.size.width, height: HistoryPanelController.size.height)
        } else {
            history
        }
    }

    private var history: some View {
        let sections = state.sections(model)
        return VStack(spacing: 0) {
            header
                .padding(.horizontal, 14)
                .padding(.top, 12)
                .padding(.bottom, 10)
            searchField
                .padding(.horizontal, 12)
            if model.scope.isActive {
                HStack(spacing: 6) { HistoryScopeChips(model: model) }
                    .font(.system(size: 11.5, weight: .medium))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12)
                    .padding(.top, 8)
                    .transition(.opacity)
            }
            filterBar
                .padding(.horizontal, 12)
                .padding(.top, 8)
                .padding(.bottom, 8)
            PanelBanners(model: model, openToken: state.openToken, settings: actions.settings)
            Divider().opacity(0.5)
            if sections.isEmpty {
                emptyState
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                list(sections)
            }
            Divider().opacity(0.5)
            VStack(spacing: 8) {
                if let deletion = model.pendingDeletion { undoBar(deletion) }
                if state.picked != nil {
                    PickBar(model: model, state: state, actions: actions)
                } else if model.pendingDeletion == nil {
                    footer
                }
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 9)
        }
        .frame(width: HistoryPanelController.size.width, height: HistoryPanelController.size.height)
        .overlay {
            if dropTargeted { DropOverlay() }
        }
        .overlay {
            if let editing = state.snippetEditor {
                snippetEditor(editing)
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
            }
        }
        .overlay {
            if let item = state.shortcutItem {
                dialog(ItemShortcutEditor(shortcuts: shortcuts, item: item) { state.shortcutItem = nil })
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
            }
        }
        .overlay {
            if let naming = state.naming {
                dialog(FolderNameEditor(model: model, naming: naming, saved: state.endPicking) { state.naming = nil })
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
            }
        }
        .overlay {
            if let text = state.qrText {
                qrCode(text)
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
            }
        }
        // Text, images and files dropped here are sent like a new copy; files as a copied batch (DESIGN.md §7.1).
        .onDrop(of: [.fileURL, .image, .plainText, .url], isTargeted: $dropTargeted) { providers in
            Task { if let dropped = await Dropped.load(providers) { model.send(dropped) } }
            return true
        }
        .animation(.easeOut(duration: 0.15), value: state.snippetEditor)
        .animation(.easeOut(duration: 0.15), value: state.shortcutItem)
        .animation(.easeOut(duration: 0.15), value: state.naming)
        .animation(.easeOut(duration: 0.15), value: state.qrText)
        .animation(.easeOut(duration: 0.15), value: model.scope)
        .onChange(of: state.focusToken) { _, _ in searchFocused = true }
        .onChange(of: state.hasDialog) { _, open in if !open { searchFocused = true } }
        .onChange(of: state.query) { _, _ in state.selection = state.flat(model).first?.id }
        .onChange(of: state.filter) { _, _ in state.selection = state.flat(model).first?.id }
        .onChange(of: model.scope) { _, _ in state.selection = state.flat(model).first?.id }
        .onChange(of: PanelState.stops(sections)) { old, new in
            // The selected row is gone: the one that takes its place is next, also for deleting several in a row.
            guard let i = old.firstIndex(where: { $0 == state.selection }), !new.contains(old[i]) else { return }
            state.selection = new.isEmpty ? nil : new[min(i, new.count - 1)]
        }
        .onChange(of: model.pendingDeletion) { _, deletion in
            if let deletion { AccessibilityNotification.Announcement(deletion.text).post() }
        }
    }

    private func snippetEditor(_ editing: PanelState.SnippetEditing) -> some View {
        var item: ClipItem?
        if case .edit(let i) = editing { item = i }
        return dialog(SnippetEditor(model: model, editing: item) { state.snippetEditor = nil }.frame(height: 330))
    }

    /// Something to fill in, over the list.
    private func dialog(_ content: some View) -> some View {
        content
            .background(.regularMaterial)
            .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))
            .shadow(color: .black.opacity(0.25), radius: 18, y: 6)
            .padding(10)
            .frame(maxHeight: .infinity, alignment: .top)
            .padding(.top, 40)
    }

    /// A click anywhere closes it.
    private func qrCode(_ text: String) -> some View {
        ZStack(alignment: .topTrailing) {
            ClipQRCode(text: text, size: 284)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            Button { state.qrText = nil } label: {
                Image(systemName: "xmark.circle.fill").font(.system(size: 15)).foregroundStyle(.tertiary)
            }
            .buttonStyle(.plain)
            .padding(12)
            .accessibilityLabel(Text("Close"))
        }
        .background(.regularMaterial)
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))
        .shadow(color: .black.opacity(0.25), radius: 18, y: 6)
        .padding(10)
        .contentShape(Rectangle())
        .onTapGesture { state.qrText = nil }
    }

    // MARK: Header

    private var header: some View {
        HStack(spacing: 9) {
            Image("BrandMark")
                .resizable()
                .frame(width: 22, height: 22)
                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                .accessibilityHidden(true)
            Text(verbatim: "Nearclip")
                .font(.system(size: 15, weight: .semibold))
            Spacer()
            DeviceStack(model: model)
                .onTapGesture { actions.settings(.devices) }
                .help(Text(model.statusLine))
            Button(action: actions.transfers) {
                Image(systemName: model.fileTransfers.contains { $0.status == .offered } ? "arrow.left.arrow.right.circle.fill" : "arrow.left.arrow.right.circle")
                    .foregroundStyle(Brand.iris)
            }
            .buttonStyle(.plain)
            .help("Transfers")
            .accessibilityLabel("Transfers")
            Menu {
                Button("Add Device…", systemImage: "plus") { actions.addDevice() }
                Toggle("Paste in order", systemImage: "list.number", isOn: Binding(get: { queue.isOpen }, set: { _ in actions.toggleQueue() }))
                if model.settings.paused {
                    Button("Resume Syncing", systemImage: "play.circle") { model.setPaused(false) }
                } else {
                    Menu("Pause Syncing", systemImage: "pause.circle") { PauseChoices(model: model) }
                }
                Divider()
                Button("Settings…", systemImage: "gearshape") { actions.settings(.general) }
                Button("Quit Nearclip", systemImage: "power") { NSApp.terminate(nil) }
            } label: {
                Image(systemName: "ellipsis.circle")
                    .font(.system(size: 15))
                    .foregroundStyle(.secondary)
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .accessibilityLabel(Text("More"))
        }
    }

    // MARK: Search & filters

    private var searchField: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(.secondary)
            TextField("Search history", text: $state.query)
                .textFieldStyle(.plain)
                .font(.system(size: 13))
                .focused($searchFocused)
            if !state.query.isEmpty {
                Button {
                    state.query = ""
                } label: {
                    Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(Text("Clear search"))
            }
            HistoryScopeButton(model: model)
                .menuStyle(.button)
                .buttonStyle(.plain)
                .menuIndicator(.hidden)
                .font(.system(size: 14))
                .fixedSize()
                .help(Text("Filter by device and date"))
        }
        .padding(.horizontal, 9)
        .frame(height: 30)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.06)))
        .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Color.primary.opacity(searchFocused ? 0.12 : 0.05)))
    }

    private var filterBar: some View {
        HStack(spacing: 4) {
            ForEach(HistoryFilter.allCases) { f in
                let on = state.filter == f
                Button {
                    withAnimation(.easeOut(duration: 0.15)) { state.filter = f }
                } label: {
                    Text(f.title)
                        .font(.system(size: 12, weight: on ? .semibold : .regular))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 4)
                        .foregroundStyle(on ? Brand.iris : Color.secondary)
                        .background(Capsule().fill(on ? Brand.iris.opacity(0.14) : Color.clear))
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(on ? .isSelected : [])
            }
            Spacer(minLength: 0)
        }
    }

    // MARK: List

    /// What the list shows from top to bottom. A line has all that its view cannot look up itself: lines that stay on screen while
    /// the list around them changes would keep what a closure has captured.
    private enum Line: Identifiable {
        case header(PanelState.Section, isFirst: Bool)
        case folder(PinnedFolder, id: String)
        /// With its place among all rows, for the ⌘1–⌘9 hints.
        case row(ClipItem, place: Int, inFolder: Bool)

        var id: String {
            switch self {
            case .header(let section, _): return "header/" + section.id
            case .folder(_, let id): return id
            case .row(let item, _, _): return item.id
            }
        }

        static func all(_ sections: [PanelState.Section]) -> [Line] {
            var lines: [Line] = [], place = 0
            for section in sections {
                lines.append(section.folder.map { .folder($0, id: section.id) } ?? .header(section, isFirst: lines.isEmpty))
                for item in section.items {
                    lines.append(.row(item, place: place, inFolder: section.folder != nil))
                    place += 1
                }
            }
            return lines
        }
    }

    private func list(_ sections: [PanelState.Section]) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(Line.all(sections)) { line in
                        switch line {
                        case .header(let section, let isFirst):
                            sectionHeader(section, isFirst: isFirst)
                        case .folder(let folder, let id):
                            FolderRow(model: model, state: state, folder: folder, id: id)
                        case .row(let item, let place, let inFolder):
                            ClipRow(model: model, state: state, item: item, place: place, shortcuts: shortcuts, actions: actions.menu, onTap: { tapped(item) })
                                .padding(.leading, inFolder ? 14 : 0)
                        }
                    }
                }
                .padding(.horizontal, 6)
                .padding(.vertical, 6)
            }
            .scrollIndicators(.automatic)
            .onChange(of: state.selection) { _, sel in
                guard let sel else { return }
                withAnimation(.easeOut(duration: 0.12)) { proxy.scrollTo(sel) }
            }
        }
    }

    private func sectionHeader(_ section: PanelState.Section, isFirst: Bool) -> some View {
        HStack {
            Text(section.title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.secondary)
                .accessibilityAddTraits(.isHeader)
            Spacer()
            if section.id == "pinned" { newSnippetButton }
        }
        .padding(.leading, 10)
        .padding(.trailing, 6)
        .padding(.top, isFirst ? 4 : 12)
        .padding(.bottom, 4)
    }

    /// A click copies. ⌘-click picks items and ⇧-click extends the choice, and once something is picked every click
    /// picks (DESIGN.md §8.2).
    private func tapped(_ item: ClipItem) {
        let flags = NSEvent.modifierFlags
        if flags.contains(.shift) {
            state.extendPick(to: item, model)
        } else if flags.contains(.command) || state.picked != nil {
            state.togglePick(item, model)
        } else {
            actions.menu.copy(item)
        }
    }

    /// "New snippet" in the Pinned section and filter (DESIGN.md §7.1).
    private var newSnippetButton: some View {
        Button {
            state.snippetEditor = .new
        } label: {
            Label("New snippet", systemImage: "plus")
                .font(.system(size: 11, weight: .medium))
        }
        .buttonStyle(.borderless)
        .foregroundStyle(Brand.iris)
        .accessibilityIdentifier("history.newSnippet")
    }

    private var emptyState: some View {
        let filtered = !state.query.isEmpty || state.filter != .all || model.scope.isActive
        return VStack(spacing: 8) {
            Image(systemName: filtered ? "magnifyingglass" : "doc.on.clipboard")
                .font(.system(size: 30, weight: .light))
                .foregroundStyle(.tertiary)
                .padding(.bottom, 4)
            Text(filtered ? "No matches" : "Nothing here yet")
                .font(.system(size: 14, weight: .semibold))
            Text(filtered ? "Try a different search or filter." : "Copy something on any of your devices.")
                .font(.system(size: 12))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
            if !filtered && model.otherMembers.isEmpty {
                Button {
                    actions.addDevice()
                } label: {
                    Label("Add Device", systemImage: "plus")
                }
                .buttonStyle(.borderedProminent)
                .tint(Brand.iris)
                .padding(.top, 8)
            }
            if model.scope.isActive {
                Button("Clear filters") { model.scope = HistoryScope() }
                    .padding(.top, 8)
                    .accessibilityIdentifier("history.scope.clear")
            } else if state.filter == .pinned && state.query.isEmpty {
                newSnippetButton
                    .padding(.top, 8)
            }
        }
        .padding(30)
    }

    // MARK: Footer

    /// "3 deleted" with Undo, for as long as the deletion can be taken back (DESIGN.md §9.9).
    private func undoBar(_ deletion: PendingDeletion) -> some View {
        HStack(spacing: 7) {
            Image(systemName: deletion.folder == nil ? "trash" : "folder")
                .font(.system(size: 11))
            Text(verbatim: deletion.text)
                .font(.system(size: 11.5))
            Spacer()
            Button { model.undoDeletion() } label: {
                HStack(spacing: 6) {
                    Text("Undo").font(.system(size: 11.5, weight: .semibold)).foregroundStyle(Brand.iris)
                    Text(verbatim: "⌘Z").font(.system(size: 11, design: .rounded)).foregroundStyle(.tertiary)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel(Text("Undo"))
            .accessibilityIdentifier("deletion.undo")
        }
        .foregroundStyle(.secondary)
        // As high as the footer it stands in for.
        .frame(minHeight: 16)
    }

    private var footer: some View {
        let paused = model.settings.paused
        let color: Color = paused ? Brand.warning : (model.connectedCount > 0 ? Brand.online : Color.secondary.opacity(0.6))
        return HStack(spacing: 7) {
            Circle().fill(color).frame(width: 7, height: 7)
            Text(model.statusLine)
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)
            Spacer()
            Button {
                actions.addDevice()
            } label: {
                Image(systemName: "plus")
                    .font(.system(size: 12, weight: .medium))
            }
            .buttonStyle(.borderless)
            .help(Text("Add Device…"))
            .accessibilityLabel(Text("Add Device"))
            if paused {
                Button {
                    model.setPaused(false)
                } label: {
                    Image(systemName: "play.fill").font(.system(size: 11, weight: .medium))
                }
                .buttonStyle(.borderless)
                .help(Text("Resume Syncing"))
                .accessibilityLabel(Text("Resume Syncing"))
            } else {
                Menu {
                    PauseChoices(model: model)
                } label: {
                    Image(systemName: "pause.fill")
                        .font(.system(size: 11, weight: .medium))
                }
                .menuStyle(.button)
                .buttonStyle(.borderless)
                .menuIndicator(.hidden)
                .fixedSize()
                // A menu draws its label in the full text color; the button next to it is secondary.
                .opacity(0.55)
                .help(Text("Pause Syncing"))
                .accessibilityLabel(Text("Pause Syncing"))
            }
        }
        .foregroundStyle(.secondary)
    }
}

/// Replaces the footer while items are being picked: how many, a folder for them, Delete, "Copy together" and "Paste in order"
/// (DESIGN.md §8.2, §9.1, §9.5).
private struct PickBar: View {
    let model: AppModel
    let state: PanelState
    let actions: PanelActions

    var body: some View {
        let items = state.pickedItems(model)
        // Side by side where the language is short enough.
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 8) {
                count(items)
                together(items)
            }
            VStack(alignment: .trailing, spacing: 8) {
                HStack(spacing: 8) { count(items) }
                HStack(spacing: 8) { together(items) }
            }
        }
        .controlSize(.small)
    }

    @ViewBuilder
    private func count(_ items: [ClipItem]) -> some View {
        Button { state.endPicking() } label: {
            Image(systemName: "xmark.circle.fill")
                .font(.system(size: 13))
                .foregroundStyle(.tertiary)
        }
        .buttonStyle(.plain)
        .help(Text("Cancel"))
        .accessibilityLabel(Text("Cancel"))
        Text("\(String(items.count)) selected")
            .font(.system(size: 11.5))
            .foregroundStyle(.secondary)
            .lineLimit(1)
            .fixedSize()
        Spacer(minLength: 4)
        FolderMenu(model: model, items: items, newFolder: actions.menu.newFolder, moved: state.endPicking)
            .labelStyle(.iconOnly)
            .menuIndicator(.hidden)
            .fixedSize()
            .disabled(!items.contains { $0.clip.clip.isPinnable })
            .help(Text("Move to folder"))
            .accessibilityIdentifier("pick.folder")
        Button {
            model.deleteWithUndo(items)
            state.endPicking()
        } label: {
            Image(systemName: "trash")
        }
        .disabled(items.isEmpty)
        .help(Text("Delete from All Devices"))
        .accessibilityLabel(Text("Delete from All Devices"))
        .accessibilityIdentifier("pick.delete")
    }

    @ViewBuilder
    private func together(_ items: [ClipItem]) -> some View {
        Button("Copy together", action: actions.copyTogether)
            .disabled(!items.contains { $0.clip.clip.isText })
            .fixedSize()
            .accessibilityIdentifier("pick.copy")
        Button("Paste in order") { actions.pasteInOrder(items) }
            .buttonStyle(.borderedProminent)
            .tint(Brand.irisFill)
            .disabled(items.count < 2)
            .fixedSize()
            .accessibilityIdentifier("pick.queue")
    }
}

/// Small overlapping avatars of the other devices; online ones carry a green dot.
struct DeviceStack: View {
    let model: AppModel

    var body: some View {
        let others = model.otherMembers.sorted { (model.isOnline($0.id) ? 0 : 1, $0.addedAt) < (model.isOnline($1.id) ? 0 : 1, $1.addedAt) }
        HStack(spacing: -6) {
            ForEach(others.prefix(4)) { m in
                let on = model.isOnline(m.id)
                ZStack(alignment: .bottomTrailing) {
                    Circle()
                        .fill(on ? Brand.iris.opacity(0.22) : Color.primary.opacity(0.08))
                        .background(Circle().fill(.thinMaterial))
                        .overlay(Image(systemName: DeviceStyle.symbol(platform: m.platform, model: m.model))
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(on ? Brand.iris : Color.secondary))
                        .frame(width: 24, height: 24)
                    if on {
                        Circle().fill(Brand.online)
                            .frame(width: 8, height: 8)
                            .overlay(Circle().strokeBorder(Color(nsColor: .windowBackgroundColor), lineWidth: 1.5))
                            .offset(x: 1, y: 1)
                    }
                }
                .help(Text(verbatim: m.name))
            }
            if others.count > 4 {
                Text(verbatim: "+\(others.count - 4)")
                    .font(.system(size: 10, weight: .semibold))
                    .frame(width: 24, height: 24)
                    .background(Circle().fill(Color.primary.opacity(0.08)))
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(model.statusLine))
    }
}

struct ClipRow: View {
    let model: AppModel
    let state: PanelState
    let item: ClipItem
    /// Among all rows, for the ⌘1–⌘9 hints.
    let place: Int
    let shortcuts: Shortcuts
    let actions: ClipMenuActions
    let onTap: () -> Void
    @State private var hovering = false

    /// Items are being picked, and which one this is: "Copy together" and "Paste in order" keep the order (DESIGN.md §9.1).
    private var picking: Bool { state.picked != nil }
    private var pick: Int? { state.place(of: item).map { $0 + 1 } }

    var body: some View {
        let sc = item.clip
        let content = ClipContent.of(sc.clip)
        let masked = model.isMasked(item)
        HStack(spacing: 10) {
            leading(content, sc)
                .frame(width: 36, height: 36)
            VStack(alignment: .leading, spacing: 3) {
                if masked {
                    // Sensitive text stays masked until it is shown (DESIGN.md §7.1).
                    Text(verbatim: AppModel.maskedTitle(sc.clip))
                        .font(.system(size: 13, weight: .medium))
                        .lineLimit(1)
                } else {
                    title(content, sc)
                }
                HStack(spacing: 4) {
                    Image(systemName: model.sourceSymbol(sc))
                        .font(.system(size: 9.5))
                    Text(verbatim: model.sourceName(sc))
                        .lineLimit(1)
                        .layoutPriority(2)
                    // The first to be shortened when the line is too long (DESIGN.md §9.6).
                    if let app = sc.clip.app {
                        Text(verbatim: "·").fixedSize()
                        Text(verbatim: app)
                            .lineLimit(1)
                    }
                    Text(verbatim: "·").fixedSize()
                    Text(verbatim: Format.relative(sc.orderingTs))
                        .lineLimit(1)
                        .layoutPriority(3)
                    // The results of a search are not in their folders.
                    if !state.query.isEmpty, let folder = item.folder {
                        Image(systemName: "folder.fill")
                            .font(.system(size: 9))
                            .foregroundStyle(Brand.iris)
                        Text(verbatim: folder)
                            .lineLimit(1)
                            .layoutPriority(1)
                    } else if item.pinned {
                        Image(systemName: "pin.fill")
                            .font(.system(size: 9))
                            .foregroundStyle(Brand.iris)
                    }
                    if sc.clip.isSnippet { SnippetTag() }
                }
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                if sc.clip.isSensitive { SensitiveCountdown(clip: sc, font: .system(size: 11)) }
                ClipReceiptLabels(item: item, model: model)
            }
            Spacer(minLength: 4)
            trailing
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 7)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(state.selection == item.id ? Brand.iris.opacity(0.15) : (hovering ? Color.primary.opacity(0.05) : Color.clear))
        )
        .contentShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .onHover { hovering = $0 }
        .onTapGesture(perform: onTap)
        .onDrag { model.dragProvider(item) }
        .contextMenu {
            ClipMenu(model: model, item: item, actions: actions) { ItemShortcutMenu(shortcuts: shortcuts, item: item) { state.shortcutItem = $0 } }
        }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .accessibilityAddTraits(pick == nil ? [] : .isSelected)
        .accessibilityAction { onTap() }
        .accessibilityValue(Text(verbatim: pick.map(String.init) ?? ""))
        .accessibilityHint(picking ? Text("Select") : Text("Copies to the clipboard"))
    }

    @ViewBuilder
    private func leading(_ content: ClipContent, _ sc: StoredClip) -> some View {
        let shape = RoundedRectangle(cornerRadius: 7, style: .continuous)
        switch content {
        case _ where sc.clip.isSensitive:
            symbolTile("lock.fill", tint: Brand.warning)
        case .image:
            if let img = Thumbnails.shared.image(id: sc.id, url: model.node.blobURL(for: sc.id)) {
                Image(nsImage: img)
                    .resizable()
                    .scaledToFill()
                    .frame(width: 36, height: 36)
                    .clipShape(shape)
                    .overlay(shape.strokeBorder(Color.primary.opacity(0.1)))
            } else {
                symbolTile("photo", tint: .secondary)
            }
        case .link:
            symbolTile("link", tint: Brand.iris)
        case .color(let hex):
            shape.fill(Format.color(hex) ?? .gray)
                .overlay(shape.strokeBorder(Color.primary.opacity(0.15)))
                .padding(4)
        case .text:
            symbolTile("text.alignleft", tint: .secondary)
        }
    }

    private func symbolTile(_ symbol: String, tint: Color) -> some View {
        RoundedRectangle(cornerRadius: 7, style: .continuous)
            .fill(tint == Brand.iris || tint == Brand.warning ? tint.opacity(0.12) : Color.primary.opacity(0.06))
            .overlay(Image(systemName: symbol).font(.system(size: 14, weight: .medium)).foregroundStyle(tint))
    }

    @ViewBuilder
    private func title(_ content: ClipContent, _ sc: StoredClip) -> some View {
        switch content {
        case .text(let t):
            let preview = Format.preview(t, maxLines: 2)
            (sc.clip.isSnippet ? Text(SnippetTokens.highlighted(preview)) : Text(verbatim: preview.isEmpty ? " " : preview))
                .font(Self.looksLikeCode(t) ? .system(size: 12, design: .monospaced) : .system(size: 13))
                .lineLimit(2)
                .truncationMode(.tail)
        case .link(let url):
            let host = url.host() ?? url.absoluteString, path = url.path().count > 1 ? url.path() : ""
            if let title = sc.title {
                Text(verbatim: title)
                    .font(.system(size: 13, weight: .semibold))
                    .lineLimit(1)
                Text(verbatim: host + path)
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .truncationMode(.middle)
            } else {
                (Text(verbatim: host).fontWeight(.semibold) + Text(verbatim: path).foregroundColor(.secondary))
                    .font(.system(size: 13))
                    .lineLimit(1)
                    .truncationMode(.middle)
            }
        case .color(let hex):
            Text(verbatim: Format.colorTitle(hex))
                .font(.system(size: 13, design: .monospaced))
                .lineLimit(1)
        case .image:
            if let found = model.foundInImage(item, query: state.query) {
                Text("In the image: \(found)")
                    .font(.system(size: 13))
                    .lineLimit(2)
            } else {
                let dims = (sc.clip.w ?? 0) > 0 ? " · \(sc.clip.w!)×\(sc.clip.h ?? 0)" : ""
                (Text("Image") + Text(verbatim: dims + " · " + Format.bytes(sc.clip.size ?? 0)).foregroundColor(.secondary))
                    .font(.system(size: 13))
                    .lineLimit(1)
            }
        }
    }

    /// Judged by the beginning, which is enough and quick for a text of any length.
    static func looksLikeCode(_ t: String) -> Bool {
        let lines = t.prefix(4000).split(whereSeparator: \.isNewline)
        guard lines.count > 1 else { return false }
        let codeish = lines.prefix(6).filter { $0.hasPrefix("  ") || $0.hasPrefix("\t") || $0.hasSuffix("{") || $0.hasSuffix(";") || $0.hasSuffix(")") }
        return codeish.count >= 2
    }

    @ViewBuilder
    private var trailing: some View {
        if picking {
            PickMark(pick: pick)
                .opacity(model.canSelect(item) ? 1 : 0)
        } else if hovering {
            HStack(spacing: 2) {
                if item.clip.clip.isSensitive {
                    let masked = model.isMasked(item)
                    Button {
                        model.setRevealed(item, masked)
                    } label: {
                        Image(systemName: masked ? "eye" : "eye.slash")
                    }
                    .help(masked ? Text("Show") : Text("Hide"))
                    .accessibilityLabel(masked ? Text("Show") : Text("Hide"))
                }
                if item.clip.clip.isPinnable {
                    Button {
                        model.togglePin(item)
                    } label: {
                        Image(systemName: item.pinned ? "pin.slash" : "pin")
                    }
                    .help(item.pinned ? Text("Unpin") : Text("Pin"))
                    .accessibilityLabel(item.pinned ? Text("Unpin") : Text("Pin"))
                }
                Button {
                    model.deleteWithUndo([item])
                } label: {
                    Image(systemName: "trash")
                }
                .help(Text("Delete from All Devices"))
                .accessibilityLabel(Text("Delete from All Devices"))
            }
            .buttonStyle(.borderless)
            .font(.system(size: 12))
            .foregroundStyle(.secondary)
        } else if let keys = shortcuts.keys(of: item) {
            Text(verbatim: keys.text)
                .font(.system(size: 11, weight: .medium, design: .rounded))
                .foregroundStyle(.secondary)
                // Not as its value: only the labels go into the one of the row.
                .accessibilityLabel(Text("Shortcut") + Text(verbatim: " " + keys.text))
        } else if place < 9 {
            Text(verbatim: "⌘\(place + 1)")
                .font(.system(size: 11, design: .rounded))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
        }
    }
}

/// The number of a picked item, or an empty circle.
private struct PickMark: View {
    let pick: Int?

    var body: some View {
        Group {
            if let pick {
                Text(verbatim: "\(pick)")
                    .font(.system(size: 11, weight: .bold, design: .rounded).monospacedDigit())
                    .foregroundStyle(.white)
                    .padding(.horizontal, 5)
                    .frame(minWidth: 19, minHeight: 19)
                    .background(Capsule().fill(Brand.irisFill))
            } else {
                Circle()
                    .strokeBorder(.tertiary, lineWidth: 1.2)
                    .frame(width: 19, height: 19)
            }
        }
        .accessibilityHidden(true)
    }
}

/// Clipboard-permission and transient notices shown above the list.
struct PanelBanners: View {
    let model: AppModel
    let openToken: Int
    let settings: (SettingsPage) -> Void

    var body: some View {
        let access = MacSystem.clipboardAccess
        let _ = openToken
        VStack(spacing: 6) {
            if access == .denied || access == .ask {
                banner(symbol: "hand.raised.fill", tint: Brand.warning,
                       text: Text("Allow clipboard access so Nearclip can sync what you copy."),
                       action: Text("Fix…")) { MacSystem.openPrivacyPane("Privacy_Pasteboard") }
            }
            if let n = model.notice {
                banner(symbol: n.symbol, tint: n.tone == .warning ? Brand.warning : (n.tone == .success ? Brand.online : Brand.iris),
                       text: Text(verbatim: n.text), action: nil, perform: nil)
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
            if model.replaced != nil {
                ReplacedNote(model: model) { undo() }
                    .font(.system(size: 11.5))
                    .padding(.horizontal, 10)
                    .padding(.vertical, 7)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Brand.iris.opacity(0.12)))
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
        }
        .padding(.horizontal, 12)
        .padding(.bottom, (access == .denied || access == .ask || model.notice != nil || model.replaced != nil) ? 8 : 0)
        .animation(.easeOut(duration: 0.2), value: model.notice)
        .animation(.easeOut(duration: 0.2), value: model.replaced)
    }

    private func undo() {
        if model.undoReplaced() { model.show(String(localized: "Your earlier copy is back"), symbol: "checkmark.circle.fill", tone: .success) }
    }

    private func banner(symbol: String, tint: Color, text: Text, action: Text?, perform: (() -> Void)?) -> some View {
        HStack(spacing: 8) {
            Image(systemName: symbol).foregroundStyle(tint)
            text.font(.system(size: 11.5)).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 4)
            if let action, let perform {
                Button(action: perform) { action.font(.system(size: 11.5, weight: .semibold)) }
                    .buttonStyle(.borderless)
            }
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(tint.opacity(0.12)))
    }
}

