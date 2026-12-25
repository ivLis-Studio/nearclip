import Foundation

struct FilePullWindow {
    let session: PeerSession
    var received: Int64
    let end: Int64
    var updated: Date
    var retry: Int = 0
    var waiting = false
}

extension NearclipNode {
    public static var automaticTransferLimit: Int { FileTransfers.automaticLimit }

    public func fileTransferList() -> [FileTransfer] {
        queue.sync {
            fileTransfers.items.values.filter {
                $0.inLibrary || ($0.group == store.state.groupId && $0.bytes >= 0 && $0.hidden != true)
            }.map { item in
                var result = item
                if item.group != store.state.groupId { result.hidden = true }
                if item.status == .active || (item.outgoing && item.status == .waiting) {
                    let policy = store.state.policies?[item.peer] ?? SyncPolicy()
                    if item.outgoing ? !policy.send : !policy.receive { result.waitReason = "policy" }
                    else if remotePausedFiles[item.id] != nil { result.waitReason = "peer_policy" }
                    else if isHeld(item) { result.waitReason = "wifi" }
                    else if let pull = filePulls[item.id], pull.waiting || pull.retry > 0 {
                        result.waitReason = "stalled"
                    }
                } else if item.status == .offered, reception(of: item) == .wifi {
                    result.waitReason = "wifi"
                }
                return result
            }.sorted { $0.created > $1.created }
        }
    }

    public func supportsFiles(_ peer: String) -> Bool? {
        queue.sync { online[peer]?.supportsFiles }
    }

    /// Copies and hashes the source on the caller's I/O thread. Only journal and session work
    /// run on the node queue. The source may be closed or removed once this method returns.
    @discardableResult
    public func queueFile(_ source: URL, name: String? = nil, to peer: String) throws -> String {
        try stageFile(name: name ?? source.lastPathComponent, to: peer) { id in
            try fileTransfers.payloads.stage(source: source, id: id)
        }
    }

    /// A copied image that is too large for a clip. It goes without the place it was taken, like one (PROTOCOL.md §13.5).
    @discardableResult
    public func queueFile(_ image: Data, name: String, to peer: String) throws -> String {
        let image = withoutLocation(image)
        return try stageFile(name: name, to: peer) { id in
            try fileTransfers.payloads.stage(data: image, id: id)
        }
    }

    private func stageFile(name: String, to peer: String, stage: (String) throws -> (Int64, String)) throws -> String {
        let group = try queue.sync {
            try validateFileDestination(peer)
            return store.state.groupId
        }
        let id = newNearclipId()
        let (size, sha) = try stage(id)
        do {
            return try queue.sync {
                guard store.state.groupId == group else { throw CocoaError(.userCancelled) }
                try validateFileDestination(peer)
                return try queueStagedFile(id: id, name: name, size: size, sha: sha, to: peer)
            }
        } catch {
            fileTransfers.payloads.delete(id)
            throw error
        }
    }

    private func validateFileDestination(_ peer: String) throws {
        guard !paused, peer != deviceId, store.members[peer]?.removed == false,
              (store.state.policies?[peer] ?? SyncPolicy()).send, online[peer]?.supportsFiles != false else {
            throw CocoaError(.fileWriteNoPermission)
        }
        guard fileTransfers.hasCapacity(group: store.state.groupId) else { throw CocoaError(.fileWriteOutOfSpace) }
    }

    private func queueStagedFile(id: String, name: String, size: Int64, sha: String, to peer: String, payloadID: String? = nil) throws -> String {
        let item = FileTransfer(id: id, peer: peer, group: store.state.groupId, name: FileTransfers.name(name),
                                size: size, sha: sha, outgoing: true, created: Date(), status: .waiting, bytes: 0, payloadID: payloadID)
        try fileTransfers.save(item)
        emit(.fileTransfersChanged)
        if let session = online[peer], session.supportsFiles { offerFile(item, to: session) }
        return id
    }

