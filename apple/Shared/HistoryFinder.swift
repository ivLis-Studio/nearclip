import Foundation
import NearclipKit
import Observation

/// What is found out about a text once and is then remembered as long as the app runs: whether it is a link, and what else it is
/// (PROTOCOL.md §16.5). Any thread.
final class ClipFacts: @unchecked Sendable {
    static let shared = ClipFacts()
    private let lock = NSLock()
    private var links: [Int: Bool] = [:]
    private var kinds: [Int: [TextKind]] = [:]

    func isLink(_ sc: StoredClip) -> Bool {
        guard sc.clip.isText else { return false }
        return known(\.links, sc) { ClipContent.of(sc.clip).isLink }
    }

    func kinds(of sc: StoredClip) -> [TextKind] {
        guard sc.clip.isText else { return [.image] }
        return known(\.kinds, sc) { TextKinds.of(sc.clip.text ?? "") }
    }

    private func known<T>(_ path: ReferenceWritableKeyPath<ClipFacts, [Int: T]>, _ sc: StoredClip, _ find: () -> T) -> T {
        let id = sc.contentId
        lock.lock()
        let there = self[keyPath: path][id]
        lock.unlock()
        if let there { return there }
        let found = find()
        lock.lock()
        // More than a history has: most of them are gone by now.
        if self[keyPath: path].count > 30_000 { self[keyPath: path] = [:] }
        self[keyPath: path][id] = found
        lock.unlock()
        return found
    }

    /// Finds it out for many items before anybody asks.
    func prepare(_ history: [StoredClip]) {
        DispatchQueue.global(qos: .utility).async { [self] in
            for sc in history { _ = (isLink(sc), kinds(of: sc)) }
        }
    }
}

/// The items of the filters and of the search (PROTOCOL.md §15.4, §16.7). A list is drawn again and again, so answers are kept until something changes.
/// The search goes through all texts, on all processors at once. When that takes longer than a list can wait, the list shows what the last search found
/// and a moment later the new answer.
@MainActor
@Observable
final class HistoryFinder {
    struct Question: Hashable {
        var filter: HistoryFilter
        var query: String
        var scope: HistoryScope
    }

    /// Goes up with an answer that a list did not wait for.
    private(set) var arrivals = 0
    @ObservationIgnored private var version = -1
    @ObservationIgnored private var answers: [Question: [ClipItem]] = [:]
    @ObservationIgnored private var search: Search?
    /// What the last search found.
    @ObservationIgnored private var last: (question: Question, items: [ClipItem])?
    /// Less than a frame.
    private static let patience = 0.012

    func items(_ question: Question, of model: AppModel) -> [ClipItem] {
        _ = arrivals
        if version != model.version {
            version = model.version
            answers = [:]
            stop()
        }
        let found = answers[question] ?? find(question, model)
        // Codes and sensitive text are gone before the engine's next sweep (PROTOCOL.md §11, §12.6).
        let now = nowMs()
        guard let end = model.firstEnd, end <= now else { return found }
        return found.filter { !$0.clip.isExpired(at: now) }
    }

    private func find(_ question: Question, _ model: AppModel) -> [ClipItem] {
        var all = question
        all.query = ""
        let wanted = HistorySearch(question.query)
        guard !wanted.isEmpty else {
            stop()
            last = nil
            return answers[all] ?? shown(all, model)
        }
        if search?.question != question {
            stop()
            let search = Search(question, wanted, items: answers[all] ?? shown(all, model), names: model.sourceNames, revealed: model.revealed, readsImages: model.settings.searchImages)
            self.search = search
            search.start { [weak self] in
                guard let self, self.search === search else { return }
                self.finish(search)
                self.arrivals += 1
            }
        }
        let earlier = last.flatMap { $0.question.filter == question.filter && $0.question.scope == question.scope ? $0.items : nil }
        guard let search, search.wait(earlier == nil ? 0.15 : Self.patience) else { return earlier ?? [] }
        finish(search)
        return search.found
    }

    /// Waits for the answer to the last question, because the user has chosen something from it. true when the lists did not have it yet.
    @discardableResult
    func settle() -> Bool {
        guard let search, search.wait(5) else { return false }
        finish(search)
        arrivals += 1
        return true
    }

    private func finish(_ search: Search) {
        self.search = nil
        // Of the searches one is enough: each letter typed is another one.
        answers = answers.filter(\.key.query.isEmpty)
        answers[search.question] = search.found
        last = (search.question, search.found)
    }

    private func stop() {
        search?.cancel()
        search = nil
    }

