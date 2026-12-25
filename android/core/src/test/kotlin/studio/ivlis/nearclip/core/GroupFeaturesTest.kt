package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.RuleTimes
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import java.nio.file.Files
import java.time.LocalDateTime
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §14.1 to §14.5 between in-process engines, and raw peers that send what no implementation should. */
class GroupFeaturesTest : EngineTest() {
    private val before17 = Msg.FEATURES - setOf("folder1", "title1", "rules1")
    private val links = DeviceRule(kinds = setOf(RuleKind.LINK))

    private fun json(value: Any?): JsonElement = when (value) {
        null -> JsonNull
        is JsonElement -> value
        is Number -> JsonPrimitive(value)
        is Boolean -> JsonPrimitive(value)
        else -> JsonPrimitive(value.toString())
    }

    private fun item(vararg fields: Pair<String, Any?>) = JsonObject(fields.associate { (k, v) -> k to json(v) })

    private fun message(type: String, items: List<JsonObject>) = buildJsonObject {
        put("t", type)
        putJsonArray("items") { items.forEach { add(it) } }
    }

    private fun folder(id: String, name: Any?, ts: Any?) = message("folder", listOf(item("id" to id, "name" to name, "ts" to ts)))

    /** A text clip as this peer would send it. */
    private fun RawPeer.text(text: String, id: String = newId(), age: Long = 0, live: Boolean = true, more: JsonObjectBuilder.() -> Unit = {}) = buildJsonObject {
        put("t", "clip")
        put("live", live)
        put("ageMs", age)
        putJsonObject("clip") {
            put("id", id)
            put("ts", System.currentTimeMillis() - age)
            put("src", this@text.id)
            put("kind", "text")
            put("text", text)
            more()
        }
    }

    private fun inventory(vararg entries: JsonObject) = buildJsonObject {
        put("t", "inv")
        putJsonArray("clips") { entries.forEach { add(it) } }
        putJsonArray("dels") {}
    }

    private fun RawPeer.connected(): RawPeer = also { next("inv") }

    private fun Node.copy(text: String): Clip = assertNotNull(engine.sendText(text).clip)

    private fun Node.folderOf(id: String) = stored(id)?.folder

    private fun List<JsonObject>.items(type: String): List<JsonObject> = filter { it.str("t") == type }.flatMap { it.arr("items")?.objects().orEmpty() }

    private fun List<JsonObject>.texts(): List<String?> = filter { it.str("t") == "clip" }.map { it.obj("clip")?.str("text") }

    // ---- folders (§14.3) ----

    @Test
    fun theLaterFolderWinsAndTiesGoByTheName() {
        val a = Node("Mac")
        val c = a.copy("in a folder")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        // UTF-8 puts the emoji behind U+FFFD, the characters of a String would put it before.
        for ((name, wins) in listOf("B" to true, "A" to false, "B" to false, "\uE000" to true, "\uFFFD" to true, "😀" to true, "\uFFFD" to false, "" to false)) {
            val held = a.folderOf(c.id)
            peer.send(folder(c.id, name, 1000))
            peer.drain()
            assertEquals(if (wins) name else held, a.folderOf(c.id))
        }
        peer.send(folder(c.id, "", 1001))
        peer.drain()
        assertEquals("", a.folderOf(c.id))
        peer.send(folder(c.id, "Too late", 1000))
        peer.drain()
        val won = listOf("B", "\uE000", "\uFFFD", "😀", "")
        assertEquals(won, watcher.drain().items("folder").map { it.str("name") }, "only what won is passed on")
        assertEquals(won, a.events.filterIsInstance<EngineEvent.FolderChanged>().map { it.name })
    }

    @Test
    fun aLocalChangeWinsOverEveryTimeAPeerCanSend() {
        val a = Node("Mac")
        val c = a.copy("in a folder")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val far = 253_402_300_799_000L
        peer.send(folder(c.id, "Stuck", far))
        a.until("folder") { a.folderOf(c.id) == "Stuck" }
        a.engine.setFolder(listOf(c.id), " My\tfolder ")
        assertEquals(listOf(Triple(c.id, "My folder", far + 1)), listOf(peer.next("folder")).items("folder").map { Triple(it.str("id"), it.str("name"), it.long("ts")) })
        a.engine.setFolder(listOf(c.id, c.id, "nonsense", newId()), "My folder")
        assertTrue(peer.drain().items("folder").isEmpty(), "nothing changed")
        a.restart()
        assertEquals("My folder" to far + 1, a.stored(c.id)?.let { it.folder to it.folderTs })
    }

