import AppKit
import ImageIO
import NearclipKit

/// A text with its formats or a picture, as the clipboard held it. "Paste in order" keeps its items like this, so they do not
/// depend on the history (DESIGN.md §9.1).
struct ClipboardCopy: Equatable {
    enum Content: Equatable {
        case text(String, html: String?, rtf: Data?)
        /// PNG, JPEG, HEIC or TIFF; without a size when it cannot be read.
        case image(Data, type: NSPasteboard.PasteboardType, width: Int, height: Int)
    }

    var content: Content
    /// Kind of sensitive information in the text, and when it has to be gone (PROTOCOL.md §12.6).
    var sensitive: String?
    var deadline: Int64?

    init(text: String, html: String? = nil, rtf: Data? = nil, sensitive: String? = nil, deadline: Int64? = nil) {
        content = .text(text, html: html, rtf: rtf)
        self.sensitive = sensitive
        self.deadline = sensitive == nil ? nil : deadline ?? nowMs() + SensitiveText.lifetime
    }

    init(image: Data, type: NSPasteboard.PasteboardType) {
        let info = CGImageSourceCreateWithData(image as CFData, nil).flatMap { CGImageSourceCopyPropertiesAtIndex($0, 0, nil) as? [CFString: Any] }
        content = .image(image, type: type, width: info?[kCGImagePropertyPixelWidth] as? Int ?? 0, height: info?[kCGImagePropertyPixelHeight] as? Int ?? 0)
    }

    /// A clip as it goes to the clipboard.
    init?(_ clip: Clip, blob: Data?, deadline: Int64? = nil) {
        if clip.isImage {
            guard let blob else { return nil }
            self.init(image: blob, type: clip.mime == "image/jpeg" ? .jpeg : .png)
        } else {
            guard let text = clip.text else { return nil }
            self.init(text: text, html: clip.html, rtf: clip.rtfData, sensitive: clip.sensitive, deadline: deadline)
        }
    }

    var isImage: Bool { if case .image = content { return true } else { return false } }
    /// Must not be used any more.
    var isOver: Bool { deadline.map { $0 <= nowMs() } ?? false }

    /// "Card number •••• 4242" in place of sensitive text (DESIGN.md §7.1).
    @MainActor
    var maskedTitle: String? {
        guard let sensitive, case .text(let text, _, _) = content else { return nil }
        var clip = Clip(id: "", ts: 0, src: "", kind: "text", text: text)
        clip.sensitive = sensitive
        return AppModel.maskedTitle(clip)
    }

    /// The formats it came with, so it pastes formatted (PROTOCOL.md §12.5).
    var ownTypes: [NSPasteboard.PasteboardType] {
        switch content {
        case .text(_, let html, let rtf): return [.string] + (html == nil ? [] : [.html]) + (rtf == nil ? [] : [.rtf])
        case .image(_, let type, _, _): return [type]
        }
    }

    /// Formats made from it when an app asks: older apps only read TIFF, and TIFF alone is too large for many others.
    var madeTypes: [NSPasteboard.PasteboardType] {
        guard case .image(_, let type, _, _) = content else { return [] }
        return [type == .tiff ? .png : .tiff]
    }

    func provide(_ type: NSPasteboard.PasteboardType, to item: NSPasteboardItem) {
        switch content {
        case .text(let text, let html, let rtf):
            if type == .string { item.setString(text, forType: type) }
            if type == .html, let html { item.setString(html, forType: type) }
            if type == .rtf, let rtf { item.setData(rtf, forType: type) }
        case .image(let data, let own, _, _):
            if type == own {
                item.setData(data, forType: type)
            } else if let rep = NSBitmapImageRep(data: data),
                      let made = type == .tiff ? rep.tiffRepresentation : rep.representation(using: .png, properties: [:]) {
                item.setData(made, forType: type)
            }
        }
    }
}

extension NSPasteboard.PasteboardType {
    static let jpeg = NSPasteboard.PasteboardType("public.jpeg")
    static let heic = NSPasteboard.PasteboardType("public.heic")
    /// Marks for content that clipboard managers leave alone (nspasteboard.org).
    static let concealed = NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType")
    static let transient = NSPasteboard.PasteboardType("org.nspasteboard.TransientType")
}

/// Gives an app the content at the moment it asks for it, and says so.
final class ClipboardPromise: NSObject, NSPasteboardItemDataProvider {
    private let copy: ClipboardCopy
    private let onRequest: ((ClipboardPromise, String) -> Void)?

    init(_ copy: ClipboardCopy, onRequest: ((ClipboardPromise, String) -> Void)? = nil) {
        self.copy = copy
        self.onRequest = onRequest
    }

    func pasteboard(_ pasteboard: NSPasteboard?, item: NSPasteboardItem, provideDataForType type: NSPasteboard.PasteboardType) {
        // First, because making a TIFF takes a moment and the keyboard tells what it was for.
        onRequest?(self, type.rawValue)
        copy.provide(type, to: item)
    }
}
