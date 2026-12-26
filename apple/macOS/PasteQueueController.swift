import AppKit
import Carbon.HIToolbox
import NearclipKit
import Observation

/// "Paste in order" (DESIGN.md §9.1): several things are copied one after another and pasted in the same order with the usual
/// keys. Puts the next item of the list on the clipboard as a promise, which tells when an app takes it, and then the one
/// after it. Nothing listens to the keyboard, and no permission is needed.
@MainActor
@Observable
final class PasteQueueController {
    private(set) var isOpen = false
    private(set) var queue = PasteQueue<ClipboardCopy>()
    /// So many pieces of a text are in the list, because it had more than there is room for. Until the first paste (DESIGN.md §11.8).
    private(set) var firstPieces: Int?
    /// Another app reads everything on the clipboard, so that a paste may go unnoticed: the user moves on with Skip.
    private(set) var needsSkip = false

    /// A list ends when nothing happened for this long.
    private static let patience: TimeInterval = 600

    @ObservationIgnored private let model: AppModel
    @ObservationIgnored private let monitor: PasteboardMonitor
    /// What the clipboard held when the list was started.
    @ObservationIgnored private var earlier: ClipboardCopy?
    /// The item that was put on the clipboard last.
    @ObservationIgnored private var offered: PasteQueue<ClipboardCopy>.Item?
    /// Its promise. There is none where another app reads every change: the item is there as it is, and ⌘V itself has to be seen.
    @ObservationIgnored private var promise: ClipboardPromise?
    @ObservationIgnored private var isRead = false
    /// Who asked for the item and what for, until the next one may follow, and the same of the item before.
    @ObservationIgnored private var asked: PastePromise? { didSet { look(often: asked != nil) } }
    @ObservationIgnored private var last: PastePromise?
    @ObservationIgnored private var looking: Timer?
    /// The apps that were in front when somebody asked: since when they run, if they are browsers.
    @ObservationIgnored private var fronts: [pid_t: Date?] = [:]
    /// When Nearclip pressed ⌘V itself.
    @ObservationIgnored private var ownPaste = -Double.infinity
    @ObservationIgnored private var closing: DispatchWorkItem?
    @ObservationIgnored private var idle: Timer?
    @ObservationIgnored private var expiry: Task<Void, Never>?
    @ObservationIgnored private var spoken = ""
    /// Shows and hides the card.
    @ObservationIgnored var onOpen: (() -> Void)?
    @ObservationIgnored var onEnd: (() -> Void)?

    init(model: AppModel, monitor: PasteboardMonitor) {
        self.model = model
        self.monitor = monitor
        monitor.queue = self
    }

    // MARK: Starting and ending

    func toggle() { if isOpen { end() } else { start() } }

    /// Opens an empty list, or one with these items of the history in their order. A list that is open gets them at its end.
    func start(_ items: [ClipItem] = []) {
        open()
        for copy in items.compactMap(copy) { queue.add(copy) }
        changed()
    }

    /// The lines or cells of a text, one paste each (DESIGN.md §11.8).
    func start(splitting item: ClipItem) {
        guard !item.clip.isExpired() else { return }
        let pieces = model.pieces(of: item)
        guard !pieces.isEmpty else { return }
        open()
        let taken = pieces.prefix { queue.add(ClipboardCopy(text: $0, sensitive: item.clip.clip.sensitive, deadline: item.clip.sensitiveDeadline)) }.count
        firstPieces = taken < pieces.count ? taken : nil
        changed()
    }

    private func open() {
        // Something copied just before does not belong to the list.
        monitor.look()
        settle()
        guard !isOpen else { return }
        MacSystem.findPasteKey()
        earlier = monitor.held()
        queue = PasteQueue()
        isOpen = true
        monitor.follow(every: 0.1)
        onOpen?()
    }

    private func copy(_ item: ClipItem) -> ClipboardCopy? {
        let clip = item.clip.clip
        guard !clip.isCode, !item.clip.isExpired() else { return nil }
        return ClipboardCopy(model.filled(model.node.complete(item.clip)), blob: clip.isImage ? model.node.blobData(for: clip.id) : nil, deadline: item.clip.sensitiveDeadline)
    }

    /// The clipboard gets back what it held before. When that is not known, the item that is there stays. Something the user
    /// copied outside of the list is left alone.
    func end() {
        guard isOpen else { return }
        isOpen = false
        monitor.follow(every: 0.4)
        monitor.putBack([earlier, offered?.content].compactMap { $0 }.first { !$0.isOver })
        closing?.cancel()
        idle?.invalidate()
        expiry?.cancel()
        (closing, idle, expiry) = (nil, nil, nil)
        (promise, asked, last, offered, earlier) = (nil, nil, nil, nil, nil)
        (isRead, needsSkip, firstPieces) = (false, false, nil)
        fronts = [:]
        spoken = ""
        onEnd?()
    }

