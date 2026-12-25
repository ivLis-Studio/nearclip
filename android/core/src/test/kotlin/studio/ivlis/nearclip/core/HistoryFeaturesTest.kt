package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.addJsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.FileTransfers
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.engine.Repair
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.FileStore
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.file.Files
import java.text.Normalizer
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §12 between in-process engines over 127.0.0.1, with fake clocks where time matters. */
class HistoryFeaturesTest : EngineTest() {
    /** PROTOCOL §6.2: what was copied last, a moment before the other device is there, still reaches its clipboard. */
    @Test
    fun whatWasJustCopiedStillReachesTheClipboard() {
        var skew = 0L
        val clock = { System.currentTimeMillis() + skew }
        val a = Node("Phone that opens", clock = clock, tune = { it.copy(liveRetryMs = 60_000) })
        val b = Node("Mac that waits", clock = clock)
        pairQr(a, b)
        fun copy(text: String): String {
            skew += 1_000
            a.engine.sendText(text)
            return text
        }
        /** Where the Mac puts what the phone copied while the two were not connected. */
        fun places(copiedOnTheMac: String? = null, copied: () -> List<String>): List<String> {
            b.engine.setPaused(true)
            a.until("apart") { b.id !in a.engine.snapshot().online }
            val texts = copied()
            skew += 500
            b.mark()
            b.engine.setPaused(false)
            copiedOnTheMac?.let(b.engine::sendText)
            b.engine.connect(a.endpoint)
            return texts.map { b.clip(it) }.map { if (it.apply) "clipboard" else if (it.live) "nowhere" else "history" }
        }
        assertEquals(listOf("history", "clipboard"), places { listOf(copy("first"), copy("last")) })
        assertEquals(listOf("history"), places { listOf(copy("a minute ago")).also { skew += 60_000 } })
        assertEquals(listOf("history"), places { listOf(copy("before something from the history")).also { skew += 1_000; a.engine.noteClipboardWritten() } })
        // The Mac has a newer copy of its own, and keeps it.
        assertEquals(listOf("nowhere"), places(copiedOnTheMac = "on the Mac") { listOf(copy("before the copy on the Mac")) })
    }

    /** PROTOCOL §12.2: a peer that was away deletes what it alone had, the clearing side never asks for it, pins stay. */
    @Test
    fun clearReachesAnOfflinePeerAndKeepsPins() {
        val a = Node("Clearing Mac")
        val b = Node("Offline phone")
        pairQr(a, b)
        a.engine.sendText("pinned before clearing")
        val pinned = b.clip("pinned before clearing").clip
        a.engine.setPinned(pinned.id, true)
        b.until("pin arrives") { b.stored(pinned.id)?.pinned == true }
        a.engine.sendText("shared before clearing")
        val shared = b.clip("shared before clearing").clip

        a.stop()
        val only = assertNotNull(b.engine.sendText("copied only on the phone").clip)
        b.stop()

        a.start()
        a.engine.clearHistory()
        a.await<EngineEvent.ClipsDeleted>("cleared") { it is EngineEvent.ClipsDeleted && shared.id in it.ids }
        assertTrue(a.stored(pinned.id)?.pinned == true, "pinned clips stay")

        b.start()
        b.engine.connect(a.endpoint)
        b.await<EngineEvent.ClipsDeleted>("cleared on reconnect") { it is EngineEvent.ClipsDeleted && only.id in it.ids }
        b.until("shared clip gone") { b.stored(shared.id) == null }
        assertTrue(b.stored(pinned.id)?.pinned == true, "pinned clips stay")
        Thread.sleep(1_000)
        assertTrue(a.events.none { it is EngineEvent.ClipAdded && it.clip.id == only.id }, "the clearing side requested a cleared clip")
        assertNull(a.stored(only.id))

        // Copies made after the clear still sync.
        b.engine.sendText("after the clear")
        a.clip("after the clear")
    }

