package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.P256
import studio.ivlis.nearclip.core.crypto.concat
import studio.ivlis.nearclip.core.crypto.readU32
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.engine.Conn
import studio.ivlis.nearclip.core.engine.EngineConfig
import studio.ivlis.nearclip.core.engine.EngineEvent
import studio.ivlis.nearclip.core.engine.Msg
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.PairPromptInfo
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Group
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Hello
import studio.ivlis.nearclip.core.proto.HelloFrame
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.SecureChannel
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.FileStore
import java.io.File
import java.net.Socket
import java.nio.file.Files
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlin.test.fail

/** In-process engines over 127.0.0.1 (real sockets, real crypto, real file stores) for the tests that extend this class. */
abstract class EngineTest {
    private val nodes = ArrayList<Node>()
    private val raws = ArrayList<RawPeer>()
    /** Files and directories a test made; deleted after it. */
    protected val temps = ArrayList<File>()

    inner class Node(
        val name: String,
        val dir: File = Files.createTempDirectory("nearclip-test-").toFile(),
        private val clock: () -> Long = System::currentTimeMillis,
        private val tune: (EngineConfig) -> EngineConfig = { it },
    ) {
        val events = CopyOnWriteArrayList<EngineEvent>()
        @Volatile var cursor = 0
        lateinit var engine: NearclipEngine

        init {
            nodes.add(this)
            start()
        }

        fun start() {
            events.clear()
            cursor = 0
            engine = NearclipEngine(
                FileStore(dir),
                tune(
                    EngineConfig(
                        platform = Platform.CLI, defaultName = name, port = 0, tickMs = 200, dialIntervalMs = 500,
                        localAddresses = { listOf("127.0.0.1") }, repairGraceMs = 0,
                    ),
                ),
                clock,
            )
            engine.listener = { events.add(it) }
            engine.start()
            await<EngineEvent.Ready>("ready") { it is EngineEvent.Ready }
        }

        fun stop() = engine.shutdown()

        fun restart() {
            engine.shutdown()
            start()
        }

        val id: String get() = engine.deviceId
        val endpoint: Endpoint get() = Endpoint("127.0.0.1", engine.port)

        fun mark() { cursor = events.size }

        fun history(): List<Clip> = engine.snapshot().history

        fun stored(id: String): Clip? = history().firstOrNull { it.id == id }

        fun <T : EngineEvent> await(what: String, timeoutMs: Long = 15_000, pred: (EngineEvent) -> Boolean): T {
            val deadline = System.currentTimeMillis() + timeoutMs
            while (System.currentTimeMillis() < deadline) {
                for (i in cursor until events.size) {
                    val e = events[i]
                    if (pred(e)) {
                        @Suppress("UNCHECKED_CAST")
                        return e as T
                    }
                }
                Thread.sleep(20)
            }
            fail("${name}: no '${what}' within ${timeoutMs} ms; events: ${events.filter { it !is EngineEvent.Log }.takeLast(12)}; log: ${events.filterIsInstance<EngineEvent.Log>().takeLast(8)}")
        }

        fun clip(text: String): EngineEvent.ClipAdded = await("clip '${text}'") {
            it is EngineEvent.ClipAdded && !it.local && it.clip.text == text
        }

        fun until(what: String, timeoutMs: Long = 15_000, check: () -> Boolean) {
            val deadline = System.currentTimeMillis() + timeoutMs
            while (System.currentTimeMillis() < deadline) {
                if (check()) return
                Thread.sleep(25)
            }
            fail("${name}: ${what} not reached within ${timeoutMs} ms; log: ${events.filterIsInstance<EngineEvent.Log>().takeLast(8)}")
        }
    }

    @AfterTest
    fun tearDown() {
        raws.forEach { it.close() }
        for (n in nodes) runCatching { n.engine.shutdown() }
        for (n in nodes) n.dir.deleteRecursively()
        temps.forEach { it.deleteRecursively() }
    }

    protected fun pairQr(inviter: Node, joiner: Node) {
        inviter.mark(); joiner.mark()
        val ticket = inviter.engine.createTicket()
        joiner.engine.joinWithUri(PairingUri.parse(ticket.uri)!!)
        joiner.await<EngineEvent.PeerUp>("peer_up") { it is EngineEvent.PeerUp && it.record.id == inviter.id }
        inviter.await<EngineEvent.PeerUp>("peer_up") { it is EngineEvent.PeerUp && it.record.id == joiner.id }
    }

    /** [a] starts by code; returns the prompt [b] shows. */
    protected fun offer(a: Node, b: Node): PairPromptInfo {
        a.mark(); b.mark()
        a.engine.pairWithCode(listOf(b.endpoint))
        return b.await<EngineEvent.PairPrompt>("prompt") { it is EngineEvent.PairPrompt }.prompt
    }

    /** What [a] shows once [b] agreed. */
    protected fun confirmation(a: Node): EngineEvent.PairSas =
        a.await("confirmation") { it is EngineEvent.PairSas && it.confirmOffer }

