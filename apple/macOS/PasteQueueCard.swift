import AppKit
import ImageIO
import NearclipKit
import SwiftUI

/// The window of "Paste in order" (DESIGN.md §9.1): there for as long as a list is open, so that nobody wonders why ⌘V pastes
/// something else. It never takes the focus from the app the user pastes into.
@MainActor
final class PasteQueueCard: NSObject, NSWindowDelegate {
    static let width: CGFloat = 300

    private let model: AppModel
    private let controller: PasteQueueController
    private let settings: MacSettings
    private var panel: NSPanel?
    private var screen: NSScreen?
    /// What the row of cards leaves free of a screen while it is open there (DESIGN.md §11.8).
    var areaAboveBar: (NSScreen) -> NSRect? = { _ in nil } {
        didSet { observeChanges { [weak self] in self?.followBar() } }
    }
    /// Bumped on every show and hide, so that a fade-out that ends after a newer list was opened leaves the card up.
    private var token = 0

    init(model: AppModel, controller: PasteQueueController, settings: MacSettings) {
        self.model = model
        self.controller = controller
        self.settings = settings
        super.init()
        controller.onOpen = { [weak self] in self?.show() }
        controller.onEnd = { [weak self] in self?.hide() }
        observeChanges { [weak self] in
            guard let self else { return }
            // Everything the height depends on.
            _ = (self.controller.queue.items.count, self.controller.queue.interruption, self.controller.queue.isFinished, self.controller.needsSkip)
            if self.controller.isOpen { self.place() }
        }
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { if self?.controller.isOpen == true { self?.place() } }
        }
    }

    private func show() {
        token += 1
        let mouse = NSEvent.mouseLocation
        screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) } ?? NSScreen.main
        let p = panel ?? makePanel()
        panel = p
        place()
        p.alphaValue = 0
        p.orderFrontRegardless()
        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.18
            p.animator().alphaValue = 1
        }
    }

    private func hide() {
        guard let p = panel else { return }
        token += 1
        let t = token
        NSAnimationContext.runAnimationGroup({ ctx in
            ctx.duration = 0.25
            p.animator().alphaValue = 0
        }, completionHandler: {
            MainActor.assumeIsolated { [weak self] in
                guard let self, self.token == t else { return }
                p.orderOut(nil)
                self.controller.forget()
            }
        })
    }

    private func makePanel() -> NSPanel {
        let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: Self.width, height: 100),
                        styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        p.level = .floating
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.hidesOnDeactivate = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        p.isReleasedWhenClosed = false
        p.title = String(localized: "Paste in order")
        p.delegate = self
        p.contentView = HistoryPanelController.surface(for: FirstClickHostingView(rootView: PasteQueueView(model: model, controller: controller)),
                                                       cornerRadius: 18)
        p.hideInCapture(model.settings)
        return p
    }

    private func followBar() {
        guard let screen = screen ?? NSScreen.main else { return }
        _ = areaAboveBar(screen)
        if controller.isOpen { place() }
    }

    /// The part of the screen the card may be in.
    private func area(_ screen: NSScreen?) -> NSRect {
        guard let screen = screen ?? NSScreen.main else { return .zero }
        let area = screen.visibleFrame.insetBy(dx: 16, dy: 16)
        guard let free = areaAboveBar(screen) else { return area }
        return area.intersection(free)
    }

    /// The card grows away from the edge of the screen it is at.
    private func place() {
        guard let panel else { return }
        // Measured off-screen: the hosted view is pinned to the panel, which still has the old size.
        let height = NSHostingView(rootView: PasteQueueView(model: model, controller: controller)).fittingSize.height
        let area = area(screen), at = settings.queuePlace
        let frame = NSRect(x: area.minX + (area.width - Self.width) * at.x, y: area.minY + max(0, area.height - height) * at.y,
                           width: Self.width, height: height)
        guard frame != panel.frame else { return }
        if panel.isVisible && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.2
                panel.animator().setFrame(frame, display: true)
            }
        } else {
            panel.setFrame(frame, display: true)
        }
    }

    /// Dragged by the user: the place is remembered.
    func windowDidMove(_ notification: Notification) {
        guard let panel, NSEvent.pressedMouseButtons & 1 != 0 else { return }
        screen = panel.screen ?? screen
        let area = area(screen), frame = panel.frame
        func part(_ offset: CGFloat, of space: CGFloat) -> CGFloat { space > 0 ? min(max(offset / space, 0), 1) : 0 }
        settings.queuePlace = CGPoint(x: part(frame.minX - area.minX, of: area.width - frame.width),
                                      y: part(frame.minY - area.minY, of: area.height - frame.height))
        controller.waitForUser()
    }
}