    /** PROTOCOL §12.4: last writer wins, changes made apart catch up, pinned clips come beyond the usual window. */
    @Test
    fun pinsAreLastWriterWinsAndCatchUp() {
        var skew = 0L
        val a = Node("Pin Mac", clock = { System.currentTimeMillis() + skew })
        val b = Node("Pin phone")
        pairQr(a, b)
        a.engine.sendText("pin me")
        val clip = b.clip("pin me").clip
        a.engine.setPinned(clip.id, true)
        b.until("pinned on the phone") { b.stored(clip.id)?.pinned == true }
        b.engine.setPinned(clip.id, false)
        a.until("unpinned on the Mac") { a.stored(clip.id)?.pinned == false }

        // Both change it while apart; the later change (on the clock a minute ahead) wins on both.
        b.engine.setPaused(true)
        a.until("apart") { b.id !in a.engine.snapshot().online }
        b.engine.setPinned(clip.id, true)
        skew = 60_000
        a.engine.setPinned(clip.id, true)
        a.engine.setPinned(clip.id, false)
        b.engine.setPaused(false)
        b.engine.connect(a.endpoint)
        b.until("the later unpin wins") { b.stored(clip.id)?.pinned == false }
        a.until("together again") { b.id in a.engine.snapshot().online }
        Thread.sleep(500)
        assertFalse(assertNotNull(a.stored(clip.id)).pinned)
        assertEquals(a.stored(clip.id)?.pinTs, b.stored(clip.id)?.pinTs)

        // A pin made while the phone is off reaches it when it is back.
        b.stop()
        a.engine.setPinned(clip.id, true)
        b.start()
        b.engine.connect(a.endpoint)
        b.until("pin caught up") { b.stored(clip.id)?.pinned == true }

        // Pinned clips are caught up beyond the 7-day window and the receiver's retention.
        skew += 8 * NearclipEngine.DAY
        val d = Node("New tablet")
        d.engine.setRetention(1)
        pairQr(a, d)
        d.until("old pinned clip") { d.stored(clip.id)?.pinned == true }
    }

    /**
     * PROTOCOL §12.2: the tombstones of a clear go only to devices without clear1, live and in inventories. A clear1 peer
     * gets the marker instead, which keeps the clips pinned there. Other tombstones still go to everyone.
     */
    @Test
    fun clearTombstonesStayOutOfInventoriesForClear1Peers() {
        val a = Node("Clearing tablet")
        val cleared = assertNotNull(a.engine.sendText("cleared later").clip)
        val deleted = assertNotNull(a.engine.sendText("deleted by hand").clip)
        a.engine.delete(listOf(deleted.id))
        val older = RawPeer(a, Msg.FEATURES - "clear1")
        older.next("inv")
        a.engine.clearHistory()
        assertEquals(listOf(cleared.id), ids(older.next("del"), "items"), "the live del to older peers stays")

        val olderInv = RawPeer(a, Msg.FEATURES - "clear1").next("inv")
        assertEquals(setOf(cleared.id, deleted.id), ids(olderInv, "dels").toSet())
        assertNull(olderInv.obj("clear"))
        val inv = RawPeer(a, Msg.FEATURES).next("inv")
        assertEquals(listOf(deleted.id), ids(inv, "dels"))
        assertNotNull(inv.obj("clear"))

        // Which tombstones came from a clear is persisted.
        a.restart()
        assertEquals(listOf(deleted.id), ids(RawPeer(a, Msg.FEATURES).next("inv"), "dels"))
    }

