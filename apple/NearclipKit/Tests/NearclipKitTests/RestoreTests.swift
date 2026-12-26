import XCTest
@testable import NearclipKit

/// PROTOCOL.md §14.7 between real nodes: what a backup holds and what becomes of its items.
final class RestoreTests: PeerTestCase {
    private var folder = URL(fileURLWithPath: "/")
    private let day: Int64 = 86_400_000

    override func setUp() {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("nearclip-restore-\(UUID().uuidString)")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    override func tearDown() {
        super.tearDown()
        try? FileManager.default.removeItem(at: folder)
    }

    private func newFile() -> URL { folder.appendingPathComponent("\(UUID().uuidString).nearclip") }

    private func backup(_ p: Peer, images: Bool = true) throws -> URL {
        let url = newFile()
        try p.node.writeBackup(to: url, password: "password", includeImages: images)
        return url
    }

    @discardableResult
    private func restore(_ url: URL, on p: Peer) throws -> [Int] {
        let done = try p.node.restoreBackup(p.node.readBackup(from: url, password: "password"))
        return [done.added, done.known, done.skipped]
    }

    /// A backup with items as somebody could write them by hand.
    private func backup(of items: [(BackupItem, Data?)]) throws -> URL {
        let url = newFile()
        XCTAssertTrue(FileManager.default.createFile(atPath: url.path, contents: nil))
        let output = try FileHandle(forWritingTo: url)
        var writer = try BackupFile.Writer(output, password: "password", summary: BackupSummary(created: 1, clips: 0, pinned: 0, images: 0), iterations: 10)
        for (item, blob) in items { XCTAssertTrue(try writer.add(item, blob: blob)) }
        try writer.finish()
        try output.close()
        return url
    }

    private func text(_ text: String, at: Int64 = 5, _ change: (inout BackupItem) -> Void = { _ in }) -> (BackupItem, Data?) {
        var item = BackupItem(clip: Clip(id: newNearclipId(), ts: at, src: newNearclipId(), kind: "text", text: text), at: at)
        change(&item)
        return (item, nil)
    }

    private func image(_ blob: Data, at: Int64 = 5, _ change: (inout BackupItem) -> Void = { _ in }) -> (BackupItem, Data?) {
        var item = BackupItem(clip: Clip(id: newNearclipId(), ts: at, src: newNearclipId(), kind: "image", mime: "image/png", size: blob.count,
                                         sha: Hex.encode(NCCrypto.sha256(blob))), at: at)
        change(&item)
        return (item, blob)
    }

    private func blobs(_ p: Peer) -> Set<String> {
        Set((try? FileManager.default.contentsOfDirectory(atPath: p.dir.appendingPathComponent("blobs").path)) ?? [])
    }

    func testAnItemComesBackAsItWas() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("New Mac", clock: clock)
        let html = "<b>" + String(repeating: "Nearclip ", count: 40_000) + "</b>", picture = NCCrypto.random(1_300_000)
        let rich = try XCTUnwrap(a.node.sendText("rich", html: html, rtf: Data("{\\rtf1 rich}".utf8), app: "Safari"))
        let link = try XCTUnwrap(a.node.sendText("https://example.com/1")), image = try XCTUnwrap(a.node.sendImage(picture, mime: "image/png", width: 3, height: 4))
        let snippet = try XCTUnwrap(a.node.saveSnippet("snippet", folder: "Replies"))
        _ = a.node.sendText("482915", otp: true); _ = a.node.sendText("4242 4242 4242 4242", detectSensitive: true)
        a.node.setTitle(link.id, "One"); a.node.storeImageText("in the image", for: image.id); a.node.storeQRCode("in the code", for: image.id)
        a.node.setKeywords([snippet.id], ["thanks"]); a.node.setLinkPicture(link.id, Data([0xFF, 0xD8, 0xFF, 0xE0]))
        a.node.setPinned(true, id: image.id)
        clock.advance(3 * day)
        let url = newFile()
        var steps: [Double] = []
        let made = try a.node.writeBackup(to: url, password: "password") { steps.append($0) }
        XCTAssertEqual([made.clips, made.pinned, made.images], [4, 2, 1])
        XCTAssertEqual(steps, steps.sorted())
        XCTAssertEqual(steps.last ?? 0, 1, accuracy: 0.01)
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? Int, 0o600)

