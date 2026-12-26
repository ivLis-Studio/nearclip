import Foundation

/// What a device still gets of the earlier history of another one (PROTOCOL.md §16.3). It lives as long as the session.
final class HistoryCatchUp {
    /// What the other device has in all; nil when it was asked without an inventory.
    let all: String?
    /// The days that are left, newest first; nil until the answer is here.
    var days: [DayDigest]?
    /// The days being compared, and the clips that were requested from them.
    var asked: [Int64: String] = [:]
    /// The ones of them whose clips are not all named yet.
    var open = Set<Int64>()
    var wanted: [String] = []
    var mark = 0
    /// Requested clips that have not come yet, and the ones that came and that the app has not heard of.
    var missing = Set<String>()
    var arrived: [StoredClip] = []
    var progress = HistoryProgress(received: 0, total: 0)
    var reported = Date.distantPast
    var isNew = false

    init(all: String?) { self.all = all }
}

extension NearclipNode {
    /// Days that are looked at, and that are asked for at once with at most so many clips.
    static let maxDays = 5000
    static let daysAtOnce = 14
    static let clipsAtOnce = 1000
    static let maxDayEntries = 1000

    /// Everything a device could get as history, day by day.
    private func days(for s: PeerSession) -> HistoryDays { HistoryDays(offered(to: s).map { (id: $0.id, ts: $0.clip.ts) }) }

    private func offered(to s: PeerSession) -> [StoredClip] {
        let now = currentMs()
        return store.history.filter { !$0.isExpired(at: now) && (!$0.clip.isImage || ($0.clip.size ?? 0) <= Self.automaticTransferLimit) && canSend($0, to: s) }
    }

    /// One value for all of it, for an inventory.
    func wholeHistory(for s: PeerSession) -> String? { s.supportsDays ? days(for: s).all : nil }

    /// Looks for what is missing here when the other device does not have the same, and it is not what was compared the last time.
    func compareHistory(_ all: String?, with s: PeerSession) {
        guard s.supportsDays, let pid = s.peerId, online[pid] === s, s.catchUp == nil else { return }
        if let all, finishedDays[pid]?.all == all || days(for: s).all == all { return }
        s.catchUp = HistoryCatchUp(all: all)
        s.sendJSON(WantDaysMsg())
    }

    /// The whole history of the other devices, for one that joined without it (§6.2, §16.3). false without a device that has it.
    @discardableResult
    public func getWholeHistory() -> Bool {
        queue.sync {
            let able = online.values.filter { $0.isMember && $0.supportsDays }
            guard !able.isEmpty else { return false }
            if ownRecord.historyToken != nil {
                var me = ownRecord
                me.historyToken = nil
                me.updatedAt = timeOfChange(after: me.updatedAt)
                store.members[deviceId] = me
                store.saveSoon()
                for s in online.values where s.isMember { s.sendJSON(MembersMsg(members: [me])) }
                emit(.membersChanged(memberList()))
            }
            for s in able { compareHistory(nil, with: s) }
            return true
        }
    }

    // MARK: Asked by another device

    func receiveWantDays(_ m: WantDaysMsg, from s: PeerSession) {
        guard s.supportsDays, let pid = s.peerId, online[pid] === s else { return }
        guard let list = m.list else {
            s.sendJSON(DaysMsg(items: Array(days(for: s).items.prefix(Self.maxDays))))
            return
        }
        let wanted = Set(list.prefix(100))
        let clips = Dictionary(grouping: offered(to: s).filter { wanted.contains(HistoryDays.of($0.clip.ts)) }) { HistoryDays.of($0.clip.ts) }
        for d in wanted.sorted(by: >) {
            let entries = (clips[d] ?? []).map { inventoryEntry($0, for: s) }
            for start in stride(from: 0, through: max(0, entries.count - 1), by: Self.maxDayEntries) {
                let end = min(start + Self.maxDayEntries, entries.count)
                s.sendJSON(DayMsg(d: d, clips: Array(entries[start..<end]), last: end == entries.count ? true : nil))
            }
        }
    }

    // MARK: Answers

    func receiveDays(_ m: DaysMsg, from s: PeerSession) {
        guard let catchUp = s.catchUp, catchUp.days == nil, let pid = s.peerId else { return }
        let own = Dictionary(uniqueKeysWithValues: days(for: s).items.map { ($0.d, $0) }), finished = finishedDays[pid]?.days ?? [:], now = currentMs()
        // A day more, because its clips can have been copied by another clock.
        let cutoffs = [false, true].map { store.cutoff(image: $0, now: now) ?? 0 }, first = HistoryDays.of(max(0, cutoffs.min()!)) - 1
        var known = Set<Int64>()
        catchUp.days = (m.items ?? []).prefix(Self.maxDays).filter { $0.d >= max(0, first) && $0.n > 0 && known.insert($0.d).inserted && $0.x != own[$0.d]?.x && $0.x != finished[$0.d] }
            .sorted { $0.d > $1.d }
        catchUp.progress.total = catchUp.days!.reduce(0) { $0 + max(0, min($1.n, 100_000) - (own[$1.d]?.n ?? 0)) }
        askForDays(catchUp, from: s)
    }

