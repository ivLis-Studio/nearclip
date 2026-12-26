// The edition from the App Store is updated by the App Store.
#if !APPSTORE
import AppKit
import CryptoKit
import NearclipKit
import Observation
import Security

/// Looks for a new version on GitHub and, when the user wants it, puts it in the place of this one (DESIGN.md §12.3, PROTOCOL.md §17.2).
@MainActor
@Observable
final class Updater {
    enum State: Equatable {
        case idle, looking
        /// The last look found nothing newer, or did not work.
        case current, unknown
        case loading(received: Int64)
        case installing
        case failed(Problem)
        /// This version has just taken the place of an older one.
        case done
    }

    enum Problem: Error {
        case untrusted
        /// The folder is not one of the user, or macOS runs the app from a hidden copy because it was never moved out of Downloads.
        case place
        case other
    }

    private(set) var state = State.idle
    /// Newer than this version.
    var release: AppRelease? { settings.newVersion == nil ? nil : settings.release }
    /// What is new, and the files for doing it by hand.
    var page: URL { settings.release?.page ?? URL(string: "https://github.com/ivLis-Studio/nearclip/releases/latest")! }

    @ObservationIgnored private let settings: MacSettings
    @ObservationIgnored private var looking: Task<Void, Never>?
    @ObservationIgnored private var updating: Task<Void, Never>?
    @ObservationIgnored private var timer: Timer?
    private static let file = "Nearclip-macOS.zip"

    init(settings: MacSettings) {
        self.settings = settings
        guard let version = settings.updatedTo else { return }
        settings.updatedTo = nil
        state = version == MacSystem.appVersion ? .done : .failed(.other)
    }

    /// Looks a minute after the start and then once a day, also on a Mac that slept in between. Without a network it tries again half an hour later.
    func start() {
        let timer = Timer(fire: Date() + 60, interval: 1800, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.settings.looksForUpdates, self.settings.lastLook.timeIntervalSinceNow < -86_400 else { return }
                self.look()
            }
        }
        timer.tolerance = 300
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    // MARK: Looking

    /// The page about it opened. It knows what there was an hour ago, and first says how an update went.
    func lookAgain() {
        guard [.idle, .current, .unknown].contains(state) else { return }
        if settings.lastLook.timeIntervalSinceNow < -3600 { look() } else { state = .current }
    }

    func look() {
        guard looking == nil, updating == nil else { return }
        state = .looking
        looking = Task {
            var found = State.unknown
            defer {
                looking = nil
                if state == .looking { state = found }
            }
            do {
                var request = URLRequest(url: feed, timeoutInterval: 15)
                request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
                let answer = try await session().data(for: request, delegate: Guide(feed))
                guard Self.isGood(answer.1), let release = AppRelease(answer.0, file: Self.file, from: feed) else { throw Problem.other }
                settings.release = release
                settings.lastLook = Date()
                found = .current
            } catch {}
        }
    }

    private var feed: URL {
        // For the tests. What comes from there is checked like everything else.
        ProcessInfo.processInfo.environment["NC_UPDATE_FEED"].flatMap(URL.init) ?? AppRelease.feed
    }

    /// Says nothing about this Mac or its user, and keeps nothing.
    private func session() -> URLSession {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.httpAdditionalHeaders = ["User-Agent": "Nearclip"]
        configuration.timeoutIntervalForRequest = 30
        return URLSession(configuration: configuration)
    }

    private static func isGood(_ response: URLResponse) -> Bool { (response as? HTTPURLResponse)?.statusCode == 200 }

    // MARK: Updating

    func update() {
        guard let release, updating == nil else { return }
        state = .loading(received: 0)
        updating = Task {
            defer { updating = nil }
            do {
                try await replace(with: release)
            } catch {
                // Cancelled: the card offers it again.
                state = Task.isCancelled ? .idle : .failed(error as? Problem ?? .other)
            }
        }
    }

    func cancel() { if isLoading { updating?.cancel() } }

    private var isLoading: Bool { if case .loading = state { return true } else { return false } }

