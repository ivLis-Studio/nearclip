import NearclipKit
import SwiftUI
#if os(macOS)
import AppKit
#else
import UIKit
#endif

// What a person can do with an item of the history (DESIGN.md §8.1, §8.2, §12.4).

extension AppModel {
    // MARK: Ways to copy

    /// A link without its tracking parameters when "Remove tracking from links" is on; nil when nothing changes.
    func cleaned(_ text: String) -> String? { settings.cleanLinks ? TextTools.cleanLink(text) : nil }

    /// A snippet as it is copied, dragged or sent: with its tokens filled in (DESIGN.md §8.5). Other clips stay as they are.
    func filled(_ clip: Clip) -> Clip {
        guard clip.isSnippet, let text = clip.text, TextTools.hasPlaceholder(text) else { return clip }
        var out = clip
        out.text = TextTools.fill(text, values: SnippetTokens.values(clipboard: node.newestText()))
        return out
    }

    /// Without the HTML and RTF it was copied with.
    func copyPlain(_ item: ClipItem) {
        guard !item.clip.isExpired(at: nowMs()), let text = filled(item.clip.clip).text else { return }
        copyHere(text)
    }

    /// Joins the texts in the order they were selected, copies the result here and sends it like a new copy.
    func copyTogether(_ items: [ClipItem]) {
        let texts = items.compactMap { filled($0.clip.clip).text }
        guard !texts.isEmpty else { return }
        let joined = texts.joined(separator: "\n")
        copyHere(joined)
        localCopy(text: joined)
        var text = String(localized: "Copied together: \(String(texts.count))")
        if texts.count < items.count { text += " · " + String(localized: "Images were left out.") }
        show(text, symbol: "checkmark.circle.fill", tone: .success)
    }

    /// Codes and hidden sensitive text are left out of a selection.
    func canSelect(_ item: ClipItem) -> Bool { !item.clip.clip.isCode && !isMasked(item) }

    // MARK: QR codes in images (DESIGN.md §9.8)

    /// The content of the largest QR code in an image.
    func qrContent(_ item: ClipItem) -> String? { item.clip.qrText.flatMap { $0.isEmpty ? nil : $0 } }

    /// The address in it, when it is nothing but one.
    func qrLink(_ item: ClipItem) -> URL? {
        qrContent(item).flatMap { GroupRules.isLink($0) ? URL(string: $0.trimmingCharacters(in: .whitespacesAndNewlines)) : nil }
    }

    /// On this device only.
    func copyQRContent(_ item: ClipItem) {
        guard let text = qrContent(item) else { return }
        copyHere(text)
        show(String(localized: "QR code content copied"), symbol: "checkmark.circle.fill", tone: .success)
    }

    // MARK: Links on other devices (PROTOCOL.md §13.2)

    /// Connected devices that open links and that this device sends to.
    var openTargets: [MemberRecord] { connectedMembers.filter { node.supportsOpen($0.id) && node.policy(for: $0.id).send } }

    func open(_ url: String, on peer: String) {
        let name = deviceName(peer)
        node.openLink(url, on: peer) { [weak self] result in
            MainActor.assumeIsolated {
                switch result {
                case .opened: self?.show(String(localized: "Opened on \(name)"), symbol: "checkmark.circle.fill", tone: .success)
                case .tap: self?.show(String(localized: "Tap the notification on \(name) to open it"), symbol: "hand.tap")
                case .refused: self?.show(String(localized: "\(name) doesn’t open links from other devices"), symbol: "exclamationmark.circle", tone: .warning)
                case .failed: self?.show(String(localized: "Couldn’t open it on \(name)"), symbol: "exclamationmark.circle", tone: .warning)
                }
            }
        }
    }

    /// Another device asks this one to open a link. The engine has checked the request already.
    func openRequested(_ request: OpenRequest) {
        guard let url = URL(string: request.url), let openLink else {
            node.answerOpen(request.id, .failed)
            return
        }
        Task {
            let opened = await openLink(url)
            node.answerOpen(request.id, opened ? .opened : .failed)
            if opened { onLinkOpened?(url, request.from) }
        }
    }

    // MARK: Phone numbers, addresses and dates (PROTOCOL.md §13.7)

