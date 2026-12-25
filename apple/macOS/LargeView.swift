import AppKit
import Carbon.HIToolbox
import NearclipKit
import Observation
import SwiftUI

/// An item in a window of its own (DESIGN.md §9.3). It opens from the history, which gives it its neighbours, and stays when the
/// history closes. Like the history it does not make Nearclip the active app, so that Return can paste where the user was.
@MainActor
final class LargeViewController: NSObject, NSWindowDelegate {
    @MainActor
    @Observable
    final class State {
        fileprivate(set) var item: ClipItem?
        let zoom = PictureZoom()
    }

    private final class LargePanel: NSPanel {
        override var canBecomeKey: Bool { true }
    }

    let state = State()
    private let model: AppModel
    private let actions: PanelActions
    /// The history it opened from.
    private let history: PanelState
    private var panel: LargePanel?
    private var keyMonitor: Any?
    /// The user gave the window a size, which it keeps for other items.
    private var keepsSize = false
    private var isFitting = false
    /// The part of the screen that the history leaves free while it is along the bottom.
    var area: (() -> NSRect?)?
    /// Another item of the list is shown.
    var onSelect: ((ClipItem) -> Void)?
    var onClose: (() -> Void)?

    init(model: AppModel, state: PanelState, actions: PanelActions) {
        self.model = model
        self.actions = actions
        history = state
        super.init()
        // The item is gone (deleted here or elsewhere, or its time was over): the next one takes its place.
        observeChanges { [weak self] in
            guard let self, let shown = self.state.item else { return }
            let ids = Set(shown.ids)
            if let current = self.model.items.first(where: { !ids.isDisjoint(with: $0.ids) }) {
                if current != shown { self.state.item = current }
            } else {
                self.leave(shown)
            }
        }
    }

    var isVisible: Bool { panel?.isVisible == true }
    var isKey: Bool { panel?.isKeyWindow == true }

    func show(_ item: ClipItem) {
        let p = panel ?? makePanel()
        panel = p
        let wasVisible = p.isVisible
        state.item = item
        if !wasVisible {
            keepsSize = false
            model.noteShown()
            installKeyMonitor()
        }
        // Not behind the row of cards when the window is moved or made larger.
        p.level = area?() == nil ? .floating : .statusBar
        fit(item, animated: wasVisible)
        p.makeKeyAndOrderFront(nil)
    }

    func close() { panel?.close() }

    func windowWillClose(_ notification: Notification) {
        if let m = keyMonitor { NSEvent.removeMonitor(m) }
        keyMonitor = nil
        state.item = nil
        model.noteHidden()
        onClose?()
    }

    // AppKit says so for its own animations as well.
    func windowDidEndLiveResize(_ notification: Notification) { if !isFitting { keepsSize = true } }

    private func makePanel() -> LargePanel {
        let host = NSHostingController(rootView: LargeView(model: model, state: state, actions: actions, close: { [weak self] in self?.close() }))
        // The window decides about its size, not what is in it.
        host.sizingOptions = []
        let p = LargePanel(contentViewController: host)
        p.styleMask = [.titled, .closable, .resizable, .fullSizeContentView, .nonactivatingPanel]
        p.title = String(localized: "View larger")
        p.titleVisibility = .hidden
        p.titlebarAppearsTransparent = true
        // An empty toolbar makes the title bar as high as the caption, with the close button in its middle.
        p.toolbar = NSToolbar()
        p.toolbarStyle = .unified
        p.titlebarSeparatorStyle = .none
        for button in [NSWindow.ButtonType.miniaturizeButton, .zoomButton] { p.standardWindowButton(button)?.isHidden = true }
        p.isMovableByWindowBackground = true
        p.level = .floating
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        p.minSize = Self.least
        p.delegate = self
        p.hideInCapture(model.settings)
        return p
    }

    // MARK: Size

    /// Wide enough for the footer of a picture with a QR code in every language.
    fileprivate static let least = NSSize(width: 540, height: 300)

