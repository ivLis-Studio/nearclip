import AppKit
import ImageIO
import UniformTypeIdentifiers

/// What another app shares (DESIGN.md §9.15).
enum SharedItem {
    /// With the formats it comes with, as they go to the app.
    case text(String, html: Data? = nil, rtf: Data? = nil)
    case image(Data)
    /// Folders are still folders here.
    case files([URL])

    var kind: ShareHandover.Kind {
        switch self {
        case .text: return .text
        case .image: return .image
        case .files: return .files
        }
    }

    // MARK: Reading

    /// Files first, then a picture, then a link or text, like something dropped on the history (DESIGN.md §7.1). Files that only their
    /// app can open are copied to `scratch`. nil when a part of it cannot be read, because nobody would notice that it is missing.
    static func load(_ items: [NSExtensionItem], scratch: URL) async -> SharedItem? {
        var files: [NSItemProvider] = [], pictures: [NSItemProvider] = [], links: [NSItemProvider] = [], texts: [NSItemProvider] = []
        for provider in items.flatMap({ $0.attachments ?? [] }) {
            let has = { (type: UTType) in provider.hasItemConformingToTypeIdentifier(type.identifier) }
            if has(.fileURL) {
                files.append(provider)
            } else if has(.image) {
                pictures.append(provider)
            } else if has(.url) {
                links.append(provider)
            } else if has(.plainText) || has(.rtf) {
                texts.append(provider)
            } else {
                files.append(provider)
            }
        }
        if files.isEmpty, pictures.count == 1, let picture = await picture(self.picture(of: pictures[0])) { return .image(picture) }
        var urls: [URL] = []
        for provider in files + pictures {
            guard let url = await url(of: provider, in: scratch) else { return nil }
            urls.append(url)
        }
        // Apps put a picture into a temporary file to share it. The user's own files stay files, with their names.
        if urls.count == 1, isTemporary(urls[0]), let picture = picture(try? Data(contentsOf: urls[0], options: .mappedIfSafe)) { return .image(picture) }
        if !urls.isEmpty { return .files(urls) }
        if let link = links.first, let url = await object(URL.self, of: link) { return .text(url.absoluteString) }
        var parts: [String] = []
        for provider in texts {
            let rtf = await data(.rtf, of: provider)
            // Some apps have nothing but the RTF.
            guard let text = await object(String.self, of: provider) ?? rtf.flatMap({ NSAttributedString(rtf: $0, documentAttributes: nil)?.string }), !text.isEmpty else { continue }
            if texts.count == 1 { return .text(text, html: await data(.html, of: provider), rtf: rtf) }
            parts.append(text)
        }
        // Selected text comes without an attachment.
        if parts.isEmpty { parts = items.compactMap { $0.attributedContentText?.string } }
        let text = parts.joined(separator: "\n")
        return text.isEmpty ? nil : .text(text)
    }