    /// The card is gone. The pictures of a list that is over need no memory.
    func forget() { if !isOpen { queue = PasteQueue() } }

    // MARK: What is copied

    /// Something was copied on this Mac.
    func copied(_ copy: ClipboardCopy) {
        settle()
        // ⌘C pressed twice is one copy.
        let again = queue.items.last.map { !$0.done && $0.content.content == copy.content } ?? false
        if again { queue.resume() } else if !queue.add(copy) { queue.interrupt(.other) }
        changed()
    }

    /// Something was chosen in the history. False when the list is full.
    func chosen(_ copy: ClipboardCopy) -> Bool {
        settle()
        guard queue.add(copy) else { return false }
        changed()
        return true
    }

    /// To be pasted right now, before the rest of the list (a shortcut of a pinned item, DESIGN.md §9.2). When Nearclip pastes
    /// it itself, `pressed` follows.
    func insert(_ item: ClipItem) {
        settle()
        guard let copy = copy(item), queue.addNext(copy) else { return }
        changed()
    }

    /// Nearclip pressed ⌘V, which the keyboard does not show.
    func pressed() {
        guard isOpen else { return }
        ownPaste = ProcessInfo.processInfo.systemUptime
        if isRead { take() }
    }

    /// Something else is on the clipboard now and stays there: a password, files, a code.
    func interrupted(_ reason: PasteQueue<ClipboardCopy>.Interruption) {
        // The next item must not take its place, not even right after a paste.
        if isTaken, asked?.outcome == .pasted { countPaste() }
        letGo()
        queue.interrupt(reason)
        changed()
    }

    // MARK: What the user does on the card

    func skip() { act { queue.skip() } }
    func stepBack() { act { queue.stepBack() } }
    func jump(to id: Int) { act { queue.jump(to: id) } }
    func move(_ id: Int, to place: Int) { act { queue.move(id, to: place) } }
    func remove(_ id: Int) { act { queue.remove(id) } }
    func resume() { act { queue.resume() } }

    private func act(_ change: () -> Void) {
        guard isOpen else { return }
        settle()
        change()
        changed()
    }