    /// At most three things to do with the text of an item.
    func textActions(_ item: ClipItem) -> [ClipAction] {
        let clip = item.clip.clip
        guard !clip.isCode, !isMasked(item), let text = clip.text, case .text = ClipContent.of(clip) else { return [] }
        let today = Calendar(identifier: .gregorian).dateComponents([.year, .month, .day], from: Date())
        var found = TextTools.actions(in: text, today: today)
        if !found.contains(where: { $0.kind == .address }) {
            found += SystemAddress.find(in: text).map { TextTools.Action(kind: .address, value: $0) }
        }
        var out: [ClipAction] = []
        #if os(iOS)
        out += BankAccount.find(in: text).flatMap { account in PaymentApp.allCases.filter(\.isInstalled).map { .pay(account, with: $0) } }
        #endif
        for action in found {
            switch action.kind {
            case .url: if let url = URL(string: action.value) { out.append(.open(url)) }
            case .email: out.append(.email(action.value))
            case .address: out.append(.map(action.value))
            case .date: if let event = EventDraft(date: action.value, text: text) { out.append(.event(event)) }
            case .phone:
                #if os(macOS)
                out += openTargets.filter { ["android", "ios"].contains($0.platform) }.map { .callOn(action.value, device: $0) }
                #else
                out.append(.call(action.value))
                #endif
            }
        }
        return Array(out.prefix(3))
    }

    /// The text to show as a QR code: short enough for one, and nothing sensitive.
    func qrText(_ item: ClipItem) -> String? {
        let clip = item.clip.clip
        guard !clip.isCode, !clip.isSensitive, let text = filled(clip).text, !text.isEmpty, text.utf8.count <= 1000 else { return nil }
        return text
    }

    // MARK: Pieces (PROTOCOL.md §16.6)

    /// The lines or cells of a text. Nobody pastes the ones of a text with megabytes one by one.
    func pieces(of item: ClipItem) -> [String] {
        let clip = item.clip.clip
        guard !clip.isCode, let text = filled(clip).text, text.utf8.count <= 1_000_000 else { return [] }
        return TextKinds.pieces(text)
    }
}

/// Something to do with a phone number, an address, a link or a date in a text.
enum ClipAction: Hashable, Identifiable {
    case call(String)
    case callOn(String, device: MemberRecord)
    case email(String)
    case map(String)
    case open(URL)
    case event(EventDraft)
    #if os(iOS)
    case pay(BankAccount, with: PaymentApp)
    #endif

    var id: Self { self }

    var title: String {
        switch self {
        case .call(let number): return String(localized: "Call \(number)")
        case .callOn(_, let device): return String(localized: "Call with \(device.name)")
        case .email(let address): return String(localized: "Email \(address)")
        case .map: return String(localized: "Open in Maps")
        case .open(let url): return String(localized: "Open \(url.host() ?? url.absoluteString)")
        case .event(let event): return String(localized: "Add to calendar · \(event.when)")
        #if os(iOS)
        case .pay(_, let app): return String(localized: "Send money with \(app.name)")
        #endif
        }
    }

    /// Under the title.
    var detail: String? {
        #if os(iOS)
        if case .pay(let account, _) = self { return account.bankName + " " + account.number }
        #endif
        return nil
    }

    var symbol: String {
        switch self {
        case .call, .callOn: return "phone"
        case .email: return "envelope"
        case .map: return "map"
        case .open: return "safari"
        case .event: return "calendar.badge.plus"
        #if os(iOS)
        case .pay: return "wonsign.circle"
        #endif
        }
    }

    /// What this device opens for it; nil for a call on another device, a calendar event and a payment.
    var url: URL? {
        switch self {
        case .call(let number): return URL(string: "tel:" + number)
        case .email(let address): return URL(string: "mailto:" + address)
        case .map(let address):
            var c = URLComponents(string: "maps://")
            c?.queryItems = [URLQueryItem(name: "q", value: address)]
            return c?.url
        case .open(let url): return url
        case .callOn, .event: return nil
        #if os(iOS)
        case .pay: return nil
        #endif
        }
    }
}

/// A calendar event made from a date in a text; the user saves it (DESIGN.md §8.1).
struct EventDraft: Hashable, Identifiable {
    var title: String
    var start: Date
    var end: Date
    var allDay: Bool
    var id: Self { self }

    /// `date`: "2026-12-31" or "2026-12-31T15:30".
    init?(date: String, text: String) {
        let parts = date.split(whereSeparator: { "-T:".contains($0) }).compactMap { Int($0) }
        guard parts.count == 3 || parts.count == 5 else { return nil }
        allDay = parts.count == 3
        let calendar = Calendar(identifier: .gregorian)
        let day = DateComponents(year: parts[0], month: parts[1], day: parts[2], hour: allDay ? 0 : parts[3], minute: allDay ? 0 : parts[4])
        guard let start = calendar.date(from: day),
              let end = calendar.date(byAdding: allDay ? .day : .hour, value: 1, to: start) else { return nil }
        self.start = start
        self.end = end
        let line = text.split(whereSeparator: \.isNewline).first { !$0.allSatisfy(\.isWhitespace) } ?? ""
        title = String(line.trimmingCharacters(in: .whitespaces).prefix(80))
    }