    /// The file itself when this extension may read it, else a copy. Either way the other app can read it, too: what it cannot open
    /// cannot be shared with it.
    private static func url(of provider: NSItemProvider, in scratch: URL) async -> URL? {
        let url: URL? = await withCheckedContinuation { done in
            provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
                done.resume(returning: item as? URL ?? (item as? Data).flatMap { URL(dataRepresentation: $0, relativeTo: nil) })
            }
        }
        _ = url?.startAccessingSecurityScopedResource()
        if let url, url.isFileURL, FileManager.default.isReadableFile(atPath: url.path) { return url }
        return await copy(of: provider, in: scratch)
    }

    private static func isTemporary(_ url: URL) -> Bool { ["/var/folders/", "/Data/tmp/"].contains(where: url.path.contains) }

    /// PNG and JPEG as they are, when there is a choice.
    private static func picture(of provider: NSItemProvider) async -> Data? {
        let types = provider.registeredTypeIdentifiers.compactMap { UTType($0) }
        guard let type = [UTType.png, .jpeg].first(where: types.contains) ?? types.first(where: { $0.conforms(to: .image) }) else { return nil }
        return await data(type, of: provider)
    }

    /// One picture that can become a clip. An animation or a document with pages is more than its first picture.
    private static func picture(_ data: Data?) -> Data? {
        guard let data, data.count <= ShareHandover.Request.maxImage, let source = CGImageSourceCreateWithData(data as CFData, nil),
              CGImageSourceGetCount(source) == 1, CGImageSourceCopyPropertiesAtIndex(source, 0, nil) != nil else { return nil }
        return data
    }

    private static func data(_ type: UTType, of provider: NSItemProvider) async -> Data? {
        guard provider.hasItemConformingToTypeIdentifier(type.identifier) else { return nil }
        return await withCheckedContinuation { done in
            _ = provider.loadDataRepresentation(forTypeIdentifier: type.identifier) { data, _ in done.resume(returning: data) }
        }
    }

    private static func object<T: _ObjectiveCBridgeable>(_ type: T.Type, of provider: NSItemProvider) async -> T? where T._ObjectiveCType: NSItemProviderReading {
        await withCheckedContinuation { done in
            _ = provider.loadObject(ofClass: type) { object, _ in done.resume(returning: object) }
        }
    }

    private static func copy(of provider: NSItemProvider, in scratch: URL) async -> URL? {
        guard let type = provider.registeredTypeIdentifiers.first(where: { $0 != UTType.fileURL.identifier }) else { return nil }
        return await withCheckedContinuation { done in
            // The file is gone when this returns.
            _ = provider.loadFileRepresentation(forTypeIdentifier: type) { url, _ in done.resume(returning: url.flatMap { try? keep($0, in: scratch) }) }
        }
    }

    private static func keep(_ file: URL, in scratch: URL) throws -> URL {
        let folder = scratch.appendingPathComponent(UUID().uuidString, isDirectory: true), place = folder.appendingPathComponent(file.lastPathComponent)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try FileManager.default.copyItem(at: file, to: place)
        return place
    }

    // MARK: Showing

    /// What is shared, for the eyes: the beginning of a text, a picture, or the first files with their sizes.
    struct Preview: Sendable {
        struct Row: Identifiable, Sendable {
            var id = UUID()
            var picture: NSImage?
            /// SF Symbol, in place of a picture.
            var symbol = ""
            var title: String
            /// The path behind the name of a website.
            var rest = ""
            var detail: String?
        }

        var rows: [Row]
        /// How many files are not shown.
        var more = 0
    }

    func preview() async -> Preview {
        await Task.detached(priority: .userInitiated) { [self] in
            switch self {
            case .text(let text, _, _):
                let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.contains(where: \.isWhitespace), let url = URL(string: trimmed), ["http", "https"].contains(url.scheme?.lowercased()), let host = url.host() {
                    return Preview(rows: [.init(symbol: "link", title: host, rest: url.path().count > 1 ? url.path() : "")])
                }
                return Preview(rows: [.init(symbol: "text.alignleft", title: String(trimmed.prefix(400)))])
            case .image(let data):
                let source = CGImageSourceCreateWithData(data as CFData, nil)
                let info = source.flatMap { CGImageSourceCopyPropertiesAtIndex($0, 0, nil) as? [CFString: Any] }
                let size = "\(info?[kCGImagePropertyPixelWidth] as? Int ?? 0)×\(info?[kCGImagePropertyPixelHeight] as? Int ?? 0) · " + Self.bytes(data.count)
                return Preview(rows: [.init(picture: source.flatMap(Self.thumbnail), symbol: "photo", title: String(localized: "Image"), detail: size)])
            case .files(let urls):
                return Preview(rows: urls.prefix(3).map { url in
                    // A folder has no size of its own.
                    let size = (try? url.resourceValues(forKeys: [.fileSizeKey]))?.fileSize
                    return .init(picture: CGImageSourceCreateWithURL(url as CFURL, nil).flatMap(Self.thumbnail) ?? NSWorkspace.shared.icon(forFile: url.path),
                                 title: url.lastPathComponent, detail: size.map(Self.bytes))
                }, more: max(0, urls.count - 3))
            }
        }.value
    }

    private static func thumbnail(_ source: CGImageSource) -> NSImage? {
        let options: [CFString: Any] = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                        kCGImageSourceThumbnailMaxPixelSize: 160]
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary).map { NSImage(cgImage: $0, size: .zero) }
    }

    private static func bytes(_ count: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(count), countStyle: .file) }

    // MARK: Handing over

    /// A part of the request, and where its bytes come from.
    typealias Source = (part: ShareHandover.Request.Part, read: (Int) throws -> Data?)

    /// Everything is open when this returns, so nothing can go missing halfway. Folders go as `<name>.zip`, like copied ones.
    func sources(scratch: URL) throws -> [Source] {
        switch self {
        case .text(let text, let html, let rtf):
            let formats: [(ShareHandover.Request.Part.Content, Data?)] = [(.html, html), (.rtf, rtf)]
            return [Self.source(.text, Data(text.utf8))] + formats.compactMap { content, data in
                data.flatMap { (1...ShareHandover.Request.maxFormat).contains(Int64($0.count)) ? Self.source(content, $0) : nil }
            }
        case .image(let data):
            return [Self.source(.image, data)]
        case .files(let urls):
            return try urls.map { url in
                let file = try url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory == true ? Self.zip(url, in: scratch) : url
                let handle = try FileHandle(forReadingFrom: file), size = try handle.seekToEnd()
                try handle.seek(toOffset: 0)
                return (.init(.file, size: Int64(size), name: file.lastPathComponent), { try handle.read(upToCount: $0) })
            }
        }
    }

    private static func source(_ content: ShareHandover.Request.Part.Content, _ data: Data) -> Source {
        var rest = data[...]
        return (.init(content, size: Int64(data.count)), { count in
            defer { rest = rest.dropFirst(count) }
            return Data(rest.prefix(count))
        })
    }

    private static func zip(_ folder: URL, in scratch: URL) throws -> URL {
        var coordination: NSError?, result: Result<URL, Error>?
        NSFileCoordinator().coordinate(readingItemAt: folder, options: .forUploading, error: &coordination) { zipped in
            result = Result {
                let copy = try keep(zipped, in: scratch), named = copy.deletingLastPathComponent().appendingPathComponent(folder.lastPathComponent + ".zip")
                if copy != named { try FileManager.default.moveItem(at: copy, to: named) }
                return named
            }
        }
        guard let result else { throw coordination ?? CocoaError(.fileReadUnknown) }
        return try result.get()
    }
}
