import CoreGraphics
import Foundation
import ImageIO
import NearclipKit
import SwiftUI
import UniformTypeIdentifiers

/// Gets the title and the picture of the page behind a link that was copied on this device, when "Show previews of links" is on
/// (PROTOCOL.md §14.4 and §15.3). The other devices get both from here and never open the page.
@MainActor
final class LinkPreviewReader {
    private unowned let model: AppModel
    /// One page after another, however many links are copied.
    private var last: Task<Void, Never>?

    init(model: AppModel) { self.model = model }

    func read(_ sc: StoredClip) {
        guard isWanted(sc.id), let link = sc.clip.text, let address = LinkTitles.addressToRead(link) else { return }
        // Copied before: what is known about the page goes with this copy, and a page that was read is not opened again.
        let earlier = model.history.filter { $0.id != sc.id && $0.clip.text == link }
        if let title = earlier.lazy.compactMap(\.title).first { model.node.setTitle(sc.id, title) }
        if let read = earlier.first(where: { $0.linkPicture != nil }) {
            model.node.setLinkPicture(sc.id, read.linkPicture == true ? model.node.linkPicture(for: read.id) : nil)
            return
        }
        open(address, for: sc.id, tryAgain: true)
    }

    /// The setting is on, and the link is still in the history and lacks something. One with a key in it is left alone.
    private func isWanted(_ id: String) -> Bool {
        model.settings.linkTitles && model.history.contains {
            $0.id == id && ($0.title == nil || $0.linkPicture == nil) && $0.clip.isLink && !$0.clip.isSnippet && !$0.clip.isSensitive
        }
    }

    private func open(_ address: String, for id: String, tryAgain: Bool) {
        last = Task { [weak self, last] in
            await last?.value
            guard let self, self.isWanted(id) else { return }
            do {
                guard let (page, address) = try await WebRequest.page(address), self.isWanted(id) else { return }
                self.model.node.setTitle(id, page.title)
                var jpeg: Data?
                if let picture = page.picture(from: address) {
                    // Without a connection it is not known whether there is one. It is not tried again.
                    let data: Data?
                    do { data = try await WebRequest.picture(picture) } catch { return }
                    jpeg = await Task.detached(priority: .utility) { data.flatMap(LinkPicture.jpeg) }.value
                }
                if self.isWanted(id) { self.model.node.setLinkPicture(id, jpeg) }
            } catch {
                guard tryAgain else { return }
                Task {
                    try? await Task.sleep(for: .seconds(60))
                    self.open(address, for: id, tryAgain: false)
                }
            }
        }
    }
}

/// One request without cookies, credentials, referrer and cache. It runs no scripts and loads nothing else.
private enum WebRequest {
    static let seconds: TimeInterval = 8
    static let maxPicture = 5 * 1_048_576

    /// nil: the page has nothing to offer. Throws when the network failed. Reading ends when title and picture are known.
    static func page(_ address: String) async throws -> (page: LinkTitles.Page, address: String)? {
        var next = 32_768
        guard let answer = try await load(address, headers: ["Accept": "text/html", "Accept-Language": languages], types: ["text/html", "application/xhtml+xml"],
                                          isAllowed: { LinkTitles.isReadable($0) }, isEnough: { body, type in
            guard body.count >= next else { return false }
            next *= 2
            return body.count >= LinkTitles.maxPage || LinkTitles.page(body, contentType: type).isComplete
        }, takesPart: true) else { return nil }
        return (LinkTitles.page(answer.body, contentType: answer.type), answer.address)
    }

    /// nil: there is no picture of a kind and size that is taken. Throws when the network failed or the picture is cut off.
    static func picture(_ address: String) async throws -> Data? {
        let types = ["image/jpeg", "image/png", "image/webp", "image/gif"]
        let answer = try await load(address, headers: ["Accept": types.joined(separator: ",")], types: types, isAllowed: { LinkTitles.isPictureAddress($0) },
                                    isEnough: { body, _ in body.count > maxPicture }, takesPart: false)
        return answer.flatMap { $0.body.count <= maxPicture ? $0.body : nil }
    }

    /// What came, until `isEnough`, and from where after all redirects. `takesPart`: what came in time counts when the rest does not.
    private static func load(_ address: String, headers: [String: String], types: [String], isAllowed: @escaping @Sendable (String) -> Bool,
                             isEnough: (Data, String) -> Bool, takesPart: Bool) async throws -> (body: Data, type: String, address: String)? {
        guard let url = URL(string: address) else { return nil }
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.httpShouldSetCookies = false
        config.httpCookieAcceptPolicy = .never
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        config.timeoutIntervalForRequest = seconds
        config.timeoutIntervalForResource = seconds
        let session = URLSession(configuration: config)
        defer { session.invalidateAndCancel() }
        var request = URLRequest(url: url)
        for (name, value) in headers { request.setValue(value, forHTTPHeaderField: name) }
        request.setValue("Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)", forHTTPHeaderField: "User-Agent")
        let (bytes, response) = try await session.bytes(for: request, delegate: Guard(isAllowed: isAllowed))
        guard let response = response as? HTTPURLResponse, response.statusCode == 200, let type = response.value(forHTTPHeaderField: "Content-Type"),
              types.contains(type.prefix { $0 != ";" }.trimmingCharacters(in: .whitespaces).lowercased()) else { return nil }
        var body = Data()
        do {
            for try await byte in bytes {
                body.append(byte)
                if isEnough(body, type) { break }
            }
        } catch {
            // A slow page may have sent its head in time.
            if body.isEmpty || !takesPart { throw error }
        }
        return (body, type, response.url?.absoluteString ?? address)
    }