    var when: String { start.formatted(date: .abbreviated, time: allDay ? .omitted : .shortened) }
}

/// Addresses in other formats than PROTOCOL.md §13.7 knows, as the system recognizes them.
private enum SystemAddress {
    private static let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.address.rawValue)

    static func find(in text: String) -> [String] {
        guard text.utf8.count <= 10_000, let detector else { return [] }
        let matches = detector.matches(in: text, range: NSRange(text.startIndex..., in: text))
        return matches.prefix(1).compactMap { Range($0.range, in: text).map { String(text[$0]) } }
    }
}

/// What a surface does itself when something is chosen from the menu of an item.
struct ClipMenuActions {
    var copy: (ClipItem) -> Void
    /// Pastes the item into the app in front; nil where Nearclip cannot do that (DESIGN.md §10.5). The first entry of the menu is what the user
    /// does with an item as a rule.
    var paste: ((ClipItem) -> Void)?
    var pastesAsRule: () -> Bool = { false }
    /// Runs another way to copy an item (plain text, a clean link, a color) and then behaves as after choosing it.
    var copyOther: (ClipItem, @escaping () -> Void) -> Void
    var edit: (ClipItem) -> Void
    var showQR: (ClipItem) -> Void
    var select: (ClipItem) -> Void
    var open: (URL) -> Void
    var addEvent: (EventDraft) -> Void
    var viewLarge: (ClipItem) -> Void
    /// Asks for the name of a new folder for these items.
    var newFolder: ([ClipItem]) -> Void
    var editKeywords: (ClipItem) -> Void
    /// Shows an item where it stands in the whole history. nil while nothing hides the rest of it (DESIGN.md §11.7).
    var showAround: () -> ((ClipItem) -> Void)?
    /// Starts "Paste in order" with the lines or cells of a text (DESIGN.md §11.8); nil on phones.
    var split: ((ClipItem) -> Void)?
}

/// The menu of an item, in one order on every device (DESIGN.md §12.4): first what is used often, and the rest under "More". A view of its own, so that
/// the text is only looked through when the menu opens.
struct ClipMenu<Own: View>: View {
    let model: AppModel
    let item: ClipItem
    let actions: ClipMenuActions
    /// What only this system has: sharing on a phone, the shortcut of a pinned item on a Mac.
    @ViewBuilder let own: Own

    var body: some View {
        let clip = item.clip.clip
        let content = ClipContent.of(clip)
        let masked = model.isMasked(item)
        let pastesAsRule = actions.pastesAsRule()
        if pastesAsRule { pasteButton }
        Button("Copy", systemImage: "doc.on.doc") { actions.copy(item) }
        if !pastesAsRule { pasteButton }
        #if os(iOS)
        viewLarger
        #endif
        if clip.isSensitive {
            Button(masked ? "Show" : "Hide", systemImage: masked ? "eye" : "eye.slash") { model.setRevealed(item, masked) }
        }
        if clip.isSnippet {
            Button("Edit", systemImage: "pencil") { actions.edit(item) }
        }
        if clip.isImage {
            Button("Copy text", systemImage: "text.viewfinder") { model.copyText(from: item) }
            QRActions(model: model, item: item, open: actions.open)
        }
        forContent(content)
        SendClipMenu(model: model, item: item)
        RetryClipMenu(item: item, model: model)
        if clip.isPinnable {
            Button(item.pinned ? "Unpin" : "Pin", systemImage: item.pinned ? "pin.slash" : "pin") { model.togglePin(item) }
        }
        #if os(iOS)
        if !masked { own }
        #endif
        more(content, masked)
        Divider()
        Button("Delete from All Devices", systemImage: "trash", role: .destructive) { model.deleteWithUndo([item]) }
    }

    @ViewBuilder
    private var pasteButton: some View {
        if let paste = actions.paste { Button("Paste right away", systemImage: "text.insert") { paste(item) } }
    }

    private var viewLarger: some View {
        Button("View larger", systemImage: "arrow.up.left.and.arrow.down.right") { actions.viewLarge(item) }
    }

