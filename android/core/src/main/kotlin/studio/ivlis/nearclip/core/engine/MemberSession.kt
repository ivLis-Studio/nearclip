package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.readU32
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.SecureChannel
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import java.io.BufferedOutputStream
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.security.MessageDigest
import java.security.PrivateKey
import java.util.ArrayDeque
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** An image transfer being received (PROTOCOL §6.1): chunks are streamed to a temp file and hashed. */
internal class BlobAssembly(val clip: Clip, val live: Boolean, private val newFile: () -> File) {
    /** Both are made for the first chunk: a peer can announce any number of images. */
    private var target: File? = null
    private var out: BufferedOutputStream? = null
    private val digest = MessageDigest.getInstance("SHA-256")
    val file: File get() = checkNotNull(target) { "nothing of this image is here" }
    var next = 0L
        private set
    var received = 0L
        private set
    /** When the last chunk came. */
    var updated = 0L
        private set
    val size: Long = clip.size ?: 0

    fun append(data: ByteArray, offset: Int, length: Int) {
        val out = out ?: BufferedOutputStream(FileOutputStream(newFile().also { target = it }), 256 * 1024).also { this.out = it }
        out.write(data, offset, length)
        digest.update(data, offset, length)
        received += length
        next++
        updated = System.nanoTime()
    }

    /** Closes the file and verifies size and checksum. */
    fun finish(): Boolean {
        out?.close()
        return received == size && Hex.encode(digest.digest()) == clip.sha
    }

    fun discard() {
        try { out?.close() } catch (_: Exception) {}
        target?.delete()
    }
}

/** What the two hellos of a session leave behind, by which each side shows who it is (PROTOCOL §16.2). [transcript]: TH of §4.1. */
internal class Handshake(private val ephemeral: PrivateKey, private val peerEphemeral: ByteArray, private val transcript: ByteArray) {
    fun proofOf(identity: Identity): String = identity.proof(peerEphemeral, transcript)

    /** Whether [proof] comes from the device with the public key [key]. */
    fun isShown(key: String, proof: String?): Boolean = Identity.isShown(key, proof, ephemeral, transcript)
}

/**
 * An established member session (PROTOCOL §4, §6) with one reader and one writer thread.
 * JSON messages are handed to the engine thread synchronously, which keeps ordering intact and lets the
 * engine tell the reader which image transfers to expect. The writer always prefers JSON messages over
 * what waits its turn, history and the chunks of images, so pings and new copies interleave with large transfers. The pictures of links come last.
 */
