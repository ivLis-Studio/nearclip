import AppKit
import NearclipKit
import SwiftUI

/// An item along the bottom of the screen (DESIGN.md §10.4).
struct ClipCard: View {
    let model: AppModel
    let state: PanelState
    let item: ClipItem
    /// Among all cards, for ⌘1–⌘9.
    let place: Int
    let shortcuts: Shortcuts
    let actions: PanelActions
    let isSmall: Bool
    let size: CGSize
    @State private var isHovered = false

    var body: some View {
        face
            .contentShape(RoundedRectangle(cornerRadius: radius, style: .continuous))
            .onHover { isHovered = $0 }
            .onTapGesture { clicked(item, state, model, actions) }
            .onDrag {
                state.dragged = item.id
                return model.dragProvider(item)
            } preview: {
                SmallCard(model: model, state: state, item: item) { EmptyView() }
                    .frame(width: 236, height: 58)
                    .background(Self.surface)
                    .clipShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
            }
            .modifier(DragEnd(actions: actions))
            .contextMenu {
                ClipMenu(model: model, item: item, actions: actions.menu) { ItemShortcutMenu(shortcuts: shortcuts, item: item) { state.shortcutItem = $0 } }
            }
            // The one whose keywords are being changed stands out.
            .opacity(state.keywords.map { $0.item.id == item.id } ?? true ? 1 : 0.45)
            .animation(.easeOut(duration: 0.12), value: isHovered)
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : .isButton)
            .accessibilityAction { clicked(item, state, model, actions) }
            .accessibilityAction(named: Text("Keywords")) { actions.menu.editKeywords(item) }
            .accessibilityValue(Text(verbatim: state.place(of: item).map { String($0 + 1) } ?? ""))
            .accessibilityHint(state.picked != nil ? Text("Select") : Text("Copies to the clipboard"))
            .accessibilityIdentifier("history.card")
    }

    static let surface = Color(nsColor: NSColor(name: nil) { $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? NSColor(white: 0.17, alpha: 1) : .white })

    private var radius: CGFloat { isSmall ? 13 : 17 }
    private var isSelected: Bool { state.selection == item.id }

    private var face: some View {
        let shape = RoundedRectangle(cornerRadius: radius, style: .continuous), isRaised = isHovered || isSelected
        return Group {
            if isSmall {
                SmallCard(model: model, state: state, item: item) { ending(isOnPicture: false) }
            } else {
                LargeCard(model: model, state: state, item: item, width: size.width, buttons: isHovered && state.picked == nil ? CardButtons(model: model, item: item) : nil) {
                    ending(isOnPicture: $0)
                }
            }
        }
        .frame(width: size.width, height: size.height)
        .background(Self.surface)
        .overlay { if let said = state.said, said.id == item.id { SaidMark(said: said, isSmall: isSmall) } }
        .clipShape(shape)
        .overlay(shape.strokeBorder(Color.primary.opacity(isHovered ? 0.2 : 0.09)))
        .shadow(color: .black.opacity(isRaised ? 0.16 : 0.08), radius: isRaised ? 9 : 4, y: 2)
        .background {
            if isSelected {
                let ring = RoundedRectangle(cornerRadius: radius + 5, style: .continuous)
                ring.fill(Brand.iris.opacity(state.glowing == item.id ? 0.4 : 0)).padding(-6)
                ring.strokeBorder(Brand.iris, lineWidth: 3).padding(-6)
            }
        }
    }

    /// Its place among the picked ones, its own shortcut, or its number.
    @ViewBuilder
    private func ending(isOnPicture: Bool) -> some View {
        if state.picked != nil {
            PickMark(pick: state.place(of: item).map { $0 + 1 }).opacity(model.canSelect(item) ? 1 : 0)
        } else if let keys = shortcuts.keys(of: item) {
            CardPill(isOnPicture: isOnPicture, isPlain: isSmall) { Text(verbatim: keys.text).foregroundStyle(.secondary) }
                .accessibilityLabel(Text("Shortcut") + Text(verbatim: " " + keys.text))
        } else if place < 9 {
            CardPill(isOnPicture: isOnPicture, isPlain: isSmall) { Text(verbatim: "⌘\(place + 1)").foregroundStyle(.secondary) }
                .accessibilityHidden(true)
        }
    }
}

