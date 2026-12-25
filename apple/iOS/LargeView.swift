import NearclipKit
import SwiftUI
import UIKit

/// An item as large as the screen (DESIGN.md §9.3): a picture to zoom into, or a text to copy parts of.
struct LargeView: View {
    let env: AppEnvironment
    /// Any copy of the item. The item can change while it is open, for example when its title or its QR code is found.
    let id: String
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let model = env.model
        let item = model.items.first { $0.ids.contains(id) }
        NavigationStack {
            Group {
                if let item { content(item) } else { Color.clear }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color(uiColor: .systemBackground))
            .safeAreaInset(edge: .bottom, spacing: 0) {
                if let item { LargeViewBar(env: env, item: item) { dismiss() } }
            }
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.accessibilityIdentifier("large.done") }
            }
            .navigationBarTitleDisplayMode(.inline)
        }
        // Deleted here or on another device, or a sensitive text whose time is over.
        .onChange(of: item == nil, initial: true) { _, gone in if gone { dismiss() } }
    }

    @ViewBuilder
    private func content(_ item: ClipItem) -> some View {
        let clip = item.clip.clip
        if env.model.isMasked(item) {
            VStack(spacing: 14) {
                Image(systemName: "lock.fill").font(.largeTitle).foregroundStyle(Brand.warning).accessibilityHidden(true)
                Text(verbatim: AppModel.maskedTitle(clip)).font(.title3.weight(.semibold))
                Button("Show") { env.model.setRevealed(item, true) }
                    .buttonStyle(.bordered)
                    .buttonBorderShape(.capsule)
                    .accessibilityIdentifier("large.show")
            }
            .padding()
        } else if clip.isImage {
            LargePicture(model: env.model, clip: item.clip)
        } else {
            VStack(spacing: 0) {
                if let picture = LinkPicture.of(item.clip, in: env.model) { LargeLinkPicture(picture: picture) }
                LargeText(text: clip.text ?? "", title: item.clip.title) { env.copyPart($0) }
            }
        }
    }
}

/// The picture of a link above its title (DESIGN.md §10.3).
private struct LargeLinkPicture: View {
    let picture: LinkPicture.Shown

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 16, style: .continuous)
        Group {
            if picture.isWide {
                Image(decorative: picture.image, scale: 1).resizable().aspectRatio(picture.ratio, contentMode: .fit).frame(maxWidth: 320 * picture.ratio)
            } else {
                LinkPictureView(picture: picture, symbolSize: 26).frame(width: 96, height: 96)
            }
        }
        .clipShape(shape)
        .overlay(shape.strokeBorder(Color.primary.opacity(0.1)))
        .frame(maxWidth: 660, alignment: .leading)
        .padding(.horizontal, 20)
        .padding(.top, 16)
    }
}

/// Where the item is from, what it is, and what to do with it.
private struct LargeViewBar: View {
    let env: AppEnvironment
    let item: ClipItem
    var close: () -> Void
    @State private var info = ""

    var body: some View {
        let model = env.model, sc = item.clip, masked = model.isMasked(item)
        VStack(alignment: .leading, spacing: 12) {
            Label {
                VStack(alignment: .leading, spacing: 3) {
                    Text(verbatim: [model.sourceName(sc), sc.clip.app, Format.date(sc.orderingTs)].compactMap { $0 }.joined(separator: " · "))
                    if !masked, !info.isEmpty { Text(verbatim: info).accessibilityIdentifier("large.info") }
                    if sc.clip.isSensitive { SensitiveCountdown(clip: sc, font: .footnote) }
                }
            } icon: {
                Image(systemName: model.sourceSymbol(sc))
            }
            .font(.footnote)
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
            if !item.keywords.isEmpty {
                WrappingRow(spacing: 8) { KeywordLabels(words: item.keywords, count: item.keywords.count) }
                    .font(.footnote)
                    .accessibilityElement(children: .combine)
                    .accessibilityIdentifier("large.keywords")
            }
            WrappingRow(spacing: 10) {
                Button { env.copy(item) } label: { Label("Copy", systemImage: "doc.on.doc") }
                    .buttonStyle(.borderedProminent)
                    .accessibilityIdentifier("large.copy")
                if sc.clip.isImage {
                    Button { model.copyText(from: item) } label: { Label("Copy text", systemImage: "text.viewfinder") }
                        .accessibilityIdentifier("large.copyText")
                    QRActions(model: model, item: item) { UIApplication.shared.open($0) }
                }
                if sc.clip.isSensitive, !masked {
                    Button("Hide", systemImage: "eye.slash") { model.setRevealed(item, false) }
                }
            }
            .buttonStyle(.bordered)
            .buttonBorderShape(.capsule)
        }
        // The text or the picture above needs the room.
        .dynamicTypeSize(...DynamicTypeSize.accessibility1)
        .frame(maxWidth: 700, alignment: .leading)
        .frame(maxWidth: .infinity)
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .background(.bar)
        .overlay(alignment: .top) { Divider() }
        // The history below is covered, and its notices with it.
        .background(alignment: .top) {
            ToastOverlay(toast: env.toast) { env.undoReplaced() }
                .fixedSize(horizontal: false, vertical: true)
                .alignmentGuide(.top) { $0[.bottom] + 10 }
        }
        .task(id: item.id) {
            let clip = sc.clip
            // Counting a text of several megabytes takes a moment.
            info = clip.isImage ? Format.imageInfo(clip) : await Task.detached { Format.textInfo(clip.text ?? "") }.value
        }
    }
}