internal class MemberSession(
    private val engine: NearclipEngine,
    val conn: Conn,
    private val channel: SecureChannel,
    val peerId: String,
    val isClient: Boolean,
    /** deviceId of the TCP client of this session (used by the one-session-per-peer rule, §4.4). */
    val clientId: String,
    /** The tag of the key it was opened with. */
    val tag: String,
    private val handshake: Handshake,
    val dialed: Endpoint?,
    /** Accepted from a bridge on this device, the tailnet's or the one for Bluetooth (its remote address is meaningless). */
    val relayed: Boolean = false,
    /** What the session runs over (PROTOCOL §10.3, §16.10). */
    val route: PeerRoute = PeerRoute.LAN,
    /** Set when it was opened with a key this device does not use any more. It only hands over the current one (§5.3, §16.2). */
    val old: OldKey? = null,
) {
    private class Out(val plain: ByteArray, val final: Boolean)

    /**
     * What waits until no other message is to be sent: messages that are made when it is their turn, and after them the [data] of the image [clipId]. [isCopy]: an image
     * that was copied now, which does not wait for the history.
     */
    private class Job(val messages: (() -> List<JsonObject>)?, val clipId: String? = null, val data: (() -> ByteArray)? = null, val isCopy: Boolean = false)

    val sid: Long = counter.incrementAndGet()
    @Volatile var closed = false
        private set
    @Volatile var lastSent: Long = System.currentTimeMillis()
    @Volatile var lastReceived: Long = System.currentTimeMillis()

    // Engine-thread state.
    @Volatile var retired = false
    var welcomed = false
    var supportsFiles = false
    var supportsFileWindow = false
    var supportsPolicies = false
    var supportsFreshHistory = false
    var supportsClipReceipts = false
    var supportsMerge = false
    var supportsRekey = false
    /** PROTOCOL §12.1: clear1, receipt2, pin1, fileclip1. */
    var supportsClear = false
    var supportsRefusals = false
    var supportsPins = false
    var supportsFileClip = false
    /** PROTOCOL §13.1: open1, status1, imgtext1. */
    var supportsOpen = false
    var supportsStatus = false
    var supportsImageText = false
    /** PROTOCOL §14.1: folder1, title1, rules1. */
    var supportsFolders = false
    var supportsTitles = false
    var supportsRules = false
    /** PROTOCOL §15.1: keyword1, linkpic1. */
    var supportsKeywords = false
    var supportsLinkPictures = false
    /** PROTOCOL §16.1: days1, autofolder1. */
    var supportsDays = false
    var supportsAutoFolders = false
    /** How old something can be in a message (PROTOCOL §6.1, §16.3). */
    val maxAge: Long get() = if (supportsDays) 3650 * NearclipEngine.DAY else 30 * NearclipEngine.DAY
    /** The peer has another key for the group, and gives it to this device (PROTOCOL §16.2). */
    var awaitsKey = false
    /** The battery level sent last on this session, and when (PROTOCOL §13.3). */
    var batterySent: Battery? = null
    var batterySentAt = 0L
    var registered = false
    /** The members as the welcome of this side had them (PROTOCOL §4.4). */
    var told: List<MemberRecord> = emptyList()
    /** Clips this device has asked for. It does that once in a session (PROTOCOL §6.2). */
    val requested = HashSet<String>()
    /** The ones of them that have not come, and the images that are on their way (PROTOCOL §16.3). */
    val missing = HashSet<String>()
    val arriving = HashSet<String>()
    /** What is still to come of the peer's earlier history (PROTOCOL §16.3), and the one that begins when no other device sends any. */
    var catchUp: CatchUp? = null
    var nextCatchUp: CatchUp? = null
    /** The key it has shown to have, and the one it was asked for last. */
    private var proof: String? = null
    private var shown: Pair<String, Boolean>? = null

    // Reader-thread state.
    private val assemblies = HashMap<String, BlobAssembly>()

    private val lock = ReentrantLock()
    private val wake = lock.newCondition()
    private val control = ArrayDeque<Out>()
    private val jobs = ArrayDeque<Job>()
    /** The pictures of links that wait, by clip id. */
    private val pictures = LinkedHashMap<String, () -> JsonObject?>()
    /** The image whose chunks are being written. */
    private var sending: String? = null
    /**
     * Over Bluetooth the next clip of the history follows when the peer has said that the last one is there (PROTOCOL §16.10): the connection to the bridge takes megabytes
     * at once, and a new copy would wait behind all of that.
     */
    private var awaitsPong = false
    private var byeQueued = false
    private var started = false
    private var writerThread: Thread? = null

    val shortPeer: String get() = peerId.take(8)

    fun proofOf(identity: Identity): String = handshake.proofOf(identity)

    /** What the welcome of the peer brought (PROTOCOL §16.2). */
    fun take(proof: String?) {
        this.proof = proof
        shown = null
    }

    /** Whether the peer has shown that it is the device with the public key [key]. */
    fun hasShown(key: String): Boolean =
        (shown?.takeIf { it.first == key } ?: (key to handshake.isShown(key, proof)).also { shown = it }).second

    fun start() {
        lock.withLock {
            if (started) return
            started = true
        }
        writerThread = Thread({ writeLoop() }, "nearclip-w-${sid}").apply { isDaemon = true; start() }
        Thread({ readLoop() }, "nearclip-r-${sid}").apply { isDaemon = true; start() }
    }

    fun sendJson(obj: JsonObject) = enqueue(Out(Plain.json(obj), final = false))

    fun sendFileChunk(id: String, index: Int, data: ByteArray) = enqueue(Out(Plain.chunk(id, index, data), final = false))

    /**
     * Queues an image. [message] makes its clip message, which goes out [atOnce] or right before the first chunk, and [data] is asked for
     * when it is its turn. A new attempt replaces the one that still waits. One that is on its way ends first, and only then the new message
     * follows: a receiver that is putting it together, and one that has refused it, would take its chunks for those of the new one.
     */
    fun sendImage(clipId: String, data: () -> ByteArray, atOnce: Boolean, message: () -> JsonObject) {
        lock.withLock {
            if (closed || byeQueued) return
            jobs.removeAll { it.clipId == clipId }
            val ahead = atOnce && sending != clipId
            if (ahead) control.addLast(Out(Plain.json(message()), final = false))
            val job = Job(if (ahead) null else ({ listOf(message()) }), clipId, data, isCopy = atOnce)
            if (atOnce && route == PeerRoute.NEARBY) jobs.addFirst(job) else jobs.addLast(job)
            wake.signalAll()
        }
    }

    /** The peer has everything that was sent before the ping. */
    fun pong() {
        lock.withLock {
            awaitsPong = false
            wake.signalAll()
        }
    }

    /**
     * Queues messages behind the ones that are due now. They are made when it is their turn: a device can ask for thousands of clips, and their texts and
     * formats come from the disk one after the other (PROTOCOL §16.3).
     */
    fun sendLater(messages: () -> List<JsonObject>) {
        lock.withLock {
            if (closed || byeQueued || jobs.size >= MAX_JOBS) return
            jobs.addLast(Job(messages))
            wake.signalAll()
        }
    }

    /**
     * Queues the picture of a link behind everything else (PROTOCOL §15.3). Its [message] is made when its turn comes, because an inventory
     * can ask for hundreds of them, and is null when the picture is gone by then.
     */
    fun sendPicture(clipId: String, message: () -> JsonObject?) {
        lock.withLock {
            if (closed || byeQueued) return
            pictures[clipId] = message
            wake.signalAll()
        }
    }

    /** Queues {"t":"bye"} after the JSON messages already queued, then closes. */
    fun bye(reason: String) {
        lock.withLock {
            if (closed || byeQueued) return
            byeQueued = true
            control.addLast(Out(Plain.json(buildJsonObject { put("t", "bye"); put("reason", reason) }), final = true))
            wake.signalAll()
        }
        start()
        engine.scheduleForceClose(this, 3_000)
    }

    fun close() {
        lock.withLock {
            closed = true
            wake.signalAll()
        }
        conn.close()
    }

    fun awaitWriter(ms: Long) {
        try { writerThread?.join(ms) } catch (_: InterruptedException) {}
    }

    private fun enqueue(out: Out) {
        lock.withLock {
            if (closed || byeQueued) return
            control.addLast(out)
            wake.signalAll()
        }
    }

    private fun writePlain(plain: ByteArray) {
        val payload = channel.seal(plain)
        conn.write(payload)
        lastSent = System.currentTimeMillis()
    }

    /** An image on its way out. It is in memory, because a decrypted copy on the disk would stay there. */
    private inner class Cursor(val clipId: String, val isCopy: Boolean, private val data: ByteArray) {
        private var index = 0
        private var sent = 0

        /** Writes the next chunk; returns false once the image is complete. */
        fun writeNext(): Boolean {
            val length = minOf(if (route == PeerRoute.NEARBY) Nearby.PIECE else Plain.CHUNK_SIZE, data.size - sent)
            writePlain(Plain.chunk(clipId, index++, data, sent, length))
            sent += length
            return sent < data.size
        }
    }

    private fun writeLoop() {
        var cursor: Cursor? = null
        fun due() = jobs.peekFirst()?.takeIf { it.isCopy || !awaitsPong }
        fun askForPong() {
            if (route != PeerRoute.NEARBY) return
            lock.withLock { awaitsPong = true }
            writePlain(Plain.json(Msg.PING))
        }
        try {
            while (true) {
                var item: Out? = null
                var job: Job? = null
                var picture: (() -> JsonObject?)? = null
                lock.withLock {
                    if (cursor == null) sending = null
                    while (!closed && control.isEmpty() && cursor == null && due() == null && pictures.isEmpty()) wake.await()
                    if (closed) return
                    item = control.pollFirst()
                    if (item == null && cursor == null) {
                        job = due()?.also { sending = it.clipId; jobs.removeFirst() }
                        if (job == null) picture = pictures.keys.firstOrNull()?.let(pictures::remove)
                    }
                }
                val out = item
                val nextJob = job
                val cur = cursor
                if (out != null) {
                    writePlain(out.plain)
                    if (out.final) return
                } else if (nextJob != null) {
                    if (nextJob.clipId != null && nextJob.data != null) cursor = runCatching { Cursor(nextJob.clipId, nextJob.isCopy, nextJob.data.invoke()) }.getOrNull()
                    // An image whose file is gone does not come.
                    val messages = if (cursor != null || nextJob.data == null) nextJob.messages?.invoke().orEmpty() else emptyList()
                    messages.forEach { writePlain(Plain.json(it)) }
                    if (cursor == null && messages.isNotEmpty()) askForPong()
                } else if (cur != null) {
                    if (!cur.writeNext()) {
                        cursor = null
                        if (!cur.isCopy) askForPong()
                        engine.onBlobSent(this, cur.clipId)
                    }
                } else {
                    picture?.invoke()?.let { writePlain(Plain.json(it)) }
                }
            }
        } catch (_: Exception) {
        } finally {
            close()
        }
    }

    private fun readLoop() {
        try {
            while (!closed) {
                val frame = conn.read()
                lastReceived = System.currentTimeMillis()
                val plain = try {
                    channel.open(frame)
                } catch (e: Exception) {
                    engine.log("session ${shortPeer}: frame failed to decrypt, closing")
                    break
                }
                if (plain.isEmpty()) continue
                when (plain[0]) {
                    Plain.TYPE_JSON -> {
                        val obj = try {
                            Wire.parseObject(plain, 1)
                        } catch (e: Exception) {
                            engine.log("session ${shortPeer}: malformed JSON message, closing")
                            break
                        }
                        val expect = engine.onSessionMessage(this, obj) ?: continue
                        when {
                            assemblies.containsKey(expect.clip.id) -> Unit // the first one keeps going
                            assemblies.size >= MAX_ANNOUNCED -> engine.onBlobDropped(this, expect.clip.id, "corrupt")
                            else -> assemblies[expect.clip.id] = expect
                        }
                    }
                    Plain.TYPE_CHUNK -> onChunk(plain)
                    else -> Unit // unknown type bytes MUST be ignored
                }
            }
        } catch (_: Exception) {
        } finally {
            close()
            for (a in assemblies.values) a.discard()
            assemblies.clear()
            engine.onSessionClosed(this)
        }
    }

    private fun onChunk(p: ByteArray) {
        if (p.size <= Plain.CHUNK_HEADER) return
        val clipId = String(p, 1, 36, Charsets.US_ASCII).lowercase()
        val index = readU32(p, 37)
        val asm = assemblies[clipId] ?: run { engine.onFileChunk(this, clipId, index, p); return }
        val length = p.size - Plain.CHUNK_HEADER
        // The rest of an attempt that was refused here (PROTOCOL §12.3). The one that counts starts from the beginning.
        if (asm.next == 0L && index > 0) return
        if (index != asm.next || asm.received + length > asm.size || length > Plain.CHUNK_SIZE) {
            assemblies.remove(clipId)
            asm.discard()
            engine.log("unexpected chunk ${index} for ${clipId.take(8)}; transfer dropped")
            engine.onBlobDropped(this, clipId, "corrupt")
            return
        }
        if (asm.next == 0L) makeRoom()
        try {
            asm.append(p, Plain.CHUNK_HEADER, length)
        } catch (e: IOException) {
            assemblies.remove(clipId)
            asm.discard()
            engine.log("cannot receive image: ${e.message}")
            engine.onBlobDropped(this, clipId, "corrupt")
            return
        }
        if (asm.live) engine.onBlobProgress(this, clipId, asm.received)
        if (asm.received == asm.size) {
            assemblies.remove(clipId)
            if (asm.finish()) {
                engine.onBlobComplete(this, asm)
            } else {
                engine.log("checksum mismatch for ${clipId.take(8)}; transfer dropped")
                asm.discard()
                engine.onBlobDropped(this, clipId, "corrupt")
            }
        }
    }

    /** For one more image, the one that waits longest for its next chunk is given up. A device sends one image after the other. */
    private fun makeRoom() {
        val begun = assemblies.values.filter { it.next > 0 }
        if (begun.size < MAX_AT_ONCE) return
        val oldest = begun.minBy { it.updated }
        assemblies.remove(oldest.clip.id)
        oldest.discard()
        engine.onBlobDropped(this, oldest.clip.id, "corrupt")
    }

    companion object {
        private val counter = AtomicLong()
        /** Images a peer can have announced with their clips: more than it is asked for at once. */
        private const val MAX_ANNOUNCED = 1000
        private const val MAX_AT_ONCE = 8
        /** More than a history holds: a peer that never stops asking does not fill the memory. */
        private const val MAX_JOBS = 50_000
    }
}
