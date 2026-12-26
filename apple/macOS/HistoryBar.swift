import AppKit
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

/// The history along the bottom of the screen (DESIGN.md §10.4): search, filters and folders above one row of cards. Its window is higher than
/// what shows, so that there is room for the shadow, for making the cards larger and for the dialogs.
struct HistoryBar: View {
    let model: AppModel
    let state: PanelState
    let queue: PasteQueueController
    let shortcuts: Shortcuts
    let settings: MacSettings
    let actions: PanelActions
    @State private var isDropTarget = false

    /// The height of the window.
    static let room = MacSettings.barHeights.upperBound + 60
    /// From the upper edge to the cards.
    static let upperLine: CGFloat = 54
    private static let smallHeight: CGFloat = 140
    /// Lower than this the cards become single lines.
    private static let turn: CGFloat = 216
    private static let shape = UnevenRoundedRectangle(topLeadingRadius: 24, topTrailingRadius: 24, style: .continuous)

    static func height(_ settings: MacSettings) -> CGFloat { settings.smallCards ? smallHeight : settings.barHeight }

    /// The upper edge was dragged to this height.
    static func resize(_ settings: MacSettings, to wanted: CGFloat) {
        let small = wanted < turn
        if small != settings.smallCards { withAnimation(.snappy(duration: 0.24)) { settings.smallCards = small } }
        if !small { settings.barHeight = min(max(wanted, MacSettings.barHeights.lowerBound), MacSettings.barHeights.upperBound) }
    }

    var body: some View {
        // In a popup there is another view.
        if state.isBar {
            GeometryReader { window in
                VStack(spacing: 0) {
                    Spacer(minLength: 0)
                    row(width: window.size.width)
                        .frame(height: Self.height(settings), alignment: .top)
                        .frame(maxWidth: .infinity)
                        .background { BarSurface(shape: Self.shape) }
                        .overlay { if isDropTarget { DropOverlay() } }
                        // Text, images and files dropped here are sent like a new copy (DESIGN.md §7.1). A card that comes back is none.
                        .onDrop(of: [.fileURL, .image, .plainText, .url], isTargeted: $isDropTarget) { providers in
                            guard state.dragged == nil else { return false }
                            Task { if let dropped = await Dropped.load(providers) { model.send(dropped) } }
                            return true
                        }
                        .overlay(alignment: .top) { UpperEdge(settings: settings, windowHeight: window.size.height) }
                }
                .overlay(alignment: .bottom) { PanelDialogs(model: model, state: state, shortcuts: shortcuts).frame(width: 400).padding(.bottom, 6) }
            }
            .ignoresSafeArea()
            .modifier(SelectionKeeper(model: model, state: state))
        }
    }

    @ViewBuilder
    private func row(width: CGFloat) -> some View {
        // App lock (DESIGN.md §7.3): nothing of the history shows until the user unlocks.
        if model.locked {
            LockedView(model: model, isLow: settings.smallCards)
        } else {
            VStack(spacing: 0) {
                ZStack {
                    // The search field stays where it is, so that it can have the cursor again at once.
                    UpperLine(model: model, state: state, queue: queue, settings: settings, actions: actions)
                        .opacity(state.keywords == nil ? 1 : 0)
                        .allowsHitTesting(state.keywords == nil)
                        .accessibilityHidden(state.keywords != nil)
                    if let draft = state.keywords {
                        KeywordEditor(model: model, draft: draft, isNarrow: false, close: actions.closeKeywords)
                    }
                }
                .padding(.horizontal, CardRow.margin)
                .frame(height: 32)
                .padding(.top, 17)
                .padding(.bottom, settings.smallCards ? 5 : 8)
                CardRow(model: model, state: state, shortcuts: shortcuts, settings: settings, actions: actions, width: width)
            }
            .opacity(state.hasDialog || state.qrText != nil ? 0.4 : 1)
            .allowsHitTesting(!state.hasDialog)
        }
    }
}

/// Liquid Glass on macOS 26+, vibrancy before that. It goes on below the screen, where its lower rim cannot be seen.
private struct BarSurface: View {
    let shape: UnevenRoundedRectangle