    /// What one does with a color, a link, or something in a text.
    @ViewBuilder
    private func forContent(_ content: ClipContent) -> some View {
        if case .color(let text) = content, let color = TextTools.color(text) {
            Menu("Copy as", systemImage: "paintpalette") {
                ForEach([color.hex, color.rgb, color.hsl], id: \.self) { value in
                    Button { actions.copyOther(item) { model.copyHere(value) } } label: { Text(verbatim: value) }
                }
            }
        }
        if case .link(let url) = content {
            Button("Open Link", systemImage: "safari") { actions.open(url) }
            let targets = model.openTargets
            if !targets.isEmpty {
                Menu("Open on…", systemImage: "arrow.up.forward.app") {
                    ForEach(targets) { device in
                        Button(device.name) { model.open(url.absoluteString, on: device.id) }
                    }
                }
            }
        }
        ForEach(model.textActions(item)) { action in
            Button { perform(action) } label: {
                Label { Text(verbatim: action.title) } icon: { Image(systemName: action.symbol) }
                if let detail = action.detail { Text(verbatim: detail) }
            }
        }
    }

    // MARK: More

    @ViewBuilder
    private func more(_ content: ClipContent, _ masked: Bool) -> some View {
        let clip = item.clip.clip
        let clean = cleanLink(content), showAround = actions.showAround(), copies = model.recentCopies(of: item)
        #if os(macOS)
        let isEmpty = false
        #else
        let isEmpty = !item.clip.hasFormats && clean == nil && model.qrText(item) == nil && !clip.isPinnable && !model.canSelect(item) && showAround == nil && copies.isEmpty
        #endif
        if !isEmpty {
            Menu("More", systemImage: "ellipsis.circle") {
                #if os(macOS)
                viewLarger
                #endif
                if item.clip.hasFormats {
                    Button("Copy as plain text", systemImage: "textformat") { actions.copyOther(item) { model.copyPlain(item) } }
                }
                if let clean {
                    Button("Copy without tracking", systemImage: "link") { actions.copyOther(item) { model.copyHere(clean) } }
                }
                if model.qrText(item) != nil {
                    Button("Show QR code", systemImage: "qrcode") { actions.showQR(item) }
                }
                if item.pinned { FolderMenu(model: model, items: [item], newFolder: actions.newFolder) }
                if clip.isPinnable {
                    Button(item.keywords.isEmpty ? "Add keywords…" : "Edit keywords…", systemImage: "tag") { actions.editKeywords(item) }
                }
                #if os(macOS)
                own
                #endif
                if model.canSelect(item) {
                    Button("Select", systemImage: "checkmark.circle") { actions.select(item) }
                }
                let pieces = actions.split == nil || masked ? 0 : model.pieces(of: item).count
                if pieces > 1, let split = actions.split {
                    Button("Split and paste in order (\(pieces.formatted()))", systemImage: "list.number") { split(item) }
                }
                if let showAround {
                    Button("Show what was copied around it", systemImage: "clock.arrow.circlepath") { showAround(item) }
                }
                if !copies.isEmpty {
                    Divider()
                    Button("Take back from all devices", systemImage: "arrow.uturn.backward", role: .destructive) { model.takeBack(item) }
                }
            }
            .accessibilityIdentifier("item.more")
        }
    }

    private func cleanLink(_ content: ClipContent) -> String? { if case .link = content { return item.clip.clip.text.flatMap(TextTools.cleanLink) } else { return nil } }

    private func perform(_ action: ClipAction) {
        switch action {
        case .callOn(let number, let device): model.open("tel:" + number, on: device.id)
        case .event(let event): actions.addEvent(event)
        #if os(iOS)
        case .pay(let account, let app): model.pay(account, with: app)
        #endif
        default: if let url = action.url { actions.open(url) }
        }
    }
}

/// A text or link as a QR code, for a phone without Nearclip (DESIGN.md §8.1).
struct ClipQRCode: View {
    let text: String
    var size: CGFloat = 260
    @State private var code: CGImage?

