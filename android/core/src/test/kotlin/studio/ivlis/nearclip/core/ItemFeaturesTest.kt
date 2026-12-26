package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.engine.StorageUsage
import studio.ivlis.nearclip.core.model.LinkPicture
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.store.FileStore
import java.awt.image.BufferedImage
import java.io.ByteArrayOutputStream
import java.io.File
import javax.imageio.ImageIO
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §15.2 and §15.3 between in-process engines, and raw peers that send what no implementation should. */
class ItemFeaturesTest : EngineTest() {
    private val before18 = Msg.FEATURES - setOf("keyword1", "linkpic1")

    private fun words(vararg words: Any?) = JsonArray(words.map(::jsonOf))

    private fun keywords(id: String, words: Any?, ts: Any?) = message("keywords", listOf(item("id" to id, "words" to words, "ts" to ts)))

    private fun Node.keywordsOf(id: String) = stored(id)?.keywords

    // ---- keywords (§15.2) ----

    @Test
    fun theLaterKeywordsWinAndTiesGoByTheirKey() {
        val a = Node("Mac")
        val c = a.copy("110-000-000000")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        // One word more is greater than the same without it, but a line break comes before every other character.
        val won = listOf(listOf("B"), listOf("B", "A"), listOf("B!"), listOf("\uFFFD"), listOf("😀"))
        for (next in won) {
            peer.send(keywords(c.id, words(*next.toTypedArray()), 1000))
            for (loses in listOf(listOf("A"), emptyList(), next)) peer.send(keywords(c.id, words(*loses.toTypedArray()), 1000))
            peer.drain()
            assertEquals(next, a.keywordsOf(c.id))
        }
        peer.send(keywords(c.id, words(), 1001))
        peer.send(keywords(c.id, words("Too late"), 1000))
        peer.drain()
        assertEquals(emptyList(), a.keywordsOf(c.id))
        assertEquals(won + listOf(emptyList()), watcher.drain().items("keywords").map { it.arr("words")?.strings() }, "only what won is passed on")
        assertEquals(won + listOf(emptyList()), a.events.filterIsInstance<EngineEvent.KeywordsChanged>().map { it.words })
        assertFalse(assertNotNull(a.stored(c.id)).pinned, "keywords from another device pin nothing")
    }

    @Test
    fun aLocalChangeWinsAndPinsWhatHasKeywords() {
        val a = Node("Mac")
        val c = a.copy("110-000-000000")
        val twin = a.copy("the same content somewhere else")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val old = RawPeer(a, before18).connected()
        val far = 253_402_300_799_000L
        peer.send(keywords(c.id, words("Stuck"), far))
        a.until("keywords") { a.keywordsOf(c.id) == listOf("Stuck") }
        a.engine.setKeywords(listOf(c.id, c.id, twin.id, "nonsense", newId()), listOf(" #My  account ", "my account", "Bank"))
        val seen = peer.drain()
        assertEquals(listOf(c.id to far + 1, twin.id to assertNotNull(a.stored(twin.id)).keywordsTs), seen.items("keywords").map { it.str("id") to it.long("ts") })
        assertTrue(seen.items("keywords").all { it.arr("words")?.strings() == listOf("My account", "Bank") })
        assertEquals(setOf(c.id, twin.id), seen.items("pin").filter { it.bool("pinned") == true }.map { it.str("id") }.toSet())
        val heard = old.drain()
        assertEquals(setOf(c.id, twin.id), heard.items("pin").map { it.str("id") }.toSet(), "an older device keeps them for the same reason")
        assertTrue(heard.all { it.str("t") == "pin" })

        a.engine.setKeywords(listOf(c.id), listOf("My account", "Bank"))
        assertTrue(peer.drain().items("keywords").isEmpty(), "nothing changed")
        // Unpinning keeps the keywords, and a device that only takes them away unpins nothing.
        a.engine.setPinned(twin.id, false)
        a.engine.setKeywords(listOf(c.id), emptyList())
        a.restart()
        assertEquals(Triple(emptyList<String>(), far + 2, true), a.stored(c.id)?.let { Triple(it.keywords, it.keywordsTs, it.pinned) })
        assertEquals(listOf("My account", "Bank") to false, a.stored(twin.id)?.let { it.keywords to it.pinned })
    }

