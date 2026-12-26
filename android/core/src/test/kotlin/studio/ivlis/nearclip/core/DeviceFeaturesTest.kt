package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.addJsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.engine.Battery
import studio.ivlis.nearclip.core.engine.DiscoveredService
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.MemberCheck
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.OpenResult
import studio.ivlis.nearclip.core.engine.OpenUrl
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.ImageText
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import java.io.ByteArrayOutputStream
import java.util.concurrent.CompletableFuture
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

/** PROTOCOL §13, and what keeps a connection alive (§3), between in-process engines over 127.0.0.1, with fake clocks where time matters. */
class DeviceFeaturesTest : EngineTest() {
    private val link = "https://example.com/article?id=1#part"

    private fun Node.open(url: String, on: String): CompletableFuture<OpenResult> =
        CompletableFuture<OpenResult>().also { f -> engine.openLink(url, on) { f.complete(it) } }

    private fun CompletableFuture<OpenResult>.result() = get(10, TimeUnit.SECONDS)

    private fun Node.requests() = events.filterIsInstance<EngineEvent.OpenRequest>()

    private fun request(url: Any?, id: String = newId(), age: Any? = 0) = buildJsonObject {
        put("t", "open")
        put("id", id)
        put("url", url as? JsonPrimitive ?: JsonPrimitive(url as String?))
        put("ageMs", age as? JsonPrimitive ?: JsonPrimitive(age as Number?))
    }

    private fun RawPeer.ask(message: JsonObject): String? {
        send(message)
        return next("open_result").also { assertEquals(message.str("id"), it.str("id")) }.str("result")
    }

    // ---- links (§13.2) ----

    @Test
    fun aLinkOpensOnTheOtherDevice() {
        val a = Node("Asking Mac")
        val b = Node("Asked phone")
        assertFalse(a.engine.supportsOpen(b.id))
        assertEquals(OpenResult.FAILED, a.open(link, b.id).result(), "not connected")
        pairQr(a, b)
        assertTrue(a.engine.supportsOpen(b.id))
        a.until("shown as a target") { a.engine.snapshot().openPeers == setOf(b.id) }

        val answer = a.open(link, b.id)
        val request = b.await<EngineEvent.OpenRequest>("request") { it is EngineEvent.OpenRequest }
        assertEquals(link, request.url)
        assertEquals(a.id, request.from)
        assertFalse(answer.isDone, "the app has not answered yet")
        b.engine.answerOpen(request.id, OpenResult.TAP)
        assertEquals(OpenResult.TAP, answer.result())
        b.engine.answerOpen(request.id, OpenResult.OPENED) // only the first answer counts
        assertTrue((a.history() + b.history()).isEmpty(), "a link is not a clip")

        a.engine.setPolicy(b.id, SyncPolicy(send = false))
        assertEquals(OpenResult.FAILED, a.open(link, b.id).result())
        assertEquals(emptySet(), a.engine.snapshot().openPeers)
        assertEquals(1, b.requests().size)
    }

    @Test
    fun onlyLinksAndCallsAreValid() {
        for (url in listOf("https://a", "HTTP://Example.com/ü?q=1", "https://user:pw@[::1]:8080/", "https://example.com:443", "https://예시.kr/길")) assertTrue(OpenUrl.isLink(url), url)
        for (url in listOf(
            "", "https://", "https:///path", "https://?q", "https://:80/", "https://user@/", "https://[]/", "https://\\evil", "http:/a", "ftp://a", "file:///etc/passwd",
            "javascript:alert(1)", "nearclip://pair?v=1", "intent://a#Intent;end", " https://a", "https://a b", "https://a\n", "https://a\u0000", "https://a\u00A0b",
            "https://a\u0085", "https://" + "a".repeat(8_185), "https://" + "가".repeat(2_800),
        )) assertFalse(OpenUrl.isLink(url), url.take(40))
        assertTrue(OpenUrl.isLink("https://" + "a".repeat(8_184)))
        for (url in listOf("tel:119", "tel:+82105550123", "TEL:*21*0105550123#", "tel:" + "1".repeat(20))) assertTrue(OpenUrl.isCall(url), url)
        for (url in listOf("tel:", "tel:12", "tel:" + "1".repeat(21), "tel:1;2,3", "tel://119", "tel:010-5550", "tel:119\n")) assertFalse(OpenUrl.isCall(url), url)
    }