    @Test
    fun malformedFoldersAreIgnored() {
        val a = Node("Careful Mac")
        val c = a.copy("in a folder")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        for ((name, ts) in listOf("X" to 0, "X" to -5, "X" to Long.MAX_VALUE, "X" to 1e300, "X" to "7", "X" to null, "X" to true, 7 to 7, null to 7, JsonObject(emptyMap()) to 7)) peer.send(folder(c.id, name, ts))
        peer.send(folder("nonsense", "X", 7))
        peer.send(item("t" to "folder", "items" to "X"))
        peer.send(item("t" to "folder"))
        peer.send(message("folder", List(200) { item("id" to newId(), "name" to "X", "ts" to 7) } + item("id" to c.id, "name" to "The 201st", "ts" to 7)))
        peer.drain()
        assertEquals("", a.folderOf(c.id))
        assertEquals(0, a.stored(c.id)?.folderTs)
        peer.send(folder(c.id, "a\u0301".repeat(100_000), 7))
        a.until("a long name is cut") { a.folderOf(c.id) == "á".repeat(40) }

        val old = RawPeer(a, before17).connected()
        old.send(folder(c.id, "Not offered", 8))
        old.drain()
        assertEquals("á".repeat(40), a.folderOf(c.id))
    }

    @Test
    fun foldersOfClipsThatAreNotHereYetAreRemembered() {
        var skew = 0L
        val a = Node("Mac", clock = { System.currentTimeMillis() + skew })
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val (first, second, deleted, late) = List(4) { newId() }
        peer.send(message("del", listOf(item("id" to deleted, "ts" to 5))))
        peer.send(folder(deleted, "X", 7))
        peer.send(folder(first, "Later", 7))
        peer.send(folder(first, "Earlier", 6))
        repeat(5) { n -> peer.send(message("folder", List(if (n == 4) 199 else 200) { item("id" to newId(), "name" to "X", "ts" to 7) })) }
        peer.drain()
        a.restart()
        val other = RawPeer(a, Msg.FEATURES).connected()
        other.send(other.text("came later", first))
        a.until("stored in its folder") { a.folderOf(first) == "Later" }
        assertEquals("Later", listOf(other.next("folder")).items("folder").single().str("name"), "the sender hears what it did not know")

        // One more than a thousand: the oldest is forgotten.
        other.send(folder(second, "X", 7))
        repeat(5) { other.send(message("folder", List(200) { item("id" to newId(), "name" to "X", "ts" to 7) })) }
        other.send(other.text("came too late", second))
        a.clip("came too late")
        assertEquals("", a.folderOf(second))
        other.send(folder(late, "X", 7))
        other.drain()
        skew = 30 * NearclipEngine.DAY + 60_000
        Thread.sleep(500) // a few ticks
        other.send(other.text("a month later", late))
        a.clip("a month later")
        assertEquals("", a.folderOf(late))
    }

    @Test
    fun aFolderIsRenamedWith200ClipsInAMessage() {
        val a = Node("Mac")
        val ids = List(450) { a.copy("clip $it").id }
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val old = RawPeer(a, before17).connected()
        a.engine.setFolder(ids, "Everything")
        val messages = List(3) { peer.next("folder").arr("items")?.objects().orEmpty() }
        assertEquals(listOf(200, 200, 50), messages.map { it.size })
        assertEquals(ids.toSet(), messages.flatten().map { it.str("id") }.toSet())
        assertTrue(old.drain().none { it.str("t") == "folder" })

        // Entries and clips carry the folder, for those who know what it is.
        val entry = assertNotNull(RawPeer(a, Msg.FEATURES).next("inv").arr("clips")).objects().first()
        assertEquals("Everything" to a.stored(ids.last())?.folderTs, entry.str("folder") to entry.long("folderTs"))
        peer.send(Msg.want(listOf(ids[0])))
        assertEquals("Everything", peer.next("clip").obj("folder")?.str("name"))
        val oldEntry = assertNotNull(RawPeer(a, before17).next("inv").arr("clips")).objects().first()
        assertNull(oldEntry["folder"])
        old.send(Msg.want(listOf(ids[0])))
        assertNull(old.next("clip")["folder"])
    }