        XCTAssertThrowsError(try b.node.readBackup(from: url, password: "Password")) { XCTAssertEqual($0 as? BackupError, .password) }
        XCTAssertThrowsError(try b.node.readBackup(from: folder.appendingPathComponent("nothing"), password: "password")) { XCTAssertFalse($0 is BackupError) }
        let checked = try b.node.readBackup(from: url, password: "password")
        XCTAssertEqual(checked.summary, made)
        XCTAssertEqual(b.node.snapshot().history.count, 0, "looking changes nothing")
        XCTAssertEqual(try b.node.restoreBackup(checked), { var r = RestoreResult(); r.added = 4; return r }())
        b.wait("event") { if case .clipsRestored(let clips) = $0, clips.count == 4 { return true }; return nil }
        try b.restart()
        for id in [rich.id, link.id, image.id, snippet.id] {
            let was = try XCTUnwrap(a.clip(id)), now = try XCTUnwrap(b.clip(id))
            var clip = was.clip
            clip.historyFor = now.clip.historyFor
            XCTAssertEqual(now.clip, clip)
            XCTAssertEqual(now.orderingTs, was.orderingTs); XCTAssertEqual(now.pinned, was.pinned); XCTAssertEqual(now.pinTs, was.pinTs)
            XCTAssertEqual(now.folder, was.folder); XCTAssertEqual(now.folderTs, was.folderTs); XCTAssertEqual(now.title, was.title)
            XCTAssertEqual(now.keywords, was.keywords); XCTAssertEqual(now.keywordsTs, was.keywordsTs)
            XCTAssertEqual(now.imageText, was.imageText); XCTAssertEqual(now.srcName, "Mac"); XCTAssertEqual(now.groupId, b.node.snapshot().groupId)
            XCTAssertNotNil(now.restoredAt)
        }
        XCTAssertEqual(b.node.blobData(for: image.id), picture)
        XCTAssertEqual(b.clip(snippet.id)?.keywords, ["thanks"])
        XCTAssertNil(b.clip(link.id)?.linkPicture, "a backup has no pictures of links")
        XCTAssertNil(b.clip(image.id)?.qrText, "looked for again on this device")
        XCTAssertEqual(try restore(url, on: b), [0, 4, 0])
        XCTAssertEqual(try restore(backup(a, images: false), on: b), [0, 3, 0])
        // Over a file that is there already.
        try a.node.writeBackup(to: url, password: "another one")
        XCTAssertThrowsError(try b.node.readBackup(from: url, password: "password"))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path).count, 2, "no drafts are left")
    }

    /// A backup can be the first thing that is opened after installing the app.
    func testRestoringBeforeTheFirstStart() throws {
        let a = try peer("Old phone"), b = try Peer("New phone")
        defer { b.node.stop(); try? FileManager.default.removeItem(at: b.dir) }
        let snippet = try XCTUnwrap(a.node.saveSnippet("snippet", folder: "Replies")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png"))
        XCTAssertEqual(try restore(backup(a), on: b), [2, 0, 0])
        b.node.start()
        _ = b.listening
        XCTAssertEqual(Set(b.node.snapshot().history.map(\.id)), [snippet.id, image.id])
        XCTAssertEqual(b.node.blobData(for: image.id)?.count, 900)
    }

    /// The history shows copies of the same content as one item, and so does a backup.
    func testCopiesOfTheSameContentAreOneItem() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock)
        let first = try XCTUnwrap(a.node.sendText("same"))
        clock.advance(1_000)
        let second = try XCTUnwrap(a.node.sendText("same")), other = try XCTUnwrap(a.node.sendText("other"))
        func ids() -> [String] { NearclipNode.backupItems(of: a.node.snapshot().history).map(\.id) }
        XCTAssertEqual(Set(ids()), [second.id, other.id])
        a.node.setPinned(true, id: first.id)
        a.node.queue.sync {}
        XCTAssertEqual(Set(ids()), [first.id, other.id], "the pinned copy")
    }

    // MARK: Known, deleted and skipped

    func testWhatIsHereAlreadyIsNotAddedButPinned() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let picture = NCCrypto.random(700)
        let one = try XCTUnwrap(b.node.sendText("one")), two = try XCTUnwrap(b.node.sendText("two")), three = try XCTUnwrap(b.node.sendImage(picture, mime: "image/png"))
        let four = try XCTUnwrap(b.node.sendText("four"))
        b.node.setFolder([two.id], "Mine")
        b.node.setKeywords([three.id], ["mine"]); b.node.setPinned(false, id: three.id)
        b.node.setPinned(true, id: four.id)
        let card = try XCTUnwrap(b.node.sendText("4242 4242 4242 4242", detectSensitive: true))
        func pin(_ folder: String?) -> (inout BackupItem) -> Void {
            { $0.pin = PinState(pinned: true, ts: 7); $0.folder = folder.map { FolderState(name: $0, ts: 7) }; $0.keywords = KeywordState(words: ["theirs"], ts: 7) }
        }
        let url = try backup(of: [text("one", pin("Theirs")), text("two", pin("Theirs")), image(picture, pin(nil)), text("four", pin("Theirs")), text("4242 4242 4242 4242", pin(nil)),
                                  text("new"), text("new", pin("Twice"))])
        XCTAssertEqual(try restore(url, on: b), [2, 5, 0], "a sensitive text is gone soon and does not stand in for one that is kept")
        for (id, folder) in [(one.id, "Theirs"), (two.id, "Mine"), (three.id, nil), (four.id, nil)] as [(String, String?)] {
            b.waitUntil("pinned") { b.clip(id)?.pinned == true }
            XCTAssertEqual(b.clip(id)?.folder, folder)
            a.waitUntil("pinned there too") { a.clip(id).map { $0.pinned && $0.folder == folder } == true }
        }
        for p in [a, b] { p.waitUntil("keywords") { [one.id, two.id, three.id, four.id].map { p.clip($0)?.keywords } == [["theirs"], ["theirs"], ["mine"], ["theirs"]] } }
        XCTAssertEqual(b.clip(four.id)?.keywordsTs, 7, "a newer change on another device wins")
        let new = b.node.snapshot().history.filter { $0.clip.text == "new" }
        XCTAssertEqual(new.map(\.pinned), [true], "pinned by its second copy in the backup")
        XCTAssertEqual(new.map(\.folder), ["Twice"])
        XCTAssertEqual(b.clip(card.id)?.pinned, false)
        for p in [a, b] { p.waitUntil("both new pinned ones") { p.node.snapshot().history.filter { $0.pinned && $0.clip.src != b.node.deviceId }.count == 2 } }
    }

    func testAnItemThatWasDeletedComesBackUnderANewId() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let plain = try XCTUnwrap(a.node.sendText("plain")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png"))
        a.node.setPinned(true, id: image.id)
        b.waitUntil("both") { b.clip(plain.id) != nil && b.clip(image.id)?.pinned == true }
        let url = try backup(a)
        a.node.delete(ids: [plain.id, image.id])
        b.waitUntil("deleted") { b.node.snapshot().history.isEmpty }
        clock.advance(1_000)
        XCTAssertEqual(try restore(url, on: a), [2, 0, 0])
        let back = a.node.snapshot().history
        XCTAssertTrue(Set(back.map(\.id)).isDisjoint(with: [plain.id, image.id]))
        let pinned = try XCTUnwrap(back.first(where: \.pinned))
        XCTAssertGreaterThan(pinned.pinTs ?? 0, plain.orderingTs)
        XCTAssertEqual(a.node.blobData(for: pinned.id)?.count, 900)
        b.waitUntil("the pinned one") { b.clip(pinned.id)?.pinned == true }
        XCTAssertEqual(b.node.snapshot().history.count, 1)
        send(DelMsg(items: [IdTs(id: pinned.id, ts: plain.orderingTs)]), from: b, to: a)
        a.waitUntil("nobody knew the new id before, so a deletion of it counts whatever its clock says") { a.clip(pinned.id) == nil }
        XCTAssertEqual(a.node.snapshot().history.count, 1)
    }

    /// Restored first and connected later: the other device still has the deletion, which is older than the wish to have it back.
    func testADeletionFromBeforeDoesNotTakeAwayWhatWasRestored() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let plain = try XCTUnwrap(a.node.sendText("plain")), snippet = try XCTUnwrap(a.node.saveSnippet("snippet", folder: "Replies"))
        _ = arrived(b, snippet.id, "snippet")
        let url = try backup(a)
        b.goOffline(from: a)
        clock.advance(1_000)
        a.node.delete(ids: [plain.id, snippet.id])
        // The phone lost its history without knowing about the deletion.
        b.node.queue.sync { for id in [plain.id, snippet.id] { b.node.store.remove(id) } }
        clock.advance(1_000)
        XCTAssertEqual(try restore(url, on: b), [2, 0, 0])
        XCTAssertNotNil(b.clip(plain.id))
        b.mark()
        b.comeBack(to: a)
        b.waitUntil("new ids") { b.clip(plain.id) == nil && b.clip(snippet.id) == nil }
        let back = b.node.snapshot().history
        XCTAssertEqual(Set(back.compactMap(\.clip.text)), ["plain", "snippet"])
        // An app hears of both, or it would show the items twice.
        XCTAssertEqual(b.count { if case .clipsDeleted(let ids) = $0 { return Set(ids) == [plain.id, snippet.id] }; return false }, 1)
        XCTAssertEqual(b.count { if case .clipsRestored(let clips) = $0 { return Set(clips.map(\.id)) == Set(back.map(\.id)) }; return false }, 1)
        a.waitUntil("the snippet is back everywhere") { a.node.snapshot().history.map(\.id) == back.filter(\.pinned).map(\.id) }
        XCTAssertEqual(a.node.snapshot().history.first?.folder, "Replies")
        // Deleting it afterwards works like any deletion, also for a device that is away.
        clock.advance(1_000)
        b.goOffline(from: a)
        a.node.delete(ids: a.node.snapshot().history.map(\.id))
        clock.advance(1_000)
        b.comeBack(to: a)
        b.waitUntil("deleted for good") { b.node.snapshot().history.compactMap(\.clip.text) == ["plain"] }
    }

    /// A device that was away brings its deletion to another one, which passes it on.
    func testADeletionFromBeforeThatWasPassedOnCountsOnlyForTheOldId() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock), c = try peer("Tablet", clock: clock)
        pair(a, b)
        pair(a, c)
        let snippet = try XCTUnwrap(a.node.saveSnippet("Baker Street")), image = try XCTUnwrap(a.node.sendImage(NCCrypto.random(900), mime: "image/png"))
        let link = try XCTUnwrap(a.node.sendText("https://example.com"))
        for p in [b, c] { p.waitUntil("all") { p.clip(snippet.id) != nil && p.clip(image.id) != nil && p.clip(link.id) != nil } }
        let url = try backup(a), before = clock.now, pixels = a.node.blobData(for: image.id)
        for p in [b, c] { p.node.queue.sync { for id in [snippet.id, image.id, link.id] { p.node.store.remove(id) } } }
        clock.advance(1_000)
        XCTAssertEqual(try restore(url, on: b), [3, 0, 0])
        let preview = Data([0xFF, 0xD8, 0xFF, 0xE0, 7])
        b.node.setLinkPicture(link.id, preview)
        send(DelMsg(items: [snippet.id, image.id, link.id].map { IdTs(id: $0, ts: before) }), from: c, to: a)
        b.waitUntil("new ids") { b.clip(snippet.id) == nil && b.clip(image.id) == nil && b.clip(link.id) == nil }
        let back = b.node.snapshot().history
        let text = try XCTUnwrap(back.first(where: \.clip.isSnippet)), picture = try XCTUnwrap(back.first(where: \.clip.isImage))
        let page = try XCTUnwrap(back.first(where: \.clip.isLink))
        XCTAssertEqual(b.node.linkPicture(for: page.id), preview)
        b.node.delete(ids: [page.id])
        XCTAssertTrue(text.pinned && text.clip.isSnippet && (text.pinTs ?? 0) > before && text.staysHere != true)
        XCTAssertEqual(picture.staysHere, true)
        XCTAssertEqual(b.node.blobData(for: picture.id), pixels)
        for p in [a, c] { p.waitUntil("only the pinned one goes out again") { p.node.snapshot().history.map { [$0.id, "\($0.pinned)"] } == [[text.id, "true"]] } }
        // The mark is stored.
        XCTAssertEqual(try JSONDecoder().decode(StoredClip.self, from: JSONEncoder().encode(text)), text)
        send(DelMsg(items: [IdTs(id: text.id, ts: before)]), from: c, to: a)
        b.waitUntil("a deletion of the new id counts, also from a clock that is behind") { b.node.snapshot().history.map(\.id) == [picture.id] }
        clock.advance(-60_000)
        b.node.delete(ids: [picture.id])
        b.waitUntil("and one from here") { b.node.snapshot().history.isEmpty }
    }

    func testWhatIsNoItemOfAHistoryIsSkipped() throws {
        let b = try peer("Phone")
        let now = nowMs()
        let url = try backup(of: [
            text("482915") { $0.clip.otp = true }, text("4242 4242 4242 4242") { $0.clip.sensitive = "card" }, text("x") { $0.clip.kind = "video" },
            text(""), text("bad id") { $0.clip.id = "../../etc" }, text("bad source") { $0.clip.src = "x" }, text(String(repeating: "a", count: Wire.maxText + 1)),
            image(Data([1, 2, 3])) { $0.clip.mime = "image/svg+xml" }, image(Data([1, 2, 4])) { $0.clip.mime = nil }, image(Data()),
        ])
        XCTAssertEqual(try restore(url, on: b), [0, 0, 10])
        XCTAssertEqual(blobs(b), [])
        // What can be used of an item is used.
        let odd = try backup(of: [
            text("https://example.com", at: .max) {
                $0.clip.ts = .min
                $0.clip.recipients = [newNearclipId()]; $0.clip.receipt = true; $0.clip.historyFor = ["x"]; $0.clip.app = " A\u{202E}pp\n"
                $0.pin = PinState(pinned: true, ts: Wire.maxTime); $0.folder = FolderState(name: " a\tb ", ts: Wire.maxTime); $0.title = " A\n title "; $0.imageText = "x"
                $0.keywords = KeywordState(words: ["#k\n", "K", ""], ts: Wire.maxTime)
                $0.srcName = String(repeating: "n", count: 500); $0.srcPlatform = "mac"
            },
            text("negative", at: .min) {
                $0.pin = PinState(pinned: true, ts: .min); $0.folder = FolderState(name: "x", ts: .min); $0.title = "no link"; $0.keywords = KeywordState(words: ["x"], ts: .min)
            },
            text("too late") { $0.pin = PinState(pinned: true, ts: .max); $0.folder = FolderState(name: "x", ts: .max) },
            image(NCCrypto.random(50)) { $0.clip.w = -5; $0.clip.h = 3; $0.imageText = "Card\n4242 4242 4242 4242"; $0.clip.text = "a picture has none" },
        ])
        XCTAssertEqual(try restore(odd, on: b), [4, 0, 0])
        let link = try XCTUnwrap(b.node.snapshot().history.first { $0.clip.text == "https://example.com" })
        XCTAssertNil(link.clip.recipients); XCTAssertNil(link.clip.receipt); XCTAssertEqual(link.clip.app, "App"); XCTAssertEqual(link.title, "A title")
        XCTAssertEqual(link.folder, "a b"); XCTAssertNil(link.imageText); XCTAssertEqual(link.srcName?.count, 64)
        XCTAssertEqual(link.keywords, ["k"])
        for ts in [link.orderingTs, link.pinTs ?? 0, link.folderTs ?? 0, link.keywordsTs ?? 0] { XCTAssertTrue((now...nowMs()).contains(ts), "not later than now") }
        let negative = try XCTUnwrap(b.node.snapshot().history.first { $0.clip.text == "negative" })
        XCTAssertEqual(negative.orderingTs, 1); XCTAssertEqual(negative.pinTs, 1); XCTAssertNil(negative.folder); XCTAssertNil(negative.title); XCTAssertNil(negative.keywords)
        let late = try XCTUnwrap(b.node.snapshot().history.first { $0.clip.text == "too late" })
        XCTAssertTrue(late.pinned); XCTAssertEqual(late.pinTs, 1); XCTAssertNil(late.folder)
        let picture = try XCTUnwrap(b.node.snapshot().history.first(where: \.clip.isImage))
        XCTAssertNil(picture.clip.w); XCTAssertNil(picture.clip.h); XCTAssertNil(picture.clip.text); XCTAssertEqual(picture.imageText, "")
        // Clocks and counters go on from there.
        b.node.setPinned(false, id: link.id); b.node.setFolder([link.id], "c")
        b.waitUntil("changed") { b.clip(link.id)?.folder == "c" && b.clip(link.id)?.pinned == false }
    }

    // MARK: What stays here and what goes out

    func testOnlyPinnedItemsReachTheOtherDevices() throws {
        let a = try peer("Mac"), b = try peer("Phone")
        pair(a, b)
        let url = try backup(of: [text("stays"), image(NCCrypto.random(800)), text("goes") { $0.pin = PinState(pinned: true, ts: 9); $0.folder = FolderState(name: "F", ts: 9) },
                                  image(NCCrypto.random(2_500_000)) { $0.pin = PinState(pinned: true, ts: 9) }, text("https://example.com/2") { $0.title = "Two" }])
        XCTAssertEqual(try restore(url, on: a), [5, 0, 0])
        b.waitUntil("the pinned ones", timeout: 30) { b.node.snapshot().history.filter(\.pinned).count == 2 }
        let goes = try XCTUnwrap(b.node.snapshot().history.first { $0.clip.text == "goes" })
        XCTAssertEqual(goes.folder, "F"); XCTAssertEqual(goes.pinTs, 9); XCTAssertNil(goes.restoredAt)
        b.wait("as history") { if case .clipAdded(let sc, let live, let apply, _) = $0, sc.id == goes.id { return !live && !apply }; return nil }
        // Neither later, nor with something about them.
        let stays = try XCTUnwrap(a.node.snapshot().history.first { $0.clip.text == "stays" }), link = try XCTUnwrap(a.node.snapshot().history.first { $0.title == "Two" })
        a.node.setFolder([stays.id], "Folder")
        b.goOffline(from: a); b.comeBack(to: a)
        try settle(a, b)
        XCTAssertEqual(b.node.snapshot().history.count, 3)
        // Pinned here, an item goes out as a whole.
        a.node.setPinned(true, id: link.id); a.node.setPinned(true, id: stays.id)
        b.waitUntil("pinned later") { b.clip(link.id)?.title == "Two" && b.clip(stays.id)?.folder == "Folder" }
        b.goOffline(from: a)
        a.node.setPinned(false, id: stays.id)
        b.comeBack(to: a)
        b.waitUntil("and unpinned again") { b.clip(stays.id)?.pinned == false }
    }

    func testAnOlderClearDoesNotTakeAwayWhatWasRestored() throws {
        let clock = FakeClock()
        let a = try peer("Mac", clock: clock), b = try peer("Phone", clock: clock)
        pair(a, b)
        let url = try backup(of: [text("restored", at: clock.now - 60_000)])
        a.node.clearHistory()
        b.waitUntil("cleared") { b.node.queue.sync { b.node.clearMarker != nil } }
        b.goOffline(from: a)
        clock.advance(1_000)
        // Cleared on the Mac after the phone went away and before the phone restored.
        a.node.clearHistory()
        a.node.queue.sync {}
        clock.advance(1_000)
        XCTAssertEqual(try restore(url, on: b), [1, 0, 0])
        b.comeBack(to: a)
        try settle(a, b)
        XCTAssertTrue(b.node.snapshot().history.contains { $0.clip.text == "restored" })
        clock.advance(1_000)
        a.node.clearHistory()
        b.waitUntil("a later clear includes it") { b.node.snapshot().history.isEmpty }
    }

    func testRestoredItemsAreKeptAsLongAsNewOnes() throws {
        let clock = FakeClock()
        let b = try peer("Phone", clock: clock)
        b.node.setRetention(textDays: 7, imageDays: 7)
        b.node.queue.sync { b.node.store.limits.texts = 20 }
        for i in 0..<20 { _ = b.node.sendText("new \(i)") }
        // Older than everything here, and more than there is room for.
        let url = try backup(of: (0..<30).map { text("old \($0)", at: 1_000 + Int64($0)) } + [text("pinned") { $0.pin = PinState(pinned: true, ts: 1) }])
        XCTAssertEqual(try restore(url, on: b), [21, 0, 10])
        func count(_ word: String) -> Int { b.node.snapshot().history.filter { $0.clip.text?.hasPrefix(word) == true }.count }
        XCTAssertEqual([count("new"), count("old"), count("pinned")], [20, 20, 1])
        XCTAssertNotNil(b.node.snapshot().history.first { $0.clip.text == "old 29" })
        for i in 0..<5 { _ = b.node.sendText("new \(i + 20)") }
        XCTAssertEqual([count("new"), count("old")], [20, 20])
        clock.advance(6 * day)
        b.node.queue.sync { b.node.prune() }
        XCTAssertEqual(count("old"), 20)
        clock.advance(day + 1)
        b.node.queue.sync { b.node.prune() }
        XCTAssertEqual([count("new"), count("old"), count("pinned")], [0, 0, 1])
    }

    // MARK: All or nothing

    func testAFileThatChangesAfterItWasCheckedRestoresNothing() throws {
        let b = try peer("Phone")
        let url = try backup(of: [text("one"), image(NCCrypto.random(900)), text("two"), image(NCCrypto.random(900)), text("three")])
        let checked = try b.node.readBackup(from: url, password: "password")
        let whole = try Data(contentsOf: url)
        for length in [whole.count - 1, whole.count - 200, whole.count - 1_500, 100] {
            try whole.prefix(length).write(to: url)
            XCTAssertThrowsError(try b.node.restoreBackup(checked)) { XCTAssertEqual($0 as? BackupError, .damaged) }
        }
        try FileManager.default.removeItem(at: url)
        XCTAssertThrowsError(try b.node.restoreBackup(checked))
        XCTAssertEqual(b.node.snapshot().history.count, 0)
        XCTAssertEqual(blobs(b), [], "no pictures without an item")
        try whole.write(to: url)
        XCTAssertEqual(try b.node.restoreBackup(checked).added, 5)
    }

    func testStoppedInBetweenNothingIsLeft() throws {
        let b = try peer("Phone")
        let url = try backup(of: (0..<40).map { image(NCCrypto.random(500 + $0)) })
        let node = b.node, stopped = Received<Bool>()
        let task = Task.detached {
            do { try node.restoreBackup(node.readBackup(from: url, password: "password")) { if $0 > 0.5 { withUnsafeCurrentTask { $0?.cancel() } } } }
            catch { stopped.add(error is CancellationError) }
        }
        b.waitUntil("stopped") { !stopped.all.isEmpty }
        _ = task
        XCTAssertEqual(stopped.all, [true])
        XCTAssertEqual(b.node.snapshot().history.count, 0)
        XCTAssertEqual(blobs(b), [])
        // The same when Nearclip was ended: what belongs to no item goes with the next start.
        let kept = try XCTUnwrap(b.node.sendImage(NCCrypto.random(500), mime: "image/png"))
        try b.node.store.storeBlob(Data([1, 2, 3]), for: newNearclipId())
        XCTAssertEqual(blobs(b).count, 2)
        try b.restart()
        XCTAssertEqual(blobs(b), [kept.id + ".bin"])
        XCTAssertEqual(b.node.blobData(for: kept.id)?.count, 500)
    }

    func testABackupThatCannotBeWritten() throws {
        let a = try peer("Mac")
        _ = a.node.sendText("text")
        XCTAssertThrowsError(try a.node.writeBackup(to: folder.appendingPathComponent("missing/x.nearclip"), password: "password"))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: folder.path), [])
    }
}