    var body: some View {
        VStack(spacing: 14) {
            RoundedRectangle(cornerRadius: size * 0.05, style: .continuous)
                .fill(.white)
                .frame(width: size, height: size)
                .overlay {
                    if let code {
                        Image(decorative: code, scale: 1)
                            .interpolation(.none)
                            .resizable()
                            .scaledToFit()
                            .padding(size * 0.06)
                    }
                }
                .overlay(RoundedRectangle(cornerRadius: size * 0.05, style: .continuous).strokeBorder(Color.black.opacity(0.08)))
                .accessibilityElement()
                .accessibilityLabel(Text("Show QR code"))
            Text("Scan it with any phone’s camera. Nearclip isn’t needed there.")
                .font(.callout)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
            Text(verbatim: Format.line(text))
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .frame(maxWidth: size + 40)
        // Made once. Less error correction makes a long text easier to scan.
        .onAppear { code = QRCode.cgImage(text, level: text.utf8.count > 400 ? "L" : "M", dark: .black) }
    }
}

/// Tokens in snippets (PROTOCOL.md §13.7).
enum SnippetTokens {
    struct Token: Identifiable {
        let id: String
        let label: LocalizedStringKey
        var text: String { "{" + id + "}" }
    }

    static let all = [Token(id: "date", label: "Date"), Token(id: "time", label: "Time"),
                      Token(id: "weekday", label: "Weekday"), Token(id: "clipboard", label: "Last copied text")]

    static func values(clipboard: String?, now: Date = Date()) -> [String: String] {
        let date = DateFormatter(), time = DateFormatter(), weekday = DateFormatter()
        date.dateStyle = .medium
        time.timeStyle = .short
        weekday.setLocalizedDateFormatFromTemplate("EEEE")
        return ["date": date.string(from: now), "time": time.string(from: now), "weekday": weekday.string(from: now), "clipboard": clipboard ?? ""]
    }

    /// The text with its tokens in the accent color; doubled braces are not a token.
    static func highlighted(_ text: String) -> AttributedString {
        var out = AttributedString()
        var rest = text[...]
        while let m = rest.firstMatch(of: #/\{\{(?:date|time|weekday|clipboard)\}\}|\{(date|time|weekday|clipboard)\}/#) {
            out += AttributedString(rest[..<m.range.lowerBound])
            var token = AttributedString(m.output.0)
            if m.output.1 != nil { token.foregroundColor = Brand.iris }
            out += token
            rest = rest[m.range.upperBound...]
        }
        return out + AttributedString(rest)
    }

    /// Types into the text view being edited, at its cursor. False when none is.
    @MainActor
    static func insert(_ text: String) -> Bool {
        #if os(macOS)
        guard let view = NSApp.keyWindow?.firstResponder as? NSTextView, view.isEditable else { return false }
        view.insertText(text, replacementRange: view.selectedRange())
        #else
        guard let view = UIResponder.focused as? UITextView else { return false }
        view.insertText(text)
        #endif
        return true
    }
}

#if os(iOS)
private extension UIResponder {
    private static weak var found: UIResponder?

    static var focused: UIResponder? {
        found = nil
        UIApplication.shared.sendAction(#selector(reportFocus), to: nil, from: nil, for: nil)
        return found
    }

    @objc func reportFocus() { UIResponder.found = self }
}
#endif

/// "Fill in when copying" under the snippet text: each button types its token at the cursor (DESIGN.md §8.5).
struct SnippetTokenRow: View {
    @Binding var text: String

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Fill in when copying")
                .font(.caption)
                .foregroundStyle(.secondary)
            WrappingRow(spacing: 6) {
                ForEach(SnippetTokens.all) { token in
                    Button(token.label) {
                        if !SnippetTokens.insert(token.text) { text += token.text }
                    }
                    .accessibilityIdentifier("snippet.insert." + token.id)
                }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
        }
    }
}

/// Places its views side by side and starts a new line when one no longer fits.
struct WrappingRow: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let frames = arrange(subviews, width: proposal.width ?? .infinity)
        return CGSize(width: frames.map(\.maxX).max() ?? 0, height: frames.map(\.maxY).max() ?? 0)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        for (view, frame) in zip(subviews, arrange(subviews, width: bounds.width)) {
            view.place(at: CGPoint(x: bounds.minX + frame.minX, y: bounds.minY + frame.minY), proposal: ProposedViewSize(frame.size))
        }
    }

    private func arrange(_ subviews: Subviews, width: CGFloat) -> [CGRect] {
        var x: CGFloat = 0, y: CGFloat = 0, line: CGFloat = 0
        return subviews.map { view in
            var size = view.sizeThatFits(.unspecified)
            // Too long for a line of its own: in several lines.
            if size.width > width { size = view.sizeThatFits(ProposedViewSize(width: width, height: nil)) }
            if x > 0, x + size.width > width {
                x = 0
                y += line + spacing
                line = 0
            }
            defer {
                x += size.width + spacing
                line = max(line, size.height)
            }
            return CGRect(origin: CGPoint(x: x, y: y), size: size)
        }
    }
}