    /// The user takes a file that waits, for an answer or for Wi-Fi.
    @discardableResult
    public func acceptFile(_ id: String) -> Bool {
        queue.sync {
            guard var item = fileTransfers.items[id], fileIsInGroup(item), !item.outgoing, item.status == .offered || isHeld(item),
                  (store.state.policies?[item.peer] ?? SyncPolicy()).receive,
                  fileTransfers.canStore(item.size - max(0, item.bytes)) else { return false }
            item.status = .active
            // Said while it uses mobile data, so it goes on there (PROTOCOL.md §14.6).
            if isMetered(item.peer) { item.overMobile = true }
            guard saveFile(item) else { return false }
            if let s = online[item.peer], s.supportsFiles { restartFilePull(item, from: s) }
            return true
        }
    }

    public func declineOrCancelFile(_ id: String) {
        queue.sync { closeFile(id) }
    }

    /// Ends a transfer on this side and tells the other one.
    private func closeFile(_ id: String) {
        guard var item = fileTransfers.items[id], fileIsInGroup(item), !item.terminal else { return }
        item.status = item.status == .offered ? .declined : .cancelled
        guard saveFile(item) else { return }
        filePulls[id] = nil
        remotePausedFiles[id] = nil
        fileTransfers.deletePayload(item)
        if let s = online[item.peer], s.supportsFiles { reportFile(item, to: s) }
    }

    public func retryFile(_ id: String) -> Bool {
        queue.sync {
            guard let old = fileTransfers.items[id], old.outgoing, old.status == .failed, fileIsInGroup(old) else { return false }
            let newID = newNearclipId()
            do {
                try validateFileDestination(old.peer)
                guard fileTransfers.payloads.exists(old.storageID) else { return false }
                _ = try queueStagedFile(id: newID, name: old.name, size: old.size, sha: old.sha, to: old.peer, payloadID: old.storageID)
                fileTransfers.remove(old)
                emit(.fileTransfersChanged)
                return true
            } catch {
                return false
            }
        }
    }

    public func removeFinishedFile(_ id: String) {
        queue.sync {
            guard var item = fileTransfers.items[id], item.terminal,
                  item.inLibrary || item.group == store.state.groupId else { return }
            if item.outgoing { fileTransfers.remove(item); emit(.fileTransfersChanged) }
            else {
                item.hidden = true
                saveFile(item)
            }
        }
    }

    @discardableResult
    public func deleteReceivedFile(_ id: String) -> Bool {
        queue.sync {
            guard var item = fileTransfers.items[id], item.inLibrary else { return false }
            item.savedLocally = false
            item.hidden = true
            guard saveFile(item) else { return false }
            fileTransfers.deletePayload(item)
            return true
        }
    }

    /// Exports only verified files. The caller chooses how the destination is presented or saved.
    public func exportReceivedFile(_ id: String, to destination: URL) throws {
        let item = try queue.sync {
            guard let item = fileTransfers.items[id], item.inLibrary else { throw CocoaError(.fileNoSuchFile) }
            return item
        }
        let manager = FileManager.default
        let existed = manager.fileExists(atPath: destination.path)
        if !existed && !manager.createFile(atPath: destination.path, contents: nil, attributes: [.posixPermissions: 0o600]) {
            throw CocoaError(.fileWriteUnknown)
        }
        do {
            let output = try FileHandle(forWritingTo: destination)
            defer { try? output.close() }
            try output.truncate(atOffset: 0)
            try fileTransfers.payloads.stream(item) { try output.write(contentsOf: $0) }
        } catch {
            if !existed { try? manager.removeItem(at: destination) }
            throw error
        }
    }

    /// A received file is in the folder the user chose (DESIGN.md §9.13): the copy in Nearclip goes, and the transfer keeps
    /// `place`, the path it has there.
    public func markFileSaved(_ id: String, to place: String) {
        queue.sync {
            guard var item = fileTransfers.items[id], item.inLibrary else { return }
            item.savedLocally = false
            item.savedTo = place
            if saveFile(item) { fileTransfers.deletePayload(item) }
        }
    }

    // MARK: - Files that arrive by themselves (PROTOCOL.md §14.6)