    @Test
    fun invalidAndUnwantedLinksAreRefusedWithoutAskingTheApp() {
        val a = Node("Asked PC")
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        for (bad in listOf(
            request("file:///etc/passwd"), request("https://"), request("tel:119"), request(null), request(JsonPrimitive(7)),
            request(link, age = 60_001), request(link, age = 9e30),
        )) assertEquals("refused", peer.ask(bad), bad.toString())
        a.engine.setOpensLinks(false)
        assertEquals("refused", peer.ask(request(link)))
        a.engine.setOpensLinks(true)
        a.engine.setPolicy(peer.id, SyncPolicy(receive = false))
        assertEquals("refused", peer.ask(request(link)))
        a.engine.setPolicy(peer.id, SyncPolicy())
        peer.send(request(link, id = "not an id"))
        assertTrue(peer.drain().none { it.str("t") == "open_result" }, "there is no request to answer")
        assertEquals(emptyList(), a.requests())

        // The limit counts every request of the last minute, and only this device's.
        assertNull(peer.drain().firstOrNull { it.str("t") == "open_result" })
        peer.send(request(link))
        a.until("tenth request") { a.requests().size == 1 }
        assertEquals("refused", peer.ask(request(link)))
        val other = RawPeer(a, Msg.FEATURES)
        other.next("inv")
        other.send(request(link, age = null))
        a.until("another device") { a.requests().size == 2 }

        // Without open1 there are no requests, in either direction.
        val old = RawPeer(a, Msg.FEATURES - "open1")
        old.next("inv")
        old.send(request(link))
        assertTrue(old.drain().none { it.str("t") == "open_result" })
        assertFalse(a.engine.supportsOpen(old.id))
        assertEquals(OpenResult.FAILED, a.open(link, old.id).result())
        assertTrue(old.drain().none { it.str("t") == "open" })
    }

    @Test
    fun phonesTakeCallsAndTheLimitEndsAfterAMinute() {
        var skew = 0L
        val a = Node("Asked phone", clock = { System.currentTimeMillis() + skew }, tune = { it.copy(platform = Platform.ANDROID) })
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        repeat(10) { peer.send(request("tel:+82105550${100 + it}")) }
        a.until("ten calls") { a.requests().size == 10 }
        assertEquals("refused", peer.ask(request("tel:119")))
        skew = 60_000
        peer.send(request("tel:119"))
        a.until("asked again a minute later") { a.requests().size == 11 }
    }

    @Test
    fun aRepeatedRequestGetsTheSameAnswer() {
        var skew = 0L
        val a = Node("Asked tablet", clock = { System.currentTimeMillis() + skew })
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        val message = request(link)
        peer.send(message)
        a.until("request") { a.requests().size == 1 }
        peer.send(message)
        assertTrue(peer.drain().none { it.str("t") == "open_result" }, "no answer yet")
        a.engine.answerOpen(a.requests().single().id, OpenResult.OPENED)
        assertEquals("opened", peer.next("open_result").str("result"))
        assertEquals("opened", peer.ask(message))
        assertEquals(1, a.requests().size, "opened twice")
        skew = 10 * 60_000L + 1
        peer.send(message)
        a.until("forgotten after ten minutes") { a.requests().size == 2 }
    }

    @Test
    fun anUnansweredLinkFails() {
        val a = Node("Asking phone", tune = { it.copy(openTimeoutMs = 400) })
        val b = Node("Silent Mac")
        pairQr(a, b)
        val started = System.nanoTime()
        assertEquals(OpenResult.FAILED, a.open(link, b.id).result())
        assertTrue((System.nanoTime() - started) / 1_000_000 >= 400)
        b.engine.answerOpen(b.requests().single().id, OpenResult.OPENED) // too late, and ignored

        val c = Node("Asking Mac")
        val answers = RawPeer(c, Msg.FEATURES)
        val other = RawPeer(c, Msg.FEATURES)
        answers.next("inv"); other.next("inv")
        fun reply(id: String?, result: String) = buildJsonObject { put("t", "open_result"); put("id", id); put("result", result) }
        val first = c.open(link, answers.id)
        val id = answers.next("open").str("id")
        other.send(reply(id, "opened"))
        other.drain()
        assertFalse(first.isDone, "another device answered")
        answers.send(reply(id, "exploded"))
        assertEquals(OpenResult.FAILED, first.result(), "an unknown result")
        val second = c.open(link, answers.id)
        answers.next("open")
        answers.close()
        assertEquals(OpenResult.FAILED, second.result(), "the session closed")
    }

    // ---- battery (§13.3) ----