/// Tells how the drag of a card ended. Before macOS 26 nobody knows.
private struct DragEnd: ViewModifier {
    let actions: PanelActions

    func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content.onDragSessionUpdated { session in
                guard case .ended(let operation) = session.phase else { return }
                switch operation {
                case .cancel, .forbidden: actions.endDrag(false)
                default: actions.endDrag(true)
                }
            }
        } else {
            content
        }
    }
}

/// What a row of the popup offers under the pointer.
private struct CardButtons: View {
    let model: AppModel
    let item: ClipItem

    var body: some View {
        HStack(spacing: 1) {
            if item.clip.clip.isSensitive {
                let masked = model.isMasked(item)
                button(masked ? "eye" : "eye.slash", masked ? "Show" : "Hide") { model.setRevealed(item, masked) }
            }
            if item.clip.clip.isPinnable {
                button(item.pinned ? "pin.slash" : "pin", item.pinned ? "Unpin" : "Pin") { model.togglePin(item) }
            }
            button("trash", "Delete from All Devices") { model.deleteWithUndo([item]) }
        }
        .buttonStyle(.borderless)
        .font(.system(size: 12.5))
        .foregroundStyle(.secondary)
    }

    private func button(_ symbol: String, _ title: LocalizedStringKey, _ action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: symbol).frame(width: 24, height: 24).contentShape(Rectangle()) }
            .help(Text(title))
            .accessibilityLabel(Text(title))
    }
}

// MARK: - Large cards

private struct LargeCard<Ending: View>: View {
    let model: AppModel
    let state: PanelState
    let item: ClipItem
    let width: CGFloat
    var buttons: CardButtons?
    @ViewBuilder let ending: (_ isOnPicture: Bool) -> Ending

    var body: some View {
        let content = ClipContent.of(item.clip.clip), isOnPicture = isFull(content)
        VStack(spacing: 0) {
            source
                .padding(.horizontal, 12)
                .frame(height: 50)
            CardContent(model: model, state: state, item: item, content: content, width: width)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .clipped()
        }
        .overlay(alignment: .bottom) {
            VStack(alignment: .leading, spacing: 4) {
                if item.clip.clip.isSensitive { SensitiveCountdown(clip: item.clip, font: .system(size: 11)) }
                if !item.receipts.isEmpty { ClipReceiptLabels(item: item, model: model) }
                HStack(spacing: 6) {
                    marks(content, isOnPicture)
                    Spacer(minLength: 0)
                    ending(isOnPicture).fixedSize()
                }
            }
            .padding(9)
        }
    }

    /// A picture or a color goes to the edges.
    private func isFull(_ content: ClipContent) -> Bool {
        switch content {
        case .image, .color: return !item.clip.clip.isSensitive
        default: return false
        }
    }

