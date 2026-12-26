import AppKit
import NearclipKit
import SwiftUI

// What the popup and the row along the bottom of the screen have in common (DESIGN.md §10.4).

/// The search field with the filters by device and date at its end.
struct HistorySearchField: View {
    let model: AppModel
    @Bindable var state: PanelState

    var body: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass")
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(.secondary)
            TextField(HistoryView.searchHint, text: $state.query)
                .textFieldStyle(.plain)
                .font(.system(size: 13))
                .accessibilityIdentifier("history.search")
            if !state.typed.isEmpty {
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
                .help(Text("Filter by kind, device and date"))
        }
        .padding(.horizontal, 9)
        .frame(height: 30)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.06)))
        .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(Color.primary.opacity(0.1)))
    }
}

struct FilterButton: View {
    let title: LocalizedStringKey
    let isOn: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 12, weight: isOn ? .semibold : .regular))
                .padding(.horizontal, 10)
                .padding(.vertical, 4)
                .foregroundStyle(isOn ? Brand.iris : Color.secondary)
                .background(Capsule().fill(isOn ? Brand.iris.opacity(0.14) : Color.clear))
                .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }
}

/// A folder of pinned items: a click shows what is in it, another one everything again. A row or card dropped on it is pinned there.
struct FolderButton: View {
    let model: AppModel
    let state: PanelState
    let name: String
    let fill: (RuleDraft) -> Void
    @State private var isTarget = false

    var body: some View {
        let isOn = state.folder == name, isWaiting = state.dragged != nil, count = String(model.count(in: name))
        Button { state.folder = isOn ? nil : name } label: {
            HStack(spacing: 5) {
                Image(systemName: isTarget ? "pin.fill" : "folder.fill").font(.system(size: 11)).frame(width: 14)
                Text(verbatim: name).font(.system(size: 12, weight: isOn || isTarget ? .semibold : .regular))
                Text(verbatim: count).font(.system(size: 11, weight: .medium).monospacedDigit()).opacity(0.6)
            }
            .foregroundStyle(isTarget ? AnyShapeStyle(.white) : isOn || isWaiting ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.secondary))
            .padding(.horizontal, 10)
            .frame(height: 26)
            .background(Capsule().fill(isTarget ? Brand.irisFill : isOn ? Brand.iris.opacity(0.14) : Color.primary.opacity(0.05)))
            .overlay { if isWaiting && !isTarget { Capsule().strokeBorder(Brand.iris, style: StrokeStyle(lineWidth: 1.5, dash: [4, 3])) } }
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .animation(.snappy(duration: 0.18), value: isTarget)
        .animation(.easeOut(duration: 0.15), value: isWaiting)
        .onDrop(of: [.item, .text, .image, .url], isTargeted: $isTarget) { _ in drop() }
        .contextMenu { FolderActions(model: model, name: name, fill: fill) { state.naming = .rename(name) } }
        .accessibilityLabel(Text("Folder \(name), items: \(count)"))
        .accessibilityAddTraits(isOn ? .isSelected : [])
        .accessibilityIdentifier("history.folder")
    }

    private func drop() -> Bool {
        guard let item = state.flat(model).first(where: { $0.id == state.dragged }), item.clip.clip.isPinnable else { return false }
        state.dragged = nil
        model.move([item], to: name)
        model.show(String(localized: "Pinned in \(name)"), symbol: "pin.fill", tone: .success)
        return true
    }
}

/// There is a new version of Nearclip (DESIGN.md §12.3).
struct NewsDot: View {
    let version: String

    var body: some View {
        Circle()
            .fill(Brand.iris)
            .frame(width: 7, height: 7)
            .accessibilityElement()
            .accessibilityLabel(Text("Nearclip \(version) is available"))
    }
}

/// Neither a click elsewhere nor choosing something closes the window any more (DESIGN.md §11.6).
struct KeepOpenButton: View {
    let state: PanelState

    var body: some View {
        Button { state.staysOpen.toggle() } label: {
            Image(systemName: state.staysOpen ? "pin.fill" : "pin")
                .foregroundStyle(state.staysOpen ? AnyShapeStyle(Brand.iris) : AnyShapeStyle(.secondary))
                .contentTransition(.symbolEffect(.replace))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(Text("Keep this window open"))
        .accessibilityLabel(Text("Keep this window open"))
        .accessibilityAddTraits(state.staysOpen ? .isSelected : [])
        .accessibilityIdentifier("history.keepOpen")
    }
}

/// The way back from what was copied around an item (DESIGN.md §11.7).
struct BackToResults: View {
    let model: AppModel
    let state: PanelState