    /**
     * PROTOCOL §12.2: an inventory's deletions skip a clip pinned here that its marker covers (an older device lists the
     * tombstones of its clear there), unpinned clips still go, and a live del still deletes a pinned clip (§12.4).
     */
    @Test
    fun inventoryDeletionsKeepPinnedClipsTheMarkerCovers() {
        var skew = 0L
        val a = Node("Pinning phone", clock = { System.currentTimeMillis() + skew })
        val pinned = assertNotNull(a.engine.sendText("pinned here").clip)
        a.engine.setPinned(pinned.id, true)
        // A minute later on this device's clock, so newer than the marker below.
        skew = 60_000
        val unpinned = assertNotNull(a.engine.sendText("unpinned and newer").clip)
        assertTrue(a.stored(pinned.id)?.pinned == true)
        val watcher = RawPeer(a, Msg.FEATURES)
        watcher.next("inv")
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")

        a.mark()
        val now = System.currentTimeMillis()
        peer.send(buildJsonObject {
            put("t", "inv")
            putJsonArray("clips") {}
            putJsonArray("dels") { for (c in listOf(pinned, unpinned)) addJsonObject { put("id", c.id); put("ts", now) } }
            putJsonObject("clear") { put("id", newId()); put("ageMs", 30_000) }
        })
        a.await<EngineEvent.ClipsDeleted>("unpinned clip deleted") { it is EngineEvent.ClipsDeleted && unpinned.id in it.ids }
        assertTrue(a.stored(pinned.id)?.pinned == true, "the pinned clip stays")
        assertTrue(a.events.drop(a.cursor).none { it is EngineEvent.ClipsDeleted && pinned.id in it.ids })
        assertEquals(listOf(unpinned.id), ids(watcher.next("del"), "items"), "only the deleted clip is passed on")

        peer.send(buildJsonObject { put("t", "del"); putJsonArray("items") { addJsonObject { put("id", pinned.id); put("ts", now) } } })
        a.await<EngineEvent.ClipsDeleted>("pinned clip deleted") { it is EngineEvent.ClipsDeleted && pinned.id in it.ids }
        assertNull(a.stored(pinned.id))
        assertEquals(listOf(pinned.id), ids(watcher.next("del"), "items"))
    }

    /** PROTOCOL §12.4: a pin from 1.3 has no pinTs; it loads as pinTs 1, the oldest pin change, and is advertised to pin1 peers. */
    @Test
    fun pinsWithoutPinTsLoadAsTheOldestPinChange() {
        val a = Node("Updated Mac")
        val missing = assertNotNull(a.engine.sendText("pinned in 1.3").clip)
        val zero = assertNotNull(a.engine.sendText("pinned with pinTs 0").clip)
        a.stop()
        // The stored history as 1.3 left it: pinned, without pinTs (or with 0).
        a.storedBy18 { clips, state ->
            clips.map { c ->
                when (c.str("id")) {
                    missing.id -> JsonObject(c + ("pinned" to JsonPrimitive(true)) - "pinTs")
                    zero.id -> JsonObject(c + ("pinned" to JsonPrimitive(true)) + ("pinTs" to JsonPrimitive(0)))
                    else -> c
                }
            } to state
        }

        a.start()
        for (c in listOf(missing, zero)) {
            val loaded = assertNotNull(a.stored(c.id))
            assertTrue(loaded.pinned)
            assertEquals(1L, loaded.pinTs)
        }
        val entries = assertNotNull(RawPeer(a, Msg.FEATURES).next("inv").arr("clips")).objects().associateBy { it.str("id") }
        for (c in listOf(missing, zero)) {
            val entry = assertNotNull(entries[c.id])
            assertEquals(true, entry.bool("pinned"))
            assertEquals(1L, entry.long("pinTs"))
        }

        // The next save keeps it.
        a.stop()
        val store = FileStore(a.dir)
        val saved = store.documents(Persistence.CLIPS).flatMap { Wire.parseObject(store.read(it)!!).arr("items")!!.objects() }
        assertEquals(listOf(1L, 1L), saved.filter { it.str("id") == missing.id || it.str("id") == zero.id }.map { it.long("pinTs") })
    }