    private var source: some View {
        let sc = item.clip
        return HStack(spacing: 9) {
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(Brand.iris.opacity(0.13))
                .frame(width: 28, height: 28)
                .overlay(Image(systemName: model.sourceSymbol(sc)).font(.system(size: 13, weight: .medium)).foregroundStyle(Brand.iris))
            VStack(alignment: .leading, spacing: 1) {
                Text(verbatim: model.sourceName(sc)).font(.system(size: 12.5, weight: .semibold))
                HStack(spacing: 4) {
                    if let app = sc.clip.app { AppName(name: app, dot: .trailing) }
                    Text(verbatim: Format.relative(sc.orderingTs)).layoutPriority(1)
                }
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            if let buttons {
                buttons
            } else if let icon = sc.clip.app.flatMap(AppIcons.shared.icon) {
                Image(nsImage: icon).resizable().frame(width: 24, height: 24).accessibilityHidden(true)
            }
        }
        .lineLimit(1)
    }

    /// The folder and the keywords, as many as there is room for, or the size of a picture.
    @ViewBuilder
    private func marks(_ content: ClipContent, _ isOnPicture: Bool) -> some View {
        let clip = item.clip.clip
        if item.pinned || !item.keywords.isEmpty {
            // Rather the folder goes than the keyword that was looked for.
            ViewThatFits(in: .horizontal) {
                kept(3, folder: true, isOnPicture)
                kept(2, folder: true, isOnPicture)
                kept(1, folder: true, isOnPicture)
                kept(3, folder: false, isOnPicture)
                kept(2, folder: false, isOnPicture)
                kept(1, folder: false, isOnPicture)
            }
        } else if case .image = content {
            let size = Format.bytes(clip.size ?? 0)
            CardPill(isOnPicture: true) { Text(verbatim: (clip.w ?? 0) > 0 ? "\(clip.w!)×\(clip.h ?? 0) · \(size)" : size).foregroundStyle(.secondary) }
        }
    }

    private func kept(_ count: Int, folder: Bool, _ isOnPicture: Bool) -> some View {
        HStack(spacing: 5) {
            if let name = item.folder, folder || item.keywords.isEmpty {
                CardPill(isOnPicture: isOnPicture) {
                    HStack(spacing: 4) {
                        Image(systemName: "folder.fill").font(.system(size: 9))
                        Text(verbatim: name)
                    }
                    .foregroundStyle(Brand.iris)
                }
            } else if item.pinned && item.keywords.isEmpty {
                CardPill(isOnPicture: isOnPicture) { Image(systemName: "pin.fill").font(.system(size: 9)).foregroundStyle(Brand.iris) }
            }
            if item.clip.clip.isSnippet && item.keywords.isEmpty { SnippetTag() }
            if !item.keywords.isEmpty {
                CardPill(isOnPicture: isOnPicture) { HStack(spacing: 5) { KeywordLabels(words: item.keywords, query: state.typed, count: count) } }
            }
        }
        .fixedSize()
    }
}

struct CardPill<Content: View>: View {
    let isOnPicture: Bool
    /// Only the text, on a card of one line.
    var isPlain = false
    @ViewBuilder let content: Content

    var body: some View {
        content
            .font(.system(size: 11, weight: .medium, design: .rounded))
            .lineLimit(1)
            .padding(.horizontal, isPlain ? 0 : 7)
            .frame(height: 20)
            .background { if !isPlain { Capsule().fill(isOnPicture ? AnyShapeStyle(ClipCard.surface.opacity(0.9)) : AnyShapeStyle(Color.primary.opacity(0.06))) } }
    }
}

/// What a large card shows of the item.
private struct CardContent: View {
    let model: AppModel
    let state: PanelState
    let item: ClipItem
    let content: ClipContent
    let width: CGFloat

    var body: some View {
        let clip = item.clip.clip
        if model.isMasked(item) {
            VStack(spacing: 9) {
                Image(systemName: "lock.fill").font(.system(size: 24)).foregroundStyle(Brand.warning)
                Text(verbatim: AppModel.maskedTitle(clip)).font(.system(size: 13, weight: .medium)).multilineTextAlignment(.center)
            }
            .padding(.horizontal, 14)
            .padding(.bottom, 34)
        } else {
            switch content {
            case .text(let text): if ClipRow.looksLikeCode(text) { code(text) } else { words(text, clip) }
            case .link(let url): link(url)
            case .image: picture
            case .color(let text): swatch(text)
            }
        }
    }

    /// The shorter, the larger: a number or a code can be read at a glance.
    private func words(_ text: String, _ clip: Clip) -> some View {
        // Nothing after the beginning would be seen.
        let shown = String(text.drop(while: \.isWhitespace).prefix(900)).replacingOccurrences(of: "\t", with: "   ")
        let isShort = shown.count <= 16 && !shown.contains(where: \.isNewline)
        let size: CGFloat = isShort ? 22 : (shown.count <= 60 ? 15.5 : 13.5)
        return (clip.isSnippet ? Text(SnippetTokens.highlighted(shown)) : Text(verbatim: shown))
            .font(clip.isCode ? .system(size: 28, weight: .semibold).monospacedDigit() : .system(size: size, weight: isShort ? .medium : .regular))
            .lineSpacing(isShort ? 2 : 3.5)
            .minimumScaleFactor(isShort ? 0.75 : 1)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .padding(.horizontal, 14)
            .padding(.top, 4)
            // Long text fades out above the marks.
            .mask {
                VStack(spacing: 0) {
                    Color.black
                    LinearGradient(colors: [.black, .clear], startPoint: .top, endPoint: .bottom).frame(height: 26)
                    Color.clear.frame(height: 28)
                }
            }
    }