    @Test
    fun batteryIsToldWhenItChangesEnoughAndAtMostOnceAMinute() {
        var skew = 0L
        val a = Node("Phone", clock = { System.currentTimeMillis() + skew })
        fun JsonObject.level() = int("battery") to bool("charging")
        assertTrue(RawPeer(a, Msg.FEATURES).drain().none { it.str("t") == "status" }, "no battery, no status")
        a.engine.setBattery(82, charging = false)
        val peer = RawPeer(a, Msg.FEATURES)
        assertEquals(82 to false, peer.next("status").level())
        a.engine.setBattery(78, charging = false)
        skew += 61_000
        Thread.sleep(500) // a few ticks
        assertTrue(peer.drain().none { it.str("t") == "status" }, "4 % is not worth a message")

        a.engine.setBattery(77, charging = false)
        assertEquals(77 to false, peer.next("status").level())
        a.engine.setBattery(60, charging = false)
        a.engine.setBattery(61, charging = true)
        Thread.sleep(500)
        assertTrue(peer.drain().none { it.str("t") == "status" }, "within the minute")
        skew += 60_000
        assertEquals(61 to true, peer.next("status").level(), "sent when the minute is over")
        a.engine.setBattery(12, charging = true)
        a.engine.setBattery(61, charging = true)
        a.engine.snapshot() // both have been looked at before the clock moves on
        skew += 60_000
        Thread.sleep(500)
        assertTrue(peer.drain().none { it.str("t") == "status" }, "back to what was sent")
        assertTrue(RawPeer(a, Msg.FEATURES - "status1").drain().none { it.str("t") == "status" })
        a.engine.setBattery(140)
        assertTrue(RawPeer(a, Msg.FEATURES).drain().none { it.str("t") == "status" }, "not a level")
    }

    @Test
    fun batteryOfAMemberIsKnownWhileItIsConnected() {
        val a = Node("Watching Mac")
        val b = Node("Watched phone")
        b.engine.setBattery(35, charging = true)
        pairQr(a, b)
        a.await<EngineEvent.PeerStatus>("level") { it == EngineEvent.PeerStatus(b.id, Battery(35, true)) }
        assertEquals(mapOf(b.id to Battery(35, true)), a.engine.snapshot().batteries)

        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        for (level in listOf(JsonPrimitive(-1), JsonPrimitive(101), JsonPrimitive("50"), JsonPrimitive(true), JsonPrimitive(null as String?))) {
            peer.send(buildJsonObject { put("t", "status"); put("battery", level); put("charging", true) })
        }
        peer.drain()
        assertNull(a.engine.snapshot().batteries[peer.id])
        peer.send(buildJsonObject { put("t", "status"); put("battery", 0) })
        a.until("0 %") { a.engine.snapshot().batteries[peer.id] == Battery(0, false) }

        b.stop()
        a.await<EngineEvent.PeerStatus>("gone") { it == EngineEvent.PeerStatus(b.id, null) }
        assertFalse(b.id in a.engine.snapshot().batteries)
    }

    // ---- text in images (§13.4) ----

    private fun Node.image(seed: Int): Clip = assertNotNull(engine.sendImage(Random(seed).nextBytes(3_000), "image/png").clip)

    private fun Node.textOf(id: String): String? = stored(id)?.imageText

    @Test
    fun imageTextIsNormalized() {
        assertEquals("a\nb\nc\n", ImageText.normalize("a\r\nb\rc\n"))
        assertEquals("가".repeat(2_730), ImageText.normalize("가".repeat(5_000)))
        assertEquals("x" + "😀".repeat(2_047), ImageText.normalize("x" + "😀".repeat(3_000)), "never half a character")
        assertEquals("x".repeat(8_192), ImageText.normalize("x".repeat(8_192)))
        assertEquals("", ImageText.normalize("Card\n4242 4242 4242 4242\nJunseo"))
        assertEquals("", ImageText.normalize("4242 4242 4242 4242\n" + "text\n".repeat(4_000)))
        assertEquals("", ImageText.normalize(""))
    }