    /** PROTOCOL §12.4: snippets are pinned history, never put on a clipboard, never a clipboard action, never sensitive. */
    @Test
    fun snippetsArePinnedHistoryThatIsNeverApplied() {
        val a = Node("Snippet Mac")
        val b = Node("Snippet phone")
        pairQr(a, b)
        b.engine.sendText("copied on the phone")
        assertTrue(a.clip("copied on the phone").apply)
        val order = a.engine.clipboardOrder()

        val saved = a.engine.saveSnippet("221B Baker Street")
        val snippet = assertNotNull(saved.clip)
        assertEquals(1, saved.peers)
        assertTrue(snippet.pinned && snippet.snippet && snippet.pinTs > 0)
        val got = b.clip("221B Baker Street")
        assertFalse(got.live)
        assertFalse(got.apply)
        assertTrue(got.clip.snippet)
        assertTrue(got.clip.pinned)
        assertEquals(order, a.engine.clipboardOrder(), "a snippet is not a clipboard action")
        assertNull(assertNotNull(a.engine.saveSnippet("4242 4242 4242 4242").clip).sensitive)

        b.mark()
        val edited = assertNotNull(a.engine.editSnippet(snippet.id, "10 Downing Street").clip)
        assertNotEquals(snippet.id, edited.id)
        b.await<EngineEvent.ClipsDeleted>("old snippet deleted") { it is EngineEvent.ClipsDeleted && snippet.id in it.ids }
        val again = b.clip("10 Downing Street")
        assertTrue(again.clip.snippet && again.clip.pinned && !again.apply)
    }

    /** PROTOCOL §12.3: the recipient says why it did not store a manual clip; a retry clears it, a receipt replaces it. */
    @Test
    fun refusedReceiptsAreKeptUntilRetried() {
        val a = Node("Sender")
        val b = Node("Recipient")
        pairQr(a, b)
        b.engine.setPolicy(a.id, SyncPolicy(receive = false))
        val sent = assertNotNull(a.engine.sendText("for the phone only", recipient = b.id, requestReceipt = true).clip)
        a.until("refusal") { a.stored(sent.id)?.refused == "policy" }
        assertFalse(assertNotNull(a.stored(sent.id)).delivered)
        assertNull(b.stored(sent.id), "nothing is stored")

        // The recipient answers only after the reason has been looked at: its events come from the thread that also reads what arrives.
        val held = CountDownLatch(1)
        val looked = CountDownLatch(1)
        b.engine.listener = { held.countDown(); looked.await(); b.events.add(it) }
        b.engine.rename("Busy recipient")
        assertTrue(held.await(5, TimeUnit.SECONDS))
        try {
            assertTrue(a.engine.retryClip(sent.id))
            assertNull(assertNotNull(a.stored(sent.id)).refused, "retrying clears the reason")
        } finally {
            looked.countDown()
        }
        a.until("refused again") { a.stored(sent.id)?.refused == "policy" }

        b.engine.setPolicy(a.id, SyncPolicy())
        b.mark()
        assertTrue(a.engine.retryClip(sent.id))
        b.clip("for the phone only")
        a.until("receipt replaces the refusal") { a.stored(sent.id)?.let { it.delivered && it.refused == null } == true }

        b.engine.setSyncImages(false)
        b.engine.snapshot()
        val image = assertNotNull(a.engine.sendImage(Random(3).nextBytes(4096), "image/png", recipient = b.id, requestReceipt = true).clip)
        a.until("image refusal") { a.stored(image.id)?.refused == "images" }
        assertNull(b.stored(image.id))
    }