    /// The largest files and copied batches taken without asking, on an ordinary connection and over mobile data. nil: any
    /// size, 0: none.
    public func setAutoReceive(wifi: Int64?, mobile: Int64?) {
        queue.async {
            self.autoReceive = (wifi, mobile)
            self.reconsiderFiles()
        }
    }

    /// Whether the system reports the connection as one that costs money. Devices on the same network do not use it.
    public func setMetered(_ on: Bool) {
        queue.async {
            guard self.metered != on else { return }
            self.metered = on
            self.reconsiderFiles()
        }
    }

    /// Whether bytes from this device are mobile data. While it is away, only a remote connection could bring them.
    private func isMetered(_ peer: String) -> Bool { metered && (config.metersLan || online[peer]?.route != .lan) }

    /// The bytes that are still missing, of a file or of the whole batch it was copied with.
    private func missing(_ item: FileTransfer) -> Int64 {
        guard item.batch != nil, let total = item.batchTotal else { return item.size - max(0, item.bytes) }
        return total - copiedWith(item).reduce(0) { $0 + max(0, $1.bytes) }
    }

    /// What happens by itself to a file that is offered.
    private func reception(of item: FileTransfer) -> GroupRules.Reception {
        guard item.batch == nil || autoReceiveCopiedFiles else { return .ask }
        return GroupRules.reception(size: missing(item), metered: isMetered(item.peer), wifi: autoReceive.wifi, mobile: autoReceive.mobile)
    }

    /// A file that was taken stops while what is left would use more mobile data than the user allows. Whether it is too large
    /// for an ordinary connection was answered when it was taken.
    func isHeld(_ item: FileTransfer) -> Bool {
        !item.outgoing && item.status == .active && item.overMobile != true && isMetered(item.peer)
            && GroupRules.reception(size: missing(item), metered: true, wifi: nil, mobile: autoReceive.mobile) == .wifi
    }

    /// Decides again about files that wait or are on their way, after the network or the limits changed.
    func reconsiderFiles() {
        for item in fileTransfers.items.values where !item.outgoing && !item.terminal {
            if let s = online[item.peer] { reconsider(item, from: s) }
        }
        emit(.fileTransfersChanged)
    }

    private func reconsider(_ item: FileTransfer, from s: PeerSession) {
        guard filePeer(s) == item.peer, fileIsInGroup(item), (store.state.policies?[item.peer] ?? SyncPolicy()).receive else { return }
        if item.status == .offered {
            guard reception(of: item) == .accept, fileTransfers.canStore(item.batch == nil ? item.size : missing(item)) else { return }
            var taken = item
            taken.status = .active
            if saveFile(taken) { restartFilePull(taken, from: s) }
        } else if isHeld(item) {
            // The sender hears of it, so that it does not show a transfer that stands still.
            if filePulls.removeValue(forKey: item.id) != nil, s.supportsFileWindow { s.sendJSON(FileMessage(t: "file_pause", id: item.id)) }
        } else if filePulls[item.id] == nil, remotePausedFiles[item.id] == nil, verifyingFiles[item.id] == nil {
            restartFilePull(item, from: s)
        }
    }

    func filePolicyChanged(peer: String, old: SyncPolicy, new: SyncPolicy) {
        if let session = online[peer], filePeer(session) == peer {
            for item in fileTransfers.items.values where item.peer == peer && fileIsInGroup(item) && item.status == .active {
                guard item.outgoing ? old.send && !new.send : old.receive && !new.receive else { continue }
                filePulls[item.id] = nil
                if session.supportsFileWindow { session.sendJSON(FileMessage(t: "file_pause", id: item.id)) }
            }
            if new.send && !old.send { offerFiles(to: session) }
            if new.receive && !old.receive { reconsiderFiles() }
        }
        emit(.fileTransfersChanged)
    }

