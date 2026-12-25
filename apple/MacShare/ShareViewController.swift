import AppKit
import SwiftUI

/// The share extension of the Mac app (DESIGN.md §9.15): a small window with what is shared and where it can go. Nearclip itself does
/// the sending, so this one needs neither the history nor the network.
final class ShareViewController: NSViewController {
    private let sharing = Sharing()
    /// As large as what is in it, and what the window was last asked for.
    private var size = CGSize.zero, asked = CGSize.zero
    /// While the window opens or changes.
    private var moving: DispatchWorkItem?
    private var isOpen = false

    override func loadView() {
        view = NSHostingView(rootView: ShareView(sharing: sharing).onGeometryChange(for: CGSize.self) { $0.size } action: { [weak self] in
            self?.size = $0
            self?.resize()
        }
        // What does not fit for a moment is cut off at the bottom.
        .frame(maxHeight: .infinity, alignment: .top))
        size = view.fittingSize
        resize()
        // The next change waits until the window is open, or for as long as that takes at most.
        wait(3)
        quitIfLost()
    }

    /// Now and then macOS loses a window while it opens it. The other program then waits for ever with its own window locked, and hears nothing from here but the
    /// end of this process. After that it can share again. macOS itself gives an extension that does not start the same 5 seconds.
    private func quitIfLost() {
        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in
            guard let self, !isOpen else { return }
            // The process serves all windows of that program, and somebody may be using another one.
            if NSApp.windows.contains(where: \.isVisible) { return quitIfLost() }
            sharing.cancel()
            exit(0)
        }
    }

    /// The system makes the window as large as the controller says and puts it in the middle, but leaves the view as large as it is.
    /// While the window opens or changes it does not listen, so one change waits for the other.
    private func resize() {
        guard moving == nil else { return }
        let isNew = asked != size
        asked = size
        view.setFrameSize(size)
        preferredContentSize = size
        if isNew, view.window != nil { wait() }
    }

    private func wait(_ seconds: Double = 0.6) {
        moving?.cancel()
        let over = DispatchWorkItem { [weak self] in
            self?.moving = nil
            self?.resize()
        }
        moving = over
        DispatchQueue.main.asyncAfter(deadline: .now() + seconds, execute: over)
    }

    override func viewDidAppear() {
        super.viewDidAppear()
        isOpen = true
        wait()
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        sharing.onClose = { [weak self] sent in
            if sent {
                self?.extensionContext?.completeRequest(returningItems: nil)
            } else {
                self?.extensionContext?.cancelRequest(withError: CocoaError(.userCancelled))
            }
        }
        sharing.start(extensionContext?.inputItems as? [NSExtensionItem] ?? [])
    }
}
