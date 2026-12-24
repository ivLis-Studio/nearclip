package studio.ivlis.nearclip.core

import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.FileTransfer
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.str
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.nio.file.Files
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §14.6 with a raw peer as the sender, so that a test decides how far a file is when the network changes. */
class FileReceptionTest : EngineTest() {
    private val mib = Plain.CHUNK_SIZE

    private class SentFile(val content: ByteArray, val batch: String? = null, val count: Int = 1, val total: Int = content.size) {
        val id = newId()
        val sha = Hex.encode(Crypto.sha256(content))
    }

    private fun RawPeer.offer(f: SentFile) = send(buildJsonObject {
        put("t", "file_offer"); put("id", f.id); put("name", "File.bin"); put("size", f.content.size); put("sha", f.sha)
        if (f.batch != null) putJsonObject("clip") { put("batch", f.batch); put("count", f.count); put("total", f.total); put("ageMs", 0) }
    })

    private fun RawPeer.chunk(f: SentFile, index: Int) = sendChunk(f.id, index, f.content.copyOfRange(index * mib, minOf(f.content.size, (index + 1) * mib)))

    private fun RawPeer.pullOf(f: SentFile): Long? = next("file_pull").also { assertEquals(f.id, it.str("id")) }.long("index")

    private fun Node.file(f: SentFile): FileTransfer = engine.snapshot().fileTransfers.single { it.id == f.id }

    /** Status, why it waits and how much of it is here. */
    private fun Node.state(f: SentFile) = file(f).let { Triple(it.status, it.waitReason, it.bytes.toInt()) }

    private fun Node.metered(on: Boolean) = engine.setMetered(on, everySession = true)

    @Test
    fun aFileThatIsOnItsWayPausesAndGoesOnByItself() {
        val a = Node("Phone")
        a.engine.setAutoReceive(wifi = 20L * mib, mobile = 2L * mib)
        val peer = RawPeer(a, Msg.FEATURES)
        val f = SentFile(Random(1).nextBytes(6 * mib + 5))
        peer.offer(f)
        assertEquals(0, peer.pullOf(f))
        peer.chunk(f, 0)
        a.until("first chunk") { a.file(f).bytes == mib.toLong() }
        a.metered(true)
        assertEquals(f.id, peer.next("file_pause").str("id"))
        assertEquals(Triple("active", "wifi", mib), a.state(f))
        peer.chunk(f, 1) // was on its way already
        a.metered(true)
        assertTrue(peer.drain().none { it.str("t") in listOf("file_pull", "file_pause") })
        assertEquals(Triple("active", "wifi", mib), a.state(f))

        // The sender comes back while it still waits: it hears that again.
        peer.close()
        a.until("offline") { a.engine.snapshot().online.isEmpty() }
        assertEquals("wifi", a.state(f).second, "it would also wait on the next connection")
        val again = RawPeer(a, Msg.FEATURES, id = peer.id)
        again.offer(f)
        assertEquals(f.id, again.next("file_pause").str("id"))
        a.metered(false)
        assertEquals(1, again.pullOf(f))
        for (i in 1..4) again.chunk(f, i)
        assertEquals(5, again.pullOf(f))

        // What is missing now is within the limit for mobile data.
        a.metered(true)
        assertTrue(again.drain().none { it.str("t") == "file_pause" })
        for (i in 5..6) again.chunk(f, i)
        assertEquals("completed", again.next("file_status").str("status"))
        val done = a.file(f)
        assertTrue(done.completedAt > 0 && done.inLibrary && done.waitReason == null && !done.overMobile)
        val out = ByteArrayOutputStream()
        a.engine.exportReceivedFile(f.id, out)
        assertContentEquals(f.content, out.toByteArray())
    }

    @Test
    fun aFileAcceptedOverMobileDataGoesOnThere() {
        val a = Node("Phone")
        a.engine.setAutoReceive(wifi = 3L * mib, mobile = 0)
        a.metered(true)
        val peer = RawPeer(a, Msg.FEATURES)
        val waiting = SentFile(Random(2).nextBytes(2 * mib))
        val large = SentFile(Random(3).nextBytes(4 * mib))
        val empty = SentFile(ByteArray(0))
        for (f in listOf(waiting, large, empty)) peer.offer(f)
        peer.drain()
        assertEquals(Triple("offered", "wifi", 0), a.state(waiting))
        assertEquals(Triple("offered", null, 0), a.state(large), "too large on every connection: it asks")
        assertEquals(Triple("offered", "wifi", 0), a.state(empty))
        assertTrue(a.engine.acceptFile(waiting.id))
        assertEquals(0, peer.pullOf(waiting))
        peer.chunk(waiting, 0)
        a.until("first chunk") { a.file(waiting).bytes == mib.toLong() }
        a.restart()
        a.metered(true)
        a.engine.setAutoReceive(wifi = 3L * mib, mobile = 0)
        val again = RawPeer(a, Msg.FEATURES, id = peer.id)
        again.offer(waiting)
        assertEquals(1, again.pullOf(waiting))
        again.chunk(waiting, 1)
        assertEquals("completed", again.next("file_status").str("status"))

        // Accepted at home, so it does not follow the user out on mobile data, until the user says so.
        a.metered(false)
        again.offer(large)
        assertTrue(a.engine.acceptFile(large.id))
        assertEquals(0, again.pullOf(large))
        a.metered(true)
        again.next("file_pause")
        assertEquals(Triple("active", "wifi", 0), a.state(large))
        assertTrue(a.engine.acceptFile(large.id))
        assertEquals(0, again.pullOf(large))
        assertNull(a.state(large).second)
        assertFalse(a.engine.acceptFile(large.id), "there is nothing left to accept")
        assertFalse(a.engine.acceptFile(newId()))
    }