    func discardInactiveTransfers() {
        for var item in Array(fileTransfers.items.values) where item.group != store.state.groupId &&
            (!item.terminal || (item.outgoing && item.status == .failed)) {
            item.status = .cancelled
            item.hidden = true
            guard saveFile(item) else { continue }
            filePulls[item.id] = nil
            remotePausedFiles[item.id] = nil
            fileTransfers.deletePayload(item)
        }
        emit(.fileTransfersChanged)
    }

    func retryWaitingFiles(now: Date) {
        for (id, var pull) in filePulls {
            let elapsed = now.timeIntervalSince(pull.updated)
            guard elapsed >= 8 else { continue }
            guard let item = fileTransfers.items[id], !item.terminal, filePeer(pull.session) == item.peer,
                  (store.state.policies?[item.peer] ?? SyncPolicy()).receive,
                  remotePausedFiles[id] == nil else { filePulls[id] = nil; continue }
            if !pull.waiting {
                pull.waiting = true
                filePulls[id] = pull
                emit(.fileTransfersChanged)
            }
            if elapsed >= Double(15 << min(2, pull.retry)) {
                restartFilePull(item, from: pull.session, retry: min(2, pull.retry + 1))
            }
        }
    }

    func offerFiles(to s: PeerSession) {
        guard let peer = filePeer(s) else { return }
        for item in fileTransfers.items.values where item.peer == peer && fileIsInGroup(item) {
            if item.outgoing && !item.terminal {
                // Copied files that waited for a device which gets none any more would wait for ever (§14.5).
                if item.batch != nil, !gets(.file, device: peer, copiedAt: item.copiedAt) { closeFile(item.id) } else { offerFile(item, to: s) }
            } else if item.terminal && item.status != .completed { reportFile(item, to: s) }
        }
        emit(.fileTransfersChanged)
    }

    private func fileIsInGroup(_ item: FileTransfer) -> Bool {
        item.group == store.state.groupId && store.members[item.peer]?.removed == false
    }

    private func filePeer(_ s: PeerSession) -> String? {
        // Files wait for a network (§16.10).
        guard !paused, s.supportsFiles, s.route != .nearby, let peer = s.peerId, online[peer] === s,
              store.members[peer]?.removed == false else { return nil }
        return peer
    }

    @discardableResult
    private func saveFile(_ item: FileTransfer) -> Bool {
        do {
            try fileTransfers.save(item)
            emit(.fileTransfersChanged)
            return true
        } catch {
            return false
        }
    }

    private func offerFile(_ item: FileTransfer, to s: PeerSession) {
        guard filePeer(s) == item.peer, (store.state.policies?[item.peer] ?? SyncPolicy()).send else { return }
        var offer = FileMessage(t: "file_offer", id: item.id, name: item.name, size: item.size, sha: item.sha)
        // Part of a copied batch, with the time since the copy each time it is offered (PROTOCOL.md §12.7).
        if s.supportsFileClips, let batch = item.batch {
            let now = currentMs()
            offer.clip = FileClipInfo(batch: batch, count: item.batchCount ?? 1, total: item.batchTotal ?? item.size,
                                      ageMs: max(0, now - (item.copiedAt ?? now)))
        }
        s.sendJSON(offer)
    }

    private func reportFile(_ item: FileTransfer, to s: PeerSession) {
        s.sendJSON(FileMessage(t: "file_status", id: item.id, status: item.status))
    }

