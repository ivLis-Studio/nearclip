package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.P256
import studio.ivlis.nearclip.core.engine.Conn
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.nearby.NearbyBridge
import studio.ivlis.nearclip.core.nearby.NearbyLink
import studio.ivlis.nearclip.core.nearby.NearbyValues
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Hello
import studio.ivlis.nearclip.core.proto.HelloFrame
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import kotlin.random.Random
import kotlin.test.AfterTest
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** PROTOCOL §16.10 with real engines and bridges. In place of Bluetooth there are connections in memory that carry one value after another and can lose one. */
class NearbyEngineTest : EngineTest() {
    /** The air between devices that have found each other. */
    private class Air {
        val bridges = ConcurrentHashMap<String, NearbyBridge>()
        val calls = CopyOnWriteArrayList<Call>()
        /** The value with this number is lost on every connection. */
        @Volatile var loses = Int.MAX_VALUE
        /** How long a value takes. */
        @Volatile var paceMs = 0L
        /** Nothing arrives any more, and nobody hears of that. */
        @Volatile var isOut = false
        /** Who answers in place of another one: without a tag nobody knows before who a device is. */
        val mistaken = ConcurrentHashMap<String, String>()
        /** Who has heard whom a connection goes to. */
        val met = CopyOnWriteArrayList<Pair<String, String>>()
        @Volatile var wrong: String? = null
        val open: Int get() = calls.count { !it.isOver }

        fun add(id: String, engine: NearclipEngine): NearbyBridge {
            var own: NearbyBridge? = null
            own = NearbyBridge(engine) { member -> bridges[mistaken[member] ?: member]?.takeUnless { isOut }?.let { Call(this, id, own!!, it).also(calls::add) } }
            bridges[id] = own
            return own
        }

        /** [arrives]: false when there is no connection to it any more. */
        fun carry(value: ByteArray, number: Int, capacity: Int, arrives: (ByteArray) -> Boolean): Boolean {
            if (value.size !in 2..capacity) wrong = "a value of ${value.size} bytes, and $capacity fit"
            if (paceMs > 0) Thread.sleep(paceMs)
            return number == loses || isOut || arrives(value)
        }
    }

    /** The end of the one that calls. Only that one can disconnect. */
    private class Call(val air: Air, val caller: String, val here: NearbyBridge, val there: NearbyBridge) : NearbyLink {
        private val sent = AtomicInteger()
        @Volatile var isOver = false
        override val capacity = 182

        override fun send(value: ByteArray): Boolean = !isOver && air.carry(value, sent.incrementAndGet(), capacity) { there.receivedFrom(caller, it) { Answer(this) } }

        override fun met(member: String) { air.met.add(caller to member) }

        override fun close() {
            isOver = true
            // The system only says that somebody has gone when that was the last connection.
            if (!air.isOut && air.calls.none { !it.isOver && it.caller == caller && it.there === there }) there.left(caller)
        }
    }

    /** The end of the one that was called. It can only ask the other one to disconnect. */
    private class Answer(val call: Call) : NearbyLink {
        private val sent = AtomicInteger()
        override val capacity = 509

        override fun send(value: ByteArray): Boolean = !call.isOver && call.air.carry(value, sent.incrementAndGet(), capacity) { call.here.received(call, it); true }

        override fun close() { if (!call.air.isOut) call.here.received(call, NearbyValues.END) }
    }

    private val air = Air()
    private var skew = 0L
    @Volatile private var isApart = false

    @AfterTest
    fun nothingWasWrong() {
        air.bridges.values.forEach { it.close() }
        assertNull(air.wrong)
    }

    private fun device(name: String, tune: (EngineConfig) -> EngineConfig = { it }) =
        Node(name, clock = { System.currentTimeMillis() + skew }, tune = { tune(it.copy(localAddresses = { if (isApart) emptyList() else listOf("127.0.0.1") })) })

    private fun Node.bridge(): NearbyBridge = air.add(id, engine)

