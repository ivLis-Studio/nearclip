import Foundation

/// "Paste in order" (DESIGN.md §9.1): things copied one after another, and which of them the next paste takes. Only the
/// rules, without any system calls: the app holds the clipboard, the clock and the card, and tells this what happened.
public struct PasteQueue<Content> {
    public struct Item: Identifiable {
        public let id: Int
        public var content: Content
        /// Pasted or skipped.
        public fileprivate(set) var done = false
    }

    /// What is on the clipboard instead of the next item: something that is not added to the list.
    public enum Interruption: Equatable, Sendable {
        /// A password, a verification code, or a copy from an app on the ignore list.
        case other
        case files
    }

    public static var limit: Int { 50 }

    public private(set) var items: [Item] = []
    /// The item the clipboard holds; nil while nothing is left to paste.
    public private(set) var nextId: Int?
    public private(set) var interruption: Interruption?
    /// What was pasted or skipped, the latest last: a step back takes that one again, also after a jump.
    private var trail: [Int] = []
    private var lastId = 0

    public init() {}

    public var next: Item? { nextIndex.map { items[$0] } }
    public var nextIndex: Int? { nextId.flatMap(index) }
    public var doneCount: Int { items.lazy.filter(\.done).count }
    /// Everything in it was pasted or skipped.
    public var isFinished: Bool { !items.isEmpty && nextId == nil }
    public var canStepBack: Bool { !trail.isEmpty }

    private func index(_ id: Int) -> Int? { items.firstIndex { $0.id == id } }

    /// The first item left at or after this place, else the first one left at all: what was jumped over is not forgotten.
    private func left(from place: Int) -> Int? {
        (items[min(place, items.count)...].first { !$0.done } ?? items.first { !$0.done })?.id
    }

    /// Something was copied: it goes to the end, and an interruption is over. False when the list is full of items that are
    /// still to be pasted; done ones make room.
    @discardableResult
    public mutating func add(_ content: Content) -> Bool {
        guard makeRoom() else { return false }
        lastId += 1
        items.append(Item(id: lastId, content: content))
        if nextId == nil { nextId = lastId }
        interruption = nil
        return true
    }

    /// Something to paste right now, before the rest of the list.
    @discardableResult
    public mutating func addNext(_ content: Content) -> Bool {
        guard makeRoom() else { return false }
        lastId += 1
        items.insert(Item(id: lastId, content: content), at: nextIndex ?? items.count)
        nextId = lastId
        interruption = nil
        return true
    }

    private mutating func makeRoom() -> Bool {
        guard items.count >= Self.limit else { return true }
        guard let place = items.firstIndex(where: \.done) else { return false }
        let id = items.remove(at: place).id
        trail.removeAll { $0 == id }
        return true
    }

    /// The next item was pasted.
    public mutating func pasted() {
        guard interruption == nil, let place = nextIndex else { return }
        items[place].done = true
        trail.append(items[place].id)
        nextId = left(from: place + 1)
    }

    /// The next item is not wanted, or was pasted without anybody noticing.
    public mutating func skip() {
        interruption = nil
        pasted()
    }

    /// The item pasted or skipped last is the next one again.
    public mutating func stepBack() {
        guard let id = trail.last else { return }
        jump(to: id)
    }

    /// This item is the next one, also when it was pasted before.
    public mutating func jump(to id: Int) {
        guard let place = index(id) else { return }
        items[place].done = false
        trail.removeAll { $0 == id }
        nextId = id
        interruption = nil
    }

    /// Moves an item that is not done to a place in the list, counted without it. Items pasted at the beginning stay on top.
    /// What is put right before the next item comes before it, and what takes the place of the next item follows it.
    public mutating func move(_ id: Int, to place: Int) {
        guard let from = index(id), !items[from].done, let next = nextIndex else { return }
        let item = items.remove(at: from)
        let to = min(max(place, items.prefix { $0.done }.count), items.count)
        items.insert(item, at: to)
        guard to != from else { return }
        if from == next {
            if to > from { nextId = left(from: from) }
        } else if to == (from < next ? next - 1 : next) {
            nextId = id
        }
    }

    /// Takes an item that is not done out of the list.
    public mutating func remove(_ id: Int) {
        guard let place = index(id), !items[place].done else { return }
        items.remove(at: place)
        if nextId == id { nextId = left(from: place) }
    }

    /// Something that is not added is on the clipboard now.
    public mutating func interrupt(_ reason: Interruption) { interruption = reason }

    /// "Continue with the list".
    public mutating func resume() { interruption = nil }

    /// Takes out what must not be kept any longer, done or not.
    public mutating func removeAll(where isOver: (Content) -> Bool) {
        while let place = items.firstIndex(where: { isOver($0.content) }) {
            let id = items.remove(at: place).id
            trail.removeAll { $0 == id }
            if nextId == id { nextId = left(from: place) }
        }
    }
}

