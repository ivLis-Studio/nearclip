package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.model.Tombstone
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.LATEST_TIME
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.FileStore
import java.io.File
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** What a device of the group can send although none should: it must not end, block or fill this one. */
class HostileTest : EngineTest() {
    private fun List<JsonObject>.deletions(): Map<String, Long> =
        filter { it.str("t") == "del" }.flatMap { it.arr("items")?.objects().orEmpty() }.associate { it.str("id")!! to it.long("ts")!! }

    private fun Node.tombstones(): Map<String, Long> {
        engine.snapshot()
        val inventory = RawPeer(this, Msg.FEATURES).next("inv")
        return inventory.arr("dels")?.objects().orEmpty().associate { it.str("id")!! to it.long("ts")!! }
    }

    private fun Node.member(id: String): MemberRecord? = engine.snapshot().members.firstOrNull { it.id == id }

    private fun image(peer: RawPeer, bytes: ByteArray, id: String = newId(), size: Long = bytes.size.toLong()) = buildJsonObject {
        put("t", "clip"); put("live", false); put("ageMs", 0)
        putJsonObject("clip") {
            put("id", id); put("ts", 5); put("src", peer.id); put("kind", "image"); put("mime", "image/png"); put("size", size); put("sha", Hex.encode(Crypto.sha256(bytes)))
        }
    }

    // ---- deletions (PROTOCOL §6.3) ----

    @Test
    fun deletionsAreCheckedAndOnlyTheNewestAreRemembered() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        val id = newId()
        for (bad in listOf("5", "null", "{}", """{"id":"../state","ts":5}""", """{"id":"$id"}""", """{"id":"$id","ts":0}""", """{"id":"$id","ts":9007199254740992}""",
            """{"id":"$id","ts":9223372036854775807}""", """{"id":"$id","ts":1.5}""", """{"id":"$id","ts":"5"}""")) peer.send(Wire.parseObject("""{"t":"del","items":[$bad]}"""))
        peer.drain()
        assertEquals(emptyMap(), watcher.drain().deletions())
        // One from the future would never expire, so it counts from now.
        peer.send(Msg.del(listOf(Tombstone(id, LATEST_TIME))))
        peer.drain()
        assertTrue(watcher.drain().deletions().getValue(id) in System.currentTimeMillis() - 60_000..System.currentTimeMillis())

