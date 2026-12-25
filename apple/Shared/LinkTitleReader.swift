import Foundation
import NearclipKit

/// Reads the title of the page behind a link that was copied on this device, when "Show titles of links" is on (PROTOCOL.md
/// §14.4). The other devices get the title and never open the page.
@MainActor
final class LinkTitleReader {
    private unowned let model: AppModel
    /// One page after another, however many links are copied.
    private var last: Task<Void, Never>?

    init(model: AppModel) { self.model = model }

    func read(_ sc: StoredClip) {
        guard isWanted(sc.id), let link = sc.clip.text, let address = LinkTitles.addressToRead(link) else { return }
        // Copied before: the page is not opened again.
        if let known = model.history.first(where: { $0.clip.text == link && $0.title != nil })?.title {
            model.node.setTitle(sc.id, known)
            return
        }
        open(address, for: sc.id, tryAgain: true)
    }

    /// The setting is on, and the link is still in the history and has no title yet. One with a key in it is left alone.
    private func isWanted(_ id: String) -> Bool {
        model.settings.linkTitles && model.history.contains { $0.id == id && $0.title == nil && $0.clip.isLink && !$0.clip.isSnippet && !$0.clip.isSensitive }
    }

    private func open(_ address: String, for id: String, tryAgain: Bool) {
        last = Task { [weak self, last] in
            await last?.value
            guard let self, self.isWanted(id) else { return }
            do {
                guard let page = try await PageRequest.load(address) else { return }
                let title = await Task.detached(priority: .utility) { LinkTitles.pageTitle(page.body, contentType: page.type) }.value
                if self.isWanted(id) { self.model.node.setTitle(id, title) }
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

/// One request for a page, without cookies, credentials, referrer and cache. It runs no scripts and loads nothing else.
private enum PageRequest {
    static let seconds: TimeInterval = 8

    /// nil: the page has nothing to offer. Throws when the network failed.
    static func load(_ address: String) async throws -> (body: Data, type: String)? {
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
        request.setValue("text/html", forHTTPHeaderField: "Accept")
        request.setValue(languages, forHTTPHeaderField: "Accept-Language")
        request.setValue("Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)", forHTTPHeaderField: "User-Agent")
        let (bytes, response) = try await session.bytes(for: request, delegate: Guard())
        guard let response = response as? HTTPURLResponse, response.statusCode == 200, let type = response.value(forHTTPHeaderField: "Content-Type"),
              ["text/html", "application/xhtml+xml"].contains(type.prefix { $0 != ";" }.trimmingCharacters(in: .whitespaces).lowercased()) else { return nil }
        var body = Data()
        do {
            for try await byte in bytes {
                body.append(byte)
                if body.count == LinkTitles.maxPage { break }
            }
        } catch {
            // A slow page may have sent its head in time.
            if body.isEmpty { throw error }
        }
        return (body, type)
    }

    /// "ko-KR, en-US;q=0.9": the languages of the user, the first one first.
    private static var languages: String {
        Locale.preferredLanguages.prefix(5).enumerated().map { $0 == 0 ? $1 : "\($1);q=0.\(10 - $0)" }.joined(separator: ", ")
    }

    /// At most five redirects, each to an address that this device may open by itself, and no credentials for anybody.
    private final class Guard: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        private var left = 5

        func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                        newRequest request: URLRequest) async -> URLRequest? {
            guard left > 0, let address = request.url?.absoluteString, LinkTitles.isReadable(address) else { return nil }
            left -= 1
            return request
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge) async
            -> (URLSession.AuthChallengeDisposition, URLCredential?) {
            challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust ? (.performDefaultHandling, nil) : (.rejectProtectionSpace, nil)
        }
    }
}