    /** [a]'s group stays, and [b] moves with its group. */
    protected fun merge(a: Node, b: Node): PairPromptInfo {
        val prompt = offer(a, b)
        assertTrue(prompt.merge)
        b.engine.answerPairPrompt(true)
        val sas = confirmation(a)
        assertTrue(sas.merge)
        assertEquals(prompt.sas, sas.sas)
        a.engine.confirmOffer(sas.sas)
        for ((node, peer) in listOf(a to b, b to a)) node.await<EngineEvent.Paired>("paired") { it is EngineEvent.Paired && it.peerId == peer.id }
        return prompt
    }

    /**
     * A member that speaks the protocol itself (PROTOCOL §4.1, §6) with the group key from [node]'s state, so a test sees
     * exactly what the engine sends and can send what another implementation would. Its welcome advertises [features] and says
     * that it is version [app].
     */
    protected inner class RawPeer(node: Node, features: List<String>, app: String? = null, val id: String = newId()) {
        private val conn = Conn(Socket("127.0.0.1", node.engine.port))
        private val channel: SecureChannel
        /** The indexes of the image chunks seen so far. */
        val indexes = ArrayList<Int>()
        val chunks: Int get() = indexes.size

        init {
            raws.add(this)
            val st = assertNotNull(Persistence.loadState(FileStore(node.dir, cleanTemps = false, migrateBlobs = false)))
            val group = Group(st.groupId, assertNotNull(st.groupKey), st.joinedAt)
            conn.setReadTimeout(15_000)
            val eph = P256.generate()
            val hello = Hello.member(id, group.tag, eph.publicX963, Crypto.random(16))
            conn.write(hello)
            val reply = HelloFrame(conn.read())
            val z = P256.ecdh(eph.private, assertNotNull(reply.ephemeral))
            channel = SecureChannel.fromOkm(Crypto.hkdf(z, group.authKey, concat("nearclip-session".utf8, Crypto.sha256(hello, reply.raw)), 64), isClient = true)
            val now = System.currentTimeMillis()
            send(buildJsonObject {
                put("t", "welcome")
                putJsonArray("features") { features.forEach { add(it) } }
                put("device", MemberRecord(id, "Raw peer", Platform.CLI, app = app, addedAt = now, updatedAt = now).toJson())
                putJsonArray("members") {}
                putJsonArray("addrs") {}
            })
        }

        fun send(obj: JsonObject) = conn.write(channel.seal(Plain.json(obj)))

        fun sendChunk(id: String, index: Int, data: ByteArray) = conn.write(channel.seal(Plain.chunk(id, index, data)))

        /** The next message, or null when something else came, such as a chunk. */
        fun readNext(): JsonObject? = read()

        private fun read(): JsonObject? {
            val plain = channel.open(conn.read())
            if (plain.isNotEmpty() && plain[0] == Plain.TYPE_CHUNK) indexes.add(readU32(plain, 37).toInt())
            return if (plain.isNotEmpty() && plain[0] == Plain.TYPE_JSON) Wire.parseObject(plain, 1) else null
        }

        /** Reads until [count] image chunks have come. */
        fun awaitChunks(count: Int) {
            while (chunks < count) read()
        }

        /** The next message of type [t]; other messages are skipped. */
        fun next(t: String): JsonObject {
            val deadline = System.currentTimeMillis() + 15_000
            while (System.currentTimeMillis() < deadline) read()?.takeIf { it.str("t") == t }?.let { return it }
            fail("raw peer: no '${t}' within 15 s")
        }

        /** Everything the engine has sent by now: it answers a ping after what it sent before. */
        fun drain(): List<JsonObject> {
            send(Msg.PING)
            return generateSequence { read() ?: JsonObject(emptyMap()) }.takeWhile { it.str("t") != "pong" }.toList()
        }

        fun close() = conn.close()
    }

    protected fun ids(obj: JsonObject, key: String): List<String> = obj.arr(key)?.objects()?.mapNotNull { it.str("id") }.orEmpty()

    // ---- messages made by hand ----

    protected fun jsonOf(value: Any?): JsonElement = when (value) {
        null -> JsonNull
        is JsonElement -> value
        is Number -> JsonPrimitive(value)
        is Boolean -> JsonPrimitive(value)
        else -> JsonPrimitive(value.toString())
    }

    protected fun item(vararg fields: Pair<String, Any?>) = JsonObject(fields.associate { (k, v) -> k to jsonOf(v) })

    protected fun message(type: String, items: List<JsonObject>) = buildJsonObject {
        put("t", type)
        putJsonArray("items") { items.forEach { add(it) } }
    }

    protected fun inventory(vararg entries: JsonObject) = buildJsonObject {
        put("t", "inv")
        putJsonArray("clips") { entries.forEach { add(it) } }
        putJsonArray("dels") {}
    }

    /** A text clip as this peer would send it. */
    protected fun RawPeer.text(text: String, id: String = newId(), age: Long = 0, live: Boolean = true, more: JsonObjectBuilder.() -> Unit = {}) = buildJsonObject {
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

    protected fun RawPeer.connected(): RawPeer = also { next("inv") }

    protected fun Node.copy(text: String): Clip = assertNotNull(engine.sendText(text).clip)

    protected fun List<JsonObject>.items(type: String): List<JsonObject> = filter { it.str("t") == type }.flatMap { it.arr("items")?.objects().orEmpty() }
}