struct PasteQueueView: View {
    let model: AppModel
    let controller: PasteQueueController
    @State private var drag: RowDrag?
    @State private var hovered: Int?
    /// How far the rows are scrolled.
    @State private var scrolled: CGFloat = 0
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private static let rowHeight: CGFloat = 34
    private static let shownRows = 6

    /// A row on its way to another place.
    private struct RowDrag: Equatable {
        var id: Int
        /// How far the mouse went, and where the rows were scrolled to when it started.
        var distance: CGFloat
        var scrolledBefore: CGFloat
        /// The mouse is above (-1) or below (1) the rows, which scrolls them.
        var beyond = 0
    }

    var body: some View {
        let queue = controller.queue
        VStack(spacing: 0) {
            header
            if queue.items.isEmpty {
                emptyList
            } else {
                rows
                if queue.interruption != nil && !queue.isFinished {
                    note("pause.circle.fill", tint: Brand.warning, Text("Something else is on the clipboard."))
                } else if controller.needsSkip && !queue.isFinished {
                    note("eye.circle.fill", tint: Brand.warning,
                         Text("Another app reads the clipboard too, so Nearclip can’t tell when you paste. Press Skip after each paste."))
                } else if let first = controller.firstPieces {
                    note("info.circle.fill", tint: Brand.iris, Text("Only the first \(String(first)) are in the list."))
                }
                footer
            }
        }
        .frame(width: PasteQueueCard.width)
        .fixedSize(horizontal: false, vertical: true)
        .frame(maxHeight: .infinity, alignment: .top)
        .onChange(of: controller.isOpen) { _, _ in (drag, hovered) = (nil, nil) }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text("Paste in order"))
    }

    private var animation: Animation? { reduceMotion ? nil : .snappy(duration: 0.22) }

    // MARK: Header

    private var header: some View {
        let queue = controller.queue
        return HStack(spacing: 10) {
            HStack(spacing: 10) {
                Text("Paste in order")
                    .font(.system(size: 13.5, weight: .semibold))
                    .lineLimit(1)
                    .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 6)
                if !queue.items.isEmpty {
                    Text(verbatim: "\(queue.doneCount)/\(queue.items.count)")
                        .font(.system(size: 13, weight: .medium).monospacedDigit())
                        .foregroundStyle(.secondary)
                        .contentTransition(.numericText())
                        .animation(animation, value: queue.doneCount)
                        .accessibilityLabel(Text(verbatim: controller.progress))
                }
            }
            .overlay { WindowDragArea() }
            Button { controller.end() } label: {
                Image(systemName: "xmark")
                    .font(.system(size: 9.5, weight: .bold))
                    .foregroundStyle(.secondary)
                    .frame(width: 20, height: 20)
                    .background(Circle().fill(Color.primary.opacity(0.09)))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .help(Text("End"))
            .accessibilityLabel(Text("End"))
            .accessibilityIdentifier("queue.close")
        }
        .padding(.leading, 16)
        .padding(.trailing, 12)
        .padding(.top, 12)
        .padding(.bottom, 8)
    }

    private var emptyList: some View {
        VStack(spacing: 12) {
            HStack(spacing: 4) {
                ForEach(0..<3, id: \.self) { _ in KeyCap("⌘C") }
                Image(systemName: "arrow.right")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.tertiary)
                    .padding(.horizontal, 5)
                ForEach(0..<3, id: \.self) { _ in KeyCap("⌘V") }
            }
            .accessibilityHidden(true)
            Text(verbatim: Self.sentences(String(localized: "Copy several things one after another. Each paste takes the next one.")))
                .font(.system(size: 12.5))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
            if controller.queue.interruption == .files {
                Label("Only text and images can be added.", systemImage: "exclamationmark.circle.fill")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(Brand.warning)
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
        .padding(.bottom, 20)
        .frame(maxWidth: .infinity)
    }

    /// One sentence per line reads better in the middle of the card than a break somewhere in between.
    private static func sentences(_ text: String) -> String { text.replacing(#/([.。]) *(?=[^ ])/#) { $0.output.1 + "\n" } }

    // MARK: Rows

    private var rows: some View {
        let queue = controller.queue
        let shown = min(queue.items.count, Self.shownRows)
        let hidden = Self.rowHeight * CGFloat(queue.items.count - shown)
        return ScrollViewReader { proxy in
            ScrollView {
                VStack(spacing: 0) {
                    ForEach(Array(queue.items.enumerated()), id: \.element.id) { place, item in
                        row(item, place: place)
                    }
                }
                .background { ScrollWatcher(offset: $scrolled) }
            }
            .coordinateSpace(name: "rows")
            .scrollDisabled(hidden == 0)
            // A scroll bar would take a good part of the small card. The rows fade out where there are more.
            .scrollIndicators(.never)
            .mask { fade(top: scrolled > 1, bottom: scrolled < hidden - 1) }
            .frame(height: Self.rowHeight * CGFloat(shown))
            .onAppear { if let next = queue.nextId { proxy.scrollTo(next, anchor: .center) } }
            .onChange(of: queue.nextId) { _, next in
                if let next { withAnimation(animation) { proxy.scrollTo(next, anchor: .center) } }
            }
            .task(id: drag?.beyond) {
                while let beyond = drag?.beyond, beyond != 0, !Task.isCancelled {
                    let edge = Int((scrolled / Self.rowHeight).rounded()) + (beyond < 0 ? -1 : shown)
                    guard controller.queue.items.indices.contains(edge) else { return }
                    withAnimation(.linear(duration: 0.12)) { proxy.scrollTo(controller.queue.items[edge].id) }
                    try? await Task.sleep(for: .milliseconds(140))
                }
            }
        }
        .padding(.horizontal, 8)
    }

    private func fade(top: Bool, bottom: Bool) -> some View {
        VStack(spacing: 0) {
            LinearGradient(colors: [.black.opacity(top ? 0 : 1), .black], startPoint: .top, endPoint: .bottom).frame(height: 18)
            Color.black
            LinearGradient(colors: [.black, .black.opacity(bottom ? 0 : 1)], startPoint: .top, endPoint: .bottom).frame(height: 18)
        }
    }

    private func row(_ item: PasteQueue<ClipboardCopy>.Item, place: Int) -> some View {
        let queue = controller.queue
        let isNext = item.id == queue.nextId
        // While something else is on the clipboard, the next paste is not from the list.
        let isActive = isNext && queue.interruption == nil
        let dragged = drag?.id == item.id
        return HStack(spacing: 9) {
            mark(item, place: place, isNext: isNext)
                .frame(width: 18)
            QueueRowContent(model: model, item: item)
                .font(.system(size: 13, weight: isNext ? .semibold : .regular))
                .opacity(item.done ? 0.5 : 1)
            Spacer(minLength: 4)
            if hovered == item.id && !item.done && drag == nil {
                Button { controller.remove(item.id) } label: {
                    Image(systemName: "minus.circle.fill")
                        .font(.system(size: 13))
                        .frame(width: 22, height: 22)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .opacity(0.75)
                .help(Text("Remove from the list"))
                .accessibilityHidden(true)
            } else if isNext {
                Text("Next")
                    .font(.system(size: 11.5, weight: .medium))
                    .opacity(0.85)
                    .fixedSize()
            }
        }
        .foregroundStyle(isActive ? Color.white : Color.primary)
        .padding(.horizontal, 10)
        .frame(height: Self.rowHeight)
        .background {
            let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
            // The others pass below the row that is dragged.
            if dragged { shape.fill(Color(nsColor: .windowBackgroundColor)).shadow(color: .black.opacity(0.25), radius: 5, y: 2) }
            shape.fill(isActive ? Brand.irisFill : (isNext ? Brand.iris.opacity(0.16) : Color.primary.opacity(hovered == item.id || dragged ? 0.07 : 0)))
        }
        .contentShape(Rectangle())
        .onHover { inside in
            if inside { hovered = item.id } else if hovered == item.id { hovered = nil }
        }
        .onTapGesture { controller.jump(to: item.id) }
        .gesture(reorder(item))
        .offset(y: offset(item, place: place))
        .zIndex(dragged ? 1 : 0)
        .animation(dragged ? nil : animation, value: drag)
        .animation(animation, value: isNext)
        .transition(.opacity)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isNext ? [.isButton, .isSelected] : .isButton)
        // Without this it stays selected after it was the next one.
        .accessibilityRemoveTraits(isNext ? [] : .isSelected)
        .accessibilityValue(item.done ? Text("Done") : Text(verbatim: ""))
        .accessibilityAction { controller.jump(to: item.id) }
        .accessibilityActions {
            if !item.done { Button("Remove from the list") { controller.remove(item.id) } }
        }
    }

    @ViewBuilder
    private func mark(_ item: PasteQueue<ClipboardCopy>.Item, place: Int, isNext: Bool) -> some View {
        if item.done {
            Image(systemName: "checkmark")
                .font(.system(size: 11, weight: .bold))
                .foregroundStyle(Brand.online)
        } else if isNext {
            Image(systemName: "play.fill")
                .font(.system(size: 10))
        } else {
            Text(verbatim: "\(place + 1)")
                .font(.system(size: 12).monospacedDigit())
                .foregroundStyle(.secondary)
        }
    }

    // MARK: Dragging a row to another place

    private func reorder(_ item: PasteQueue<ClipboardCopy>.Item) -> some Gesture {
        DragGesture(minimumDistance: 4, coordinateSpace: .named("rows"))
            .onChanged { value in
                guard !item.done else { return }
                let height = Self.rowHeight * CGFloat(min(controller.queue.items.count, Self.shownRows))
                drag = RowDrag(id: item.id, distance: value.translation.height, scrolledBefore: drag?.scrolledBefore ?? scrolled,
                               beyond: value.location.y < 0 ? -1 : (value.location.y > height ? 1 : 0))
            }
            .onEnded { _ in
                if let id = drag?.id, let way = way { controller.move(id, to: way.to) }
                drag = nil
            }
    }

    /// From where to where the dragged row goes at the moment. It may have been pasted in the meantime, then it stays.
    private var way: (from: Int, to: Int, offset: CGFloat)? {
        let items = controller.queue.items
        guard let drag, let from = items.firstIndex(where: { $0.id == drag.id }), !items[from].done else { return nil }
        // It stays in view.
        let place = Self.rowHeight * CGFloat(from), room = Self.rowHeight * CGFloat(min(items.count, Self.shownRows) - 1)
        let offset = min(max(place + drag.distance + scrolled - drag.scrolledBefore, scrolled), scrolled + room) - place
        // What was pasted at the beginning stays on top.
        let first = items.prefix { $0.done }.count
        return (from, min(max(from + Int((offset / Self.rowHeight).rounded()), first), items.count - 1), offset)
    }

    /// The others make room for the row that is dragged.
    private func offset(_ item: PasteQueue<ClipboardCopy>.Item, place: Int) -> CGFloat {
        guard let way else { return 0 }
        if place == way.from { return way.offset }
        if way.from < place && place <= way.to { return -Self.rowHeight }
        if way.to <= place && place < way.from { return Self.rowHeight }
        return 0
    }

    // MARK: Footer

    private func note(_ symbol: String, tint: Color, _ text: Text) -> some View {
        HStack(alignment: .top, spacing: 8) {
            Image(systemName: symbol)
                .font(.system(size: 13))
                .foregroundStyle(tint)
            VStack(alignment: .leading, spacing: 2) {
                text
                if controller.queue.interruption == .files { Text("Only text and images can be added.") }
            }
            .font(.system(size: 12))
            .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 10)
        .padding(.vertical, 8)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(tint.opacity(0.13)))
        .padding(.horizontal, 12)
        .padding(.top, 8)
        .accessibilityElement(children: .combine)
    }

    private var footer: some View {
        let queue = controller.queue
        return HStack(spacing: 6) {
            if queue.isFinished {
                Label {
                    Text("All pasted")
                } icon: {
                    Image(systemName: "checkmark.circle.fill").foregroundStyle(Brand.online)
                }
                .font(.system(size: 13, weight: .semibold))
                .frame(maxWidth: .infinity, minHeight: 28)
            } else {
                if queue.interruption != nil {
                    Button("Continue with the list") { controller.resume() }
                        .buttonStyle(QueueButtonStyle(prominent: true))
                        .accessibilityIdentifier("queue.continue")
                } else {
                    Button("Step back") { controller.stepBack() }
                        .buttonStyle(QueueButtonStyle())
                        .disabled(!queue.canStepBack)
                        .accessibilityIdentifier("queue.back")
                    Button("Skip") { controller.skip() }
                        .buttonStyle(QueueButtonStyle(prominent: controller.needsSkip))
                        .accessibilityIdentifier("queue.skip")
                }
                Button("End") { controller.end() }
                    .buttonStyle(QueueButtonStyle())
                    // The way back to the list is the wider one.
                    .frame(maxWidth: queue.interruption == nil ? .infinity : 84)
                    .accessibilityIdentifier("queue.end")
            }
        }
        .padding(.horizontal, 12)
        .padding(.top, 10)
        .padding(.bottom, 12)
    }
}

/// Tells how far the scroll view it is in is scrolled. SwiftUI itself only does since macOS 15.
private struct ScrollWatcher: NSViewRepresentable {
    @Binding var offset: CGFloat

    final class Watcher: NSView {
        var changed: ((CGFloat) -> Void)?
        private var token: NSObjectProtocol?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let token { NotificationCenter.default.removeObserver(token) }
            token = nil
            guard window != nil, let clip = enclosingScrollView?.contentView else { return }
            clip.postsBoundsChangedNotifications = true
            token = NotificationCenter.default.addObserver(forName: NSView.boundsDidChangeNotification, object: clip, queue: .main) { [weak self, weak clip] _ in
                MainActor.assumeIsolated { if let clip { self?.changed?(clip.bounds.minY) } }
            }
        }
    }

    func makeNSView(context: Context) -> Watcher { Watcher() }
    func updateNSView(_ view: Watcher, context: Context) { view.changed = { offset = $0 } }
}