    @Test
    fun keywordsFromAPeerAreChecked() {
        val a = Node("Careful Mac")
        val c = a.copy("110-000-000000")
        val code = assertNotNull(a.engine.sendText("482915", otp = true).clip)
        val card = assertNotNull(a.engine.sendText("4242 4242 4242 4242", detectSensitive = true).clip)
        val peer = RawPeer(a, Msg.FEATURES).connected()
        for (ts in listOf(0, -5, Long.MAX_VALUE, 1e300, 1.5, "7", null, true)) peer.send(keywords(c.id, words("X"), ts))
        for (bad in listOf("X", null, 7, true, item("0" to "X"))) peer.send(keywords(c.id, bad, 7))
        peer.send(keywords("nonsense", words("X"), 7))
        peer.send(item("t" to "keywords", "items" to "X"))
        peer.send(item("t" to "keywords"))
        peer.send(message("keywords", List(200) { item("id" to newId(), "words" to words("X"), "ts" to 7) } + item("id" to c.id, "words" to words("The 201st"), "ts" to 7)))
        for (secret in listOf(code, card)) peer.send(keywords(secret.id, words("secret"), 7))
        peer.drain()
        assertEquals(emptyList<String>() to 0L, a.stored(c.id)?.let { it.keywords to it.keywordsTs })
        a.engine.setKeywords(listOf(code.id, card.id), listOf("secret"))
        a.engine.snapshot()
        assertTrue(listOf(code, card).all { a.stored(it.id)!!.let { s -> s.keywords.isEmpty() && s.keywordsTs == 0L && !s.pinned } })

        // Nine of them, one of another type, and one far longer than any keyword.
        peer.send(keywords(c.id, words("1", 2, null, words("3"), "a\u0301".repeat(500_000), "\u202E#4\n", "5", "6", "7", "8", "9", "10", "11"), 7))
        a.until("cleaned") { a.keywordsOf(c.id) == listOf("1", "á".repeat(20), "4", "5", "6", "7", "8", "9") }

        val old = RawPeer(a, before18).connected()
        old.send(keywords(c.id, words("Not offered"), 8))
        old.drain()
        assertEquals(7, a.stored(c.id)?.keywordsTs)
    }

    @Test
    fun keywordsOfClipsThatAreNotHereYetAreRemembered() {
        var skew = 0L
        val a = Node("Mac", clock = { System.currentTimeMillis() + skew })
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val (first, second, deleted, late) = List(4) { newId() }
        fun many(count: Int) = message("keywords", List(count) { item("id" to newId(), "words" to words("X"), "ts" to 7) })
        peer.send(message("del", listOf(item("id" to deleted, "ts" to 5))))
        peer.send(keywords(deleted, words("X"), 7))
        peer.send(keywords(first, words("Later"), 7))
        peer.send(keywords(first, words("Earlier"), 6))
        repeat(5) { n -> peer.send(many(if (n == 4) 198 else 200)) }
        peer.drain()
        a.restart()
        val other = RawPeer(a, Msg.FEATURES).connected()
        // A code never gets them, whenever they came. With these it is a thousand.
        val code = newId()
        other.send(keywords(code, words("X"), 7))
        other.send(other.text("482915", code) { put("otp", true) })
        other.send(other.text("came later", first))
        a.until("stored with its keywords") { a.keywordsOf(first) == listOf("Later") }
        assertEquals(emptyList(), a.keywordsOf(code))
        assertEquals(listOf(first to listOf("Later")), listOf(other.next("keywords")).items("keywords").map { it.str("id") to it.arr("words")?.strings() }, "the sender hears what it did not know")

        // One more than a thousand: the oldest is forgotten.
        other.send(keywords(second, words("X"), 7))
        repeat(5) { other.send(many(200)) }
        other.send(other.text("came too late", second))
        a.clip("came too late")
        assertEquals(emptyList(), a.keywordsOf(second))
        other.send(keywords(late, words("X"), 7))
        other.drain()
        skew = 30 * NearclipEngine.DAY + 60_000
        Thread.sleep(500) // a few ticks
        other.send(other.text("a month later", late))
        a.clip("a month later")
        assertEquals(emptyList(), a.keywordsOf(late))
    }