    func receiveFileMessage(_ message: FileMessage, from s: PeerSession) {
        guard let peer = filePeer(s), FileTransfers.validID(message.id) else { return }
        let id = message.id.lowercased()
        let existing = fileTransfers.items[id]
        guard existing == nil || (existing?.peer == peer && existing?.group == store.state.groupId) else { return }
        let policy = store.state.policies?[peer] ?? SyncPolicy()
        switch message.t {
        case "file_offer":
            if let existing {
                guard !existing.outgoing, existing.size == message.size, existing.sha == message.sha else { return }
                if existing.terminal { reportFile(existing, to: s) }
                else {
                    remotePausedFiles[id] = nil
                    if filePulls[id]?.session !== s { filePulls[id] = nil }
                    // Another session can mean another network. What arrived before a restart is counted from the disk.
                    var item = existing
                    if item.status == .active, let bytes = try? fileTransfers.payloads.length(item) {
                        item.bytes = bytes
                        fileTransfers.updateProgress(item)
                    }
                    reconsider(item, from: s)
                    emit(.fileTransfersChanged)
                }
                return
            }
            guard let size = message.size, (0...FileTransfers.maximumSize).contains(size),
                  let sha = message.sha, sha.utf8.count == 64, Hex.decode(sha)?.count == 32,
                  let name = message.name, name.utf8.count <= 640 else { return }
            guard policy.receive else {
                s.sendJSON(FileMessage(t: "file_status", id: id, status: .declined))
                return
            }
            var item = FileTransfer(id: id, peer: peer, group: store.state.groupId, name: FileTransfers.name(name),
                                    size: size, sha: sha, outgoing: false, created: Date(), status: .offered, bytes: 0)
            if let info = message.clip, s.supportsFileClips, FileTransfers.validID(info.batch),
               (1...Self.copiedBatchMaxFiles).contains(info.count), (0...Self.copiedBatchMaxBytes).contains(info.total), size <= info.total {
                item.batch = info.batch.lowercased()
                item.batchCount = info.count
                item.batchTotal = info.total
                item.copiedAt = currentMs() - max(0, min(info.ageMs ?? 0, Wire.maxAge))
                // An older sender does not know this device's rule (§14.5), and no batch is larger than its first offer said (§14.6).
                let siblings = copiedWith(item)
                guard gets(.file, device: deviceId, copiedAt: item.copiedAt, slack: Self.ruleSlack), siblings.count < info.count,
                      siblings.allSatisfy({ $0.batchCount == info.count && $0.batchTotal == info.total }),
                      siblings.reduce(size, { $0 + $1.size }) <= info.total else {
                    s.sendJSON(FileMessage(t: "file_status", id: id, status: .declined))
                    return
                }
                // The user answers a batch as a whole, and what is taken is taken with all its files.
                if siblings.contains(where: { $0.status == .declined }) { item.status = .declined }
                else if siblings.contains(where: { $0.status == .active || $0.status == .completed }) { item.status = fileTransfers.canStore(size) ? .active : .offered }
                else if reception(of: item) == .accept, fileTransfers.canStore(info.total) { item.status = .active }
                item.overMobile = siblings.contains { $0.overMobile == true } ? true : nil
                // Only the newest copy waiting for the user matters (§12.7): it replaces the member's older waiting
                // copies, and a copy older than one already waiting is declined. This comes before the capacity check,
                // so a journal that copies nobody opened filled up frees itself.
                if item.status == .offered {
                    if newerBatchWaits(than: item) { item.status = .declined }
                    else { replaceWaitingBatches(with: item, from: s) }
                }
                if item.status == .declined {
                    item.hidden = true
                    if saveFile(item) { reportFile(item, to: s) }
                    return
                }
            } else if reception(of: item) == .accept, fileTransfers.canStore(size) {
                item.status = .active
            }
            guard fileTransfers.hasCapacity(group: store.state.groupId) else {
                s.sendJSON(FileMessage(t: "file_status", id: id, status: .declined))
                return
            }
            if saveFile(item), item.status == .active, !isHeld(item) { pullFile(item, at: 0, from: s) }
        case "file_pause":
            guard let existing, !existing.terminal, s.supportsFileWindow else { return }
            remotePausedFiles[id] = s
            filePulls[id] = nil
            emit(.fileTransfersChanged)
        case "file_pull":
            guard var existing, existing.outgoing, !existing.terminal, policy.send, let index = message.index,
                  Int64(index) * Int64(Wire.chunkSize) < existing.size else { return }
            remotePausedFiles[id] = nil
            let firstChunk = existing.status != .active
            existing.status = .active
            existing.bytes = max(existing.bytes, Int64(index) * Int64(Wire.chunkSize))
            if firstChunk { guard saveFile(existing) else { return } }
            else { fileTransfers.updateProgress(existing); emit(.fileTransfersChanged) }
            let count = s.supportsFileWindow ? min(4, max(1, message.count ?? 1)) : 1
            do {
                for offset in 0..<count {
                    let next = Int64(index) + Int64(offset)
                    guard next * Int64(Wire.chunkSize) < existing.size, let i = UInt32(exactly: next) else { break }
                    let data = try fileTransfers.payloads.read(existing, index: i)
                    if config.blobPace > 0 {
                        let interval = Double(data.count) / Double(config.blobPace)
                        let now = DispatchTime.now()
                        let start = max(now, s.filePaceDeadline ?? now)
                        let deadline = start + interval
                        s.filePaceDeadline = deadline
                        queue.asyncAfter(deadline: deadline) { [weak self, weak s] in
                            guard let self, let s, self.filePeer(s) == s.peerId,
                                  self.fileTransfers.items[id]?.status == .active,
                                  (self.store.state.policies?[peer] ?? SyncPolicy()).send else { return }
                            s.sendChunk(clipId: id, index: i, data: data)
                        }
                    } else { s.sendChunk(clipId: id, index: i, data: data) }
                }
            } catch { failFile(existing, session: s) }
        case "file_status":
            guard var existing, !existing.terminal, let status = message.status else { return }
            if existing.outgoing {
                guard [.completed, .declined, .failed, .cancelled].contains(status) else { return }
            } else {
                guard [.failed, .cancelled].contains(status) else { return }
            }
            existing.status = status
            if status == .completed { existing.bytes = existing.size }
            if saveFile(existing), !existing.outgoing || status != .failed {
                fileTransfers.deletePayload(existing)
            }
            if existing.terminal { filePulls[id] = nil; remotePausedFiles[id] = nil }
        default: break
        }
    }