    /// As large as the item needs, within three quarters of the screen, around the middle it has.
    private func fit(_ item: ClipItem, animated: Bool) {
        guard let p = panel, !keepsSize || !p.isVisible else { return }
        let screen = p.isVisible ? p.screen : NSScreen.screens.first { NSMouseInRect(NSEvent.mouseLocation, $0.frame, false) }
        let free = area?()
        guard let area = free ?? (screen ?? NSScreen.main)?.visibleFrame else { return }
        let most = NSSize(width: area.width * 0.75, height: free == nil ? area.height * 0.75 : area.height)
        let picture = item.clip.clip.isImage ? model.node.blobData(for: item.id).flatMap(LoadedPicture.size) : nil
        let content = LargeView.contentSize(item, picture: picture, preview: LinkPicture.of(item.clip, in: model),
                                            most: NSSize(width: most.width, height: most.height - LargeView.chrome))
        let size = NSSize(width: min(max(content.width, Self.least.width), most.width),
                          height: min(max(content.height + LargeView.chrome, Self.least.height), most.height))
        let middle = p.isVisible ? NSPoint(x: p.frame.midX, y: p.frame.midY) : NSPoint(x: area.midX, y: area.midY)
        let frame = NSRect(x: min(max(middle.x - size.width / 2, area.minX), area.maxX - size.width),
                           y: min(max(middle.y - size.height / 2, area.minY), area.maxY - size.height), width: size.width, height: size.height)
        isFitting = true
        p.setFrame(frame.integral, display: true, animate: animated && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion)
        isFitting = false
    }

    // MARK: Keys

    private func installKeyMonitor() {
        guard keyMonitor == nil else { return }
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self, event.window === self.panel else { return event }
            return self.handle(event) ? nil : event
        }
    }

    private func handle(_ e: NSEvent) -> Bool {
        let flags = e.modifierFlags.intersection([.command, .option, .control, .shift])
        if flags.isEmpty {
            switch Int(e.keyCode) {
            case kVK_Escape, kVK_Space: close()
            case kVK_DownArrow: move(1)
            case kVK_UpArrow: move(-1)
            case kVK_RightArrow where history.isBar: move(1)
            case kVK_LeftArrow where history.isBar: move(-1)
            case kVK_Return, kVK_ANSI_KeypadEnter: choose(other: false)
            default: return false
            }
            return true
        }
        if flags == .option, [kVK_Return, kVK_ANSI_KeypadEnter].contains(Int(e.keyCode)) {
            choose(other: true)
            return true
        }
        guard flags == .command || flags == [.command, .shift] else { return false }
        switch e.commandKey {
        case "+", "=": state.zoom.zoom(by: 1.25)
        case "-": state.zoom.zoom(by: 0.8)
        case "0": state.zoom.fit()
        case "w": close()
        // Selected text is copied by the text itself.
        case "c" where (panel?.firstResponder as? NSTextView)?.selectedRange().length ?? 0 == 0: finish { $0.menu.copy($1) }
        default: return false
        }
        return true
    }

    /// Like choosing it in the history, which closes too.
    private func choose(other: Bool) { finish { $0.choose($1, other) } }

    private func finish(_ take: (PanelActions, ClipItem) -> Void) {
        guard !model.locked, let item = state.item else { return }
        close()
        take(actions, item)
    }

    private func move(_ delta: Int) {
        let list = history.flat(model)
        guard !model.locked, let shown = state.item, let i = list.firstIndex(where: { !Set($0.ids).isDisjoint(with: shown.ids) }) else { return }
        select(list, at: min(max(i + delta, 0), list.count - 1))
    }

    private func select(_ list: [ClipItem], at place: Int) {
        guard list.indices.contains(place) else { return close() }
        state.item = list[place]
        fit(list[place], animated: false)
        onSelect?(list[place])
    }

    /// The list has no place for an item that is gone. The first one that is older follows it.
    private func leave(_ gone: ClipItem) {
        let list = history.flat(model)
        select(list, at: list.firstIndex { $0.clip.orderingTs <= gone.clip.orderingTs } ?? list.count - 1)
    }
}