private extension Format {
    static func date(_ ms: Int64) -> String {
        Date(timeIntervalSince1970: TimeInterval(ms) / 1000).formatted(date: .long, time: .shortened)
    }

    /// "Characters: 1,204 · Lines: 36"
    static func textInfo(_ text: String) -> String {
        let lines = text.reduce(1) { $0 + ($1.isNewline ? 1 : 0) }
        return String(localized: "Characters: \(text.count.formatted()) · Lines: \(lines.formatted())")
    }

    /// "1920×1080 · 2.4 MB"
    static func imageInfo(_ clip: Clip) -> String {
        ((clip.w ?? 0) > 0 ? "\(clip.w!)×\(clip.h ?? 0) · " : "") + bytes(clip.size ?? 0)
    }
}

// MARK: Pictures

private struct LargePicture: View {
    let model: AppModel
    let clip: StoredClip
    @State private var picture: UIImage?
    @State private var failed = false
    @State private var zoom = PictureZoom()

    /// Enough to zoom into, and small enough for the memory of a phone: a file of a few megabytes can hold any number of pixels.
    nonisolated private static let maxPixels = 6144

    var body: some View {
        Group {
            if let picture {
                ZoomablePicture(picture: picture, pixels: pixels(picture), zoom: zoom)
                    .accessibilityElement()
                    .accessibilityLabel(Text("Image"))
                    .accessibilityValue(Text(verbatim: clip.imageText ?? ""))
                    .accessibilityAddTraits(.isImage)
                    .accessibilityAction(named: Text("Zoom in")) { zoom.change(by: 2) }
                    .accessibilityAction(named: Text("Zoom out")) { zoom.change(by: 0.5) }
                    .accessibilityAction(named: Text("Fit to window")) { zoom.fit() }
                    .accessibilityIdentifier("large.picture")
                    .background { shortcuts }
            } else if failed {
                Image(systemName: "photo").font(.system(size: 44, weight: .light)).foregroundStyle(.tertiary)
            } else {
                ProgressView()
            }
        }
        .task(id: clip.id) {
            let node = model.node, id = clip.id
            picture = await Task.detached(priority: .userInitiated) {
                node.blobData(for: id).flatMap { Picture.load($0, maxPixels: Self.maxPixels) }.map { UIImage(cgImage: $0) }
            }.value
            failed = picture == nil
            // Its QR code, when the ImageReader has not been here yet or never comes, because the picture is an old one.
            guard clip.qrText == nil, let image = picture?.cgImage else { return }
            await Task.detached(priority: .userInitiated) { node.storeQRCode(QRCode.content(of: image) ?? "", for: id) }.value
        }
    }

    /// The size of the original, turned like the picture.
    private func pixels(_ picture: UIImage) -> CGSize {
        guard let w = clip.clip.w, let h = clip.clip.h, w > 0, h > 0 else { return picture.size }
        let size = CGSize(width: w, height: h)
        return (size.width > size.height) == (picture.size.width > picture.size.height) ? size : CGSize(width: size.height, height: size.width)
    }

    /// For an iPad with a keyboard.
    private var shortcuts: some View {
        Group {
            Button("Zoom in") { zoom.change(by: 1.5) }.keyboardShortcut("+", modifiers: .command)
            Button("Zoom in") { zoom.change(by: 1.5) }.keyboardShortcut("=", modifiers: .command)
            Button("Zoom out") { zoom.change(by: 1 / 1.5) }.keyboardShortcut("-", modifiers: .command)
            Button("Fit to window") { zoom.fit() }.keyboardShortcut("0", modifiers: .command)
        }
        .opacity(0)
        .accessibilityHidden(true)
    }
}

/// Lets buttons zoom the picture on screen.
@MainActor
private final class PictureZoom {
    weak var view: PictureScrollView?

    func change(by factor: CGFloat) { if let view { view.setZoomScale(view.zoomScale * factor, animated: true) } }
    func fit() { view?.fit(animated: true) }
}

private struct ZoomablePicture: UIViewRepresentable {
    let picture: UIImage
    let pixels: CGSize
    let zoom: PictureZoom

    func makeUIView(context: Context) -> PictureScrollView {
        let view = PictureScrollView(picture, pixels: pixels)
        zoom.view = view
        return view
    }

    func updateUIView(_ view: PictureScrollView, context: Context) { zoom.view = view }
}

