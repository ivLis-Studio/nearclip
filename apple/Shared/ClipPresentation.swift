import Foundation
import ImageIO
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

enum HistoryFilter: String, CaseIterable, Identifiable {
    case all, text, links, images, pinned
    var id: String { rawValue }

    var title: LocalizedStringKey {
        switch self {
        case .all: return "All"
        case .text: return "Text"
        case .links: return "Links"
        case .images: return "Images"
        case .pinned: return "Pinned"
        }
    }

    var symbol: String {
        switch self {
        case .all: return "square.stack"
        case .text: return "text.alignleft"
        case .links: return "link"
        case .images: return "photo"
        case .pinned: return "pin"
        }
    }
}

/// What a clip looks like to a person.
enum ClipContent: Equatable {
    case text(String)
    case link(URL)
    case color(String)
    case image

    static func of(_ clip: Clip) -> ClipContent {
        guard clip.isText, let raw = clip.text else { return .image }
        // No link and no color is this long, and some texts have megabytes.
        guard raw.utf8.count <= 10_000 else { return .text(raw) }
        let t = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if let first = t.first, "#rRhH".contains(first), t.utf8.count <= 80, TextTools.color(t) != nil { return .color(t) }
        if t.count < 2048, !t.contains(where: { $0.isWhitespace }), let url = Self.link(t) { return .link(url) }
        return .text(raw)
    }

    private static let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue)

    private static func link(_ s: String) -> URL? {
        if let u = URL(string: s), let scheme = u.scheme?.lowercased(), ["http", "https"].contains(scheme), u.host != nil { return u }
        let ns = s as NSString
        guard let m = detector?.firstMatch(in: s, range: NSRange(location: 0, length: ns.length)),
              m.range.length == ns.length, let u = m.url, u.scheme?.hasPrefix("http") == true else { return nil }
        return u
    }

    var isLink: Bool { if case .link = self { return true } else { return false } }
}

extension URL {
    /// "ko.wikipedia.org" and "/wiki/대한민국", as a row or a card shows a link (DESIGN.md §10.3).
    var legible: (host: String, path: String) {
        let path = path()
        return (host() ?? absoluteString, path.count > 1 ? LinkTitles.legible(path) : "")
    }
}

struct ClipItem: Identifiable, Hashable {
    var clip: StoredClip
    /// Every history entry with the same content (newest first); deleting the item deletes them all.
    var ids: [String]
    var pinned: Bool
    /// The folder of the pinned item (PROTOCOL.md §14.3).
    var folder: String?
    /// Words the search finds it by (PROTOCOL.md §15.2): the ones of the copy where they were changed last.
    var keywords: [String] = []
    var receipts: [String: StoredClip] = [:]
    var id: String { clip.id }
}

struct ClipReceiptLabels: View {
    let item: ClipItem
    let model: AppModel

    var body: some View {
        ForEach(item.receipts.keys.sorted(), id: \.self) { peer in
            if let sc = item.receipts[peer] {
                Text(verbatim: model.receiptStatus(sc, peer: peer))
                    .font(.caption)
                    .foregroundStyle(sc.delivered == true ? Brand.online : (sc.refused != nil ? Brand.warning : .secondary))
                    .lineLimit(2)
            }
        }
    }
}

struct RetryClipMenu: View {
    let item: ClipItem
    let model: AppModel

    var body: some View {
        ForEach(item.receipts.keys.sorted(), id: \.self) { peer in
            if let sc = item.receipts[peer], model.canRetryClip(sc, peer: peer) {
                Button("Retry to \(model.deviceName(peer))", systemImage: "arrow.clockwise") { model.retryClip(sc) }
            }
        }
    }
}

struct PairHistoryToggle: View {
    @Binding var includeHistory: Bool