    @Test
    fun anEditedSnippetIsSavedBeforeTheOldOneGoes() {
        val a = Node("Mac")
        val first = assertNotNull(a.engine.saveSnippet("Baker Street").clip)
        a.engine.setFolder(listOf(first.id), "Addresses")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val second = assertNotNull(a.engine.editSnippet(first.id, "Downing Street").clip)
        assertEquals("Addresses", second.folder)
        assertTrue(second.folderTs > 0 && second.pinned && second.snippet)
        val seen = peer.drain()
        val new = seen.indexOfFirst { it.obj("clip")?.str("replaces") == first.id }
        assertEquals("Addresses", seen[new].obj("folder")?.str("name"))
        assertTrue(new in 0 until seen.indexOfFirst { it.str("t") == "del" }, "the old one went first")
        assertNull(a.stored(first.id))
        assertNull(a.engine.editSnippet(second.id, "  ").clip)
        assertNotNull(a.stored(second.id), "an empty edit deletes nothing")
        assertNull(assertNotNull(a.engine.editSnippet(newId(), "its snippet is gone").clip).replaces)
        a.restart()
        assertEquals(first.id, a.stored(second.id)?.replaces)
    }

    // ---- the app (§14.1) ----

    @Test
    fun theAppIsCleanAndLeftOutWhereItWouldTellTooMuch() {
        val a = Node("Mac")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        fun app(text: String, more: JsonObjectBuilder.() -> Unit): Clip {
            peer.send(peer.text(text, more = more))
            return a.clip(text).clip
        }
        assertEquals("A very long name" + "x".repeat(44), app("one") { put("app", " A\tvery\u202E long\nname" + "x".repeat(80)) }.app)
        for ((n, bad) in listOf(json(7), json(""), json("\u200B"), json(null), item("name" to "Safari")).withIndex()) assertNull(app("bad $n") { put("app", bad) }.app)
        assertNull(app("482915") { put("app", "Messages"); put("otp", true) }.app)
        assertNull(app("4242 4242 4242 4242") { put("app", "Safari"); put("sensitive", "card") }.app)
        val old = newId()
        app("a snippet") { put("app", "Notes"); put("snippet", true); put("replaces", old) }.let { assertEquals(null to old, it.app to it.replaces) }
        assertNull(app("no snippet") { put("replaces", old) }.replaces)
        assertNull(app("another snippet") { put("snippet", true); put("replaces", "nonsense") }.replaces)

        val copied = assertNotNull(a.engine.sendText("from here", app = "  Safari ").clip)
        assertEquals("Safari", listOf(peer.next("clip")).single().obj("clip")?.str("app"))
        a.restart()
        assertEquals("Safari", a.stored(copied.id)?.app)
        assertNull(assertNotNull(a.engine.sendText("482915", otp = true, app = "Messages").clip).app)
        assertNull(assertNotNull(a.engine.sendText("4242 4242 4242 4242", detectSensitive = true, app = "Safari").clip).app)
        assertEquals("Preview", assertNotNull(a.engine.sendImage(Random(1).nextBytes(900), "image/png", app = "Preview").clip).app)
    }

    // ---- titles (§14.4) ----

    @Test
    fun titlesFromAPeerAreChecked() {
        val a = Node("Mac")
        val link = a.copy("https://example.com/a")
        val text = a.copy("no link")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        fun title(vararg items: Pair<String, Any?>) = message("title", items.map { (id, title) -> item("id" to id, "title" to title) })
        for (bad in listOf(7, null, "", " \u200B\n")) peer.send(title(link.id to bad))
        peer.send(title(text.id to "Not a link", newId() to "Unknown", "nonsense" to "X"))
        peer.send(title(*Array(50) { newId() to "X" }, link.id to "The 51st"))
        val old = RawPeer(a, before17).connected()
        old.send(title(link.id to "Not offered"))
        peer.drain(); old.drain()
        assertNull(a.stored(link.id)?.title)
        peer.send(title(link.id to " A\n title " + "가".repeat(300), link.id to "Another one"))
        a.until("title") { a.stored(link.id)?.title == "A title " + "가".repeat(192) }
        peer.send(title(link.id to "Yet another"))
        peer.drain()
        assertEquals(1, watcher.drain().items("title").size, "the first title is passed on, once")
        assertTrue(old.drain().none { it.str("t") == "title" })
        assertNull(a.stored(text.id)?.title)
    }