    @Test
    fun aMeteredNetworkOnlyCountsForRemoteSessions() {
        val a = Node("Phone")
        a.engine.setAutoReceive(wifi = 3L * mib, mobile = 0)
        a.engine.setMetered(true)
        val peer = RawPeer(a, Msg.FEATURES)
        val f = SentFile(Random(4).nextBytes(100))
        peer.offer(f)
        assertEquals(0, peer.pullOf(f))
    }

    @Test
    fun changedLimitsTakeWhatWaited() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES)
        a.engine.setAutoReceive(wifi = 0, mobile = null)
        val small = SentFile(ByteArray(10))
        val large = SentFile(Random(5).nextBytes(2 * mib))
        for (f in listOf(small, large)) peer.offer(f)
        peer.drain()
        for (f in listOf(small, large)) assertEquals(Triple("offered", null, 0), a.state(f))
        a.engine.setPolicy(peer.id, SyncPolicy(receive = false))
        a.engine.setAutoReceive(wifi = mib.toLong(), mobile = 0)
        assertTrue(peer.drain().none { it.str("t") == "file_pull" }, "receiving from this device is off")
        a.engine.setPolicy(peer.id, SyncPolicy())
        assertEquals(0, peer.pullOf(small))
        assertEquals("offered", a.state(large).first)
        a.engine.setAutoReceive(wifi = null, mobile = 0)
        assertEquals(0, peer.pullOf(large))
    }

    /** The whole batch counts, and only what is still missing of it. */
    @Test
    fun aCopiedBatchIsDecidedAsAWhole() {
        val a = Node("PC")
        a.engine.setAutoReceive(wifi = 5L * mib, mobile = 2L * mib)
        a.metered(true)
        val peer = RawPeer(a, Msg.FEATURES)
        fun batch(vararg sizes: Int): List<SentFile> = newId().let { id -> sizes.map { SentFile(Random(it).nextBytes(it), id, sizes.size, sizes.sum()) } }
        val (first, second, third) = batch(2 * mib, mib, 10)
        for (f in listOf(first, second)) peer.offer(f)
        peer.drain()
        for (f in listOf(first, second)) assertEquals(Triple("offered", "wifi", 0), a.state(f), "each file alone would fit")
        a.metered(false)
        assertEquals(setOf(0L), setOf(peer.next("file_pull"), peer.next("file_pull")).map { it.long("index") }.toSet())
        peer.chunk(first, 0)
        a.until("first chunk") { a.file(first).bytes == mib.toLong() }
        a.metered(true)
        val paused = List(2) { peer.next("file_pause").str("id") }
        assertEquals(setOf(first.id, second.id), paused.toSet())
        peer.offer(third)
        peer.next("file_pause")
        assertEquals("wifi", a.state(third).second, "a later file follows the batch and waits with it")
        assertEquals(setOf(first.id, second.id, third.id), a.engine.acceptBatch(first.batch!!).filter { it.second }.map { it.first }.toSet())
        repeat(3) { peer.next("file_pull") }
        for (f in listOf(first to 1, second to 0, third to 0)) peer.chunk(f.first, f.second)
        val done = a.await<EngineEvent.FileBatchReceived>("batch") { it is EngineEvent.FileBatchReceived }
        assertEquals(3, done.files.size)

        // A batch that turns out to be more than it said.
        val liar = newId()
        val told = SentFile(ByteArray(100), liar, count = 2, total = 150)
        peer.offer(told)
        a.until("the first one is taken") { a.engine.snapshot().fileTransfers.any { it.id == told.id } }
        val more = SentFile(ByteArray(100), liar, count = 2, total = 150)
        peer.offer(more)
        while (true) if (peer.next("file_status").let { it.str("id") == more.id && it.str("status") == "declined" }) break
        val last = SentFile(ByteArray(50), liar, count = 2, total = 150)
        val extra = SentFile(ByteArray(0), liar, count = 2, total = 150)
        for (f in listOf(last, extra)) peer.offer(f)
        while (true) if (peer.next("file_status").let { it.str("id") == extra.id && it.str("status") == "declined" }) break

        // Or that says later that it is larger: 5 of 10 bytes were taken, and the next file says that it belongs to 200 MB.
        val growing = newId()
        val small = SentFile(ByteArray(5), growing, count = 2, total = 10)
        peer.offer(small)
        for ((count, total) in listOf(20 to 200_000_000, 2 to 200_000_000, 20 to 10, 2 to 7)) {
            val grown = SentFile(ByteArray(5), growing, count, total)
            peer.offer(grown)
            while (true) if (peer.next("file_status").let { it.str("id") == grown.id && it.str("status") == "declined" }) break
        }
        val rest = SentFile(ByteArray(5), growing, count = 2, total = 10)
        peer.offer(rest)
        a.until("the rest is taken") { a.engine.snapshot().fileTransfers.any { it.id == rest.id && it.status == "active" } }
    }

    /** DESIGN §9.13: the app put the file into the user's folder. */
    @Test
    fun aSavedFileLeavesNearclipAndStaysInTheList() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES)
        val f = SentFile(Random(6).nextBytes(3_000))
        assertFalse(a.engine.markFileSaved(f.id, "content://folder/1", "Downloads"))
        peer.offer(f)
        peer.pullOf(f)
        assertFalse(a.engine.markFileSaved(f.id, "content://folder/1", "Downloads"), "it is not complete yet")
        peer.chunk(f, 0)
        peer.next("file_status")
        assertEquals(1, a.engine.storageUsage().files)
        assertTrue(a.engine.markFileSaved(f.id, "content://folder/1", "Downloads"))
        assertFalse(a.engine.markFileSaved(f.id, "content://folder/2", "Downloads"))
        assertEquals(0, a.engine.storageUsage().files)
        assertFailsWith<IOException> { a.engine.exportReceivedFile(f.id, ByteArrayOutputStream()) }
        a.restart()
        val row = assertNotNull(a.engine.snapshot().fileTransfers.singleOrNull())
        assertEquals(listOf("completed", "content://folder/1", "Downloads"), listOf(row.status, row.savedTo, row.savedIn))
        assertFalse(row.inLibrary)
        val again = RawPeer(a, Msg.FEATURES, id = peer.id)
        again.offer(f)
        assertEquals("completed", again.next("file_status").str("status"), "the sender still gets its receipt")
        a.engine.dismissFile(f.id)
        assertTrue(a.engine.snapshot().fileTransfers.isEmpty())
    }

    private fun Node.stored() = File(dir, "transfers").list().orEmpty().toSet()

    /** The rows of finished transfers stay in the list and do not keep the content. */
    @Test
    fun aFileForSeveralDevicesIsStoredOnceAndNoLongerThanNeeded() {
        val a = Node("Mac")
        val b = Node("Studio")
        val c = Node("PC")
        pairQr(a, b)
        pairQr(a, c)
        b.engine.setReceiveCopiedFiles(false)
        val dir = Files.createTempDirectory("nearclip-several-").toFile().also { temps.add(it) }
        val batch = a.engine.offerCopiedFiles(listOf(File(dir, "Report.pdf").apply { writeBytes(Random(7).nextBytes(3_000)) }))
        assertEquals(2, batch.ids.size)
        a.until("one has it") { a.engine.snapshot().fileTransfers.map { it.status }.toSet() == setOf("completed", "waiting") }
        assertEquals(1, a.stored().size, "the other may still take it")
        b.until("offered") { b.engine.snapshot().fileTransfers.isNotEmpty() }
        b.engine.acceptBatch(batch.batch)
        a.until("both have it") { a.engine.snapshot().fileTransfers.all { it.status == "completed" } }
        assertEquals(2, a.engine.snapshot().fileTransfers.size)
        assertEquals(emptySet(), a.stored())
    }

    /** Android ends an app at any time, also while it takes in a file or before it could delete one. */
    @Test
    fun whatNoTransferNeedsIsDeletedAtTheNextStart() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES)
        val f = SentFile(Random(8).nextBytes(3_000))
        peer.offer(f)
        peer.pullOf(f)
        peer.chunk(f, 0)
        peer.next("file_status")
        val kept = a.stored()
        assertEquals(1, kept.size)
        a.stop()
        for (name in listOf("sealed-123.part", newId() + ".sealed", newId() + ".data")) File(a.dir, "transfers/$name").writeText("left")
        a.start()
        a.until("deleted") { a.stored() == kept }
        val out = ByteArrayOutputStream()
        a.engine.exportReceivedFile(f.id, out)
        assertContentEquals(f.content, out.toByteArray())

        // A list that cannot be read says nothing about what is needed.
        a.stop()
        File(a.dir, "file-transfers.json").writeText("NCV1 is damaged")
        a.start()
        Thread.sleep(300)
        assertEquals(kept, a.stored())
    }
}
