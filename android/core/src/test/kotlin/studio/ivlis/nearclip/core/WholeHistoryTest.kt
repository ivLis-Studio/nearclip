package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.HistoryProgress
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.HistoryDigest
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import kotlin.math.abs
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §16.3: devices compare their whole history by days, and get what is missing of it. */
class WholeHistoryTest : EngineTest() {
    private val day = NearclipEngine.DAY
    private val before19 = Msg.FEATURES - setOf("identity1", "days1", "autofolder1")

    /** Devices that keep everything, on a clock that can be put forward. */
    private var skew = 0L
    private fun keeper(name: String, texts: Int = 10_000) =
        Node(name, clock = { System.currentTimeMillis() + skew }, tune = { it.copy(retentionDays = 0, imageRetentionDays = 0, maxTexts = texts) })

    private fun Node.digest(): String = HistoryDigest.all(HistoryDigest.days(history()))

    private fun Node.image(seed: Int, size: Int = 3_000): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(size), "image/png").clip)

    private fun meet(a: Node, b: Node) {
        a.until("connected", 20_000) {
            if (b.id !in a.engine.snapshot().online) {
                a.engine.connect(b.endpoint)
                Thread.sleep(200)
            }
            b.id in a.engine.snapshot().online && a.id in b.engine.snapshot().online
        }
    }

    private fun Node.goes(from: Node) {
        stop()
        from.until("$name offline") { id !in from.engine.snapshot().online }
    }

    // ---- what a peer says about its history ----

    private val today = HistoryDigest.dayOf(System.currentTimeMillis())

    private fun inv(all: String?, vararg entries: JsonObject) = JsonObject(inventory(*entries) + listOfNotNull(all?.let { "all" to JsonPrimitive(it) }))

    private fun days(vararg items: Triple<Long, Int, String>) = message("days", items.map { (d, n, x) -> item("d" to d, "n" to n, "x" to x) })

    private fun dayOf(d: Long, entries: List<JsonObject>, last: Boolean = true) = Msg.day(d, entries, last)

    private fun entry(id: String, age: Long, vararg more: Pair<String, Any?>) = item("id" to id, "ts" to System.currentTimeMillis() + skew - age, "ageMs" to age, *more)

    /** The days this peer is asked for next, null when it is asked which ones there are. */
    private fun RawPeer.asked(): List<Long>? = next("want_days").arr("list")?.map { (it as JsonPrimitive).content.toLong() }

    private fun JsonObject.ids(): List<String> = arr("ids")!!.map { (it as JsonPrimitive).content }

    private fun RawPeer.types(): List<String> = drain().mapNotNull { it.str("t") }

    // ---- between two devices ----

    @Test
    fun aNewDeviceGetsAllOfItAndPassesItOn() {
        val a = keeper("Mac")
        a.engine.fill(1_700, 300)
        val image = a.image(1, 1_500_000)
        val rich = a.engine.sendText("rich", html = "<b>rich</b>", rtf = "e30").clip!!
        val link = a.copy("https://example.com/a")
        a.engine.setTitle(link.id, "A title")
        val oldest = a.history().last()
        a.engine.setPinned(oldest.id, true)
        val c = keeper("Tablet")
        val b = keeper("Phone")
        pairQr(a, Node("PC"))
        pairQr(b, c)
        // The phone moves into the group of the Mac together with the tablet.
        merge(a, b)
        c.until("moved") { c.engine.snapshot().groupId == a.engine.snapshot().groupId }
        assertTrue(b.engine.snapshot().lacksHistory && c.engine.snapshot().lacksHistory)
        meet(b, a)
        b.mark()
        assertTrue(b.engine.getWholeHistory())
        val done = b.await<EngineEvent.HistoryReceived>("all of it", 30_000) { it is EngineEvent.HistoryReceived && it.done }
        assertEquals(a.id, done.peer)
        assertEquals(1_703 to 1_703, done.progress.received to done.progress.total)
        assertEquals(a.digest(), b.digest())
        assertFalse(b.engine.snapshot().lacksHistory)
        assertNull(b.engine.snapshot().historyProgress)
        assertTrue(b.stored(oldest.id)!!.let { it.pinned && abs(it.orderingTs - oldest.orderingTs) < 1_000 })
        b.until("the title") { b.stored(link.id)?.title == "A title" }
        assertEquals("<b>rich</b>", b.formats(rich.id).html)
        assertEquals(1_500_000L, b.engine.blobFile(b.stored(image.id)!!).length())
        // Nothing of it is news, and the app does not draw its list for each of them.
        val events = b.events.drop(b.cursor)
        assertEquals(1_703, events.filterIsInstance<EngineEvent.ClipsCaughtUp>().sumOf { it.clips.size })
        assertTrue(events.none { it is EngineEvent.ClipAdded && !it.local })
        assertTrue(events.count { it is EngineEvent.HistoryReceived } < 100)

        // The tablet does not get what was there before, until it asks for it.
        meet(b, c)
        Thread.sleep(500)
        assertTrue(c.history().isEmpty())
        assertTrue(c.engine.getWholeHistory())
        c.until("the same", 30_000) { c.digest() == a.digest() }
    }

    @Test
    fun withoutAnotherDeviceNothingChanges() {
        val a = keeper("Mac")
        val b = keeper("Phone")
        b.engine.joinWithUri(PairingUri.parse(a.engine.createTicket().link)!!, includeHistory = false)
        b.await<EngineEvent.PeerUp>("connected") { it is EngineEvent.PeerUp }
        a.goes(b)
        assertFalse(b.engine.getWholeHistory())
        assertTrue(b.engine.snapshot().lacksHistory, "the offer stays")
    }

    /** The user waits for an answer then. After a connection nobody does. */
    @Test
    fun whoeverAskedForItAlsoHearsThatThereIsNothing() {
        val a = keeper("Mac")
        val b = keeper("Phone")
        b.engine.joinWithUri(PairingUri.parse(a.engine.createTicket().link)!!, includeHistory = false)
        b.await<EngineEvent.PeerUp>("connected") { it is EngineEvent.PeerUp }
        assertTrue(b.events.none { it is EngineEvent.HistoryReceived })
        assertTrue(b.engine.getWholeHistory())
        assertEquals(EngineEvent.HistoryReceived(a.id, HistoryProgress(0, 0), done = true), b.await<EngineEvent.HistoryReceived>("an answer") { it is EngineEvent.HistoryReceived })
        assertFalse(b.engine.snapshot().lacksHistory)
        b.restart()
        meet(a, b)
        Thread.sleep(500)
        assertTrue(b.events.none { it is EngineEvent.HistoryReceived })
    }

    /** What pictures of the app show (§9): one device stores it in the name of the others, and they get it as what they missed. */
    @Test
    fun whatIsFilledInCountsAsCopiedThere() {
        val a = keeper("Mac")
        val b = keeper("Phone")
        pairQr(a, b)
        b.goes(a)
        val now = System.currentTimeMillis()
        val picture = Random(5).nextBytes(2_000)
        val ids = a.engine.fill(listOf(
            NearclipEngine.Filling(now - 3 * day, "from the phone", app = "Chrome", src = b.id),
            NearclipEngine.Filling(now - 40 * day, image = picture, mime = "image/jpeg", width = 40, height = 30),
        ))
        a.restart()
        b.start()
        meet(b, a)
        for (device in listOf(a, b)) {
            device.until("both items") { device.history().map { it.id } == ids }
            val (text, image) = device.history()
            assertEquals(listOf<Any?>("from the phone", "Chrome", b.id, "Phone", now - 3 * day), listOf(text.text, text.app, text.src, text.sourceName, text.ts))
            assertEquals(listOf<Any?>("image/jpeg", 40, 30, a.id, "Mac", now - 40 * day), listOf(image.mime, image.w, image.h, image.src, image.sourceName, image.ts))
            assertContentEquals(picture, device.engine.blobFile(image).readBytes())
        }
        assertTrue(b.events.none { it is EngineEvent.ClipAdded && it.apply }, "nothing of it is for the clipboard")
    }

    /** A clears its history while B is away, where an item was pinned that A had not heard of. */
    @Test
    fun whatWasPinnedWhileTheOtherOneClearedStays() {
        val a = keeper("Clearing Mac")
        val b = keeper("Pinning phone")
        pairQr(a, b)
        val (kept, gone) = listOf("pinned on the phone", "not pinned").map { text -> a.copy(text).also { b.clip(text) } }
        a.goes(b)
        b.engine.setPinned(kept.id, true)
        b.engine.snapshot()
        b.stop()
        a.start()
        a.engine.clearHistory()
        a.until("cleared") { a.history().isEmpty() }
        b.start()
        // They meet more than once, and the last time the clear is longer ago than inventories tell.
        for (later in listOf(0L, 0L, 40 * day)) {
            skew += later
            meet(b, a)
            b.until("cleared here, too") { b.stored(gone.id) == null }
            Thread.sleep(700)
            assertEquals(true, b.stored(kept.id)?.pinned, "it was pinned while the other device was away")
            assertNull(a.stored(kept.id))
            b.restart()
            a.until("offline") { b.id !in a.engine.snapshot().online }
        }
    }

    /** The histories of the two are never the same then. What was compared to the end is not compared again. */
    @Test
    fun whatWasComparedIsRemembered() {
        val a = keeper("Mac")
        val cleared = a.copy("cleared here")
        val deleted = a.copy("deleted here")
        a.engine.delete(listOf(deleted.id))
        a.engine.clearHistory()
        a.until("cleared") { a.history().isEmpty() }
        val id = newId()
        val first = RawPeer(a, Msg.FEATURES, id = id).connected()
        first.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(first.asked())
        first.send(days(Triple(today, 2, "bbbbbbbbbbbbbbbb")))
        assertEquals(listOf(today), first.asked())
        first.send(dayOf(today, listOf(cleared, deleted).map { entry(it.id, 5_000, "pinned" to true, "pinTs" to 7) }))
        // The deletion counts there, but not the clear.
        assertEquals(listOf(deleted.id), ids(first.next("del"), "items"))
        first.send(inv("aaaaaaaaaaaaaaaa"))
        assertEquals(emptyList(), first.types())
        first.close()

        // Also in the next session, and when only another day is new.
        val second = RawPeer(a, Msg.FEATURES, id = id).connected()
        second.send(inv("aaaaaaaaaaaaaaaa"))
        assertFalse("want_days" in second.types())
        second.send(inv("cccccccccccccccc"))
        assertNull(second.asked())
        second.send(days(Triple(today, 2, "bbbbbbbbbbbbbbbb"), Triple(today - 1, 1, "dddddddddddddddd")))
        assertEquals(listOf(today - 1), second.asked())
        second.send(dayOf(today - 1, emptyList()))
        assertEquals(emptyList(), second.types())

        // Another device with the same history is asked.
        val other = RawPeer(a, Msg.FEATURES).connected()
        other.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(other.asked())
        other.send(days())
        other.drain()
        // So is the first one again, when this device keeps other things from now on.
        a.engine.setRetention(100)
        second.send(inv("cccccccccccccccc"))
        assertNull(second.asked())
    }

    @Test
    fun aDeletionReachesADeviceThatWasAwayForMonths() {
        val a = keeper("Mac")
        val b = keeper("Phone")
        pairQr(a, b)
        val (deleted, pinned) = listOf("deleted", "deleted although it is pinned").map { text -> a.copy(text).also { b.clip(text) } }
        b.engine.setPinned(pinned.id, true)
        a.until("pinned") { a.stored(pinned.id)?.pinned == true }
        b.goes(a)
        a.engine.delete(listOf(deleted.id, pinned.id))
        a.engine.snapshot()
        skew += 100 * day
        a.restart()
        assertTrue(ids(RawPeer(a, Msg.FEATURES).next("inv"), "dels").isEmpty(), "it is not listed any more")
        val new = a.copy("copied meanwhile")
        b.start()
        meet(b, a)
        b.until("both the same") { b.history().map { it.id } == listOf(new.id) }
        // After a year it is forgotten.
        skew += 270 * day
        a.restart()
        a.stop()
        assertFalse(File(a.dir, "deletions-000001.json").exists())
    }

    // ---- ages and markers ----

    @Test
    fun agesAndMarkersCountForTenYearsBetweenNewDevices() {
        val a = keeper("Mac")
        fun daysAgo(id: String) = (System.currentTimeMillis() + skew - a.stored(id)!!.orderingTs + day / 2) / day
        val new = RawPeer(a, Msg.FEATURES).connected()
        val old = RawPeer(a, before19).connected()
        for ((peer, days) in listOf(new to 400L, old to 30L)) {
            val id = newId()
            peer.send(peer.text("400 days old", id, age = 400 * day, live = false))
            peer.drain()
            assertEquals(days, daysAgo(id))
        }
        val far = newId()
        new.send(new.text("older than anything", far, age = Long.MAX_VALUE, live = false))
        new.drain()
        assertEquals(3650L, daysAgo(far))
        for ((peer, days) in listOf(new to 3650L, old to 30L)) {
            peer.send(Msg.want(listOf(far)))
            assertEquals(days, (peer.next("clip").long("ageMs")!! + day / 2) / day)
        }

        // A device from before 1.9 would take a marker of 100 days ago for one of 30 days ago.
        a.engine.clearHistory()
        a.until("cleared") { a.history().isEmpty() }
        skew += 100 * day
        a.restart()
        val later = RawPeer(a, Msg.FEATURES)
        assertEquals(100L, later.next("inv").obj("clear")!!.long("ageMs")!! / day)
        assertNull(RawPeer(a, before19).next("inv").obj("clear"))
        val marked = newId()
        later.send(later.text("from before the clear", marked, age = 101 * day, live = false))
        later.drain()
        assertNull(a.stored(marked))
    }

    // ---- what is asked for ----

    /** A large image can be on its way for minutes, and other messages come in between. */
    @Test
    fun whatIsOnItsWayIsNotRequestedAgain() {
        val a = keeper("Mac")
        val id = newId()
        val peer = RawPeer(a, Msg.FEATURES, id = id).connected()
        val bytes = Random(5).nextBytes(Plain.CHUNK_SIZE + 10)
        val (arriving, requested, listed) = List(3) { newId() }
        val everything = listOf(arriving, requested, listed).map { entry(it, 9, "k" to "image") }
        // An image that nobody asked for has begun, and an inventory has led to another request.
        peer.send(buildJsonObject {
            put("t", "clip"); put("live", false); put("ageMs", 9)
            putJsonObject("clip") {
                put("id", arriving); put("ts", 5); put("src", id); put("kind", "image"); put("mime", "image/png"); put("size", bytes.size); put("sha", Hex.encode(Crypto.sha256(bytes)))
            }
        })
        peer.sendChunk(arriving, 0, bytes.copyOf(Plain.CHUNK_SIZE))
        peer.send(inv("aaaaaaaaaaaaaaaa", everything[1], everything[0]))
        assertEquals(listOf(requested), peer.next("want").ids())
        assertNull(peer.asked())
        peer.send(days(Triple(today, 3, "bbbbbbbbbbbbbbbb")))
        assertEquals(listOf(today), peer.asked())
        peer.send(dayOf(today, everything))
        val want = peer.next("want")
        assertEquals(listOf(listed), want.ids())
        peer.send(inv(null, *everything.toTypedArray()))
        assertFalse("want" in peer.types())
        // The peer says that this was all, although the images have not come.
        peer.send(Msg.wanted(want["mark"]!!))
        peer.sendChunk(arriving, 1, bytes.copyOfRange(Plain.CHUNK_SIZE, bytes.size))
        a.until("the first one is whole") { a.stored(arriving) != null }
        peer.close()
        a.until("offline") { id !in a.engine.snapshot().online }

        // Nobody knows any more which days the missing ones were from, so the next session begins anew.
        val again = RawPeer(a, Msg.FEATURES, id = id).connected()
        again.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(again.asked())
        again.send(days(Triple(today, 3, "bbbbbbbbbbbbbbbb")))
        assertEquals(listOf(today), again.asked())
        again.send(dayOf(today, everything))
        assertEquals(setOf(requested, listed), again.next("want").ids().toSet())
    }

    @Test
    fun theMarkComesAfterTheLastClip() {
        val a = keeper("Mac")
        val texts = List(3) { a.copy("text $it") }
        val image = a.image(2, 2_500_000)
        val link = a.copy("https://example.com/a")
        a.engine.setTitle(link.id, "Title")
        a.engine.snapshot()
        val peer = RawPeer(a, Msg.FEATURES).connected()
        peer.send(Msg.want(listOf(texts[0].id, image.id, newId(), texts[1].id, link.id), mark = 7))
        // What is copied meanwhile does not wait.
        a.copy("copied meanwhile")
        val seen = ArrayList<String>()
        while (seen.lastOrNull() != "wanted 7") {
            val m = peer.readNext()
            seen.add(when (val type = m?.str("t")) { null -> "chunk"; "clip" -> m.obj("clip")!!.str("text") ?: "image"; "wanted" -> "wanted ${m.long("mark")}"; else -> type })
        }
        assertTrue(seen.remove("copied meanwhile"))
        assertEquals(listOf("text 0", "image", "chunk", "chunk", "chunk", "text 1", "https://example.com/a", "title", "wanted 7"), seen)
        // A device from before 1.9 knows no marks.
        val old = RawPeer(a, before19)
        assertNull(old.next("inv")["all"])
        old.send(Msg.want(listOf(texts[0].id), mark = 7))
        old.next("clip")
        assertFalse("wanted" in old.types())
    }

    @Test
    fun aFullHistoryDoesNotAskForWhatWouldNotStay() {
        val a = keeper("Phone", texts = 5)
        repeat(5) { skew += 1_000; a.copy("text $it") }
        val peer = RawPeer(a, Msg.FEATURES).connected()
        val (older, olderPinned, olderImage, newer) = List(4) { newId() }
        peer.send(inv("aaaaaaaaaaaaaaaa"))
        peer.asked()
        peer.send(days(Triple(today, 4, "bbbbbbbbbbbbbbbb")))
        peer.asked()
        peer.send(dayOf(today, listOf(entry(older, 60_000), entry(olderPinned, 60_000, "pinned" to true, "pinTs" to 5), entry(olderImage, 60_000, "k" to "image"), entry(newer, 0))))
        assertEquals(setOf(olderPinned, olderImage, newer), peer.next("want").ids().toSet())
    }

    @Test
    fun daysOlderThanTheRetentionAreLeftOut() {
        val a = Node("Phone", tune = { it.copy(retentionDays = 30, imageRetentionDays = 7) })
        val peer = RawPeer(a, Msg.FEATURES).connected()
        peer.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(peer.asked())
        peer.send(days(*listOf(0L, 1L, 29L, 31L, 33L, 400L).map { Triple(today - it, 1, "bbbbbbbbbbbbbbb1") }.toTypedArray()))
        assertEquals(listOf(today, today - 1, today - 29, today - 31), peer.asked())
    }

    /** A peer is asked for a thousand clips or 14 days at a time, or for one day with more. */
    @Test
    fun aLotIsAskedForInParts() {
        val a = keeper("Phone")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        peer.send(inv("aaaaaaaaaaaaaaaa"))
        peer.asked()
        val counts = listOf(5_000, 600, 400, 1, 1_000) + List(20) { 10 }
        peer.send(days(*counts.mapIndexed { i, n -> Triple(today - i, n, "bbbbbbbbbbbbbbb$i") }.shuffled().toTypedArray()))
        for (part in listOf(listOf(0), listOf(1, 2), listOf(3), listOf(4), (5..18).toList(), (19..24).toList())) {
            val asked = peer.asked()!!
            assertEquals(part.map { today - it }, asked)
            for (d in asked) peer.send(dayOf(d, emptyList()))
        }
        assertEquals(emptyList(), peer.types())
    }

    /** What a third device has is mostly here by the time the second one is through. */
    @Test
    fun onePeerIsAskedAfterTheOther() {
        val a = keeper("Phone")
        val id = newId()
        val ts = System.currentTimeMillis() - 5_000
        val one = RawPeer(a, Msg.FEATURES).connected()
        val two = RawPeer(a, Msg.FEATURES).connected()
        one.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(one.asked())
        two.send(inv(HistoryDigest.all(HistoryDigest.days(listOf(Clip(id, ts, one.id, "text", groupId = ""))))))
        assertFalse("want_days" in two.types())
        one.send(days(Triple(today, 1, "cccccccccccccccc")))
        one.asked()
        one.send(dayOf(today, listOf(item("id" to id, "ts" to ts, "ageMs" to 5_000))))
        val want = one.next("want")
        val clip = one.text("the only one", id, age = 5_000, live = false)
        one.send(JsonObject(clip + ("clip" to JsonObject(clip.obj("clip")!! + ("ts" to JsonPrimitive(ts))))))
        one.send(Msg.wanted(want["mark"]!!))
        one.drain()
        // The second one has the same by now. It hears of it, because what came is not forwarded.
        val heard = two.drain().mapNotNull { it.str("t") }
        assertTrue("clip" !in heard && "want_days" !in heard && "inv" in heard, "$heard")
        assertTrue(a.engine.snapshot().history.single().id == id)

        two.send(inv("dddddddddddddddd"))
        assertNull(two.asked())
        one.send(inv("eeeeeeeeeeeeeeee"))
        assertFalse("want_days" in one.types())
        two.close()
        assertNull(one.asked(), "one that has gone does not keep the next one waiting")
    }

    // ---- what no device should send ----

    @Test
    fun messagesThatMakeNoSenseChangeNothing() {
        val a = keeper("Phone")
        val kept = a.copy("stays")
        val peer = RawPeer(a, Msg.FEATURES).connected()
        // Nobody has asked for any of it.
        for (m in listOf(days(Triple(today, 1, "x")), dayOf(today, listOf(entry(newId(), 5))), Msg.wanted(JsonPrimitive(1)), item("t" to "days"), item("t" to "day"), item("t" to "wanted"))) peer.send(m)
        assertEquals(emptyList(), peer.types())
        peer.send(inv("aaaaaaaaaaaaaaaa"))
        assertNull(peer.asked())
        val yesterday = today - 1
        val bad = listOf("5", "{}", """{"d":"x","n":1,"x":"y"}""", """{"d":5,"n":1}""", """{"d":$today,"n":0,"x":"y"}""", """{"d":$today,"n":-1,"x":"y"}""",
            """{"d":-9000000000000000000,"n":1,"x":"y"}""", """{"d":$yesterday,"n":9000000000000,"x":"y"}""", """{"d":$today,"n":2000000000,"x":"y"}""", """{"d":$today,"n":1,"x":"z"}""")
        peer.send(Wire.parseObject("{\"t\":\"days\",\"items\":" + bad.joinToString(",", "[", "]") + "}"))
        assertEquals(listOf(today), peer.asked())
        assertTrue(a.engine.snapshot().historyProgress!!.total in 1..100_000)
        peer.send(dayOf(today - 5, listOf(entry(newId(), 5))))
        peer.send(dayOf(today, listOf(item("id" to "../x", "ts" to 5), item("id" to newId()), entry(kept.id, 5)), last = false))
        // More than fits a message, and again and again.
        repeat(30) { peer.send(dayOf(today, List(1_500) { entry(newId(), 5) }, last = false)) }
        assertFalse("want" in peer.types())
        peer.send(dayOf(today, emptyList()))
        var asked = 0
        do {
            val want = peer.next("want")
            asked += want.ids().size
        } while (want["mark"] == null)
        assertTrue(asked in 10_000..23_000, "no more than a history holds: $asked")
        peer.send(Msg.wanted(JsonPrimitive(99)))
        assertEquals(emptyList(), peer.types(), "another mark")

        // What it asks for itself.
        for (list in listOf("null", "[]", "[null,\"x\",{},1.5]")) peer.send(Wire.parseObject("{\"t\":\"want_days\",\"list\":$list}"))
        peer.send(buildJsonObject { put("t", "want_days"); putJsonArray("list") { repeat(100_000) { add(it) } } })
        val answers = peer.drain()
        assertEquals(1, answers.count { it.str("t") == "days" })
        assertEquals(100, answers.count { it.str("t") == "day" && it.bool("last") == true && it.arr("clips")!!.isEmpty() })
        assertEquals(listOf(kept.id), a.history().map { it.id })
    }

    /** Ten thousand texts and hundreds of images, of which the phone has nothing yet. */
    @Test
    fun tenThousandItemsComeInSeconds() {
        val a = keeper("Mac")
        a.engine.fill(10_000, 365)
        repeat(200) { a.image(it, 20_000) }
        val b = keeper("Phone")
        val started = System.nanoTime()
        pairQr(a, b)
        b.until("everything", 60_000) { b.history().size == 10_200 }
        val ms = (System.nanoTime() - started) / 1_000_000
        println("10,000 texts and 200 images came in $ms ms")
        assertEquals(a.digest(), b.digest())
        assertTrue(ms < 30_000, "took $ms ms")
        val before = System.nanoTime()
        a.copy("a new one")
        b.clip("a new one")
        assertTrue((System.nanoTime() - before) / 1_000_000 < 1_000)
    }
}