    @Test
    fun titlesFollowTheLinkAndTheInventory() {
        val a = Node("Mac")
        val known = a.copy("https://example.com/known")
        val unknown = a.copy("https://example.com/unknown")
        for (none in listOf("", "example.com", "HTTPS://example.com/known")) a.engine.setTitle(known.id, none)
        a.engine.setTitle(known.id, "Known")
        a.engine.setTitle(known.id, "Known better")
        val peer = RawPeer(a, Msg.FEATURES)
        val entries = assertNotNull(peer.next("inv").arr("clips")).objects().associateBy { it.str("id") }
        assertEquals(true to null, entries[known.id]?.bool("ttl") to entries[unknown.id]?.bool("ttl"))
        peer.send(Msg.want(listOf(known.id)))
        val seen = peer.drain()
        assertEquals(listOf("clip", "title"), seen.mapNotNull { it.str("t") }.filter { it in listOf("clip", "title") })
        assertEquals(listOf(known.id to "Known"), seen.items("title").map { it.str("id") to it.str("title") })
        peer.send(inventory(item("id" to known.id, "ts" to 1), item("id" to unknown.id, "ts" to 1)))
        assertEquals(listOf(known.id), ids(peer.next("title"), "items"))
        peer.send(inventory(item("id" to known.id, "ts" to 1, "ttl" to true)))
        assertTrue(peer.drain().none { it.str("t") == "title" })
        assertNull(assertNotNull(RawPeer(a, before17).next("inv").arr("clips")).objects().first { it.str("id") == known.id }["ttl"])
        a.restart()
        assertEquals("Known", a.stored(known.id)?.title)
    }

    // ---- what a device gets (§14.5) ----

    @Test
    fun rulesOfOtherDevicesAreCheckedAndTheLaterOneWins() {
        val a = Node("Mac")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val watcher = RawPeer(a, Msg.FEATURES).connected()
        fun rule(ts: Any?, kinds: List<String>?, device: String = peer.id) =
            message("rules", listOf(JsonObject(item("device" to device, "ts" to ts) + listOfNotNull(kinds?.let { "kinds" to kotlinx.serialization.json.JsonArray(it.map(::json)) }))))
        peer.send(rule(1000, listOf("link", "hologram")))
        a.until("rule") { a.engine.rule(peer.id) == links }
        assertEquals(mapOf(peer.id to links), a.engine.snapshot().rules)
        for (loses in listOf(rule(1000, listOf("image")), rule(1000, null), rule(999, listOf("text")), rule(0, listOf("text")), rule(Long.MAX_VALUE, listOf("text")), rule("2000", listOf("text")),
            rule(2000, listOf("text"), device = newId()), rule(2000, listOf("text"), device = "nonsense"),
            message("rules", listOf(item("device" to peer.id, "ts" to 2000, "kinds" to "text"))), item("t" to "rules", "items" to 7))) peer.send(loses)
        val old = RawPeer(a, before17).connected()
        old.send(rule(3000, listOf("text")))
        peer.drain(); old.drain()
        assertEquals(listOf(RuleItem(peer.id, 1000, links)), a.engine.rules())
        assertEquals(1, watcher.drain().items("rules").size)
        // Of two from the same moment every device keeps the same one, in whatever order they come.
        peer.send(rule(1000, listOf("text")))
        peer.send(rule(1000, listOf("link")))
        peer.drain()
        assertEquals(setOf(RuleKind.TEXT), a.engine.rule(peer.id)?.kinds)
        assertEquals(1, watcher.drain().items("rules").size)

        // A rule from the far future still gives way to a change here, and one that was removed stays removed.
        val far = 253_402_300_799_000L
        peer.send(rule(far, listOf("text")))
        a.until("later rule") { a.engine.rules() == listOf(RuleItem(peer.id, far, DeviceRule(kinds = setOf(RuleKind.TEXT)))) }
        a.engine.setRule(peer.id, DeviceRule(times = RuleTimes(emptySet(), 0, 1)))
        a.engine.setRule(peer.id, null)
        assertNull(a.engine.rule(peer.id))
        assertEquals(emptyMap(), a.engine.snapshot().rules)
        peer.send(rule(far, listOf("text")))
        peer.drain()
        a.engine.setRule(newId(), links)
        a.restart()
        assertEquals(listOf(RuleItem(peer.id, far + 1, DeviceRule())), a.engine.rules())
        val again = RawPeer(a, Msg.FEATURES).drain()
        assertEquals(listOf(peer.id), again.items("rules").map { it.str("device") })
        assertTrue(again.indexOfFirst { it.str("t") == "rules" } < again.indexOfFirst { it.str("t") == "inv" }, "the rules come before the inventory")
        assertTrue(RawPeer(a, before17).drain().none { it.str("t") == "rules" })
    }