    var body: some View {
        Group {
            if #available(macOS 26.0, *) {
                // On macOS 26 a click on glass and nothing else goes to the app behind it. Something in the window, however faint, keeps it here.
                shape.fill(Color.black.opacity(0.01)).overlay { Color.clear.glassEffect(.regular, in: shape) }
            } else {
                Vibrancy().clipShape(shape).overlay(shape.strokeBorder(Color.primary.opacity(0.12)))
            }
        }
        .padding(.bottom, -40)
        .shadow(color: .black.opacity(0.16), radius: 22, y: -2)
    }

    private struct Vibrancy: NSViewRepresentable {
        func makeNSView(context: Context) -> NSVisualEffectView {
            let view = NSVisualEffectView()
            view.material = .popover
            view.blendingMode = .behindWindow
            view.state = .active
            return view
        }

        func updateNSView(_ view: NSVisualEffectView, context: Context) {}
    }
}

/// Search, filters and folders on the left, what is going on and the settings on the right.
private struct UpperLine: View {
    let model: AppModel
    let state: PanelState
    let queue: PasteQueueController
    let settings: MacSettings
    let actions: PanelActions

    var body: some View {
        HStack(spacing: 12) {
            HistorySearchField(model: model, state: state).frame(width: 260)
            if model.scope.isActive { HStack(spacing: 6) { HistoryScopeChips(model: model) }.font(.system(size: 11.5, weight: .medium)).fixedSize() }
            if state.picked != nil {
                PickBar(model: model, state: state, actions: actions).fixedSize()
                Spacer(minLength: 0)
            } else if state.around != nil {
                BackToResults(model: model, state: state).fixedSize()
                Spacer(minLength: 0)
                news.layoutPriority(1)
            } else {
                // First the folders, then what is going on. The keys are only shown where there is room left.
                places.layoutPriority(2)
                Spacer(minLength: 0)
                // The folders need the room while a card is on its way to one of them.
                if state.dragged == nil { news.layoutPriority(1) }
            }
            HStack(spacing: 2) {
                BarButton(symbol: model.fileTransfers.contains { $0.status == .offered } ? "arrow.left.arrow.right.circle.fill" : "arrow.left.arrow.right.circle",
                          title: "Transfers", action: actions.transfers)
                BarButton(symbol: settings.smallCards ? "rectangle.expand.vertical" : "rectangle.compress.vertical", title: settings.smallCards ? "Larger cards" : "Smaller cards") {
                    withAnimation(.snappy(duration: 0.26)) { settings.smallCards.toggle() }
                }
                KeepOpenButton(state: state).font(.system(size: 13.5, weight: .medium)).frame(width: 30, height: 30)
                BarButton(symbol: "gearshape", title: "Settings") { actions.settings(.window) }
                    .accessibilityIdentifier("history.settings")
                MoreMenu(model: model, queue: queue, actions: actions).frame(width: 30, height: 30)
            }
        }
        .lineLimit(1)
    }

