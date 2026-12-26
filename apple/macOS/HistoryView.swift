import AppKit
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

struct HistoryView: View {
    let model: AppModel
    @Bindable var state: PanelState
    let queue: PasteQueueController
    let shortcuts: Shortcuts
    let settings: MacSettings
    let actions: PanelActions
    @State private var dropTargeted = false
    static let searchHint = String(localized: "Search (phone, yesterday…)")

    var body: some View {
        // Along the bottom of the screen there is another view. App lock (DESIGN.md §7.3): nothing of the history shows until the user unlocks.
        if state.isBar {
            EmptyView()
        } else if model.locked {
            LockedView(model: model)
                .frame(width: HistoryPanelController.size.width, height: HistoryPanelController.size.height)
        } else {
            history
        }
    }

    private var history: some View {
        let shown = state.shown(model)
        return VStack(spacing: 0) {
            ZStack(alignment: .top) {
                // They stay where they are, so that the search field can have the cursor again at once.
                VStack(spacing: 0) {
                    header
                        .padding(.horizontal, 14)
                        .padding(.top, 12)
                        .padding(.bottom, 10)
                    HistorySearchField(model: model, state: state)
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
                    if !model.folders.isEmpty { folderLine.padding(.bottom, 8) }
                }
                .animation(.easeOut(duration: 0.15), value: model.scope)
                .opacity(state.keywords == nil ? 1 : 0)
                .allowsHitTesting(state.keywords == nil)
                .accessibilityHidden(state.keywords != nil)
                if let draft = state.keywords {
                    KeywordEditor(model: model, draft: draft, isNarrow: true, close: actions.closeKeywords)
                        .padding(.horizontal, 14)
                        .padding(.vertical, 12)
                }
            }
            PanelBanners(model: model, openToken: state.openToken, settings: actions.settings)
            if state.around != nil {
                BackToResults(model: model, state: state)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 12)
                    .padding(.bottom, 8)
            }
            Divider().opacity(0.5)
            if shown.sections.isEmpty {
                emptyState
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                list(shown)
            }
            Divider().opacity(0.5)
            VStack(spacing: 8) {
                if let deletion = model.pendingDeletion { UndoBar(model: model, deletion: deletion) }
                if state.willChoose {
                    HoldHint(model: model).frame(maxWidth: .infinity, alignment: .leading)
                } else if state.picked != nil {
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
            if dropTargeted && state.dragged == nil { DropOverlay() }
        }
        .overlay(alignment: .top) { PanelDialogs(model: model, state: state, shortcuts: shortcuts).padding(.top, state.qrText == nil ? 40 : 0) }
        // Text, images and files dropped here are sent like a new copy; files as a copied batch (DESIGN.md §7.1). A row that comes back is none.
        .onDrop(of: [.fileURL, .image, .plainText, .url], isTargeted: $dropTargeted) { providers in
            guard state.dragged == nil else { return false }
            Task { if let dropped = await Dropped.load(providers) { model.send(dropped) } }
            return true
        }
        .modifier(SelectionKeeper(model: model, state: state))
    }

    // MARK: Header

    private var header: some View {
        HStack(spacing: 9) {
            HStack(spacing: 9) {
                Image("BrandMark")
                    .resizable()
                    .frame(width: 22, height: 22)
                    .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                    .accessibilityHidden(true)
                Text(verbatim: "Nearclip")
                    .font(.system(size: 15, weight: .semibold))
                Spacer()
            }
            // A window that stays can be moved out of the way.
            .overlay { if state.staysOpen { WindowDragArea() } }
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
            KeepOpenButton(state: state).font(.system(size: 13))
            Button { actions.settings(settings.newVersion == nil ? .window : .general) } label: {
                Image(systemName: "gearshape")
                    .font(.system(size: 14))
                    .foregroundStyle(.secondary)
                    .overlay(alignment: .topTrailing) { if let version = settings.newVersion { NewsDot(version: version).offset(x: 3, y: -3) } }
                    .contentShape(Rectangle().inset(by: -4))
            }
            .buttonStyle(.plain)
            .help(settings.newVersion.map { Text("Nearclip \($0) is available") } ?? Text("Settings"))
            .accessibilityLabel(Text("Settings"))
            .accessibilityIdentifier("history.settings")
            MoreMenu(model: model, queue: queue, actions: actions)
        }
    }

    // MARK: Search & filters

    private var filterBar: some View {
        HStack(spacing: 4) {
            ForEach(HistoryFilter.allCases) { f in
                FilterButton(title: f.title, isOn: state.folder == nil && state.filter == f) { state.filter = f }
            }
            Spacer(minLength: 0)
        }
    }

    /// The folders of pinned items, as along the bottom of the screen (DESIGN.md §12.1). More than there is room for go on beyond the edge.
    private var folderLine: some View {
        let margin: CGFloat = 12
        return ScrollViewReader { line in
            ScrollView(.horizontal) {
                HStack(spacing: 4) {
                    ForEach(model.folders, id: \.self) { name in
                        FolderButton(model: model, state: state, name: name, fill: actions.fill)
                            // The one that was chosen comes into view with room beside it, and not up to the edge of the window.
                            .padding(.horizontal, margin)
                            .id("chosen/" + name)
                            .padding(.horizontal, -margin)
                    }
                }
                .padding(.horizontal, margin)
                .background(RowScroller.Probe(scroller: state.folderLine))
            }
            .scrollIndicators(.never)
            .onChange(of: state.folder) { if let folder = state.folder { withAnimation(.snappy(duration: 0.2)) { line.scrollTo("chosen/" + folder) } } }
        }
    }

    // MARK: List

    /// What the list shows from top to bottom. A line has all that its view cannot look up itself: lines that stay on screen while
    /// the list around them changes would keep what a closure has captured.
    private enum Line: Identifiable {
        case header(HistoryList.Section, isFirst: Bool)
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

        static func all(_ sections: [HistoryList.Section]) -> [Line] {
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

    /// Nothing may animate while another list takes the place of this one: with the pointer over it, and with scroll bars that take room, SwiftUI of macOS 27 goes round in
    /// circles then and never comes back.
    private func list(_ shown: HistoryList) -> some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(Line.all(shown.sections)) { line in
                        switch line {
                        case .header(let section, let isFirst):
                            sectionHeader(section, isFirst: isFirst)
                        case .folder(let folder, let id):
                            FolderRow(model: model, state: state, folder: folder, id: id, fill: actions.fill)
                        case .row(let item, let place, let inFolder):
                            ClipRow(model: model, state: state, item: item, place: place, inFolder: inFolder, shortcuts: shortcuts, actions: actions)
                                .padding(.leading, inFolder ? 14 : 0)
                        }
                    }
                    if shown.hasMore { Color.clear.frame(height: 1).onAppear(perform: state.makeMore).id(shown.stops.count) }
                }
                .padding(.horizontal, 6)
                .padding(.vertical, 6)
            }
            .scrollIndicators(.automatic)
            .onChange(of: state.selection) { _, sel in
                guard let sel, state.glowing == nil else { return }
                // Only from one item to the next. Another list is there at once.
                withAnimation(state.isBrowsing ? .easeOut(duration: 0.12) : nil) { proxy.scrollTo(sel) }
            }
            // Into the middle, once the other list is there.
            .onChange(of: state.around) {
                guard let selected = state.selection else { return }
                DispatchQueue.main.async { proxy.scrollTo(selected, anchor: .center) }
            }
        }
    }

    private func sectionHeader(_ section: HistoryList.Section, isFirst: Bool) -> some View {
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
        let filtered = !state.typed.isEmpty || state.filter != .all || model.scope.isActive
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
            } else if state.filter == .pinned && state.typed.isEmpty {
                newSnippetButton
                    .padding(.top, 8)
            }
        }
        .padding(30)
    }

    // MARK: Footer

    private var footer: some View {
        HStack(spacing: 7) {
            SyncStatus(model: model)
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
            if model.settings.paused {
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
struct PickBar: View {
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
        // Along the bottom of the screen they stand together.
        if !state.isBar { Spacer(minLength: 4) }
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
    /// Under the header of its folder.
    let inFolder: Bool
    let shortcuts: Shortcuts
    let actions: PanelActions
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
            VStack(alignment: .leading, spacing: 3) {
                if masked {
                    // Sensitive text stays masked until it is shown (DESIGN.md §7.1).
                    Text(verbatim: AppModel.maskedTitle(sc.clip))
                        .font(.system(size: 13, weight: .medium))
                        .lineLimit(1)
                } else {
                    title(content, sc)
                }
                caption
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
                .fill(state.selection == item.id ? Brand.iris.opacity(state.glowing == item.id ? 0.42 : 0.15) : (hovering ? Color.primary.opacity(0.05) : Color.clear))
        )
        .overlay { if let said = state.said, said.id == item.id { SaidMark(said: said, isSmall: true).clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous)) } }
        .contentShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
        .onHover { hovering = $0 }
        .onTapGesture { clicked(item, state, model, actions) }
        .onDrag {
            state.dragged = item.id
            return model.dragProvider(item)
        }
        .modifier(DragEnd(actions: actions))
        .contextMenu {
            ClipMenu(model: model, item: item, actions: actions.menu) { ItemShortcutMenu(shortcuts: shortcuts, item: item) { state.shortcutItem = $0 } }
        }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .accessibilityAddTraits(pick == nil ? [] : .isSelected)
        .accessibilityAction { clicked(item, state, model, actions) }
        .accessibilityAction(named: Text("Keywords")) { actions.menu.editKeywords(item) }
        .accessibilityValue(Text(verbatim: pick.map(String.init) ?? ""))
        .accessibilityHint(picking ? Text("Select") : Text("Copies to the clipboard"))
    }

    /// Device · app · time, then the folder or the pin and the keywords. Of these at least one shows: the app goes first, then the sign for a snippet
    /// and then the end of the device's name.
    @ViewBuilder
    private var caption: some View {
        if item.keywords.isEmpty {
            line(app: true, words: 0)
        } else {
            ViewThatFits(in: .horizontal) {
                line(app: true, words: 3).fixedSize()
                line(app: false, words: 3).fixedSize()
                line(app: false, words: 2).fixedSize()
                line(app: false, words: 1).fixedSize()
                line(app: false, words: 1, tag: false)
            }
        }
    }

    private func line(app: Bool, words: Int, tag: Bool = true) -> some View {
        let sc = item.clip
        return HStack(spacing: 4) {
            Image(systemName: model.sourceSymbol(sc))
                .font(.system(size: 9.5))
            Text(verbatim: model.sourceName(sc))
                .lineLimit(1)
                .layoutPriority(2)
            if app, let app = sc.clip.app { AppName(name: app, dot: .leading) }
            Text(verbatim: "·").fixedSize().accessibilityHidden(true)
            Text(verbatim: Format.relative(sc.orderingTs))
                .lineLimit(1)
                .layoutPriority(3)
            if let folder = item.folder, !inFolder, folder != state.folder {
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
            if words > 0 { KeywordLabels(words: item.keywords, query: state.typed, count: words).layoutPriority(4) }
            if tag, sc.clip.isSnippet { SnippetTag() }
        }
    }

    @ViewBuilder
    private func leading(_ content: ClipContent, _ sc: StoredClip) -> some View {
        let picture = LinkPicture.of(sc, in: model, side: 200)
        Tile(model: model, sc: sc, content: content, picture: picture)
            // A picture of a page is mostly twice as wide as high.
            .frame(width: picture?.isWide == true ? 58 : 36, height: 36)
    }

    /// Judged by the beginning, which is enough and quick for a text of any length.
    static func looksLikeCode(_ t: String) -> Bool {
        let lines = t.prefix(4000).split(whereSeparator: \.isNewline)
        guard lines.count > 1 else { return false }
        let codeish = lines.prefix(6).filter { $0.hasPrefix("  ") || $0.hasPrefix("\t") || $0.hasSuffix("{") || $0.hasSuffix(";") || $0.hasSuffix(")") }
        return codeish.count >= 2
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
            let (host, path) = url.legible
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
            if let found = model.foundInImage(item, query: state.typed) {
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
struct PickMark: View {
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
            if hasNote {
                EarlierHistoryNote(model: model)
                    .font(.system(size: 11.5))
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 8)
                    .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Brand.iris.opacity(0.12)))
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
        }
        .padding(.horizontal, 12)
        .padding(.bottom, (access == .denied || access == .ask || model.notice != nil || model.replaced != nil || hasNote) ? 8 : 0)
        .animation(.easeOut(duration: 0.2), value: model.notice)
        .animation(.easeOut(duration: 0.2), value: model.replaced)
        .animation(.easeOut(duration: 0.2), value: hasNote)
    }

    private var hasNote: Bool { EarlierHistoryNote.isNeeded(model) }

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