    @Test
    fun rulesGoWithTheirDevices() {
        val a = Node("Mac")
        val b = Node("Phone")
        val c = Node("Tablet")
        pairQr(a, b)
        pairQr(a, c)
        for (n in listOf(b, c)) a.engine.setRule(n.id, links)
        b.until("the Mac's rule") { b.engine.rule(b.id) == links } // so that its own is the later one
        val own = DeviceRule(kinds = emptySet())
        b.engine.setRule(b.id, own)
        for (n in listOf(a, b, c)) n.until("both rules") { n.engine.snapshot().rules == mapOf(b.id to own, c.id to links) }
        a.engine.removeMember(b.id)
        for (n in listOf(a, c)) n.until("the phone's rule is gone") { n.engine.rules().map { it.device } == listOf(c.id) }
        b.await<EngineEvent.Left>("left") { it is EngineEvent.Left }
        assertEquals(mapOf(b.id to own), b.engine.snapshot().rules, "its own rule is its own setting")
        a.until("the tablet is back with the new key") { c.id in a.engine.snapshot().online }
        c.engine.leaveGroup()
        a.until("nobody is left") { a.engine.rules().isEmpty() }
    }

    @Test
    fun mergedGroupsHaveTheRulesOfBoth() {
        val a = Node("Mac")
        val x = Node("Phone")
        val b = Node("PC")
        val y = Node("Tablet")
        pairQr(a, x)
        pairQr(b, y)
        val night = DeviceRule(times = RuleTimes(setOf(6, 7), 1320, 120))
        a.engine.setRule(x.id, links)
        b.engine.setRule(y.id, night)
        b.engine.setRule(b.id, DeviceRule(kinds = setOf(RuleKind.IMAGE)))
        merge(a, b)
        val union = mapOf(x.id to links, y.id to night, b.id to DeviceRule(kinds = setOf(RuleKind.IMAGE)))
        for (n in listOf(a, x, b, y)) n.until("the rules of both groups", 30_000) { n.engine.snapshot().rules == union }
    }

    @Test
    fun aRuleHoldsForAllThatBelongsToAClip() {
        val a = Node("Mac")
        val before = a.copy("copied before the rule")
        val peer = RawPeer(a, Msg.FEATURES, app = "1.7.0").connected()
        a.engine.setRule(peer.id, links)
        peer.next("rules")
        val text = a.copy("a text")
        val image = assertNotNull(a.engine.sendImage(Random(2).nextBytes(2_000), "image/png", id = a.engine.announceImage()).clip)
        a.engine.sendText("482915", otp = true)
        val link = a.copy("https://example.com/a")
        a.engine.setPinned(text.id, true)
        a.engine.setFolder(listOf(text.id, link.id), "Work")
        a.engine.storeImageText("Invoice", image.id)
        a.engine.setTitle(link.id, "Example")
        assertNotNull(a.engine.saveSnippet("a snippet is a text"))
        assertNotNull(a.engine.saveSnippet("https://example.com/snippet"))
        val hand = assertNotNull(a.engine.sendText("by hand", recipient = peer.id, requestReceipt = true).clip)
        peer.send(Msg.want(listOf(before.id, text.id, image.id, link.id)))
        val seen = peer.drain()
        assertEquals(listOf("https://example.com/a", "https://example.com/snippet", "by hand", "https://example.com/a"), seen.texts())
        assertEquals(listOf(link.id), seen.items("folder").map { it.str("id") })
        assertTrue(seen.none { it.str("t") in listOf("pin", "incoming", "imgtext") } && peer.chunks == 0, seen.toString())
        peer.close()
        a.until("offline") { peer.id !in a.engine.snapshot().online }
        val inv = RawPeer(a, Msg.FEATURES, app = "1.7.0", id = peer.id).next("inv")
        assertEquals(setOf(link.id, hand.id), ids(inv, "clips").toSet() - a.history().filter { it.snippet }.map { it.id }.toSet())
        assertEquals(3, ids(inv, "clips").size)
    }

