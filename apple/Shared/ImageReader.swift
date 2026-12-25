import CoreImage
import Foundation
import ImageIO
import NearclipKit
import Vision

/// Looks through the images of the history in the background: for their text, so that search finds it (PROTOCOL.md §13.4,
/// DESIGN.md §8.6), and for QR codes (DESIGN.md §9.8). Newest first, one at a time, at low priority, and not in Low Power Mode.
@MainActor
final class ImageReader {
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
        guard active, !ProcessInfo.processInfo.isLowPowerModeEnabled else {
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
        while !Task.isCancelled, done.count < Self.limit, let (image, text, code) = next(without: done) {
            let id = image.id
            done.insert(id)
            again = false
            // The same picture copied again has the same content.
            let same = model.history.filter { $0.clip.sha == image.clip.sha }
            let knownText = text ? same.lazy.compactMap(\.imageText).first : nil, knownCode = code ? same.lazy.compactMap(\.qrText).first : nil
            if let knownText { node.storeImageText(knownText, for: id) }
            if let knownCode { node.storeQRCode(knownCode, for: id) }
            let readText = text && knownText == nil, readCode = code && knownCode == nil
            guard readText || readCode else { continue }
            await Task.detached(priority: .background) {
                let picture = node.blobData(for: id).flatMap { Picture.load($0, maxPixels: 4096) }
                // The code first: it is found in no time.
                if readCode { node.storeQRCode(picture.flatMap(QRCode.content) ?? "", for: id) }
                if readText { node.storeImageText(picture.flatMap(TextRecognition.lines)?.joined(separator: "\n") ?? "", for: id) }
            }.value
            try? await Task.sleep(for: .milliseconds(300))
        }
        guard !Task.isCancelled else { return }
        task = nil
        if again {
            again = false
            update()
        }
    }

    /// The newest image in which nobody has looked for its text or for a code.
    private func next(without done: Set<String>) -> (image: StoredClip, text: Bool, code: Bool)? {
        let texts = model.node.imagesWithoutText(limit: Self.limit), codes = model.node.imagesWithoutQRCode(limit: Self.limit)
        guard let image = (texts + codes).filter({ !done.contains($0.id) }).max(by: { $0.orderingTs < $1.orderingTs }) else { return nil }
        return (image, texts.contains { $0.id == image.id }, codes.contains { $0.id == image.id })
    }
}

enum Picture {
    /// Upright, and scaled down when it has more pixels on a side than wanted.
    static func load(_ data: Data, maxPixels: Int? = nil) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        guard let maxPixels else { return CGImageSourceCreateImageAtIndex(source, 0, nil) }
        let options = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: maxPixels,
                       kCGImageSourceCreateThumbnailWithTransform: true] as CFDictionary
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options) ?? CGImageSourceCreateImageAtIndex(source, 0, nil)
    }
}

/// "Copy text" on an image: recognized on this device with Vision (accurate, automatic language detection).
enum TextRecognition {
    /// The lines found in the image, in reading order; nil when the image cannot be read.
    static func lines(in image: CGImage) -> [String]? {
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.usesLanguageCorrection = true
        request.automaticallyDetectsLanguage = true
        let supported = (try? request.supportedRecognitionLanguages()) ?? []
        var languages = ["ko-KR", "en-US"]
        for language in Locale.preferredLanguages where supported.contains(language) && !languages.contains(language) {
            languages.append(language)
        }
        request.recognitionLanguages = languages
        do { try VNImageRequestHandler(cgImage: image, options: [:]).perform([request]) } catch { return nil }
        return (request.results ?? []).compactMap { $0.topCandidates(1).first?.string }.filter { !$0.isEmpty }
    }
}

extension QRCode {
    /// The content of the largest QR code in a picture; nil when there is none.
    static func content(of image: CGImage) -> String? {
        let request = VNDetectBarcodesRequest()
        request.symbologies = [.qr]
        try? VNImageRequestHandler(cgImage: image, options: [:]).perform([request])
        var found: [(size: CGFloat, text: String)] = (request.results ?? []).compactMap { code in
            code.payloadStringValue.map { (code.boundingBox.width * code.boundingBox.height, $0) }
        }
        if found.isEmpty {
            // Vision needs a model that does not run on every system, the simulator for one, and finds nothing then. Core Image does
            // without.
            let detector = CIDetector(ofType: CIDetectorTypeQRCode, context: nil, options: [CIDetectorAccuracy: CIDetectorAccuracyHigh])
            found = (detector?.features(in: CIImage(cgImage: image)) ?? []).compactMap { feature in
                (feature as? CIQRCodeFeature)?.messageString.map { (feature.bounds.width * feature.bounds.height, $0) }
            }
        }
        return found.max { $0.size < $1.size }?.text
    }
}