        // Far more than anybody deletes. What this device forgets right away does not go on, or it would travel in circles for ever.
        val now = System.currentTimeMillis() - 10_000
        val many = List(NearclipEngine.MAX_TOMBSTONES + 5_000) { Tombstone(newId(), now - it) }
        val started = System.nanoTime()
        peer.send(Msg.del(many.reversed()))
        peer.drain()
        assertTrue((System.nanoTime() - started) / 1_000_000 < 5_000, "the time must not grow with the square of their number")
        val heard = watcher.drain().deletions()
        assertEquals(NearclipEngine.MAX_TOMBSTONES - 1, heard.size)
        assertTrue(many.first().id in heard && many.last().id !in heard)
        peer.send(Msg.del(listOf(many.last())))
        peer.drain()
        assertEquals(emptyMap(), watcher.drain().deletions())
        // Unless it takes something away here.
        val text = assertNotNull(a.engine.sendText("deleted by a device with a slow clock").clip)
        peer.send(Msg.del(listOf(Tombstone(text.id, 5))))
        peer.drain()
        assertNull(a.stored(text.id))
        assertEquals(setOf(text.id), watcher.drain().deletions().keys)
        assertEquals(NearclipEngine.MAX_TOMBSTONES, a.tombstones().size)
    }

    // ---- members (§1.1) and clips (§6.1) ----

    @Test
    fun membersAreCutToWhatTheyCanBe() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val ghost = newId()
        fun record(id: String, name: String, updated: Long) = MemberRecord(id, name, name, name, name, updated, updated)
        peer.send(Msg.members(listOf(record("../state", "x", 5), record(ghost, "never", 0), record(ghost, "end of time", Long.MAX_VALUE), record(ghost, "before time", Long.MIN_VALUE))))
        peer.drain()
        assertEquals(2, a.engine.snapshot().members.size)
        peer.send(Msg.members(listOf(record(ghost, "😀".repeat(500_000), 5))))
        peer.drain()
        val kept = assertNotNull(a.member(ghost))
        assertEquals(listOf(256, 64, 256, 64), listOf(kept.name, kept.platform, kept.model!!, kept.app!!).map { it.length })
        a.engine.removeMember(ghost)
        a.until("removed") { a.member(ghost)?.removed == true }
        // That gave the group a new key. A raw peer reads it from the disk.
        a.restart()
        val again = RawPeer(a, Msg.FEATURES).connected()
        again.send(Msg.members(List(3_000) { record(newId(), "Ghost", 5) }))
        again.drain()
        assertEquals(NearclipEngine.MAX_MEMBERS, a.engine.snapshot().members.size)
    }

    @Test
    fun clipsWithTimesNoClockHasAndTokensForThousands() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        fun text(text: String, ts: Long, tokens: Int = 0) = buildJsonObject {
            put("t", "clip"); put("live", false)
            putJsonObject("pin") { put("pinned", true); put("ts", 5) }
            putJsonObject("clip") {
                put("id", newId()); put("ts", ts); put("src", peer.id); put("kind", "text"); put("text", text)
                if (tokens > 0) putJsonArray("historyFor") { repeat(tokens) { add(JsonPrimitive(newId())) } }
            }
        }
        for (ts in listOf(Long.MIN_VALUE, -1, Long.MAX_VALUE)) peer.send(text("$ts", ts))
        peer.send(text("for thousands", 5, tokens = 2_000))
        peer.drain()
        assertEquals(3, a.history().size)
        assertTrue(a.history().all { it.orderingTs in 0..System.currentTimeMillis() })
        val entries = RawPeer(a, Msg.FEATURES).next("inv").arr("clips")?.objects().orEmpty()
        assertTrue(entries.size == 3 && entries.all { it.long("ageMs")!! in 0..System.currentTimeMillis() })
    }

    /** A code is nothing else, a snippet is never sensitive, and what cannot be pinned has neither folder nor keywords (§12.4, §14.3, §15.2). */
    @Test
    fun aClipThatSaysItIsTwoThingsIsOne() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        fun folder(id: String, name: String, ts: Long) = buildJsonObject {
            put("t", "folder"); putJsonArray("items") { add(buildJsonObject { put("id", id); put("name", name); put("ts", ts) }) }
        }
        fun send(vararg flags: String): String {
            val id = newId()
            // One folder that comes before the clip, and one with it.
            peer.send(folder(id, "Early", 4))
            peer.send(buildJsonObject {
                put("t", "clip"); put("live", false); put("ageMs", 0)
                putJsonObject("pin") { put("pinned", true); put("ts", 5) }
                putJsonObject("folder") { put("name", "Work"); put("ts", 5) }
                putJsonObject("keywords") { putJsonArray("words") { add(JsonPrimitive("job")) }; put("ts", 5) }
                putJsonObject("clip") {
                    put("id", id); put("ts", System.currentTimeMillis()); put("src", peer.id); put("kind", "text"); put("text", "1234"); put("sensitive", "card")
                    flags.forEach { put(it, true) }
                }
            })
            return id
        }
        val snippet = send("snippet")
        val code = send("snippet", "otp")
        val card = send()
        peer.send(folder(card, "Home", 6))
        peer.drain()
        fun look(id: String) = a.history().single { it.id == id }.let { listOf(it.snippet, it.isSensitive, it.isCode, it.pinned, it.folder, it.keywords.size) }
        assertEquals(listOf(true, false, false, true, "Work", 1), look(snippet))
        assertEquals(listOf(false, false, true, false, "", 0), look(code))
        assertEquals(listOf(false, true, false, false, "", 0), look(card))
    }

    /** An age is cut to 30 days (§6.1), so what is older looks as if it had just reached them. It does not come back that way. */
    @Test
    fun whatIsOlderThanTheRetentionIsNotKeptAgain() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        fun text(text: String, age: Long, sensitive: Boolean = false) = buildJsonObject {
            put("t", "clip"); put("live", false); put("ageMs", age)
            if (sensitive) putJsonObject("pin") { put("pinned", true); put("ts", 5) }
            putJsonObject("clip") {
                put("id", newId()); put("ts", 5); put("src", peer.id); put("kind", "text"); put("text", text)
                if (sensitive) put("sensitive", "a kind of a later version, whatever it is called")
            }
        }
        repeat(50) { peer.send(text("old $it", Long.MAX_VALUE)) }
        peer.send(text("young", 29L * 24 * 3600 * 1000))
        peer.drain()
        assertEquals(listOf("young"), a.history().map { it.text })
        // Cleared history stays cleared (§12.2): a pin lets a clip in, but sensitive text cannot have one.
        peer.send(text("secret", 5, sensitive = true))
        peer.drain()
        assertTrue(a.history().first().isSensitive)
        peer.send(buildJsonObject { put("t", "clear"); put("id", newId()); put("ageMs", 0) })
        peer.send(text("secret again", 60_000, sensitive = true))
        peer.drain()
        assertEquals(emptyList(), a.history())
    }

    // ---- images (§6.1) ----

    /** Versions before 1.7 announce all the images they were asked for and then send one after the other. */
    @Test
    fun manyImagesThatAreAnnouncedTogetherAllArrive() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val images = List(60) { newId() to Random(it).nextBytes(3_000) }
        for ((id, bytes) in images) peer.send(image(peer, bytes, id))
        for ((id, bytes) in images) peer.sendChunk(id, 0, bytes)
        peer.drain()
        a.until("all of them") { a.history().size == images.size }
    }

    @Test
    fun imagesThatNeverComeCostNothing() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val images = List(10) { newId() to Random(it).nextBytes(200) }
        for ((id, bytes) in images) peer.send(image(peer, bytes, id))
        repeat(3_000) { peer.send(image(peer, byteArrayOf(1), size = 33_554_432)) }
        peer.drain()
        assertEquals(emptyList(), File(a.dir, "tmp").list().orEmpty().toList(), "nothing came, so there is no file")
        // Ten are begun at once. The two that waited longest are given up, the others arrive.
        for ((id, bytes) in images) peer.sendChunk(id, 0, bytes.copyOf(100))
        for ((id, bytes) in images) peer.sendChunk(id, 1, bytes.copyOfRange(100, 200))
        peer.drain()
        a.until("eight arrive") { a.history().size == 8 }
        assertEquals(images.drop(2).map { it.first }.toSet(), a.history().map { it.id }.toSet())
    }

    /** What an image is comes with its own chunks: a receiver before 1.7 loses the ones that are announced beyond 16. */
    @Test
    fun imagesThatWereAskedForComeOneAfterTheOther() {
        val a = Node("Phone")
        val images = List(20) { assertNotNull(a.engine.sendImage(Random(it).nextBytes(1_100_000), "image/png").clip).id }
        val peer = RawPeer(a, Msg.FEATURES).connected()
        peer.send(Msg.want(images + images + newId()))
        val seen = ArrayList<Int>()
        repeat(images.size) {
            assertTrue(peer.next("clip").obj("clip")?.str("id") in images)
            seen.add(peer.chunks)
        }
        assertEquals(List(images.size) { it * 2 }, seen, "two chunks of every image before the next clip")
        assertTrue(peer.drain().none { it.str("t") == "clip" }, "each one once")
    }

    /**
     * Sent again while the first attempt is still on its way: that one ends first. A receiver that is putting it together would take a new
     * first chunk for an error, and one that has refused it the rest of it.
     */
    @Test
    fun anImageThatIsSentAgainFollowsTheFirstAttempt() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        // More than a connection takes while nobody reads.
        val id = assertNotNull(a.engine.sendImage(Random(1).nextBytes(20 * 1024 * 1024), "image/png", recipient = peer.id, requestReceipt = true).clip).id
        peer.awaitChunks(1)
        repeat(3) { assertTrue(a.engine.retryClip(id)) }
        assertEquals(id, peer.next("clip").obj("clip")?.str("id"))
        assertEquals((0..19).toList(), peer.indexes, "all of the first attempt")
        peer.awaitChunks(40)
        assertEquals((0..19) + (0..19), peer.indexes)
        assertTrue(peer.drain().none { it.str("t") == "clip" }, "one attempt replaced the other while it waited")
        assertEquals(40, peer.chunks)
    }

    /** The rest of an attempt that was refused here is no part of the next one. Versions before 1.7 can send it after the new clip message. */
    @Test
    fun theRestOfARefusedImageIsLeftOut() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val bytes = Random(2).nextBytes(250)
        val parts = listOf(bytes.copyOf(100), bytes.copyOfRange(100, 200), bytes.copyOfRange(200, 250))
        val id = newId()
        val message = image(peer, bytes, id)
        a.engine.setPolicy(peer.id, SyncPolicy(images = false))
        peer.send(message)
        peer.sendChunk(id, 0, parts[0])
        peer.drain()
        a.engine.setPolicy(peer.id, SyncPolicy())
        peer.send(message)
        for (i in 1..2) peer.sendChunk(id, i, parts[i])
        for (i in 0..2) peer.sendChunk(id, i, parts[i])
        peer.drain()
        a.until("all of the new one") { a.stored(id) != null }
        assertEquals(Hex.encode(Crypto.sha256(bytes)), Hex.encode(Crypto.sha256(a.engine.blobFile(a.stored(id)!!).readBytes())))
    }

    /** A Mac before 1.7 answers the first 500 ids of a message. An inventory lists up to 700 (§6.2, §12.4). */
    @Test
    fun whatIsMissingIsAskedForInPieces() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val ids = List(700) { newId() }
        peer.send(buildJsonObject {
            put("t", "inv"); putJsonArray("dels") {}
            putJsonArray("clips") { for (id in ids) add(buildJsonObject { put("id", id); put("ts", 1); put("ageMs", 5) }) }
        })
        val asked = List(2) { peer.next("want").arr("ids")!!.map { id -> (id as JsonPrimitive).content } }
        assertEquals(listOf(500, 200), asked.map { it.size })
        assertEquals(ids, asked.flatten())
    }

    // ---- titles and texts (§13.4, §14.4) ----

    @Test
    fun anEntryThatIsListedOftenIsAnsweredOnce() {
        val a = Node("Phone")
        val link = assertNotNull(a.engine.sendText("https://example.com/a").clip)
        a.engine.setTitle(link.id, "T".repeat(200))
        a.until("title") { a.stored(link.id)?.title != null }
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val entry = buildJsonObject { put("id", link.id); put("ts", 1); put("ageMs", 5) }
        peer.send(buildJsonObject { put("t", "inv"); putJsonArray("clips") { repeat(10_000) { add(entry) } }; putJsonArray("dels") {} })
        assertEquals(1, peer.drain().filter { it.str("t") == "title" }.sumOf { it.arr("items")!!.size })
    }

    // ---- what is on the disk ----

    /** 1.6 stored any time another device sent. A pin or a member that was changed at the end of time could never change again. */
    @Test
    fun timesFromAnOlderVersionDoNotStayForEver() {
        val a = Node("Phone")
        val b = Node("Mac")
        pairQr(a, b)
        val pinned = assertNotNull(a.engine.sendText("pinned at the end of time").clip)
        a.engine.setPinned(pinned.id, true)
        a.until("pinned") { a.stored(pinned.id)?.pinned == true }
        val gone = newId()
        a.engine.delete(listOf(gone))
        a.engine.snapshot()
        a.stop(); b.stop()
        val store = FileStore(a.dir)
        fun end(o: JsonObject, vararg keys: String) = JsonObject(o + keys.map { it to JsonPrimitive(Long.MAX_VALUE) })
        val history = Wire.parseObject(assertNotNull(store.read(Persistence.HISTORY)))
        store.write(Persistence.HISTORY, JsonObject(history + ("clips" to JsonArray(history.arr("clips")!!.objects().map { end(it, "pinTs", "localOrder") }))).toString())
        val state = Wire.parseObject(assertNotNull(store.read(Persistence.STATE)))
        store.write(Persistence.STATE, JsonObject(state + ("members" to JsonArray(state.arr("members")!!.objects().map { end(it, "updatedAt", "addedAt") })) +
            ("tombstones" to end(state.obj("tombstones")!!, gone))).toString())

        a.start()
        assertEquals(1L, a.stored(pinned.id)?.pinTs)
        a.engine.setPinned(pinned.id, false)
        a.until("unpinned") { a.stored(pinned.id)?.pinned == false }
        a.engine.removeMember(b.id)
        a.until("removed") { a.member(b.id)?.removed == true }
        assertTrue(listOf(a.id, b.id).all { a.member(it)!!.updatedAt in 1..System.currentTimeMillis() })
        a.restart()
        a.until("the deletion counts from now") { a.tombstones().getValue(gone) <= System.currentTimeMillis() }
        assertFalse(a.stored(pinned.id)!!.pinTs > System.currentTimeMillis())
    }
}