    /** A relay from before 1.7 would pass the clip on to a member that does not know its own rule either. */
    @Test
    fun membersThatAreTooOldForRulesAreLeftOutOfTheClip() {
        val a = Node("Mac")
        val watcher = RawPeer(a, before17, app = "1.6.0").connected()
        val old = RawPeer(a, before17, app = "1.6.0").connected()
        val new = RawPeer(a, Msg.FEATURES, app = "1.7.0").connected()
        fun recipients(text: String): Set<String?>? {
            a.copy(text)
            var message = watcher.next("clip")
            while (message.obj("clip")?.str("text") != text) message = watcher.next("clip")
            return message.obj("clip")?.arr("recipients")?.map { (it as JsonPrimitive).content }?.toSet()
        }
        assertNull(recipients("for everyone"))
        a.engine.setRule(new.id, links)
        assertNull(recipients("the new one looks after itself"))
        a.engine.setRule(old.id, links)
        assertEquals(setOf(watcher.id, new.id), recipients("not for the old one"))
        assertNull(recipients("https://example.com"))
        assertNotNull(a.engine.sendText("by hand", recipient = old.id, requestReceipt = true).clip)
        assertEquals(listOf("for everyone", "the new one looks after itself", "https://example.com", "by hand"), old.drain().texts())
    }

    @Test
    fun aDeviceKeepsToItsOwnRuleWhenTheSenderDoesNot() {
        val a = Node("Phone")
        a.engine.setRule(a.id, links)
        val (text, image, hand) = List(3) { newId() }
        val sender = RawPeer(a, before17).connected()
        a.mark()
        sender.send(item("t" to "incoming", "id" to image, "kind" to "image"))
        sender.send(sender.text("a text", text))
        sender.send(sender.text("a code") { put("otp", true) })
        sender.send(buildJsonObject {
            put("t", "clip"); put("live", true); put("ageMs", 0)
            putJsonObject("clip") {
                put("id", image); put("ts", System.currentTimeMillis()); put("src", sender.id); put("kind", "image"); put("mime", "image/png")
                put("size", 3); put("sha", Hex.encode(Crypto.sha256(byteArrayOf(1, 2, 3))))
            }
        })
        sender.sendChunk(image, 0, byteArrayOf(1, 2, 3))
        sender.send(sender.text("by hand", hand) { put("receipt", true); putJsonArray("recipients") { add(json(a.id)) } })
        sender.send(sender.text("https://example.com"))
        a.clip("https://example.com")
        assertEquals(listOf("https://example.com", "by hand"), a.history().map { it.text })
        assertTrue(a.events.drop(a.cursor).none { it is EngineEvent.Transfer })
        assertTrue(RawPeer(a, Msg.FEATURES).next("inv").arr("dels").isNullOrEmpty(), "there is no tombstone")

        // It does not ask for them again while it runs, unless the rule changes.
        val listing = inventory(item("id" to text, "ts" to 1, "ageMs" to 1000, "pinned" to true, "pinTs" to 5), item("id" to image, "ts" to 1, "ageMs" to 1000))
        val again = RawPeer(a, before17).connected()
        again.send(listing)
        assertTrue(again.drain().none { it.str("t") == "want" })
        a.engine.setRule(a.id, null)
        val third = RawPeer(a, before17).connected()
        third.send(listing)
        assertEquals(setOf(text, image), (third.next("want").arr("ids")?.map { (it as JsonPrimitive).content })?.toSet())
    }