/// What it means that an app asked for the item on the clipboard (DESIGN.md §9.1, "Noticing a paste"). The system says that
/// somebody asks, not who and why; the keyboard and the mouse tell a paste from an app that reads every change.
public struct PasteSignal: Equatable, Sendable {
    /// ⌘ is down.
    public var commandDown: Bool
    /// V is down; nil when the system does not say so, as without the permission to control the computer.
    public var pasteKeyDown: Bool?
    /// The app in front has the keyboard to itself, as every password field does: the times of the keys stand still.
    public var keysHidden: Bool
    /// Seconds since the last key was pressed and since one was let go, since a modifier key last went down or up, since the last
    /// left click and since the last one with another button, which both end with the button up, and since any of them went down.
    public var sinceKey, sinceKeyUp, sinceModifier, sinceClick, sinceOtherClick, sinceButtonDown: TimeInterval
    /// How often a key was pressed, and how often a modifier key has gone down or up, counted by the system.
    public var keyPresses, modifierChanges: Int

    public init(commandDown: Bool, pasteKeyDown: Bool? = nil, keysHidden: Bool = false, sinceKey: TimeInterval, sinceKeyUp: TimeInterval = .infinity,
                sinceModifier: TimeInterval = .infinity, sinceClick: TimeInterval, sinceOtherClick: TimeInterval = .infinity, sinceButtonDown: TimeInterval = .infinity,
                keyPresses: Int = 0, modifierChanges: Int = 0) {
        self.commandDown = commandDown; self.pasteKeyDown = pasteKeyDown; self.keysHidden = keysHidden
        self.sinceKey = sinceKey; self.sinceKeyUp = sinceKeyUp; self.sinceModifier = sinceModifier
        self.sinceClick = sinceClick; self.sinceOtherClick = sinceOtherClick; self.sinceButtonDown = sinceButtonDown
        self.keyPresses = keyPresses; self.modifierChanges = modifierChanges
    }

    /// ⌘ and V are down. Where the keys are hidden, ⌘ is all there is to see without permission.
    var isPaste: Bool { commandDown && (pasteKeyDown ?? keysHidden) }

    /// Whether the last key, which nobody has looked at yet, may have been V together with ⌘: when it is V and still down, is up again
    /// already, or the system does not say. `before`: what was seen last.
    func mayBePaste(after before: PasteSignal?) -> Bool {
        guard pasteKeyDown != false || sinceKeyUp < sinceKey else { return false }
        guard sinceModifier < sinceKey else { return commandDown }
        // ⌘ was down before the key, or went down and up again with it. A letter followed by ⇧ or ⌘ is no paste.
        guard let before else { return true }
        return before.commandDown || modifierChanges - before.modifierChanges >= (commandDown ? 3 : 2)
    }

    /// Whether the user pressed a key or clicked at all in the last `age` seconds.
    public func isUser(age: TimeInterval) -> Bool { min(sinceKey, sinceClick, sinceOtherClick) < age }
}

/// One item on the clipboard as a promise: collects who asks for its formats and says when they are through and what follows.
public struct PastePromise {
    /// The app in front when somebody asks. One like TextEdit is through with the item when it has asked for it. A browser, or an app made with one, asks
    /// in one process and pastes in another, which reads the item again when its page gets to that.
    public enum Front: Equatable, Sendable { case browser(isNew: Bool), other }

    public enum Outcome: Equatable, Sendable {
        /// It was pasted.
        case pasted
        /// Another app read it. A paste of what it has now would go unnoticed, so the item is promised again.
        case again
        /// An app reads every promise at once. The item stays as it is, and the user says when it was pasted.
        case unnoticed
    }

    /// Formats nobody has asked for yet.
    private var left: Set<String>
    /// Another app has read the item already. Nobody asks for it any more, and only the keys tell of a paste.
    private let isRead: Bool
    private let since: TimeInterval
    /// When ⌘V was last pressed, from when on that pastes this item, and when somebody last looked and saw what.
    private var pressed: TimeInterval
    private let keysFrom: TimeInterval
    private var looked: TimeInterval
    private var seen: PasteSignal?
    /// When an app last asked for the item, and what the user has done since.
    private var asked: TimeInterval?
    private var releasedCommand = false
    private var needsNext = false
    private var isPasted = false
    /// It was pasted in a browser that has only just been started or is busy: that one took more than 0.1 s from ⌘V until it asked, and others need 0.02 s.
    private var isSlow = false
    private var quickRead = false
    /// How many promises in a row another app read right away, without a paste in between.
    private let reads: Int

    /// `formats`: none for an item that is there as it is, because another app has read it. `after`: the promise before this one.
    public init(formats: Set<String>, at now: TimeInterval, after previous: PastePromise? = nil) {
        left = formats
        isRead = formats.isEmpty
        since = now
        reads = previous.map { $0.quickRead && !$0.isPasted ? $0.reads + 1 : 0 } ?? 0
        pressed = previous?.pressed ?? -.infinity
        looked = previous?.looked ?? now
        seen = previous?.seen
        // ⌘V pressed again right after a paste may be what made room for this item (look).
        let taken = previous.flatMap { $0.isPasted ? $0.asked : nil } ?? -.infinity
        keysFrom = now - taken <= (previous?.isSlow == true ? 1.6 : 0.6) ? taken : now
    }