    @Test
    fun entriesAndClipsCarryTheKeywordsForThoseWhoKnowThem() {
        val a = Node("Mac")
        val ids = List(450) { a.copy("clip $it").id }
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val old = RawPeer(a, before18).connected()
        a.engine.setKeywords(ids, listOf("Everything"))
        val messages = List(3) { peer.next("keywords").arr("items")?.objects().orEmpty() }
        assertEquals(listOf(200, 200, 50), messages.map { it.size })
        assertEquals(ids.toSet(), messages.flatten().map { it.str("id") }.toSet())
        assertTrue(old.drain().none { it.str("t") == "keywords" })

        val entry = assertNotNull(RawPeer(a, Msg.FEATURES).next("inv").arr("clips")).objects().first()
        assertEquals(listOf("Everything") to a.stored(ids.last())?.keywordsTs, entry.arr("words")?.strings() to entry.long("wordsTs"))
        peer.send(Msg.want(listOf(ids[0])))
        assertEquals(listOf("Everything"), peer.next("clip").obj("keywords")?.arr("words")?.strings())
        assertNull(assertNotNull(RawPeer(a, before18).next("inv").arr("clips")).objects().first()["words"])
        old.send(Msg.want(listOf(ids[0])))
        assertNull(old.next("clip")["keywords"])

        // The same two ways in the other direction, for a clip that is here and one that is not.
        val new = newId()
        val ts = System.currentTimeMillis() + 60_000
        peer.send(inventory(item("id" to ids[0], "ts" to 1, "words" to words("Listed"), "wordsTs" to ts), item("id" to ids[1], "ts" to 1, "words" to "X", "wordsTs" to ts)))
        a.until("from the inventory") { a.keywordsOf(ids[0]) == listOf("Listed") }
        peer.send(JsonObject(peer.text("new", new) + ("keywords" to item("words" to words("#Sent"), "ts" to 5))))
        assertEquals(listOf("Sent"), a.clip("new").clip.keywords)
        peer.send(JsonObject(peer.text("new", new) + ("keywords" to item("words" to words("Sent again"), "ts" to 6))))
        a.until("from a clip that is known") { a.keywordsOf(new) == listOf("Sent again") }
        assertEquals(listOf("Everything"), a.keywordsOf(ids[1]))
    }

    @Test
    fun anEditedSnippetKeepsItsKeywords() {
        val a = Node("Mac")
        val first = assertNotNull(a.engine.saveSnippet("Baker Street").clip)
        a.engine.setKeywords(listOf(first.id), listOf("home"))
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val second = assertNotNull(a.engine.editSnippet(first.id, "Downing Street").clip)
        assertEquals(listOf("home"), second.keywords)
        assertEquals(listOf("home"), peer.next("clip").obj("keywords")?.arr("words")?.strings())
        a.engine.setKeywords(listOf(second.id), emptyList())
        val third = assertNotNull(a.engine.editSnippet(second.id, "Abbey Road").clip)
        assertEquals(emptyList<String>() to 0L, third.keywords to third.keywordsTs)
    }

    // ---- pictures of links (§15.3) ----

    /** What passes for a small JPEG here; nothing in the engine decodes it. */
    private fun jpeg(size: Int, seed: Int = size): ByteArray = Random(seed).nextBytes(size).also { b -> listOf(0xFF, 0xD8, 0xFF).forEachIndexed { i, v -> b[i] = v.toByte() } }

    private fun sha(bytes: ByteArray) = Hex.encode(Crypto.sha256(bytes))

    private fun picture(id: String?, data: Any?) = item("t" to "linkpic", "id" to id, "data" to data)

    private fun Node.pictureOf(id: String): ByteArray? = stored(id)?.let(engine::linkPicture)

    private fun Node.sideFiles() = File(dir, "blobs").list().orEmpty().toSet()

