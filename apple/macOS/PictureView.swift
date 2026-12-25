import AppKit
import ImageIO
import Observation
import SwiftUI

/// The zoom of a picture, for the buttons and keys around it.
@MainActor
@Observable
final class PictureZoom {
    fileprivate(set) var percent = 100
    fileprivate(set) var isFitting = true
    @ObservationIgnored fileprivate weak var view: PictureScrollView?

    func zoom(by factor: CGFloat) { view?.zoom(by: factor) }
    func fit() { view?.fit(animated: true) }
}

/// A picture that fits the window first and can be zoomed up to 800 % and moved (DESIGN.md §9.3).
struct PictureView: NSViewRepresentable {
    let picture: LoadedPicture
    let zoom: PictureZoom

    func makeNSView(context: Context) -> PictureScrollView { PictureScrollView() }

    func updateNSView(_ view: PictureScrollView, context: Context) {
        zoom.view = view
        view.onZoom = { [weak zoom] percent, fitting in
            guard let zoom, zoom.percent != percent || zoom.isFitting != fitting else { return }
            (zoom.percent, zoom.isFitting) = (percent, fitting)
        }
        view.show(picture)
    }
}

/// A decoded picture with its size at 100 %.
struct LoadedPicture: Equatable {
    let id: String
    let image: CGImage
    let size: CGSize

    static func == (a: LoadedPicture, b: LoadedPicture) -> Bool { a.id == b.id }

    /// Pictures with more pixels are shown with fewer: nobody sees them all, and they would take gigabytes.
    private static let mostPixels = 64_000_000.0

    /// The size at 100 %, from the beginning of the file. One pixel is one point, but screenshots of a Retina display have two of
    /// them per point and say so.
    static func size(of data: Data) -> CGSize? { CGImageSourceCreateWithData(data as CFData, nil).flatMap(size) }

    private static func size(of source: CGImageSource) -> CGSize? {
        guard let info = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = info[kCGImagePropertyPixelWidth] as? Double, let height = info[kCGImagePropertyPixelHeight] as? Double,
              width > 0, height > 0 else { return nil }
        let scale = (info[kCGImagePropertyDPIWidth] as? Double).map { abs($0 - 144) < 1 } == true ? 2.0 : 1
        // Orientations from 5 on lie on their side.
        let turned = info[kCGImagePropertyOrientation] as? Int ?? 1 >= 5
        return turned ? CGSize(width: height / scale, height: width / scale) : CGSize(width: width / scale, height: height / scale)
    }

    /// Decoded here, so that showing it does not hold up the main thread.
    init?(id: String, data: Data) {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil), let size = Self.size(of: source),
              let info = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = info[kCGImagePropertyPixelWidth] as? Double, let height = info[kCGImagePropertyPixelHeight] as? Double else { return nil }
        let shrink = min(1, (Self.mostPixels / (width * height)).squareRoot())
        // A thumbnail as large as the picture is the way to have it turned upright.
        let options = [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
                       kCGImageSourceShouldCacheImmediately: true,
                       kCGImageSourceThumbnailMaxPixelSize: max(1, Int((max(width, height) * shrink).rounded()))] as [CFString: Any]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        self.id = id
        self.image = image
        self.size = size
    }
}

final class PictureScrollView: NSScrollView {
    private static let largest: CGFloat = 8
    private let canvas = PictureCanvas()
    private var shown: LoadedPicture?
    /// It follows the size of the window until the user zooms.
    private var isFitting = true
    private var isPinching = false
    private var token: NSObjectProtocol?
    var onZoom: ((Int, Bool) -> Void)?