/// The text of an item on one line, or a picture with its size. Hidden like in the history.
private struct QueueRowContent: View {
    let model: AppModel
    let item: PasteQueue<ClipboardCopy>.Item
    @State private var thumbnail: CGImage?

    var body: some View {
        switch item.content.content {
        case _ where model.locked:
            Text(verbatim: "••••••••")
        case .text(let text, _, _):
            Text(verbatim: item.content.maskedTitle ?? Self.line(text))
                .lineLimit(1)
                .truncationMode(.tail)
        case .image(let data, _, let width, let height):
            HStack(spacing: 8) {
                ZStack {
                    RoundedRectangle(cornerRadius: 4, style: .continuous).fill(Color.primary.opacity(0.08))
                    if let thumbnail {
                        Image(decorative: thumbnail, scale: 2).resizable().scaledToFill()
                    } else {
                        Image(systemName: "photo").font(.system(size: 11)).foregroundStyle(.secondary)
                    }
                }
                .frame(width: 32, height: 24)
                .clipShape(RoundedRectangle(cornerRadius: 4, style: .continuous))
                Text(verbatim: width > 0 ? "\(width) × \(height)" : String(localized: "Image"))
                    .lineLimit(1)
            }
            .task(id: item.id) {
                thumbnail = await Task.detached(priority: .userInitiated) { Self.thumbnail(data) }.value
            }
            .accessibilityLabel(Text("Image · \(width)×\(height)"))
        }
    }