    private func restartFilePull(_ item: FileTransfer, from s: PeerSession, retry: Int = 0) {
        do { pullFile(item, at: try fileTransfers.payloads.length(item, recover: true), from: s, retry: retry) }
        catch { failFile(item, session: s) }
    }

    private func pullFile(_ item: FileTransfer, at received: Int64, from s: PeerSession, retry: Int = 0) {
        if received == item.size {
            filePulls[item.id] = nil
            finishFile(item, session: s)
            return
        }
        let size = Int64(Wire.chunkSize)
        guard received < item.size, let index = UInt32(exactly: received / size) else {
            failFile(item, session: s)
            return
        }
        let count = Int(min((item.size - received + size - 1) / size, s.supportsFileWindow ? 4 : 1))
        filePulls[item.id] = FilePullWindow(session: s, received: received, end: min(item.size, received + Int64(count) * size), updated: Date(), retry: retry)
        s.sendJSON(FileMessage(t: "file_pull", id: item.id, index: index, count: s.supportsFileWindow ? count : nil))
    }

    func receiveFileChunk(_ id: String, index: UInt32, data: Data, from s: PeerSession) -> Bool {
        guard var item = fileTransfers.items[id], !item.outgoing else { return false }
        guard filePeer(s) == item.peer, item.group == store.state.groupId, item.status == .active,
              (store.state.policies?[item.peer] ?? SyncPolicy()).receive,
              var pull = filePulls[id], pull.session === s else { return true }
        let chunkSize = Int64(Wire.chunkSize)
        let offset = Int64(index) * chunkSize
        guard offset == pull.received, offset < pull.end,
              Int64(data.count) == min(chunkSize, item.size - offset) else { return true }
        do {
            try fileTransfers.payloads.append(item, bytes: data, index: index)
            pull.received += Int64(data.count)
            pull.updated = Date()
            pull.waiting = false
            pull.retry = 0
            filePulls[id] = pull
            item.bytes = pull.received
            fileTransfers.updateProgress(item)
            emit(.fileTransfersChanged)
            if pull.received == pull.end { pullFile(item, at: pull.received, from: s) }
        } catch { failFile(item, session: s) }
        return true
    }

