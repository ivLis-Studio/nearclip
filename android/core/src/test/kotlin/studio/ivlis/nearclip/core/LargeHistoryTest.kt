package studio.ivlis.nearclip.core

import studio.ivlis.nearclip.core.crypto.utf8Size
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.ClipList
import studio.ivlis.nearclip.core.engine.Deletion
import studio.ivlis.nearclip.core.engine.Deletions
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.engine.Pieces
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.core.model.ContentKey
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.TextKinds
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.store.Store
import java.io.File
import java.nio.file.Files
import java.util.concurrent.atomic.AtomicInteger
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §7: a history of ten thousand texts and a thousand images, which is stored in pieces, and the way there from the one file of 1.8. */
class LargeHistoryTest : EngineTest() {
    private fun keeper(name: String, texts: Int = 10_000, bytes: Long = 100_000_000, images: Int = 1_000, clock: () -> Long = System::currentTimeMillis) =
        Node(name, clock = clock, tune = { it.copy(retentionDays = 0, imageRetentionDays = 0, maxTexts = texts, maxTextBytes = bytes, maxImages = images) })

    private fun Node.image(seed: Int, size: Int = 500): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(size), "image/png").clip)

    private fun Node.files(): Map<String, Long> = (dir.listFiles()!! + File(dir, "blobs").listFiles()!!).filter { it.isFile }.associate { it.name to it.lastModified() * 100_000 + it.length() }

    /** The files that something writes, once it is on the disk. */
    private fun Node.writes(what: () -> Unit): Map<String, Long> {
        Thread.sleep(700)
        val before = files()
        what()
        Thread.sleep(700)
        return files().filter { (name, version) -> before[name] != version }.mapValues { (name, _) -> File(dir, name).length() }
    }

    private fun ms(what: () -> Unit): Long = System.nanoTime().let { what(); (System.nanoTime() - it) / 1_000_000 }

    @Test
    fun aChangeWritesAFewKilobytes() {
        val a = keeper("Mac")
        a.engine.fill(5_000, 100)
        a.engine.delete(List(5_000) { newId() })
        val old = a.history()[4_000]
        var new: Clip? = null
        for ((what, change) in listOf<Pair<String, () -> Unit>>(
            "a copy" to { new = a.copy("a new one") }, "a pin of an old item" to { a.engine.setPinned(old.id, true) }, "a deletion" to { a.engine.delete(listOf(new!!.id)) },
        )) {
            val written = a.writes(change)
            assertTrue(written.keys.all { it == "state.json" || it.startsWith(Persistence.CLIPS) || it.startsWith(Persistence.DELETIONS) }, "$what wrote $written")
            assertTrue(written.size <= 3 && written.values.sum() < 200_000, "$what wrote $written")
            assertEquals(what == "a deletion", written.keys.any { it.startsWith(Persistence.DELETIONS) }, "$what wrote $written")
        }
        a.restart()
        assertEquals(5_000, a.history().size)
        assertEquals(true, a.stored(old.id)?.pinned)
        assertNull(a.stored(new!!.id))
        assertEquals(5_001, ids(RawPeer(a, Msg.FEATURES).next("inv"), "dels").size)
    }

    /** Another engine can have the folder by then. The session can end while this one writes for the last time, and that changes something once more. */
    @Test
    fun nothingIsWrittenAfterTheEnd() {
        class Slow(private val disk: Store, val written: AtomicInteger = AtomicInteger()) : Store by disk {
            override fun write(name: String, content: String) {
                Thread.sleep(20)
                disk.write(name, content)
                written.incrementAndGet()
            }
        }
        val a = Node("Mac")
        // It does not happen every time.
        val ended = List(8) { i ->
            val store = Slow(FileStore(Files.createTempDirectory("nearclip-test-").toFile().also(temps::add)))
            val engine = NearclipEngine(store, EngineConfig(Platform.CLI, "Phone $i", port = 0, tickMs = 200, dialIntervalMs = 500, localAddresses = { listOf("127.0.0.1") }))
            engine.start()
            engine.joinWithUri(PairingUri.parse(a.engine.createTicket().uri)!!)
            a.until("connected") { engine.deviceId in a.engine.snapshot().online }
            engine.shutdown()
            store to store.written.get()
        }
        Thread.sleep(700)
        for ((store, last) in ended) assertEquals(last, store.written.get())
    }

    // ---- from 1.8 ----

    @Test
    fun theOneFileOf18BecomesPieces() {
        val a = keeper("Mac")
        a.engine.fill(300, 100)
        val rich = a.engine.sendText("rich", html = "<b>rich</b>", rtf = "e30").clip!!
        val long = a.copy("한글".repeat(5_000))
        val longer = a.copy("more than 1.8 had in there ".repeat(12_000))
        val image = a.image(1)
        val cleared = a.copy("cleared")
        val deleted = a.copy("deleted")
        for (c in a.history()) if (c.id != cleared.id && c.id != deleted.id) a.engine.setPinned(c.id, true)
        a.engine.delete(listOf(deleted.id))
        a.engine.clearHistory()
        a.until("cleared") { a.stored(cleared.id) == null }
        a.stop()
        val before = a.history18()
        a.storedBy18()
        fun same() {
            assertEquals(before.keys, a.history().map { it.id }.toSet())
            assertTrue(a.history().all { before[it.id] == it.text })
            assertEquals(Formats("<b>rich</b>", "e30"), a.formats(rich.id))
            assertEquals(500L, a.engine.blobFile(a.stored(image.id)!!).length())
            for (c in listOf(long, longer)) {
                assertTrue(a.stored(c.id)!!.body!!.isLong)
                assertEquals(c.body, a.stored(c.id)!!.body)
                assertEquals(c.text, a.stored(c.id)!!.text)
            }
            // A clear stays one, which matters to a device where the item is pinned (§12.2).
            assertEquals(setOf(deleted.id), ids(RawPeer(a, Msg.FEATURES).next("inv"), "dels").toSet())
            assertEquals(setOf(deleted.id, cleared.id), ids(RawPeer(a, Msg.FEATURES - "clear1").next("inv"), "dels").toSet())
        }
        val identity = a.id
        a.start()
        assertEquals(identity, a.id)
        same()
        a.until("the old file is gone") { !File(a.dir, "history.json").exists() }
        assertTrue(a.dir.listFiles()!!.count { it.name.startsWith(Persistence.CLIPS) && it.extension == "json" } in 5..20)
        a.restart()
        same()
        assertFalse(Wire.parseObject(FileStore(a.dir, cleanTemps = false, migrateBlobs = false).read(Persistence.STATE)!!).containsKey("tombstones"))
    }

    private fun Node.history18(): Map<String, String?> {
        val store = FileStore(dir)
        return store.documents(Persistence.CLIPS).flatMap { Wire.parseObject(store.read(it)!!).arr("items")!!.objects() }
            .associate { o -> o.str("id")!! to (o.str("text") ?: if (o.containsKey("textFile")) store.readFile(o.str("id") + ".txt").toString(Charsets.UTF_8) else null) }
    }

    /** Nearclip ended at any point on the way: the old file is there until everything is on the disk. */
    @Test
    fun anInterruptedMoveLosesNothing() {
        val a = keeper("Mac")
        a.engine.fill(200, 100)
        val rich = a.engine.sendText("rich", html = "<b>rich</b>").clip!!
        a.stop()
        a.storedBy18()
        val old = File(a.dir, "history.json").readBytes()
        a.start()
        a.until("moved") { !File(a.dir, "history.json").exists() }
        val deleted = a.history()[100]
        a.engine.delete(listOf(deleted.id))
        a.stop()
        // As if it had ended before the old file went, with only some of the pieces and none of the formats.
        File(a.dir, "history.json").writeBytes(old)
        a.dir.listFiles()!!.filter { it.name.startsWith(Persistence.CLIPS) && it.extension == "json" }.sorted().drop(1).forEach { it.delete() }
        File(a.dir, "blobs/${rich.id}.html").delete()
        a.start()
        assertEquals(200, a.history().size)
        assertNull(a.stored(deleted.id), "what was deleted since does not come back")
        assertEquals("<b>rich</b>", a.formats(rich.id).html)
        a.until("moved again") { !File(a.dir, "history.json").exists() }
        a.restart()
        assertEquals(200, a.history().size)
    }

    // ---- damage ----

    @Test
    fun aDamagedPieceCostsOnlyItself() {
        val a = keeper("Mac")
        a.engine.fill(640, 100)
        a.stop()
        val pieces = a.dir.listFiles()!!.filter { it.name.startsWith(Persistence.CLIPS) && it.extension == "json" }.sorted()
        assertTrue(pieces.size >= 5)
        val damaged = pieces[1].readBytes().also { it[it.size / 2] = (it[it.size / 2] + 1).toByte() }
        pieces[1].writeBytes(damaged)
        a.start()
        val left = a.history().size
        assertTrue(left in 500 until 640)
        a.copy("goes on")
        a.restart()
        assertEquals(left + 1, a.history().size)
        assertTrue(damaged.contentEquals(pieces[1].readBytes()), "it is left alone: another version may be able to read it")
    }

    @Test
    fun whatCouldNotBeWrittenIsWrittenLater() {
        val a = keeper("Mac")
        a.copy("before")
        Thread.sleep(500)
        // A folder in the place of the next file.
        val blocked = File(a.dir, "deletions-000001.json")
        assertTrue(blocked.mkdir() && File(blocked, "x").createNewFile())
        val id = a.history().single().id
        a.engine.delete(listOf(id))
        val new = a.copy("copied on a full disk")
        a.await<EngineEvent.Log>("a message") { it is EngineEvent.Log && it.message.startsWith("saving failed") }
        blocked.deleteRecursively()
        a.until("written") { blocked.isFile }
        Thread.sleep(300)
        a.stop()
        a.start()
        assertEquals(listOf(new.id), a.history().map { it.id })
    }

    /** Nearclip ends while it moves records from one file to another, and a record can be in both. */
    @Test
    fun piecesKeepEveryRecordOnce() {
        val dir = Files.createTempDirectory("nearclip-test-").toFile().also(temps::add)
        val store = FileStore(dir)
        fun pieces() = Pieces<Deletion>(store, "x-", most = 8, { 80 }, Deletions::json)
        fun Pieces<Deletion>.save() = takeChanges().forEach(::write)
        fun Pieces<Deletion>.all() = load(Deletions::fromJson)
        val ids = List(400) { newId() }
        val first = pieces()
        ids.forEachIndexed { i, id -> first.put(id, Deletion(i + 1L)) }
        first.save()
        assertEquals(50, store.documents("x-").size)
        // Nearly all of them go, one stays in each file. The next start packs them together.
        ids.forEachIndexed { i, id -> if (i % 8 != 3) first.remove(id) }
        first.save()
        assertEquals(50, store.documents("x-").size)
        val second = pieces()
        assertEquals(50, second.all().size)
        val changes = second.takeChanges()
        // It ends in the middle.
        changes.take(4).forEach(second::write)
        val third = pieces()
        val kept = third.all()
        assertEquals(ids.filterIndexed { i, _ -> i % 8 == 3 }.toSet(), kept.keys)
        third.save()
        val fourth = pieces()
        assertEquals(kept, fourth.all())
        assertTrue(store.documents("x-").size < 50)
        fourth.save()
        assertEquals(kept, pieces().all())
    }

    // ---- the limits ----

    @Test
    fun textsTheirBytesAndImagesHaveLimitsOfTheirOwn() {
        var skew = 0L
        val a = keeper("Phone", texts = 5, bytes = 1_000, images = 2, clock = { System.currentTimeMillis() + skew })
        fun next(text: String) = a.also { skew += 1_000 }.copy(text)
        fun left() = a.history().filter { it.isText && !it.pinned }.map { it.id }
        val pinned = next("pinned " + "x".repeat(900))
        a.engine.setPinned(pinned.id, true)
        val images = List(3) { skew += 1_000; a.image(it) }
        val texts = List(7) { next("text $it") }.map { it.id }
        assertEquals(images.drop(1).map { it.id }.toSet(), a.history().filter { it.isImage }.map { it.id }.toSet())
        assertFalse(File(a.dir, "blobs/${images[0].id}.png").exists())
        assertEquals(texts.drop(2).reversed(), left())
        // Each of these has 450 bytes.
        val large = List(2) { next("가".repeat(150)) }.map { it.id }
        assertEquals((texts.drop(4) + large).reversed(), left())
        val last = next("b".repeat(300)).id
        assertEquals(listOf(last, large[1]), left(), "1,000 bytes are the limit now, and not five texts")
        // Without its pin the oldest one counts like the others.
        a.engine.setPinned(pinned.id, false)
        next("c")
        assertNull(a.stored(pinned.id))
        assertEquals(3, left().size)
    }

    @Test
    fun theListStaysInOrder() {
        val random = Random(7)
        fun clip(at: Long, id: String = newId()) = Clip(id, at, newId(), "text", ClipText("x"), groupId = "", receivedAt = at, localOrder = at)
        var list = ClipList.EMPTY
        val model = ArrayList<Clip>()
        repeat(4_000) { step ->
            val before = list
            val was = model.toList()
            when {
                model.isNotEmpty() && random.nextInt(3) == 0 -> {
                    val c = model.removeAt(random.nextInt(model.size))
                    list = list.minus(c)
                }
                model.isNotEmpty() && random.nextInt(4) == 0 -> {
                    val i = random.nextInt(model.size)
                    model[i] = model[i].copy(title = "$step")
                    list = list.with(model[i])
                }
                else -> {
                    val c = clip(random.nextLong(500))
                    model.add(model.indexOfFirst { it.orderingTs <= c.orderingTs }.let { if (it < 0) model.size else it }, c)
                    list = list.plus(c)
                }
            }
            if (step % 100 == 0) {
                assertEquals(model, list.toList())
                assertEquals(model, List(list.size) { list[it] })
                assertEquals(was, before.toList(), "the one from before does not change")
            }
        }
        assertEquals(model.map { it.orderingTs }, ClipList.of(model.shuffled(random)).map { it.orderingTs })
    }

    /** The size of a text is counted without making its bytes. */
    @Test
    fun sizesInUtf8() {
        for (text in listOf("", "abc", "é", "가나다", "😀", "a\uD83Db", "\uDE00", "\uD83D", "\u0000\u007F\u0080\u07FF\u0800\uFFFF"))
            assertEquals(text.toByteArray(Charsets.UTF_8).size, text.utf8Size(), text)
    }

    // ---- how long it takes ----

    /** What is long is in its file, and in memory is only how it begins. Everything that needs all of it still gets it. */
    @Test
    fun longTextsStayOnTheDisk() {
        val a = keeper("Mac")
        val b = keeper("Phone")
        pairQr(a, b)
        val text = "  \n" + "긴 글이 여기 있고 ".repeat(5_000) + "the needle"
        val long = a.copy(text)
        b.clip(text)
        fun looksRight(n: Node) {
            val body = n.stored(long.id)!!.body!!
            assertTrue(body.isLong && body.start.length in 500..600 && text.trimStart().startsWith(body.start), n.name)
            assertEquals(text.utf8Size(), body.bytes)
            assertEquals(ContentKey.text(text), ContentKey.of(n.stored(long.id)!!))
            assertEquals(text, n.stored(long.id)!!.text)
        }
        for (n in listOf(a, b)) {
            looksRight(n)
            n.restart()
            looksRight(n)
        }
        // A rule finds a word at its end, and a backup has all of it.
        val rule = AutoFolder(newId(), "Found", 1, words = listOf("Needle"))
        a.engine.setAutoFolder(rule)
        assertEquals(1, a.engine.sortHistory(rule.id))
        a.until("sorted") { a.stored(long.id)?.folder == "Found" }
        val backup = File(a.dir, "backup").apply { outputStream().use { a.engine.writeBackup(it, "password") } }
        val c = keeper("Another one")
        c.engine.restoreBackup(Backup.read("password") { backup.inputStream() })
        looksRight(c)
        // A device that is added gets it from the disk.
        val d = keeper("New one")
        pairQr(a, d)
        d.until("the long one") { d.stored(long.id) != null }
        looksRight(d)
        // It goes together with its file, and whoever still has the clip notices that.
        b.engine.connect(a.endpoint)
        b.until("together again") { a.id in b.engine.snapshot().online }
        val before = a.stored(long.id)!!
        a.engine.delete(listOf(long.id))
        for (n in listOf(a, b, d)) n.until("deleted") { n.stored(long.id) == null && !File(n.dir, "blobs/${long.id}.txt").exists() }
        a.until("nobody can read it") { System.gc(); before.text == null }
    }

    @Test
    fun whatALongTextIs() {
        val link = "https://example.com/?q=" + "a".repeat(6_000)
        assertFalse(ClipText(link).isLong, "a link is one however long it is")
        assertEquals(setOf(ItemKind.LINK), TextKinds.of(Clip(newId(), 1, newId(), "text", ClipText(link), groupId = "")))
        assertTrue(ClipText("$link and more").isLong)
        assertEquals("x".repeat(2_048), ClipText("x".repeat(2_048)).start)
        // Not half a character at its end.
        val faces = ClipText("a" + "😀".repeat(2_000))
        assertEquals(599, faces.start.length)
        assertEquals(8_001, faces.bytes)
        assertEquals("", ClipText(" ".repeat(5_000)).start.trim())
    }

    /** Nobody sees an empty history in the meantime: the state says that it is being read. */
    @Test
    fun theHistoryIsReadInTheBackground() {
        val a = keeper("Mac")
        a.engine.fill(3_000, 100)
        a.stop()
        val engine = NearclipEngine(FileStore(a.dir), EngineConfig(platform = Platform.CLI, defaultName = "Mac", port = 0, retentionDays = 0))
        try {
            val states = generateSequence { engine.state.value.also { Thread.sleep(1) } }.takeWhile { it.isReading }.toList()
            assertTrue(states.all { it.history.isEmpty() && it.deviceId == engine.deviceId })
            assertEquals(3_000, engine.state.value.history.size)
        } finally {
            engine.shutdown()
        }
    }

    /** 10,000 texts, a hundred of them with 100 KB of HTML and a few a megabyte long, and 1,000 images. */
    @Test
    fun everythingStaysQuickWithAFullHistory() {
        val a = keeper("Mac")
        repeat(1_000) { a.image(it, 2_000) }
        repeat(20) { a.copy("$it " + "large ".repeat(170_000)) }
        repeat(100) { a.engine.sendText("formatted $it", html = "<p>$it</p>" + "x".repeat(100_000)) }
        a.engine.fill(9_880, 365)
        assertEquals(11_000, a.history().size)
        a.engine.delete(List(15_000) { newId() })
        a.stop()
        val start = ms { a.start() }
        assertEquals(11_000, a.history().size)

        // The oldest one makes room each time.
        val copies = 200
        val copy = ms { repeat(copies) { a.copy("a new one $it") } }
        assertEquals(11_000, a.history().size)
        val lookup = a.history().let { all -> ms { repeat(1_000) { assertNotNull(a.engine.clip(all[it * 10].id)) } } }
        val some = a.history().filter { it.isText }.shuffled(Random(1)).take(200).map { it.id }
        val delete = ms { for (id in some) a.engine.delete(listOf(id)); a.engine.snapshot() }
        val pin = ms { for (c in a.history().takeLast(200)) a.engine.setPinned(c.id, true); a.engine.snapshot() }
        val clear = ms { a.engine.clearHistory(); a.engine.snapshot() }
        assertEquals(200, a.history().size)
        println("with a full history: start $start ms, $copies copies $copy ms, 1,000 lookups $lookup ms, 200 deletions $delete ms, 200 pins $pin ms, clearing it $clear ms")
        assertTrue(start < 4_000, "start: $start ms")
        assertTrue(copy < 2_000, "$copies copies: $copy ms")
        assertTrue(delete < 2_000 && pin < 2_000 && clear < 3_000, "$delete $pin $clear")
    }
}