    @Test
    fun hoursGoByTheTimeOfTheCopy() {
        // Monday, 5 January 2026
        var now = LocalDateTime.of(2026, 1, 5, 8, 59)
        val started = System.currentTimeMillis()
        var shift = 0L
        val clock = { started + shift }
        val local = { ts: Long -> LocalDateTime.of(2026, 1, 5, 8, 59).plusNanos((ts - started) * 1_000_000) }
        fun Node.at(hour: Int, minute: Int) {
            now = LocalDateTime.of(2026, 1, 5, hour, minute)
            shift = java.time.Duration.between(LocalDateTime.of(2026, 1, 5, 8, 59), now).toMillis()
            engine.snapshot()
        }
        val a = Node("Mac", clock = clock, tune = { it.copy(localTime = local) })
        val peer = RawPeer(a, Msg.FEATURES, app = "1.7.0").connected()
        val work = DeviceRule(times = RuleTimes(setOf(1, 2, 3, 4, 5), 540, 1080))
        a.engine.setRule(peer.id, work)
        val early = a.copy("08:59")
        a.engine.saveSnippet("a snippet has no hours")
        a.at(9, 0)
        a.copy("09:00")
        // Announced within the hours, but encoded too late.
        a.at(17, 59)
        val image = a.engine.announceImage()
        assertEquals(image, peer.next("incoming").str("id"))
        a.at(18, 0)
        a.engine.sendImage(Random(3).nextBytes(2_000), "image/png", id = image)
        assertEquals(true, peer.next("incoming").bool("cancel"))
        a.copy("18:00")
        a.engine.setPinned(early.id, true)
        assertTrue(peer.drain().texts().isEmpty())
        val inv = RawPeer(a, Msg.FEATURES, app = "1.7.0", id = newId())
        inv.close()
        a.at(10, 0) // the next session is within the hours, which changes nothing
        peer.close()
        a.until("offline") { peer.id !in a.engine.snapshot().online }
        val listed = ids(RawPeer(a, Msg.FEATURES, app = "1.7.0", id = peer.id).next("inv"), "clips").mapNotNull { a.stored(it)?.text }
        assertEquals(setOf("a snippet has no hours", "09:00"), listed.toSet())

        // Its own rule is two minutes more generous at both ends.
        a.engine.setRule(a.id, work)
        val sender = RawPeer(a, before17).connected()
        for ((hour, minute) in listOf(8 to 57, 8 to 58, 18 to 1, 18 to 2)) {
            a.at(hour, minute)
            sender.send(sender.text("at $hour:$minute"))
            sender.drain()
        }
        assertEquals(setOf("at 8:58", "at 18:1"), a.history().mapNotNull { it.text }.filter { it.startsWith("at ") }.toSet())
    }

    @Test
    fun copiedFilesKeepToTheRuleAndSentOnesDoNot() {
        val a = Node("Mac")
        val b = Node("PC")
        pairQr(a, b)
        val dir = Files.createTempDirectory("nearclip-rule-").toFile().also { temps.add(it) }
        val file = File(dir, "Report.pdf").apply { writeBytes(Random(4).nextBytes(20_000)) }
        a.engine.setRule(b.id, DeviceRule(kinds = RuleKind.entries.toSet() - RuleKind.FILE))
        assertEquals(0 to emptyList(), a.engine.offerCopiedFiles(listOf(file)).let { it.peers to it.ids })
        val sent = file.inputStream().use { a.engine.queueFile(it, file.name, b.id) }
        b.until("sent by hand") { b.engine.snapshot().fileTransfers.any { it.id == sent && it.status == "completed" } }

        // An older computer offers the copy anyway.
        val old = RawPeer(b, before17).connected()
        val offer = item("t" to "file_offer", "id" to newId(), "name" to "Copied.pdf", "size" to 3, "sha" to "a".repeat(64),
            "clip" to item("batch" to newId(), "count" to 1, "total" to 3, "ageMs" to 0))
        old.send(offer)
        assertEquals("declined", old.next("file_status").str("status"))
        assertEquals(1, b.engine.snapshot().fileTransfers.size)
    }