    private func finishFile(_ item: FileTransfer, session: PeerSession) {
        guard verifyingFiles.updateValue(session, forKey: item.id) == nil else { return }
        fileVerifier.async { [weak self] in
            guard let self else { return }
            let valid: Bool
            do {
                valid = try fileTransfers.payloads.hash(item) == item.sha
            } catch {
                valid = false
            }
            queue.async { [weak self] in
                guard let self, let session = verifyingFiles.removeValue(forKey: item.id) else { return }
                guard fileTransfers.items[item.id]?.status == .active, fileIsInGroup(item) else {
                    return
                }
                guard valid else { failFile(item, session: session); return }
                var completed = item
                completed.status = .completed
                completed.bytes = item.size
                completed.arrived = Date()
                if saveFile(completed) {
                    reportFile(completed, to: session)
                    reportBatchIfComplete(completed)
                }
            }
        }
    }

    private func failFile(_ item: FileTransfer, session: PeerSession) {
        var failed = item
        failed.status = .failed
        if saveFile(failed) {
            filePulls[item.id] = nil
            remotePausedFiles[item.id] = nil
            if !item.outgoing { fileTransfers.deletePayload(item) }
            reportFile(failed, to: session)
        }
    }

    // MARK: - Copied files (PROTOCOL.md §12.7)

    public static let copiedBatchMaxFiles = 20
    public static let copiedBatchMaxBytes: Int64 = 200_000_000

    /// Offers files copied on this device as one batch to every connected member that takes copied files and passes
    /// the send policy. The app zips folders first. Throws when the copy has more than 20 files or 200,000,000 bytes.
    /// Copies and hashes on the caller's thread; returns the batch id and the ids of its transfers.
    @discardableResult
    public func offerCopiedFiles(_ sources: [URL]) throws -> (batch: String, ids: [String]) {
        guard (1...Self.copiedBatchMaxFiles).contains(sources.count) else { throw CocoaError(.fileReadTooLarge) }
        var total: Int64 = 0
        for url in sources {
            let values = try url.resolvingSymlinksInPath().resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
            guard values.isRegularFile == true, let size = values.fileSize else { throw CocoaError(.fileReadUnsupportedScheme) }
            total += Int64(size)
        }
        guard total <= Self.copiedBatchMaxBytes else { throw CocoaError(.fileReadTooLarge) }
        let batch = newNearclipId()
        let (copiedAt, peers, group) = queue.sync { () -> (Int64, [String], String) in
            // Copying files is a clipboard action here, like copying a text.
            let now = currentMs()
            newestLocalTs = now
            store.state.clipboardOrder = now
            store.saveSoon()
            let peers = online.values.compactMap { s -> String? in
                guard let peer = filePeer(s), s.supportsFileClips, (store.state.policies?[peer] ?? SyncPolicy()).send,
                      gets(.file, device: peer, copiedAt: now) else { return nil }
                return peer
            }
            return (now, peers.sorted(), store.state.groupId)
        }
        guard !peers.isEmpty else { return (batch, []) }
        // Every file is staged once and shared by its transfers to all recipients.
        var staged: [(payload: String, name: String, size: Int64, sha: String)] = []
        do {
            for url in sources {
                let payload = newNearclipId()
                let (size, sha) = try fileTransfers.payloads.stage(source: url, id: payload)
                staged.append((payload, url.lastPathComponent, size, sha))
            }
            guard staged.reduce(0, { $0 + $1.size }) <= Self.copiedBatchMaxBytes else { throw CocoaError(.fileReadTooLarge) }
        } catch {
            for f in staged { fileTransfers.payloads.delete(f.payload) }
            throw error
        }
        let ids: [String] = queue.sync {
            var ids: [String] = []
            let batchTotal = staged.reduce(0) { $0 + $1.size }
            if store.state.groupId == group {
                for peer in peers where !paused && store.members[peer]?.removed == false && fileTransfers.hasCapacity(group: group) {
                    for f in staged {
                        var item = FileTransfer(id: newNearclipId(), peer: peer, group: group, name: FileTransfers.name(f.name),
                                                size: f.size, sha: f.sha, outgoing: true, created: Date(), status: .waiting, bytes: 0,
                                                payloadID: f.payload)
                        item.batch = batch
                        item.batchCount = staged.count
                        item.batchTotal = batchTotal
                        item.copiedAt = copiedAt
                        guard (try? fileTransfers.save(item)) != nil else { continue }
                        ids.append(item.id)
                        if let s = online[peer], s.supportsFiles { offerFile(item, to: s) }
                    }
                }
            }
            for f in staged where !fileTransfers.items.values.contains(where: { $0.storageID == f.payload }) {
                fileTransfers.payloads.delete(f.payload)
            }
            emit(.fileTransfersChanged)
            return ids
        }
        return (batch, ids)
    }