    /// "ko-KR, en-US;q=0.9": the languages of the user, the first one first.
    private static var languages: String {
        Locale.preferredLanguages.prefix(5).enumerated().map { $0 == 0 ? $1 : "\($1);q=0.\(10 - $0)" }.joined(separator: ", ")
    }

    /// At most five redirects, each to an address that this device may open by itself, and no credentials for anybody.
    private final class Guard: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        private let isAllowed: @Sendable (String) -> Bool
        private var left = 5

        init(isAllowed: @escaping @Sendable (String) -> Bool) { self.isAllowed = isAllowed }

        func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest) async -> URLRequest? {
            guard left > 0, let address = request.url?.absoluteString, isAllowed(address) else { return nil }
            left -= 1
            return request
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge) async
            -> (URLSession.AuthChallengeDisposition, URLCredential?) {
            challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust ? (.performDefaultHandling, nil) : (.rejectProtectionSpace, nil)
        }
    }
}

/// The picture of a link (PROTOCOL.md §15.3).
enum LinkPicture {
    /// Of the longer side, in pixels.
    static let side = 640
    private static let mostBytes = 80_000
    private static let mostPixels = 50_000_000

    /// What is kept of a picture from the web: a small new JPEG on white, without anything the file says about itself. nil when there is
    /// nothing to see in it, or too much.
    static func jpeg(from data: Data) -> Data? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil), let (width, height) = size(source), min(width, height) >= 64, width <= mostPixels / height,
              let image = small(source, side: side), let space = CGColorSpace(name: CGColorSpace.sRGB),
              let page = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                                   bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        let area = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        page.setFillColor(CGColor(srgbRed: 1, green: 1, blue: 1, alpha: 1))
        page.fill(area)
        page.interpolationQuality = .high
        page.draw(image, in: area)
        guard let result = page.makeImage() else { return nil }
        for quality in [0.8, 0.65, 0.5, 0.35] {
            let out = NSMutableData()
            guard let destination = CGImageDestinationCreateWithData(out, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
            CGImageDestinationAddImage(destination, result, [kCGImageDestinationLossyCompressionQuality: quality] as CFDictionary)
            if CGImageDestinationFinalize(destination), out.length <= mostBytes { return out as Data }
        }
        return nil
    }

    private static func size(_ source: CGImageSource) -> (width: Int, height: Int)? {
        guard let about = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any], let width = about[kCGImagePropertyPixelWidth] as? Int,
              let height = about[kCGImagePropertyPixelHeight] as? Int, width > 0, height > 0 else { return nil }
        return (width, height)
    }

    private static func small(_ source: CGImageSource, side: Int) -> CGImage? {
        CGImageSourceCreateThumbnailAtIndex(source, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                                                        kCGImageSourceThumbnailMaxPixelSize: side, kCGImageSourceShouldCacheImmediately: true] as CFDictionary)
    }

    /// A picture ready to show.
    final class Shown {
        let image: CGImage
        /// It fills a wide place. Smaller and higher ones are mostly logos.
        let isWide: Bool
        /// Width to height.
        var ratio: CGFloat { CGFloat(image.width) / CGFloat(image.height) }
        init(_ image: CGImage, isWide: Bool) { (self.image, self.isWide) = (image, isWide) }
    }

    @MainActor private static let shown = NSCache<NSString, Shown>()

    /// The stored picture, decoded once. `side`: how large it is needed, in pixels.
    @MainActor
    static func of(_ sc: StoredClip, in model: AppModel, side: Int = side) -> Shown? {
        guard sc.linkPicture == true else { return nil }
        let key = "\(sc.id)-\(side)" as NSString
        if let known = shown.object(forKey: key) { return known }
        // Another device made it. One of ours has no more pixels than this.
        guard let data = model.node.linkPicture(for: sc.id), let source = CGImageSourceCreateWithData(data as CFData, nil), let (width, height) = size(source),
              max(width, height) <= 4 * Self.side, let image = small(source, side: side) else { return nil }
        let picture = Shown(image, isWide: width >= 400 && Double(width) >= Double(height) * 1.2)
        shown.setObject(picture, forKey: key)
        return picture
    }
}

/// The picture of a page: a wide one fills the place, a logo stays whole on white, for which most are drawn. Without one the sign for a link
/// stands there (DESIGN.md §10.3).
struct LinkPictureView: View {
    let picture: LinkPicture.Shown?
    let symbolSize: CGFloat

    var body: some View {
        ZStack {
            if let picture {
                let image = Image(decorative: picture.image, scale: 1).resizable()
                if picture.isWide {
                    Color.clear.overlay(image.scaledToFill())
                } else {
                    Color.white.overlay(image.scaledToFit().padding(symbolSize * 0.2))
                }
            } else {
                Brand.iris.opacity(0.12)
                Image(systemName: "link").font(.system(size: symbolSize, weight: .medium)).foregroundStyle(Brand.iris)
            }
        }
        .clipped()
        .accessibilityHidden(true)
    }
}