    var body: some View {
        Button { state.endAround(model) } label: {
            HStack(spacing: 5) {
                Image(systemName: "chevron.left").font(.system(size: 10, weight: .bold))
                Text("Back to the results")
            }
            .font(.system(size: 11.5, weight: .medium))
            .foregroundStyle(Brand.iris)
            .lineLimit(1)
            .padding(.horizontal, 10)
            .padding(.vertical, 4)
            .background(Capsule().fill(Brand.iris.opacity(0.14)))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .accessibilityIdentifier("history.back")
    }
}

struct MoreMenu: View {
    let model: AppModel
    let queue: PasteQueueController
    let actions: PanelActions

    var body: some View {
        Menu {
            Button("Add Device…", systemImage: "plus") { actions.addDevice() }
            Toggle("Paste in order", systemImage: "list.number", isOn: Binding(get: { queue.isOpen }, set: { _ in actions.toggleQueue() }))
            if model.settings.paused {
                Button("Resume Syncing", systemImage: "play.circle") { model.setPaused(false) }
            } else {
                Menu("Pause Syncing", systemImage: "pause.circle") { PauseChoices(model: model) }
            }
            Divider()
            Button("Settings…", systemImage: "gearshape") { actions.settings(.devices) }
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

/// The app an item comes from, in the line with its device and its time. It is the first to be shortened, and goes altogether when no more than a letter
/// or two of it could be read (DESIGN.md §9.6).
struct AppName: View {
    let name: String
    /// Where the dot between it and the rest of the line stands.
    let dot: HorizontalEdge

    var body: some View {
        ViewThatFits(in: .horizontal) {
            parts.fixedSize()
            parts.frame(minWidth: 44, idealWidth: 44, maxWidth: .infinity, alignment: .leading)
            Color.clear.frame(width: 0, height: 0)
        }
    }

    private var parts: some View {
        HStack(spacing: 4) {
            if dot == .leading { Text(verbatim: "·").fixedSize().accessibilityHidden(true) }
            Text(verbatim: name).lineLimit(1)
            if dot == .trailing { Text(verbatim: "·").fixedSize().accessibilityHidden(true) }
        }
    }
}

/// "Connected to 2 devices" with a dot that says the same.
struct SyncStatus: View {
    let model: AppModel

    var body: some View {
        HStack(spacing: 7) {
            Circle()
                .fill(model.settings.paused ? Brand.warning : (model.connectedCount > 0 ? Brand.online : Color.secondary.opacity(0.6)))
                .frame(width: 7, height: 7)
            Text(model.statusLine)
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
    }
}

/// What letting go of the shortcut does (DESIGN.md §12.5).
struct HoldHint: View {
    let model: AppModel

    var body: some View {
        let pastes = MacSystem.canPaste && model.settings.pasteAfterChoosing
        Label(pastes ? "Let go to paste" : "Let go to copy", systemImage: pastes ? "text.insert" : "doc.on.doc")
            .font(.system(size: 11.5, weight: .medium))
            .foregroundStyle(Brand.iris)
            .lineLimit(1)
            // As high as the footer it stands in for.
            .frame(minHeight: 16)
            .accessibilityIdentifier("history.hold")
    }
}

/// "3 deleted" with Undo, for as long as the deletion can be taken back (DESIGN.md §9.9).
struct UndoBar: View {
    let model: AppModel
    let deletion: PendingDeletion

    var body: some View {
        HStack(spacing: 7) {
            Image(systemName: deletion.folder == nil ? "trash" : "folder")
                .font(.system(size: 11))
            Text(verbatim: deletion.text)
                .font(.system(size: 11.5))
                .lineLimit(1)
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
}

/// Keeps something selected while the list changes, and says what was deleted.
struct SelectionKeeper: ViewModifier {
    let model: AppModel
    let state: PanelState

    func body(content: Content) -> some View {
        content
            .onChange(of: state.lists) { state.selectFirst(model) }
            .onChange(of: model.scope) { state.follow(model.scope) }
            .onChange(of: model.folders) { state.follow(model.folders) }
            // The search took longer than the list could wait, and something else can be the first one now.
            .onChange(of: model.finder.arrivals) { if !state.isBrowsing { state.selectFirst(model) } }
            .onChange(of: state.shown(model).stops) { old, new in
                // The selected row is gone: the one that takes its place is next, also for deleting several in a row.
                guard let i = old.firstIndex(where: { $0 == state.selection }), !new.contains(old[i]) else { return }
                state.selection = new.isEmpty ? nil : new[min(i, new.count - 1)]
            }
            .onChange(of: model.pendingDeletion) { _, deletion in
                if let deletion { AccessibilityNotification.Announcement(deletion.text).post() }
            }
    }
}

/// What the history shows over its items: something to fill in, or a QR code.
struct PanelDialogs: View {
    let model: AppModel
    let state: PanelState
    let shortcuts: Shortcuts

    var body: some View {
        ZStack(alignment: .top) {
            if let editing = state.snippetEditor {
                dialog(snippetEditor(editing))
            }
            if let item = state.shortcutItem {
                dialog(ItemShortcutEditor(shortcuts: shortcuts, item: item) { state.shortcutItem = nil })
            }
            if let naming = state.naming {
                dialog(FolderNameEditor(model: model, naming: naming, saved: saved) { state.naming = nil })
            }
            if let text = state.qrText {
                dialog(qrCode(text)).onTapGesture { state.qrText = nil }
            }
        }
        .animation(.easeOut(duration: 0.15), value: state.snippetEditor)
        .animation(.easeOut(duration: 0.15), value: state.shortcutItem)
        .animation(.easeOut(duration: 0.15), value: state.naming)
        .animation(.easeOut(duration: 0.15), value: state.qrText)
        .onChange(of: state.hasDialog) { _, open in if !open { state.focusToken += 1 } }
    }

    /// The items are in the folder now, or it has another name.
    private func saved(_ naming: FolderNaming, _ name: String) {
        if case .new = naming { state.endPicking() }
        state.follow(naming, name)
    }

    private func dialog(_ content: some View) -> some View {
        content
            .background(.regularMaterial)
            .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(Color.primary.opacity(0.08)))
            .shadow(color: .black.opacity(0.25), radius: 18, y: 6)
            .padding(10)
            .transition(.opacity.combined(with: .scale(scale: 0.97)))
    }

    private func snippetEditor(_ editing: PanelState.SnippetEditing) -> some View {
        var item: ClipItem?
        if case .edit(let i) = editing { item = i }
        return SnippetEditor(model: model, editing: item) { state.snippetEditor = nil }.frame(height: 362)
    }

    /// A click anywhere closes it.
    private func qrCode(_ text: String) -> some View {
        ClipQRCode(text: text, size: 284)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 28)
            .overlay(alignment: .topTrailing) {
                Button { state.qrText = nil } label: {
                    Image(systemName: "xmark.circle.fill").font(.system(size: 15)).foregroundStyle(.tertiary)
                }
                .buttonStyle(.plain)
                .padding(12)
                .accessibilityLabel(Text("Close"))
            }
            .contentShape(Rectangle())
    }
}

/// Over the item that was chosen: it is on the clipboard now (DESIGN.md §10.5).
struct SaidMark: View {
    let said: PanelState.Said
    let isSmall: Bool

    var body: some View {
        let layout = isSmall ? AnyLayout(HStackLayout(spacing: 8)) : AnyLayout(VStackLayout(spacing: 9))
        layout {
            Image(systemName: "checkmark.circle.fill").font(.system(size: isSmall ? 17 : 36, weight: .medium))
            if let detail = said.detail {
                Text(verbatim: detail).font(.system(size: isSmall ? 12 : 13)).multilineTextAlignment(isSmall ? .leading : .center)
            } else {
                Text("Copied").font(.system(size: isSmall ? 13 : 15, weight: .semibold))
            }
        }
        .foregroundStyle(.white)
        .padding(.horizontal, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Brand.irisFill.opacity(0.94))
        .transition(.opacity)
        .onAppear { AccessibilityNotification.Announcement(said.detail ?? String(localized: "Copied")).post() }
    }
}

/// An item in the size of an icon.
struct Tile: View {
    let model: AppModel
    let sc: StoredClip
    let content: ClipContent
    /// Of a link.
    var picture: LinkPicture.Shown?

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 7, style: .continuous)
        switch content {
        case _ where sc.clip.isSensitive: symbol("lock.fill", tint: Brand.warning)
        case .image: ClipPicture(model: model, sc: sc, side: 200).clipShape(shape).overlay(shape.strokeBorder(Color.primary.opacity(0.1)))
        case .link: LinkPictureView(picture: picture, symbolSize: 14).clipShape(shape).overlay { if picture != nil { shape.strokeBorder(Color.primary.opacity(0.1)) } }
        case .color(let hex): shape.fill(Format.color(hex) ?? .gray).overlay(shape.strokeBorder(Color.primary.opacity(0.15))).padding(4)
        case .text: symbol("text.alignleft", tint: .secondary)
        }
    }

    private func symbol(_ name: String, tint: Color) -> some View {
        RoundedRectangle(cornerRadius: 7, style: .continuous)
            .fill(tint == Brand.warning ? tint.opacity(0.12) : Color.primary.opacity(0.06))
            .overlay(Image(systemName: name).font(.system(size: 14, weight: .medium)).foregroundStyle(tint))
    }
}

/// The picture of an image item, filling its place. The first time it is made in the background: a large one takes a moment.
struct ClipPicture: View {
    let model: AppModel
    let sc: StoredClip
    /// Of the longer side, in pixels.
    let side: Int
    @State private var made: NSImage?

    var body: some View {
        ZStack {
            if let picture = Thumbnails.shared.cached(id: sc.id, maxPixel: side) ?? made {
                Color.clear.overlay(Image(nsImage: picture).resizable().scaledToFill()).clipped()
            } else {
                Color.primary.opacity(0.06)
                Image(systemName: "photo").font(.system(size: 14, weight: .medium)).foregroundStyle(.secondary)
            }
        }
        .task(id: sc.id) {
            made = nil
            made = await Thumbnails.shared.load(id: sc.id, maxPixel: side, from: model.node)
        }
    }
}

/// The keywords of an item, in place of the search field and the filters (DESIGN.md §10.1): what is there already, and a field for the next one.
struct KeywordEditor: View {
    let model: AppModel
    @Bindable var draft: KeywordDraft
    /// In the popup, which is not as wide as the screen.
    let isNarrow: Bool
    let close: () -> Void
    static let hint = String(localized: "Type a keyword and press Enter")

    var body: some View {
        if isNarrow {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 8) {
                    heading
                    Spacer(minLength: 0)
                    done
                }
                field
                if !draft.words.isEmpty { WrappingRow(spacing: 5) { KeywordChips(draft: draft) }.font(.system(size: 12, design: .rounded)) }
                info
            }
        } else {
            HStack(spacing: 12) {
                heading.frame(maxWidth: 330, alignment: .leading).fixedSize(horizontal: true, vertical: false)
                field.frame(width: 230)
                // Many long keywords take the place of the explanation.
                ViewThatFits(in: .horizontal) {
                    HStack(spacing: 12) {
                        chips.fixedSize()
                        Spacer(minLength: 0)
                        info.lineLimit(2).multilineTextAlignment(.trailing).frame(width: 440, alignment: .trailing)
                    }
                    ScrollView(.horizontal) { chips }.scrollIndicators(.never)
                }
                done
            }
        }
    }