    var body: some View {
        Toggle(isOn: $includeHistory) {
            VStack(alignment: .leading, spacing: 3) {
                Text("Bring the whole history along")
                Text("Without it, this device only gets what you copy from now on.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .accessibilityIdentifier("pair.importHistory")
    }
}

struct PairLinkOptions: View {
    let model: AppModel
    let link: String
    let name: String
    @State private var includeHistory = false

    var body: some View {
        Text("Pair with \(name.isEmpty ? String(localized: "Another device") : name)")
            .font(.headline)
        PairHistoryToggle(includeHistory: $includeHistory)
        Button("Pair") {
            if !model.join(link: link, includeHistory: includeHistory) { model.joinState = .failed("bad_uri") }
        }
        .buttonStyle(.borderedProminent)
        .accessibilityIdentifier("pair.confirmLink")
        Button("Cancel") { model.dismissPairing() }
    }
}

enum Brand {
    static let iris = Color("Iris")
    static let online = Color(red: 0x2F / 255, green: 0xBF / 255, blue: 0x71 / 255)
    static let warning = Color(red: 0xF5 / 255, green: 0xA5 / 255, blue: 0x24 / 255)
    /// The iris of light mode in both appearances: white text can be read on it, but not on the lighter one of dark mode.
    static let irisFill = Color(red: 0x4C / 255, green: 0x5B / 255, blue: 0xF5 / 255)
}

// MARK: - 1.4 (DESIGN.md §7)

/// The small "Snippet" tag on snippet rows.
struct SnippetTag: View {
    var body: some View {
        Text("Snippet")
            .font(.system(size: 10, weight: .semibold))
            .foregroundStyle(Brand.iris)
            .lineLimit(1)
            .fixedSize()
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(Capsule().fill(Brand.iris.opacity(0.14)))
    }
}

/// "New snippet" and Edit: text saved in the app, pinned on every device (PROTOCOL.md §12.4).
struct SnippetEditor: View {
    let model: AppModel
    /// The snippet being edited; nil for a new one.
    var editing: ClipItem?
    var onClose: () -> Void
    @State private var text = ""
    /// Empty for none. `newFolder` is a name that is still being typed.
    @State private var folder = ""
    @State private var newFolder: String?
    /// With commas between them.
    @State private var keywords = ""
    @FocusState private var focused: Bool
    @FocusState private var naming: Bool

    var body: some View {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        VStack(alignment: .leading, spacing: 12) {
            Text(editing == nil ? "New snippet" : "Edit")
                .font(.headline)
            ZStack(alignment: .topLeading) {
                TextEditor(text: $text)
                    .font(.body)
                    .scrollContentBackground(.hidden)
                    #if os(macOS)
                    // With a mouse, macOS 27 draws a bar as high as the field although there is nothing to scroll.
                    .scrollIndicators(.never)
                    #endif
                    .focused($focused)
                    .accessibilityIdentifier("snippet.text")
                if text.isEmpty {
                    Text("An address, a reply you send often…")
                        .font(.body)
                        .foregroundStyle(.tertiary)
                        .padding(.top, 8)
                        .padding(.leading, 5)
                        .allowsHitTesting(false)
                }
            }
            .padding(6)
            .background(RoundedRectangle(cornerRadius: 10, style: .continuous).fill(Color.primary.opacity(0.05)))
            SnippetTokenRow(text: $text)
            folderRow
            HStack(spacing: 8) {
                Label("Keywords", systemImage: "tag").foregroundStyle(.secondary).fixedSize()
                Spacer(minLength: 8)
                TextField("Keywords", text: $keywords, prompt: Text("Separate them with commas"))
                    .multilineTextAlignment(.trailing)
                    .accessibilityIdentifier("snippet.keywords")
            }
            .font(.callout)
            HStack {
                Spacer()
                Button("Cancel", action: onClose)
                    .keyboardShortcut(.cancelAction)
                Button("Save") {
                    let folder = newFolder ?? folder, keywords = KeywordDraft.split(keywords)
                    let saved = editing.map { model.editSnippet($0, text: trimmed, folder: folder, keywords: keywords) }
                        ?? model.saveSnippet(trimmed, folder: folder, keywords: keywords)
                    if saved { onClose() }
                }
                .buttonStyle(.borderedProminent)
                .tint(Brand.iris)
                .disabled(trimmed.isEmpty)
                .accessibilityIdentifier("snippet.save")
            }
        }
        .padding(16)
        .onAppear {
            text = editing?.clip.clip.text ?? ""
            folder = editing?.folder ?? ""
            keywords = KeywordDraft.joined(editing?.keywords ?? [])
            focused = true
        }
    }

    /// "Folder" with the choices of the item menu; a new one is named in place (DESIGN.md §9.5).
    private var folderRow: some View {
        HStack(spacing: 8) {
            Label("Folder", systemImage: "folder").foregroundStyle(.secondary)
            Spacer(minLength: 8)
            if newFolder != nil {
                TextField("Folder name", text: Binding(get: { newFolder ?? "" }, set: { newFolder = $0 }))
                    .multilineTextAlignment(.trailing)
                    .focused($naming)
                    .accessibilityIdentifier("snippet.folderName")
                Button { newFolder = nil } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                    .buttonStyle(.plain)
                    .accessibilityLabel(Text("Cancel"))
            } else {
                Menu {
                    FolderChoices(names: folder.isEmpty || model.folders.contains(folder) ? model.folders : model.folders + [folder], chosen: folder) { folder = $0 }
                    Divider()
                    Button("New folder…", systemImage: "folder.badge.plus") {
                        newFolder = ""
                        naming = true
                    }
                } label: {
                    if folder.isEmpty { Text("No folder") } else { Text(verbatim: folder).lineLimit(1) }
                }
                .fixedSize()
                .accessibilityIdentifier("snippet.folder")
            }
        }
        .font(.callout)
    }
}

/// What a locked surface shows (DESIGN.md §7.3).
struct LockedView: View {
    let model: AppModel
    /// Side by side, where there is no room for one below the other.
    var isLow = false

    var body: some View {
        let layout = isLow ? AnyLayout(HStackLayout(spacing: 14)) : AnyLayout(VStackLayout(spacing: 14)), side: CGFloat = isLow ? 44 : 64
        layout {
            Image("BrandMark")
                .resizable()
                .frame(width: side, height: side)
                .clipShape(RoundedRectangle(cornerRadius: side * 0.23, style: .continuous))
                .accessibilityHidden(true)
            Text("Nearclip is locked")
                .font(.headline)
            if model.unlocking {
                ProgressView().controlSize(.small)
            } else {
                Button("Unlock") { model.unlock() }
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.iris)
                    .accessibilityIdentifier("lock.unlock")
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("lock.screen")
    }
}

/// Shows its content only while App lock is open.
struct LockGate<Content: View>: View {
    let model: AppModel
    @ViewBuilder let content: Content

    var body: some View {
        if model.locked { LockedView(model: model) } else { content }
    }
}

/// What was dropped on the history (DESIGN.md §7.1).
enum Dropped {
    case text(String)
    case image(Data, mime: String, width: Int, height: Int)
    case files([URL])

    /// The first usable kind: files, then an image, then text. Files that only come as data (iOS) are copied to a
    /// temporary folder.
    static func load(_ providers: [NSItemProvider]) async -> Dropped? {
        var files: [URL] = []
        for p in providers where p.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) {
            if let url = await fileURL(p) { files.append(url) }
        }
        if !files.isEmpty { return .files(files) }
        for p in providers where p.hasItemConformingToTypeIdentifier(UTType.image.identifier) {
            if let image = await image(p) { return image }
        }
        for p in providers where p.canLoadObject(ofClass: String.self) || p.canLoadObject(ofClass: URL.self) {
            if let s = await text(p), !s.isEmpty { return .text(s) }
        }
        #if os(iOS)
        for p in providers {
            if let url = await copyFile(p) { files.append(url) }
        }
        if !files.isEmpty { return .files(files) }
        #endif
        return nil
    }

    /// Where dropped data is copied before it is sent; removed once queued.
    static let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-drop", isDirectory: true)

    private static func fileURL(_ p: NSItemProvider) async -> URL? {
        await withCheckedContinuation { c in
            _ = p.loadObject(ofClass: URL.self) { url, _ in c.resume(returning: url?.isFileURL == true ? url : nil) }
        }
    }

    private static func text(_ p: NSItemProvider) async -> String? {
        if p.canLoadObject(ofClass: String.self) {
            return await withCheckedContinuation { c in
                _ = p.loadObject(ofClass: String.self) { s, _ in c.resume(returning: s) }
            }
        }
        return await withCheckedContinuation { c in
            _ = p.loadObject(ofClass: URL.self) { url, _ in c.resume(returning: url?.absoluteString) }
        }
    }

    private static func image(_ p: NSItemProvider) async -> Dropped? {
        let preferred = [UTType.png, .jpeg].first { p.hasItemConformingToTypeIdentifier($0.identifier) }
        let data: Data? = await withCheckedContinuation { c in
            _ = p.loadDataRepresentation(forTypeIdentifier: (preferred ?? .image).identifier) { data, _ in c.resume(returning: data) }
        }
        guard let data, let source = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        if let preferred { return .image(data, mime: preferred == .jpeg ? "image/jpeg" : "image/png", width: image.width, height: image.height) }
        // TIFF, HEIC and the like go as PNG.
        let out = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(out, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else { return nil }
        return .image(out as Data, mime: "image/png", width: image.width, height: image.height)
    }

    #if os(iOS)
    private static func copyFile(_ p: NSItemProvider) async -> URL? {
        guard let type = p.registeredTypeIdentifiers.first else { return nil }
        return await withCheckedContinuation { c in
            _ = p.loadFileRepresentation(forTypeIdentifier: type) { url, _ in
                guard let url else { c.resume(returning: nil); return }
                let folder = scratch.appendingPathComponent(UUID().uuidString, isDirectory: true)
                let destination = folder.appendingPathComponent(url.lastPathComponent)
                do {
                    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                    try FileManager.default.copyItem(at: url, to: destination)
                    c.resume(returning: destination)
                } catch {
                    c.resume(returning: nil)
                }
            }
        }
    }
    #endif
}

/// Shown while something is dragged over the history.
struct DropOverlay: View {
    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        shape.fill(Brand.iris.opacity(0.1))
            .overlay(shape.strokeBorder(Brand.iris, style: StrokeStyle(lineWidth: 2, dash: [7, 5])))
            .overlay(
                Label("Drop to send to your devices", systemImage: "arrow.down.doc")
                    .font(.headline)
                    .foregroundStyle(Brand.iris)
                    .padding()
            )
            .padding(8)
            .allowsHitTesting(false)
    }
}

/// "Deleted in 7 min" under a sensitive item, kept current (PROTOCOL.md §12.6).
struct SensitiveCountdown: View {
    let clip: StoredClip
    var font: Font = .caption

    var body: some View {
        TimelineView(.periodic(from: .now, by: 10)) { context in
            if let text = AppModel.deletionText(clip, now: Int64(context.date.timeIntervalSince1970 * 1000)) {
                Label {
                    Text(verbatim: text)
                } icon: {
                    Image(systemName: "timer")
                }
                .font(font)
                .foregroundStyle(Brand.warning)
                .lineLimit(1)
            }
        }
    }
}

/// "Reconnect needed" with why and "Pair again" (DESIGN.md §7.2).
struct RepairNote: View {
    let model: AppModel
    let member: MemberRecord
    var pairAgain: () -> Void

    var body: some View {
        if let detail = model.repairDetail(member.id) {
            VStack(alignment: .leading, spacing: 4) {
                Label("Reconnect needed", systemImage: "exclamationmark.triangle.fill")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(Brand.warning)
                Text(verbatim: detail)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Button("Pair again", action: pairAgain)
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .accessibilityIdentifier("device.pairAgain")
            }
            .padding(.vertical, 2)
        }
    }
}

struct LockAfterPicker: View {
    let model: AppModel

    var body: some View {
        Picker("Lock after", selection: Binding(get: { model.settings.lockAfter }, set: { model.settings.lockAfter = $0 })) {
            Text("Immediately").tag(0)
            Text("1 minute").tag(60)
            Text("5 minutes").tag(300)
            Text("15 minutes").tag(900)
            Text("1 hour").tag(3600)
        }
        .accessibilityIdentifier("settings.lockAfter")
    }
}

struct RetentionPicker: View {
    let model: AppModel
    let isForImages: Bool

    var body: some View {
        Picker(isForImages ? "Keep images for" : "Keep text and links for", selection: Binding {
            isForImages ? model.settings.retentionImages : model.settings.retentionText
        } set: { days in
            if isForImages { model.setRetention(images: days) } else { model.setRetention(text: days) }
        }) {
            Text("1 day").tag(1)
            Text("7 days").tag(7)
            Text("30 days").tag(30)
            Text("Forever").tag(0)
        }
        .accessibilityIdentifier(isForImages ? "settings.retentionImages" : "settings.retentionText")
    }
}

/// "For 15 minutes", "For 1 hour", "Until I turn it back on" (DESIGN.md §8.4).
struct PauseChoices: View {
    let model: AppModel

    var body: some View {
        Button("For 15 minutes") { model.setPaused(true, for: 15 * 60) }
        Button("For 1 hour") { model.setPaused(true, for: 60 * 60) }
        Button("Until I turn it back on") { model.setPaused(true) }
    }
}

/// "Pixel 9 replaced your clipboard" with Undo, on top of the history for two minutes (DESIGN.md §8.3).
struct ReplacedNote: View {
    let model: AppModel
    var undo: () -> Void

    var body: some View {
        if let replaced = model.replaced {
            HStack(spacing: 8) {
                Image(systemName: "arrow.uturn.backward.circle.fill").foregroundStyle(Brand.iris)
                Text("\(replaced.device) replaced your clipboard")
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 4)
                Button(action: undo) { Text("Undo").fontWeight(.semibold) }
                    .buttonStyle(.borderless)
                    .tint(Brand.iris)
                    .accessibilityIdentifier("clipboard.undo")
            }
            .accessibilityElement(children: .contain)
        }
    }
}

/// "Storage": received files and images in history on this device, and deleting all received files (§12.9).
struct StorageSection: View {
    let model: AppModel
    @State private var confirmDelete = false

    var body: some View {
        let usage = model.storage
        Section {
            LabeledContent("Received files") {
                Text(verbatim: usage.map { Self.files($0.files, $0.fileBytes) } ?? "—")
            }
            LabeledContent("Images in history") {
                Text(verbatim: usage.map { String(localized: "\($0.images) · \(Self.size($0.imageBytes))") } ?? "—")
            }
            Button("Delete received files…", role: .destructive) { confirmDelete = true }
                .disabled((usage?.files ?? 0) == 0)
                .accessibilityIdentifier("storage.deleteFiles")
                .alert("Delete all received files from this device? Other devices keep theirs.", isPresented: $confirmDelete) {
                    Button("Delete", role: .destructive) { model.deleteAllReceivedFiles() }
                    Button("Cancel", role: .cancel) {}
                }
        } header: {
            Text("Storage")
        }
        .onAppear { model.refreshStorage() }
        .onChange(of: model.fileTransfers.count) { _, _ in model.refreshStorage() }
        .onChange(of: model.history.count) { _, _ in model.refreshStorage() }
    }

    static func size(_ bytes: Int64) -> String {
        let f = ByteCountFormatter()
        f.countStyle = .file
        f.allowsNonnumericFormatting = false
        return f.string(fromByteCount: bytes)
    }

    static func files(_ n: Int, _ bytes: Int64) -> String {
        n == 1 ? String(localized: "1 file · \(size(bytes))") : String(localized: "\(n) files · \(size(bytes))")
    }
}

enum DeviceStyle {
    static func symbol(platform: String, model: String?) -> String {
        switch platform {
        case "mac":
            if let m = model, m.hasPrefix("MacBook") { return "laptopcomputer" }
            return model == nil ? "laptopcomputer" : "desktopcomputer"
        case "win": return "pc"
        case "android": return "smartphone"
        case "ios": return (model ?? "").hasPrefix("iPad") ? "ipad" : "iphone"
        default: return "terminal"
        }
    }

    static func platformName(_ platform: String, model: String?) -> String {
        switch platform {
        case "mac": return "Mac"
        case "win": return "Windows PC"
        case "android": return "Android"
        case "ios": return (model ?? "").hasPrefix("iPad") ? "iPad" : "iPhone"
        default: return "Nearclip CLI"
        }
    }
}

enum Format {
    static func relative(_ ms: Int64, now: Date = Date()) -> String {
        let date = Date(timeIntervalSince1970: TimeInterval(ms) / 1000)
        let delta = now.timeIntervalSince(date)
        if delta < 45 { return String(localized: "Just now") }
        let f = RelativeDateTimeFormatter()
        f.unitsStyle = .short
        f.dateTimeStyle = .named
        return f.localizedString(for: date, relativeTo: now)
    }

    static func lastSeen(_ ms: Int64?) -> String {
        guard let ms, ms > 0 else { return String(localized: "Not nearby") }
        return String(localized: "Last seen \(relative(ms))")
    }

    static func daySection(_ ms: Int64, now: Date = Date()) -> String {
        let date = Date(timeIntervalSince1970: TimeInterval(ms) / 1000)
        let cal = Calendar.current
        if cal.isDateInToday(date) { return String(localized: "Today") }
        if cal.isDateInYesterday(date) { return String(localized: "Yesterday") }
        if let days = cal.dateComponents([.day], from: cal.startOfDay(for: date), to: cal.startOfDay(for: now)).day, days < 7 {
            return date.formatted(.dateTime.weekday(.wide))
        }
        return date.formatted(date: .abbreviated, time: .omitted)
    }

    static func bytes(_ n: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }

    /// First lines of a text, whitespace-trimmed, for a two-line preview.
    static func preview(_ text: String, maxLines: Int = 3) -> String {
        // Nothing after the beginning would be shown.
        let lines = text.drop(while: \.isWhitespace).prefix(2_000).split(omittingEmptySubsequences: true, whereSeparator: \.isNewline)
            .prefix(maxLines)
            // Between the cells of a table: a tab can end up without any width.
            .map { $0.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: "\t", with: "   ") }
        let joined = lines.joined(separator: "\n")
        return joined.count > 400 ? String(joined.prefix(400)) + "…" : joined
    }

    /// A text in one line, and the address of a link with its letters (DESIGN.md §10.3).
    static func line(_ text: String) -> String { preview(GroupRules.isLink(text) ? LinkTitles.legible(text) : text, maxLines: 1) }

    /// The swatch of a color text: a hex code, `rgb()` or `hsl()` (PROTOCOL.md §13.7).
    static func color(_ text: String) -> Color? {
        TextTools.color(text).map {
            Color(.sRGB, red: Double($0.red) / 255, green: Double($0.green) / 255, blue: Double($0.blue) / 255, opacity: Double($0.alpha) / 255)
        }
    }

    /// How a color text is shown: hex codes in capitals, functions as they were written.
    static func colorTitle(_ text: String) -> String { text.hasPrefix("#") ? text.uppercased() : text }

    /// The line around a match, shortened so that the match stays visible.
    static func excerpt(_ text: String, around match: Range<String.Index>, length: Int = 60) -> String {
        let line = text.lineRange(for: match)
        let before = text[line.lowerBound..<match.lowerBound]
        let after = text[match.upperBound..<line.upperBound]
        let room = max(0, length - text[match].count)
        let head = before.suffix(room / 3), tail = after.prefix(room - head.count)
        let shown = (head + text[match] + tail).trimmingCharacters(in: .whitespacesAndNewlines)
        return (head.count < before.count ? "…" : "") + shown + (tail.count < after.count ? "…" : "")
    }

    static func groupedCode(_ code: String) -> String {
        guard code.count == 6 else { return code }
        return String(code.prefix(3)) + " " + String(code.suffix(3))
    }
}