    /// The filters and the folders. When there are more than there is room for they can be scrolled, and the button behind them still shows.
    private var places: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 4) {
                filtersAndFolders
                newSnippet
            }
            // Without this, names of folders end in "…" on some screens although there is room for them.
            .fixedSize()
            HStack(spacing: 4) {
                ScrollViewReader { line in
                    ScrollView(.horizontal) { HStack(spacing: 4) { filtersAndFolders }.background(RowScroller.Probe(scroller: state.folderLine)) }
                        .scrollIndicators(.never)
                        .onChange(of: state.folder) { bringChosen(into: line) }
                        .onChange(of: state.filter) { bringChosen(into: line) }
                        .onChange(of: state.openToken) { bringChosen(into: line) }
                }
                newSnippet.labelStyle(.iconOnly)
            }
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    /// With the keys one may be chosen that is out of sight, and with the mouse one that is cut off.
    private func bringChosen(into line: ScrollViewProxy) {
        withAnimation(.snappy(duration: 0.2)) { if let folder = state.folder { line.scrollTo(folder) } else { line.scrollTo(state.filter.id) } }
    }

    @ViewBuilder
    private var filtersAndFolders: some View {
        ForEach(HistoryFilter.allCases) { f in FilterButton(title: f.title, isOn: state.folder == nil && state.filter == f) { state.filter = f } }
        if !model.folders.isEmpty { Divider().frame(height: 18).padding(.horizontal, 6) }
        ForEach(model.folders, id: \.self) { FolderButton(model: model, state: state, name: $0, fill: actions.fill) }
    }

    @ViewBuilder
    private var newSnippet: some View {
        if state.filter == .pinned && state.folder == nil {
            Button { state.snippetEditor = .new } label: { Label("New snippet", systemImage: "plus").font(.system(size: 11.5, weight: .medium)).frame(minWidth: 20, minHeight: 26) }
                .buttonStyle(.borderless)
                .foregroundStyle(Brand.iris)
                .padding(.leading, 6)
                .help(Text("New snippet"))
                .accessibilityIdentifier("history.newSnippet")
        }
    }

    /// The most urgent thing there is to say, in one place. When there is none, which keys do what, as far as there is room.
    @ViewBuilder
    private var news: some View {
        let access = MacSystem.clipboardAccess
        let _ = state.openToken
        if let deletion = model.pendingDeletion {
            UndoBar(model: model, deletion: deletion).fixedSize()
        } else if let notice = model.notice {
            Label { Text(verbatim: notice.text) } icon: { Image(systemName: notice.symbol) }
                .font(.system(size: 12, weight: .medium))
                .foregroundStyle(notice.tone == .warning ? Brand.warning : Brand.iris)
                .fixedSize()
                .transition(.opacity)
        } else if access == .denied || access == .ask {
            HStack(spacing: 8) {
                Label("Allow clipboard access so Nearclip can sync what you copy.", systemImage: "hand.raised.fill").foregroundStyle(Brand.warning)
                Button("Fix…") { MacSystem.openPrivacyPane("Privacy_Pasteboard") }.buttonStyle(.borderless)
            }
            .font(.system(size: 11.5))
            .fixedSize()
        } else if model.replaced != nil {
            ReplacedNote(model: model) {
                if model.undoReplaced() { model.show(String(localized: "Your earlier copy is back"), symbol: "checkmark.circle.fill", tone: .success) }
            }
            .font(.system(size: 11.5))
            .fixedSize()
        } else if EarlierHistoryNote.isNeeded(model) {
            EarlierHistoryNote(model: model, isLow: true).font(.system(size: 11.5)).fixedSize()
        } else {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 14) {
                    KeyHints(model: model, isLong: true)
                    SyncStatus(model: model)
                }
                .fixedSize()
                HStack(spacing: 14) {
                    KeyHints(model: model, isLong: false)
                    SyncStatus(model: model)
                }
                .fixedSize()
                SyncStatus(model: model).fixedSize()
            }
        }
    }
}

/// Which keys do what. ↩ does what the settings say.
private struct KeyHints: View {
    let model: AppModel
    let isLong: Bool

    var body: some View {
        let pastes = MacSystem.offersPaste && model.settings.pasteAfterChoosing
        HStack(spacing: 14) {
            hint("↩", pastes ? "Paste right away" : "Copy")
            if isLong && MacSystem.offersPaste { hint("⌥↩", pastes ? "Copy" : "Paste right away") }
            hint("Space", "View larger")
            hint("⌘K", "Keywords")
        }
        .accessibilityHidden(true)
    }

    private func hint(_ keys: String, _ what: LocalizedStringKey) -> some View {
        HStack(spacing: 5) {
            Text(verbatim: keys)
                .font(.system(size: 10.5, weight: .medium, design: .rounded))
                .padding(.horizontal, 6)
                .frame(height: 18)
                .background(RoundedRectangle(cornerRadius: 5, style: .continuous).fill(Color.primary.opacity(0.07)))
            Text(what).font(.system(size: 11.5))
        }
        .foregroundStyle(.secondary)
    }
}