    private func replace(with release: AppRelease) async throws {
        let app = Bundle.main.bundleURL, files = FileManager.default
        guard !app.path.contains("/AppTranslocation/"), files.isWritableFile(atPath: app.path), files.isWritableFile(atPath: app.deletingLastPathComponent().path) else { throw Problem.place }
        // On the same disk, so that the app only has to be moved in the end.
        let folder = try files.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: app, create: true)
        defer { try? files.removeItem(at: folder) }
        let zip = try await load(release, into: folder)
        state = .installing
        let new = folder.appendingPathComponent("Nearclip.app")
        try await Self.unpack(zip, into: folder)
        guard await Task.detached(operation: { Self.isOurs(new) }).value,
              let info = NSDictionary(contentsOf: new.appendingPathComponent("Contents/Info.plist")),
              info["CFBundleShortVersionString"] as? String == release.version.description else { throw Problem.untrusted }
        _ = try files.replaceItemAt(app, withItemAt: new, options: .usingNewMetadataOnly)
        settings.updatedTo = release.version.description
        try restart(app)
    }

    /// The ZIP, once it is certain that it is the one of this version.
    private func load(_ release: AppRelease, into folder: URL) async throws -> URL {
        let session = session(), guide = Guide(feed) { [weak self] received in
            Task { @MainActor in if let self, self.isLoading { self.state = .loading(received: received) } }
        }
        let sums = try await session.data(from: release.sums, delegate: Guide(feed)), signature = try await session.data(from: release.signature, delegate: Guide(feed))
        let (loaded, response) = try await session.download(from: release.file, delegate: guide), zip = folder.appendingPathComponent(Self.file)
        try FileManager.default.moveItem(at: loaded, to: zip)
        guard Self.isGood(sums.1), Self.isGood(signature.1), Self.isGood(response) else { throw Problem.other }
        var key = AppRelease.key
        #if DEBUG
        key = ProcessInfo.processInfo.environment["NC_UPDATE_KEY"] ?? key
        #endif
        let digest = try await Task.detached { try Self.digest(of: zip) }.value
        guard AppRelease.isGenuine(digest, name: Self.file, sums: sums.0, signature: signature.0, key: key) else { throw Problem.untrusted }
        return zip
    }

    private nonisolated static func digest(of file: URL) throws -> SHA256Digest {
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var hash = SHA256()
        while let part = try handle.read(upToCount: 1 << 20), !part.isEmpty { hash.update(data: part) }
        return hash.finalize()
    }

    private nonisolated static func unpack(_ zip: URL, into folder: URL) async throws {
        let ditto = Process()
        ditto.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        ditto.arguments = ["-x", "-k", zip.path, folder.path]
        let status = try await withCheckedThrowingContinuation { (done: CheckedContinuation<Int32, Error>) in
            ditto.terminationHandler = { done.resume(returning: $0.terminationStatus) }
            do { try ditto.run() } catch { done.resume(throwing: error) }
        }
        guard status == 0 else { throw Problem.other }
    }

    /// Signed by the team that makes Nearclip, down to every file in it.
    private nonisolated static func isOurs(_ app: URL) -> Bool {
        var wanted = "anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6] exists and certificate leaf[field.1.2.840.113635.100.6.1.13] exists and certificate leaf[subject.OU] = \"7NT8ZLSW2P\" and "
        #if DEBUG
        // The tests cannot sign like that.
        if ProcessInfo.processInfo.environment["NC_UPDATE_KEY"] != nil { wanted = "" }
        #endif
        var code: SecStaticCode?, requirement: SecRequirement?
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &code) == errSecSuccess, let code,
              SecRequirementCreateWithString((wanted + "identifier \"studio.ivlis.nearclip\"") as CFString, [], &requirement) == errSecSuccess, let requirement else { return false }
        return SecStaticCodeCheckValidity(code, SecCSFlags(rawValue: kSecCSCheckAllArchitectures | kSecCSCheckNestedCode | kSecCSStrictValidate), requirement) == errSecSuccess
    }

    /// Something else has to open the new version, when this one is gone.
    private func restart(_ app: URL) throws {
        let shell = Process()
        shell.executableURL = URL(fileURLWithPath: "/bin/sh")
        shell.arguments = ["-c", "while /bin/kill -0 $0 2>/dev/null; do /bin/sleep 0.1; done; exec /usr/bin/open \"$@\"", String(getpid())]
        #if DEBUG
        shell.arguments! += ProcessInfo.processInfo.environment.filter { $0.key.hasPrefix("NC_") }.flatMap { ["--env", $0.key + "=" + $0.value] }
        #endif
        shell.arguments!.append(app.path)
        try shell.run()
        NSApp.terminate(nil)
    }
}

/// Follows a download, and keeps it from going where it may not.
private final class Guide: NSObject, URLSessionTaskDelegate {
    private let feed: URL, received: (@Sendable (Int64) -> Void)?
    private var watch: NSKeyValueObservation?

    init(_ feed: URL, received: (@Sendable (Int64) -> Void)? = nil) { (self.feed, self.received) = (feed, received) }

    func urlSession(_ session: URLSession, didCreateTask task: URLSessionTask) {
        guard let received else { return }
        watch = task.observe(\.countOfBytesReceived) { task, _ in received(task.countOfBytesReceived) }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest) async -> URLRequest? {
        request.url.map { AppRelease.isAllowed($0, from: feed) } == true ? request : nil
    }
}
#endif