    /// Comes after every change of the list.
    private func changed() {
        guard isOpen else { return }
        waitForUser()
        watchDeadlines()
        if queue.doneCount > 0 { firstPieces = nil }
        closing?.cancel()
        closing = nil
        if queue.isFinished {
            let work = DispatchWorkItem { [weak self] in self?.end() }
            closing = work
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5, execute: work)
        } else if queue.items.isEmpty, let offered {
            // Everything was taken out again.
            monitor.putBack([earlier, offered.content].compactMap { $0 }.first { !$0.isOver })
            self.offered = nil
            letGo()
        }
        offer()
        speak()
    }

    /// Ends a list that was forgotten. Every use of the list or its card starts the time anew.
    func waitForUser() {
        idle?.invalidate()
        idle = Timer.scheduledTimer(withTimeInterval: Self.patience, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.end() }
        }
    }

    /// Sensitive text is gone 10 minutes after it was copied, here like everywhere else (PROTOCOL.md §12.6).
    private func watchDeadlines() {
        expiry?.cancel()
        guard let next = queue.items.compactMap(\.content.deadline).min() else { return }
        expiry = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(max(0, next - nowMs())))
            guard !Task.isCancelled, let self else { return }
            self.settle()
            self.queue.removeAll(where: \.isOver)
            if self.offered?.content.isOver == true {
                self.monitor.putBack(self.earlier.flatMap { $0.isOver ? nil : $0 })
                self.offered = nil
            }
            self.changed()
        }
    }

    // MARK: The clipboard

    /// Puts the next item on the clipboard, unless it is there and nobody took it yet. When something was copied that has not
    /// been read, the item waits: reading it brings us back here. It also waits while an app is still at the item before.
    private func offer(again: Bool = false) {
        guard !isTaken, queue.interruption == nil, let next = queue.next else { return }
        if !again, offered?.id == next.id, monitor.hasQueueItem, promise != nil || isRead { return }
        let copy = next.content
        let promise = isRead ? nil : ClipboardPromise(copy) { [weak self] promise, format in
            MainActor.assumeIsolated { self?.requested(format, of: promise) }
        }
        offered = monitor.offer(copy, as: promise) ? next : nil
        self.promise = offered == nil ? nil : promise
        asked = offered == nil ? nil : expect(isRead ? [] : (copy.ownTypes + copy.madeTypes).map(\.rawValue))
        log("offers item \(next.id)\(again ? " again" : "")\(isRead ? " as it is" : "")\(offered == nil ? ", but something was copied" : "")")
    }

    private func expect(_ formats: [String]) -> PastePromise {
        PastePromise(formats: Set(formats), at: ProcessInfo.processInfo.systemUptime, after: asked ?? last)
    }

    private func requested(_ format: String, of promise: ClipboardPromise) {
        let now = ProcessInfo.processInfo.systemUptime, signal = PasteSignal.now
        let front = NSWorkspace.shared.frontmostApplication.map(kind) ?? .other
        log("was asked for \(format)\(promise === self.promise ? "" : " of an earlier item") by \(front), \(signal.words)")
        guard isOpen, promise === self.promise else { return }
        asked?.requested(format, signal, isPaste: now - ownPaste < 1, by: front, at: now)
        // The card shows it right away.
        if asked?.outcome == .pasted, countPaste() { changed() }
    }

    private func kind(of app: NSRunningApplication) -> PastePromise.Front {
        let id = app.processIdentifier, known = fronts[id] ?? (app.isBrowser ? app.started ?? .distantPast : nil)
        fronts[id] = .some(known)
        // A browser has a lot to do in its first minute, and what it does for the first time takes longer.
        return known.map { .browser(isNew: $0.timeIntervalSinceNow > -60) } ?? .other
    }

    /// Looks at the keyboard and the mouse 100 times a second while an item is there: whether ⌘ and V are down, and how long ago the
    /// last key and the last click were. What else is typed is nobody's business.
    private func look(often: Bool) {
        guard often != (looking != nil) else { return }
        looking?.invalidate()
        looking = nil
        guard often else { return }
        let timer = Timer(timeInterval: 0.01, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.look() }
        }
        RunLoop.main.add(timer, forMode: .common)
        looking = timer
    }

    private func look() {
        let now = ProcessInfo.processInfo.systemUptime, signal = PasteSignal.now
        asked?.look(signal, at: now)
        if isRead, !isTaken { watch(signal, at: now) }
        if asked?.isThrough(at: now) == true { conclude() }
    }

    /// Nobody asks for an item any more that another app has read. ⌘V counts instead, from when it was pressed, on a Mac that allows
    /// Nearclip to control the computer. The App Store build is not given that. A paste with the mouse goes unnoticed everywhere.
    private func watch(_ signal: PasteSignal, at now: TimeInterval) {
        if signal.pasteKeyDown != nil, asked?.isPressed == true {
            log("sees ⌘V, \(signal.words)")
            take()
        } else if !needsSkip, signal.pasteKeyDown == nil || asked?.isClicked(signal, at: now) == true {
            needsSkip = true
            speak()
        }
    }

    private func take() {
        asked?.requested("", .now, isPaste: true, at: ProcessInfo.processInfo.systemUptime)
        needsSkip = false
        if countPaste() { changed() }
    }

    /// Another app answered the item with a version of its own. That counts like reading it.
    func overwritten() {
        guard promise != nil else { return }
        log("was overwritten")
        asked?.read(at: ProcessInfo.processInfo.systemUptime)
        conclude()
    }

    /// An app is at the item.
    private var isTaken: Bool { asked?.isAsked == true }

    /// Everything else that happens comes after an app is through with the item, so that no paste is lost.
    private func settle() {
        if isTaken { conclude() }
    }

    private func letGo() {
        last = asked ?? last
        (promise, asked) = (nil, nil)
    }

    /// The item on the clipboard was pasted. False when that is known already.
    @discardableResult
    private func countPaste() -> Bool {
        guard let offered, offered.id == queue.nextId else { return false }
        ownPaste = -.infinity
        queue.pasted()
        return true
    }

    /// The app is through. What follows depends on what it was at.
    private func conclude() {
        guard let outcome = asked?.outcome else { return }
        log("takes that as \(outcome)")
        letGo()
        switch outcome {
        case .pasted:
            if countPaste() { changed() } else { offer() }
        case .again:
            offer(again: true)
        case .unnoticed:
            // The item stays as it is.
            isRead = true
            asked = expect([])
        }
    }

    // MARK: VoiceOver

    /// "2 of 4 pasted".
    var progress: String { String(localized: "\(String(queue.doneCount)) of \(String(queue.items.count)) pasted") }

    /// Development only: when an app asked for the item and what was made of it, in the file NC_QUEUE_LOG names.
    /// tools/acceptance/mac_ci.py puts it next to what the other program saw.
    private func log(_ what: @autoclosure () -> String) {
        #if DEBUG
        guard let path = ProcessInfo.processInfo.environment["NC_QUEUE_LOG"], let file = fopen(path, "a") else { return }
        fputs("\(nowMs()) \(what())\n", file)
        fclose(file)
        #endif
    }

    /// The card never takes the focus, so VoiceOver says what it shows.
    private func speak() {
        guard NSWorkspace.shared.isVoiceOverEnabled else { return }
        let text: String
        switch queue.interruption {
        case _ where queue.isFinished: text = String(localized: "All pasted")
        case .files?: text = String(localized: "Only text and images can be added.")
        case .other? where !queue.items.isEmpty: text = String(localized: "Something else is on the clipboard.")
        case _ where queue.items.isEmpty: text = String(localized: "Copy several things one after another. Each paste takes the next one.")
        case _ where needsSkip: text = String(localized: "Another app reads the clipboard too, so Nearclip can’t tell when you paste. Press Skip after each paste.")
        case _ where firstPieces != nil: text = String(localized: "Only the first \(String(firstPieces ?? 0)) are in the list.")
        default: text = progress
        }
        guard text != spoken else { return }
        spoken = text
        NSAccessibility.post(element: NSApp as Any, notification: .announcementRequested,
                             userInfo: [.announcement: text, .priority: NSAccessibilityPriorityLevel.high.rawValue])
    }
}