/// A picture that fits first, also when it is a small one, and that pinching or a double tap brings closer: up to eight screen pixels for
/// one of its own.
final class PictureScrollView: UIScrollView, UIScrollViewDelegate {
    private let picture = UIImageView()
    /// Its size at 100 %, one pixel for each pixel of the screen.
    private var natural = CGSize.zero
    private let pixels: CGSize
    private var fitted = CGSize.zero

    init(_ image: UIImage, pixels: CGSize) {
        self.pixels = pixels
        super.init(frame: .zero)
        picture.image = image
        picture.layer.minificationFilter = .trilinear
        addSubview(picture)
        delegate = self
        showsHorizontalScrollIndicator = false
        showsVerticalScrollIndicator = false
        contentInsetAdjustmentBehavior = .never
        decelerationRate = .fast
        let twice = UITapGestureRecognizer(target: self, action: #selector(toggle(_:)))
        twice.numberOfTapsRequired = 2
        addGestureRecognizer(twice)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    /// The scale at which all of it is visible in a view of this size.
    private func fitting(in size: CGSize) -> CGFloat {
        guard natural.width > 0, natural.height > 0 else { return 1 }
        return min(size.width / natural.width, size.height / natural.height)
    }

    private var isFitting: Bool { abs(zoomScale - fitting(in: fitted)) < 0.001 }

    override func layoutSubviews() {
        super.layoutSubviews()
        if bounds.size != fitted, bounds.width > 0, bounds.height > 0 {
            if natural == .zero {
                let scale = max(1, traitCollection.displayScale)
                natural = CGSize(width: pixels.width / scale, height: pixels.height / scale)
                picture.frame = CGRect(origin: .zero, size: natural)
                contentSize = natural
            }
            let wasFitting = fitted == .zero || isFitting
            fitted = bounds.size
            let fitting = fitting(in: fitted)
            minimumZoomScale = min(1, fitting)
            maximumZoomScale = max(8, fitting)
            if wasFitting { zoomScale = fitting }
        }
        center()
    }

    func scrollViewDidZoom(_ scrollView: UIScrollView) { center() }
    func viewForZooming(in scrollView: UIScrollView) -> UIView? { picture }

    /// Smaller than the screen, it stays in the middle.
    private func center() {
        let inset = UIEdgeInsets(top: max(0, (bounds.height - contentSize.height) / 2), left: max(0, (bounds.width - contentSize.width) / 2), bottom: 0, right: 0)
        if contentInset != inset { contentInset = inset }
    }

    func fit(animated: Bool) { setZoomScale(fitting(in: fitted), animated: animated) }

    /// Between fitting and 100 %, around the place that was tapped, or twice as large where that would bring it no closer.
    @objc private func toggle(_ tap: UITapGestureRecognizer) {
        guard isFitting else { return fit(animated: true) }
        let other = min(max(1, 2 * fitting(in: fitted)), maximumZoomScale)
        let place = tap.location(in: picture), size = CGSize(width: bounds.width / other, height: bounds.height / other)
        zoom(to: CGRect(x: place.x - size.width / 2, y: place.y - size.height / 2, width: size.width, height: size.height), animated: true)
    }
}

// MARK: Texts

/// A text of any length to read and to select parts of. A link stands under its title.
private struct LargeText: UIViewRepresentable {
    let text: String
    let title: String?
    var copy: (String) -> Void

    func makeUIView(context: Context) -> PartTextView {
        let view = PartTextView()
        view.isEditable = false
        view.alwaysBounceVertical = true
        view.backgroundColor = .clear
        view.accessibilityIdentifier = "large.text"
        view.adjustsFontForContentSizeCategory = true
        return view
    }

    func updateUIView(_ view: PartTextView, context: Context) {
        view.onCopy = copy
        guard view.shown != [title, text] else { return }
        view.shown = [title, text]
        let body: [NSAttributedString.Key: Any] = [.font: UIFont.preferredFont(forTextStyle: .body), .foregroundColor: UIColor.label]
        let all = NSMutableAttributedString(string: text, attributes: body)
        if let title {
            let bold = UIFontMetrics(forTextStyle: .title3).scaledFont(for: .systemFont(ofSize: 20, weight: .semibold))
            all.insert(NSAttributedString(string: title + "\n\n", attributes: [.font: bold, .foregroundColor: UIColor.label]), at: 0)
        }
        view.attributedText = all
    }
}

/// Copying a part of the text is a new copy like any other, so Nearclip makes it itself instead of finding it later.
final class PartTextView: UITextView {
    var onCopy: ((String) -> Void)?
    fileprivate var shown: [String?] = []

    override func copy(_ sender: Any?) {
        guard let range = selectedTextRange, let part = text(in: range), !part.isEmpty else { return }
        onCopy?(part)
        selectedTextRange = nil
    }

    /// Lines as long as they are easy to read, also on a wide iPad.
    override func layoutSubviews() {
        super.layoutSubviews()
        let side = max(20, (bounds.width - 700) / 2), inset = UIEdgeInsets(top: 16, left: side, bottom: 24, right: side)
        if textContainerInset != inset { textContainerInset = inset }
    }
}