    private fun Node.image(seed: Int, size: Int): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(size), "image/png").clip)

    /** They share no network any more: since it started again each one listens where the others do not look for it, and has no address to tell them. */
    private fun part(vararg nodes: Node) {
        nodes.forEach { it.stop() }
        isApart = true
        nodes.forEach { it.start() }
    }

    /** Two devices that know each other and share no network. The first one dials at once (§4.5). */
    private fun apart(): Pair<Node, Node> {
        val (a, b) = device("Phone") to device("Tablet")
        pairQr(a, b)
        part(a, b)
        return if (a.id < b.id) a to b else b to a
    }

    private fun route(a: Node, id: String): PeerRoute? = a.engine.snapshot().routes[id]

    private fun areOn(route: PeerRoute?, a: Node, b: Node) = a.until(route?.wire ?: "apart", 30_000) { route(a, b.id) == route && route(b, a.id) == route }

    private fun Node.missing(): Set<String>? = engine.nearbyPlan()?.missing

    /** Everything that was sent before has arrived. */
    private fun settle(a: Node, b: Node) {
        for ((from, to) in listOf(a to b, b to a, a to b)) from.copy("settled ${newId()}").let { mark -> to.until("settled") { to.stored(mark.id) != null } }
    }

    private fun Node.sawDown() = events.any { it is EngineEvent.PeerDown }

    // ---- two engines ----

    @Test
    fun withoutANetworkSmallThingsGoAndTheRestFollowsOnTheNextOne() {
        val a = device("Phone")
        val b = device("Tablet")
        assertNull(a.engine.nearbyPlan())
        pairQr(a, b)
        assertEquals(emptySet(), a.missing())
        part(a, b)
        val plan = assertNotNull(a.engine.nearbyPlan())
        val theirs = assertNotNull(b.engine.nearbyPlan())
        assertEquals(setOf(b.id), plan.missing)
        assertEquals(b.id, plan.members[theirs.service]?.get(theirs.tag))
        val old = a.copy("copied while nobody was there")
        // Nothing happens without a bridge.
        a.engine.noteNearby(b.id)
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        for ((node, peer) in listOf(a to b, b to a))
            node.await<EngineEvent.PeerUp>("connected over Bluetooth") { it is EngineEvent.PeerUp && it.record.id == peer.id && it.route == PeerRoute.NEARBY }
        assertEquals(emptySet<String>() to setOf(b.id), assertNotNull(a.engine.nearbyPlan()).let { it.missing to it.near })
        b.until("what was copied before") { b.stored(old.id) != null }

        val text = b.copy("가나다 ".repeat(4_000))
        val got = a.await<EngineEvent.ClipAdded>("a long text") { it is EngineEvent.ClipAdded && it.clip.id == text.id }
        assertEquals(listOf(text.body?.whole, true, true), listOf(got.clip.body?.whole, got.live, got.apply))
        val small = a.image(1, 120_000)
        val large = a.image(2, 300_000)
        val sent = a.engine.queueFile("a file".byteInputStream(), "notes.txt", b.id)
        b.until("a small image") { b.stored(small.id) != null }
        assertContentEquals(a.engine.image(small), b.engine.image(small))
        settle(a, b)
        assertNull(b.stored(large.id))
        assertEquals(emptyList(), b.engine.snapshot().fileTransfers)
        assertEquals("waiting", a.engine.snapshot().fileTransfers.single().status)

        // A network takes over, and everything that waited follows. The device was there all the time.
        b.engine.connect(a.endpoint)
        areOn(PeerRoute.LAN, a, b)
        for ((node, peer) in listOf(a to b, b to a))
            node.await<EngineEvent.PeerUp>("the other way is shown") { it is EngineEvent.PeerUp && it.record.id == peer.id && it.route == PeerRoute.LAN }
        b.until("the large image") { b.stored(large.id) != null }
        b.until("the file") { b.engine.snapshot().fileTransfers.any { it.id == sent && it.inLibrary } }
        b.until("nobody keeps the connection open") { air.open == 0 }
        // The one that dials can hear that the old connection is over a moment before the new one stands.
        assertFalse(a.sawDown())
    }

    @Test
    fun aMemberThatIsOnlyCloseByIsStillDialedOnNetworks() {
        val (a, b) = apart()
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        // Seen again, nobody calls again.
        a.engine.noteNearby(b.id)
        b.engine.noteNearby(a.id)
        a.engine.onServiceDiscovered(DiscoveredService(b.id, b.name, Platform.CLI, b.engine.snapshot().groupTag, pairingMode = false, listOf(b.endpoint)))
        areOn(PeerRoute.LAN, a, b)
        a.until("the connection over Bluetooth is over") { air.open == 0 }
        settle(a, b)
        assertEquals(1, air.calls.size)
        assertFalse(b.sawDown())
    }

    /** A router gives an address to another device after a while, and some apps for a VPN accept every connection that is made. */
    @Test
    fun somebodyElseAtTheAddressOfAMemberDoesNotKeepBluetoothWaiting() {
        val (a, b) = device("Phone") to device("Tablet")
        pairQr(a, b)
        val addresses = listOf(a, b).map { it.endpoint.port }
        part(a, b)
        // It takes connections and says nothing.
        val others = addresses.map { ServerSocket(it, 50, InetAddress.getByName("127.0.0.1")) }
        try {
            a.bridge()
            b.bridge()
            a.engine.noteNearby(b.id)
            b.engine.noteNearby(a.id)
            a.until("they are connected", 9_000) { route(a, b.id) == PeerRoute.NEARBY && route(b, a.id) == PeerRoute.NEARBY }
        } finally {
            others.forEach { it.close() }
        }
    }

    @Test
    fun aNetworkCountsMoreThanBluetoothWhoeverHasTheSmallerId() {
        val a = device("Phone")
        val port = a.engine.setNearby(9, "none") { _, _ -> }
        for (id in listOf("00000000-0000-4000-8000-000000000001", "ffffffff-0000-4000-8000-000000000001")) {
            fun peer(port: Int = a.engine.port) = RawPeer(a, Msg.FEATURES, app = "1.9.0", id = id, port = port)
            val near = peer(port).connected()
            assertEquals(PeerRoute.NEARBY, route(a, id))
            peer().connected()
            assertEquals("duplicate", near.untilClosed().last().str("reason"))
            assertEquals(PeerRoute.LAN, route(a, id))
            assertEquals("duplicate", peer(port).untilClosed().last().str("reason"))
            assertEquals(PeerRoute.LAN, route(a, id))
            assertEquals(listOf(PeerRoute.NEARBY, PeerRoute.LAN), a.events.filterIsInstance<EngineEvent.PeerUp>().filter { it.record.id == id }.map { it.route })
            assertFalse(a.sawDown())
        }
    }

    /** A phone leaves the Wi-Fi, and the computer does not notice that. */
    @Test
    fun aNetworkOnWhichNobodyAnswersGivesWayToBluetooth() {
        val a = device("Mac")
        val port = a.engine.setNearby(9, "none") { _, _ -> }
        fun peer(id: String, port: Int = a.engine.port) = RawPeer(a, Msg.FEATURES, app = "1.9.0", id = id, port = port)
        val (there, gone) = List(2) { peer(newId()).connected() }
        for (lan in listOf(there, gone)) assertEquals("duplicate", peer(lan.id, port).untilClosed().last().str("reason"))
        there.next("ping")
        there.send(Msg.PONG)
        val begin = System.nanoTime()
        gone.untilClosed()
        assertTrue(System.nanoTime() - begin < 10_000_000_000, "it waits for the silence")
        a.until("nobody is there") { route(a, gone.id) == null }
        peer(gone.id, port).connected()
        assertEquals(listOf(PeerRoute.LAN, PeerRoute.NEARBY), listOf(there, gone).map { route(a, it.id) })
    }

    @Test
    fun aLostValueEndsTheConnectionAndTheNextOneHasAllOfIt() {
        val (a, b) = apart()
        air.loses = 60
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        a.mark()
        val text = a.copy("x".repeat(40_000))
        a.await<EngineEvent.PeerDown>("the connection is over") { it is EngineEvent.PeerDown && it.id == b.id }
        assertNull(b.stored(text.id), "nothing is made of what came after it")
        air.loses = Int.MAX_VALUE
        a.engine.noteNearby(b.id)
        b.until("the text", 30_000) { b.stored(text.id)?.body?.whole == text.body?.whole }
    }

    @Test
    fun whenBothCallOneConnectionStays() {
        val (a, b) = apart()
        a.bridge()
        b.bridge()
        // The one with the greater id waits 3 s, and then both call.
        b.engine.noteNearby(a.id)
        Thread.sleep(3_000)
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        settle(a, b)
        a.until("one of them stays") { air.open == 1 }
        settle(a, b)
        assertEquals(1, air.open)
    }

    @Test
    fun severalDevicesCallTheSameOne() {
        val (a, b, c) = listOf("Phone", "Tablet", "Mac").map { device(it) }
        pairQr(a, b)
        pairQr(a, c)
        b.until("they know each other") { b.engine.snapshot().members.size == 3 }
        part(a, b, c)
        assertEquals(setOf(b.id, c.id), a.missing())
        for (node in listOf(a, b, c)) node.bridge()
        b.engine.noteNearby(a.id)
        c.engine.noteNearby(a.id)
        areOn(PeerRoute.NEARBY, a, b)
        areOn(PeerRoute.NEARBY, a, c)
        // The two do not see each other, so everything goes through the first one.
        val texts = listOf(b.copy("b".repeat(50_000)), c.copy("c".repeat(50_000)))
        for (node in listOf(a, b, c)) node.until("has both") { texts.all { node.stored(it.id)?.body?.whole == it.body?.whole } }
        assertNull(route(b, c.id))
    }

    @Test
    fun anotherKeyOfTheGroupComesOverBluetoothAndTheNamesChangeWithIt() {
        val (a, b, c) = listOf("Phone", "Tablet", "Lost phone").map { device(it) }
        pairQr(a, b)
        pairQr(a, c)
        b.until("they know each other") { b.engine.snapshot().members.size == 3 }
        part(a, b, c)
        c.stop()
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        b.engine.noteNearby(a.id)
        areOn(PeerRoute.NEARBY, a, b)
        val tag = a.engine.snapshot().groupTag
        val before = assertNotNull(a.engine.nearbyPlan())
        a.engine.removeMember(c.id)
        a.until("the new key") { a.engine.snapshot().groupTag != tag && b.engine.snapshot().groupTag == a.engine.snapshot().groupTag }
        areOn(PeerRoute.NEARBY, a, b)
        val plan = assertNotNull(a.engine.nearbyPlan())
        val theirs = assertNotNull(b.engine.nearbyPlan())
        assertNotEquals(before.service, plan.service)
        assertEquals(plan.service, theirs.service)
        assertEquals(b.id, plan.members[theirs.service]?.get(theirs.tag))
        for (tags in plan.members.values) assertEquals(listOf(b.id), tags.values.toList())
    }

    @Test
    fun whoeverAnswersIsConnectedAndTheBridgeHearsWhoItIs() {
        val (a, b, c) = listOf("Phone", "Tablet", "Mac").map { device(it) }
        pairQr(a, b)
        pairQr(a, c)
        b.until("they know each other") { b.engine.snapshot().members.size == 3 }
        part(a, b, c)
        a.bridge()
        b.bridge()
        air.mistaken[c.id] = b.id
        a.engine.noteNearby(c.id)
        areOn(PeerRoute.NEARBY, a, b)
        // It is called again for the one that is still missing. The bridge hears that too, and the two are connected afterwards.
        a.until("called again", 30_000) { air.met.size > 1 }
        assertEquals(setOf(a.id to b.id), air.met.toSet())
        air.mistaken.clear()
        areOn(PeerRoute.NEARBY, a, b)
        a.until("one connection stays") { air.open == 1 }
        settle(a, b)
        assertNull(route(a, c.id))
    }

    @Test
    fun whilePausedNobodyLooks() {
        val (a, b) = apart()
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        a.engine.setPaused(true)
        areOn(null, a, b)
        assertNull(a.engine.nearbyPlan())
        a.until("it has said goodbye") { air.open == 0 }
        a.engine.setPaused(false)
        assertEquals(setOf(b.id), a.missing())
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
    }

    // ---- what goes over it ----

    /** A member that is connected over Bluetooth, and whose messages the test reads. */
    private fun near(node: Node) = RawPeer(node, Msg.FEATURES, app = "1.9.0", port = node.engine.setNearby(9, "none") { _, _ -> })

    private fun onNetwork(node: Node, id: String = newId()) = RawPeer(node, Msg.FEATURES, app = "1.9.0", id = id)

    private fun clips(messages: List<JsonObject>) = messages.filter { it.str("t") == "clip" }.map { it.obj("clip")!! }

    @Test
    fun anInventoryListsTheLastHourAndNotMuchOfIt() {
        val a = device("Phone")
        val gone = a.copy("deleted long ago")
        a.engine.delete(listOf(gone.id))
        a.until("deleted") { a.stored(gone.id) == null }
        skew = 61 * 60_000L
        val now = System.currentTimeMillis() + skew
        fun copied(minutes: Double, text: String) = NearclipEngine.Filling(now - (minutes * 60_000).toLong(), text)
        val filled = a.engine.fill((1..25).map { copied(it.toDouble(), "text $it") } + copied(0.6, "x".repeat(200_000)) + copied(0.5, "가".repeat(66_667)) + copied(61.0, "an hour ago"))
        a.engine.setPinned(filled.last(), true)
        val deleted = a.copy("deleted now")
        a.engine.delete(listOf(deleted.id))
        a.until("deleted and pinned") { a.stored(deleted.id) == null && a.stored(filled.last())?.pinned == true }

        val inventory = near(a).next("inv")
        assertEquals(listOf(filled[25]) + filled.take(19), ids(inventory, "clips"))
        assertEquals(listOf(deleted.id), ids(inventory, "dels"))
        assertNull(inventory["all"])
        // On a network it hears of the rest.
        val all = onNetwork(a).next("inv")
        assertEquals(28, ids(all, "clips").size)
        assertEquals(setOf(gone.id, deleted.id), ids(all, "dels").toSet())
        assertNotNull(all.str("all"))
    }

    @Test
    fun aCopyGoesWhenItIsSmallAndItsFormatsWhenAllOfItIs() {
        val a = device("Phone")
        val peer = near(a).connected()
        a.engine.announceImage()
        val text = a.copy("x".repeat(200_000))
        a.copy("x".repeat(200_001))
        val image = a.image(1, 200_000)
        a.image(2, 200_001)
        val html = "h".repeat(100_000)
        val rtf = B64u.encode(Random(3).nextBytes(74_990)) // 99,987 bytes on the way
        val (whole, bare) = listOf("thirteen char", "fourteen chars").map { assertNotNull(a.engine.sendText(it, html = html, rtf = rtf).clip) }
        val messages = peer.drain()
        assertTrue(messages.none { it.str("t") == "incoming" })
        val clips = clips(messages)
        assertEquals(listOf(text.id, image.id, whole.id, bare.id), clips.map { it.str("id") })
        assertEquals(html to rtf, clips[2].str("html") to clips[2].str("rtf"))
        assertTrue("html" !in clips[3] && "rtf" !in clips[3])
        assertEquals("fourteen chars", clips[3].str("text"))
        // It keeps them itself, for its own clipboard and for the next network.
        assertEquals(html, a.formats(bare.id).html)
        // Images come in pieces of 16 KiB.
        peer.awaitChunks(13)
        assertEquals((0..12).toList(), peer.indexes)
    }

    @Test
    fun whatIsPassedOnIsNotOlderThanAnHour() {
        val a = device("Phone")
        val phone = near(a).connected()
        val mac = onNetwork(a).connected()
        val copies = listOf(61 to false, 59 to false, 600 to false, 0 to true, 61 to true).map { (minutes, live) ->
            newId().also { mac.send(mac.text("$minutes minutes ago", it, age = minutes * 60_000L, live = live)) }
        }
        mac.drain()
        for (id in copies) assertNotNull(a.stored(id))
        assertEquals(listOf(copies[1], copies[3]), clips(phone.drain()).map { it.str("id") })
        // Not even when it asks for it. The next one comes when it says that the last one is there.
        phone.send(Msg.want(copies))
        assertEquals(copies[1], phone.next("clip").obj("clip")!!.str("id"))
        phone.next("ping")
        Thread.sleep(300)
        assertEquals(emptyList(), clips(phone.drain()))
        phone.send(Msg.PONG)
        assertEquals(copies[3], phone.next("clip").obj("clip")!!.str("id"))
        phone.next("ping")
        // What changes about an old one is small.
        a.engine.setPinned(copies[0], true)
        assertEquals(copies[0], phone.next("pin").arr("items")!!.objects().single().str("id"))
    }

    @Test
    fun filesTheWholeHistoryAndPicturesOfLinksWaitForANetwork() {
        val a = device("Phone")
        val link = a.copy("https://example.com/")
        a.engine.setLinkPicture(link.id, byteArrayOf(-1, -40, -1, -32) + Random(1).nextBytes(500))
        a.until("the picture") { a.stored(link.id)?.hasLinkPicture == true }
        val phone = near(a)
        val inventory = phone.next("inv")
        assertEquals(listOf(link.id), ids(inventory, "clips"))
        assertNull(inventory.arr("clips")!!.objects().single()["pic"])
        val (kept, cancelled) = List(2) { a.engine.queueFile("a file".byteInputStream(), "notes.txt", phone.id) }
        a.engine.cancelFile(cancelled)
        // Copied files are only for who can take them now.
        val file = File.createTempFile("nearclip-test-", ".txt").also { it.writeText("a file"); temps.add(it) }
        assertEquals(0, a.engine.offerCopiedFiles(listOf(file)).peers)
        phone.send(item("t" to "file_offer", "id" to newId(), "name" to "theirs.txt", "size" to 3, "sha" to "0".repeat(64)))
        phone.send(Msg.wantDays())
        phone.send(Msg.want(listOf(link.id), mark = 1))
        phone.send(buildJsonObject { put("t", "inv"); putJsonArray("clips") {}; putJsonArray("dels") {}; put("all", "0".repeat(16)) })
        assertFalse(a.engine.getWholeHistory())
        val clip = phone.next("clip")
        assertEquals(link.id, clip.obj("clip")!!.str("id"))
        phone.next("ping")
        phone.send(Msg.PONG)
        Thread.sleep(300)
        assertEquals(emptyList(), phone.drain())
        assertEquals(listOf(kept), a.engine.snapshot().fileTransfers.filter { !it.terminal }.map { it.id })
        assertTrue(a.engine.snapshot().fileTransfers.all { it.outgoing })
        // The next session on a network has all of it.
        val lan = onNetwork(a, phone.id)
        assertEquals(true, lan.next("inv").arr("clips")!!.objects().single().bool("pic"))
        val files = lan.drain().filter { it.str("t")!!.startsWith("file_") }
        assertEquals(setOf("file_offer" to kept, "file_status" to cancelled), files.map { it.str("t") to it.str("id") }.toSet())
    }

    @Test
    fun aNewCopyDoesNotWaitForAllOfTheHistory() {
        val (a, b) = apart()
        val images = List(6) { a.image(it, 100_000) }
        air.paceMs = 1
        a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        fun arrived() = images.count { b.stored(it.id) != null }
        b.until("the first image", 30_000) { arrived() > 0 }
        val text = a.copy("copied now")
        val image = a.image(9, 100_000)
        b.until("the new copy", 60_000) { b.stored(text.id) != null }
        assertTrue(arrived() in 1..3, "${arrived()} of the history were first")
        b.until("the new image", 60_000) { b.stored(image.id) != null }
        assertTrue(arrived() in 1..4, "${arrived()} of the history were first")
        b.until("all of them", 60_000) { arrived() == images.size }
    }

    @Test
    fun aLongTextHasMoreTimeAndANetworkThatChangesDoesNotEndIt() {
        val a = device("Phone") { it.copy(keepAliveMs = 60_000, idleTimeoutMs = 1_000, nearbyIdleTimeoutMs = 5_000) }
        val phone = near(a).connected()
        val mac = onNetwork(a).connected()
        // From here on the phone sends one long frame, and the Mac nothing at all.
        a.until("the Mac is gone", 4_000) { route(a, mac.id) == null }
        assertEquals(PeerRoute.NEARBY, route(a, phone.id))
        phone.drain()
        val again = onNetwork(a).connected()
        assertEquals(PeerRoute.LAN, route(a, again.id))
        a.engine.networkChanged(null, System.currentTimeMillis() + 60_000)
        a.until("the Mac is gone again") { route(a, again.id) == null }
        assertEquals(PeerRoute.NEARBY, route(a, phone.id))
        a.until("the phone is gone too") { route(a, phone.id) == null }
    }

    @Test
    fun nobodyPairsOverBluetooth() {
        val a = device("Phone")
        val port = a.engine.setNearby(9, "none") { _, _ -> }
        val ticket = assertNotNull(PairingUri.parse(a.engine.createTicket().uri))
        for (hello in listOf(
            Hello.pairCodeJoiner(newId(), P256.generate().publicX963, "Stranger", Platform.CLI), Hello.pairQr(newId(), P256.generate().publicX963, ByteArray(16)),
        )) {
            val conn = Conn(Socket("127.0.0.1", port))
            conn.setReadTimeout(5_000)
            conn.write(hello)
            assertEquals("bad_request", HelloFrame(conn.read()).code)
            conn.close()
        }
        assertNull(a.engine.snapshot().prompt)
        assertNotNull(a.engine.snapshot().ticket, "it is still for the one that scans ${ticket.name}")
    }

    // ---- the bridge ----

    @Test
    fun aRequestNeedsTheWordAndAMemberThatWasFound() {
        val (a, b) = apart()
        val bridge = a.bridge()
        b.bridge()
        fun ask(vararg pieces: String): Int = Socket("127.0.0.1", bridge.port).use { s ->
            s.tcpNoDelay = true
            for (piece in pieces) {
                s.getOutputStream().write(piece.toByteArray())
                Thread.sleep(30)
            }
            s.getInputStream().read()
        }
        val token = bridge.token
        for (request in listOf("NCBT1 wrong ${b.id}\n", "NCTN1 $token ${b.id}\n", "NCBT1 $token\n", "NCBT1 $token ${b.id} now\n", "\n", "x".repeat(200) + "x"))
            assertEquals(1, ask(request), request.take(60))
        assertEquals(2, ask("NCBT1 $token ${newId()}\n"))
        assertEquals(0, air.calls.size)
        assertEquals(0, ask("NCBT1 $token ", b.id, "\n"))
        // It has hung up without a word.
        a.until("over") { air.calls.size == 1 && air.open == 0 }
    }

    @Test
    fun aDeviceThatComesBackIsTakenAlsoWhenNobodyHasNoticedThatItWasGone() {
        val (a, b) = apart()
        val first = a.bridge()
        b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        // Out of reach, and there it starts again. The one that was called hears nothing of that.
        air.isOut = true
        first.close()
        a.restart()
        air.isOut = false
        a.bridge()
        assertEquals(PeerRoute.NEARBY, route(b, a.id))
        b.mark()
        a.engine.noteNearby(b.id)
        b.await<EngineEvent.PeerDown>("the last connection is over") { it is EngineEvent.PeerDown && it.id == a.id }
        areOn(PeerRoute.NEARBY, a, b)
        settle(a, b)
        assertEquals(1, air.open)
    }

    @Test
    fun whoHasNotHeardOfTheEndHearsOfItWithTheNextValue() {
        val (a, b) = apart()
        a.bridge()
        val bridge = b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        // The one that called has nothing more to say by itself, or it would hear of the end with that.
        settle(a, b)
        a.mark()
        bridge.left(a.id)
        b.await<EngineEvent.PeerDown>("over for the one that was called") { it is EngineEvent.PeerDown && it.id == a.id }
        assertEquals(PeerRoute.NEARBY to 1, route(a, b.id) to air.open)
        val text = a.copy("into nothing")
        a.await<EngineEvent.PeerDown>("over for the one that called") { it is EngineEvent.PeerDown && it.id == b.id }
        // It is there with the next connection.
        b.until("the text", 30_000) { b.stored(text.id) != null }
    }

    @Test
    fun turnedOffNothingIsLeftOfIt() {
        val (a, b) = apart()
        a.bridge()
        val bridge = b.bridge()
        a.engine.noteNearby(b.id)
        areOn(PeerRoute.NEARBY, a, b)
        bridge.close()
        areOn(null, a, b)
        a.until("it has said goodbye") { air.open == 0 }
        // Who calls all the same gets no answer.
        a.engine.noteNearby(b.id)
        a.until("called again", 30_000) { air.calls.size > 1 }
        a.until("nobody answers") { air.open == 0 }
        assertNull(route(a, b.id))
        // It can be turned on again, and goes with the engine.
        b.bridge()
        b.engine.noteNearby(a.id)
        areOn(PeerRoute.NEARBY, a, b)
        b.stop()
        a.until("gone") { route(a, b.id) == null && air.open == 0 }
    }
}