    private func askForDays(_ catchUp: HistoryCatchUp, from s: PeerSession) {
        guard let pid = s.peerId, var left = catchUp.days else { return }
        guard !left.isEmpty else {
            finishedDays[pid, default: (nil, [:])].all = catchUp.all
            s.catchUp = nil
            report(catchUp, from: pid)
            emit(.historyProgress(pid, nil))
            // The user who asked for it hears about it also when nothing was missing.
            if catchUp.progress.received > 0 || catchUp.progress.total > 0 || catchUp.all == nil { emit(.historyCaughtUp(pid, added: catchUp.progress.received)) }
            // The others compare again. What came from here is not forwarded one by one.
            if catchUp.isNew { for other in online.values where other !== s && other.isMember && other.supportsDays { sendInventory(other) } }
            return
        }
        var clips = 0
        let batch = left.prefix(Self.daysAtOnce).prefix { day in
            defer { clips += day.n }
            return clips == 0 || clips + day.n <= Self.clipsAtOnce
        }
        left.removeFirst(batch.count)
        catchUp.days = left
        catchUp.asked = Dictionary(uniqueKeysWithValues: batch.map { ($0.d, $0.x) })
        catchUp.open = Set(batch.map(\.d))
        catchUp.wanted = []
        s.sendJSON(WantDaysMsg(list: batch.map(\.d)))
    }

    func receiveDay(_ m: DayMsg, from s: PeerSession) {
        guard let catchUp = s.catchUp, catchUp.open.contains(m.d) else { return }
        // As many as a history can have.
        if catchUp.wanted.count < 2 * store.limits.texts {
            catchUp.wanted += compare((m.clips ?? []).prefix(Self.maxDayEntries), with: s, isWhole: true)
        }
        guard m.last == true else { return }
        catchUp.open.remove(m.d)
        guard catchUp.open.isEmpty else { return }
        catchUp.mark += 1
        catchUp.missing = Set(catchUp.wanted)
        s.requested.formUnion(catchUp.wanted)
        guard !catchUp.wanted.isEmpty else { finishDays(catchUp, from: s); return }
        let starts = Array(stride(from: 0, to: catchUp.wanted.count, by: Self.maxWanted))
        for start in starts {
            s.sendJSON(WantMsg(ids: Array(catchUp.wanted[start..<min(start + Self.maxWanted, catchUp.wanted.count)]), mark: start == starts.last ? catchUp.mark : nil))
        }
    }

    func receiveWanted(_ m: WantedMsg, from s: PeerSession) {
        guard let catchUp = s.catchUp, m.mark == catchUp.mark, catchUp.open.isEmpty, !catchUp.asked.isEmpty else { return }
        finishDays(catchUp, from: s)
    }

    private func finishDays(_ catchUp: HistoryCatchUp, from s: PeerSession) {
        guard let pid = s.peerId else { return }
        // Remembered also when something did not come: the other device did not send it, and asking again changes nothing.
        finishedDays[pid, default: (nil, [:])].days.merge(catchUp.asked) { _, new in new }
        catchUp.asked = [:]
        catchUp.missing = []
        askForDays(catchUp, from: s)
    }

    // MARK: Clips that come in

    /// Keeps a clip that was requested from a day for the next report. false for any other.
    func noteCaughtUp(_ sc: StoredClip, from s: PeerSession) -> Bool {
        guard let catchUp = s.catchUp, catchUp.missing.remove(sc.id) != nil else { return false }
        catchUp.arrived.append(sc)
        catchUp.progress.received += 1
        catchUp.progress.total = max(catchUp.progress.total, catchUp.progress.received)
        catchUp.isNew = true
        if let pid = s.peerId, Date().timeIntervalSince(catchUp.reported) >= 0.25 { report(catchUp, from: pid) }
        return true
    }

    /// Many at once, because the app draws its list again for each report.
    private func report(_ catchUp: HistoryCatchUp, from pid: String) {
        guard !catchUp.arrived.isEmpty else { return }
        catchUp.reported = Date()
        let clips = catchUp.arrived.filter { store.has($0.id) }
        catchUp.arrived = []
        if !clips.isEmpty { emit(.clipsCaughtUp(clips)) }
        emit(.historyProgress(pid, catchUp.progress))
    }

    func endCatchUp(of s: PeerSession) {
        guard let pid = s.peerId else { return }
        // Not all of it has come, and nobody knows from which days it was.
        if !s.requested.isEmpty || !s.pendingBlobs.isEmpty { finishedDays[pid] = nil }
        guard let catchUp = s.catchUp else { return }
        s.catchUp = nil
        report(catchUp, from: pid)
        emit(.historyProgress(pid, nil))
    }
}