    @Test
    fun imageTextIsStoredSharedAndForwarded() {
        val a = Node("Reading Mac")
        val b = Node("Hub")
        val c = Node("Phone")
        pairQr(b, a)
        pairQr(b, c)
        val first = a.image(1)
        // Every device orders by its own clock, so what was copied within the same few milliseconds can swap places on the way.
        Thread.sleep(50)
        val second = a.image(2)
        c.until("images") { c.stored(first.id) != null && c.stored(second.id) != null }
        assertEquals(listOf(second.id, first.id), c.engine.imagesWithoutText(30).map { it.id }, "newest first")
        assertEquals(listOf(second.id), c.engine.imagesWithoutText(1).map { it.id })

        a.engine.storeImageText("Invoice 113\r\nTotal 42,000", first.id)
        val stored = c.await<EngineEvent.ImageTextStored>("result through the hub") { it is EngineEvent.ImageTextStored && it.id == first.id }
        assertEquals("Invoice 113\nTotal 42,000", stored.text)
        assertEquals(1, a.events.count { it is EngineEvent.ImageTextStored }, "announced once")
        assertEquals(listOf(second.id), c.engine.imagesWithoutText(30).map { it.id })
        c.engine.storeImageText("a different reading", first.id)
        a.engine.storeImageText("4111 1111 1111 1111", second.id)
        c.until("sensitive result is empty") { c.textOf(second.id) == "" }
        for (n in listOf(a, b, c)) assertEquals("Invoice 113\nTotal 42,000", n.textOf(first.id), "the first result stays")

        val text = assertNotNull(a.engine.sendText("not an image").clip)
        a.engine.storeImageText("x", text.id)
        a.engine.storeImageText("x", newId())
        assertNull(a.textOf(text.id))
        c.restart()
        assertEquals("Invoice 113\nTotal 42,000", c.textOf(first.id), "kept with the history")
        assertEquals("", c.textOf(second.id))

        // Another device may read more languages: a text takes the place of an empty result, and not the other way round.
        a.engine.storeImageText("搭乗券", second.id)
        c.until("a text instead of nothing") { b.textOf(second.id) == "搭乗券" && c.textOf(second.id) == "搭乗券" }
        c.engine.storeImageText("", second.id)
        c.engine.storeImageText("another", second.id)
        for (n in listOf(a, b, c)) assertEquals("搭乗券", n.textOf(second.id))
    }

    @Test
    fun imageTextFollowsTheImageAndTheInventory() {
        val a = Node("Mac")
        val read = a.image(3)
        val unread = a.image(4)
        a.engine.storeImageText("hello", read.id)
        val peer = RawPeer(a, Msg.FEATURES)
        val entries = assertNotNull(peer.next("inv").arr("clips")).objects().associateBy { it.str("id") }
        assertEquals(true, entries[read.id]?.bool("txt"))
        assertNull(entries[unread.id]?.bool("txt"))

        // After the last chunk, when the peer has the image.
        peer.send(Msg.want(listOf(read.id)))
        val sent = peer.next("imgtext")
        assertEquals(1, peer.chunks, "the result came before the image")
        assertEquals(listOf(read.id to "hello"), assertNotNull(sent.arr("items")).objects().map { it.str("id") to it.str("text") })

        // For the images a peer lists without a result.
        fun listed(id: String, txt: Boolean) = buildJsonObject {
            put("t", "inv")
            putJsonArray("clips") { addJsonObject { put("id", id); put("ts", 1); if (txt) put("txt", true) } }
            putJsonArray("dels") {}
        }
        peer.send(listed(read.id, txt = false))
        assertEquals(listOf(read.id), ids(peer.next("imgtext"), "items"))
        peer.send(listed(read.id, txt = true))
        peer.send(listed(unread.id, txt = false))
        assertTrue(peer.drain().none { it.str("t") == "imgtext" })

        // A peer without the feature sees nothing of it.
        val old = RawPeer(a, Msg.FEATURES - Msg.IMAGE_TEXT)
        assertNull(assertNotNull(old.next("inv").arr("clips")).objects().first { it.str("id") == read.id }.bool("txt"))
        old.send(Msg.want(listOf(read.id)))
        a.engine.storeImageText("later", unread.id)
        assertEquals(listOf(unread.id), ids(peer.next("imgtext"), "items"))
        assertTrue(old.drain().none { it.str("t") == "imgtext" })
    }