    /// Accepts every file of a copied batch that waits; files of the batch that are offered later follow (§12.7).
    @discardableResult
    public func acceptBatch(_ batch: String) -> [(id: String, accepted: Bool)] {
        let ids = queue.sync { batchItems(batch).filter { $0.status == .offered || isHeld($0) }.map(\.id) }
        return ids.map { ($0, acceptFile($0)) }
    }

    /// Declines every offered file of a copied batch; files of the batch that are offered later follow.
    public func declineBatch(_ batch: String) {
        let ids = queue.sync { batchItems(batch).filter { $0.status == .offered }.map(\.id) }
        for id in ids { declineOrCancelFile(id) }
    }

    private func batchItems(_ batch: String) -> [FileTransfer] {
        let b = batch.lowercased()
        return fileTransfers.items.values.filter { !$0.outgoing && $0.batch == b && fileIsInGroup($0) }.sorted { $0.created < $1.created }
    }

    /// The files of a received batch that are known here.
    private func copiedWith(_ item: FileTransfer) -> [FileTransfer] {
        fileTransfers.items.values.filter { !$0.outgoing && $0.peer == item.peer && $0.batch == item.batch }
    }

    /// The member's copied batches other than `item`'s that wait for the user as a whole (§12.7).
    private func waitingBatches(besides item: FileTransfer) -> [[FileTransfer]] {
        let others = fileTransfers.items.values.filter {
            !$0.outgoing && $0.peer == item.peer && $0.group == item.group && $0.batch != nil && $0.batch != item.batch
        }
        return Dictionary(grouping: others) { $0.batch ?? "" }.values
            .filter { files in files.contains { $0.status == .offered } && files.allSatisfy { $0.status == .offered || $0.terminal } }
    }

    private func newestCopy(_ files: [FileTransfer]) -> Int64 { files.compactMap(\.copiedAt).max() ?? 0 }

    private func newerBatchWaits(than item: FileTransfer) -> Bool {
        waitingBatches(besides: item).contains { newestCopy($0) > (item.copiedAt ?? 0) }
    }

    /// Declines the member's older waiting batches; the sender hears it and closes them too.
    private func replaceWaitingBatches(with item: FileTransfer, from s: PeerSession) {
        for files in waitingBatches(besides: item) where newestCopy(files) <= (item.copiedAt ?? 0) {
            for var file in files where file.status == .offered {
                file.status = .declined
                if saveFile(file) { reportFile(file, to: s) }
            }
        }
    }

    /// Every file of the batch is in: `apply` when it was copied at least as recently as this device's last clipboard
    /// action and syncing is on. Putting it on the clipboard counts as a clipboard action.
    private func reportBatchIfComplete(_ item: FileTransfer) {
        guard let batch = item.batch, let count = item.batchCount else { return }
        let files = fileTransfers.items.values
            .filter { !$0.outgoing && $0.peer == item.peer && $0.batch == batch && $0.status == .completed }
            .sorted { $0.created < $1.created }
        guard files.count >= count else { return }
        let now = currentMs()
        let copiedAt = item.copiedAt ?? now
        let apply = !paused && copiedAt >= min(newestLocalTs, now)
        if apply {
            newestLocalTs = copiedAt
            store.state.clipboardOrder = copiedAt
            store.saveSoon()
        }
        emit(.fileBatch(FileBatch(id: batch, from: item.peer, apply: apply, copiedAt: copiedAt, files: files)))
    }
}