    /** PROTOCOL §12.5: html and rtf travel with the text, persist, and are dropped (not the clip) when invalid. */
    @Test
    fun formatsTravelWithTheTextWithinLimits() {
        val a = Node("Rich Mac")
        val b = Node("Rich phone")
        pairQr(a, b)
        val html = "<p><b>Bold</b> and <i>italic</i> 안녕</p>"
        val rtf = B64u.encode("{\\rtf1\\ansi {\\b Bold} and italic}".toByteArray())
        a.engine.sendText("Bold and italic 안녕", html = html, rtf = rtf)
        val got = b.clip("Bold and italic 안녕").clip
        assertTrue(got.hasHtml && got.hasRtf)
        assertEquals(Formats(html, rtf), b.engine.formats(got))

        val big = "<p>" + "x".repeat(Formats.MAX_BYTES) + "</p>"
        val plain = assertNotNull(a.engine.sendText("too much formatting", html = big, rtf = "not base64!").clip)
        assertFalse(plain.hasFormats)
        assertFalse(b.clip("too much formatting").clip.hasFormats)
        assertFalse(assertNotNull(a.engine.sendText("482915", otp = true, html = "<b>482915</b>").clip).hasFormats, "codes carry no formats")

        b.restart()
        assertEquals(Formats(html, rtf), b.formats(got.id))

        // Receivers keep the clip and ignore malformed or oversized formats.
        val wire = buildJsonObject {
            put("id", "11111111-2222-4333-8444-555555555555"); put("ts", 1L); put("src", a.id); put("kind", "text"); put("text", "t")
            put("html", "x".repeat(Formats.MAX_BYTES + 1)); put("rtf", "%%%")
        }
        assertNotNull(Clip.fromWire(wire, "g", 1L))
        assertEquals(Formats.NONE, Formats.fromWire(wire))
        assertNotNull(Formats.valid("x".repeat(Formats.MAX_BYTES), null).html)
        assertNotNull(Formats.valid(null, B64u.encode(ByteArray(Formats.MAX_BYTES))).rtf)
        assertNull(Formats.valid(null, B64u.encode(ByteArray(Formats.MAX_BYTES + 1))).rtf)
    }

    /** PROTOCOL §12.6: sensitive text is deleted with tombstones 10 minutes after its ordering time; it is never pinned. */
    @Test
    fun sensitiveTextExpiresAfterTenMinutes() {
        var skew = 0L
        val a = Node("Sensitive Mac", clock = { System.currentTimeMillis() + skew })
        val b = Node("Sensitive phone")
        pairQr(a, b)
        val card = assertNotNull(a.engine.sendText("4111 1111 1111 1111", detectSensitive = true).clip)
        assertEquals("card", card.sensitive)
        val got = b.clip("4111 1111 1111 1111").clip
        assertEquals("card", got.sensitive)
        assertNull(assertNotNull(a.engine.sendText("4111 1111 1111 1111 copied without detection").clip).sensitive)
        val code = assertNotNull(a.engine.sendText("482915", otp = true, detectSensitive = true).clip)
        assertNull(code.sensitive)

        a.engine.setPinned(card.id, true)
        a.engine.setPinned(code.id, true)
        b.engine.setPinned(got.id, true)
        assertFalse(assertNotNull(a.stored(card.id)).pinned)
        assertFalse(assertNotNull(a.stored(code.id)).pinned)
        assertFalse(assertNotNull(b.stored(got.id)).pinned)

        skew = 9 * 60_000L
        Thread.sleep(600)
        assertNotNull(a.stored(card.id), "still there after 9 minutes")
        a.mark(); b.mark()
        skew = 10 * 60_000L
        a.await<EngineEvent.ClipsDeleted>("expired") { it is EngineEvent.ClipsDeleted && card.id in it.ids }
        b.await<EngineEvent.ClipsDeleted>("tombstone") { it is EngineEvent.ClipsDeleted && card.id in it.ids }
        assertNull(b.stored(card.id))
    }