private struct BarButton: View {
    let symbol: String
    let title: LocalizedStringKey
    let action: () -> Void
    @State private var isHovered = false

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 14, weight: .medium))
                .foregroundStyle(isHovered ? AnyShapeStyle(.primary) : AnyShapeStyle(.secondary))
                .frame(width: 30, height: 30)
                .background(Circle().fill(Color.primary.opacity(isHovered ? 0.08 : 0)))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help(Text(title))
        .accessibilityLabel(Text(title))
    }
}

/// A folder of pinned items. A card dropped on it is pinned there.
private struct FolderButton: View {
    let model: AppModel
    let state: PanelState
    let name: String
    let fill: (RuleDraft) -> Void
    @State private var isTarget = false

    var body: some View {
        let isOn = state.folder == name, isWaiting = state.dragged != nil, count = String(model.count(in: name))
        Button { state.folder = name } label: {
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

/// The upper edge: dragging it changes the height, a double click switches between large and small cards.
private struct UpperEdge: View {
    let settings: MacSettings
    let windowHeight: CGFloat
    /// Where on the edge it was taken, seen from the edge, and the height for large cards until then.
    @State private var grip: (place: CGFloat, height: CGFloat)?

    var body: some View {
        Color.clear
            .frame(height: 15)
            .overlay { Capsule().fill(Color.primary.opacity(grip == nil ? 0.16 : 0.34)).frame(width: 46, height: 5) }
            .contentShape(Rectangle())
            .onHover { if $0 { NSCursor.resizeUpDown.push() } else { NSCursor.pop() } }
            .gesture(
                DragGesture(minimumDistance: 2, coordinateSpace: .global)
                    .onChanged { drag in
                        let from = grip ?? (HistoryBar.height(settings) - (windowHeight - drag.startLocation.y), settings.barHeight)
                        grip = from
                        HistoryBar.resize(settings, to: windowHeight - drag.location.y + from.place)
                    }
                    .onEnded { _ in
                        // On the way to small cards it went through every height. Large ones come back as they were.
                        if settings.smallCards, let grip { settings.barHeight = grip.height }
                        grip = nil
                    }
            )
            .simultaneousGesture(TapGesture(count: 2).onEnded { withAnimation(.snappy(duration: 0.26)) { settings.smallCards.toggle() } })
            .accessibilityHidden(true)
    }
}

/// Moves the row of cards, or the folders. SwiftUI only learned to do that by the point with macOS 15.
@MainActor
final class RowScroller {
    fileprivate weak var probe: NSView?
    /// Where it is on its way to, and since when.
    private var goal: (x: CGFloat, since: Date) = (0, .distantPast)

    private var scroll: NSScrollView? { probe?.enclosingScrollView }
    var offset: CGFloat { -goal.since.timeIntervalSinceNow < 0.25 ? goal.x : scroll?.contentView.bounds.minX ?? 0 }
    /// How far it can go.
    var end: CGFloat { scroll.map { max(($0.documentView?.frame.width ?? 0) - $0.contentView.bounds.width, 0) } ?? 0 }

    func move(to x: CGFloat, isAnimated: Bool = true) {
        guard let scroll, abs(x - offset) > 0.5 else { return }
        goal = (x, Date())
        let clip = scroll.contentView, place = NSPoint(x: x, y: clip.bounds.minY)
        if isAnimated && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.22
                context.timingFunction = CAMediaTimingFunction(name: .easeOut)
                clip.animator().setBoundsOrigin(place)
            }
        } else {
            clip.setBoundsOrigin(place)
        }
        scroll.reflectScrolledClipView(clip)
    }

    struct Probe: NSViewRepresentable {
        let scroller: RowScroller
        func makeNSView(context: Context) -> NSView {
            let view = NSView()
            scroller.probe = view
            return view
        }
        func updateNSView(_ view: NSView, context: Context) { scroller.probe = view }
    }
}

private struct CardRow: View {
    let model: AppModel
    let state: PanelState
    let shortcuts: Shortcuts
    let settings: MacSettings
    let actions: PanelActions
    let width: CGFloat
    @State private var scroller = RowScroller()

    static let margin: CGFloat = 26
    /// Room for the ring around the selected card.
    private static let ring: CGFloat = 9