    @Test
    fun imageTextFromAPeerIsChecked() {
        val a = Node("Careful Mac")
        val images = (10..12).map { a.image(it) }
        val peer = RawPeer(a, Msg.FEATURES)
        peer.next("inv")
        fun message(vararg items: Pair<String, JsonPrimitive>) = buildJsonObject {
            put("t", "imgtext")
            putJsonArray("items") { for ((id, text) in items) addJsonObject { put("id", id); put("text", text) } }
        }
        peer.send(message(images[0].id to JsonPrimitive("x".repeat(8_193)), images[1].id to JsonPrimitive(5), "nonsense" to JsonPrimitive("x")))
        peer.send(buildJsonObject { put("t", "imgtext"); put("items", "x") })
        peer.send(message(*(1..50).map { newId() to JsonPrimitive("x") }.toTypedArray(), images[2].id to JsonPrimitive("the 51st")))
        peer.drain()
        assertEquals(3, a.engine.imagesWithoutText(30).size)
        peer.send(message(images[0].id to JsonPrimitive("Key\r\n4242 4242 4242 4242"), images[1].id to JsonPrimitive("fine")))
        a.until("stored") { a.textOf(images[1].id) == "fine" }
        assertEquals("", a.textOf(images[0].id), "sensitive text is dropped here as well")
        val old = RawPeer(a, Msg.FEATURES - Msg.IMAGE_TEXT)
        old.next("inv")
        old.send(message(images[2].id to JsonPrimitive("not offered")))
        old.drain()
        assertNull(a.textOf(images[2].id))
    }

    @Test
    fun turningImageSearchOffForgetsAndIgnoresResults() {
        val a = Node("Phone")
        val b = Node("Mac")
        pairQr(a, b)
        val image = b.image(5)
        a.until("image") { a.stored(image.id) != null }
        b.engine.storeImageText("before", image.id)
        a.until("result") { a.textOf(image.id) == "before" }
        a.engine.setReadsImageText(false)
        assertNull(a.textOf(image.id))
        assertEquals(emptyList(), a.engine.imagesWithoutText(30))
        val later = b.image(6)
        a.until("second image") { a.stored(later.id) != null }
        b.engine.storeImageText("while off", later.id)
        a.engine.storeImageText("read here", later.id)
        b.engine.sendText("after the result")
        a.clip("after the result")
        assertNull(a.textOf(later.id))
        assertEquals("before", b.textOf(image.id), "the other device keeps its own")

        val features = { n: Node -> assertNotNull(RawPeer(n, Msg.FEATURES).next("welcome").arr("features")).map { (it as JsonPrimitive).content } }
        assertFalse(Msg.IMAGE_TEXT in features(a))
        a.engine.setReadsImageText(true)
        assertEquals(Msg.FEATURES, features(a))
        a.restart()
        assertNull(a.textOf(image.id), "deleted for good")
    }

    // ---- photos without their location (§13.5) ----

    @Test
    fun photosLoseTheirLocationBeforeTheHash() {
        val a = Node("Photographer")
        val b = Node("Viewer")
        pairQr(a, b)
        val photo = ImageLocationTest.case("jpeg exif little endian")
        val sent = assertNotNull(a.engine.sendImage(photo.input, "image/jpeg").clip)
        assertEquals(photo.sha to photo.output.size.toLong(), sent.sha to sent.size)
        assertContentEquals(photo.output, a.engine.blobFile(sent).readBytes(), "the location stayed on this device")
        val got = b.await<EngineEvent.ClipAdded>("photo") { it is EngineEvent.ClipAdded && it.clip.id == sent.id }.clip
        assertContentEquals(photo.output, b.engine.blobFile(got).readBytes())

        // An image that is too large for a clip is treated the same way; other files are not touched.
        fun received(image: Boolean): ByteArray {
            val id = a.engine.queueFile(photo.input.inputStream(), "Photo.jpg", b.id, image)
            b.until("file") { b.engine.snapshot().fileTransfers.any { it.id == id && it.status == "completed" } }
            return ByteArrayOutputStream().also { b.engine.exportReceivedFile(id, it) }.toByteArray()
        }
        assertContentEquals(photo.output, received(image = true))
        assertContentEquals(photo.input, received(image = false))
        assertEquals(0, a.dir.resolve("tmp").listFiles().orEmpty().count { it.name.startsWith("rx-") }, "no copy is left behind")

        a.engine.setRemovesPhotoLocation(false)
        assertEquals(Hex.encode(Crypto.sha256(photo.input)), a.engine.sendImage(photo.input, "image/jpeg").clip?.sha)
        assertContentEquals(photo.input, received(image = true))
    }

    // ---- keep-alive (§3) ----

    @Test
    fun whenOneDevicePingsTheOthersAreAsked() {
        // It says nothing by itself, like a phone that sleeps.
        val a = Node("Sleeping phone", tune = { it.copy(keepAliveMs = 3_000, tickMs = 600_000) })
        val (first, second) = List(2) { RawPeer(a, Msg.FEATURES).connected() }
        Thread.sleep(1_100)
        first.send(Msg.PING)
        first.next("pong")
        second.next("ping")
        second.send(Msg.PONG)
        // Now both have just been heard of.
        assertEquals(emptyList(), second.drain())
        assertEquals(emptyList(), first.drain())
    }