struct LargeView: View {
    let model: AppModel
    let state: LargeViewController.State
    let actions: PanelActions
    let close: () -> Void
    @State private var picture: LoadedPicture?
    @State private var isBroken = false
    /// "Characters: 1,234 · Lines: 56", counted once per text.
    @State private var counted: (id: String, text: String)?

    private static let captionHeight: CGFloat = 52, footerHeight: CGFloat = 48
    /// What the window has besides the item, with the lines between them.
    static let chrome = captionHeight + footerHeight + 2
    private static let textInset = NSSize(width: 22, height: 18)
    /// For a link: its title, its address, the logo of its page and what is between them.
    private static let titleFont = NSFont.systemFont(ofSize: 19, weight: .semibold), addressFont = NSFont.systemFont(ofSize: 14)
    private static let logoSide: CGFloat = 84, linkSpacing: CGFloat = 10

    var body: some View {
        LockGate(model: model) {
            if let item = state.item {
                VStack(spacing: 0) {
                    caption(item)
                        .frame(height: Self.captionHeight)
                    Divider().opacity(0.6)
                    content(item)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                    Divider().opacity(0.6)
                    footer(item)
                        .frame(height: Self.footerHeight)
                }
                .task(id: item.id) { await load(item) }
            }
        }
        .ignoresSafeArea()
        .background(Color(nsColor: .windowBackgroundColor))
    }

    // MARK: Caption

    /// Device · app, and the full date.
    private func caption(_ item: ClipItem) -> some View {
        let sc = item.clip
        return HStack(spacing: 9) {
            Image(systemName: model.sourceSymbol(sc))
                .font(.system(size: 14))
                .foregroundStyle(.secondary)
            VStack(alignment: .leading, spacing: 1) {
                Text(verbatim: [model.sourceName(sc), sc.clip.app].compactMap { $0 }.joined(separator: " · "))
                    .font(.system(size: 12.5, weight: .semibold))
                Text(verbatim: Date(timeIntervalSince1970: TimeInterval(sc.orderingTs) / 1000).formatted(date: .complete, time: .shortened))
                    .font(.system(size: 11.5))
                    .foregroundStyle(.secondary)
            }
            .lineLimit(1)
            Spacer(minLength: 8)
            if !item.keywords.isEmpty {
                HStack(spacing: 7) { KeywordLabels(words: item.keywords, count: item.keywords.count) }
                    .font(.system(size: 12))
                    .lineLimit(1)
            }
            if sc.clip.isSensitive { SensitiveCountdown(clip: sc, font: .system(size: 11.5)) }
            if item.pinned { Image(systemName: "pin.fill").font(.system(size: 11)).foregroundStyle(Brand.iris).accessibilityLabel(Text("Pinned")) }
        }
        // Beside the button that closes the window.
        .padding(.leading, 40)
        .padding(.trailing, 16)
        .accessibilityElement(children: .combine)
    }

    // MARK: Content

    @ViewBuilder
    private func content(_ item: ClipItem) -> some View {
        let clip = item.clip.clip
        if model.isMasked(item) {
            VStack(spacing: 10) {
                Image(systemName: "lock.fill").font(.system(size: 24)).foregroundStyle(Brand.warning)
                Text(verbatim: AppModel.maskedTitle(clip)).font(.system(size: 15, weight: .semibold))
                Button("Show") { model.setRevealed(item, true) }
                    .accessibilityIdentifier("large.show")
            }
        } else if clip.isImage {
            if let picture, picture.id == item.id {
                PictureView(picture: picture, zoom: state.zoom)
                    .accessibilityLabel(Text("Image"))
                    .background(Color(nsColor: .underPageBackgroundColor).opacity(0.35))
            } else if isBroken {
                Image(systemName: "photo").font(.system(size: 34, weight: .light)).foregroundStyle(.tertiary)
            } else {
                ProgressView().controlSize(.small)
            }
        } else {
            switch ClipContent.of(clip) {
            case .color(let text): color(text)
            case .link: link(item)
            default: ReadingText(clip: clip, inset: Self.textInset)
            }
        }
    }