    private var chips: some View { HStack(spacing: 6) { KeywordChips(draft: draft) }.font(.system(size: 12.5, design: .rounded)) }

    private var heading: some View {
        HStack(spacing: 7) {
            Image(systemName: "tag.fill").font(.system(size: 12.5)).foregroundStyle(Brand.iris)
            Text("Keywords").font(.system(size: 13.5, weight: .semibold))
            Text(verbatim: model.shortTitle(draft.item)).font(.system(size: 12.5)).foregroundStyle(.secondary).truncationMode(.tail)
        }
        .lineLimit(1)
    }

    private var field: some View {
        TextField(draft.isFull ? draft.fullNote : Self.hint, text: $draft.text)
            .textFieldStyle(.plain)
            .font(.system(size: 13))
            .disabled(draft.isFull)
            .onChange(of: draft.text) { draft.addAtComma() }
            .padding(.horizontal, 10)
            .frame(height: 30)
            .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.05)))
            .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(draft.isFull ? Color.primary.opacity(0.1) : Brand.iris, lineWidth: 1.5))
            .accessibilityIdentifier("keywords.field")
    }

    private var info: some View {
        Text("Search finds the item by these words too, on all your devices. It gets pinned so that it isn’t deleted over time.")
            .font(.system(size: 11.5))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
    }

    private var done: some View {
        Button("Done", action: close)
            .buttonStyle(.borderedProminent)
            .tint(Brand.irisFill)
            .fixedSize()
            .accessibilityIdentifier("keywords.done")
    }
}