    private func code(_ text: String) -> some View {
        Text(verbatim: String(text.prefix(1500)))
            .font(.system(size: 11.5, design: .monospaced))
            .lineSpacing(4)
            .fixedSize(horizontal: true, vertical: false)
            .padding(12)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background(Color.primary.opacity(0.045))
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            .padding(.horizontal, 10)
            .padding(.bottom, 37)
    }

    private func link(_ url: URL) -> some View {
        let picture = LinkPicture.of(item.clip, in: model), (host, path) = url.legible, address = host + path
        return VStack(alignment: .leading, spacing: 0) {
            if let picture, picture.isWide {
                LinkPictureView(picture: picture, symbolSize: 26)
                    // As high as it takes to show all of it, unless it is unusually high or low.
                    .frame(maxHeight: width / min(max(picture.ratio, 1.7), 2.2))
                    .layoutPriority(1)
            } else {
                // Fills what the words leave.
                LinkPictureView(picture: picture, symbolSize: 26)
            }
            Text(verbatim: item.clip.title ?? address)
                .font(.system(size: 13.5, weight: .semibold))
                .lineLimit(2)
                .fixedSize(horizontal: false, vertical: true)
                .layoutPriority(2)
                .padding(.horizontal, 14)
                .padding(.top, 10)
            Spacer(minLength: 3).frame(maxHeight: picture?.isWide == true ? .infinity : 3)
            // The number stands at the end of this line, and the folder and the keywords stand in place of the address.
            Text(verbatim: item.clip.title == nil || item.pinned ? " " : address)
                .font(.system(size: 11.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
                .padding(.leading, 14)
                .padding(.trailing, 50)
        }
        .padding(.bottom, 13)
    }

    private var picture: some View {
        ClipPicture(model: model, sc: item.clip, side: 700)
            .accessibilityLabel(Text("Image"))
            .overlay(alignment: .bottom) {
                if let found = model.foundInImage(item, query: state.typed) {
                    Text("In the image: \(found)")
                        .font(.system(size: 12))
                        .lineLimit(2)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 12)
                        .padding(.top, 8)
                        .padding(.bottom, 36)
                        .background(ClipCard.surface.opacity(0.92))
                }
            }
    }

    private func swatch(_ text: String) -> some View {
        let values = TextTools.color(text)
        return VStack(alignment: .leading, spacing: 3) {
            Text(verbatim: Format.colorTitle(text)).font(.system(size: 20, weight: .semibold, design: .monospaced)).minimumScaleFactor(0.6).lineLimit(1)
            if let values { Text(verbatim: text.hasPrefix("#") ? values.rgb : values.hex).font(.system(size: 12)).opacity(0.8) }
        }
        .foregroundStyle(values?.isDark ?? true ? .white : .black)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .padding(14)
        .background(Format.color(text) ?? .gray)
    }
}

private extension TextTools.ColorValues {
    /// White can be read on it.
    var isDark: Bool {
        let light: Int = 299 * red + 587 * green + 114 * blue
        return light < 150_000
    }
}

// MARK: - Small cards

/// One line, for the low row and for what hangs on the pointer while a card is dragged.
struct SmallCard<Ending: View>: View {
    let model: AppModel
    let state: PanelState
    let item: ClipItem
    @ViewBuilder let ending: Ending

