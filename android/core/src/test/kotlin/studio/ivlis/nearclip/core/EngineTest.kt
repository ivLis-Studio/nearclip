package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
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
import studio.ivlis.nearclip.core.crypto.Identity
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
import studio.ivlis.nearclip.core.engine.PersistedState
import studio.ivlis.nearclip.core.engine.Persistence
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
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
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.FileStore
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.nio.file.Files
import java.util.concurrent.CopyOnWriteArrayList
import kotlin.random.Random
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

    /**
     * One that nobody has on 127.0.0.1. What an engine gets for all addresses can belong to another program there, which would answer in its place. It is none that the system
     * gives away, and none twice: a device that starts again without a network would now and then be found where the others still look for it.
     */
    private fun freePort(): Int = generateSequence { Random.nextInt(20_000, 32_000) }.first { port ->
        ports.add(port) && listOf(null, InetAddress.getByName("127.0.0.1")).all { runCatching { ServerSocket(port, 1, it).close() }.isSuccess }
    }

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
                        platform = Platform.CLI, defaultName = name, port = freePort(), tickMs = 200, dialIntervalMs = 500,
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

        fun formats(id: String): Formats = engine.formats(assertNotNull(stored(id)))

        /** What is on the disk, with all that has changed until now. */
        internal fun saved(): PersistedState {
            // Not when it has been shut down, which has written everything.
            runCatching { engine.save() }
            return assertNotNull(Persistence.loadState(FileStore(dir, cleanTemps = false, migrateBlobs = false)))
        }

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
     * that it is version [app]. [identity]: what it shows to be (§16.2). [key]: another group key to use. [tag]: the one it says it has now, of another
     * group when it has [moved]. [port]: where it connects when that is not the listener of the node.
     */
    protected inner class RawPeer(
        node: Node, features: List<String>, app: String? = null, val id: String = newId(), identity: Identity? = null, key: ByteArray? = null, tag: String? = null,
        moved: Boolean = false, port: Int = node.engine.port, device: (MemberRecord) -> MemberRecord = { it },
    ) {
        private val conn = Conn(Socket("127.0.0.1", port))
        private val channel: SecureChannel
        /** The indexes of the image chunks seen so far. */
        val indexes = ArrayList<Int>()
        val chunks: Int get() = indexes.size

        init {
            raws.add(this)
            val st = node.saved()
            val group = Group(st.groupId, key ?: assertNotNull(st.groupKey), st.joinedAt)
            conn.setReadTimeout(15_000)
            val eph = P256.generate()
            val hello = Hello.member(id, group.tag, eph.publicX963, Crypto.random(16))
            conn.write(hello)
            val reply = HelloFrame(conn.read())
            val theirs = reply.ephemeral ?: throw Refused(reply.code)
            val z = P256.ecdh(eph.private, theirs)
            val transcript = Crypto.sha256(hello, reply.raw)
            channel = SecureChannel.fromOkm(Crypto.hkdf(z, group.authKey, concat("nearclip-session".utf8, transcript), 64), isClient = true)
            val now = System.currentTimeMillis()
            send(buildJsonObject {
                put("t", "welcome")
                putJsonArray("features") { features.forEach { add(it) } }
                put("device", device(MemberRecord(id, "Raw peer", Platform.CLI, app = app, addedAt = now, updatedAt = now, key = identity?.key)).toJson())
                putJsonArray("members") {}
                putJsonArray("addrs") {}
                identity?.let { put("proof", it.proof(theirs, transcript)) }
                tag?.let { put("gt", it) }
                if (moved) put("moved", true)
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

        /** Everything it has sent when it is through with these clips of its history. They go out behind all else, also behind the answer to a ping. */
        fun drain(want: List<String>): List<JsonObject> {
            send(Msg.want(want, mark = 1))
            return generateSequence { read() ?: JsonObject(emptyMap()) }.takeWhile { it.str("t") != "wanted" }.toList() + drain()
        }

        /** Everything the engine sends until it closes the session. */
        fun untilClosed(): List<JsonObject> {
            val out = ArrayList<JsonObject>()
            try {
                while (true) read()?.let(out::add)
            } catch (_: java.io.EOFException) {
            } catch (_: java.net.SocketException) {
            }
            return out
        }

        fun close() = conn.close()
    }

    /** The engine did not open a session with the key of a [RawPeer]. */
    protected class Refused(val code: String?) : Exception(code)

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

    /** Changes what a stopped device has stored about itself and its group. */
    protected fun Node.changeState(change: (JsonObject) -> JsonObject) {
        val store = FileStore(dir)
        store.write(Persistence.STATE, change(Wire.parseObject(store.read(Persistence.STATE)!!)).toString())
    }

    /** As if the member [id] was from before 1.9 and had never said who it is (PROTOCOL §16.2). */
    protected fun Node.forgetKeyOf(id: String) {
        stop()
        changeState { st ->
            JsonObject(st + ("members" to JsonArray(st.arr("members")!!.objects().map { if (it.str("id") == id) JsonObject(it - "key") else it })) +
                ("added" to JsonObject(st.obj("added")!! + (id to JsonPrimitive("")))) + ("shown" to JsonArray(st.arr("shown")!!.filter { it != JsonPrimitive(id) })))
        }
        start()
    }

    /**
     * Puts what a stopped device has stored into the files of 1.8 (PROTOCOL §7): all clips in one, with their formats and texts of up to 256 KB, and the deletions
     * in the state. [change] can alter the clips and the state.
     */
    protected fun Node.storedBy18(change: (List<JsonObject>, JsonObject) -> Pair<List<JsonObject>, JsonObject> = { clips, state -> clips to state }) {
        val store = FileStore(dir)
        fun items(prefix: String) = store.documents(prefix).flatMap { Wire.parseObject(store.read(it)!!).arr("items")!!.objects() }
        val clips = items(Persistence.CLIPS).map { c ->
            JsonObject(c.filterKeys { it !in setOf("htmlFile", "rtfFile", "textFile", "start", "bytes", "key") } + listOf("html", "rtf", "text").filter { c.containsKey(it + "File") }.map { name ->
                val file = c.str("id") + "." + if (name == "text") "txt" else name
                val content = store.readFile(file)
                if (name == "text" && content.size > 256 * 1024) "textFile" to JsonPrimitive(true)
                else name to JsonPrimitive(content.toString(Charsets.UTF_8)).also { store.delete(file) }
            })
        }
        val deletions = items(Persistence.DELETIONS)
        val state = Wire.parseObject(store.read(Persistence.STATE)!!).filterKeys { it !in setOf("identity", "autoFolders", "oldKeys", "added") } + mapOf(
            "tombstones" to JsonObject(deletions.associate { it.str("id")!! to it["ts"]!! }),
            "clearTombstones" to JsonArray(deletions.filter { it.containsKey("cleared") }.map { it["id"]!! }),
        )
        val (allClips, wholeState) = change(clips, JsonObject(state))
        (store.documents(Persistence.CLIPS) + store.documents(Persistence.DELETIONS)).forEach(store::remove)
        store.write(Persistence.HISTORY, JsonObject(mapOf("v" to JsonPrimitive(1), "clips" to JsonArray(allClips))).toString())
        store.write(Persistence.STATE, wholeState.toString())
    }

    private companion object {
        /** Those that some device had. */
        val ports = HashSet<Int>()
    }
}