    private var cardHeight: CGFloat { settings.smallCards ? 58 : settings.barHeight - 77 - Self.ring }
    private var cardWidth: CGFloat { settings.smallCards ? 252 : min(max(cardHeight * 0.94, 214), 330) }
    private var gap: CGFloat { settings.smallCards ? 12 : 17 }
    private func left(_ place: Int) -> CGFloat { Self.margin + CGFloat(place) * (cardWidth + gap) }

    var body: some View {
        let shown = state.shown(model), items = shown.flat, size = CGSize(width: cardWidth, height: cardHeight)
        let arriving = state.typed.isEmpty && state.folder == nil && state.around == nil ? model.shownTransfer : nil
        ScrollView(.horizontal) {
            LazyHStack(spacing: gap) {
                if let arriving { ArrivingCard(model: model, transfer: arriving, isSmall: settings.smallCards).frame(width: size.width, height: size.height).transition(.opacity) }
                ForEach(Array(items.enumerated()), id: \.element.id) { place, item in
                    ClipCard(model: model, state: state, item: item, place: place, shortcuts: shortcuts, actions: actions, isSmall: settings.smallCards, size: size)
                        .transition(.opacity.combined(with: .scale(scale: 0.94)))
                }
                if shown.hasMore { Color.clear.frame(width: 1).onAppear(perform: state.makeMore).id(items.count) }
            }
            .padding(.horizontal, Self.margin)
            .padding(.vertical, Self.ring)
            .background(RowScroller.Probe(scroller: scroller))
            .animation(.snappy(duration: 0.24), value: items.map(\.id))
        }
        .scrollIndicators(.never)
        .frame(height: cardHeight + 2 * Self.ring)
        .overlay { if items.isEmpty && arriving == nil { nothing } }
        .onChange(of: state.selection) { show(state.selection, among: items, after: arriving == nil ? 0 : 1) }
        .onChange(of: state.typed) { scroller.move(to: 0, isAnimated: false) }
        .onChange(of: state.around) { center(state.selection) }
        .onChange(of: state.isUp) { if state.isUp { scroller.move(to: 0, isAnimated: false) } }
        .onChange(of: state.wheel) { old, new in scroller.move(to: min(max(scroller.offset + new - old, 0), end(items.count))) }
    }

    private func end(_ count: Int) -> CGFloat {
        let all = left(count) - gap + Self.margin
        return max(all - width, 0)
    }

    /// Scrolls only as far as it takes to see the card and the beginning of the next one.
    private func show(_ id: String?, among items: [ClipItem], after first: Int) {
        guard let i = items.firstIndex(where: { $0.id == id }) else { return }
        let peek = cardWidth * 0.35, least = left(i + first) + cardWidth + peek - width, most = left(i + first) - peek
        scroller.move(to: min(max(min(max(scroller.offset, least), most), 0), end(items.count + first)))
    }

    /// Into the middle, once the other list is there.
    private func center(_ id: String?) {
        DispatchQueue.main.async {
            let items = state.flat(model)
            guard let i = items.firstIndex(where: { $0.id == id }) else { return }
            scroller.move(to: min(max(left(i) + cardWidth / 2 - width / 2, 0), end(items.count)), isAnimated: false)
        }
    }

    private var nothing: some View {
        let filtered = !state.typed.isEmpty || state.filter != .all || state.folder != nil || model.scope.isActive
        return VStack(spacing: 5) {
            Text(filtered ? "No matches" : "Nothing here yet").font(.system(size: 14, weight: .semibold))
            if !settings.smallCards {
                Text(filtered ? "Try a different search or filter." : "Copy something on any of your devices.").font(.system(size: 12)).foregroundStyle(.secondary)
            }
            if model.scope.isActive {
                Button("Clear filters") { model.scope = HistoryScope() }.padding(.top, 4)
            } else if !filtered && model.otherMembers.isEmpty {
                Button("Add Device", systemImage: "plus", action: actions.addDevice).buttonStyle(.borderedProminent).tint(Brand.irisFill).padding(.top, 4)
            }
        }
    }
}