    /** PROTOCOL §12.7: one batch per copy, taken automatically or as a whole, with the apply flag of 6.1. */
    @Test
    fun copiedFilesArriveAsOneBatch() {
        val a = Node("Files Mac")
        val b = Node("Files PC")
        pairQr(a, b)
        val dir = Files.createTempDirectory("nearclip-copied-").toFile().also { temps.add(it) }
        val report = File(dir, "Report.pdf").apply { writeBytes(Random(1).nextBytes(300_000)) }
        val notes = File(dir, "Notes.txt").apply { writeBytes("hello".toByteArray()) }
        val queued = a.engine.offerCopiedFiles(listOf(report, notes))
        assertEquals(2, queued.ids.size)
        assertEquals(1, queued.peers)
        val done = b.await<EngineEvent.FileBatchReceived>("batch", 30_000) { it is EngineEvent.FileBatchReceived && it.batch == queued.batch }
        assertTrue(done.apply)
        assertEquals(a.id, done.from)
        assertEquals(setOf("Report.pdf", "Notes.txt"), done.files.map { it.name }.toSet())
        for (f in done.files) {
            val out = ByteArrayOutputStream()
            b.engine.exportReceivedFile(f.id, out)
            assertContentEquals(File(dir, f.name).readBytes(), out.toByteArray())
        }

        // With "Receive copied files automatically" off, the batch waits; a copy made meanwhile is newer.
        b.engine.setReceiveCopiedFiles(false)
        val photo = File(dir, "Photo.heic").apply { writeBytes(Random(2).nextBytes(50_000)) }
        val second = a.engine.offerCopiedFiles(listOf(photo))
        b.until("waiting batch") { b.engine.snapshot().fileTransfers.any { it.batch == second.batch && it.status == "offered" } }
        Thread.sleep(5) // of two copies in the same millisecond none is newer
        b.engine.sendText("copied on the PC meanwhile")
        assertEquals(listOf(true), b.engine.acceptBatch(second.batch).map { it.second })
        val late = b.await<EngineEvent.FileBatchReceived>("accepted batch", 30_000) { it is EngineEvent.FileBatchReceived && it.batch == second.batch }
        assertFalse(late.apply)

        val third = a.engine.offerCopiedFiles(listOf(report, notes))
        b.until("third batch waits") { b.engine.snapshot().fileTransfers.count { it.batch == third.batch && it.status == "offered" } == 2 }
        assertEquals(2, b.engine.declineBatch(third.batch))
        a.until("declined as a whole") {
            a.engine.snapshot().fileTransfers.filter { it.batch == third.batch }.let { l -> l.size == 2 && l.all { it.status == "declined" } }
        }

        // PROTOCOL §12.9
        val usage = b.engine.storageUsage()
        assertEquals(3, usage.files)
        assertEquals(300_005L + 50_000L, usage.fileBytes)
        assertEquals(3, b.engine.deleteAllReceivedFiles())
        assertEquals(0, b.engine.storageUsage().files)
    }

    /** PROTOCOL §12.7: on a device that asks first, only the newest waiting copy stays, and the older one closes on both ends. */
    @Test
    fun newerWaitingCopyReplacesOlder() {
        val a = Node("Copies Mac")
        val b = Node("Copies Phone")
        pairQr(a, b)
        b.engine.setReceiveCopiedFiles(false)
        val dir = Files.createTempDirectory("nearclip-copies-").toFile().also { temps.add(it) }
        val one = File(dir, "One.txt").apply { writeText("one") }
        val two = File(dir, "Two.txt").apply { writeText("two") }
        val first = a.engine.offerCopiedFiles(listOf(one, two))
        b.until("first copy waits") { b.engine.snapshot().fileTransfers.count { it.batch == first.batch && it.status == "offered" } == 2 }
        val second = a.engine.offerCopiedFiles(listOf(File(dir, "Three.txt").apply { writeText("three") }))
        b.until("second copy waits") { b.engine.snapshot().fileTransfers.any { it.batch == second.batch && it.status == "offered" } }
        b.until("first copy replaced") { b.engine.snapshot().fileTransfers.filter { it.batch == first.batch }.all { it.status == "declined" } }
        a.until("sender closed the first copy") {
            a.engine.snapshot().fileTransfers.filter { it.batch == first.batch }.let { l -> l.size == 2 && l.all { it.status == "declined" } }
        }
        assertTrue(a.engine.snapshot().fileTransfers.filter { it.batch == second.batch }.none { it.terminal })
        assertEquals(listOf(true), b.engine.acceptBatch(second.batch).map { it.second })
        b.await<EngineEvent.FileBatchReceived>("newest copy", 30_000) { it is EngineEvent.FileBatchReceived && it.batch == second.batch }
    }

