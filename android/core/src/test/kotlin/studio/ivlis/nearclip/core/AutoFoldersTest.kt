package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.Tombstone
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.LATEST_TIME
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §16.4 and §16.8: folders that fill themselves, and items that are taken back. */
class AutoFoldersTest : EngineTest() {
    private fun rule(folder: String, at: Long = 1, kinds: List<ItemKind>? = null, words: List<String>? = null, apps: List<String>? = null, src: List<String>? = null, id: String = newId()) =
        AutoFolder(id, folder, at, kinds, words, apps, src)

    private fun Node.rules(): Map<String, String> = engine.snapshot().autoFolders.associate { it.id to it.folder }

    private fun Node.folderOf(id: String): Pair<String, Boolean>? = stored(id)?.let { it.folder to it.pinned }

    private fun Node.image(seed: Int): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(900), "image/png").clip)

    private val nowhere = "" to false

    @Test
    fun whatIsCopiedGoesIntoItsFolder() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        val links = rule("Links", kinds = listOf(ItemKind.LINK))
        val work = rule("Work", at = 2, kinds = listOf(ItemKind.LINK), words = listOf("GitHub.com"))
        a.engine.setAutoFolder(links)
        a.engine.setAutoFolder(work)
        a.engine.setAutoFolder(rule("Pictures", kinds = listOf(ItemKind.IMAGE), src = listOf(a.id)))
        a.engine.setAutoFolder(rule("Asks for nothing"))
        b.until("the rules") { b.rules().values.toSet() == setOf("Links", "Pictures", "Work") }
        assertEquals(a.rules(), b.rules())

        // The device it is copied on decides, whichever one that is. The clip already comes with it.
        for ((from, to) in listOf(a to b, b to a)) {
            val link = from.copy("https://example.com/${from.name}")
            assertEquals("Links" to true, link.folder to link.pinned)
            assertEquals(link.ts to link.ts, link.folderTs to link.pinTs)
            assertEquals("Links" to true, to.clip(link.text!!).clip.let { it.folder to it.pinned })
            val hub = from.copy("https://github.com/${from.name}")
            assertEquals("Work" to true, to.clip(hub.text!!).clip.let { it.folder to it.pinned }, "the rule that asks for more")
            assertEquals(nowhere, from.copy("see github.com, ${from.name}").let { it.folder to it.pinned })
        }
        assertEquals("Pictures" to true, a.folderOf(a.image(1).id))
        assertEquals(nowhere, b.folderOf(b.image(2).id), "only what was copied on the Mac")
        // These are left alone.
        a.engine.setAutoFolder(rule("Everything", kinds = listOf(ItemKind.TEXT), words = listOf("4")))
        a.engine.snapshot()
        val left = listOf(a.engine.sendText("482914", otp = true), a.engine.sendText("4242 4242 4242 4242", detectSensitive = true), a.engine.saveSnippet("snippet 4"))
        assertTrue(left.all { it.clip!!.folder.isEmpty() })
        assertEquals("Everything", a.copy("order 4").folder)

        // A rule that is gone does nothing, and what is in its folder stays there.
        a.engine.setAutoFolder(AutoFolder(links.id))
        b.until("deleted") { links.id !in b.rules() }
        assertEquals(nowhere, b.copy("https://example.com/later").let { it.folder to it.pinned })
        assertEquals(1, a.history().count { it.folder == "Links" && it.src == a.id })
        a.restart()
        assertEquals(b.rules(), a.rules())
        assertTrue(a.engine.autoFolders().any { it.rule.id == links.id && it.rule.isDeleted }, "remembered, so that it does not come back")
    }

    /** The text in an image and the title of a link come later, and count unless somebody has decided about the item. */
    @Test
    fun whatIsKnownLaterCounts() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        a.engine.setAutoFolder(rule("Bills", words = listOf("invoice")))
        a.engine.setAutoFolder(rule("Links", kinds = listOf(ItemKind.LINK)))
        b.until("the rules") { b.rules().size == 2 }
        val (image, moved, unpinned) = List(3) { a.image(it) }
        val link = a.copy("https://example.com/a")
        assertEquals("Links", link.folder)
        val theirs = b.copy("https://example.com/b")
        a.clip(theirs.text!!)
        a.engine.setFolder(listOf(moved.id), "Mine")
        a.engine.setPinned(unpinned.id, true)
        a.engine.setPinned(unpinned.id, false)
        for (c in listOf(image, moved, unpinned)) a.engine.storeImageText("Your INVOICE of May", c.id)
        a.engine.setAutoFolder(rule("Better", kinds = listOf(ItemKind.LINK), words = listOf("invoice")))
        for (c in listOf(link, theirs)) a.engine.setTitle(c.id, "The invoice")
        a.until("sorted") { a.folderOf(link.id) == "Better" to true }
        assertEquals(listOf("Bills" to true, "Mine" to false, nowhere), listOf(image, moved, unpinned).map { a.folderOf(it.id) })
        b.until("over there, too") { b.folderOf(image.id) == "Bills" to true && b.folderOf(link.id) == "Better" to true }
        // The other device decides about its own item, where the better rule had come before the title.
        a.until("theirs") { a.folderOf(theirs.id) == "Better" to true }
    }

    @Test
    fun whatIsThereAlreadyIsSortedWhenTheUserWantsIt() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        val clips = List(450) { a.copy("https://example.com/$it") }
        val filed = a.copy("https://example.com/filed")
        val other = a.copy("https://github.com/other")
        val text = a.copy("no link")
        a.engine.setFolder(listOf(filed.id), "Mine")
        a.engine.setFolder(listOf(filed.id), "")
        val links = rule("Links", kinds = listOf(ItemKind.LINK))
        a.engine.setAutoFolder(links)
        a.engine.setAutoFolder(rule("Work", kinds = listOf(ItemKind.LINK), words = listOf("github")))
        a.engine.snapshot()
        assertEquals(0, a.engine.sortHistory(newId()))
        assertEquals(450, a.engine.sortHistory(links.id))
        a.until("sorted") { a.history().count { it.folder == "Links" && it.pinned } == 450 }
        assertEquals(listOf(nowhere, nowhere, nowhere), listOf(filed, other, text).map { a.folderOf(it.id) })
        b.until("sorted on the phone") { b.history().count { it.folder == "Links" && it.pinned } == 450 }
        assertTrue(clips.all { a.stored(it.id)!!.folderTs > it.ts })
        assertEquals(0, a.engine.sortHistory(links.id), "what was in a folder once stays out")
    }

    // ---- between devices ----

    private fun RawPeer.rules(vararg items: AutoFolderItem) = send(Msg.autoFolders(items.toList()))

    private fun List<JsonObject>.rules(): List<JsonObject> = items("autofolders")

    @Test
    fun theLatestChangeOfARuleWins() {
        val a = Node("Mac")
        val id = newId()
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        val old = RawPeer(a, Msg.FEATURES - "autofolder1").connected()
        fun at(ts: Long, folder: String) = AutoFolderItem(ts, rule(folder, words = listOf("a"), id = id))
        for ((item, wins) in listOf(at(5, "B") to true, at(5, "A") to false, at(5, "C") to true, at(4, "Z") to false, AutoFolderItem(6, AutoFolder(id)) to true, at(6, "D") to true, at(LATEST_TIME, "E") to true)) {
            peer.rules(item)
            assertEquals(emptyList(), peer.drain().rules(), "not back to where it came from")
            assertEquals(if (wins) listOf(item.toJson()) else emptyList(), watcher.drain().rules())
        }
        assertEquals(emptyList(), old.drain().rules())
        // A change here follows the latest one, whatever its time says.
        a.engine.setAutoFolder(rule("Here", words = listOf("a"), id = id))
        a.engine.setAutoFolder(rule("Here", words = listOf("a"), id = id))
        assertEquals(listOf(LATEST_TIME), watcher.drain().rules().map { it.long("ts") }.distinct())
        // Whoever connects gets all of them, after what the devices get (§14.5) and before the inventory.
        val next = RawPeer(a, Msg.FEATURES)
        val seen = generateSequence { next.readNext() }.takeWhile { it.str("t") != "inv" }.toList()
        assertEquals("autofolders", seen.last().str("t"))
        assertEquals(listOf(id), seen.rules().map { it.str("id") })
    }

    @Test
    fun rulesFromAPeerAreCheckedAndCounted() {
        val a = Node("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val id = newId()
        val bad = listOf("5", "{}", """{"id":"$id","folder":"A","words":["a"]}""", """{"id":"$id","ts":0,"folder":"A","words":["a"]}""", """{"id":"x","ts":5,"folder":"A","words":["a"]}""",
            """{"id":"$id","ts":9007199254740992,"folder":"A","words":["a"]}""", """{"id":"$id","ts":5,"folder":"A"}""", """{"id":"$id","ts":5,"folder":"A","words":"a"}""", """{"id":"$id","ts":5,"folder":"A","words":[1]}""")
        peer.send(Wire.parseObject("{\"t\":\"autofolders\",\"items\":" + bad.joinToString(",", "[", "]") + "}"))
        for (m in listOf(item("t" to "autofolders"), item("t" to "autofolders", "items" to 5))) peer.send(m)
        peer.drain()
        assertEquals(emptyList(), a.engine.autoFolders())
        RawPeer(a, Msg.FEATURES - "autofolder1").connected().let { it.rules(AutoFolderItem(5, rule("A", words = listOf("a")))); it.drain() }
        assertEquals(emptyList(), a.engine.autoFolders(), "from a device that does not know them")

        // 200 are kept, and a message has no more. For one more the oldest deletion goes, and without one it is not taken.
        val deleted = List(3) { AutoFolderItem(10L - it, AutoFolder(newId())) }
        peer.rules(*deleted.toTypedArray())
        peer.rules(*Array(203) { i -> if (i < 3) AutoFolderItem(1, deleted[i].rule) else AutoFolderItem(5, rule("F$i", words = listOf("a"))) })
        peer.drain()
        assertEquals(200, a.engine.autoFolders().size)
        assertEquals(3, a.engine.autoFolders().count { it.rule.isDeleted })
        peer.rules(AutoFolderItem(5, rule("One more", words = listOf("a"))))
        peer.drain()
        assertEquals(deleted.take(2).map { it.rule.id }.toSet(), a.engine.autoFolders().filter { it.rule.isDeleted }.map { it.rule.id }.toSet())
        peer.rules(*Array(9) { AutoFolderItem(5, rule("More $it", words = listOf("a"))) })
        peer.drain()
        assertEquals(200 to 0, a.engine.autoFolders().let { all -> all.size to all.count { it.rule.isDeleted } })
    }

    /** A deletion is remembered for a year, so that a device that was away does not bring the rule back. */
    @Test
    fun aDeletedRuleIsForgottenAfterAYear() {
        var skew = 0L
        val a = Node("Mac", clock = { System.currentTimeMillis() + skew })
        val rule = rule("A", words = listOf("a"))
        a.engine.setAutoFolder(rule)
        a.engine.setAutoFolder(AutoFolder(rule.id))
        a.engine.snapshot()
        skew = 364 * NearclipEngine.DAY
        a.restart()
        assertEquals(1, a.engine.autoFolders().size)
        skew = 366 * NearclipEngine.DAY
        a.restart()
        assertEquals(0, a.engine.autoFolders().size)
    }

    // ---- taking back (§16.8) ----

    @Test
    fun whatIsTakenBackIsTakenBackEverywhere() {
        val a = Node("Mac")
        val b = Node("Phone")
        pairQr(a, b)
        val wrong = a.copy("wrong")
        b.clip("wrong")
        a.engine.delete(listOf(wrong.id), back = true)
        for (n in listOf(a, b)) {
            assertEquals(listOf(wrong.id), n.await<EngineEvent.TakenBack>("taken back") { it is EngineEvent.TakenBack }.ids)
            assertNull(n.stored(wrong.id))
            n.mark()
        }
        // An ordinary deletion is none, but can become one: a clipboard may still hold the item.
        val plain = a.copy("plain")
        b.clip("plain")
        a.engine.delete(listOf(plain.id))
        b.until("deleted") { b.stored(plain.id) == null }
        assertTrue(listOf(a, b).all { n -> n.events.drop(n.cursor).none { it is EngineEvent.TakenBack } })
        b.stop()
        a.engine.delete(listOf(plain.id, plain.id), back = true)
        a.engine.delete(listOf(plain.id), back = true)
        a.engine.snapshot()
        assertEquals(listOf(listOf(plain.id)), a.events.drop(a.cursor).filterIsInstance<EngineEvent.TakenBack>().map { it.ids }, "once")
        a.restart()
        b.start()
        b.engine.connect(a.endpoint)
        assertEquals(listOf(plain.id), b.await<EngineEvent.TakenBack>("later") { it is EngineEvent.TakenBack }.ids)
    }

    @Test
    fun theMarkGoesOnWithTheDeletion() {
        val a = Node("Mac")
        val pinned = a.copy("pinned")
        a.engine.setPinned(pinned.id, true)
        a.engine.clearHistory()
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        val (one, two) = List(2) { newId() }
        val time = System.currentTimeMillis() - 5_000
        peer.send(Msg.del(listOf(Tombstone(one, time, back = true), Tombstone(two, time))))
        peer.drain()
        assertEquals(listOf(true, null), watcher.next("del").arr("items")!!.objects().map { it.bool("back") })
        // The time of the deletion stays, and nothing is passed on twice.
        peer.send(Msg.del(listOf(Tombstone(one, time + 9), Tombstone(two, time + 9, back = true))))
        peer.send(Msg.del(listOf(Tombstone(one, time + 9, back = true), Tombstone(two, time + 9))))
        peer.drain()
        assertEquals(listOf(two to time), watcher.drain().items("del").map { it.str("id") to it.long("ts") })
        // In an inventory it also counts for an item that a clear has kept because it is pinned (§12.2): somebody has decided about this one.
        peer.send(JsonObject(inventory() + ("dels" to kotlinx.serialization.json.JsonArray(listOf(Tombstone(pinned.id, time).toJson())))))
        peer.drain()
        assertNotNull(a.stored(pinned.id))
        peer.send(JsonObject(inventory() + ("dels" to kotlinx.serialization.json.JsonArray(listOf(Tombstone(pinned.id, time, back = true).toJson())))))
        peer.drain()
        assertNull(a.stored(pinned.id))
        a.restart()
        val dels = RawPeer(a, Msg.FEATURES).next("inv").arr("dels")!!.objects()
        assertEquals(setOf(one, two, pinned.id), dels.filter { it.bool("back") == true }.map { it.str("id") }.toSet())
        // What is not a mark is none.
        peer.close()
        val other = RawPeer(a, Msg.FEATURES).connected()
        val odd = newId()
        other.send(message("del", listOf(JsonObject(Tombstone(odd, time).toJson() + ("back" to JsonPrimitive("true"))))))
        other.drain()
        assertFalse(a.events.any { it is EngineEvent.TakenBack && odd in it.ids })
    }
}