    // ---- retention (§14.1) ----

    @Test
    fun textAndImagesAreKeptForTheirOwnTime() {
        var skew = 0L
        val a = Node("Mac", clock = { System.currentTimeMillis() + skew })
        fun Node.fill() = listOf(copy("text ${Random.nextInt()}").id, assertNotNull(engine.sendImage(Random.nextBytes(900), "image/png").clip).id)
        fun Node.kept(ids: List<String>) = ids.map { stored(it) != null }
        a.engine.setRetention(textDays = 1, imageDays = 7)
        val first = a.fill()
        skew = 2 * NearclipEngine.DAY
        a.until("text is gone") { a.kept(first) == listOf(false, true) }
        a.engine.setRetention(textDays = 0, imageDays = 1)
        val second = a.fill()
        assertEquals(listOf(false, false), a.kept(first))
        skew = 400 * NearclipEngine.DAY
        a.until("the image is gone") { a.kept(second) == listOf(true, false) }
        assertTrue(RawPeer(a, Msg.FEATURES).next("inv").arr("dels").isNullOrEmpty(), "retention leaves no tombstones")
    }

    @Test
    fun aDeviceAsksOnlyForWhatItKeeps() {
        val a = Node("Phone")
        a.engine.setRetention(textDays = 30, imageDays = 1)
        val day = NearclipEngine.DAY
        val (oldImage, newImage, oldText, pinnedImage) = List(4) { newId() }
        fun listing(kinds: Boolean) = inventory(*listOf(oldImage to 2 * day, newImage to 1000L, oldText to 2 * day, pinnedImage to 40 * day).map { (id, age) ->
            JsonObject(item("id" to id, "ts" to 1, "ageMs" to age) + (if (kinds && id != oldText) item("k" to "image") else item()) +
                (if (id == pinnedImage) item("pinned" to true, "pinTs" to 5) else item()))
        }.toTypedArray())
        fun RawPeer.wants(message: JsonObject): Set<String> {
            send(message)
            return drain().filter { it.str("t") == "want" }.flatMap { m -> m.arr("ids").orEmpty().map { (it as JsonPrimitive).content } }.toSet()
        }
        assertEquals(setOf(newImage, oldText, pinnedImage), RawPeer(a, Msg.FEATURES).connected().wants(listing(kinds = true)))

        // Version 1.6 does not say what is an image, so it is asked for, dropped, and not asked for again.
        val old = RawPeer(a, before17).connected()
        assertEquals(setOf(oldImage, newImage, oldText, pinnedImage), old.wants(listing(kinds = false)))
        old.send(buildJsonObject {
            put("t", "clip"); put("live", false); put("ageMs", 2 * day)
            putJsonObject("clip") {
                put("id", oldImage); put("ts", 1); put("src", old.id); put("kind", "image"); put("mime", "image/png"); put("size", 3); put("sha", "a".repeat(64))
            }
        })
        old.drain()
        assertNull(a.stored(oldImage))
        assertEquals(setOf(newImage, oldText, pinnedImage), RawPeer(a, before17).connected().wants(listing(kinds = false)))
        val pinnedNow = inventory(item("id" to oldImage, "ts" to 1, "ageMs" to 2 * day, "pinned" to true, "pinTs" to 6))
        assertEquals(setOf(oldImage), RawPeer(a, before17).connected().wants(pinnedNow), "a pinned clip is kept however old it is")
        a.engine.setRetention(textDays = 30, imageDays = 30)
        assertEquals(setOf(oldImage, newImage, oldText, pinnedImage), RawPeer(a, before17).connected().wants(listing(kinds = false)))

        // What this device says about its own.
        val image = assertNotNull(a.engine.sendImage(Random(5).nextBytes(900), "image/png").clip)
        val text = a.copy("a text")
        val entries = assertNotNull(RawPeer(a, before17).next("inv").arr("clips")).objects().associateBy { it.str("id") }
        assertEquals("image" to null, entries[image.id]?.str("k") to entries[text.id]?.get("k"))
        assertFalse(entries.isEmpty())
    }
}