    /** PROTOCOL §6.8: names travel and are stored in NFC; macOS hands out decomposed Korean names. */
    @Test
    fun fileNamesTravelInNfc() {
        val composed = "한글 메모.txt"
        val decomposed = Normalizer.normalize(composed, Normalizer.Form.NFD)
        assertNotEquals(composed, decomposed)
        // One function names offers we send, offers we receive and the journal we load.
        assertEquals(composed, FileTransfers.safeName(decomposed))
        assertEquals(composed, FileTransfers.safeName("/Users/me/Desktop/${decomposed}"))
        // With a mark that turns the direction around, a program looks like a picture.
        assertEquals("photognp.exe", FileTransfers.safeName("photo\u202Egnp.exe"))
        assertEquals("x" + "😀".repeat(79), FileTransfers.safeName("x" + "😀".repeat(100)), "no half of a character at the end")

        val a = Node("Names Mac")
        val b = Node("Names Phone")
        pairQr(a, b)
        val id = a.engine.queueFile(decomposed.toByteArray().inputStream(), decomposed, b.id)
        assertEquals(composed, a.engine.snapshot().fileTransfers.single { it.id == id }.name)
        b.until("received") { b.engine.snapshot().fileTransfers.any { it.id == id && it.status == "completed" } }
        assertEquals(composed, b.engine.snapshot().fileTransfers.single { it.id == id }.name)
        a.until("receipt") { a.engine.snapshot().fileTransfers.any { it.id == id && it.status == "completed" } }
        b.restart()
        assertEquals(composed, b.engine.snapshot().fileTransfers.single { it.id == id }.name)
    }

    /** PROTOCOL §12.8: a member that missed a rotation, or shows another group tag, needs pairing again. */
    @Test
    fun membersThatMissedARotationNeedPairingAgainUnlessTheyCanShowWhoTheyAre() {
        var skew = 0L
        val a = Node("Repair Mac", clock = { System.currentTimeMillis() + skew }, tune = { it.copy(repairGraceMs = 30_000) })
        val b = Node("Removed phone")
        val c = Node("Offline tablet")
        pairQr(a, b)
        pairQr(a, c)
        c.stop()
        a.until("tablet offline") { c.id !in a.engine.snapshot().online }
        val oldTag = a.engine.snapshot().groupTag
        a.engine.removeMember(b.id)
        assertNotEquals(oldTag, a.engine.snapshot().groupTag, "removal rotates the key")
        assertEquals(emptyMap(), a.engine.snapshot().repair, "nothing during the grace period")
        skew = 30_000
        a.until("the grace period is over") { a.engine.snapshot().waiting == setOf(c.id) }
        assertEquals(emptyMap(), a.engine.snapshot().repair, "it comes back by itself (§16.2)")
        // Versions before 1.9 never said who they are.
        a.forgetKeyOf(c.id)
        a.until("rekey after the grace period") { a.engine.snapshot().repair[c.id] == Repair.REKEY }
        assertEquals(emptySet(), a.engine.snapshot().waiting)
        assertFalse(b.id in a.engine.snapshot().repair)
        a.restart()
        assertEquals(Repair.REKEY, a.engine.snapshot().repair[c.id], "the rotation time is persisted")

        c.start()
        pairQr(a, c)
        assertEquals(emptyMap(), a.engine.snapshot().repair)
        c.stop()
        a.until("tablet offline again") { c.id !in a.engine.snapshot().online }
        assertEquals(emptyMap(), a.engine.snapshot().repair)
        a.engine.onServiceDiscovered(DiscoveredService(c.id, "Offline tablet", Platform.CLI, "0123456789abcdef", false, listOf(Endpoint("127.0.0.1", 9))))
        a.until("mismatch") { a.engine.snapshot().repair[c.id] == Repair.MISMATCH }
    }
}
