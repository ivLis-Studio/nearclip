import AppKit
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

struct HistoryView: View {
    let model: AppModel
    @Bindable var state: PanelState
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
        let flat = sections.flatMap(\.items)
        return VStack(spacing: 0) {
            header
                .padding(.horizontal, 14)
                .padding(.top, 12)
                .padding(.bottom, 10)
            searchField
                .padding(.horizontal, 12)
            filterBar
                .padding(.horizontal, 12)
                .padding(.top, 8)
                .padding(.bottom, 8)
            PanelBanners(model: model, openToken: state.openToken, settings: actions.settings)
            Divider().opacity(0.5)
            if flat.isEmpty {
                emptyState
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                list(sections)
            }
            Divider().opacity(0.5)
            Group {
                if state.picked != nil { PickBar(model: model, state: state, copyTogether: actions.copyTogether) } else { footer }
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 9)
        }
        .frame(width: HistoryPanelController.size.width, height: HistoryPanelController.size.height)
        .overlay {
            if let id = state.previewId, let item = flat.first(where: { $0.id == id }) {
                ClipPreviewOverlay(model: model, item: item, copy: { actions.menu.copy(item) }, close: { state.previewId = nil })
                    .transition(.opacity.combined(with: .scale(scale: 0.97)))
            }
        }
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
        .animation(.easeOut(duration: 0.15), value: state.previewId)
        .animation(.easeOut(duration: 0.15), value: state.snippetEditor)
        .animation(.easeOut(duration: 0.15), value: state.qrText)
        .onChange(of: state.focusToken) { _, _ in searchFocused = true }
        .onChange(of: state.query) { _, _ in state.selection = state.flat(model).first?.id }
        .onChange(of: state.filter) { _, _ in state.selection = state.flat(model).first?.id }
    }

    private func snippetEditor(_ editing: PanelState.SnippetEditing) -> some View {
        var item: ClipItem?
        if case .edit(let i) = editing { item = i }
        return SnippetEditor(model: model, editing: item) { state.snippetEditor = nil }
            .frame(height: 330)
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
            Menu {
                Button("Add Device…", systemImage: "plus") { actions.addDevice() }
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

    /// A row with its place in the whole list, for the ⌘1–⌘9 hints. The place is part of the data: rows that stay on
    /// screen while the list around them changes would keep one from a captured variable.
    private struct Row: Identifiable {
        let place: Int
        let item: ClipItem
        var id: String { item.id }
    }

    private func list(_ sections: [PanelState.Section]) -> some View {
        var place = -1
        let rows = sections.map { section in
            (section: section, rows: section.items.map { item in
                place += 1
                return Row(place: place, item: item)
            })
        }
        return ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(rows, id: \.section.id) { section, rows in
                        HStack {
                            Text(section.title)
                                .font(.system(size: 11, weight: .semibold))
                                .foregroundStyle(.secondary)
                                .accessibilityAddTraits(.isHeader)
                            Spacer()
                            if section.id == "pinned" || (state.filter == .pinned && state.query.isEmpty) {
                                newSnippetButton
                            }
                        }
                        .padding(.leading, 10)
                        .padding(.trailing, 6)
                        .padding(.top, section.id == sections.first?.id ? 4 : 12)
                        .padding(.bottom, 4)
                        ForEach(rows) { row in
                            let item = row.item
                            ClipRow(model: model, item: item, index: row.place,
                                    selected: state.selection == item.id,
                                    picked: state.picked.map { $0.contains(item.id) },
                                    foundText: model.foundInImage(item, query: state.query),
                                    actions: actions.menu,
                                    onTap: { tapped(item) })
                                .id(item.id)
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
        let filtered = !state.query.isEmpty || state.filter != .all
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
            if state.filter == .pinned && state.query.isEmpty {
                newSnippetButton
                    .padding(.top, 8)
            }
        }
        .padding(30)
    }

    // MARK: Footer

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

/// Replaces the footer while items are being picked: how many, "Copy together" and Delete (DESIGN.md §8.2).
private struct PickBar: View {
    let model: AppModel
    let state: PanelState
    let copyTogether: () -> Void

    var body: some View {
        let items = state.pickedItems(model)
        HStack(spacing: 8) {
            if state.confirmingDelete {
                Text("Delete the selected items from all devices? (\(String(items.count)))")
                    .font(.system(size: 11.5))
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 4)
                Button("Cancel") { state.confirmingDelete = false }
                Button("Delete", role: .destructive) {
                    model.delete(items)
                    state.endPicking()
                }
                .foregroundStyle(.red)
                .accessibilityIdentifier("pick.confirmDelete")
            } else {
                Text("\(String(items.count)) selected")
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Spacer(minLength: 4)
                Button("Cancel") { state.endPicking() }
                Button {
                    state.confirmingDelete = true
                } label: {
                    Image(systemName: "trash")
                }
                .disabled(items.isEmpty)
                .help(Text("Delete from All Devices"))
                .accessibilityLabel(Text("Delete from All Devices"))
                Button("Copy together", action: copyTogether)
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.iris)
                    .disabled(!items.contains { $0.clip.clip.isText })
                    .accessibilityIdentifier("pick.copy")
            }
        }
        .controlSize(.small)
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
    let item: ClipItem
    let index: Int
    let selected: Bool
    /// Whether this item is picked; nil while nothing is being picked.
    let picked: Bool?
    /// The line of the image's text that matches the search.
    let foundText: String?
    let actions: ClipMenuActions
    let onTap: () -> Void
    @State private var hovering = false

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
                    Text(verbatim: "·")
                    Text(verbatim: Format.relative(sc.orderingTs))
                        .lineLimit(1)
                        .layoutPriority(1)
                    if item.pinned {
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
                .fill(selected ? Brand.iris.opacity(0.15) : (hovering ? Color.primary.opacity(0.05) : Color.clear))
        )
        .contentShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .onHover { hovering = $0 }
        .onTapGesture(perform: onTap)
        .onDrag { model.dragProvider(item) }
        .contextMenu { ClipMenu(model: model, item: item, actions: actions) { EmptyView() } }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .accessibilityAddTraits(picked == true ? .isSelected : [])
        .accessibilityHint(picked == nil ? Text("Copies to the clipboard") : Text("Select"))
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
                .font(looksLikeCode(t) ? .system(size: 12, design: .monospaced) : .system(size: 13))
                .lineLimit(2)
                .truncationMode(.tail)
        case .link(let url):
            (Text(verbatim: url.host() ?? url.absoluteString).fontWeight(.semibold)
                + Text(verbatim: url.path().count > 1 ? url.path() : "").foregroundColor(.secondary))
                .font(.system(size: 13))
                .lineLimit(1)
                .truncationMode(.middle)
        case .color(let hex):
            Text(verbatim: Format.colorTitle(hex))
                .font(.system(size: 13, design: .monospaced))
                .lineLimit(1)
        case .image:
            if let foundText {
                Text("In the image: \(foundText)")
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

    private func looksLikeCode(_ t: String) -> Bool {
        let lines = t.split(whereSeparator: \.isNewline)
        guard lines.count > 1 else { return false }
        let codeish = lines.prefix(6).filter { $0.hasPrefix("  ") || $0.hasPrefix("\t") || $0.hasSuffix("{") || $0.hasSuffix(";") || $0.hasSuffix(")") }
        return codeish.count >= 2
    }

    @ViewBuilder
    private var trailing: some View {
        if let picked {
            Image(systemName: picked ? "checkmark.circle.fill" : "circle")
                .font(.system(size: 15))
                .foregroundStyle(picked ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.tertiary))
                .opacity(model.canSelect(item) ? 1 : 0)
                .accessibilityHidden(true)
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
                    model.delete(item)
                } label: {
                    Image(systemName: "trash")
                }
                .help(Text("Delete from All Devices"))
                .accessibilityLabel(Text("Delete from All Devices"))
            }
            .buttonStyle(.borderless)
            .font(.system(size: 12))
            .foregroundStyle(.secondary)
        } else if index < 9 {
            Text(verbatim: "⌘\(index + 1)")
                .font(.system(size: 11, design: .rounded))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
        }
    }
}