    private func load(_ item: ClipItem) async {
        let node = model.node, id = item.id
        isBroken = false
        if let text = item.clip.clip.text {
            let (characters, lines) = await Task.detached(priority: .userInitiated) {
                (text.count, text.reduce(into: 1) { n, c in if c.isNewline { n += 1 } })
            }.value
            if !Task.isCancelled { counted = (id, String(localized: "Characters: \(characters.formatted()) · Lines: \(lines.formatted())")) }
            return
        }
        guard picture?.id != id else { return }
        let loaded = await Task.detached(priority: .userInitiated) { node.blobData(for: id).flatMap { LoadedPicture(id: id, data: $0) } }.value
        guard !Task.isCancelled else { return }
        picture = loaded
        isBroken = loaded == nil
    }

    /// The picture and the title of the page, and the whole address.
    private func link(_ item: ClipItem) -> some View {
        let picture = LinkPicture.of(item.clip, in: model)
        return GeometryReader { window in
            ScrollView {
                VStack(spacing: 0) {
                    if let picture, picture.isWide {
                        // As high as it is without a scroll bar beside it. If the bar made it lower, everything could fit without the bar, which then would come and go
                        // for ever.
                        Color.clear
                            .frame(height: window.size.width / picture.ratio)
                            .overlay(Image(decorative: picture.image, scale: 1).resizable().scaledToFill())
                            .clipped()
                    }
                    VStack(alignment: .leading, spacing: Self.linkSpacing) {
                        if let picture, !picture.isWide {
                            LinkPictureView(picture: picture, symbolSize: 26)
                                .frame(width: Self.logoSide, height: Self.logoSide)
                                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                                .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.primary.opacity(0.1)))
                        }
                        if let title = item.clip.title {
                            Text(verbatim: title).font(Font(Self.titleFont as CTFont))
                        }
                        Text(verbatim: item.clip.clip.text ?? "")
                            .font(Font(Self.addressFont as CTFont))
                            .foregroundStyle(item.clip.title == nil ? .primary : .secondary)
                    }
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, Self.textInset.width + 5)
                    .padding(.vertical, Self.textInset.height)
                }
            }
        }
    }

    private func color(_ text: String) -> some View {
        let values = TextTools.color(text)
        return HStack(spacing: 24) {
            RoundedRectangle(cornerRadius: 16, style: .continuous)
                .fill(Format.color(text) ?? .gray)
                .overlay(RoundedRectangle(cornerRadius: 16, style: .continuous).strokeBorder(Color.primary.opacity(0.12)))
                .frame(width: 128, height: 128)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 8) {
                ForEach([values?.hex, values?.rgb, values?.hsl].compactMap { $0 }, id: \.self) { value in
                    Text(verbatim: value)
                }
            }
            .font(.system(size: 15, design: .monospaced))
            .textSelection(.enabled)
        }
        .padding(20)
    }

    /// The text as it is read here: code in a font for it, the tokens of a snippet in color.
    static func reading(_ clip: Clip) -> NSAttributedString {
        let text = clip.text ?? ""
        let paragraph = NSMutableParagraphStyle()
        paragraph.lineSpacing = 3
        // Korean breaks between words here, as in the rest of the system.
        paragraph.lineBreakStrategy = [.standard, .hangulWordPriority]
        let font: NSFont = clip.isCode ? .monospacedDigitSystemFont(ofSize: 34, weight: .semibold)
            : (ClipRow.looksLikeCode(text) ? .monospacedSystemFont(ofSize: 12.5, weight: .regular) : .systemFont(ofSize: 14))
        let out = NSMutableAttributedString(string: text, attributes: [.font: font, .foregroundColor: NSColor.labelColor, .paragraphStyle: paragraph])
        guard clip.isSnippet else { return out }
        var place = 0
        let marked = SnippetTokens.highlighted(text)
        for run in marked.runs {
            let length = String(marked[run.range].characters).utf16.count
            if run.foregroundColor != nil { out.addAttribute(.foregroundColor, value: NSColor(Brand.iris), range: NSRange(location: place, length: length)) }
            place += length
        }
        return out
    }

    /// The size an item would like to have, without the caption and the footer.
    static func contentSize(_ item: ClipItem, picture: CGSize?, preview: LinkPicture.Shown?, most: NSSize) -> NSSize {
        let clip = item.clip.clip
        if let picture {
            let scale = min(1, most.width / picture.width, most.height / picture.height)
            var size = NSSize(width: picture.width * scale, height: picture.height * scale)
            // A whole web page or a panorama is a thin strip when it fits. The window leaves room to zoom in.
            if scale < 0.3 {
                if picture.height > 2.5 * picture.width { size.width = min(picture.width, most.width) }
                if picture.width > 2.5 * picture.height { size.height = min(picture.height, most.height) }
            }
            return size
        }
        let text = clip.text ?? "", content = ClipContent.of(clip)
        if case .text = content, !clip.isSensitive {
            let width = min(ClipRow.looksLikeCode(text) ? 760 : 580, most.width)
            // A long text fills the window anyway, and measuring it takes time.
            guard text.utf8.count < 20_000 else { return NSSize(width: width, height: most.height) }
            let room = NSSize(width: width - 2 * textInset.width - 10, height: .greatestFiniteMagnitude)
            let height = reading(clip).boundingRect(with: room, options: [.usesLineFragmentOrigin, .usesFontLeading]).height
            return NSSize(width: width, height: height + 2 * textInset.height + 8)
        }
        if case .link = content, !clip.isSensitive {
            let isWide = preview?.isWide == true, width = min(isWide ? 620 : LargeViewController.least.width, most.width)
            let room = NSSize(width: width - 2 * textInset.width - 10, height: .greatestFiniteMagnitude)
            func measured(_ text: String, _ font: NSFont) -> CGFloat {
                NSAttributedString(string: text, attributes: [.font: font]).boundingRect(with: room, options: [.usesLineFragmentOrigin, .usesFontLeading]).height
            }
            var height = measured(text, addressFont) + 2 * textInset.height + 8
            if let title = item.clip.title { height += measured(title, titleFont) + linkSpacing }
            if let preview { height += isWide ? width / preview.ratio : logoSide + linkSpacing }
            return NSSize(width: width, height: height)
        }
        return NSSize(width: 520, height: 200)
    }

    // MARK: Footer

    private func footer(_ item: ClipItem) -> some View {
        // The names of the buttons go before anything is cut off.
        ViewThatFits(in: .horizontal) {
            footerRow(item)
            footerRow(item).labelStyle(.iconOnly)
        }
        .font(.system(size: 12))
        .foregroundStyle(.secondary)
        .lineLimit(1)
        .padding(.horizontal, 16)
    }

    private func footerRow(_ item: ClipItem) -> some View {
        let clip = item.clip.clip
        return HStack(spacing: 8) {
            // What became of a button that was pressed takes the place of the facts for a moment.
            if let notice = model.notice {
                Label { Text(verbatim: notice.text) } icon: { Image(systemName: notice.symbol) }
                    .labelStyle(.titleAndIcon)
                    .foregroundStyle(.primary)
            } else if clip.isImage {
                Text(verbatim: facts(item))
            } else if !model.isMasked(item), let counted, counted.id == item.id {
                Text(verbatim: counted.text)
            }
            Spacer(minLength: 12)
            if clip.isImage {
                if picture?.id == item.id {
                    zoomButtons
                    Spacer(minLength: 12)
                }
                Button("Copy text", systemImage: "text.viewfinder") { model.copyText(from: item) }
                    .help(Text("Copy text"))
                    .fixedSize()
                    .accessibilityIdentifier("large.copyText")
                qrButtons(item)
            }
            let pastes = actions.menu.pastesAsRule()
            Button(pastes ? "Paste right away" : "Copy", systemImage: pastes ? "text.insert" : "doc.on.doc") {
                close()
                actions.choose(item, NSEvent.modifierFlags.contains(.option))
            }
            .labelStyle(.titleAndIcon)
            .buttonStyle(.borderedProminent)
            .tint(Brand.irisFill)
            .fixedSize()
            .accessibilityIdentifier("large.copy")
        }
    }

    /// What the QR code in a picture offers (DESIGN.md §9.8). What is in it stands in the help tag.
    @ViewBuilder
    private func qrButtons(_ item: ClipItem) -> some View {
        if let content = model.qrContent(item) {
            Button("Copy QR code content", systemImage: "qrcode") { model.copyQRContent(item) }
                .help(Text("Copy QR code content") + Text(verbatim: "\n" + content.prefix(300)))
                .fixedSize()
                .accessibilityIdentifier("large.qrCopy")
            if let link = model.qrLink(item) {
                let title = Text("Open \(link.host() ?? link.absoluteString) from the QR code")
                Button { actions.menu.open(link) } label: { Label { title } icon: { Image(systemName: "safari") } }
                    .help(title)
                    .fixedSize()
                    .accessibilityIdentifier("large.qrOpen")
            }
        }
    }

    private var zoomButtons: some View {
        HStack(spacing: 4) {
            Button { state.zoom.zoom(by: 0.8) } label: { Image(systemName: "minus.magnifyingglass") }
                .help(Text("Zoom out"))
                .accessibilityLabel(Text("Zoom out"))
            Text(verbatim: "\(state.zoom.percent)%")
                .monospacedDigit()
                .frame(width: 44)
            Button { state.zoom.zoom(by: 1.25) } label: { Image(systemName: "plus.magnifyingglass") }
                .help(Text("Zoom in"))
                .accessibilityLabel(Text("Zoom in"))
            Button { state.zoom.fit() } label: { Image(systemName: "arrow.up.left.and.down.right.magnifyingglass") }
                .disabled(state.zoom.isFitting)
                .help(Text("Fit to window"))
                .accessibilityLabel(Text("Fit to window"))
        }
        .buttonStyle(.borderless)
        .fixedSize()
    }

    /// "2880 × 1800 · 3.1 MB".
    private func facts(_ item: ClipItem) -> String {
        let clip = item.clip.clip, size = Format.bytes(clip.size ?? 0)
        // Not every device says how large its pictures are.
        let shown = picture?.id == item.id ? picture?.image : nil
        guard let w = clip.w ?? shown?.width, let h = clip.h ?? shown?.height, w > 0, h > 0 else { return size }
        return "\(w) × \(h) · \(size)"
    }
}

/// Text to read, select and copy in part. A text view, because it only lays out what is seen of a text of several megabytes.
private struct ReadingText: NSViewRepresentable {
    let clip: Clip
    let inset: NSSize

    final class Coordinator { var shown: String? }

    func makeCoordinator() -> Coordinator { Coordinator() }

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        scroll.drawsBackground = false
        scroll.scrollerStyle = .overlay
        scroll.autohidesScrollers = true
        scroll.automaticallyAdjustsContentInsets = false
        guard let view = scroll.documentView as? NSTextView else { return scroll }
        view.isEditable = false
        view.isSelectable = true
        view.isRichText = false
        view.drawsBackground = false
        view.textContainerInset = inset
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        guard let view = scroll.documentView as? NSTextView, context.coordinator.shown != clip.id else { return }
        context.coordinator.shown = clip.id
        view.textStorage?.setAttributedString(LargeView.reading(clip))
        view.scrollToBeginningOfDocument(nil)
        DispatchQueue.main.async { view.window?.makeFirstResponder(view) }
    }
}