    // ---- connection check (§13.6) ----

    private fun Node.check(): Map<String, MemberCheck> {
        val f = CompletableFuture<List<MemberCheck>>()
        engine.checkConnections { f.complete(it) }
        return f.get(10, TimeUnit.SECONDS).associateBy { it.id }
    }

    @Test
    fun aCheckReconnectsAndExplainsWhatIsMissing() {
        val a = Node("Checking Mac", tune = { it.copy(checkTimeoutMs = 1_500, dialIntervalMs = 60_000, maxBackoffMs = 600_000) })
        assertEquals(emptyMap(), a.check(), "nobody to check")
        val b = Node("Phone", tune = { it.copy(dialIntervalMs = 600_000) })
        val c = Node("Tablet", tune = { it.copy(dialIntervalMs = 600_000) })
        pairQr(a, b)
        pairQr(a, c)
        val started = System.nanoTime()
        assertEquals(mapOf(b.id to MemberCheck(b.id, MemberCheck.State.CONNECTED, PeerRoute.LAN), c.id to MemberCheck(c.id, MemberCheck.State.CONNECTED, PeerRoute.LAN)), a.check())
        assertTrue((System.nanoTime() - started) / 1_000_000 < 1_000, "all are connected: no need to wait")

        c.stop()
        a.until("tablet offline") { c.id !in a.engine.snapshot().online }
        assertEquals(MemberCheck.State.MISSING, a.check()[c.id]?.state)
        assertEquals(MemberCheck.State.CONNECTED, a.check()[b.id]?.state)
        // Discovery sees it in this group, but nothing answers there.
        a.engine.onServiceDiscovered(DiscoveredService(c.id, "Tablet", Platform.CLI, a.engine.snapshot().groupTag, false, listOf(Endpoint("127.0.0.1", 9))))
        assertEquals(MemberCheck.State.BLOCKED, a.check()[c.id]?.state)
        a.engine.onServiceLost(c.id)

        // It comes back at the same address while this device waits an hour before dialing again: the check dials at once.
        val port = c.engine.port
        val back = Node("Tablet", dir = c.dir, tune = { it.copy(port = port, dialIntervalMs = 600_000) })
        assertEquals(MemberCheck.State.CONNECTED, a.check()[back.id]?.state)

        // It misses a key rotation and is given the new key, because this device knows how to recognize it (§16.2).
        back.stop()
        a.until("tablet offline again") { back.id !in a.engine.snapshot().online }
        a.engine.removeMember(b.id)
        assertEquals(mapOf(c.id to MemberCheck.State.WAITING), a.check().mapValues { it.value.state })
        val behind = Node("Tablet", dir = c.dir, tune = { it.copy(port = port, dialIntervalMs = 600_000) })
        assertEquals(mapOf(behind.id to MemberCheck.State.CONNECTED), a.check().mapValues { it.value.state })

        // One that has never said who it is answers with another group.
        behind.stop()
        a.until("tablet offline once more") { behind.id !in a.engine.snapshot().online }
        val d = Node("Another phone")
        pairQr(a, d)
        a.engine.removeMember(d.id)
        a.forgetKeyOf(behind.id)
        val old = Node("Tablet", dir = c.dir, tune = { it.copy(port = port, dialIntervalMs = 600_000) })
        assertEquals(mapOf(old.id to MemberCheck.State.PAIRING), a.check().mapValues { it.value.state })

        a.engine.setPaused(true)
        assertNotEquals(MemberCheck.State.CONNECTED, a.check()[old.id]?.state, "answers at once while paused")
    }

    // ---- placeholders (§13.7) ----

    @Test
    fun theNewestTextIsAnOrdinaryOne() {
        val a = Node("Writer")
        assertNull(a.engine.newestText())
        a.engine.sendText("older")
        a.engine.sendText("the newest text")
        a.engine.saveSnippet("Dear {clipboard}")
        a.engine.sendText("482915", otp = true)
        a.engine.sendText("4242 4242 4242 4242", detectSensitive = true)
        a.image(7)
        assertEquals("the newest text", a.engine.newestText())
        a.engine.leaveGroup()
        assertNull(a.engine.newestText(), "another group's history does not count")
    }
}