    /// The keyboard and the mouse now, many times a second. An app that is busy asks for the item when ⌘ is up again, or after the
    /// next key, and then nothing would tell any more that it was pasted. Afterwards this sees the next paste coming: ⌘ goes down
    /// again or stays down when V is up, or there is a click.
    public mutating func look(_ signal: PasteSignal, at now: TimeInterval) {
        let key = now - signal.sinceKey
        // Whether nobody has looked at the last key yet. The times alone do not always say so: the clock is read a little before the keys,
        // and longer before them on a busy Mac, so that a new key can seem to be from before the last look. After a password field the count
        // has caught up with everything that was typed there, which was no paste.
        let isNew = key > looked || seen.map { !$0.keysHidden && $0.keyPresses != signal.keyPresses } == true
        if signal.isPaste && seen?.isPaste != true { pressed = now } else if isNew && signal.mayBePaste(after: seen) { pressed = max(pressed, key) }
        (looked, seen) = (now, signal)
        guard let asked else { return }
        if !signal.commandDown {
            releasedCommand = true
        } else if releasedCommand || signal.sinceKey < now - asked || !isSlow && signal.sinceKeyUp < signal.sinceKey && signal.sinceKeyUp >= 0.06 {
            needsNext = true
        }
        if min(signal.sinceClick, signal.sinceOtherClick, signal.sinceButtonDown) < now - asked { needsNext = true }
    }

    /// An app asks for a format. Keys and clicks from before do not count: they belong to the copy or the paste that brought the
    /// item there. A right click opens a menu, for which some apps already look at the clipboard.
    /// `isPaste`: that is known already, because Nearclip pressed the keys itself or saw them.
    public mutating func requested(_ format: String, _ signal: PasteSignal, isPaste: Bool = false, by front: Front = .other, at now: TimeInterval) {
        look(signal, at: now)
        left.remove(format)
        let isFirst = asked == nil
        asked = now
        // Programs that read every change do so at once. What comes later, while the keys are hidden, is a paste.
        let isLate = signal.keysHidden && signal.pasteKeyDown == nil && now - since > 0.5
        if isPressed && now - pressed <= 0.5 || isPaste || isLate || isFirst && isSlowPaste(signal, at: now) || signal.sinceClick <= 1 && signal.sinceClick < now - since {
            if isFirst, case .browser(let isNew) = front, isNew || isPressed && now - pressed > 0.1 { isSlow = true }
            isPasted = true
        } else {
            read(at: now)
        }
    }

    /// A browser that has just been started can take more than a second until it asks for what is pasted. That counts when ⌘V was pressed for this item, nobody
    /// else has asked for it or reads every item, and no other key or click came since.
    private func isSlowPaste(_ signal: PasteSignal, at now: TimeInterval) -> Bool {
        pressed > since && now - pressed <= 1.5 && reads == 0 && now - signal.sinceKey <= pressed + 0.05 && min(signal.sinceClick, signal.sinceOtherClick) > now - pressed
    }

    /// Another app read the item, or answered it with a version of its own, for example without the formats.
    public mutating func read(at now: TimeInterval) {
        if now - since <= 2 { quickRead = true }
    }

    /// An app asked for the item.
    public var isAsked: Bool { asked != nil }

    /// ⌘V was pressed for the item. That is all there is to see where another app has read it already.
    public var isPressed: Bool { pressed > keysFrom }

    /// Whether the item may have been pasted with the mouse, which nobody notices where another app has read it already: there was a
    /// click, and no ⌘V followed.
    public func isClicked(_ signal: PasteSignal, at now: TimeInterval) -> Bool {
        !isPressed && signal.sinceClick >= 1.5 && signal.sinceClick < now - since
    }

    /// Whether the next item can take the place of this one. The system only tells of the first time a format is read, and Chrome
    /// reads it again for the page, up to 0.3 s later on a slow Mac. It would get the next item then, or nothing at all while that
    /// is being put there. So this one stays until somebody needs the next one, and longer in a browser that is slow: the page of
    /// a Chrome that was just starting came 0.6 s after the first request. Where nobody asks, all of it counts from ⌘V, and an app
    /// may need 0.3 s until it looks at the clipboard at all.
    public func isThrough(at now: TimeInterval) -> Bool {
        guard let asked else { return false }
        return now - asked >= (isPasted ? (!needsNext ? (isSlow ? 1.5 : 0.5) : isRead ? 0.3 : 0.12) : (left.isEmpty ? 0.08 : 0.2))
    }

    public var outcome: Outcome { isPasted ? .pasted : (quickRead && reads >= 1 ? .unnoticed : .again) }
}