extension PasteSignal {
    /// The keyboard and the mouse as they are now.
    @MainActor static var now: PasteSignal {
        func since(_ type: CGEventType) -> TimeInterval { CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: type) }
        func count(_ type: CGEventType) -> Int { Int(CGEventSource.counterForEventType(.combinedSessionState, eventType: type)) }
        // First of all: a key that is pressed in between is looked at twice then, and not missed.
        let keyPresses = count(.keyDown)
        return PasteSignal(commandDown: NSEvent.modifierFlags.contains(.command),
                           pasteKeyDown: MacSystem.isAccessibilityTrusted ? CGEventSource.keyState(.combinedSessionState, key: MacSystem.pasteKey) : nil,
                           keysHidden: IsSecureEventInputEnabled(), sinceKey: since(.keyDown), sinceKeyUp: since(.keyUp), sinceModifier: since(.flagsChanged),
                           sinceClick: since(.leftMouseUp), sinceOtherClick: min(since(.rightMouseUp), since(.otherMouseUp)),
                           sinceButtonDown: min(since(.leftMouseDown), since(.rightMouseDown), since(.otherMouseDown)),
                           keyPresses: keyPresses, modifierChanges: count(.flagsChanged))
    }

    /// For the log.
    var words: String {
        func ms(_ since: TimeInterval) -> Int { Int(min(since, 99) * 1000) }
        return "⌘ \(commandDown ? "down" : "up"), V \(pasteKeyDown.map { $0 ? "down" : "up" } ?? "unknown"), key \(keyPresses) \(ms(sinceKey)) ms ago, up \(ms(sinceKeyUp)), modifier \(modifierChanges) \(ms(sinceModifier))\(keysHidden ? ", keys hidden" : "")"
    }
}

extension NSRunningApplication {
    /// It shows web pages: it opens links, or there is a Chrome in it, as in everything made with Electron.
    var isBrowser: Bool {
        guard let app = bundleURL?.standardizedFileURL else { return false }
        if NSWorkspace.shared.urlsForApplications(toOpen: URL(string: "https://example.com")!).contains(where: { $0.standardizedFileURL == app }) { return true }
        // "Electron Framework.framework", "Google Chrome Framework.framework" and so on. Those of other apps have no space in their names.
        let frameworks = try? FileManager.default.contentsOfDirectory(atPath: app.appending(path: "Contents/Frameworks").path)
        return frameworks?.contains { $0.hasSuffix(" Framework.framework") } == true
    }

    /// Since when it runs.
    var started: Date? {
        if let launchDate { return launchDate }
        // The system only knows that of apps that it has started itself.
        var process = kinfo_proc(), size = MemoryLayout<kinfo_proc>.stride, name = [CTL_KERN, KERN_PROC, KERN_PROC_PID, processIdentifier]
        guard sysctl(&name, UInt32(name.count), &process, &size, nil, 0) == 0, size > 0 else { return nil }
        return Date(timeIntervalSince1970: TimeInterval(process.kp_proc.p_starttime.tv_sec))
    }
}

extension NSEvent {
    /// The letter of a key pressed with ⌘, also while a Korean or Japanese input method is active.
    var commandKey: String? { characters(byApplyingModifiers: .command)?.lowercased() }
}