    /// Without line breaks, which would hide everything behind the first one.
    private static func line(_ text: String) -> String {
        text.prefix(300).split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }

    nonisolated private static func thumbnail(_ data: Data) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        return CGImageSourceCreateThumbnailAtIndex(source, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: 96,
                                                               kCGImageSourceCreateThumbnailWithTransform: true] as CFDictionary)
    }
}

private struct KeyCap: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(verbatim: text)
            .font(.system(size: 11, weight: .semibold, design: .rounded))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 6)
            .frame(height: 21)
            .background(RoundedRectangle(cornerRadius: 5, style: .continuous).fill(Color.primary.opacity(0.08)))
    }
}

/// Buttons of a window that never becomes the key window, where the system's own would look inactive.
private struct QueueButtonStyle: ButtonStyle {
    var prominent = false
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 12.5, weight: prominent ? .semibold : .regular))
            .lineLimit(1)
            .minimumScaleFactor(0.8)
            .padding(.horizontal, 8)
            .frame(maxWidth: .infinity, minHeight: 28)
            .foregroundStyle(prominent ? Color.white : Color.primary)
            .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(prominent ? Brand.irisFill : Color.primary.opacity(0.08)))
            .opacity(isEnabled ? (configuration.isPressed ? 0.65 : 1) : 0.4)
            .contentShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
    }
}

/// Moves the window it is in.
struct WindowDragArea: NSViewRepresentable {
    private final class Handle: NSView {
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
        override func mouseDown(with event: NSEvent) { window?.performDrag(with: event) }
        override func isAccessibilityElement() -> Bool { false }
    }

    func makeNSView(context: Context) -> NSView { Handle() }
    func updateNSView(_ view: NSView, context: Context) {}
}