    private func shown(_ question: Question, _ model: AppModel) -> [ClipItem] {
        let scope = question.scope, facts = ClipFacts.shared
        var items = scope.narrowsClips ? model.rows(in: scope) : model.items
        switch question.filter {
        case .all: break
        case .text: items.keep { $0.clip.clip.isText && !facts.isLink($0.clip) }
        case .links: items.keep { facts.isLink($0.clip) }
        case .images: items.keep { $0.clip.clip.isImage }
        case .pinned: items.keep(\.pinned)
        }
        if let kind = scope.kind { items.keep { !model.isMasked($0) && facts.kinds(of: $0.clip).contains(kind) } }
        // A few are enough, and each can be large.
        if answers.count > 6 { answers = [:] }
        answers[question] = items
        return items
    }

    /// One search through a list of items.
    private final class Search: @unchecked Sendable {
        let question: Question
        private let wanted: HistorySearch
        private let items: [ClipItem]
        private let names: SourceNames
        private let revealed: Set<String>
        private let readsImages: Bool
        private let image = String(localized: "Image")
        private let done = DispatchGroup()
        private let lock = NSLock()
        private var ranks: [HistorySearch.Rank?]
        private var isCancelled = false
        private(set) var found: [ClipItem] = []

        init(_ question: Question, _ wanted: HistorySearch, items: [ClipItem], names: SourceNames, revealed: Set<String>, readsImages: Bool) {
            (self.question, self.wanted, self.items, self.names, self.revealed, self.readsImages) = (question, wanted, items, names, revealed, readsImages)
            ranks = Array(repeating: nil, count: items.count)
        }

        func start(_ finished: @escaping @MainActor () -> Void) {
            done.enter()
            DispatchQueue.global(qos: .userInitiated).async { [self] in
                let part = 64
                DispatchQueue.concurrentPerform(iterations: (items.count + part - 1) / part) { n in
                    lock.lock()
                    let isOver = isCancelled
                    lock.unlock()
                    if isOver { return }
                    let range = n * part..<min((n + 1) * part, items.count), some = items[range].map(rank)
                    lock.lock()
                    ranks.replaceSubrange(range, with: some)
                    lock.unlock()
                }
                // The best ones first, and within that as they were.
                found = HistorySearch.Rank.allCases.flatMap { rank in ranks.indices.filter { ranks[$0] == rank }.map { items[$0] } }
                done.leave()
                DispatchQueue.main.async { MainActor.assumeIsolated(finished) }
            }
        }

        func wait(_ seconds: TimeInterval) -> Bool { done.wait(timeout: .now() + seconds) == .success }

        func cancel() {
            lock.lock()
            isCancelled = true
            lock.unlock()
        }

        private func rank(_ item: ClipItem) -> HistorySearch.Rank? {
            let sc = item.clip, clip = sc.clip, isMasked = clip.isSensitive && !revealed.contains(item.id)
            // The text comes last, because it can be long. A masked item is found by what it shows.
            let fields = [names.of(sc), clip.app, sc.title, item.folder, clip.isImage ? image : nil, readsImages ? sc.imageText : nil,
                          isMasked ? nil : Self.legibleAddress(sc), isMasked ? AppModel.maskedTitle(clip) : clip.text]
            return wanted.rank(keywords: item.keywords, fields: fields.compactMap { $0 }, kinds: isMasked ? [.text] : ClipFacts.shared.kinds(of: sc), at: sc.orderingTs)
        }

        /// A link with letters in place of their codes (PROTOCOL.md §15.4); nil when that is no other text.
        private static func legibleAddress(_ sc: StoredClip) -> String? {
            guard let text = sc.clip.text, text.utf8.count <= 10_000, text.utf8.contains(UInt8(ascii: "%")), ClipFacts.shared.isLink(sc) else { return nil }
            return LinkTitles.legible(text)
        }
    }
}

/// The names of the devices that things were copied on.
struct SourceNames: Sendable {
    var own: String
    var ownId: String
    var members: [String: String]
    var other = String(localized: "Another device")

    func of(_ sc: StoredClip) -> String {
        if sc.clip.src == ownId { return own }
        return members[sc.clip.src] ?? sc.srcName ?? other
    }
}

private extension Array {
    mutating func keep(_ fits: (Element) -> Bool) { removeAll { !fits($0) } }
}

extension StoredClip {
    /// When a verification code or a sensitive text is over; nil for everything else.
    var end: Int64? {
        guard clip.isCode else { return sensitiveDeadline }
        return clip.isExpired() ? 0 : clip.ts + Clip.codeLifetime
    }
}

extension MemberRecord {
    /// It has a version from before 1.9, which knows nothing of PROTOCOL.md §16.
    var isOlder: Bool { GroupRules.isOlder(app, than: "1.9") }
}