/// Full preview of a clip inside the panel (Space / Esc).
struct ClipPreviewOverlay: View {
    let model: AppModel
    let item: ClipItem
    let copy: () -> Void
    let close: () -> Void

    var body: some View {
        let sc = item.clip
        VStack(spacing: 0) {
            HStack(spacing: 6) {
                Image(systemName: model.sourceSymbol(sc)).font(.system(size: 11))
                Text(verbatim: model.sourceName(sc) + " · " + Format.relative(sc.orderingTs))
                    .font(.system(size: 11.5))
                    .lineLimit(1)
                Spacer()
                Button(action: close) {
                    Image(systemName: "xmark.circle.fill").font(.system(size: 15)).foregroundStyle(.tertiary)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(Text("Close"))
            }
            .foregroundStyle(.secondary)
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
            Divider().opacity(0.5)
            Group {
                if sc.clip.isImage, let img = NSImage(contentsOf: model.node.blobURL(for: sc.id)) {
                    Image(nsImage: img)
                        .resizable()
                        .scaledToFit()
                        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                        .padding(14)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else if model.isMasked(item) {
                    VStack(spacing: 10) {
                        Image(systemName: "lock.fill").font(.system(size: 22)).foregroundStyle(Brand.warning)
                        Text(verbatim: AppModel.maskedTitle(sc.clip)).font(.system(size: 14, weight: .semibold))
                        SensitiveCountdown(clip: sc)
                        Button("Show") { model.setRevealed(item, true) }
                            .controlSize(.small)
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ScrollView {
                        Text(verbatim: sc.clip.text ?? "")
                            .font(.system(size: 13))
                            .textSelection(.enabled)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(14)
                    }
                }
            }
            Divider().opacity(0.5)
            HStack {
                Text(verbatim: detail(sc))
                    .font(.system(size: 11))
                    .foregroundStyle(.tertiary)
                Spacer()
                Button(action: copy) {
                    Label("Copy", systemImage: "doc.on.doc")
                }
                .buttonStyle(.borderedProminent)
                .tint(Brand.iris)
                .controlSize(.small)
                .keyboardShortcut(.defaultAction)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 9)
        }
        .background(.regularMaterial)
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))
        .shadow(color: .black.opacity(0.25), radius: 18, y: 6)
        .padding(10)
    }

    private func detail(_ sc: StoredClip) -> String {
        if sc.clip.isImage {
            let dims = (sc.clip.w ?? 0) > 0 ? "\(sc.clip.w!)×\(sc.clip.h ?? 0) · " : ""
            return dims + Format.bytes(sc.clip.size ?? 0)
        }
        let t = sc.clip.text ?? ""
        return String(localized: "\(t.count) characters")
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