    var body: some View {
        let sc = item.clip, content = ClipContent.of(sc.clip), picture = LinkPicture.of(sc, in: model, side: 200)
        HStack(spacing: 10) {
            Tile(model: model, sc: sc, content: content, picture: picture).frame(width: picture?.isWide == true ? 60 : 38, height: 38)
            VStack(alignment: .leading, spacing: 3) {
                Text(verbatim: model.isMasked(item) ? AppModel.maskedTitle(sc.clip) : model.foundInImage(item, query: state.typed) ?? model.shortTitle(item))
                    .font(.system(size: 13, weight: .medium))
                HStack(spacing: 4) {
                    Image(systemName: model.sourceSymbol(sc)).font(.system(size: 9.5))
                    if item.keywords.isEmpty {
                        Text(verbatim: model.sourceName(sc) + " · " + Format.relative(sc.orderingTs))
                        if item.pinned { Image(systemName: item.folder == nil ? "pin.fill" : "folder.fill").font(.system(size: 9)).foregroundStyle(Brand.iris) }
                    } else {
                        // As much of the rest as there is room for.
                        ViewThatFits(in: .horizontal) {
                            marked(model.sourceName(sc) + " · " + Format.relative(sc.orderingTs)).fixedSize()
                            marked(Format.relative(sc.orderingTs)).fixedSize()
                            marked(nil)
                        }
                    }
                }
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
            }
            .lineLimit(1)
            Spacer(minLength: 0)
            ending.fixedSize()
        }
        .padding(.horizontal, 10)
        .frame(maxHeight: .infinity)
    }

    private func marked(_ source: String?) -> some View {
        HStack(spacing: 5) {
            if let source { Text(verbatim: source) }
            KeywordLabels(words: item.keywords, query: state.typed, count: 1)
        }
    }
}

/// An image on its way from another device (PROTOCOL.md §6.6), in front of the others.
struct ArrivingCard: View {
    let model: AppModel
    let transfer: IncomingTransfer
    let isSmall: Bool

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: isSmall ? 13 : 17, style: .continuous)
        VStack(spacing: isSmall ? 6 : 10) {
            if !isSmall {
                Spacer(minLength: 0)
                Image(systemName: "photo").font(.system(size: 34, weight: .light)).foregroundStyle(Brand.iris)
                Spacer(minLength: 0)
            }
            HStack {
                Text("Receiving an image from \(model.deviceName(transfer.from))…").lineLimit(isSmall ? 1 : 2)
                Spacer(minLength: 6)
                if let part = transfer.fraction { Text(verbatim: part.formatted(.percent.precision(.fractionLength(0)))).monospacedDigit().foregroundStyle(.secondary) }
            }
            .font(.system(size: 12, weight: .medium))
            ProgressView(value: transfer.fraction).progressViewStyle(.linear).tint(Brand.iris)
        }
        .padding(isSmall ? 11 : 14)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Brand.iris.opacity(0.07))
        .background(ClipCard.surface)
        .clipShape(shape)
        .overlay(shape.strokeBorder(Color.primary.opacity(0.09)))
        .shadow(color: .black.opacity(0.08), radius: 4, y: 2)
        .accessibilityElement(children: .combine)
    }
}

/// Icons of apps on this Mac by the name a clip carries. Another device may have copied it: when the same app is here, its icon shows too.
@MainActor
@Observable
final class AppIcons {
    static let shared = AppIcons()
    private var places: [String: URL] = [:]
    @ObservationIgnored private var icons: [String: NSImage] = [:]

    private init() {
        for running in NSWorkspace.shared.runningApplications { if let name = running.localizedName, let url = running.bundleURL { places[name] = url } }
        Task { [weak self] in
            let found = await Task.detached(priority: .utility) { Self.installed() }.value
            self?.places.merge(found) { running, _ in running }
        }
    }

    func icon(_ name: String) -> NSImage? {
        if let known = icons[name] { return known }
        guard let url = places[name] else { return nil }
        // Safari stands in the folder as an alias, whose icon has an arrow.
        let icon = NSWorkspace.shared.icon(forFile: url.resolvingSymlinksInPath().path)
        icons[name] = icon
        return icon
    }

    /// By the name in Finder and the one of the file.
    private nonisolated static func installed() -> [String: URL] {
        let files = FileManager.default
        var out: [String: URL] = [:]
        let folders = ["/System/Applications", "/System/Applications/Utilities", "/Applications", "/Applications/Utilities"].map { URL(fileURLWithPath: $0) }
            + files.urls(for: .applicationDirectory, in: .userDomainMask)
        for folder in folders {
            for url in (try? files.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? [] where url.pathExtension == "app" {
                let shown = files.displayName(atPath: url.path)
                for name in [url.deletingPathExtension().lastPathComponent, shown.hasSuffix(".app") ? String(shown.dropLast(4)) : shown] { out[name] = url }
            }
        }
        return out
    }
}
