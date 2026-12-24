import Foundation
import NearclipKit

/// Reads the text of images in the history in the background, so that search finds it (PROTOCOL.md §13.4, DESIGN.md §8.6):
/// newest first, one at a time, at low priority, and not in Low Power Mode.
@MainActor
final class ImageTextReader {
    #if os(macOS)
    private static let limit = 200
    #else
    private static let limit = 30
    #endif

    private unowned let model: AppModel
    private var task: Task<Void, Never>?
    /// Another image came while the task was finishing.
    private var again = false
    /// On phones only while the app is in front.
    var active = false {
        didSet { if active != oldValue { update() } }
    }

    init(model: AppModel) {
        self.model = model
        NotificationCenter.default.addObserver(forName: .NSProcessInfoPowerStateDidChange, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.update() }
        }
    }

    /// Starts reading when there may be something to read, and stops when it is no longer wanted.
    func update() {
        guard active, model.settings.searchImages, !ProcessInfo.processInfo.isLowPowerModeEnabled else {
            task?.cancel()
            task = nil
            again = false
            return
        }
        guard task == nil else {
            again = true
            return
        }
        task = Task(priority: .background) { [weak self] in await self?.read() }
    }

    private func read() async {
        // Sending and showing a new image comes first.
        try? await Task.sleep(for: .seconds(2))
        let node = model.node
        var done = Set<String>()
        while !Task.isCancelled, done.count < Self.limit,
              let next = node.imagesWithoutText(limit: Self.limit).first(where: { !done.contains($0.id) }) {
            done.insert(next.id)
            again = false
            // The same picture copied again has the same text.
            if let known = model.history.first(where: { $0.clip.sha == next.clip.sha && $0.imageText != nil })?.imageText {
                node.storeImageText(known, for: next.id)
                continue
            }
            let id = next.id
            let lines = await Task.detached(priority: .background) {
                node.blobData(for: id).flatMap { TextRecognition.lines(in: $0, maxPixels: 4096) } ?? []
            }.value
            guard !Task.isCancelled else { return }
            node.storeImageText(lines.joined(separator: "\n"), for: id)
            try? await Task.sleep(for: .milliseconds(300))
        }
        guard !Task.isCancelled else { return }
        task = nil
        if again {
            again = false
            update()
        }
    }
}