    @Test
    fun picturesFromAPeerAreChecked() {
        val a = Node("Careful Mac")
        val link = a.copy("https://example.com/a")
        val text = a.copy("no link")
        val image = assertNotNull(a.engine.sendImage(Random(1).nextBytes(900), "image/png").clip)
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        val good = jpeg(LinkPicture.MAX_BYTES)
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47) + Random(2).nextBytes(500)
        for (bad in listOf(jpeg(LinkPicture.MAX_BYTES + 1), jpeg(5_000_000), png, ByteArray(0), good.copyOf(2))) peer.send(picture(link.id, B64u.encode(bad)))
        for (bad in listOf(7, null, true, "", "no base64!", words("X"), item("a" to 1))) peer.send(picture(link.id, bad))
        for (id in listOf(text.id, image.id, newId(), "nonsense", "../state", null)) peer.send(picture(id, B64u.encode(good)))
        val old = RawPeer(a, before18).connected()
        old.send(picture(link.id, B64u.encode(good)))
        peer.drain(); old.drain()
        assertTrue(a.history().none { it.linkPicture != null })
        assertEquals(setOf("${image.id}.png"), a.sideFiles())

        peer.send(picture(link.id, B64u.encode(good) + "=="))
        peer.send(picture(link.id, B64u.encode(jpeg(500))))
        peer.drain()
        a.engine.setLinkPicture(link.id, jpeg(600))
        assertContentEquals(good, a.pictureOf(link.id), "the first picture stays")
        assertEquals(listOf(sha(good)), a.events.filterIsInstance<EngineEvent.LinkPictureStored>().map { it.sha })
        assertEquals(link.id to B64u.encode(good), watcher.next("linkpic").let { it.str("id") to it.str("data") })
        assertTrue((watcher.drain() + peer.drain() + old.drain()).none { it.str("t") == "linkpic" }, "passed on once, and not back")
        assertTrue(File(a.dir, "blobs/${link.id}.link").readBytes().let { it.size > good.size && !it.copyOf(4).contentEquals(good.copyOf(4)) }, "encrypted like the images")
        assertEquals(StorageUsage(0, 0, 1, 900), a.engine.storageUsage(), "it does not count as an image")
    }

    @Test
    fun picturesFollowTheLinkAndTheInventory() {
        val a = Node("Mac")
        val (known, none, unknown) = listOf("known", "none", "unknown").map { a.copy("https://example.com/$it") }
        val bytes = jpeg(70_000)
        a.engine.setLinkPicture(known.id, bytes)
        a.engine.setLinkPicture(none.id, null)
        assertEquals("", a.stored(none.id)?.linkPicture)
        val peer = RawPeer(a, Msg.FEATURES)
        val entries = assertNotNull(peer.next("inv").arr("clips")).objects().associateBy { it.str("id") }
        assertEquals(listOf(true, null, null), listOf(known, none, unknown).map { entries[it.id]?.bool("pic") }, "that a page has none stays here")
        // Listed without it, next to a clip that is missing here: what a device waits for goes first.
        peer.send(inventory(item("id" to known.id, "ts" to 1), item("id" to none.id, "ts" to 1), item("id" to newId(), "ts" to 1, "ageMs" to 5)))
        peer.next("want")
        assertEquals(known.id to B64u.encode(bytes), peer.next("linkpic").let { it.str("id") to it.str("data") })
        peer.send(Msg.want(listOf(known.id)))
        peer.next("clip")
        assertEquals(known.id, peer.next("linkpic").str("id"))
        peer.send(inventory(item("id" to known.id, "ts" to 1, "pic" to true)))
        Thread.sleep(300)
        assertTrue(peer.drain().none { it.str("t") == "linkpic" })

        val old = RawPeer(a, before18)
        assertNull(assertNotNull(old.next("inv").arr("clips")).objects().first { it.str("id") == known.id }["pic"])
        old.send(Msg.want(listOf(known.id)))
        old.send(inventory(item("id" to known.id, "ts" to 1)))
        old.next("clip")
        Thread.sleep(300)
        assertTrue(old.drain().none { it.str("t") == "linkpic" })

        a.restart()
        assertContentEquals(bytes, a.pictureOf(known.id))
        assertEquals("", a.stored(none.id)?.linkPicture)
        // Another device got one after all, for the page that had none.
        val late = RawPeer(a, Msg.FEATURES).connected()
        late.send(picture(none.id, B64u.encode(bytes)))
        a.until("stored") { a.stored(none.id)?.linkPicture == sha(bytes) }
        a.engine.setLinkPicture(none.id, null)
        a.engine.delete(listOf(known.id))
        a.until("deleted") { a.stored(known.id) == null }
        assertEquals(setOf("${none.id}.link"), a.sideFiles(), "the picture goes with its link")
    }

    /** Hundreds of pictures wait for their turn: what the user copies meanwhile does not. */
    @Test
    fun picturesWaitForEverythingElse() {
        val a = Node("Mac")
        val links = List(120) { a.copy("https://example.com/$it") }
        links.forEachIndexed { i, c -> a.engine.setLinkPicture(c.id, jpeg(100_000, i)) }
        a.engine.snapshot()
        val peer = RawPeer(a, Msg.FEATURES).connected()
        // More than a connection takes while nobody reads.
        peer.send(inventory(*links.map { item("id" to it.id, "ts" to 1) }.toTypedArray()))
        Thread.sleep(500)
        a.copy("copied meanwhile")
        val image = assertNotNull(a.engine.sendImage(Random(1).nextBytes(3_000), "image/png").clip)
        val seen = ArrayList<JsonObject>()
        while (seen.count { it.str("t") == "linkpic" } < links.size) peer.readNext()?.let(seen::add)
        val clips = seen.indexOfLast { it.str("t") == "clip" }
        assertEquals(image.id, seen[clips].obj("clip")?.str("id"))
        assertTrue(seen.drop(clips).count { it.str("t") == "linkpic" } > links.size / 2, "the copies waited for the pictures")
        assertEquals(links.map { it.id }, seen.filter { it.str("t") == "linkpic" }.map { it.str("id") })
    }

    @Test
    fun aPictureTellsItsSize() {
        fun real(width: Int, height: Int): ByteArray = ByteArrayOutputStream().also { ImageIO.write(BufferedImage(width, height, BufferedImage.TYPE_INT_RGB), "jpg", it) }.toByteArray()
        assertEquals(640 to 335, LinkPicture.size(real(640, 335)))
        for (cut in 0..200) LinkPicture.size(real(64, 64).copyOf(cut))
        for (seed in 0..200) LinkPicture.size(jpeg(3 + seed, seed))
        assertNull(LinkPicture.size(byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte(), 0, 0, 0, 0, 0, 0, 0, 0)))
        val a = Node("Mac")
        val link = a.copy("https://example.com/a")
        a.engine.setLinkPicture(link.id, real(600, 315))
        a.restart()
        val stored = assertNotNull(a.stored(link.id))
        assertEquals(600 to 315, stored.w to stored.h)
        assertTrue(stored.wireJson().keys.none { it == "w" || it == "h" }, "the size stays here")
    }

    // ---- files without an item ----

    @Test
    fun filesWithoutAnItemGoWithTheNextStart() {
        val a = Node("Phone")
        val link = a.copy("https://example.com/a")
        a.engine.setLinkPicture(link.id, jpeg(500))
        val image = assertNotNull(a.engine.sendImage(Random(1).nextBytes(900), "image/png").clip)
        val long = a.copy("x".repeat(3_000))
        a.stop()
        val kept = a.sideFiles()
        assertEquals(setOf("${link.id}.link", "${image.id}.png", "${long.id}.txt"), kept)
        val store = FileStore(a.dir)
        for (name in listOf("png", "txt", "link", "html")) store.writeFile("${newId()}.$name", ByteArray(10))
        a.start()
        // They go on the thread that writes, right after the history was read.
        a.engine.save()
        assertEquals(kept, a.sideFiles())
        assertEquals(3, a.history().size)
        // A part of the history that cannot be read is no reason to delete what belongs to it.
        a.stop()
        a.dir.listFiles { _, name -> name.startsWith(Persistence.CLIPS) && name.endsWith(".json") }!!.forEach { it.writeBytes(it.readBytes().copyOf(20)) }
        a.start()
        a.engine.save()
        assertEquals(kept, a.sideFiles())
    }
}