    init() {
        super.init(frame: .zero)
        contentView = CenteringClipView()
        contentView.drawsBackground = false
        documentView = canvas
        drawsBackground = false
        hasHorizontalScroller = true
        hasVerticalScroller = true
        autohidesScrollers = true
        scrollerStyle = .overlay
        automaticallyAdjustsContentInsets = false
        usesPredominantAxisScrolling = false
        allowsMagnification = true
        maxMagnification = Self.largest
        canvas.onDoubleClick = { [weak self] point in self?.toggle(at: point) }
        contentView.postsBoundsChangedNotifications = true
        token = NotificationCenter.default.addObserver(forName: NSView.boundsDidChangeNotification, object: contentView, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.zoomed() }
        }
    }

    required init?(coder: NSCoder) { nil }

    deinit { if let token { NotificationCenter.default.removeObserver(token) } }

    func show(_ picture: LoadedPicture) {
        guard shown != picture else { return }
        shown = picture
        canvas.image = picture.image
        canvas.frame = NSRect(origin: .zero, size: picture.size)
        fit(animated: false)
    }

    /// As large as it fits, but not larger than it is.
    private var fitting: CGFloat {
        guard let size = shown?.size, size.width > 0, size.height > 0, bounds.width > 0, bounds.height > 0 else { return 1 }
        return min(1, bounds.width / size.width, bounds.height / size.height)
    }

    override func layout() {
        super.layout()
        let fits = fitting
        if minMagnification != fits { minMagnification = fits }
        if isFitting && magnification != fits { magnification = fits }
        zoomed()
    }

    func fit(animated: Bool) {
        minMagnification = fitting
        isFitting = true
        set(fitting, at: NSPoint(x: canvas.bounds.midX, y: canvas.bounds.midY), animated: animated)
    }

    func zoom(by factor: CGFloat) {
        set(magnification * factor, at: NSPoint(x: documentVisibleRect.midX, y: documentVisibleRect.midY), animated: true)
    }

    /// Between fitting and 100 %. A picture that is smaller than the window goes to 200 % instead.
    private func toggle(at point: NSPoint) {
        let full: CGFloat = fitting < 1 ? 1 : 2
        set(magnification < full ? full : fitting, at: point, animated: true)
    }

    private func set(_ value: CGFloat, at point: NSPoint, animated: Bool) {
        let value = min(max(value, minMagnification), maxMagnification)
        isFitting = value <= fitting
        if animated && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
            animator().setMagnification(value, centeredAt: contentView.convert(point, from: canvas))
        } else {
            setMagnification(value, centeredAt: contentView.convert(point, from: canvas))
        }
    }

    private func zoomed() {
        if isPinching { isFitting = magnification <= fitting * 1.001 }
        canvas.isLarge = magnification >= 3
        window?.invalidateCursorRects(for: canvas)
        let percent = Int((magnification * 100).rounded()), fits = isFitting
        // Layout is no time to change what SwiftUI shows.
        DispatchQueue.main.async { [weak self] in self?.onZoom?(percent, fits) }
    }

    override func magnify(with event: NSEvent) {
        isPinching = true
        super.magnify(with: event)
        if event.phase == .ended || event.phase == .cancelled { isPinching = false }
    }

    /// Two fingers tapped twice.
    override func smartMagnify(with event: NSEvent) { toggle(at: canvas.convert(event.locationInWindow, from: nil)) }

    override func scrollWheel(with event: NSEvent) {
        guard event.modifierFlags.contains(.command) else { return super.scrollWheel(with: event) }
        let step = event.scrollingDeltaY * (event.hasPreciseScrollingDeltas ? 0.01 : 0.1)
        set(magnification * exp(step), at: canvas.convert(event.locationInWindow, from: nil), animated: false)
    }
}

/// Keeps a picture that is smaller than the window in the middle.
private final class CenteringClipView: NSClipView {
    override func constrainBoundsRect(_ proposed: NSRect) -> NSRect {
        var rect = super.constrainBoundsRect(proposed)
        guard let document = documentView?.frame else { return rect }
        if rect.width > document.width { rect.origin.x = document.midX - rect.width / 2 }
        if rect.height > document.height { rect.origin.y = document.midY - rect.height / 2 }
        return rect
    }
}

private final class PictureCanvas: NSView {
    var onDoubleClick: ((NSPoint) -> Void)?
    var image: CGImage? { didSet { needsDisplay = true } }
    /// Zoomed in so far that single pixels should be seen.
    var isLarge = false {
        didSet { if isLarge != oldValue { layer?.magnificationFilter = isLarge ? .nearest : .linear } }
    }

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layerContentsRedrawPolicy = .onSetNeedsDisplay
    }

    required init?(coder: NSCoder) { nil }

    override var isFlipped: Bool { true }
    // A layer shows a picture without drawing it, up to the largest texture. Longer ones, such as a whole web page, are drawn.
    override var wantsUpdateLayer: Bool { image.map { max($0.width, $0.height) <= 16_384 } ?? true }

    override func updateLayer() {
        layer?.contentsGravity = .resize
        layer?.minificationFilter = .trilinear
        layer?.contents = image
    }

    override func draw(_ dirty: NSRect) {
        guard let image, let context = NSGraphicsContext.current?.cgContext else { return }
        // The view is flipped, pictures are not.
        context.translateBy(x: 0, y: bounds.height)
        context.scaleBy(x: 1, y: -1)
        context.interpolationQuality = .high
        context.draw(image, in: bounds)
    }

    // MARK: Moving it

    /// There is more of it than the window shows.
    private var canMove: Bool { visibleRect.width < bounds.width - 0.5 || visibleRect.height < bounds.height - 0.5 }

    override func resetCursorRects() { if canMove { addCursorRect(visibleRect, cursor: .openHand) } }

    override func mouseDown(with event: NSEvent) {
        if event.clickCount == 2 { onDoubleClick?(convert(event.locationInWindow, from: nil)) } else if canMove { NSCursor.closedHand.set() }
    }

    override func mouseDragged(with event: NSEvent) {
        guard canMove, let scroll = enclosingScrollView else { return }
        let clip = scroll.contentView, zoom = scroll.magnification
        clip.scroll(to: clip.constrainBoundsRect(clip.bounds.offsetBy(dx: -event.deltaX / zoom, dy: -event.deltaY / zoom)).origin)
        scroll.reflectScrolledClipView(clip)
    }

    override func mouseUp(with event: NSEvent) { if canMove { NSCursor.openHand.set() } }
}
