package studio.ivlis.nearclip.core.engine

import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.add
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.P256
import studio.ivlis.nearclip.core.crypto.concat
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.crypto.utf8Size
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.core.model.ContentKey
import studio.ivlis.nearclip.core.model.DayDigest
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.model.Group
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.HistoryDigest
import studio.ivlis.nearclip.core.model.ImageLocation
import studio.ivlis.nearclip.core.model.ImageText
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.LinkPicture
import studio.ivlis.nearclip.core.model.LinkTitles
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.core.model.SensitiveText
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.model.TextKinds
import studio.ivlis.nearclip.core.model.Tombstone
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.nearby.NearbyPlan
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.proto.Framing
import studio.ivlis.nearclip.core.proto.HelloFrame
import studio.ivlis.nearclip.core.proto.Hello
import studio.ivlis.nearclip.core.proto.LATEST_TIME
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.ProtocolException
import studio.ivlis.nearclip.core.proto.SecureChannel
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.proto.time
import studio.ivlis.nearclip.core.store.ProtectedOnce
import studio.ivlis.nearclip.core.store.Store
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import studio.ivlis.nearclip.core.tailnet.TailnetAddress
import studio.ivlis.nearclip.core.tailnet.TailnetBridge
import studio.ivlis.nearclip.core.tailnet.TailnetStatus
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.util.ArrayDeque
import java.util.concurrent.Callable
import java.util.concurrent.CompletableFuture
import java.util.concurrent.Delayed
import java.util.concurrent.ExecutionException
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * The Nearclip engine (PROTOCOL.md): listener, member sessions, pairing, gossip, catch-up and history.
 *
 * All state lives on one engine thread; network I/O runs on worker threads that hand results to it.
 * DNS-SD is platform specific and fed in through [onServiceDiscovered] / [onServiceLost].
 */
class NearclipEngine(
    private val store: Store,
    val config: EngineConfig,
    private val clock: () -> Long = System::currentTimeMillis,
) {
    private class Backoff(val next: Long, val delay: Long)
    private class Ticket(val secret: ByteArray, val expiresAt: Long, val info: TicketInfo) { var failures = 0 }
    /** What a member session is opened with: the current key, or the [old] one (PROTOCOL §5.3, §16.2). */
    private class Creds(val tag: String, val authKey: ByteArray, val old: OldKey?)

    /** How to start pairing with a device (PROTOCOL §5.3). */
    private enum class PairingStart {
        /** Join its group. */
        JOIN,
        /** Ask to join, and say which devices would be lost by that, so it can turn the request into an offer. */
        ASK,
        /** Offer it a place in this group. */
        OFFER,
    }

    /**
     * What a device that wants to pair sent first (PROTOCOL §5.3). [local] and [other] are the active members of both sides
     * without the other device. [rejoining]: the offer comes from this device's own group, whose current key it lacks.
     */
    private class Proposal(
        val device: MemberRecord, val offer: Boolean, val rejoining: Boolean,
        val local: List<MemberRecord>, val other: List<MemberRecord>,
    ) {
        /** This side has other devices too: both groups become the initiator's. */
        val merging = offer && !rejoining && local.size > 1
    }

    private class CodeInvite(val conn: Conn) {
        @Volatile var prompt: PairPromptInfo? = null
        val decision = CompletableFuture<Boolean>()
    }

    private class JoinOp(val kind: String, var peerName: String?, val historyToken: String?) {
        @Volatile var cancelled = false
        @Volatile var conn: Conn? = null
        @Volatile var reachedInviter = false
        @Volatile var sas: String? = null
        var approval: CompletableFuture<Boolean>? = null
        var endpoint: Endpoint? = null
    }

    data class JoinState(val kind: String, val peerName: String?, val sas: String?)

    private class PairAccept(val groupId: String, val key: ByteArray, val device: MemberRecord, val members: List<MemberRecord>)

    /** A running connection check, and the members that turned out to use another key meanwhile (PROTOCOL §13.6). */
    private class ConnectionCheck(val completion: (List<MemberCheck>) -> Unit) { val mismatched = HashSet<String>() }

    // ---- threads ----
    @Volatile private var engineThread: Thread? = null
    private val exec = ScheduledThreadPoolExecutor(1) { r ->
        Thread(r, "nearclip-engine").apply { isDaemon = true; engineThread = this }
    }.apply { removeOnCancelPolicy = true }
    private val io: ExecutorService = Executors.newCachedThreadPool { r -> Thread(r, "nearclip-io").apply { isDaemon = true } }
    private val saver: ExecutorService = Executors.newSingleThreadExecutor { r -> Thread(r, "nearclip-save").apply { isDaemon = true } }

    // ---- persistent state (engine thread only) ----
    private val fileTransfers = FileTransfers(store, clock, { task -> io.execute(task) }, ::post)
    private val protector = ProtectedOnce(store.keyProtector)
    private val st: PersistedState
    private var group: Group
    private val clipPieces = Pieces<Clip>(store, Persistence.CLIPS, most = 64, Persistence::weigh) { _, c -> Persistence.clipJson(c, store) }
    private val history = History(clipPieces, HistoryLimits(config.maxTexts, config.maxTextBytes, config.maxImages))
    private val deletionPieces = Pieces<Deletion>(store, Persistence.DELETIONS, most = 500, { 80 }, Deletions::json)
    private val tombstones = Deletions(deletionPieces)
    /** Side files that may not be safe on the disk yet. They have to be before the pieces that name them. */
    private val unsynced = LinkedHashSet<String>()
    /** There is still the one file of versions before 1.9. It goes when everything that was made from it is on the disk. */
    private var hasOldFile = false
    /** The history is still being read. Nothing else happens on the engine thread before that. */
    private var isReading = true

    // ---- runtime state (engine thread only) ----
    @Volatile private var running = false
    @Volatile private var paused = false
    private var pairingMode = false
    private var server: ServerSocket? = null
    @Volatile var port = 0
        private set
    private val sessions = LinkedHashSet<MemberSession>()
    private val online = LinkedHashMap<String, MemberSession>()
    private val dialing = HashSet<String>()
    /** Those that are being dialed over Bluetooth (PROTOCOL §16.10). */
    private val calling = HashSet<String>()
    private val backoff = HashMap<String, Backoff>()
    private val discovered = LinkedHashMap<String, DiscoveredService>()
    /** Handovers to a member that did not show up with the current key afterwards: how many, and when (wall clock). */
    private val handovers = HashMap<String, Pair<Int, Long>>()
    /** By device, what of its history was compared while Nearclip runs (PROTOCOL §16.3). */
    private val compared = HashMap<String, ComparedHistory>()
    private var ticket: Ticket? = null
    private var codeInvite: CodeInvite? = null
    private val codeAttempts = ArrayDeque<Long>()
    private var join: JoinOp? = null
    /** What was copied here last, and when. It no longer counts when [PersistedState.newestLocalTs] says that something else came onto the clipboard since. */
    private var lastCopy: Pair<String, Long>? = null
    /**
     * Live images arriving from other devices (PROTOCOL §6.6), by clip id. The same clip can come through several
     * sessions (forwarding); a transfer ends when one of them delivers it or all of them are gone.
     */
    private val transfers = HashMap<String, Transfer>()
    /** Images this device announced and has not sent or cancelled yet. */
    private val announced = HashMap<String, Long>()
    private val opens = OpenRequests(clock, takesCalls = config.platform == Platform.ANDROID || config.platform == Platform.IOS) { id, url, from ->
        emit(EngineEvent.OpenRequest(id, url, from))
    }
    /** This device's battery, and what the connected members told about theirs (PROTOCOL §13.3). */
    private var battery: Battery? = null
    private val batteries = HashMap<String, Battery>()
    private val checks = ArrayList<ConnectionCheck>()
    private var tickTask: ScheduledFuture<*>? = null
    private var saveTask: ScheduledFuture<*>? = null
    private var persistDirty = false
    /** Saving failed, on a full disk for example. */
    private var savesAgain = false
    private var retentionDays = config.retentionDays
    private var imageRetentionDays = config.imageRetentionDays
    private var syncImages = config.syncImages
    /**
     * Clips other devices offered that this one does not keep: because they are older than its retention (false), or because of its
     * rule (true). It does not ask for them again while it runs (PROTOCOL §14.1, §14.5).
     */
    private val passedOver = LinkedHashMap<String, Boolean>()
    /** The system reports the default network as metered. Remote sessions use mobile data then (PROTOCOL §14.6), or all of them. */
    private var metered = false
    private var meteredEverywhere = false
    /** "Search text in images" (PROTOCOL §13.4). */
    private var readsImageText = true
    /** "Remove location from photos" (PROTOCOL §13.5); read on the threads that send images. */
    @Volatile private var removesPhotoLocation = true
    private var lastPrune = 0L
    private var localAddresses = config.localAddresses()
    /** When the last snapshot went out (monotonic), and whether one is due that had to wait. */
    private var published = 0L
    private var publishesLater = false

    // Remote connection (embedded Tailscale node, PROTOCOL §10).
    private var remoteEnabled = false
    private var tailnetStatus = TailnetStatus.OFF
    private var tailnetServer: ServerSocket? = null
    private var tailnetGeneration = 0
    private var tailnetReach = ""
    private var tailnetPoll: ScheduledFuture<*>? = null
    private var interactive = true
    private val tailnetExec: ExecutorService = Executors.newSingleThreadExecutor { r -> Thread(r, "nearclip-tailnet").apply { isDaemon = true } }

    private val nearby = Nearby()

    // ---- outputs ----
    private val _events = MutableSharedFlow<EngineEvent>(extraBufferCapacity = 512, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val events: SharedFlow<EngineEvent> = _events.asSharedFlow()

    /** Synchronous listener invoked on the engine thread in event order (used by the CLI). */
    @Volatile var listener: ((EngineEvent) -> Unit)? = null

    private val _state: MutableStateFlow<EngineSnapshot>
    val state: StateFlow<EngineSnapshot>

    val deviceId: String

    init {
        val now = clock()
        st = Persistence.loadState(store, protector) ?: PersistedState(
            deviceId = newId(),
            deviceName = config.defaultName.trim().take(64).ifEmpty { "Nearclip" },
            groupId = "",
            groupKey = null,
            joinedAt = now,
            identity = Identity.generate(),
        )
        deviceId = st.deviceId
        val key = st.groupKey
        group = if (key != null && normalizeId(st.groupId) != null) {
            Group(st.groupId, key, st.joinedAt)
        } else {
            // First launch (or the key is unreadable): start a fresh solo group.
            st.members.clear()
            st.endpoints.clear()
            st.lastSeen.clear()
            st.oldKeys = emptyList()
            st.added.clear()
            st.shown.clear()
            st.doubted.clear()
            Group.create(now).also { st.groupId = it.id; st.groupKey = it.key; st.joinedAt = now }
        }
        fileTransfers.receiveCopiedFiles = config.receiveCopiedFiles
        fileTransfers.onBatchComplete = ::onBatchComplete
        fileTransfers.usesMobileData = { s -> metered && (meteredEverywhere || s == null || s.route == PeerRoute.REMOTE) }
        fileTransfers.takesFilesCopiedAt = { at -> ruleAllows(deviceId, RuleKind.FILE, at, GroupRules.SLACK_MINUTES) }
        ensureOwnRecord()
        persistDirty = true
        _state = MutableStateFlow(buildSnapshot())
        state = _state.asStateFlow()
        // With ten thousand items this takes a second on a small phone, and the app should be on the screen by then (DESIGN §11.2).
        post {
            readHistory()
            // The history of an older version is written anew.
            writeNow(async = true)
            isReading = false
        }
    }

    /**
     * Reads what is stored. Versions before 1.9 had the deletions in the state and all clips in one file: they go into pieces now (PROTOCOL §7), and the file
     * goes when those are on the disk.
     */
    private fun readHistory() {
        val now = clock()
        val files = store.files().toHashSet()
        tombstones.load(deletionPieces.load(Deletions::fromJson), now)
        for ((id, deletion) in st.deletions) if (id !in tombstones) tombstones[id] = deletion.copy(ts = min(deletion.ts, now))
        val shared = Persistence.Shared()
        val clips = LinkedHashMap(clipPieces.load { o -> Persistence.clip(o, store, shared, files)?.let { it.id to it } })
        // Nearclip ended before the files of the clips heard of a deletion.
        for (id in clips.keys.filter { it in tombstones }) {
            clips.remove(id)
            clipPieces.remove(id)
        }
        val old = runCatching { Persistence.oldHistory(store, shared, files, unsynced) }.onFailure { log("the history of the last version is unreadable: ${it.message}") }
        old.getOrNull()?.let { all ->
            for (c in all) if (c.id !in clips && c.id !in tombstones) {
                clips[c.id] = c
                clipPieces.put(c.id, c)
            }
            hasOldFile = true
        }
        history.load(clips.values)
        // Nearclip ended right after something was deleted, or before it was stored. What could not be read may still need its files.
        if (old.isSuccess && !clipPieces.isIncomplete) saver.execute { for (name in files) if (name.substringBefore('.') !in history) store.delete(name) }
    }

    // =====================================================================================
    // Public API (thread-safe)
    // =====================================================================================

    fun start() = call {
        if (running) return@call
        running = true
        localAddresses = config.localAddresses()
        prune()
        if (!paused) startNetworking()
        tickTask = exec.scheduleWithFixedDelay({ runTask { tick() } }, config.tickMs, config.tickMs, TimeUnit.MILLISECONDS)
        tick()
    }

    /** Sends bye(shutdown) to every peer, closes everything and flushes state. Blocks until done. */
    fun stop() {
        val closing = try {
            call {
                if (!running) return@call emptyList<MemberSession>()
                running = false
                tickTask?.cancel(false)
                tickTask = null
                val list = sessions.toList()
                stopNetworking("shutdown")
                list
            }
        } catch (_: RejectedExecutionException) {
            emptyList()
        }
        val deadline = System.currentTimeMillis() + 1_500
        for (s in closing) s.awaitWriter(max(1, deadline - System.currentTimeMillis()))
        try { save() } catch (_: RejectedExecutionException) {}
        // Let the embedded node shut down cleanly (bounded by the bridge's own timeout).
        try { tailnetExec.submit {}.get(10, TimeUnit.SECONDS) } catch (_: Exception) {}
    }

    /** [stop] and release all threads. The engine cannot be restarted afterwards. */
    fun shutdown() {
        stop()
        post { nearby.stop() }
        exec.shutdown()
        // A save that is still to come would put this state over the one of another engine that has the folder by then. The array is a copy that no thread changes meanwhile.
        exec.queue.toTypedArray().filter { (it as Delayed).getDelay(TimeUnit.NANOSECONDS) > 0 }.forEach(exec::remove)
        try { exec.awaitTermination(3, TimeUnit.SECONDS) } catch (_: InterruptedException) {}
        saver.shutdown()
        tailnetExec.shutdown()
        try { saver.awaitTermination(3, TimeUnit.SECONDS) } catch (_: InterruptedException) {}
        io.shutdownNow()
    }

    fun snapshot(): EngineSnapshot = call { buildSnapshot() }

    /**
     * Run on an I/O dispatcher. Only the journal and protocol messages use the engine thread. [image]: a copied or shared image
     * that is too large for a clip; it goes without its location like a clip would (PROTOCOL §13.5). Files are never changed.
     */
    fun queueFile(input: InputStream, name: String, peer: String, image: Boolean = false): String {
        val original = call {
            requireFileDestination(peer)
            group.id
        }
        val (id, size, sha) = if (image && removesPhotoLocation) stageWithoutLocation(input) else fileTransfers.stage(input)
        return try {
            call {
                check(group.id == original) { "the paired group changed" }
                requireFileDestination(peer)
                fileTransfers.enqueue(id, size, sha, name, peer, group.id, fileSession(peer))
            }
        } catch (e: Exception) {
            fileTransfers.discardStage(id)
            throw e
        }
    }

    private fun stageWithoutLocation(input: InputStream): Triple<String, Long, String> {
        val copy = store.newTempFile()
        try {
            copy.outputStream().buffered().use { ImageLocation.copy(input, it) }
            return copy.inputStream().use(fileTransfers::stage)
        } finally {
            copy.delete()
        }
    }

    private fun requireFileDestination(peer: String) {
        check(!paused && peer != deviceId && st.members[peer]?.removed == false &&
            filePolicy(peer).send && online[peer]?.supportsFiles != false) { "file transfers are unavailable for this device" }
    }

    private fun filePolicy(peer: String) = st.policies[peer] ?: SyncPolicy()

    /** Files wait for a network (PROTOCOL §16.10). */
    private fun fileSession(peer: String): MemberSession? = online[peer]?.takeIf { it.route != PeerRoute.NEARBY }

    /** Accepts an offered file, or one that waits for Wi-Fi, which then uses mobile data (PROTOCOL §14.6). */
    fun acceptFile(id: String): Boolean = call {
        fileTransfers.accept(id, group.id, ::fileSession) { st.members[it]?.removed == false && filePolicy(it).receive }
    }

    fun cancelFile(id: String) = call { fileTransfers.cancel(id, group.id, ::fileSession) }
    fun dismissFile(id: String) = call { fileTransfers.dismiss(id, group.id) }
    fun supportsFiles(peer: String): Boolean? = call { online[peer]?.supportsFiles }
    fun retryFile(id: String): Boolean = call {
        val peer = fileTransfers.list(group.id).firstOrNull { it.id == id }?.peer ?: return@call false
        runCatching { requireFileDestination(peer); fileTransfers.retry(id, group.id, fileSession(peer)) }.getOrDefault(false)
    }
    fun hasReceivedFile(id: String): Boolean = call { fileTransfers.received(id) != null }
    fun deleteReceivedFile(id: String): Boolean = call { fileTransfers.deleteReceived(id) }
    fun exportReceivedFile(id: String, out: OutputStream) {
        val item = call { fileTransfers.received(id) } ?: throw IOException("file is unavailable")
        fileTransfers.export(item, out)
    }

    /**
     * The app wrote a received file to [place] in the user's folder called [folder] (DESIGN §9.13). Nearclip deletes its own copy and
     * keeps the row in the transfer list. False when the file is not here any more.
     */
    fun markFileSaved(id: String, place: String, folder: String): Boolean = call { fileTransfers.markSaved(id, place, folder) }

    // ---- copied files (PROTOCOL §12.7) and storage (§12.9) ----

    /**
     * Offers files copied on this device as one batch to every connected fileclip1 member the send policy allows
     * (PROTOCOL §12.7). The caller zips folders first. Staging runs on the caller's thread; a batch over 20 files or
     * 200,000,000 bytes is not sent.
     */
    fun offerCopiedFiles(files: List<File>): CopiedBatch {
        require(files.size in 1..FileTransfers.BATCH_FILES && files.all { it.isFile }) { "a copied batch holds 1 to 20 files" }
        require(files.sumOf { it.length() } <= FileTransfers.BATCH_BYTES) { "copied files exceed 200,000,000 bytes" }
        val batch = newId()
        val (original, copiedAt, peers) = call {
            // Copying files is a clipboard action here, like copying a text (PROTOCOL §6.1, §12.7).
            val now = clock()
            st.newestLocalTs = now
            markPersist()
            Triple(group.id, now, if (paused) emptyList() else online.values.filter(::copyTarget).map { it.peerId })
        }
        if (peers.isEmpty()) return CopiedBatch(batch, emptyList(), 0)
        val staged = ArrayList<Pair<Triple<String, Long, String>, String>>()
        try {
            for (f in files) staged.add(f.inputStream().use { fileTransfers.stage(it) } to f.name)
        } catch (e: Exception) {
            staged.forEach { fileTransfers.discardStage(it.first.first) }
            throw e
        }
        val total = staged.sumOf { it.first.second }
        return call {
            val used = HashSet<String>()
            val ids = ArrayList<String>()
            val reached = HashSet<String>()
            if (group.id == original && total <= FileTransfers.BATCH_BYTES) {
                val info = BatchInfo(batch, staged.size, total, copiedAt)
                for (peer in peers) {
                    val s = online[peer]?.takeIf(::copyTarget) ?: continue
                    for ((meta, name) in staged) {
                        val (payload, size, sha) = meta
                        runCatching { fileTransfers.enqueue(newId(), size, sha, name, peer, group.id, s, payloadId = payload, batch = info) }
                            .onSuccess { ids.add(it); used.add(payload); reached.add(peer) }
                    }
                }
            }
            staged.filter { it.first.first !in used }.forEach { fileTransfers.discardStage(it.first.first) }
            CopiedBatch(batch, ids, reached.size)
        }
    }

    private fun copyTarget(s: MemberSession) =
        s.supportsFileClip && filePeer(s) && filePolicy(s.peerId).send && ruleAllows(s.peerId, RuleKind.FILE, clock())

    /** Whether a file may be offered to its device, now and again after a reconnect. A copied one also has to pass its rule (PROTOCOL §14.5). */
    private fun mayOffer(file: FileTransfer) =
        filePolicy(file.peer).send && (file.batch == null || ruleAllows(file.peer, RuleKind.FILE, file.copiedAt))

    /** Accepts a waiting copied batch as a whole; returns each file and whether it was accepted. */
    fun acceptBatch(batch: String): List<Pair<String, Boolean>> = call {
        val id = normalizeId(batch) ?: return@call emptyList()
        fileTransfers.acceptBatch(id, group.id, ::fileSession) { st.members[it]?.removed == false && filePolicy(it).receive }
    }

    /** Declines a copied batch as a whole. */
    fun declineBatch(batch: String): Int = call { normalizeId(batch)?.let { fileTransfers.declineBatch(it, group.id, ::fileSession) } ?: 0 }

    /** "Receive copied files automatically" (PROTOCOL §12.7). */
    fun setReceiveCopiedFiles(on: Boolean) = post {
        fileTransfers.receiveCopiedFiles = on
        reconsiderFiles()
    }

    /**
     * "Receive files without asking": up to so many bytes on an ordinary connection and over mobile data, null for any size and 0 for
     * none (PROTOCOL §14.6).
     */
    fun setAutoReceive(wifi: Long?, mobile: Long?) = post {
        fileTransfers.wifiLimit = wifi
        fileTransfers.mobileLimit = mobile
        reconsiderFiles()
    }

    /**
     * Whether the system reports the default network as metered (PROTOCOL §14.6). Sessions on the same network use no mobile data;
     * [everySession] counts them too, which the tests need.
     */
    fun setMetered(on: Boolean, everySession: Boolean = false) = post {
        metered = on
        meteredEverywhere = everySession
        reconsiderFiles()
    }

    /** The network or a setting changed: files that waited may come now, and others have to wait (PROTOCOL §14.6). */
    private fun reconsiderFiles() = fileTransfers.reconsider(group.id, { id -> online[id]?.takeIf(::filePeer) }) { filePolicy(it).receive }

    private fun onBatchComplete(batch: String, peer: String, files: List<FileTransfer>) {
        val copiedAt = files.minOf { it.copiedAt }
        val apply = !paused && copiedAt >= minOf(st.newestLocalTs, clock())
        // A computer puts the files on its clipboard, which counts as a clipboard action; a phone keeps them in its list.
        if (apply && config.pastesCopiedFiles) {
            st.newestLocalTs = copiedAt
            markPersist()
        }
        emit(EngineEvent.FileBatchReceived(batch, peer, apply, files))
    }

    /** Received files and images in history on this device (PROTOCOL §12.9). */
    fun storageUsage(): StorageUsage = call {
        val files = fileTransfers.library()
        val images = history.list.filter { it.isImage }
        StorageUsage(files.size, files.sumOf { it.size }, images.size, images.sumOf { it.size ?: 0L })
    }

    /** Deletes every received file on this device only; returns how many. */
    fun deleteAllReceivedFiles(): Int = call { fileTransfers.deleteAllReceived() }

    private fun filePeer(s: MemberSession): Boolean =
        !paused && s.supportsFiles && fileSession(s.peerId) === s && st.members[s.peerId]?.removed == false

    internal fun onFileChunk(s: MemberSession, id: String, index: Long, data: ByteArray) = call {
        if (filePeer(s)) fileTransfers.chunk(s, group.id, id, index, data, filePolicy(s.peerId).receive)
    }

    fun blobFile(clip: Clip): File = store.file(Persistence.blobFileName(clip))

    /** An image without a copy of it on the disk, or null when it is gone. Any thread. */
    fun image(clip: Clip): ByteArray? = runCatching { store.readFile(Persistence.blobFileName(clip)) }.getOrNull()

    /** A clip of the history as it is now. Any thread. */
    fun clip(id: String): Clip? = history[id]

    /** The HTML and RTF of a text, from its files (PROTOCOL §12.5). Any thread. */
    fun formats(clip: Clip): Formats {
        fun read(name: String) = runCatching { store.readFile(name).toString(Charsets.UTF_8) }.getOrNull()
        return if (!clip.hasFormats) Formats.NONE
            else Formats(if (clip.hasHtml) read(Persistence.htmlFileName(clip.id)) else null, if (clip.hasRtf) read(Persistence.rtfFileName(clip.id)) else null)
    }

    /**
     * [otp]: a verification code found in a message (PROTOCOL §6.7). [html] and [rtf] (b64u): the same text with its
     * formatting (§12.5). [detectSensitive]: the user's "Detect sensitive info" setting (§12.6). [app]: name of the app it was
     * copied from (§14.1).
     */
    fun sendText(
        text: String, otp: Boolean = false, recipient: String? = null, requireOnline: Boolean = false, requestReceipt: Boolean = false,
        html: String? = null, rtf: String? = null, detectSensitive: Boolean = false, app: String? = null,
    ): SendResult = call {
        if (text.isEmpty()) return@call SendResult(null, 0)
        if (paused) return@call SendResult(null, 0, paused = true)
        val tooLarge = text.utf8Size() > Clip.MAX_TEXT_BYTES
        val code = otp && !tooLarge
        val sensitive = if (detectSensitive && !code) SensitiveText.detect(text) else null
        val now = clock()
        val c = Clip(
            id = newId(), ts = now, src = deviceId, kind = ClipKind.TEXT, body = ClipText(text),
            groupId = group.id, receivedAt = now, sourceName = st.deviceName, sourcePlatform = config.platform,
            localOnly = tooLarge, otp = code, recipients = recipient?.let { listOf(it) }, receipt = requestReceipt,
            sensitive = sensitive, app = if (code || sensitive != null) null else Clip.validApp(app),
        )
        if (recipient != null && (st.members[recipient]?.removed != false || !filePolicy(recipient).permits(c, true) ||
                online[recipient]?.supportsPolicies == false ||
                requireOnline && online[recipient]?.let { !it.closed && canSend(c, it) } != true)) {
            return@call SendResult(null, 0)
        }
        if (tooLarge) emit(EngineEvent.TooLarge(ClipKind.TEXT))
        produce(c, formats = if (code) Formats.NONE else Formats.valid(html, rtf))
    }

    /**
     * Saves [text] as a snippet (PROTOCOL §12.4): created pinned, sent to the other devices as history, never put on
     * another clipboard, never a clipboard action and never sensitive.
     */
    fun saveSnippet(text: String): SendResult = call { produceSnippet(text) }

    /**
     * Editing a snippet saves a new one, with the folder and the keywords of the old one, which it names, and then deletes the old one
     * everywhere (PROTOCOL §12.4, §14.1, §14.3, §15.2).
     */
    fun editSnippet(id: String, text: String): SendResult = call {
        val old = normalizeId(id)?.let { history[it] }?.takeIf { it.snippet }
        val saved = produceSnippet(text, old)
        if (old != null && saved.clip != null) applyDeletes(listOf(Tombstone(old.id, clock())), from = null)
        saved
    }

    private fun produceSnippet(text: String, old: Clip? = null): SendResult {
        if (text.isBlank()) return SendResult(null, 0)
        val now = clock()
        val folder = old?.folder.orEmpty()
        val keywords = old?.keywords.orEmpty()
        val c = Clip(
            id = newId(), ts = now, src = deviceId, kind = ClipKind.TEXT, body = ClipText(text), groupId = group.id, receivedAt = now,
            sourceName = st.deviceName, sourcePlatform = config.platform, localOnly = text.utf8Size() > Clip.MAX_TEXT_BYTES,
            pinned = true, pinTs = now, snippet = true, replaces = old?.id, folder = folder, folderTs = if (folder.isEmpty()) 0 else now,
            keywords = keywords, keywordsTs = if (keywords.isEmpty()) 0 else now,
        )
        return produce(c, live = false)
    }

    /**
     * Adds an image clip from encoded PNG/JPEG bytes, without the place it was taken unless that setting is off (PROTOCOL §13.5).
     * [app]: name of the app it was copied from (§14.1). Heavy work (hashing, writing the blob) runs on the caller's thread.
     */
    fun sendImage(
        bytes: ByteArray, mime: String, width: Int? = null, height: Int? = null, id: String? = null, recipient: String? = null,
        requestReceipt: Boolean = false, app: String? = null,
    ): SendResult {
        // [id]: from announceImage (PROTOCOL §6.6). Never reuse an id that already names a blob here.
        val announcedId = normalizeId(id)
        // A file without an item is a leftover when the history is read, so that has to be over before.
        call {}
        if (bytes.isEmpty() || paused) {
            if (announcedId != null) cancelImage(announcedId)
            return SendResult(null, 0, paused = paused)
        }
        val data = if (removesPhotoLocation) ImageLocation.remove(bytes) else bytes
        val normalizedMime = if (mime.lowercase() == "image/jpeg" || mime.lowercase() == "image/jpg") "image/jpeg" else "image/png"
        val draft = Clip(
            id = newId(), ts = 0, src = deviceId, kind = ClipKind.IMAGE, mime = normalizedMime, size = data.size.toLong(),
            sha = Hex.encode(Crypto.sha256(data)), w = width?.takeIf { it > 0 }, h = height?.takeIf { it > 0 }, groupId = "",
        ).let { d -> if (announcedId != null && !blobFile(d.copy(id = announcedId)).exists()) d.copy(id = announcedId) else d }
        val fileName = Persistence.blobFileName(draft)
        store.writeFile(fileName, data)
        return call {
            val announcedAt = announcedId?.let { announced.remove(it) }
            if (paused) {
                store.delete(fileName)
                if (announcedAt != null) sendCancel(announcedId, announcedAt)
                return@call SendResult(null, 0, paused = true)
            }
            val tooLarge = data.size > Clip.MAX_IMAGE_BYTES
            if (tooLarge) {
                emit(EngineEvent.TooLarge(ClipKind.IMAGE))
                if (announcedAt != null) sendCancel(announcedId, announcedAt)
            }
            val now = clock()
            var c = draft
            if (history.contains(c.id) || tombstones.contains(c.id)) {
                c = c.copy(id = newId())
                store.writeFile(Persistence.blobFileName(c), data)
                store.delete(fileName)
            }
            val result = produce(
                c.copy(
                    ts = now, groupId = group.id, receivedAt = now,
                    sourceName = st.deviceName, sourcePlatform = config.platform, localOnly = tooLarge,
                    recipients = recipient?.let { listOf(it) }, receipt = requestReceipt, app = Clip.validApp(app),
                ),
            )
            // The hours of a device's rule may have ended between the announcement and the image (PROTOCOL §14.5).
            val sent = result.clip
            if (announcedAt != null && sent != null) sendCancel(announcedId, announcedAt) { !canSend(sent, it) }
            result
        }
    }

    /**
     * Tells the other devices that an image was just copied here, before it is encoded (PROTOCOL §6.6), so they can
     * show it arriving right away. Pass the returned id to [sendImage], or to [cancelImage] if it is not sent.
     */
    fun announceImage(): String {
        val id = newId()
        post {
            if (!running || paused) return@post
            val now = clock()
            announced[id] = now
            for (s in online.values) if (hearsOfImage(s, now)) s.sendJson(Msg.incoming(id))
        }
        return id
    }

    /** Whether an image copied at [at] is announced to this peer. */
    private fun hearsOfImage(s: MemberSession, at: Long) =
        s.route != PeerRoute.NEARBY && filePolicy(s.peerId).let { it.send && it.images } && ruleAllows(s.peerId, RuleKind.IMAGE, at)

    /** The announced image will not be sent after all (unreadable, too large, replaced by a newer copy). */
    fun cancelImage(id: String) = post {
        val key = normalizeId(id) ?: return@post
        announced.remove(key)?.let { sendCancel(key, it) }
    }

    /** To those that heard of the image, or some of them. */
    private fun sendCancel(id: String, announcedAt: Long, to: (MemberSession) -> Boolean = { true }) {
        for (s in online.values) if (hearsOfImage(s, announcedAt) && to(s)) s.sendJson(Msg.incomingCancel(id))
    }

    /** Deletes clips on every device. [back]: they are taken back, so clipboards that still hold one of them are cleared as well (PROTOCOL §16.8). */
    fun delete(ids: Collection<String>, back: Boolean = false) = post {
        val now = clock()
        applyDeletes(ids.mapNotNull { normalizeId(it) }.distinct().map { Tombstone(it, now, back) }, from = null)
    }

    /**
     * Clears every unpinned clip of the current group on all devices, including clips this device never received
     * (PROTOCOL §12.2).
     */
    fun clearHistory() = post { applyClear(newId(), clock(), from = null) }

    /** Pins or unpins a clip on every device (PROTOCOL §12.4). Codes and sensitive text cannot be pinned. */
    fun setPinned(id: String, pinned: Boolean) = post { pin(listOfNotNull(normalizeId(id)?.let { history[it] }), pinned) }

    private fun pin(clips: List<Clip>, pinned: Boolean) {
        fun changed(c: Clip) = c.copy(pinned = pinned, pinTs = timeOfChange(c.pinTs), keptHere = c.keptHere && !pinned).also(::replaceClip)
        val (restored, others) = clips.filter { it.pinned != pinned && it.pinnable }.partition { it.keptHere }
        // The other devices do not have a restored item before it is pinned (PROTOCOL §14.7).
        for (c in restored.map(::changed)) if (c.groupId == group.id) online.values.forEach { sendClip(it, c, live = false) }
        sendPins(others.map(::changed).filter { it.groupId == group.id }, exclude = null)
    }

    /**
     * Puts clips into the folder called [name] on every device, or out of theirs with an empty name (PROTOCOL §14.3). Renaming and
     * deleting a folder are changes of every clip in it.
     */
    fun setFolder(ids: Collection<String>, name: String) = post {
        val folder = GroupRules.folderName(name)
        val changed = ids.mapNotNull { normalizeId(it) }.distinct().mapNotNull { history[it] }.filter { it.pinnable && it.folder != folder }
            .map { it.copy(folder = folder, folderTs = timeOfChange(it.folderTs)) }
        changed.forEach(::replaceFolder)
        passOnFolders(changed, from = null)
    }

    /**
     * Stores the title this device read for a link, and shares it (PROTOCOL §14.4). The first title of a link stays, and one that only
     * repeats the link is none.
     */
    fun setTitle(id: String, title: String) = post {
        val c = untitledLink(id) ?: return@post
        val clean = GroupRules.oneLine(title, GroupRules.MAX_TITLE)
        if (LinkTitles.isUseful(clean, c.text.orEmpty())) keepTitles(listOf(c.id to clean), from = null)
    }

    /**
     * Gives clips these keywords on every device, or none with an empty list, in place of those they had (PROTOCOL §15.2). What has keywords
     * is something to keep, so it is pinned as well. Taking them away does not unpin it.
     */
    fun setKeywords(ids: Collection<String>, words: List<String>) = post {
        val keywords = Search.cleanKeywords(words)
        val changed = ids.mapNotNull { normalizeId(it) }.distinct().mapNotNull { history[it] }.filter { it.pinnable && it.keywords != keywords }
            .map { it.copy(keywords = keywords, keywordsTs = timeOfChange(it.keywordsTs)) }
        changed.forEach(::replaceKeywords)
        passOnKeywords(changed, from = null)
        if (keywords.isNotEmpty()) pin(changed, true)
    }

    /**
     * Stores the picture of the page behind a link that this device got, a small JPEG, and shares it (PROTOCOL §15.3). The first picture of a
     * link stays. Null: the page has none, which this device remembers for itself.
     */
    fun setLinkPicture(id: String, jpeg: ByteArray?) = post {
        val c = unpicturedLink(id) ?: return@post
        if (jpeg != null) keepLinkPicture(c, jpeg, from = null) else if (c.linkPicture == null) replaceClip(c.copy(linkPicture = ""))
    }

    /** The picture of a link as a JPEG, or null when it has none. Any thread. */
    fun linkPicture(c: Clip): ByteArray? =
        if (c.hasLinkPicture) runCatching { store.readFile(Persistence.linkPictureFileName(c.id)) }.getOrNull() else null

    /** What a device gets, or null for everything (PROTOCOL §14.5). */
    fun rule(device: String): DeviceRule? = call { st.rules[device.lowercase()]?.rule?.takeUnless { it.isEmpty } }

    /** The rules this device keeps, with the time each was set; an empty one was removed. */
    fun rules(): List<RuleItem> = call { st.rules.values.toList() }

    /** Says what a device of the group gets, this one included; null for everything. Every device keeps to it (PROTOCOL §14.5). */
    fun setRule(device: String, rule: DeviceRule?) = post {
        val id = normalizeId(device) ?: return@post
        // As it will be on the other devices, which refuse a rule without days, for example.
        val clean = GroupRules.cleanRule((rule ?: DeviceRule()).toJson()) ?: return@post
        val old = st.rules[id]
        if (clean != (old?.rule ?: DeviceRule())) keepRules(listOf(RuleItem(id, timeOfChange(old?.ts ?: 0), clean)), from = null)
    }

    fun rename(name: String) = post {
        val trimmed = name.trim().take(64)
        if (trimmed.isEmpty() || trimmed == st.deviceName) return@post
        st.deviceName = trimmed
        val me = ownRecord.copy(name = trimmed, updatedAt = timeOfChange(ownRecord.updatedAt))
        st.members[deviceId] = me
        markPersist()
        for (o in online.values) o.sendJson(Msg.members(listOf(me)))
        emit(EngineEvent.MembersChanged(memberList()))
    }

    fun removeMember(id: String) = post {
        val pid = normalizeId(id) ?: return@post
        if (pid == deviceId) return@post
        val cur = st.members[pid] ?: return@post
        val r = cur.copy(removed = true, updatedAt = timeOfChange(cur.updatedAt))
        st.members[pid] = r
        forget(pid)
        pruneRules()
        for ((opid, o) in online) if (opid != pid && !o.supportsRekey) o.sendJson(Msg.members(listOf(r)))
        changeKey(Crypto.random(32), gone = setOf(pid))
        emit(EngineEvent.MembersChanged(memberList()))
    }

    /** This device leaves its group and starts a new, empty one (history is kept). */
    fun leaveGroup() = post { leave("leaving", announce = true) }

    /** A text, or an [image], that was copied [at] some time on the member [src], or on this device. */
    class Filling(
        val at: Long, val text: String = "", val image: ByteArray? = null, val mime: String = "image/png", val width: Int? = null, val height: Int? = null,
        val app: String? = null, val src: String? = null,
    )

    /** Stores these items and returns their ids. Nothing is sent. This is for tests, and for pictures of the app (PROTOCOL §9). */
    fun fill(items: List<Filling>): List<String> = call {
        val tokens = historyTokens()
        val ids = items.map { item ->
            val src = normalizeId(item.src) ?: deviceId
            val member = st.members[src]
            val text = Clip(
                id = newId(), ts = item.at, src = src, kind = ClipKind.TEXT, body = ClipText(item.text), groupId = group.id, receivedAt = item.at,
                sourceName = member?.name, sourcePlatform = member?.platform, historyFor = tokens, app = Clip.validApp(item.app),
            )
            val c = if (item.image == null) text else text.copy(
                kind = ClipKind.IMAGE, body = null, mime = item.mime, size = item.image.size.toLong(), sha = Hex.encode(Crypto.sha256(item.image)),
                w = item.width, h = item.height,
            ).also { store.writeFile(Persistence.blobFileName(it), item.image) }
            addToHistory(inFiles(c))
            c.id
        }
        drop(history.surplus())
        ids
    }

    /** So many short texts of this device, spread evenly over the last [days] days. */
    fun fill(count: Int, days: Int) {
        val now = clock()
        fill(List(count) { i -> Filling(now - i * (days * DAY / count), "filled ${i + 1} of $count, ${newId().take(8)}") })
    }

    // ---- backup (PROTOCOL §14.7) ----

    /**
     * Everything in the history but codes, sensitive text and what is too large to be a clip. As in the list, the same content counts
     * once: as its pinned copy, or else as the newest.
     */
    private fun backupItems(images: Boolean): List<Clip> =
        call { history.list.filter { it.pinnable && !it.localOnly && (if (it.isImage) images && store.hasFile(Persistence.blobFileName(it)) else true) } }
            .sortedByDescending { it.pinned }.distinctBy { ContentKey.of(it) ?: it.id }.sortedByDescending { it.orderingTs }

    private fun contents(items: List<Clip>): BackupContents = items.filter { it.isImage }.let { images ->
        BackupContents(items.size, items.count { it.pinned }, images.size, images.sumOf { it.size ?: 0L })
    }

    /** What a backup made now would hold. */
    fun backupContents(includeImages: Boolean = true): BackupContents = contents(backupItems(includeImages))

    /**
     * Writes a backup of the history, locked with [password], and returns what is in it. Runs on the caller's thread with one picture
     * in memory at a time; the caller closes [out]. [progress] goes from 0 to 1.
     */
    fun writeBackup(out: OutputStream, password: String, includeImages: Boolean = true, progress: (Float) -> Unit = {}): BackupContents {
        require(password.isNotEmpty()) { "a backup needs a password" }
        val members = call { HashMap(st.members) }
        // With the name each device has now.
        val items = backupItems(includeImages).map { c -> members[c.src]?.let { c.copy(sourceName = it.name, sourcePlatform = it.platform) } ?: c }
        val writer = BackupWriter(out, password)
        writer.begin(clock(), config.appVersion, config.platform, contents(items))
        fun weight(c: Clip) = 1024 + (c.size ?: c.body?.bytes?.toLong() ?: 0)
        val total = items.sumOf(::weight)
        var done = 0L
        val written = ArrayList<Clip>(items.size)
        for (c in items) {
            // A picture or a text that cannot be read any more, or was deleted meanwhile, does not cost the user the rest.
            val picture = if (c.isImage) picture(c) else null
            if ((picture ?: c.text) != null && writer.item(c, formats(c), picture)) written.add(c)
            done += weight(c)
            progress(done.toFloat() / total)
        }
        writer.end()
        return contents(written)
    }

    private fun picture(c: Clip): ByteArray? = image(c)?.takeIf { it.size.toLong() == c.size && Hex.encode(Crypto.sha256(it)) == c.sha }

    /**
     * Restores a backup that was checked. Runs on the caller's thread, item after item: when the file goes away half way, what was
     * restored stays, and the next time the rest is added. [progress] goes from 0 to 1.
     */
    fun restoreBackup(backup: Backup, progress: (Float) -> Unit = {}): RestoreResult {
        // What the history holds, by content; a pinned item stands for all with the same.
        val here = HashMap<String, String>()
        for (c in call { history.list.filter { it.pinnable } }.sortedByDescending { it.pinned }) ContentKey.of(c)?.let { here.putIfAbsent(it, c.id) }
        var added = 0
        var known = 0
        var skipped = 0
        backup.forEach(clock(), progress) { item ->
            val c = item?.clip
            val key = c?.let(ContentKey::of)
            if (c == null || key == null || c.isImage && item.picture == null) {
                skipped++
                return@forEach
            }
            val id = restore(item, here[key])
            if (id == null) known++ else {
                added++
                here[key] = id
            }
        }
        call { prune() }
        return RestoreResult(added, known, skipped)
    }

    /** Adds an item of a backup and returns its id, or null when it is here already: with its own id, or as [twin] with the same content. */
    private fun restore(item: BackupItem, twin: String?): String? {
        val c = item.clip
        val picture = item.picture
        val there = call { (history[c.id] ?: twin?.let { history[it] })?.also { if (c.pinned) pinRestored(it, c) } != null }
        if (there) return null
        // Encrypting and writing a picture takes a moment, so it does not happen on the engine thread.
        if (picture != null) store.writeFile(Persistence.blobFileName(c), picture)
        return call {
            if (history.contains(c.id)) return@call null // it came from another device meanwhile
            // The user deleted it on some device, and restoring it is the newer wish.
            val fresh = if (tombstones.contains(c.id)) renamed(c, picture).also { store.delete(Persistence.blobFileName(c)) } else c
            val restored = withPendingChanges(fresh.copy(groupId = group.id, historyFor = historyTokens(), restoredAt = clock(),
                imageText = if (readsImageText) c.imageText else null)).let { inFiles(it.copy(keptHere = !it.pinned), item.formats) }
            addToHistory(restored)
            // Pinned items go to the other devices like new snippets, the others stay here.
            online.values.forEach { sendClip(it, restored, live = false, item.formats) }
            restored.id
        }
    }

    /** [c] under an id that nobody has deleted, with its [picture], or with its formats and the picture it has as a link. */
    private fun renamed(c: Clip, picture: ByteArray?): Clip {
        val fresh = inFiles(c.copy(id = newId(), body = c.text?.let { ClipText(it) }, pinTs = if (c.pinned) clock() else c.pinTs, renewed = true), formats(c))
        if (picture != null) store.writeFile(Persistence.blobFileName(fresh), picture)
        if (!c.hasLinkPicture) return fresh
        val moved = linkPicture(c)?.also { store.writeFile(Persistence.linkPictureFileName(fresh.id), it) }
        return if (moved != null) fresh else fresh.copy(linkPicture = null)
    }

    /**
     * A pinned item of a backup pins the one that is here; its folder counts like one from another device. Its keywords are for one that never
     * had any (PROTOCOL §15.2).
     */
    private fun pinRestored(here: Clip, c: Clip) {
        pin(listOf(here), true)
        if (c.folderTs > 0) passOnFolders(listOfNotNull(applyFolder(here.id, FolderChange(c.folder, c.folderTs))), from = null)
        if (c.keywordsTs > 0 && here.keywordsTs == 0L) passOnKeywords(listOfNotNull(applyKeywords(here.id, KeywordsChange(c.keywords, c.keywordsTs))), from = null)
    }

    fun setPaused(value: Boolean) = post {
        if (paused == value) return@post
        paused = value
        if (!running) return@post
        if (value) stopNetworking("shutdown") else {
            startNetworking()
            tick()
        }
    }

    /** Advertise pm=1 while the Add-device UI is visible (the platform layer re-registers DNS-SD). */
    fun setPairingMode(on: Boolean) = post { pairingMode = on }

    /** How many days text with links and images are kept, 0 for ever (PROTOCOL §14.1). */
    fun setRetention(textDays: Int, imageDays: Int = textDays) = post {
        if (textDays != retentionDays || imageDays != imageRetentionDays) forgetWhatWasTurnedDown()
        retentionDays = textDays
        imageRetentionDays = imageDays
        prune()
    }

    fun setSyncImages(on: Boolean) = post {
        if (on != syncImages) forgetWhatWasTurnedDown()
        syncImages = on
    }

    /** This device keeps other clips from now on, so what it left out counts again. */
    private fun forgetWhatWasTurnedDown() {
        passedOver.clear()
        compared.clear()
    }

    /** "Remove location from photos" (PROTOCOL §13.5), on by default. */
    fun setRemovesPhotoLocation(on: Boolean) { removesPhotoLocation = on }

    /**
     * "Search text in images" (PROTOCOL §13.4), on by default. Off: results stored here are deleted, results from other devices
     * are ignored, and sessions from now on do not offer imgtext1.
     */
    fun setReadsImageText(on: Boolean) = post {
        if (readsImageText == on) return@post
        readsImageText = on
        if (!on) history.list.filter { it.imageText != null }.forEach { replaceClip(it.copy(imageText = null)) }
    }

    /** Images of the current group that are stored here and were not read yet, newest first (PROTOCOL §13.4). */
    fun imagesWithoutText(limit: Int): List<Clip> = call {
        if (!readsImageText) return@call emptyList()
        history.list.asSequence()
            .filter { it.isImage && it.groupId == group.id && it.imageText == null && store.hasFile(Persistence.blobFileName(it)) }
            .take(limit).toList()
    }

    /** Images in which nothing was found count as not read again, after the languages to read changed (DESIGN §9.17). */
    fun forgetEmptyImageTexts() = post {
        history.list.filter { it.isImage && it.imageText == "" }.forEach { replaceClip(it.copy(imageText = null)) }
    }

    /** Stores what this device read in an image, and shares it (PROTOCOL §13.4). The first result of an image stays. */
    fun storeImageText(text: String, id: String) {
        val normalized = ImageText.normalize(text)
        post { keepImageTexts(listOf(id.lowercase() to normalized), from = null) }
    }

    /** What {clipboard} in a snippet stands for (PROTOCOL §13.7). */
    fun newestText(): String? = call {
        history.list.firstOrNull { it.groupId == group.id && it.isText && !it.snippet && !it.isCode && !it.isSensitive }?.text
    }

    /** "Open links from my devices" (PROTOCOL §13.2), on by default. */
    fun setOpensLinks(on: Boolean) = post { opens.opensLinks = on }

    /** Whether [peer] is connected and can be asked to open a link. */
    fun supportsOpen(peer: String): Boolean = call { online[peer]?.supportsOpen == true }

    /**
     * Asks a connected device to open a link (PROTOCOL §13.2). [completion] runs once, on the engine thread: with the device's
     * answer, or [OpenResult.FAILED] when none came in time or its session closed.
     */
    fun openLink(url: String, on: String, completion: (OpenResult) -> Unit) = post {
        val s = normalizeId(on)?.let { online[it] }
        if (s == null || !s.supportsOpen || !filePolicy(s.peerId).send) {
            completion(OpenResult.FAILED)
            return@post
        }
        val id = opens.send(url, s, completion)
        later(config.openTimeoutMs) { opens.expire(id) }
    }

    /** What became of an [EngineEvent.OpenRequest]. */
    fun answerOpen(id: String, result: OpenResult) = post { opens.answer(id, result) { online[it]?.takeIf { s -> s.supportsOpen } } }

    /** This device's battery in percent, or null without one (PROTOCOL §13.3). The engine decides when the others hear about it. */
    fun setBattery(level: Int?, charging: Boolean = false) = post {
        battery = level?.takeIf { it in 0..100 }?.let { Battery(it, charging) }
        online.values.forEach(::sendBattery)
    }

    /**
     * Forgets all back-off, dials every disconnected member at once and reports where each one stands (PROTOCOL §13.6): when all
     * are connected, or after 6 s. [completion] runs on the engine thread.
     */
    fun checkConnections(completion: (List<MemberCheck>) -> Unit) = post {
        val check = ConnectionCheck(completion)
        checks.add(check)
        if (!running || paused) {
            finishCheck(check)
            return@post
        }
        backoff.clear()
        tick()
        finishChecksWhenConnected()
        if (check in checks) later(config.checkTimeoutMs) { finishCheck(check) }
    }

    fun createTicket(): TicketInfo = call {
        val secret = Crypto.random(16)
        val hosts = config.localAddresses().toMutableList()
        // A joiner in the same tailnet can pair from another network (the node also listens on the LAN port).
        val tip = tailnetStatus.ip
        if (tailnetStatus.isRunning && tip != null && tip !in hosts) hosts.add(tip)
        val p = if (port > 0) port else config.port
        val uri = PairingUri(deviceId, st.deviceName, config.platform, hosts, p, secret)
        val expires = clock() + config.ticketLifetimeMs
        val info = TicketInfo(uri.build(), uri.link(), expires, hosts, p)
        ticket = Ticket(secret, expires, info)
        emit(EngineEvent.TicketCreated(info))
        info
    }

    fun cancelTicket() = post { ticket = null }

    /** Joiner: QR code / nearclip:// link. */
    fun joinWithUri(uri: PairingUri, extraEndpoints: List<Endpoint> = emptyList(), includeHistory: Boolean = true) = post {
        if (join != null) { emit(EngineEvent.PairFailed("busy", uri.name)); return@post }
        if (uri.inviterId == deviceId) { emit(EngineEvent.PairFailed("self", uri.name)); return@post }
        val targets = LinkedHashSet<Endpoint>()
        uri.hosts.forEach { h -> runCatching { Endpoint(h, uri.port) }.getOrNull()?.let { targets.add(it) } }
        discovered[uri.inviterId]?.endpoints?.let { targets.addAll(it) }
        targets.addAll(extraEndpoints)
        if (tailnetStatus.isRunning) {
            val id8 = uri.inviterId.replace("-", "").take(8)
            for (p in tailnetStatus.peers) {
                if (p.idPrefix == id8) runCatching { Endpoint(p.ip, uri.port) }.getOrNull()?.let { targets.add(it) }
            }
        }
        val candidates = candidatesFor(targets.toList())
        if (candidates.isEmpty()) { emit(EngineEvent.PairFailed("unreachable", uri.name)); return@post }
        val op = JoinOp("qr", uri.name, if (includeHistory) null else newId())
        join = op
        val me = ownRecord.copy(removed = false, historyToken = op.historyToken)
        io.execute { runJoin(op, candidates) { conn -> qrHandshake(op, conn, uri, me) } }
    }

    /** Joiner: numeric-comparison pairing with a nearby device or an explicit address. */
    fun pairWithCode(targets: List<Endpoint>, peerName: String? = null, includeHistory: Boolean = true) = post {
        if (join != null) { emit(EngineEvent.PairFailed("busy", peerName)); return@post }
        val candidates = candidatesFor(targets, fallback = true)
        if (candidates.isEmpty()) { emit(EngineEvent.PairFailed("unreachable", peerName)); return@post }
        val op = JoinOp("code", peerName, if (includeHistory) null else newId())
        join = op
        val me = ownRecord.copy(removed = false, historyToken = op.historyToken)
        io.execute { runJoin(op, candidates) { conn -> codeHandshake(op, conn, me) } }
    }

    private fun hasOthers(besides: String) = st.members.values.any { !it.removed && it.id != deviceId && it.id != besides }

    private fun pairingStart(id: String): PairingStart {
        val others = hasOthers(id)
        val known = st.members[id]?.takeIf { !it.removed } ?: return if (others) PairingStart.OFFER else PairingStart.JOIN
        if (missedRotation(known)) return PairingStart.OFFER
        return if (others) PairingStart.ASK else PairingStart.JOIN
    }

    fun confirmOffer(code: String) = post {
        join?.takeIf { it.sas == code }?.approval?.complete(true)
    }

    fun cancelJoin() = post {
        val op = join ?: return@post
        op.cancelled = true
        op.approval?.complete(false)
        join = null
        op.conn?.close()
    }

    /** Inviter: answer the pending code-pairing prompt. */
    fun answerPairPrompt(accept: Boolean) = post {
        val ci = codeInvite ?: return@post
        if (ci.prompt == null) return@post
        codeInvite = null
        ci.decision.complete(accept)
    }

    /** Dial a member session at an explicit address. */
    fun connect(endpoint: Endpoint) = post { dialMember(null, candidatesFor(listOf(endpoint), fallback = true)) }

    // ---- Remote connection (public) ----

    /** Whether this build can run the embedded Tailscale node. */
    val tailnetAvailable: Boolean get() = config.tailnet != null && TailnetBridge.available

    /** Remote connection on/off (the app persists the choice). The node runs only while networking runs. */
    fun setRemoteEnabled(on: Boolean) = post {
        if (remoteEnabled == on) return@post
        remoteEnabled = on
        if (on) startTailnetIfNeeded() else stopTailnet()
    }

    /** Phones can check Tailscale's status less often when no screen needs live updates. */
    fun setInteractive(value: Boolean) = post {
        if (interactive == value) return@post
        interactive = value
        if (tailnetPoll?.cancel(false) == true) scheduleTailnetPoll(tailnetGeneration)
    }

    /** Makes sure a Tailscale sign-in URL exists; completes with the fresh status. */
    fun tailnetLogin(): CompletableFuture<TailnetStatus> {
        val f = CompletableFuture<TailnetStatus>()
        post {
            if (tailnetServer == null) { f.complete(tailnetStatus); return@post }
            val gen = tailnetGeneration
            tailnetExec.execute {
                val st = TailnetBridge.login()
                post { if (gen == tailnetGeneration) applyTailnet(st) }
                f.complete(st)
            }
        }
        return f
    }

    /** Signs this device out of Tailscale (remote connection then needs a new sign-in). */
    fun tailnetLogout() = post {
        if (tailnetServer == null) return@post
        val gen = tailnetGeneration
        tailnetExec.execute {
            val st = TailnetBridge.logout()
            post { if (gen == tailnetGeneration) applyTailnet(st) }
        }
    }

    // ---- Nearby over Bluetooth (PROTOCOL §16.10) ----

    /** What to offer and to look for now. Null while syncing is paused or there is no other device. */
    fun nearbyPlan(): NearbyPlan? = call {
        val others = roster(deviceId).map { it.id }
        if (!running || paused || others.isEmpty()) null
        else NearbyPlan.of(group.key, clock(), deviceId, others, missing = others.filterTo(HashSet()) { it !in online },
            near = online.values.filter { it.route == PeerRoute.NEARBY }.mapTo(HashSet()) { it.peerId })
    }

    /** Connects the bridge of the app, which listens on [port] of the loopback address. Returns the port for the connections that others open. */
    internal fun setNearby(port: Int, token: String, met: (Int, String) -> Unit): Int = call {
        val ss = nearby.start(port, token, met)
        Thread({ acceptLoop(ss, PeerRoute.NEARBY) }, "nearclip-accept-bt").apply { isDaemon = true; start() }
        ss.localPort
    }

    /** Takes the bridge away, and the sessions that ran over it. */
    internal fun endNearby(token: String) = post {
        if (nearby.stop(token)) for (s in sessions.toList()) if (s.route == PeerRoute.NEARBY) s.close()
    }

    /** A member was seen over Bluetooth. One that has just come close is dialed as if it had been discovered on a network (PROTOCOL §4.5). */
    fun noteNearby(id: String) = post {
        if (id == deviceId || !isMember(id) || !nearby.note(id) || id in online) return@post
        later(if (deviceId < id) 0 else Nearby.TURN_MS) {
            if (id in online || !nearby.isClose(id)) return@later
            backoff.remove(id)
            dialMember(id, dialCandidates(id))
        }
    }

    /**
     * The device's network changed (Wi-Fi ↔ cellular, wake, back in the foreground): drop sessions that went
     * silent, forget back-off and redial now (PROTOCOL §4.5, §10.4). [netInfo] is the Android interface report
     * for the embedded node (tailnet/README.md). Sessions over Bluetooth have nothing to do with it (§16.10).
     */
    fun networkChanged(netInfo: String? = null) = networkChanged(netInfo, System.currentTimeMillis())

    /** [wall]: session activity is wall-clock time (MemberSession), independent of the engine clock. */
    internal fun networkChanged(netInfo: String?, wall: Long) = post {
        localAddresses = config.localAddresses()
        if (tailnetServer != null) {
            tailnetExec.execute { if (netInfo != null) TailnetBridge.setNetwork(netInfo) else TailnetBridge.networkChanged() }
        }
        if (!running || paused) return@post
        for (s in online.values.toList()) if (s.route != PeerRoute.NEARBY && wall - s.lastReceived > 20_000) s.close()
        backoff.clear()
        for (s in online.values) s.sendJson(Msg.PING)
        tick()
    }

    fun onServiceDiscovered(d: DiscoveredService) = post {
        if (d.id == deviceId) return@post
        val prev = discovered.put(d.id, d)
        if (isReachable(d)) {
            if (prev == null || prev.groupTag != d.groupTag) backoff.remove(d.id)
            considerDial(d)
        }
    }

    fun onServiceLost(id: String) = post { discovered.remove(id.lowercase()) }

    fun clearDiscovered() = post { discovered.clear() }

    fun joinState(): JoinState? = call { join?.let { JoinState(it.kind, it.peerName, it.sas) } }

    fun log(message: String) = emit(EngineEvent.Log(message))

    // =====================================================================================
    // Engine thread plumbing
    // =====================================================================================

    private fun post(task: () -> Unit) {
        try {
            exec.execute { runTask(task) }
        } catch (_: RejectedExecutionException) {
        }
    }

    private fun <T> call(task: () -> T): T {
        if (Thread.currentThread() === engineThread) return task()
        val f = exec.submit(Callable { runTaskResult(task) })
        try {
            return f.get()
        } catch (e: ExecutionException) {
            throw e.cause ?: e
        } catch (e: InterruptedException) {
            Thread.currentThread().interrupt()
            throw RejectedExecutionException("interrupted")
        }
    }

    private fun runTask(task: () -> Unit) {
        try {
            task()
        } catch (t: Throwable) {
            log("internal error: ${t}")
        } finally {
            publish()
        }
    }

    private fun <T> runTaskResult(task: () -> T): T {
        try {
            return task()
        } finally {
            publish()
        }
    }

    private fun publish() {
        // The earlier history of another device comes by the thousand, and the app draws its list again for each snapshot (PROTOCOL §16.3).
        val now = System.nanoTime()
        if (now - published < PUBLISH_EVERY_MS * 1_000_000 && online.values.any { it.catchUp != null }) {
            if (!publishesLater) {
                publishesLater = true
                later(PUBLISH_EVERY_MS) { publishesLater = false }
            }
            return
        }
        published = now
        try { _state.value = buildSnapshot() } catch (_: Throwable) {}
    }

    internal fun scheduleForceClose(s: MemberSession, ms: Long) {
        try { exec.schedule({ s.close() }, ms, TimeUnit.MILLISECONDS) } catch (_: RejectedExecutionException) { s.close() }
    }

    /** Runs [task] on the engine thread after [ms]. */
    private fun later(ms: Long, task: () -> Unit) {
        try { exec.schedule({ runTask(task) }, ms, TimeUnit.MILLISECONDS) } catch (_: RejectedExecutionException) {}
    }

    private fun emit(e: EngineEvent) {
        try { listener?.invoke(e) } catch (_: Throwable) {}
        _events.tryEmit(e)
    }

    private val ownRecord: MemberRecord get() = st.members[deviceId] ?: freshOwnRecord(clock())

    private fun freshOwnRecord(now: Long) =
        MemberRecord(deviceId, st.deviceName, config.platform, config.model, config.appVersion, now, now, key = st.identity.key)

    /**
     * The time of a change made here: now, or right after the last one when that came from a clock that is ahead. It stays within what
     * the other devices take (PROTOCOL §0).
     */
    private fun timeOfChange(last: Long): Long = max(clock(), minOf(last, LATEST_TIME - 1) + 1)

    private fun ensureOwnRecord() {
        val now = clock()
        var rec = st.members[deviceId] ?: freshOwnRecord(now)
        if (rec.name != st.deviceName || rec.platform != config.platform || rec.app != config.appVersion ||
            rec.model != config.model || rec.key != st.identity.key || rec.removed || rec.updatedAt <= 0
        ) {
            rec = rec.copy(
                name = st.deviceName, platform = config.platform, app = config.appVersion, model = config.model,
                key = st.identity.key, removed = false, updatedAt = timeOfChange(rec.updatedAt),
            )
        }
        st.members[deviceId] = rec
    }

    private fun memberList(): List<MemberRecord> = st.members.values.sortedWith(compareBy({ it.addedAt }, { it.id }))

    /** Members as the others hear of them: without a key that is in doubt here (PROTOCOL §16.2). */
    private fun told(members: List<MemberRecord> = memberList()): List<MemberRecord> = members.map { if (it.id in st.doubted) it.copy(key = null) else it }

    /** What this device keeps about a member besides its record, once that is removed. */
    private fun forget(id: String) {
        st.endpoints.remove(id)
        st.added.remove(id)
        st.shown.remove(id)
        st.doubted.remove(id)
    }

    private fun buildSnapshot(): EngineSnapshot = EngineSnapshot(
        isReading = isReading,
        deviceId = deviceId,
        deviceName = st.deviceName,
        platform = config.platform,
        groupId = group.id,
        groupTag = group.tag,
        members = memberList(),
        online = online.keys.toSet(),
        clipReceiptPeers = online.values.filter { it.supportsClipReceipts }.map { it.peerId }.toSet(),
        lastSeen = HashMap(st.lastSeen),
        history = history.list,
        nearby = discovered.values.filter { it.groupTag != group.tag }
            .sortedWith(compareBy({ !it.pairingMode }, { it.name.lowercase() })),
        port = port,
        running = running,
        paused = paused,
        pairingMode = pairingMode,
        ticket = ticket?.info,
        prompt = codeInvite?.prompt,
        joining = join != null,
        addresses = localAddresses,
        routes = online.mapValues { it.value.route },
        remoteEnabled = remoteEnabled,
        tailnet = tailnetStatus,
        fileTransfers = fileTransfers.list(group.id, ::fileSession) { item ->
            filePolicy(item.peer).let { if (item.outgoing) it.send else it.receive }
        },
        repair = repairStates(clock()),
        waiting = st.members.keys.filter { !online.containsKey(it) && followsByItself(it) }.toSet(),
        openPeers = online.values.filter { it.supportsOpen && filePolicy(it.peerId).send }.map { it.peerId }.toSet(),
        batteries = HashMap(batteries),
        rules = st.rules.values.filter { !it.rule.isEmpty }.associate { it.device to it.rule },
        autoFolders = currentAutoFolders(),
        lacksHistory = ownRecord.historyToken != null,
        historyProgress = online.values.mapNotNull { it.catchUp?.progress }.filter { it.total > 0 }
            .reduceOrNull { a, b -> HistoryProgress(a.received + b.received, a.total + b.total) },
    )

    /**
     * Members that need pairing again (PROTOCOL §12.8), while they are not connected: they missed a key rotation this device
     * installed (after a grace period), or DNS-SD shows them with another group tag.
     */
    private fun repairStates(now: Long): Map<String, String> {
        val out = HashMap<String, String>()
        for (m in st.members.values) {
            if (m.id == deviceId || m.removed || online.containsKey(m.id)) continue
            val seen = discovered[m.id]?.takeIf { it.groupTag.isNotEmpty() && it.groupTag != group.tag }
            when {
                // A member that is handed the current key when it connects does not need pairing again (PROTOCOL §5.3, §16.2).
                seen != null -> if (!isReachable(seen) || !followsByItself(m.id)) out[m.id] = Repair.MISMATCH
                !followsByItself(m.id) && missedRotation(m) && now - st.rekeyedAt >= config.repairGraceMs -> out[m.id] = Repair.REKEY
            }
        }
        return out
    }

    /** This device installed a rotated key and [m] has not been connected since: it still has the old one. */
    private fun missedRotation(m: MemberRecord) =
        st.rekeyedAt > 0 && !m.removed && !online.containsKey(m.id) && (st.lastSession[m.id] ?: 0L) < st.rekeyedAt

    // ---- persistence ----

    /** Returns when all that has changed is on the disk. */
    internal fun save() = call { writeNow() }

    private fun markPersist() {
        persistDirty = true
        scheduleSave()
    }

    private fun scheduleSave() {
        if (saveTask != null) return
        saveTask = try {
            exec.schedule({ runTask { saveTask = null; writeNow(async = true) } }, 300, TimeUnit.MILLISECONDS)
        } catch (_: RejectedExecutionException) {
            null
        }
    }

    /**
     * Writes what has changed. The deletions go first, so that nothing that was deleted comes back when the rest fails, and the history of an older version
     * goes when all that was made from it is on the disk (PROTOCOL §7).
     */
    private fun writeNow(async: Boolean = false) {
        st.groupId = group.id
        st.groupKey = group.key
        val deletions = deletionPieces.takeChanges()
        val state = if (persistDirty) Persistence.stateJson(st, protector) else null
        val clips = clipPieces.takeChanges()
        val files = unsynced.toList()
        val old = hasOldFile
        persistDirty = false
        unsynced.clear()
        hasOldFile = false
        // Whoever waits for it also waits for what is still being written from before.
        if (async && deletions.isEmpty() && state == null && clips.isEmpty() && files.isEmpty() && !old) return
        val work = Runnable {
            try {
                deletions.forEach(deletionPieces::write)
                state?.let { store.write(Persistence.STATE, it) }
                store.sync(files)
                clips.forEach(clipPieces::write)
                if (old) store.remove(Persistence.HISTORY)
                // The text of a clip that was deleted while this ran.
                for (change in clips) for ((id, c) in change.records) if (Persistence.isLong(c) && id !in history) store.delete(Persistence.textFileName(id))
            } catch (e: Exception) {
                log("saving failed: ${e.message}")
                post {
                    deletionPieces.putBack(deletions)
                    clipPieces.putBack(clips)
                    unsynced.addAll(files)
                    if (state != null) persistDirty = true
                    if (old) hasOldFile = true
                    savesAgain = true
                }
            }
        }
        try {
            if (async) saver.execute(work) else saver.submit(work).get(10, TimeUnit.SECONDS)
        } catch (_: Exception) {
            work.run()
        }
    }

    // ---- history ----

    private fun addToHistory(c: Clip) {
        if (history.add(c)) scheduleSave()
    }

    /** Returns the ids of those that were there. */
    private fun removeFromHistory(ids: Collection<String>): List<String> {
        val gone = history.remove(ids)
        for (c in gone) Persistence.fileNames(c).forEach(store::delete)
        if (gone.isNotEmpty()) scheduleSave()
        return gone.map { it.id }
    }

    private fun replaceClip(updated: Clip) {
        history.replace(updated)
        scheduleSave()
    }

    /**
     * [c] with its formats and a long text in files next to it, so that they are not kept in memory (PROTOCOL §12.5, §7). On a full disk it does without the
     * formats, and the text stays in memory until there is room for it.
     */
    private fun inFiles(c: Clip, formats: Formats = Formats.NONE): Clip {
        fun keep(name: String, data: String?) = data != null && runCatching { store.writeFile(name, data.utf8, durable = false) }.isSuccess
        val out = if (formats.isEmpty) c else c.copy(hasHtml = keep(Persistence.htmlFileName(c.id), formats.html), hasRtf = keep(Persistence.rtfFileName(c.id), formats.rtf))
        val name = Persistence.textFileName(c.id)
        if (c.body?.isLong != true || !keep(name, c.text)) return out
        unsynced.add(name)
        return out.copy(body = c.body.inFile(Persistence.textIn(store, c.id)))
    }

    /** Clips ordered before this are not kept (PROTOCOL §14.1). */
    private fun retentionStart(image: Boolean, now: Long): Long =
        (if (image) imageRetentionDays else retentionDays).let { days -> if (days > 0) now - days * DAY else Long.MIN_VALUE }

    /** Drops clips on this device only. */
    private fun drop(ids: List<String>) {
        val gone = removeFromHistory(ids)
        if (gone.isNotEmpty()) emit(EngineEvent.ClipsDeleted(gone))
    }

    /** Codes and sensitive text whose time is over go from every device (PROTOCOL §11, §12.6). */
    private fun dropExpired(now: Long) {
        val expired = history.expired(now)
        if (expired.isNotEmpty()) applyDeletes(expired.map { Tombstone(it.id, now) }, from = null)
    }

    /** Goes through the whole history, so once a minute. After a new clip only the oldest can be too much. */
    private fun prune() {
        val now = clock()
        lastPrune = now
        dropExpired(now)
        drop(history.list.filter { !it.pinned && it.keptSince < retentionStart(it.isImage, now) }.map { it.id })
        drop(history.surplus())
        expireTombstones(now)
        if (st.clearMarker?.let { it.group != group.id || it.at < now - DELETIONS_KEPT } == true) {
            st.clearMarker = null
            markPersist()
        }
        val month = now - 30 * DAY
        if (st.pendingPins.values.removeAll { it.at < month } or st.pendingFolders.values.removeAll { it.at < month } or
            st.pendingKeywords.values.removeAll { it.at < month } or
            st.autoFolders.values.removeAll { it.rule.isDeleted && it.ts < now - DELETIONS_KEPT }) markPersist()
    }

    /** Deletions are remembered for a year (PROTOCOL §16.3), and of very many only the newest (§6.3). */
    private fun expireTombstones(now: Long) {
        tombstones.expire(now - DELETIONS_KEPT, MAX_TOMBSTONES)
        scheduleSave()
    }

    // =====================================================================================
    // Networking
    // =====================================================================================

    private fun startNetworking() {
        if (server == null) startListener()
    }

    private fun stopNetworking(reason: String) {
        try { server?.close() } catch (_: Exception) {}
        server = null
        stopTailnet()
        for (s in sessions.toList()) s.bye(reason)
        join?.let { op ->
            op.cancelled = true
            op.approval?.complete(false)
            op.conn?.close()
            join = null
            emit(EngineEvent.PairFailed("cancelled", op.peerName))
        }
        codeInvite?.let { ci ->
            codeInvite = null
            ci.decision.completeExceptionally(IOException("stopped"))
            ci.conn.close()
            if (ci.prompt != null) emit(EngineEvent.PairPromptDismissed)
        }
        discovered.clear()
    }

    private fun bind(p: Int): ServerSocket {
        val ss = ServerSocket()
        try {
            ss.reuseAddress = p != 0
            ss.bind(InetSocketAddress(p), 50)
            return ss
        } catch (e: IOException) {
            ss.close()
            throw e
        }
    }

    private fun startListener() {
        val ss = try {
            bind(config.port)
        } catch (e: IOException) {
            if (config.port != 0) {
                try { bind(0) } catch (e2: IOException) { log("listener failed: ${e2.message}"); null }
            } else {
                log("listener failed: ${e.message}")
                null
            }
        } ?: return
        server = ss
        port = ss.localPort
        Thread({ acceptLoop(ss) }, "nearclip-accept").apply { isDaemon = true; start() }
        emit(EngineEvent.Ready(port, group.id, group.tag))
        startTailnetIfNeeded()
    }

    /** [relayed]: what the connections run over when a bridge on this device passes them on. */
    private fun acceptLoop(ss: ServerSocket, relayed: PeerRoute? = null) {
        while (!ss.isClosed) {
            val sock = try { ss.accept() } catch (_: IOException) { break }
            if (!running || paused) {
                try { sock.close() } catch (_: Exception) {}
                continue
            }
            Conn.tune(sock)
            try {
                io.execute { serveIncoming(Conn(sock), relayed) }
            } catch (_: RejectedExecutionException) {
                try { sock.close() } catch (_: Exception) {}
            }
        }
    }

    // ---- Embedded Tailscale node ----

    private fun startTailnetIfNeeded() {
        val opts = config.tailnet ?: return
        if (!remoteEnabled || !running || paused || port <= 0) return
        val ss = tailnetServer ?: try {
            // Inbound tailnet connections arrive here from the bridge (loopback only).
            ServerSocket().apply { bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0), 50) }.also { s ->
                tailnetServer = s
                Thread({ acceptLoop(s, PeerRoute.REMOTE) }, "nearclip-accept-tailnet").apply { isDaemon = true; start() }
            }
        } catch (e: IOException) {
            applyTailnet(TailnetStatus(state = "error", error = e.message))
            return
        }
        val cfg = buildJsonObject {
            put("dir", opts.directory.absolutePath)
            put("deviceId", deviceId)
            put("deviceName", st.deviceName)
            putJsonArray("ports") { add(port) }
            put("forward", "127.0.0.1:${ss.localPort}")
            opts.controlUrl?.let { put("controlURL", it) }
            opts.logPath?.let { put("logPath", it) }
            if (opts.testMode) put("testMode", true)
        }
        tailnetGeneration++
        val gen = tailnetGeneration
        if (!tailnetStatus.isRunning) applyTailnet(TailnetStatus(state = "starting"))
        tailnetExec.execute {
            opts.directory.mkdirs()
            opts.netInfo?.invoke()?.let { TailnetBridge.setNetwork(it) }
            val status = TailnetBridge.start(cfg)
            post {
                if (gen == tailnetGeneration) {
                    applyTailnet(status)
                    scheduleTailnetPoll(gen)
                }
            }
        }
    }

    private fun stopTailnet() {
        val active = tailnetServer != null || tailnetStatus.state != "off"
        try { tailnetServer?.close() } catch (_: Exception) {}
        tailnetServer = null
        tailnetGeneration++
        tailnetPoll?.cancel(false)
        tailnetPoll = null
        if (!active) return
        try { tailnetExec.execute { TailnetBridge.stop() } } catch (_: RejectedExecutionException) {}
        applyTailnet(TailnetStatus.OFF)
    }

    private fun scheduleTailnetPoll(gen: Int) {
        val delay = when {
            interactive && tailnetStatus.isRunning -> 5_000L
            interactive -> 1_500L
            tailnetStatus.state == "starting" -> 5_000L
            else -> 20_000L
        }
        tailnetPoll = try {
            exec.schedule({
                runTask {
                    if (gen != tailnetGeneration || tailnetServer == null) return@runTask
                    tailnetPoll = null
                    tailnetExec.execute {
                        val status = TailnetBridge.status()
                        post {
                            if (gen == tailnetGeneration) {
                                applyTailnet(status)
                                scheduleTailnetPoll(gen)
                            }
                        }
                    }
                }
            }, delay, TimeUnit.MILLISECONDS)
        } catch (_: RejectedExecutionException) {
            null
        }
    }

    private fun applyTailnet(status: TailnetStatus) {
        val old = tailnetStatus
        tailnetStatus = status
        if (!old.sameEssentials(status)) emit(EngineEvent.TailnetChanged(status))
        // New ways to reach members (node came up, other nodes appeared): dial at once.
        val reach = if (status.isRunning) status.ip + "|" + status.peers.joinToString(",") { "${it.idPrefix}@${it.ip}" } else ""
        if (reach != tailnetReach) {
            tailnetReach = reach
            if (status.isRunning) {
                backoff.clear()
                tick()
            }
        }
    }

    /** A member that is only connected over Bluetooth is still dialed on networks (PROTOCOL §16.10). */
    private fun busy(pid: String): Boolean =
        online[pid].let { it != null && it.route != PeerRoute.NEARBY } || dialing.contains(pid) || sessions.any { it.peerId == pid && !it.closed && !it.welcomed }

    /** All ways to reach a member: the discovered service, remembered endpoints, its tailnet node and Bluetooth. */
    private fun dialCandidates(pid: String): List<DialCandidate> {
        val out = LinkedHashSet<Endpoint>()
        discovered[pid]?.takeIf { isReachable(it) }?.endpoints?.let { out.addAll(it) }
        st.endpoints[pid]?.let { out.addAll(it) }
        if (tailnetStatus.isRunning) {
            val id8 = pid.replace("-", "").take(8)
            for (p in tailnetStatus.peers) {
                if (p.idPrefix == id8) runCatching { Endpoint(p.ip, EngineConfig.TAILNET_PORT) }.getOrNull()?.let { out.add(it) }
            }
        }
        return candidatesFor(out.toList()) + listOfNotNull(if (pid in online) null else nearby.candidate(pid, deviceId))
    }

    /**
     * Direct candidates for LAN endpoints; tailnet endpoints go through the bridge proxy (and through the OS when
     * the Tailscale app itself is connected) and start a little later (PROTOCOL §10.3).
     */
    private fun candidatesFor(eps: List<Endpoint>, fallback: Boolean = false): List<DialCandidate> {
        val out = ArrayList<DialCandidate>()
        val ts = tailnetStatus
        var osTailnet: Boolean? = null
        for (e in eps.distinct()) {
            if (!TailnetAddress.contains(e.host)) {
                out.add(DialCandidate(e, e))
                continue
            }
            if (e.host == ts.ip) continue
            val pp = ts.proxyPort
            val token = ts.token
            if (ts.isRunning && pp != null && token != null) {
                out.add(DialCandidate(Endpoint("127.0.0.1", pp), e, "NCTN1 $token ${e.host}:${e.port}\n",
                    EngineConfig.TAILNET_DELAY_MS, PeerRoute.REMOTE))
            }
            if (osTailnet == null) osTailnet = config.localAddresses().any { TailnetAddress.contains(it) }
            if (osTailnet == true) out.add(DialCandidate(e, e, null, EngineConfig.TAILNET_DELAY_MS, PeerRoute.REMOTE))
        }
        if (out.isEmpty() && fallback && eps.isNotEmpty()) out.add(DialCandidate(eps[0], eps[0]))
        return out
    }

    private fun tick() {
        val now = clock()
        ticket?.let { t ->
            if (t.expiresAt <= now) {
                ticket = null
                emit(EngineEvent.TicketExpired)
            }
        }
        expireTransfers(now)
        fileTransfers.tick(group.id) { session, peer -> filePeer(session) && filePolicy(peer).receive }
        online.values.forEach(::sendBattery)
        val wall = System.currentTimeMillis()
        for (s in sessions.toList()) {
            if (s.closed) continue
            if (wall - s.lastSent >= config.keepAliveMs) s.sendJson(Msg.PING)
            val idle = if (s.route == PeerRoute.NEARBY) config.nearbyIdleTimeoutMs else config.idleTimeoutMs
            if (wall - s.lastReceived >= idle) {
                log("session ${s.shortPeer}: no traffic for ${idle / 1000} s, closing")
                s.close()
            }
        }
        dropExpired(now)
        if (now - lastPrune >= 60_000 || now < lastPrune) prune()
        pruneOldKeys()
        startNextCatchUp()
        if (savesAgain) {
            savesAgain = false
            scheduleSave()
        }
        if (!running || paused) return
        for (m in st.members.values.toList()) {
            if (m.id == deviceId || m.removed || busy(m.id)) continue
            val b = backoff[m.id]
            if (b != null && now < b.next) continue
            // Every known way to reach the member at once; the first connection wins (PROTOCOL §4.5).
            val targets = dialCandidates(m.id)
            if (targets.isEmpty()) continue
            val delay = b?.delay ?: config.dialIntervalMs
            backoff[m.id] = Backoff(now + delay, minOf(delay * 2, config.maxBackoffMs))
            dialMember(m.id, targets)
        }
    }

    private fun considerDial(d: DiscoveredService) {
        if (!running || paused || busy(d.id) || st.members[d.id]?.removed == true || d.endpoints.isEmpty()) return
        // A member with an old key does not recognize this device in discovery, so it will not dial first (§5.3).
        if (deviceId < d.id || d.groupTag != group.tag) {
            dialMember(d.id, dialCandidates(d.id))
        } else {
            try {
                exec.schedule({
                    runTask {
                        val d2 = discovered[d.id]
                        if (d2 != null && isReachable(d2) && !busy(d.id) && running && !paused) dialMember(d.id, dialCandidates(d.id))
                    }
                }, 3, TimeUnit.SECONDS)
            } catch (_: RejectedExecutionException) {
            }
        }
    }

    /** [with]: dial with an old key (PROTOCOL §5.3, §16.2); by default when the member is seen advertising it. */
    private fun dialMember(peerId: String?, targets: List<DialCandidate>, with: OldKey? = null) {
        // Bluetooth has no part in the race on the networks: somebody else can answer at an address that the member had, and would win it.
        val (near, others) = targets.partition { it.route == PeerRoute.NEARBY }
        if (peerId == null || !busy(peerId)) dial(peerId, others, with, dialing)
        if (peerId != null && near.isNotEmpty()) later(Nearby.DELAY_MS) {
            if (peerId !in calling && sessions.none { it.peerId == peerId && !it.closed }) dial(peerId, near, with, calling)
        }
    }

    /** [underway]: whoever is being dialed in the same way. */
    private fun dial(peerId: String?, targets: List<DialCandidate>, with: OldKey?, underway: HashSet<String>) {
        if (!running || paused || targets.isEmpty()) return
        var old = with
        if (peerId != null) {
            if (st.members[peerId]?.removed == true) return
            underway.add(peerId)
            if (old == null) old = oldKeysOf(peerId).firstOrNull { it.tag == discovered[peerId]?.groupTag }
        }
        val creds = if (old != null) Creds(old.tag, old.authKey, old) else Creds(group.tag, group.authKey, null)
        try {
            io.execute {
                var session: MemberSession? = null
                var mismatch = false
                try {
                    val (sock, cand) = Conn.race(targets, config.connectTimeoutMs, io)
                    session = clientMemberHandshake(Conn(sock), cand, creds)
                } catch (e: HandshakeError) {
                    mismatch = e.code == "group_mismatch"
                    log("dial ${peerId?.take(8) ?: targets.first().address}: ${e.code}")
                } catch (e: Exception) {
                    log("dial ${peerId?.take(8) ?: targets.first().address}: ${e.message ?: e.javaClass.simpleName}")
                }
                post {
                    if (peerId != null) underway.remove(peerId)
                    if (mismatch && peerId != null) checks.forEach { it.mismatched.add(peerId) }
                    if (session != null) attach(session) else if (mismatch && peerId != null) dialNext(peerId, old)
                }
            }
        } catch (_: RejectedExecutionException) {
            if (peerId != null) underway.remove(peerId)
        }
    }

    private fun clientMemberHandshake(conn: Conn, cand: DialCandidate, creds: Creds): MemberSession {
        try {
            conn.setReadTimeout(config.handshakeTimeoutMs)
            val eph = P256.generate()
            val nc = Crypto.random(16)
            val helloC = Hello.member(deviceId, creds.tag, eph.publicX963, nc)
            conn.write(helloC)
            val resp = HelloFrame(conn.read())
            if (resp.t == "error") throw HandshakeError(resp.code ?: "error")
            if (resp.t != "hello" || resp.mode != "member") throw HandshakeError("protocol")
            if (resp.version != 1L) throw HandshakeError("version")
            val pid = resp.id ?: throw HandshakeError("protocol")
            if (pid == deviceId) throw HandshakeError("self")
            if (resp.groupTag != creds.tag) throw HandshakeError("group_mismatch")
            val e = resp.ephemeral ?: throw HandshakeError("protocol")
            val z = P256.ecdh(eph.private, e)
            val th = Crypto.sha256(helloC, resp.raw)
            val okm = Crypto.hkdf(z, creds.authKey, concat("nearclip-session".utf8, th), 64)
            conn.setReadTimeout(SESSION_READ_TIMEOUT_MS)
            return MemberSession(this, conn, SecureChannel.fromOkm(okm, isClient = true), pid, isClient = true,
                clientId = deviceId, tag = creds.tag, Handshake(eph.private, e, th), dialed = cand.address, route = cand.route, old = creds.old)
        } catch (e: Exception) {
            conn.close()
            throw e
        }
    }

    private fun attach(s: MemberSession) {
        if (!running || paused || s.retired || (s.old == null && s.tag != group.tag)) {
            s.close()
            return
        }
        sessions.add(s)
        // Whoever does not read images here does not get results either (PROTOCOL §13.1).
        val features = if (readsImageText) Msg.FEATURES else Msg.FEATURES - Msg.IMAGE_TEXT
        val proof = s.proofOf(st.identity)
        if (s.old != null) {
            // Only this device's own record: the peer must not mix the current members into its old list (§5.3).
            s.sendJson(Msg.welcome(ownRecord, emptyList(), ownEndpoints(), features, proof, group.tag, moved = s.old.groupId != group.id))
            s.start()
            return
        }
        // Removal is decided after both welcomes are merged (PROTOCOL §4.3): a re-added device carries a newer
        // record of itself than a member that was offline while it was re-added.
        s.told = told()
        s.sendJson(Msg.welcome(ownRecord, s.told, ownEndpoints(), features, proof))
        s.start()
    }

    private fun ownEndpoints(): List<Endpoint> {
        if (port <= 0) return emptyList()
        val eps = config.localAddresses().mapNotNull { runCatching { Endpoint(it, port) }.getOrNull() }.toMutableList()
        val ip = tailnetStatus.ip
        if (tailnetStatus.isRunning && ip != null) eps.add(Endpoint(ip, EngineConfig.TAILNET_PORT))
        return eps
    }

    /** Keeps up to 6 LAN and 2 tailnet endpoints per member, newest first (PROTOCOL §4.5). */
    private fun rememberEndpoints(pid: String, eps: List<Endpoint>) {
        val merged = LinkedHashSet<Endpoint>()
        merged.addAll(eps)
        st.endpoints[pid]?.let { merged.addAll(it) }
        val list = (merged.filter { !TailnetAddress.contains(it.host) }.take(6) +
            merged.filter { TailnetAddress.contains(it.host) }.take(2)).toMutableList()
        if (st.endpoints[pid] != list) {
            st.endpoints[pid] = list
            markPersist()
        }
    }

    /** The ways to reach the peer that its welcome and this connection show. */
    private fun rememberEndpoints(s: MemberSession, welcome: JsonObject) {
        val addrs = welcome.arr("addrs")?.objects()?.mapNotNull { Endpoint.fromJson(it) }.orEmpty()
        val eps = ArrayList<Endpoint>()
        val dialed = s.dialed
        if (dialed != null) {
            eps.add(dialed)
        } else if (!s.isClient && !s.relayed) {
            // Never remember the loopback address of connections relayed by a bridge (PROTOCOL §10.1).
            val host = s.conn.remoteHost
            val p = addrs.firstOrNull()?.port
            if (host != null && p != null) runCatching { Endpoint(host, p) }.getOrNull()?.let { eps.add(it) }
        }
        eps.addAll(addrs)
        rememberEndpoints(s.peerId, eps)
    }

    // ---- incoming connections ----

    private fun reject(conn: Conn, code: String) {
        try { conn.write(Hello.error(code)) } catch (_: Exception) {}
        lingerClose(conn)
    }

    private fun lingerClose(conn: Conn) {
        try { conn.socket.shutdownOutput() } catch (_: Exception) {}
        try { exec.schedule({ conn.close() }, 2, TimeUnit.SECONDS) } catch (_: RejectedExecutionException) { conn.close() }
    }

    private fun serveIncoming(conn: Conn, relayed: PeerRoute?) {
        try {
            conn.setReadTimeout(config.handshakeTimeoutMs)
            val hello = try { HelloFrame(conn.read()) } catch (e: ProtocolException) { reject(conn, "bad_request"); return }
            if (hello.t != "hello") { reject(conn, "bad_request"); return }
            if (hello.version != 1L) { reject(conn, "version"); return }
            val pid = hello.id
            val e = hello.ephemeral
            if (pid == null || e == null || e.size != 65) { reject(conn, "bad_request"); return }
            if (pid == deviceId) { conn.close(); return }
            when {
                hello.mode == "member" -> serveMember(conn, hello, pid, e, relayed)
                // Anybody who is close can connect over Bluetooth. It is only for members (PROTOCOL §16.10).
                relayed == PeerRoute.NEARBY -> reject(conn, "bad_request")
                hello.mode == "pair-qr" -> servePairQr(conn, hello, pid, e)
                hello.mode == "pair-code" -> servePairCode(conn, hello, pid, e)
                else -> reject(conn, "bad_request")
            }
        } catch (e: Exception) {
            log("incoming connection ended: ${e.message ?: e.javaClass.simpleName}")
            conn.close()
        }
    }

    private fun serveMember(conn: Conn, hello: HelloFrame, pid: String, e: ByteArray, relayed: PeerRoute?) {
        val creds = call {
            if (!running || paused) return@call null
            val old = if (hello.groupTag == group.tag) null else oldKeysOf(pid).firstOrNull { it.tag == hello.groupTag }
            if (old != null) Creds(old.tag, old.authKey, old) else Creds(group.tag, group.authKey, null)
        } ?: run { conn.close(); return }
        if (hello.groupTag != creds.tag) { reject(conn, "group_mismatch"); return }
        val eph = P256.generate()
        val z = try { P256.ecdh(eph.private, e) } catch (_: Exception) { reject(conn, "bad_request"); return }
        val ns = Crypto.random(16)
        val helloS = Hello.member(deviceId, creds.tag, eph.publicX963, ns)
        conn.write(helloS)
        val th = Crypto.sha256(hello.raw, helloS)
        val okm = Crypto.hkdf(z, creds.authKey, concat("nearclip-session".utf8, th), 64)
        conn.setReadTimeout(SESSION_READ_TIMEOUT_MS)
        val s = MemberSession(this, conn, SecureChannel.fromOkm(okm, isClient = false), pid, isClient = false,
            clientId = pid, tag = creds.tag, Handshake(eph.private, e, th), dialed = null, relayed = relayed != null,
            route = relayed ?: if (TailnetAddress.contains(conn.remoteHost)) PeerRoute.REMOTE else PeerRoute.LAN, old = creds.old)
        post { attach(s) }
    }

    // =====================================================================================
    // Session callbacks (called from session threads)
    // =====================================================================================

    internal fun onSessionMessage(s: MemberSession, obj: JsonObject): BlobAssembly? = call {
        if (s.closed || s.retired) return@call null
        if (s.old != null) {
            onOldKeyMessage(s, s.old, obj)
            return@call null
        }
        if (s.tag != group.tag) {
            s.close()
            return@call null
        }
        val t = obj.str("t")
        if (t == null) {
            s.close()
            return@call null
        }
        when (t) {
            "ping" -> {
                s.sendJson(Msg.PONG)
                askOthers(s)
                null
            }
            "pong" -> { s.pong(); null }
            "bye" -> {
                handleBye(s, obj.str("reason") ?: "shutdown")
                null
            }
            else -> if (!s.welcomed) {
                if (t == "welcome") handleWelcome(s, obj) else {
                    log("session ${s.shortPeer}: expected welcome, got ${t}")
                    s.close()
                }
                null
            } else if (s.awaitsKey) {
                if (t == "rekey" || t == "group_merge") handleNewKey(s, obj)
                null
            } else {
                when (t) {
                    "rekey", "group_merge" -> { handleNewKey(s, obj); null }
                    "clip" -> handleClip(s, obj)
                    "clip_receipt" -> { handleClipReceipt(s, obj); null }
                    "inv" -> { handleInventory(s, obj); null }
                    "want" -> { handleWant(s, obj); null }
                    "del" -> { applyDeletes(parseIdTs(obj, "items"), s); null }
                    "clear" -> { handleClear(s, obj); null }
                    "pin" -> { handlePin(s, obj); null }
                    "members" -> { mergeMembers(parseMembers(obj), s); null }
                    "file_offer", "file_pull", "file_status", "file_pause" -> {
                        if (filePeer(s)) {
                            val policy = filePolicy(s.peerId)
                            fileTransfers.message(obj, s, group.id, policy.send, policy.receive)
                        }
                        null
                    }
                    "incoming" -> { handleIncoming(s, obj); null }
                    "open", "open_result", "status", "imgtext", "folder", "title", "rules", "keywords", "linkpic", "autofolders" -> {
                        if (online[s.peerId] === s) handleDeviceMessage(s, t, obj)
                        null
                    }
                    "want_days", "days", "day", "wanted" -> {
                        if (online[s.peerId] === s && s.supportsDays) handleDaysMessage(s, t, obj)
                        null
                    }
                    "error" -> { log("peer ${s.shortPeer} error: ${obj.str("code")} ${obj.str("msg") ?: ""}"); null }
                    else -> null
                }
            }
        }
    }

    internal fun onBlobComplete(s: MemberSession, asm: BlobAssembly) {
        val c = asm.clip
        val name = Persistence.blobFileName(c)
        try {
            if (!call { takesImage(s, c, asm.live).also { if (!it) s.arriving.remove(c.id) } }) return
            // Encrypting and writing a picture takes a moment, so it does not happen on the engine thread.
            store.writeFile(name, asm.file.readBytes())
            call {
                s.arriving.remove(c.id)
                if (takesImage(s, c, asm.live)) acceptClip(c, Formats.NONE, asm.live, s)
                if (c.id !in history) store.delete(name)
            }
        } catch (e: IOException) {
            log("cannot store image: ${e.message}")
            onBlobDropped(s, c.id, "corrupt")
        } catch (_: RejectedExecutionException) {
        } finally {
            asm.file.delete()
        }
    }

    /** Whether an image that has come is still wanted. The settings can have changed while it was on its way. */
    private fun takesImage(s: MemberSession, c: Clip, live: Boolean): Boolean {
        val known = s.retired || c.id in history || c.id in tombstones
        val refused = if (known) null else refusal(c)
        val cleared = clearMarker()?.let { c.orderingTs <= it.at && !c.pinned } == true
        if (!known && refused == null && !cleared && canReceive(c) && inHistoryScope(c, s, live) && !passesOver(c)) return true
        dropTransfer(c.id, s, "cancelled")
        if (refused != null) refuse(s, c, refused)
        return false
    }

    /** Reader thread: another chunk of a live image arrived (PROTOCOL §6.6). */
    internal fun onBlobProgress(s: MemberSession, clipId: String, received: Long) = post { noteProgress(clipId, received, s) }

    /** Reader thread: the session dropped an image transfer (bad chunk, checksum mismatch, too many at once). */
    internal fun onBlobDropped(s: MemberSession, clipId: String, reason: String) = post {
        if (s.arriving.remove(clipId)) s.missing.add(clipId)
        dropTransfer(clipId, s, reason)
    }

    /** Writer thread: the last chunk of an image is out. What the image says follows it (PROTOCOL §13.4). */
    internal fun onBlobSent(s: MemberSession, clipId: String) = post { history[clipId]?.let { sendImageTexts(s, listOf(it)) } }

    internal fun onSessionClosed(s: MemberSession) = post {
        fileTransfers.disconnected(s)
        opens.disconnected(s)
        sessions.remove(s)
        for (id in transfers.filterValues { s.sid in it.sessions }.keys.toList()) dropTransfer(id, s, "disconnected")
        if (online[s.peerId] === s) {
            online.remove(s.peerId)
            forgetBattery(s.peerId)
            st.lastSeen[s.peerId] = clock()
            markPersist()
            emit(EngineEvent.PeerDown(s.peerId))
            // Reconnect soon: the lower id first, the other side a little later (fewer duplicate sessions).
            if (running && !paused && st.members[s.peerId]?.removed != true) {
                val delay = if (deviceId < s.peerId) 1_000L else 4_000L
                backoff[s.peerId] = Backoff(clock() + delay, config.dialIntervalMs)
            }
        }
        endCatchUp(s)
    }

    private fun handleBye(s: MemberSession, reason: String) {
        if (reason == "removed") leave("removed", announce = false)
        s.close()
    }

    private fun handleWelcome(s: MemberSession, obj: JsonObject) {
        val device = MemberRecord.fromJson(obj.obj("device"))?.copy(id = s.peerId)
        if (device == null) {
            log("session ${s.shortPeer}: malformed welcome")
            s.close()
            return
        }
        s.supportsFiles = obj.arr("features")?.any { (it as? JsonPrimitive)?.content == "file1" } == true
        s.supportsFileWindow = obj.arr("features")?.any { (it as? JsonPrimitive)?.content == "filewindow1" } == true
        s.supportsPolicies = obj.arr("features")?.any { (it as? JsonPrimitive)?.content == "policy1" } == true
        val features = obj.arr("features")?.mapNotNull { (it as? JsonPrimitive)?.contentOrNull }.orEmpty()
        s.supportsFreshHistory = "freshhistory1" in features
        s.supportsClipReceipts = "clipreceipt1" in features
        s.supportsMerge = "merge1" in features
        s.supportsRekey = obj.arr("features")?.any { (it as? JsonPrimitive)?.content == "rekey1" } == true
        s.supportsClear = "clear1" in features
        s.supportsRefusals = "receipt2" in features
        s.supportsPins = "pin1" in features
        s.supportsFileClip = "fileclip1" in features
        s.supportsOpen = "open1" in features
        s.supportsStatus = "status1" in features
        s.supportsImageText = Msg.IMAGE_TEXT in features
        s.supportsFolders = "folder1" in features
        s.supportsTitles = "title1" in features
        s.supportsRules = "rules1" in features
        s.supportsKeywords = "keyword1" in features
        // Both wait for a network (PROTOCOL §16.10).
        s.supportsLinkPictures = "linkpic1" in features && s.route != PeerRoute.NEARBY
        s.supportsDays = "days1" in features && s.route != PeerRoute.NEARBY
        s.supportsAutoFolders = "autofolder1" in features
        s.take(obj.str("proof"))
        s.welcomed = true
        if (s.route == PeerRoute.NEARBY) nearby.met(s)
        rememberEndpoints(s, obj)
        val theirs = parseMembers(obj) + device
        mergeMembers(theirs, s)
        if (s.closed || s.tag != group.tag) return
        if (st.members[s.peerId]?.removed == true) {
            s.bye("removed")
            return
        }
        // It has another key by now and gives it to this device, which then connects again (PROTOCOL §16.2).
        if (obj.str("gt")?.let { it != group.tag } == true) {
            awaitKey(s)
            return
        }
        noteShown(s, device.key)
        if (!registerOnline(s)) return
        backoff.remove(s.peerId)
        // What has changed since the welcome of this side only went to those that were connected already (PROTOCOL §4.4).
        val news = told().filter { it !in s.told && it !in theirs }
        s.told = emptyList()
        if (news.isNotEmpty()) s.sendJson(Msg.members(news))
        sendBattery(s)
        // Before anything that a rule may keep from a device (PROTOCOL §14.5).
        if (s.supportsRules && st.rules.isNotEmpty()) s.sendJson(Msg.rules(st.rules.values.toList()))
        if (s.supportsAutoFolders && st.autoFolders.isNotEmpty()) s.sendJson(Msg.autoFolders(st.autoFolders.values.toList()))
        sendInventory(s)
        if (s.route != PeerRoute.NEARBY) fileTransfers.connected(s, group.id, ::mayOffer)
        finishChecksWhenConnected()
    }

    /** Copied here a moment ago, before the other device was connected. It belongs on the other clipboards like any copy. */
    private fun isJustCopied(c: Clip): Boolean {
        val (id, at) = lastCopy ?: return false
        return id == c.id && at == st.newestLocalTs && clock() - at < config.liveRetryMs
    }

    private fun registerOnline(s: MemberSession): Boolean {
        followed(s.peerId)
        val existing = online[s.peerId]
        if (existing != null && existing !== s && !existing.closed) {
            // PROTOCOL §4.4: keep the session whose client has the smaller deviceId. One on a network always takes the place of one over Bluetooth (§16.10).
            val isOtherWay = (existing.route == PeerRoute.NEARBY) != (s.route == PeerRoute.NEARBY)
            // The same one has called twice over Bluetooth. The one that was called tells connections apart by who calls, and has ended the first one by now.
            val isAgain = !isOtherWay && s.route == PeerRoute.NEARBY && s.clientId == existing.clientId
            if (if (isOtherWay) existing.route == PeerRoute.NEARBY else isAgain || s.clientId < existing.clientId) {
                online[s.peerId] = s
                s.registered = true
                existing.registered = false
                if (isAgain) existing.close() else existing.bye("duplicate")
                st.lastSession[s.peerId] = clock()
                markPersist()
                if (isOtherWay) st.members[s.peerId]?.let { emit(EngineEvent.PeerUp(it, s.route)) }
                return true
            }
            s.bye("duplicate")
            // Who calls over Bluetooth has lost the other connection. As long as this side has not noticed that, it would turn all the calls away.
            if (isOtherWay && !s.isClient) prove(existing)
            return false
        }
        online[s.peerId] = s
        s.registered = true
        st.lastSeen[s.peerId] = clock()
        st.lastSession[s.peerId] = clock()
        markPersist()
        val rec = st.members[s.peerId]
        if (rec != null) emit(EngineEvent.PeerUp(rec, s.route))
        return true
    }

    /** Asks whether somebody is still at the other end. A connection on which nobody answers is over. */
    private fun prove(s: MemberSession) {
        val asked = System.currentTimeMillis()
        s.sendJson(Msg.PING)
        later(Nearby.PROOF_MS) {
            if (s.closed || s.lastReceived >= asked) return@later
            log("session ${s.shortPeer}: no answer, closing")
            s.close()
        }
    }

    /**
     * Each device counts the time until its next ping by itself (PROTOCOL §3), and each ping wakes a phone that sleeps. The time starts again with the answer to a ping from
     * here. So when one device pings, the others are asked right away, and after that all of them need the phone at the same moment.
     */
    private fun askOthers(s: MemberSession) {
        val wall = System.currentTimeMillis()
        for (other in online.values) if (other !== s && wall - other.lastReceived >= config.keepAliveMs / 3) other.sendJson(Msg.PING)
    }

    /**
     * Active members, this device included. A device that is pairing from another group ([besides]) does not count as one,
     * whatever an old record here says (PROTOCOL §5.3).
     */
    private fun roster(besides: String? = null) = memberList().filter { !it.removed && it.id != besides }

    /** This side's list is still what the two people were shown. */
    private fun rosterMatches(pid: String, local: List<MemberRecord>): Boolean {
        val now = roster(pid)
        return now.size == local.size && local.all { m -> now.any { it.id == m.id && it.name == m.name } }
    }

    private fun validMerge(pid: String, local: List<MemberRecord>, other: List<MemberRecord>, tokens: Boolean): Boolean =
        rosterMatches(pid, local) && other.any { it.id == pid } && other.none { it.id == deviceId } &&
            other.distinctBy { it.id }.size == other.size &&
            other.all { !it.removed && (!tokens || !it.historyToken.isNullOrBlank()) }

    /** Whether this device can still take the offer it was shown. */
    private fun canAccept(pid: String, p: Proposal) =
        if (p.merging) validMerge(pid, p.local, p.other, tokens = false) else p.rejoining || !hasOthers(pid)

    /**
     * Moves this device into another group: one its user approved, or one a member of its group approved for all of them. With [distribute] the members that are
     * connected move, too. [isAgreed]: somebody was removed here, and the [members] are the ones that both sides know ([agreed]).
     */
    private fun installMerge(id: String, key: ByteArray, members: List<MemberRecord>, distribute: Boolean, isAgreed: Boolean = false) {
        val next = members.associateByTo(LinkedHashMap()) { it.id }
        if (id == group.id || next.size != members.size || key.size != 32 || next[deviceId]?.removed != false) return
        val old = roster()
        val now = clock()
        val gone = old.map { it.id }.filterTo(HashSet()) { next[it]?.removed == true }
        // Once somebody was removed, the ones that were not added here can be made up (PROTOCOL §16.2).
        val areSure = gone.isEmpty() && !isAgreed
        for (m in old) {
            val there = next[m.id]
            if (there == null && (areSure || m.id in st.added)) {
                // Added to the old group while the approving device was away: they come along, for new copies only.
                next[m.id] = m.copy(historyToken = newId(), addedAt = now, updatedAt = timeOfChange(m.updatedAt), key = m.key.takeIf { areSure } ?: keyWhenPaired(m.id))
            } else if (there != null && (areSure || m.id in st.shown)) {
                next[m.id] = withKey(there, m)
            }
        }
        val left = group
        // They are who they were in the old group.
        val added = st.added.filterKeys { next[it]?.removed == false }
        val shown = st.shown.filter { next[it]?.removed == false }
        val doubted = st.doubted.filterKeys { next[it]?.removed == false }
        switchGroup(Group(id, key, now), leaving = OldKey(left.id, left.tag, left.authKey, now,
            waiting = old.map { it.id }.filterTo(HashSet()) { it != deviceId && next[it]?.removed == false }, members = old.mapTo(HashSet()) { it.id }, gone = gone))
        st.added.putAll(added)
        st.shown.addAll(shown)
        st.doubted.putAll(doubted)
        st.members.clear()
        st.members.putAll(next)
        ensureOwnRecord()
        pruneOldKeys()
        pruneRules()
        markPersist()
        writeNow()
        if (distribute) {
            val message = Msg.newKey(left.tag, group, told(members), merge = true)
            for (s in online.values) if (s.supportsMerge && isWhoItSays(s)) s.sendJson(message)
        }
        for (s in sessions.toList()) { s.retired = true; s.bye("rekey") }
        dialing.clear()
        calling.clear()
        backoff.clear()
        emit(EngineEvent.MembersChanged(memberList()))
        publish()
    }

    // ---- a new key for the group (PROTOCOL §11, §16.2) ----

    /**
     * Another [key] for the group, whose members are the ones here now. The last one is kept for those that are away. [gone]: who was removed. The members that
     * are connected get the key at once, apart from [source], which has it.
     *
     * Nobody gets it at once when it comes from a device that was away itself or goes to one ([late]): whoever was removed has had time to connect here as
     * somebody else. The others come back and show who they are.
     */
    private fun changeKey(key: ByteArray, gone: Set<String>, source: MemberSession? = null, late: Boolean = false) {
        val last = group
        group = Group(last.id, key, last.createdAt)
        st.rekeyedAt = clock()
        st.oldKeys = (st.oldKeys.filter { it.tag != last.tag && it.tag != group.tag } +
            OldKey(last.id, last.tag, last.authKey, st.rekeyedAt, waiting = roster(deviceId).mapTo(HashSet()) { it.id }, gone = gone)).takeLast(OldKey.MOST)
        pruneOldKeys()
        markPersist()
        // It is stored before anybody else hears of it.
        writeNow()
        val message = Msg.newKey(last.tag, group, told(), merge = false)
        for ((id, s) in online) {
            if (s !== source) {
                if (late || !s.supportsRekey || !isWhoItSays(s)) continue
                s.sendJson(message)
            }
            // The others have missed it (PROTOCOL §12.8).
            st.lastSession[id] = st.rekeyedAt
        }
        markPersist()
        for (s in sessions.toList()) {
            s.retired = true
            s.bye(if (st.members[s.peerId]?.removed == true) "removed" else "rekey")
        }
        backoff.clear()
        publish()
    }

    // ---- who a member is (PROTOCOL §16.2) ----

    /** The keys by which a member can show who it is: the one that is known, unless that is in doubt, and the one from when it was paired with this device. */
    private fun keysOf(id: String): List<String> = listOfNotNull(st.members[id]?.key.takeIf { id !in st.doubted }, keyWhenPaired(id))

    /** The key of a member when it was paired with this device, or null when it had none or was paired with another one. */
    private fun keyWhenPaired(id: String): String? = st.added[id]?.ifEmpty { null }

    /** This very device was paired with [id]. Nothing is more certain than the key it had then. */
    private fun notePaired(id: String, key: String?) {
        st.added[id] = key.orEmpty()
        st.doubted.remove(id)
        if (key != null) st.shown.add(id)
    }

    /**
     * The member [r] of a record or a list, with the key that counts: the one that [known] has shown itself, or else the one that comes. Versions before 1.9 leave
     * it out.
     */
    private fun withKey(r: MemberRecord, known: MemberRecord): MemberRecord {
        if (known.key == null || r.key == known.key) return r
        if (r.key == null || r.id in st.shown) return r.copy(key = known.key)
        st.doubted[r.id] = clock()
        return r
    }

    /**
     * The peer says that [key] is the one of its identity, on a session with the current key of the group. Once it has shown that, no record brings another one. When
     * it takes the place of another one, either the device was set up anew, or somebody who still is in the group speaks for it and wants to come back as this device
     * after its own removal. Nobody can tell, so it is not given a key of the group by itself until it has been the same one for a while.
     */
    private fun noteShown(s: MemberSession, key: String?) {
        val m = st.members[s.peerId]?.takeIf { key != null && s.hasShown(key) } ?: return
        val now = clock()
        when {
            m.key != null && m.key != key -> st.doubted[m.id] = now
            st.doubted[m.id]?.let { abs(now - it) > DOUBT_MS } == true -> st.doubted.remove(m.id)
            m.id in st.shown -> return
        }
        st.shown.add(m.id)
        st.members[m.id] = m.copy(key = key)
        markPersist()
    }

    /** Whether the peer is the member it says it is, as far as this device can tell: it has shown it, or the key of its identity is not known here. */
    private fun isWhoItSays(s: MemberSession): Boolean =
        st.members[s.peerId]?.let { m -> !m.removed && (m.key == null || keysOf(m.id).any(s::hasShown)) } == true

    /** The peer has another key and gives it to this device. Meanwhile it does not count as connected. */
    private fun awaitKey(s: MemberSession) {
        s.awaitsKey = true
        later(KEY_TIMEOUT_MS) { if (s.awaitsKey) s.close() }
    }

    /**
     * Another key for this group, or the one of a group this device moves to (PROTOCOL §5.3, §11, §16.2). It comes from a member of the group with that key, which
     * has shown who it is there.
     */
    private fun handleNewKey(s: MemberSession, obj: JsonObject) {
        val late = s.awaitsKey
        if (!late && online[s.peerId] !== s || obj.str("previous") != s.tag) return
        val key = B64u.decodeOrNull(obj.str("key"))?.takeIf { it.size == 32 } ?: return
        val id = normalizeId(obj.str("groupId")) ?: return
        val list = parseMembers(obj).associateBy { it.id }
        val merge = id != group.id
        // When both have left the group of the old key for the same one, it comes as a group_merge as well.
        val fits = if (obj.str("t") == "group_merge") merge || s.old != null else !merge
        if (!fits || list.size > MAX_MEMBERS || listOf(deviceId, s.peerId).any { list[it]?.removed != false }) return
        if (list[s.peerId]?.key?.let(s::hasShown) == false) return
        s.awaitsKey = false
        if (s.old != null) {
            takeOtherKey(s, s.old, Group(id, key, clock()), list, merge)
            return
        }
        // Versions before 1.9 leave the keys of the members out.
        if (late) forgetKeys(areListed = list[s.peerId]?.key != null)
        if (merge) {
            installMerge(id, key, list.values.toList(), distribute = false)
        } else {
            val before = roster(deviceId)
            takeMembers(list)
            changeKey(key, removedOf(before), source = s, late)
            settleMembers(before)
        }
    }

    private fun removedOf(members: List<MemberRecord>): Set<String> = members.map { it.id }.filterTo(HashSet()) { st.members[it]?.removed == true }

    /**
     * This device was away. Whoever was removed meanwhile can have told and shown it anything about the keys of the others, so only those in the list count that
     * comes now, if it has any ([areListed]).
     */
    private fun forgetKeys(areListed: Boolean) {
        st.shown.clear()
        if (!areListed) return
        st.doubted.clear()
        st.members.replaceAll { id, m -> if (id == deviceId) m else m.copy(key = null) }
    }

    /**
     * The members are the ones in the [list] that has come with a key. Somebody who was removed can have told this device anything before it heard of that: that
     * there is one more, or that it was added again itself. So the list counts, whatever the times in the records say. Only the members that this very device was
     * paired with stay, with the key they had then.
     */
    private fun takeMembers(list: Map<String, MemberRecord>) {
        val next = LinkedHashMap<String, MemberRecord>()
        for ((id, known) in st.members) if (id !in list) {
            if (known.removed) next[id] = known else if (id in st.added) next[id] = known.copy(key = keyWhenPaired(id))
        }
        for ((id, r) in list) {
            val known = st.members[id]
            next[id] = when {
                id == deviceId -> ownRecord
                known == null -> r
                r.removed -> r.copy(updatedAt = max(r.updatedAt, if (known.removed) known.updatedAt else timeOfChange(known.updatedAt)))
                else -> withKey(r, known)
            }
        }
        st.members.clear()
        st.members.putAll(next)
    }

    /** What follows when the members are others than [before]. */
    private fun settleMembers(before: List<MemberRecord>) {
        val known = before.mapTo(HashSet()) { it.id }
        // Whoever is new here has the current key (PROTOCOL §12.8).
        for (m in roster(deviceId)) if (m.id !in known) st.lastSession[m.id] = clock()
        for (id in known) if (!isMember(id)) forget(id)
        markPersist()
        pruneRules()
        emit(EngineEvent.MembersChanged(memberList()))
    }

    /**
     * Both sides have had a new key since the one of the session, and this one takes the [other] (PROTOCOL §16.2). With [merge] it is the one of another group. Each
     * of them can have been told things by the devices that the other one had removed, so only those stay on whom both agree. Such a device can also know the key that
     * has just come, whatever the list says about it, so the key is changed once more.
     */
    private fun takeOtherKey(s: MemberSession, old: OldKey, other: Group, list: Map<String, MemberRecord>, merge: Boolean) {
        val gone = goneSince(old)
        val before = roster(deviceId)
        // When the others have only moved to another group, nobody was removed here who could have a part in that.
        val isMove = merge && gone.isEmpty()
        val members = if (isMove) list.values.toList() else agreed(list, s.peerId, gone, merge)
        forgetKeys(areListed = true)
        if (merge) {
            installMerge(other.id, other.key, members, distribute = false, isAgreed = !isMove)
        } else {
            st.members.clear()
            members.associateByTo(st.members) { it.id }
            changeKey(other.key, removedOf(before), late = true)
        }
        // The peer has the key that has just come and none from before.
        followed(s.peerId)
        if (isMove) return
        changeKey(Crypto.random(32), gone, late = true)
        settleMembers(before)
    }

    /**
     * The members that are active here and in the [list] of the [giver], with the key that both know or else the one from when they were paired with this device, and
     * those that were paired with it. The others can be made up. Those of another group come back through the devices they were paired with.
     */
    private fun agreed(list: Map<String, MemberRecord>, giver: String, gone: Set<String>, merge: Boolean): List<MemberRecord> {
        // Who is only removed there is so here as well.
        val out = list.values.filterTo(ArrayList()) { it.removed && it.id !in st.members }
        out.add(if (merge) list.getValue(deviceId) else ownRecord)
        for (known in st.members.values) {
            if (known.id == deviceId) continue
            val r = list[known.id]
            val isOut = known.id in gone || r?.removed == true
            if (isOut || known.removed) {
                // It stays out on every device, also where the last one heard that it was added again. A merge forgets who was removed in the old group before.
                val latest = max(known.updatedAt, r?.updatedAt ?: 0)
                if (isOut || !merge) out.add(known.copy(removed = true, updatedAt = if (known.removed && r?.removed != false) latest else timeOfChange(latest)))
            } else if (r != null) {
                val key = if (known.id == giver) r.key else if (r.key == known.key && known.id !in st.doubted) known.key else keyWhenPaired(known.id)
                out.add((if (merge || r.updatedAt > known.updatedAt) r else known).copy(key = key))
            } else if (!merge && known.id in st.added) {
                // After a merge they come along (installMerge).
                out.add(known.copy(key = keyWhenPaired(known.id)))
            }
        }
        return out
    }

    // ---- members that were away when the key changed (PROTOCOL §5.3, §16.2) ----

    /** Old keys that [id] may still have and gets the current one for, oldest first. */
    private fun oldKeysOf(id: String): List<OldKey> {
        val m = st.members[id]?.takeIf { !it.removed && st.oldKeys.isNotEmpty() } ?: return emptyList()
        // It keeps coming back with the old key: it cannot take the new one, so stop trying for a while.
        val (count, last) = handovers[id] ?: (0 to 0L)
        if (count >= HANDOVER_LIMIT && System.currentTimeMillis() - last < HOUR) return emptyList()
        val canShow = keysOf(m.id).isNotEmpty()
        return st.oldKeys.filter { m.id in it.waiting && (canShow || !it.needsProof) }
    }

    /** Whether a member that is not connected gets the current key as soon as it is. When its own key is in doubt, nobody can say. */
    private fun followsByItself(id: String): Boolean = oldKeysOf(id).any { id !in st.doubted || !it.needsProof }

    /**
     * Advertised with the current tag, or by a member that can still follow: with the tag of an old key, or with any when it can show who it is, because it can
     * have changed the key itself.
     */
    private fun isReachable(d: DiscoveredService): Boolean =
        d.groupTag == group.tag || oldKeysOf(d.id).any { it.tag == d.groupTag || keysOf(d.id).isNotEmpty() }

    /** The member did not accept the key it was dialed with, so it may still have an old one. [tried]: the old one that was used. */
    private fun dialNext(pid: String, tried: OldKey?) {
        val keys = oldKeysOf(pid)
        val next = keys.getOrNull(keys.indexOfFirst { it.tag == tried?.tag } + 1)
        if (next != null) {
            dialMember(pid, dialCandidates(pid), next)
        } else if (st.members[pid]?.let { clock() - it.addedAt in 0 until SETTLING_MS } == true) {
            // It was added a moment ago and may still be storing the group it was given.
            later(1_000) { dialMember(pid, dialCandidates(pid)) }
        }
    }

    /** A session with an old key only passes on the current one. */
    private fun onOldKeyMessage(s: MemberSession, old: OldKey, obj: JsonObject) {
        when (obj.str("t")) {
            "ping" -> s.sendJson(Msg.PONG)
            "bye" -> s.close()
            "welcome" -> if (!s.welcomed) {
                s.welcomed = true
                s.take(obj.str("proof"))
                handOver(s, old, obj)
            }
            "rekey", "group_merge" -> if (s.awaitsKey) handleNewKey(s, obj)
        }
    }

    /** Gives a member that has shown who it is the current key. It connects again with that. */
    private fun handOver(s: MemberSession, old: OldKey, welcome: JsonObject) {
        val pid = s.peerId
        val known = oldKeysOf(pid).firstOrNull { it.tag == old.tag }
        val theirs = welcome.str("gt")
        val isShown = keysOf(pid).any(s::hasShown)
        // Without the right proof nothing it says counts: the real member is still away.
        if (known == null || !isShown && (known.needsProof || theirs != null)) {
            s.bye("shutdown")
            return
        }
        rememberEndpoints(s, welcome)
        if (theirs == group.tag) {
            // Somebody else has given it the key, and what was seen of it on the network is from before that. With that tag the two would only ever meet like this.
            discovered.computeIfPresent(pid) { _, seen -> seen.copy(groupTag = group.tag) }
            backoff.remove(pid)
            s.bye("rekey")
            return
        }
        val moved = known.groupId != group.id
        // It has another key by now, too. When only one of the two is in another group, both belong there. Otherwise the key with the greater tag stays.
        if (theirs != null && (if ((welcome.bool("moved") == true) == moved) GroupRules.isGreater(theirs, group.tag) else !moved)) {
            awaitKey(s)
            return
        }
        handovers[pid] = ((handovers[pid]?.first ?: 0) + 1) to System.currentTimeMillis()
        // Versions before 1.5 cannot change groups. They follow after an update.
        if ((if (moved) "merge1" else "rekey1") in welcome.arr("features")?.strings().orEmpty()) s.sendJson(Msg.newKey(old.tag, group, membersFor(old), merge = moved))
        s.bye("rekey")
        backoff[pid] = Backoff(clock() + 1_000, config.dialIntervalMs)
    }

    /** Who was removed since [old] was the current key and has not come back with a newer one. */
    private fun goneSince(old: OldKey): Set<String> = st.oldKeys.dropWhile { it.tag != old.tag }.flatMapTo(HashSet()) { it.gone }

    /**
     * The members as a device hears of them that still has [old]. Whoever was removed since is out, also when a record says that it was added again, or when the
     * group this device has moved to does not know it.
     */
    private fun membersFor(old: OldKey): List<MemberRecord> {
        val gone = goneSince(old)
        val now = clock()
        return told().map { if (it.id in gone && !it.removed) it.copy(removed = true, updatedAt = timeOfChange(it.updatedAt)) else it } +
            (gone - st.members.keys).map { MemberRecord(it, name = "", platform = "", addedAt = now, updatedAt = now, removed = true) }
    }

    /** [id] is connected with the current key: nothing left to hand over. */
    private fun followed(id: String) {
        handovers.remove(id)
        if (st.oldKeys.none { id in it.waiting || id in it.gone }) return
        st.oldKeys = st.oldKeys.map { it.copy(waiting = it.waiting - id, gone = it.gone - id) }
        markPersist()
        pruneOldKeys()
    }

    /** Forgets old keys nobody waits for and expired ones. Whoever is removed does not wait any more, whatever a record says later. */
    private fun pruneOldKeys() {
        if (st.oldKeys.isEmpty()) return
        val now = clock()
        val kept = st.oldKeys
            .map { k -> k.copy(waiting = k.waiting.filterTo(HashSet(), ::isMember), gone = k.gone + k.members.filter { st.members[it]?.removed == true }) }
            .filter { it.waiting.isNotEmpty() && now - it.since <= it.lifetime }
        if (kept == st.oldKeys) return
        st.oldKeys = kept
        markPersist()
    }

    // ---- clips ----

    fun policyFor(id: String): studio.ivlis.nearclip.core.model.SyncPolicy = call { st.policies[id] ?: studio.ivlis.nearclip.core.model.SyncPolicy() }
    fun setPolicy(id: String, policy: SyncPolicy) = call {
        val old = filePolicy(id)
        st.policies[id] = policy
        compared.clear()
        markPersist()
        writeNow()
        online[id]?.takeIf(::filePeer)?.let { fileTransfers.policyChanged(it, group.id, old, policy, ::mayOffer) }
        reconsiderFiles()
    }
    private fun canSend(c: Clip, s: MemberSession) = !c.isExpired(clock()) && (s.route != PeerRoute.NEARBY || Nearby.fits(c)) &&
        (c.recipients == null || (s.supportsPolicies && c.isAddressedTo(s.peerId))) &&
        (st.members[s.peerId]?.historyToken?.let { c.historyFor?.contains(it) == true } ?: true) &&
        (st.policies[s.peerId] ?: studio.ivlis.nearclip.core.model.SyncPolicy()).permits(c, true) && ruleAllows(s.peerId, c)
    private fun canReceive(c: Clip) = !c.isExpired(clock()) && c.isAddressedTo(deviceId) &&
        (st.policies[c.src] ?: studio.ivlis.nearclip.core.model.SyncPolicy()).permits(c, false)

    /** Over Bluetooth only what was copied in the last hour goes, also when it is passed on from another device (PROTOCOL §16.10). */
    private fun isRecentFor(s: MemberSession, c: Clip) = s.route != PeerRoute.NEARBY || c.orderingTs >= clock() - Nearby.AGE_MS

    private fun inHistoryScope(c: Clip, s: MemberSession, live: Boolean): Boolean {
        val token = ownRecord.historyToken ?: return true
        return c.historyFor?.contains(token) ?: (!s.supportsFreshHistory && live && c.src == s.peerId && c.ts in st.joinedAt..(clock() + 60_000))
    }

    /** The history tokens of the members there are now (PROTOCOL §6.2). */
    private fun historyTokens(): List<String> = st.members.values.filter { !it.removed }.mapNotNull { it.historyToken }

    /** [live] false: a snippet, sent as history and not a clipboard action (PROTOCOL §12.4). */
    private fun produce(original: Clip, live: Boolean = true, formats: Formats = Formats.NONE): SendResult {
        val peers = st.members.values.filter { !it.removed && it.id != deviceId }
        val permitted = peers.filter { (st.policies[it.id] ?: studio.ivlis.nearclip.core.model.SyncPolicy()).permits(original, true) }
        val byHand = original.receipt && (original.recipients?.size ?: permitted.size) == 1
        // A relay from before 1.7 does not know the rules, so a member of that age is kept out by the clip itself (PROTOCOL §14.5).
        val allowed = permitted.filter { byHand || !GroupRules.isOlder(it.app, RULES_SINCE) || ruleAllows(it.id, original) }.map { it.id }
        val scoped = original.copy(historyFor = historyTokens())
        val addressed = when {
            original.recipients != null -> scoped.copy(recipients = original.recipients.filter { it in allowed })
            (original.receipt && allowed.size == 1) || allowed.size != peers.size -> scoped.copy(recipients = allowed)
            else -> scoped
        }
        val whole = addressed.copy(receipt = addressed.receipt && !addressed.localOnly && addressed.recipients?.size == 1)
        val c = inFiles(if (live) inItsFolder(whole) else whole, formats)
        if (!c.isCode && live) {
            st.newestLocalTs = clock()
            lastCopy = c.id to st.newestLocalTs
        }
        markPersist()
        addToHistory(c)
        var sent = 0
        if (!c.localOnly) {
            for (s in online.values) {
                if (sendClip(s, c, live, formats)) sent++
            }
        }
        emit(EngineEvent.ClipAdded(c, live = live, apply = false, local = true, sentTo = sent))
        drop(history.surplus())
        return SendResult(history[c.id] ?: c, sent, tooLarge = c.localOnly)
    }

    private fun sendClip(s: MemberSession, c: Clip, live: Boolean, formats: Formats? = null): Boolean {
        if (s.closed || !c.shareable || !canSend(c, s) || !isRecentFor(s, c)) return false
        if (c.isImage) {
            val name = Persistence.blobFileName(c)
            if (!store.hasFile(name)) return false
            // As history the clip comes with its picture and not with all the others that were asked for: versions before 1.7 lose what
            // is announced beyond 16.
            s.sendImage(c.id, { store.readFile(name).also { check(it.size.toLong() == c.size) } }, atOnce = live) { checkNotNull(clipMessage(s, c, live, Formats.NONE)) }
        } else {
            s.sendJson(clipMessage(s, c, live, formats ?: formats(c)) ?: return false)
            sendTitles(s, listOf(c))
            sendLinkPictures(s, listOf(c))
        }
        return true
    }

    /** Null when its text is gone, because the clip was deleted meanwhile. Any thread. */
    private fun clipMessage(s: MemberSession, c: Clip, live: Boolean, formats: Formats): JsonObject? {
        if (c.isText && c.text == null) return null
        val now = clock()
        fun message(with: Formats) = Msg.clip(c, live, now - c.orderingTs.coerceIn(now - s.maxAge, now), s.supportsPins, s.supportsFolders, s.supportsKeywords, with)
        val whole = message(if (s.route == PeerRoute.NEARBY) Nearby.formats(c, formats) else formats)
        // Formats are dropped rather than the clip when the message would not fit a frame (PROTOCOL §3, §12.5).
        val rough = (c.body?.bytes ?: 0) + (formats.html?.length ?: 0) + (formats.rtf?.length ?: 0)
        return if (rough > 2 * 1024 * 1024 && !formats.isEmpty && Wire.encode(whole).size + 64 > Framing.MAX_FRAME) message(Formats.NONE) else whole
    }

    /**
     * Sends a clip that was asked for. A text is read and written when it is its turn, because there can be thousands (PROTOCOL §16.3), and is left out when it
     * is gone by then.
     */
    private fun sendHistory(s: MemberSession, c: Clip) {
        if (c.isImage || isJustCopied(c)) {
            sendClip(s, c, live = isJustCopied(c))
            return
        }
        if (!canSend(c, s) || !isRecentFor(s, c)) return
        s.sendLater {
            val stored = history[c.id]?.takeIf { !it.isExpired(clock()) }
            val message = stored?.let { clipMessage(s, it, live = false, formats(it)) }
            if (message == null) emptyList() else listOfNotNull(message, stored.title?.takeIf { s.supportsTitles }?.let { Msg.title(listOf(stored)) })
        }
        sendLinkPictures(s, listOf(c))
    }

    private fun handleClip(s: MemberSession, obj: JsonObject): BlobAssembly? {
        val live = obj.bool("live") ?: false
        val now = clock()
        val parsed = Clip.fromWire(obj.obj("clip"), group.id, now) ?: return null
        s.missing.remove(parsed.id)
        val order = obj.long("ageMs")?.let { now - it.coerceIn(0L, s.maxAge) } ?: parsed.ts.coerceIn(0L, now)
        // The sender's pin state travels with the clip (PROTOCOL §12.4).
        val pin = obj.obj("pin")?.let { p -> p.bool("pinned")?.let { pinned -> p.time("ts")?.let { ts -> pinned to ts } } }
        // So does its folder (§14.3).
        val folder = obj.obj("folder")?.let { folderChange(it.str("name"), it.time("ts")) }
        // And its keywords (§15.2).
        val keywords = obj.obj("keywords")?.let { keywordsChange(it.arr("words"), it.time("ts")) }
        var c = parsed.copy(localOrder = order)
        // Codes and sensitive text have none of them.
        if (c.pinnable) c = c.copy(
            pinned = pin?.first ?: false, pinTs = pin?.second ?: 0, folder = folder?.name.orEmpty(), folderTs = folder?.ts ?: 0,
            keywords = keywords?.words.orEmpty(), keywordsTs = keywords?.ts ?: 0,
        )
        if (tombstones.contains(c.id) || c.isExpired(now) || !c.isAddressedTo(deviceId) || !inHistoryScope(c, s, live)) return null
        refusal(c)?.let { reason ->
            if (!history.contains(c.id)) refuse(s, c, reason)
            if (c.isImage) s.requested.add(c.id)
            return null
        }
        history[c.id]?.let { known ->
            sendClipReceipt(s, known)
            if (pin != null) applyPin(known.id, pin.first, pin.second)?.let { sendPins(listOf(it), exclude = s) }
            if (folder != null) passOnFolders(listOfNotNull(applyFolder(known.id, folder)), from = s)
            if (keywords != null) passOnKeywords(listOfNotNull(applyKeywords(known.id, keywords)), from = s)
            return null
        }
        // Cleared history stays cleared, unless the clip is pinned (PROTOCOL §12.2).
        val marker = clearMarker()
        if (marker != null && order <= marker.at && !c.pinned) return null
        if (passesOver(c)) {
            if (c.isImage) s.requested.add(c.id)
            return null
        }
        if (c.isText) {
            acceptClip(c, Formats.fromWire(obj.obj("clip")!!), live, s)
            return null
        }
        if (live) startTransfer(c, s)
        s.arriving.add(c.id)
        return BlobAssembly(c, live, store::newTempFile)
    }

    private fun acceptClip(c: Clip, formats: Formats, live: Boolean, from: MemberSession) {
        if (!canReceive(c)) return
        transfers.remove(c.id)
        val src = st.members[c.src]
        var stored = c.copy(
            groupId = group.id, receivedAt = clock(),
            sourceName = src?.name ?: c.sourceName, sourcePlatform = src?.platform ?: c.sourcePlatform, localOnly = false,
        )
        val told = stored
        stored = inFiles(withPendingChanges(stored), formats)
        addToHistory(stored)
        if (stored.receipt && stored.src == from.peerId && from.supportsClipReceipts) {
            writeNow()
            sendClipReceipt(from, stored)
        }
        // Clips of the earlier history are not forwarded: the other devices compare theirs again at the end (PROTOCOL §16.3).
        val isEarlier = !live && from.catchUp?.expected?.remove(c.id) == true
        if (!isEarlier) for (o in online.values) if (o !== from) sendClip(o, stored, live, formats)
        // A remembered change is newer than what the sender knew: tell it too.
        if ((stored.pinned != told.pinned || stored.pinTs != told.pinTs) && from.supportsPins && canSend(stored, from)) from.sendJson(Msg.pin(listOf(stored)))
        if (stored.folder != told.folder || stored.folderTs != told.folderTs) sendFolders(from, listOf(stored))
        if (stored.keywords != told.keywords || stored.keywordsTs != told.keywordsTs) sendKeywords(from, listOf(stored))
        // A verification code is offered by the app, not written to the clipboard on its own (PROTOCOL §6.7); a snippet is
        // never written to another device's clipboard (§12.4).
        val apply = live && c.src != deviceId && c.orderingTs >= minOf(st.newestLocalTs, clock()) && !c.isCode && !c.snippet
        if (apply) {
            st.newestLocalTs = c.orderingTs
            markPersist()
        }
        if (isEarlier) noteEarlier(from, stored) else emit(EngineEvent.ClipAdded(stored, live, apply, local = false, sentTo = 0))
        drop(history.surplus())
    }

    fun noteClipboardWritten() = post {
        st.newestLocalTs = clock()
        markPersist()
    }

    /** Ordering time of the last clipboard action on this device (PROTOCOL §6.1). */
    internal fun clipboardOrder(): Long = call { st.newestLocalTs }

    fun retryClip(id: String): Boolean = call {
        val c = history[id] ?: return@call false
        val peer = c.recipients?.singleOrNull() ?: return@call false
        val session = online[peer] ?: return@call false
        val sent = !paused && c.groupId == group.id && c.src == deviceId && c.receipt && !c.delivered &&
            session.supportsClipReceipts && sendClip(session, c, live = true)
        // Retrying clears a refusal (PROTOCOL §12.3); the recipient answers again.
        if (sent && c.refused != null) replaceClip(c.copy(refused = null))
        sent
    }

    private fun sendClipReceipt(s: MemberSession, c: Clip) {
        if (s.supportsClipReceipts && c.groupId == group.id && c.receipt && c.src == s.peerId && c.recipients?.singleOrNull() == deviceId) {
            s.sendJson(Msg.clipReceipt(c.id))
        }
    }

    /** Why this device does not store [c] because of its own settings (PROTOCOL §12.3), or null. */
    private fun refusal(c: Clip): String? = when {
        c.isImage && !syncImages -> "images"
        !filePolicy(c.src).permits(c, false) -> "policy"
        else -> null
    }

    /** The named recipient does not store a manual clip because of its own settings (PROTOCOL §12.3). */
    private fun refuse(s: MemberSession, c: Clip, reason: String) {
        if (s.supportsRefusals && c.receipt && c.src == s.peerId && c.recipients?.singleOrNull() == deviceId) {
            s.sendJson(Msg.clipRefused(c.id, reason))
        }
    }

    private fun handleClipReceipt(s: MemberSession, obj: JsonObject) {
        val refused = obj.str("refused")
        if (!(s.supportsClipReceipts || refused != null && s.supportsRefusals) || online[s.peerId] !== s) return
        val id = normalizeId(obj.str("id")) ?: return
        val sent = history[id] ?: return
        if (!sent.receipt || sent.delivered || sent.groupId != group.id || sent.src != deviceId ||
            sent.recipients?.singleOrNull() != s.peerId) return
        // A refusal is kept until a retry; a positive receipt replaces it.
        val updated = if (refused != null) sent.copy(refused = refused.take(32)) else sent.copy(delivered = true, refused = null)
        if (updated == sent) return
        replaceClip(updated)
        publish()
    }

    // ---- transfers in progress (PROTOCOL §6.6) ----

    private class Transfer(var from: String, var total: Long, var received: Long, val sessions: HashSet<Long>, var updated: Long)

    private fun handleIncoming(s: MemberSession, obj: JsonObject) {
        val id = normalizeId(obj.str("id")) ?: return
        if (obj.bool("cancel") == true) {
            // Only an announcement can be cancelled; once the clip message came, the chunks decide.
            if (transfers[id]?.total == 0L) dropTransfer(id, s, "cancelled")
            return
        }
        val policy = st.policies[s.peerId] ?: studio.ivlis.nearclip.core.model.SyncPolicy()
        if (!policy.receive || !policy.images || obj.str("kind") != ClipKind.IMAGE || !syncImages) return
        if (!ruleAllows(deviceId, RuleKind.IMAGE, clock(), GroupRules.SLACK_MINUTES)) return
        if (transfers.containsKey(id) || history.contains(id) || tombstones.contains(id)) return
        transfers[id] = Transfer(s.peerId, 0, 0, hashSetOf(s.sid), clock())
        emitTransfer(id, IncomingTransfer.State.PREPARING)
    }

    private fun startTransfer(c: Clip, s: MemberSession) {
        val size = c.size ?: return
        val t = transfers.getOrPut(c.id) { Transfer(c.src, size, 0, HashSet(), clock()) }
        t.from = c.src
        t.total = size
        t.sessions.add(s.sid)
        t.updated = clock()
        emitTransfer(c.id, IncomingTransfer.State.RECEIVING)
    }

    private fun noteProgress(id: String, received: Long, s: MemberSession) {
        val t = transfers[id] ?: return
        if (s.sid !in t.sessions || received <= t.received) return
        t.received = received
        t.updated = clock()
        emitTransfer(id, IncomingTransfer.State.RECEIVING)
    }

    /** The session will not deliver the clip; the transfer fails once no other session is bringing it. */
    private fun dropTransfer(id: String, s: MemberSession, reason: String) {
        val t = transfers[id] ?: return
        if (!t.sessions.remove(s.sid)) return
        if (t.sessions.isNotEmpty()) return
        transfers.remove(id)
        emit(EngineEvent.Transfer(IncomingTransfer(id, t.from, IncomingTransfer.State.FAILED, t.received, t.total, reason)))
    }

    private fun emitTransfer(id: String, state: IncomingTransfer.State) {
        val t = transfers[id] ?: return
        emit(EngineEvent.Transfer(IncomingTransfer(id, t.from, state, t.received, t.total)))
    }

    private fun expireTransfers(now: Long) {
        val stale = transfers.filterValues { now - it.updated > TRANSFER_TIMEOUT_MS }
        for ((id, t) in stale) {
            transfers.remove(id)
            emit(EngineEvent.Transfer(IncomingTransfer(id, t.from, IncomingTransfer.State.FAILED, t.received, t.total, "timeout")))
        }
        announced.values.removeAll { now - it > 5 * 60_000L }
    }

    private fun sendInventory(s: MemberSession) {
        val now = clock()
        // Over Bluetooth only the last ones (PROTOCOL §16.10).
        val isNearby = s.route == PeerRoute.NEARBY
        val eligible = history.list.asSequence().filter { it.groupId == group.id && it.shareable && canSend(it, s) }
        val regular = eligible.filter { it.orderingTs >= now - if (isNearby) Nearby.AGE_MS else 7 * DAY }.take(if (isNearby) Nearby.CLIPS else 200).toList()
        // pin1: every pinned clip and every recent pin change beyond the regular entries (PROTOCOL §12.4).
        val pinned = if (!s.supportsPins || isNearby) emptyList() else {
            val taken = regular.mapTo(HashSet()) { it.id }
            eligible.filter { it.id !in taken && (it.pinned || it.pinTs > 0 && it.pinTs >= now - 30 * DAY) }
                .sortedByDescending { it.pinTs }.take(500).toList()
        }
        // Tombstones of a clear stay out for clear1 peers: the marker clears there and keeps their pins (PROTOCOL §12.2).
        val dels = tombstones.since(now - if (isNearby) Nearby.AGE_MS else 30 * DAY, cleared = !s.supportsClear)
        // Others would take an older marker for one of 30 days ago (PROTOCOL §16.3).
        val clear = clearMarker()?.takeIf { s.supportsClear && now - it.at <= s.maxAge }?.let { m ->
            buildJsonObject { put("id", m.id); put("ageMs", (now - m.at).coerceAtLeast(0)) }
        }
        s.sendJson(Msg.inv((regular + pinned).map { entry(it, s, now) }, dels, clear, if (s.supportsDays) HistoryDigest.all(daysFor(s)) else null))
    }

    /** What an inventory says about a clip. */
    private fun entry(c: Clip, s: MemberSession, now: Long): JsonObject = buildJsonObject {
        put("id", c.id)
        put("ts", c.orderingTs)
        // So that the receiver can go by its retention for images before it asks (PROTOCOL §14.1).
        if (c.isImage) put("k", ClipKind.IMAGE)
        if (s.supportsClear) put("ageMs", (now - c.orderingTs).coerceAtLeast(0))
        if (s.supportsPins && c.pinTs > 0) {
            put("pinned", c.pinned)
            put("pinTs", c.pinTs)
        }
        if (s.supportsFolders && c.folderTs > 0) {
            put("folder", c.folder)
            put("folderTs", c.folderTs)
        }
        if (s.supportsImageText && c.imageText != null) put("txt", c.imageText.isNotEmpty())
        if (s.supportsTitles && c.title != null) put("ttl", true)
        if (s.supportsKeywords && c.keywordsTs > 0) {
            put("words", JsonArray(c.keywords.map(::JsonPrimitive)))
            put("wordsTs", c.keywordsTs)
        }
        if (s.supportsLinkPictures && c.hasLinkPicture) put("pic", true)
    }

    private class InvEntry(
        val id: String, val ts: Long, val ageMs: Long?, val pinned: Boolean?, val pinTs: Long?, val folder: FolderChange?,
        /** [hasText]: null when the peer did not read the image, false when it found nothing. */
        val image: Boolean, val hasText: Boolean?, val hasTitle: Boolean, val keywords: KeywordsChange?, val hasPicture: Boolean,
    )

    private fun handleInventory(s: MemberSession, obj: JsonObject) {
        // The clear marker comes before deletions and clips (PROTOCOL §12.2).
        obj.obj("clear")?.let { handleClear(s, it) }
        val marker = clearMarker()
        // A pinned clip the marker covers stays: its deletion may come from a clear where it was not pinned (PROTOCOL §12.2).
        // Live del messages still delete pinned clips (§12.4), and so does taking back (§16.8).
        applyDeletes(parseIdTs(obj, "dels").filter { d -> marker == null || d.back || history[d.id]?.let { it.pinned && it.orderingTs <= marker.at } != true }, s)
        compare(s, obj, isWhole = false) { request(s, it) }
        obj.str("all")?.let { all -> if (s.supportsDays && online[s.peerId] === s) lookFurther(s, all) }
    }

    /**
     * Takes over what the entries of a message say about the clips that are here, sends what the peer lacks about them, and calls [want] with the ids of those that
     * this device lacks. [isWhole]: they are all clips of a day, and not just the last ones (PROTOCOL §16.3).
     */
    private fun compare(s: MemberSession, obj: JsonObject, isWhole: Boolean, want: (List<String>) -> Unit) {
        val marker = clearMarker()
        val now = clock()
        val entries = obj.arr("clips")?.objects().orEmpty().take(CatchUp.DAY_ENTRIES).mapNotNull { o ->
            val id = normalizeId(o.str("id")) ?: return@mapNotNull null
            InvEntry(id, o.long("ts") ?: return@mapNotNull null, o.long("ageMs"), o.bool("pinned"), o.time("pinTs"),
                folderChange(o.str("folder"), o.time("folderTs")), o.str("k") == ClipKind.IMAGE, o.bool("txt"), o.bool("ttl") == true,
                keywordsChange(o.arr("words"), o.time("wordsTs")), o.bool("pic") == true)
        }.distinctBy { it.id } // each entry can be answered with a title or a text that is much longer
        // Pin state of the clips stored here (PROTOCOL §12.4).
        val pins = entries.mapNotNull { e -> if (e.pinned != null && e.pinTs != null && history.contains(e.id)) applyPin(e.id, e.pinned, e.pinTs) else null }
        if (pins.isNotEmpty()) sendPins(pins, exclude = s)
        // And their folders (§14.3).
        passOnFolders(entries.mapNotNull { e -> if (e.folder != null && history.contains(e.id)) applyFolder(e.id, e.folder) else null }, from = s)
        // And their keywords (§15.2).
        passOnKeywords(entries.mapNotNull { e -> if (e.keywords != null && history.contains(e.id)) applyKeywords(e.id, e.keywords) else null }, from = s)
        // Images the peer has not read and this device has (PROTOCOL §13.4).
        sendImageTexts(s, entries.filter { it.hasText != true }.mapNotNull { e -> history[e.id]?.takeIf { e.hasText == null || it.imageText != "" } })
        // Links whose title the peer does not have (PROTOCOL §14.4).
        sendTitles(s, entries.filter { !it.hasTitle }.mapNotNull { history[it.id] })
        if (ownRecord.historyToken != null && !s.supportsFreshHistory) return
        if (s.supportsClipReceipts) entries.forEach { entry -> history[entry.id]?.let { sendClipReceipt(s, it) } }
        if (isWhole) {
            // The peer was away for longer than a deletion is listed. What a clear has deleted here is only still there because it is pinned (PROTOCOL §12.2, §16.3).
            val deleted = entries.filter { tombstones[it.id]?.cleared == false }
            if (deleted.isNotEmpty()) s.sendJson(Msg.del(deleted.mapNotNull { tombstones.tombstone(it.id) }))
        }
        // A full history does not ask for what would be the first to go.
        val oldest = if (isWhole) listOf(false, true).associateWith { history.oldestWhenFull(image = it) } else emptyMap()
        want(entries.filter { e ->
            // What was asked for, or is on its way, comes by itself.
            if (history.contains(e.id) || tombstones.contains(e.id) || e.id in s.requested || e.id in s.arriving) return@filter false
            // Turned down before: because of this device's rule, or as too old, which does not count for a pinned clip.
            if (passedOver[e.id]?.let { byRule -> byRule || e.pinned != true } == true) return@filter false
            // Pinned clips are requested beyond retention and the clear marker (PROTOCOL §12.2, §12.4).
            if (e.pinned == true) return@filter true
            val order = e.ageMs?.let { now - it.coerceIn(0L, s.maxAge) } ?: minOf(e.ts, now)
            // Versions before 1.7 do not say which clips are images: those that are kept for one of the kinds are asked for.
            val start = if (e.image || s.supportsRules) retentionStart(e.image, now) else minOf(retentionStart(true, now), retentionStart(false, now))
            order >= start && (marker == null || order > marker.at) && oldest[e.image].let { it == null || order > it }
        }.map { it.id })
        // Links whose picture the peer does not have, after everything else (PROTOCOL §15.3).
        sendLinkPictures(s, entries.filter { !it.hasPicture }.mapNotNull { history[it.id] })
    }

    /** Asks for clips. [mark]: what the peer answers after the last one (PROTOCOL §16.3). */
    private fun request(s: MemberSession, ids: List<String>, mark: Int? = null) {
        s.requested.addAll(ids)
        s.missing.addAll(ids)
        val parts = ids.chunked(WANTED)
        parts.forEachIndexed { i, part -> s.sendJson(Msg.want(part, mark.takeIf { i == parts.lastIndex })) }
    }

    private fun handleWant(s: MemberSession, obj: JsonObject) {
        val ids = obj.arr("ids")?.mapNotNull { normalizeId((it as? JsonPrimitive)?.contentOrNull) }.orEmpty()
        // An inventory lists up to 200 clips and 500 pinned ones (PROTOCOL §12.4).
        for (id in ids.take(1000).distinct()) {
            val c = history[id] ?: continue
            if (c.groupId == group.id && c.shareable && isCatchUpSize(c, s)) sendHistory(s, c)
        }
        (obj["mark"] as? JsonPrimitive)?.takeIf { s.supportsDays && it.content.length <= 40 }?.let { mark -> s.sendLater { listOf(Msg.wanted(mark)) } }
    }

    /** Larger images do not go out as history. */
    private fun isCatchUpSize(c: Clip, s: MemberSession) =
        !c.isImage || (c.size ?: 0) <= if (s.supportsFiles) FileTransfers.AUTO_LIMIT.toLong() else Clip.MAX_CATCHUP_IMAGE_BYTES

    // ---- the whole history (PROTOCOL §16.3) ----

    /** What the peer could get as history. */
    private fun offeredTo(s: MemberSession): List<Clip> = history.list.filter { it.groupId == group.id && it.shareable && isCatchUpSize(it, s) && canSend(it, s) }

    private fun daysFor(s: MemberSession): List<DayDigest> = HistoryDigest.days(offeredTo(s))

    /** Gets the whole history of the others on a device that joined without it. False when none of them is connected that can send it: then nothing has changed. */
    fun getWholeHistory(): Boolean = call {
        val peers = online.values.filter { it.supportsDays }
        if (peers.isEmpty()) return@call false
        if (ownRecord.historyToken != null) {
            val me = ownRecord.copy(historyToken = null, updatedAt = timeOfChange(ownRecord.updatedAt))
            st.members[deviceId] = me
            compared.clear()
            markPersist()
            for (o in online.values) o.sendJson(Msg.members(listOf(me)))
            emit(EngineEvent.MembersChanged(memberList()))
        }
        peers.forEach { lookFurther(it, all = null) }
        true
    }

    /** Looks for what is missing of the earlier history of a peer. [all]: one value for all it has for this device, null when that is not known. */
    private fun lookFurther(s: MemberSession, all: String?) {
        // The inventory can be from before this device asked for everything.
        if (all == null || s.nextCatchUp.let { it == null || it.all != null }) s.nextCatchUp = CatchUp(all)
        startNextCatchUp()
    }

    /** One peer after the other, because most of what the next one has is here by then. */
    private fun startNextCatchUp() {
        val now = System.nanoTime()
        for (s in online.values) {
            val running = s.catchUp ?: continue
            val isMoving = now - running.movedAt < CatchUp.PATIENCE_NS || s.arriving.isNotEmpty() && System.currentTimeMillis() - s.lastReceived < config.keepAliveMs
            if (isMoving) return
            leaveCatchUp(s, running)
        }
        for (s in online.values) {
            val next = s.nextCatchUp ?: continue
            s.nextCatchUp = null
            if (next.all != null && (next.all == compared[s.peerId]?.all || next.all == HistoryDigest.all(daysFor(s)))) continue
            next.movedAt = now
            s.catchUp = next
            s.sendJson(Msg.wantDays())
            return
        }
    }

    private fun handleDaysMessage(s: MemberSession, type: String, obj: JsonObject) {
        if (type == "want_days") {
            handleWantDays(s, obj)
            return
        }
        val c = s.catchUp ?: return
        c.movedAt = System.nanoTime()
        when (type) {
            "days" -> if (c.days == null) {
                val here = daysFor(s).associateBy { it.day }
                val known = compared[s.peerId]?.days.orEmpty()
                val now = clock()
                // One day more, because the clock of another device gave a clip its day.
                val first = HistoryDigest.dayOf(max(0, min(retentionStart(false, now), retentionStart(true, now)))) - 1
                val days = obj.arr("items")?.objects().orEmpty().take(CatchUp.MAX_DAYS).mapNotNull { o ->
                    DayDigest(o.long("d") ?: return@mapNotNull null, o.int("n") ?: return@mapNotNull null, o.str("x") ?: return@mapNotNull null)
                }.filter { it.day >= first && it.count > 0 && it.value != here[it.day]?.value && it.value != known[it.day] }.distinctBy { it.day }
                c.begin(days.sortedByDescending { it.day }, missing = days.sumOf { (it.count - (here[it.day]?.count ?: 0)).coerceIn(0, MOST_IN_A_DAY) })
                askForDays(s, c)
            }
            "day" -> {
                val day = obj.long("d")
                if (day !in c.open) return
                // As many as a history can have, whatever the peer lists.
                if (c.wanted.size < 2 * (config.maxTexts + config.maxImages)) compare(s, obj, isWhole = true) { c.wanted.addAll(it) }
                if (obj.bool("last") != true) return
                c.open.remove(day)
                if (c.open.isNotEmpty()) return
                if (c.wanted.isEmpty()) {
                    finishDays(s, c)
                } else {
                    c.expected.addAll(c.wanted)
                    request(s, c.wanted, ++c.mark)
                }
            }
            "wanted" -> if (c.open.isEmpty() && c.wanted.isNotEmpty() && obj.int("mark") == c.mark) finishDays(s, c)
        }
    }

    private fun handleWantDays(s: MemberSession, obj: JsonObject) {
        val list = obj.arr("list")
        if (list == null) {
            s.sendJson(Msg.days(daysFor(s).take(CatchUp.MAX_DAYS)))
            return
        }
        val wanted = list.mapNotNull { (it as? JsonPrimitive)?.longOrNull }.take(100).toSortedSet(reverseOrder())
        val clips = offeredTo(s).groupBy { HistoryDigest.dayOf(it.ts) }
        val now = clock()
        for (day in wanted) {
            val parts = clips[day].orEmpty().chunked(CatchUp.DAY_ENTRIES).ifEmpty { listOf(emptyList()) }
            parts.forEachIndexed { i, part -> s.sendJson(Msg.day(day, part.map { entry(it, s, now) }, last = i == parts.lastIndex)) }
        }
    }

    private fun askForDays(s: MemberSession, c: CatchUp) {
        val days = c.nextDays()
        if (days.isNotEmpty()) {
            s.sendJson(Msg.wantDays(days.map { it.day }))
            return
        }
        compared.getOrPut(s.peerId) { ComparedHistory() }.all = c.all
        leaveCatchUp(s, c, done = true)
        // What came is not forwarded, so the others compare theirs again.
        if (c.received > 0) for (o in online.values) if (o !== s && o.supportsDays) sendInventory(o)
        startNextCatchUp()
    }

    /** Also when something did not come: the peer does not have it any more, and asking again changes nothing. */
    private fun finishDays(s: MemberSession, c: CatchUp) {
        val days = compared.getOrPut(s.peerId) { ComparedHistory() }.days
        c.asked.forEach { days[it.day] = it.value }
        askForDays(s, c)
    }

    /** A clip of the earlier history has come. The app hears of many at once, because it draws its list again each time. */
    private fun noteEarlier(s: MemberSession, stored: Clip) {
        val c = s.catchUp ?: return
        c.arrived.add(stored)
        c.received++
        c.movedAt = System.nanoTime()
        if (c.movedAt - c.reportedAt >= REPORT_EVERY_NS) report(s, c, done = false)
    }

    private fun report(s: MemberSession, c: CatchUp, done: Boolean) {
        c.reportedAt = System.nanoTime()
        val clips = c.arrived.filter { it.id in history }
        c.arrived = ArrayList()
        if (clips.isNotEmpty()) emit(EngineEvent.ClipsCaughtUp(clips))
        // Whoever asked for it also hears that there was nothing.
        if (c.received > 0 || done && c.all == null) emit(EngineEvent.HistoryReceived(s.peerId, if (done) HistoryProgress(c.received, c.received) else c.progress, done))
    }

    private fun leaveCatchUp(s: MemberSession, c: CatchUp, done: Boolean = false) {
        s.catchUp = null
        report(s, c, done)
    }

    /** The session has ended. When not everything has come that was asked for, nobody knows any more which days it was from. */
    private fun endCatchUp(s: MemberSession) {
        if (s.missing.isNotEmpty() || s.arriving.isNotEmpty()) compared.remove(s.peerId)
        s.catchUp?.let { leaveCatchUp(s, it) }
        startNextCatchUp()
    }

    private fun applyDeletes(items: List<Tombstone>, from: MemberSession?) {
        val now = clock()
        val fresh = ArrayList<Tombstone>()
        val back = ArrayList<Clip>()
        for (it in items) {
            // It can also be taken back after it was deleted, because a clipboard may still hold it (PROTOCOL §16.8).
            val known = tombstones[it.id]
            if (known != null && (known.back || !it.back)) continue
            // Deleted there before it was restored here, which is the newer wish: it goes on under a new id (PROTOCOL §14.7). A deletion
            // of the new id is newer whatever it says, because the clock of the other device may be behind.
            history[it.id]?.takeIf { c -> from != null && c.restoredAt > it.ts && !c.renewed }?.let { c ->
                val picture = if (c.isImage) picture(c) else null
                if (picture != null || !c.isImage) back.add(renamed(c, picture).also(::addToHistory))
            }
            val deletion = Tombstone(it.id, known?.ts ?: min(it.ts, now), it.back)
            tombstones[it.id] = Deletion(deletion.ts, deletion.back)
            if (listOf(st.pendingPins, st.pendingFolders, st.pendingKeywords).count { p -> p.remove(it.id) != null } > 0) markPersist()
            fresh.add(deletion)
        }
        if (fresh.isEmpty()) return
        val removed = removeFromHistory(fresh.map { it.id }).toHashSet()
        expireTombstones(now)
        // One that is forgotten right away and took nothing away here does not go on. It would be new to every device again each time it
        // comes back, and travel in circles for ever.
        val news = fresh.filter { it.id in removed || tombstones.contains(it.id) }
        if (news.isNotEmpty()) for (o in online.values) if (o !== from) o.sendJson(Msg.del(news))
        emit(EngineEvent.ClipsDeleted(fresh.map { it.id }))
        if (fresh.any { it.back }) emit(EngineEvent.TakenBack(fresh.filter { it.back }.map { it.id }))
        for (c in back) if (c.groupId == group.id) online.values.forEach { sendClip(it, c, live = false) }
    }

    private fun parseIdTs(obj: JsonObject, key: String): List<Tombstone> =
        obj.arr(key)?.objects()?.mapNotNull { Tombstone.fromJson(it) }.orEmpty()

    // ---- clearing history (PROTOCOL §12.2) ----

    private fun clearMarker(): ClearMarker? = st.clearMarker?.takeIf { it.group == group.id }

    /** A clear marker from another device, as a message or in its inventory. */
    private fun handleClear(s: MemberSession, obj: JsonObject) {
        val id = normalizeId(obj.str("id")) ?: return
        val at = clock() - (obj.long("ageMs") ?: 0L).coerceIn(0L, s.maxAge)
        val current = clearMarker()
        if (current != null && (current.id == id || at <= current.at)) return
        applyClear(id, at, s)
    }

    /**
     * Deletes every unpinned clip of the group ordered at or before [at] with fresh tombstones, keeps the marker, and passes
     * it on: as a marker to clear1 sessions, as the tombstones to the others. The tombstones are remembered as clear
     * tombstones, which inventories for clear1 peers leave out.
     */
    private fun applyClear(id: String, at: Long, from: MemberSession?) {
        val now = clock()
        val gone = removeFromHistory(history.list.filter { it.groupId == group.id && !it.pinned && it.keptSince <= at }.map { it.id })
        for (cid in gone) tombstones[cid] = Deletion(now, cleared = true)
        expireTombstones(now)
        st.clearMarker = ClearMarker(id, at, group.id)
        markPersist()
        for (o in online.values) {
            if (o === from) continue
            if (o.supportsClear) o.sendJson(Msg.clear(id, (now - at).coerceAtLeast(0)))
            else if (gone.isNotEmpty()) o.sendJson(Msg.del(gone.map { Tombstone(it, now) }))
        }
        if (gone.isNotEmpty()) emit(EngineEvent.ClipsDeleted(gone))
    }

    // ---- pins (PROTOCOL §12.4) ----

    private fun pinWins(c: Clip, pinned: Boolean, ts: Long) = ts > c.pinTs || ts == c.pinTs && pinned && !c.pinned

    /** [c] with the pin, the folder and the keywords that arrived before it and are newer than its own (PROTOCOL §12.4, §14.3, §15.2). */
    private fun withPendingChanges(c: Clip): Clip {
        val pin = st.pendingPins.remove(c.id)
        val folder = st.pendingFolders.remove(c.id)
        val keywords = st.pendingKeywords.remove(c.id)
        if (pin != null || folder != null || keywords != null) markPersist()
        var out = c
        if (pin != null && c.pinnable && pinWins(c, pin.pinned, pin.ts)) out = out.copy(pinned = pin.pinned, pinTs = pin.ts)
        if (folder != null && c.pinnable && folderWins(c, folder.name, folder.ts)) out = out.copy(folder = folder.name, folderTs = folder.ts)
        if (keywords != null && c.pinnable && keywordsWin(c, keywords.words, keywords.ts)) out = out.copy(keywords = keywords.words, keywordsTs = keywords.ts)
        return out
    }

    private fun handlePin(s: MemberSession, obj: JsonObject) {
        val changed = ArrayList<Clip>()
        for (o in obj.arr("items")?.objects().orEmpty().take(MAX_PENDING_PINS)) {
            val id = normalizeId(o.str("id")) ?: continue
            val pinned = o.bool("pinned") ?: continue
            val ts = o.time("ts") ?: continue
            applyPin(id, pinned, ts)?.let { changed.add(it) }
        }
        if (changed.isNotEmpty()) sendPins(changed, exclude = s)
    }

    /** Applies a pin item; returns the clip when the item won. Items for clips that are not here yet are remembered. */
    private fun applyPin(id: String, pinned: Boolean, ts: Long): Clip? {
        val c = history[id]
        if (c == null) {
            if (!tombstones.contains(id)) rememberPin(id, pinned, ts)
            return null
        }
        if (c.groupId != group.id || !c.pinnable || !pinWins(c, pinned, ts)) return null
        val updated = c.copy(pinned = pinned, pinTs = ts, keptHere = c.keptHere && !pinned)
        replaceClip(updated)
        return updated
    }

    private fun rememberPin(id: String, pinned: Boolean, ts: Long) {
        val old = st.pendingPins[id]
        if (old != null && !(ts > old.ts || ts == old.ts && pinned && !old.pinned)) return
        st.pendingPins.remove(id)
        st.pendingPins[id] = PendingPin(pinned, ts, clock())
        while (st.pendingPins.size > MAX_PENDING_PINS) st.pendingPins.remove(st.pendingPins.keys.first())
        markPersist()
    }

    /** Pin changes go to every pin1 session that may receive the clip (PROTOCOL §12.4). */
    private fun sendPins(clips: List<Clip>, exclude: MemberSession?) {
        for (s in online.values) {
            if (s === exclude || !s.supportsPins || s.closed) continue
            val items = clips.filter { it.shareable && canSend(it, s) }
            if (items.isNotEmpty()) s.sendJson(Msg.pin(items))
        }
    }

    // ---- folders for pinned items (PROTOCOL §14.3) ----

    /** The folder a clip was put in, "" for none, and when. */
    private class FolderChange(val name: String, val ts: Long)

    /** A change from another device, or null when it is malformed. */
    private fun folderChange(name: String?, ts: Long?): FolderChange? = if (name == null || ts == null) null else FolderChange(GroupRules.folderName(name), ts)

    private fun folderWins(c: Clip, name: String, ts: Long) = ts > c.folderTs || ts == c.folderTs && GroupRules.isGreater(name, c.folder)

    /** Applies a folder item; returns the clip when the item won. Items for clips that are not here yet are remembered. */
    private fun applyFolder(id: String, change: FolderChange): Clip? {
        val c = history[id]
        if (c == null) {
            if (!tombstones.contains(id)) rememberFolder(id, change)
            return null
        }
        if (c.groupId != group.id || !c.pinnable || !folderWins(c, change.name, change.ts)) return null
        return c.copy(folder = change.name, folderTs = change.ts).also(::replaceFolder)
    }

    private fun rememberFolder(id: String, change: FolderChange) {
        val old = st.pendingFolders[id]
        if (old != null && !(change.ts > old.ts || change.ts == old.ts && GroupRules.isGreater(change.name, old.name))) return
        st.pendingFolders.remove(id)
        st.pendingFolders[id] = PendingFolder(change.name, change.ts, clock())
        while (st.pendingFolders.size > MAX_PENDING_PINS) st.pendingFolders.remove(st.pendingFolders.keys.first())
        markPersist()
    }

    private fun replaceFolder(updated: Clip) {
        replaceClip(updated)
        emit(EngineEvent.FolderChanged(updated.id, updated.folder))
    }

    private fun passOnFolders(clips: List<Clip>, from: MemberSession?) {
        for (s in online.values) if (s !== from) sendFolders(s, clips)
    }

    /** Sends the folders of those [clips] that the peer may receive. */
    private fun sendFolders(s: MemberSession, clips: List<Clip>) {
        if (!s.supportsFolders || s.closed) return
        val items = clips.filter { it.groupId == group.id && it.shareable && canSend(it, s) }
        for (part in items.chunked(FOLDER_ITEMS)) s.sendJson(Msg.folder(part))
    }

    // ---- keywords (PROTOCOL §15.2) ----

    /** The keywords a clip was given, and when. */
    private class KeywordsChange(val words: List<String>, val ts: Long)

    /** A change from another device, or null when it is malformed. */
    private fun keywordsChange(words: JsonArray?, ts: Long?): KeywordsChange? =
        if (words == null || ts == null) null else KeywordsChange(Search.cleanKeywords(words.strings()), ts)

    private fun keywordsWin(c: Clip, words: List<String>, ts: Long) = ts > c.keywordsTs || ts == c.keywordsTs && GroupRules.isGreater(Search.key(words), Search.key(c.keywords))

    /** Applies a change of keywords, which pins nothing; returns the clip when it won. Those for clips that are not here yet are remembered. */
    private fun applyKeywords(id: String, change: KeywordsChange): Clip? {
        val c = history[id]
        if (c == null) {
            if (!tombstones.contains(id)) rememberKeywords(id, change)
            return null
        }
        if (c.groupId != group.id || !c.pinnable || !keywordsWin(c, change.words, change.ts)) return null
        return c.copy(keywords = change.words, keywordsTs = change.ts).also(::replaceKeywords)
    }

    private fun rememberKeywords(id: String, change: KeywordsChange) {
        val old = st.pendingKeywords[id]
        if (old != null && !(change.ts > old.ts || change.ts == old.ts && GroupRules.isGreater(Search.key(change.words), Search.key(old.words)))) return
        st.pendingKeywords.remove(id)
        st.pendingKeywords[id] = PendingKeywords(change.words, change.ts, clock())
        while (st.pendingKeywords.size > MAX_PENDING_PINS) st.pendingKeywords.remove(st.pendingKeywords.keys.first())
        markPersist()
    }

    private fun replaceKeywords(updated: Clip) {
        replaceClip(updated)
        emit(EngineEvent.KeywordsChanged(updated.id, updated.keywords))
    }

    private fun passOnKeywords(clips: List<Clip>, from: MemberSession?) {
        for (s in online.values) if (s !== from) sendKeywords(s, clips)
    }

    /** Sends the keywords of those [clips] that the peer may receive. */
    private fun sendKeywords(s: MemberSession, clips: List<Clip>) {
        if (!s.supportsKeywords || s.closed) return
        val items = clips.filter { it.groupId == group.id && it.shareable && canSend(it, s) }
        for (part in items.chunked(KEYWORD_ITEMS)) s.sendJson(Msg.keywords(part))
    }

    // ---- links, battery and text in images (PROTOCOL §13) ----

    /** A message of §13 to §15 on the registered session. Only peers that advertised the feature send it. */
    private fun handleDeviceMessage(s: MemberSession, type: String, obj: JsonObject) {
        when (type) {
            "open" -> if (s.supportsOpen) opens.handleRequest(s, obj, receives = filePolicy(s.peerId).receive)
            "open_result" -> if (s.supportsOpen) opens.handleResult(s, obj)
            "status" -> if (s.supportsStatus) {
                val level = obj.long("battery")?.takeIf { it in 0..100 }?.toInt() ?: return
                val told = Battery(level, obj.bool("charging") == true)
                if (batteries.put(s.peerId, told) != told) emit(EngineEvent.PeerStatus(s.peerId, told))
            }
            "imgtext" -> if (s.supportsImageText) {
                keepImageTexts(obj.arr("items")?.objects().orEmpty().take(IMAGE_TEXTS).mapNotNull { o ->
                    val image = unreadImage(o.str("id")) ?: return@mapNotNull null
                    val text = o.str("text")?.takeIf(ImageText::fits) ?: return@mapNotNull null
                    image.id to ImageText.normalize(text)
                }, from = s)
            }
            "folder" -> if (s.supportsFolders) {
                passOnFolders(obj.arr("items")?.objects().orEmpty().take(FOLDER_ITEMS).mapNotNull { o ->
                    val id = normalizeId(o.str("id")) ?: return@mapNotNull null
                    folderChange(o.str("name"), o.time("ts"))?.let { applyFolder(id, it) }
                }, from = s)
            }
            "title" -> if (s.supportsTitles) {
                keepTitles(obj.arr("items")?.objects().orEmpty().take(TITLES).mapNotNull { o ->
                    val link = untitledLink(o.str("id")) ?: return@mapNotNull null
                    val title = GroupRules.oneLine(o.str("title").orEmpty(), GroupRules.MAX_TITLE)
                    if (title.isEmpty()) null else link.id to title
                }, from = s)
            }
            "rules" -> if (s.supportsRules) keepRules(obj.arr("items")?.objects().orEmpty().take(MAX_RULES).mapNotNull { RuleItem.fromJson(it) }, from = s)
            "autofolders" -> if (s.supportsAutoFolders) {
                keepAutoFolders(obj.arr("items")?.objects().orEmpty().take(MAX_AUTO_FOLDERS).mapNotNull { AutoFolderItem.fromJson(it) }, from = s)
            }
            "keywords" -> if (s.supportsKeywords) {
                passOnKeywords(obj.arr("items")?.objects().orEmpty().take(KEYWORD_ITEMS).mapNotNull { o ->
                    val id = normalizeId(o.str("id")) ?: return@mapNotNull null
                    keywordsChange(o.arr("words"), o.time("ts"))?.let { applyKeywords(id, it) }
                }, from = s)
            }
            "linkpic" -> if (s.supportsLinkPictures) {
                val link = unpicturedLink(obj.str("id")) ?: return
                val data = obj.str("data")?.takeIf { it.length <= LinkPicture.MAX_BYTES / 3 * 4 + 8 }
                keepLinkPicture(link, B64u.decodeOrNull(data) ?: return, from = s)
            }
        }
    }

    /**
     * Tells a member this device's battery after the welcome, and again when charging changed or the level moved by 5, at most
     * once a minute (PROTOCOL §13.3). [tick] sends a change that had to wait.
     */
    private fun sendBattery(s: MemberSession) {
        val now = clock()
        val own = battery ?: return
        if (!s.supportsStatus) return
        val last = s.batterySent
        if (last != null) {
            if (own.charging == last.charging && abs(own.level - last.level) < BATTERY_STEP) return
            if (now - s.batterySentAt in 0 until BATTERY_INTERVAL_MS) return
        }
        s.batterySent = own
        s.batterySentAt = now
        s.sendJson(Msg.status(own))
    }

    private fun forgetBattery(id: String) {
        if (batteries.remove(id) != null) emit(EngineEvent.PeerStatus(id, null))
    }

    /** An image of this group without a text. Everything else in an imgtext message is ignored (PROTOCOL §13.4). */
    private fun unreadImage(id: String?): Clip? =
        normalizeId(id)?.let { history[it] }?.takeIf { readsImageText && it.isImage && it.groupId == group.id && it.imageText.isNullOrEmpty() }

    /** Stores new results and passes them on. The first text of an image stays: another device may read more languages than the one that found none. */
    private fun keepImageTexts(items: List<Pair<String, String>>, from: MemberSession?) {
        val stored = ArrayList<Clip>()
        for ((id, text) in items) {
            val updated = unreadImage(id)?.takeIf { it.imageText != text }?.copy(imageText = text) ?: continue
            replaceClip(updated)
            stored.add(updated)
            emit(EngineEvent.ImageTextStored(id, text))
        }
        for (s in online.values) if (s !== from) sendImageTexts(s, stored)
        sortLater(stored)
    }

    /** Sends the results of those [clips] that have one and that the peer may receive. */
    private fun sendImageTexts(s: MemberSession, clips: List<Clip>) {
        if (!s.supportsImageText || s.closed) return
        val items = clips.filter { it.imageText != null && it.groupId == group.id && it.shareable && canSend(it, s) }
        for (part in items.chunked(IMAGE_TEXTS)) s.sendJson(Msg.imageText(part))
    }

    // ---- titles of links (PROTOCOL §14.4) ----

    /** A link of this group without a title. Everything else in a title message is ignored. */
    private fun untitledLink(id: String?): Clip? =
        normalizeId(id)?.let { history[it] }?.takeIf { it.groupId == group.id && it.title == null && it.isLink }

    /** Stores new titles and passes them on. */
    private fun keepTitles(items: List<Pair<String, String>>, from: MemberSession?) {
        val stored = ArrayList<Clip>()
        for ((id, title) in items) {
            val updated = untitledLink(id)?.copy(title = title) ?: continue
            replaceClip(updated)
            stored.add(updated)
            emit(EngineEvent.TitleStored(id, title))
        }
        for (s in online.values) if (s !== from) sendTitles(s, stored)
        sortLater(stored)
    }

    /** Sends the titles of those [clips] that have one and that the peer may receive. */
    private fun sendTitles(s: MemberSession, clips: List<Clip>) {
        if (!s.supportsTitles || s.closed) return
        val items = clips.filter { it.title != null && it.groupId == group.id && it.shareable && canSend(it, s) }
        for (part in items.chunked(TITLES)) s.sendJson(Msg.title(part))
    }

    // ---- pictures of links (PROTOCOL §15.3) ----

    /** A link of this group without a picture. Everything else that comes with one is ignored. */
    private fun unpicturedLink(id: String?): Clip? =
        normalizeId(id)?.let { history[it] }?.takeIf { it.groupId == group.id && !it.hasLinkPicture && it.isLink }

    /** Stores the picture of a link next to the images, and passes it on. */
    private fun keepLinkPicture(link: Clip, jpeg: ByteArray, from: MemberSession?) {
        // On a full disk the link does without.
        if (!LinkPicture.isValid(jpeg) || runCatching { store.writeFile(Persistence.linkPictureFileName(link.id), jpeg) }.isFailure) return
        val size = LinkPicture.size(jpeg)
        val updated = link.copy(linkPicture = Hex.encode(Crypto.sha256(jpeg)), w = size?.first, h = size?.second)
        replaceClip(updated)
        emit(EngineEvent.LinkPictureStored(updated.id, updated.linkPicture.orEmpty()))
        for (s in online.values) if (s !== from) sendLinkPictures(s, listOf(updated))
    }

    /** Sends the pictures of those [clips] that have one and that the peer may receive. */
    private fun sendLinkPictures(s: MemberSession, clips: List<Clip>) {
        if (!s.supportsLinkPictures || s.closed) return
        for (c in clips) if (c.hasLinkPicture && c.groupId == group.id && c.shareable && canSend(c, s)) {
            s.sendPicture(c.id) { linkPicture(c)?.let { Msg.linkPicture(c.id, it) } }
        }
    }

    // ---- what a device gets (PROTOCOL §14.5) ----

    /** Whether [device] gets something of [kind] that was copied at [at], or was not copied (null), so that only its kind counts. */
    private fun ruleAllows(device: String, kind: RuleKind, at: Long?, slack: Int = 0): Boolean {
        val rule = st.rules[device]?.rule ?: return true
        if (at == null) return rule.kinds == null || kind in rule.kinds
        val time = config.localTime(at)
        return GroupRules.allows(rule, kind, time.dayOfWeek.value, time.hour * 60 + time.minute, slack)
    }

    /** What the user sent to a device by hand goes there whatever its rule says. */
    private fun ruleAllows(device: String, c: Clip, slack: Int = 0): Boolean =
        !st.rules.containsKey(device) || c.isByHandFor(device) || ruleAllows(device, c.ruleKind, if (c.snippet) null else c.orderingTs, slack)

    /**
     * Whether this device does not keep a clip another one sent: its own rule excludes it, because the sender may be older than the
     * rules, or it is older than the retention. There is no tombstone, and the device does not ask for the clip again.
     */
    private fun passesOver(c: Clip): Boolean {
        val byRule = !ruleAllows(deviceId, c, GroupRules.SLACK_MINUTES)
        // Ages are cut to 30 days (§6.1): what is older looks as if it had just reached them.
        if (!byRule && (c.pinned || c.orderingTs > retentionStart(c.isImage, clock()))) return false
        passedOver[c.id] = byRule
        while (passedOver.size > MAX_PASSED_OVER) passedOver.remove(passedOver.keys.first())
        return true
    }

    private fun isMember(id: String) = id == deviceId || st.members[id]?.removed == false

    /** Keeps the rules that win over the ones here, and passes them on. */
    private fun keepRules(items: List<RuleItem>, from: MemberSession?) {
        val changed = LinkedHashMap<String, RuleItem>()
        for (r in items) if (isMember(r.device) && GroupRules.wins(r, st.rules[r.device])) {
            st.rules[r.device] = r
            changed[r.device] = r
        }
        if (changed.isEmpty()) return
        if (deviceId in changed) forgetWhatWasTurnedDown()
        markPersist()
        for (s in online.values) if (s !== from && s.supportsRules) s.sendJson(Msg.rules(changed.values.toList()))
        emit(EngineEvent.RulesChanged(st.rules.values.toList()))
    }

    /** Rules of devices that are not in the group are dropped. */
    private fun pruneRules() {
        if (!st.rules.keys.retainAll(::isMember)) return
        markPersist()
        emit(EngineEvent.RulesChanged(st.rules.values.toList()))
    }

    // ---- folders that fill themselves (PROTOCOL §16.4) ----

    /** In the order in which they were made. */
    private fun currentAutoFolders(): List<AutoFolder> = st.autoFolders.values.map { it.rule }.filter { !it.isDeleted }.sortedWith(compareBy({ it.at }, { it.id }))

    /** The rules this device keeps, with the time of the last change, also those that were deleted. */
    fun autoFolders(): List<AutoFolderItem> = call { st.autoFolders.values.toList() }

    /** Sets a rule on every device, or deletes the one with its id when it has no folder. What is in the folder stays there. */
    fun setAutoFolder(rule: AutoFolder) = post {
        // As it will be on the other devices, which refuse a rule that asks for nothing.
        val clean = AutoFolder.clean(rule.toJson()) ?: return@post
        val old = st.autoFolders[clean.id]
        if (clean != old?.rule && (old != null || !clean.isDeleted)) keepAutoFolders(listOf(AutoFolderItem(timeOfChange(old?.ts ?: 0), clean)), from = null)
    }

    /** Keeps the rules that win over the ones here, and passes them on. */
    private fun keepAutoFolders(items: List<AutoFolderItem>, from: MemberSession?) {
        val changed = ArrayList<AutoFolderItem>()
        for (item in items) {
            val known = st.autoFolders[item.rule.id]
            if (!item.wins(known)) continue
            if (known == null && st.autoFolders.size >= MAX_AUTO_FOLDERS) {
                // The oldest deletion makes room. When there is none, there are more rules than anybody has.
                val oldest = st.autoFolders.values.filter { it.rule.isDeleted }.minByOrNull { it.ts } ?: continue
                st.autoFolders.remove(oldest.rule.id)
            }
            st.autoFolders[item.rule.id] = item
            changed.add(item)
        }
        if (changed.isEmpty()) return
        markPersist()
        for (s in online.values) if (s !== from && s.supportsAutoFolders) s.sendJson(Msg.autoFolders(changed))
        emit(EngineEvent.AutoFoldersChanged(currentAutoFolders()))
    }

    /** What was just copied here, in the folder of the rule it follows. */
    private fun inItsFolder(c: Clip): Clip {
        val rule = if (c.pinnable) AutoFolder.choose(currentAutoFolders(), AutoFolder.itemOf(c)) else null
        return if (rule == null) c else c.copy(pinned = true, pinTs = c.ts, folder = rule.folder, folderTs = c.ts)
    }

    /**
     * The same for clips from here when the text in an image or the title of a link has become known, unless the pin or the folder was changed since they were
     * copied.
     */
    private fun sortLater(clips: List<Clip>) {
        val rules = currentAutoFolders()
        if (rules.isEmpty()) return
        for (c in clips) if (c.src == deviceId && c.pinnable && !c.snippet && !c.keptHere && c.pinTs == c.folderTs && (c.pinTs == 0L || c.pinTs == c.ts)) {
            AutoFolder.choose(rules, AutoFolder.itemOf(c))?.let { sort(listOf(c.id), it.folder) }
        }
    }

    /**
     * Applies the rule [id] to what is there already, and returns how many clips follow it (PROTOCOL §16.4). Runs on the caller's thread, because it looks at the whole
     * history. [kinds]: what a clip is, for an app that knows it already.
     */
    fun sortHistory(id: String, kinds: (Clip) -> Set<ItemKind> = TextKinds::of): Int {
        val (list, rules) = call { history.list to currentAutoFolders() }
        val rule = rules.firstOrNull { it.id == id.lowercase() } ?: return 0
        val clips = following(list, rule, rules, kinds)
        // In parts, so that the engine can do other things in between.
        for (part in clips.chunked(FOLDER_ITEMS)) post { sort(part.map { it.id }, rule.folder) }
        return clips.size
    }

    /** Puts clips into a folder and pins them, as a change of now. */
    private fun sort(ids: List<String>, folder: String) {
        val changed = ids.mapNotNull { history[it] }.filter { it.folder != folder }.map { it.copy(folder = folder, folderTs = timeOfChange(it.folderTs)) }
        changed.forEach(::replaceFolder)
        passOnFolders(changed, from = null)
        pin(ids.mapNotNull { history[it] }, true)
    }

    // ---- connection check (PROTOCOL §13.6) ----

    private fun finishChecksWhenConnected() {
        if (checks.isEmpty() || roster(deviceId).any { !online.containsKey(it.id) }) return
        checks.toList().forEach(::finishCheck)
    }

    private fun finishCheck(check: ConnectionCheck) {
        if (!checks.remove(check)) return
        val repair = repairStates(clock())
        check.completion(roster(deviceId).map { m ->
            val session = online[m.id]
            when {
                session != null -> MemberCheck(m.id, MemberCheck.State.CONNECTED, session.route)
                followsByItself(m.id) -> MemberCheck(m.id, MemberCheck.State.WAITING)
                m.id in repair || m.id in check.mismatched -> MemberCheck(m.id, MemberCheck.State.PAIRING)
                discovered[m.id]?.groupTag == group.tag -> MemberCheck(m.id, MemberCheck.State.BLOCKED)
                else -> MemberCheck(m.id, MemberCheck.State.MISSING)
            }
        })
    }

    // ---- members ----

    /** Checking a record takes a moment, so no more of them than one that is too much. */
    private fun parseMembers(obj: JsonObject, name: String = "members"): List<MemberRecord> =
        obj.arr(name)?.objects().orEmpty().take(MAX_MEMBERS + 1).mapNotNull { MemberRecord.fromJson(it) }

    private fun mergeMembers(incoming: List<MemberRecord>, from: MemberSession?) {
        val changed = ArrayList<MemberRecord>()
        // What the one that sent them has wrong.
        val corrected = ArrayList<MemberRecord>()
        var mustLeave = false
        val now = clock()
        for (r in incoming) {
            // One without a time that counts, or of more members than any group has (PROTOCOL §0).
            if (r.updatedAt <= 0 || st.members.size >= MAX_MEMBERS && r.id !in st.members) continue
            if (r.id == deviceId) {
                val own = ownRecord
                if (r.removed && r.updatedAt >= own.updatedAt) mustLeave = true
                // The others know another key of this device, one it had before or one that somebody made up. They only take the right one with a later time (§16.2).
                else if (r.key != null && r.key != own.key && now - own.updatedAt > CORRECTION_MS) {
                    corrected.add(own.copy(addedAt = timeOfChange(max(own.addedAt, r.addedAt)), updatedAt = timeOfChange(max(own.updatedAt, r.updatedAt))))
                }
                continue
            }
            val known = st.members[r.id]
            if (known?.removed == true && !r.removed && r.updatedAt > max(now + CLOCKS_APART_MS, known.updatedAt + 1)) {
                // It was removed, and a record says that it was added again long after today. No clock is that wrong, so the removal has to win everywhere (§16.2).
                corrected.add(known.copy(updatedAt = timeOfChange(r.updatedAt)))
                continue
            }
            val merged = MemberRecord.merge(known, r)?.let { if (known == null) it else withKey(it, known) } ?: continue
            if (merged == known) continue
            // A member that joins (or rejoins) now uses the current key (PROTOCOL §12.8).
            if (known?.removed != false && !merged.removed) st.lastSession[r.id] = now
            st.members[r.id] = merged
            changed.add(merged)
        }
        for (r in corrected) st.members[r.id] = r
        if (corrected.isNotEmpty()) from?.sendJson(Msg.members(corrected))
        changed.addAll(corrected)
        if (changed.isNotEmpty()) {
            markPersist()
            pruneOldKeys()
            pruneRules()
            for (r in changed) if (r.removed) {
                for (s in sessions.toList()) if (s.peerId == r.id) s.bye("removed")
                forget(r.id)
            }
            for ((pid, o) in online) if (o !== from && st.members[pid]?.removed != true) o.sendJson(Msg.members(told(changed)))
            emit(EngineEvent.MembersChanged(memberList()))
        }
        if (mustLeave) leave("removed", announce = false)
    }

    /**
     * [leaving]: the key of the group this device merges out of, kept so that its other members can follow (PROTOCOL §5.3). Without it,
     * earlier keys are dropped as well.
     */
    private fun switchGroup(g: Group, leaving: OldKey? = null) {
        st.oldKeys = if (leaving == null) emptyList() else (st.oldKeys.filter { it.tag != g.tag && it.tag != leaving.tag } + leaving).takeLast(OldKey.MOST)
        handovers.clear()
        compared.clear()
        st.added.clear()
        st.shown.clear()
        st.doubted.clear()
        group = g
        fileTransfers.discardInactive(g.id)
        st.groupId = g.id
        st.groupKey = g.key
        st.joinedAt = g.createdAt
        // Clear markers, remembered pins and rotations belong to a group (PROTOCOL §12.2, §12.4, §12.8).
        st.clearMarker = null
        st.pendingPins.clear()
        st.pendingFolders.clear()
        st.pendingKeywords.clear()
        st.rekeyedAt = 0
        st.lastSession.clear()
        ticket = null
    }

    private fun closeAllSessions(reason: String) {
        for (s in sessions.toList()) s.bye(reason)
        online.clear()
        batteries.keys.toList().forEach(::forgetBattery)
        dialing.clear()
        calling.clear()
        backoff.clear()
    }

    private fun leave(reason: String, announce: Boolean) {
        val now = clock()
        if (announce) {
            val me = ownRecord.copy(removed = true, updatedAt = timeOfChange(ownRecord.updatedAt))
            for (o in online.values) o.sendJson(Msg.members(listOf(me)))
        }
        closeAllSessions(if (reason == "removed") "shutdown" else "leaving")
        codeInvite?.let { ci ->
            codeInvite = null
            ci.decision.completeExceptionally(IOException("left group"))
            if (ci.prompt != null) emit(EngineEvent.PairPromptDismissed)
        }
        switchGroup(Group.create(now))
        st.members.clear()
        st.members[deviceId] = freshOwnRecord(now)
        pruneRules()
        st.endpoints.clear()
        st.lastSeen.clear()
        persistDirty = true
        writeNow()
        emit(EngineEvent.Left(reason))
        emit(EngineEvent.MembersChanged(memberList()))
    }

    // =====================================================================================
    // Pairing — inviter
    // =====================================================================================

    private fun currentTicketSecret(): ByteArray? {
        val t = ticket ?: return null
        return if (t.expiresAt > clock()) t.secret else null
    }

    private fun ticketDecryptFailed(secret: ByteArray) {
        val t = ticket ?: return
        if (!t.secret.contentEquals(secret)) return
        t.failures++
        if (t.failures >= 10) {
            ticket = null
            emit(EngineEvent.TicketExpired)
        }
    }

    private fun parseProposal(plain: ByteArray, pid: String): Proposal? {
        if (plain.isEmpty() || plain[0] != Plain.TYPE_JSON) return null
        val obj = try { Wire.parseObject(plain, 1) } catch (_: Exception) { return null }
        val t = obj.str("t")
        if (t != "pair_offer" && t != "pair_request") return null
        val device = MemberRecord.fromJson(obj.obj("device"))?.copy(id = pid) ?: return null
        val roster = parseMembers(obj, "roster")
        val theirs = obj.str("group")?.lowercase()
        return call {
            // A request that lists other devices of another group is an offer: joining here would cut them off (§5.3).
            val offer = t == "pair_offer" || (theirs != null && theirs != group.id && roster.size > 1)
            Proposal(device, offer, rejoining = offer && theirs == group.id, local = roster(pid), other = roster.filter { it.id != deviceId })
        }
    }

    private fun servePairQr(conn: Conn, hello: HelloFrame, pid: String, e: ByteArray) {
        val secret = call { if (running && !paused) currentTicketSecret() else null }
        if (secret == null) { reject(conn, "no_ticket"); return }
        val n = hello.nonce
        if (n == null || n.isEmpty()) { reject(conn, "bad_request"); return }
        val eph = P256.generate()
        val z = try { P256.ecdh(eph.private, e) } catch (_: Exception) { reject(conn, "bad_request"); return }
        val ns = Crypto.random(16)
        val helloS = Hello.pairQr(deviceId, eph.publicX963, ns)
        conn.write(helloS)
        val th = Crypto.sha256(hello.raw, helloS)
        val ch = SecureChannel.fromOkm(Crypto.hkdf(z, secret, concat("nearclip-pair-qr".utf8, th), 64), isClient = false)
        val frame = conn.read()
        val plain = try { ch.open(frame) } catch (_: Exception) {
            post { ticketDecryptFailed(secret) }
            conn.close()
            return
        }
        val proposal = parseProposal(plain, pid) ?: run { conn.close(); return }
        if (proposal.offer) {
            if (!proposal.merging) {
                conn.write(ch.seal(Plain.json(Msg.error("invite_here"))))
                lingerClose(conn)
                return
            }
            val ci = call {
                if (currentTicketSecret()?.contentEquals(secret) != true) return@call null
                reserveCodePairing(conn)?.also { ticket = null }
            } ?: run { conn.close(); return }
            servePairDecision(conn, hello, pid, ci, ch, Sas.compute(th), proposal)
            return
        }
        val accept = call { inviterAccept(pid, proposal.device, secret) } ?: run { conn.close(); return }
        conn.write(ch.seal(Plain.json(accept)))
        lingerClose(conn)
    }

    private fun reserveCodePairing(conn: Conn): CodeInvite? {
        val now = clock()
        while (codeAttempts.isNotEmpty() && now - codeAttempts.first() > 60_000) codeAttempts.removeFirst()
        val cur = codeInvite
        if (cur != null && !cur.conn.closed) return null
        if (codeAttempts.size >= 10) return null
        codeAttempts.addLast(now)
        return CodeInvite(conn).also { codeInvite = it }
    }

    private fun servePairCode(conn: Conn, hello: HelloFrame, pid: String, e: ByteArray) {
        val ci = call { if (running && !paused) reserveCodePairing(conn) else null }
        if (ci == null) { reject(conn, "busy"); return }
        try {
            val me = call { ownRecord }
            val eph = P256.generate()
            val z = P256.ecdh(eph.private, e)
            val ns = Crypto.random(16)
            val commit = Crypto.sha256("nearclip-commit".utf8, eph.publicX963, e, ns)
            val helloS = Hello.pairCodeInviter(deviceId, eph.publicX963, commit, me.name, me.platform)
            conn.write(helloS)
            val nonce = HelloFrame(conn.read())
            if (nonce.t != "pair_nonce") throw HandshakeError("protocol")
            val nc = nonce.nonce?.takeIf { it.isNotEmpty() && it.size <= 64 } ?: throw HandshakeError("protocol")
            conn.write(Msg.pairNonce(ns))
            val th = Crypto.sha256(hello.raw, helloS, nc, ns)
            val sas = Sas.compute(th)
            val ch = SecureChannel.fromOkm(Crypto.hkdf(z, "nearclip-pair-code".utf8, th, 64), isClient = false)
            val proposal = parseProposal(ch.open(conn.read()), pid) ?: throw HandshakeError("protocol")
            servePairDecision(conn, hello, pid, ci, ch, sas, proposal)
        } catch (ex: Exception) {
            post { if (codeInvite === ci) codeInvite = null }
            conn.close()
            throw ex
        }
    }

    private fun servePairDecision(conn: Conn, hello: HelloFrame, pid: String, ci: CodeInvite, ch: SecureChannel, sas: String, proposal: Proposal) {
        var timedOut = false
        var promptName: String? = hello.name
        try {
            val offer = proposal.offer
            val merging = proposal.merging
            val local = proposal.local
            val refusal = { if (join != null) "busy" else if (!running || paused || !canAccept(pid, proposal)) "group_changed" else null }
            if (offer) call(refusal)?.let {
                conn.write(ch.seal(Plain.json(Msg.error(it))))
                return
            }
            val req = proposal.device
            val name = req.name.ifBlank { hello.name ?: "" }
            val platform = req.platform.ifBlank { hello.platform ?: "" }
            promptName = name
            // Members that cannot be moved right now follow when they connect again (§5.3).
            val waiting = if (!merging) emptyList() else call {
                local.filter { it.id != deviceId && online[it.id]?.takeIf { s -> !s.closed }?.supportsMerge != true }.map { it.name }
            }
            val shown = if (merging) (local + proposal.other).distinctBy { it.id }.joinToString { it.name } else name
            val prompt = PairPromptInfo(pid, shown, platform, sas, merging, waiting)
            val ours = call {
                if (codeInvite === ci) {
                    ci.prompt = prompt
                    emit(EngineEvent.PairPrompt(prompt))
                    true
                } else {
                    false
                }
            }
            if (!ours) return
            // Read once while the user decides. For an offer this same read receives
            // the final pair_accept, so a cancellation watcher cannot steal that frame.
            conn.setReadTimeout(0)
            val reply = CompletableFuture<ByteArray>()
            io.execute {
                try { reply.complete(conn.read()) } catch (e: Exception) { reply.completeExceptionally(e) }
                ci.decision.completeExceptionally(IOException("joiner left"))
            }
            val accepted: Boolean? = try {
                ci.decision.get(config.pairingDecisionMs, TimeUnit.MILLISECONDS)
            } catch (_: TimeoutException) {
                timedOut = true
                null
            } catch (_: ExecutionException) {
                null
            }
            when (accepted) {
                true -> if (offer) {
                    val incoming = if (merging) told(local).map { it.copy(historyToken = newId()) } else emptyList()
                    val op = JoinOp("offer", name, incoming.firstOrNull { it.id == deviceId }?.historyToken ?: newId())
                    val refused = call(refusal)
                    val record = if (refused != null) null else call {
                        if (join != null) return@call null
                        op.conn = conn
                        join = op
                        ownRecord.copy(removed = false, historyToken = op.historyToken)
                    }
                    if (record == null) {
                        conn.write(ch.seal(Plain.json(Msg.error(refused ?: "busy"))))
                        return
                    }
                    try {
                        conn.write(ch.seal(Plain.json(Msg.pairRequest(record, roster = incoming))))
                        val acceptedGroup = parsePairResult(openReply(reply.get(config.pairingDecisionMs, TimeUnit.MILLISECONDS), ch))
                        call {
                            if (acceptedGroup.device.id != pid || join !== op || !canAccept(pid, proposal)) return@call
                            if (!merging) {
                                completeJoin(op, acceptedGroup, null)
                                return@call
                            }
                            // Members in both lists keep the token the initiator's group knows them by.
                            val shared = proposal.other.map { it.id }.toSet()
                            if (acceptedGroup.members.filterNot { it.removed }.map { it.id }.toSet() == local.map { it.id }.toSet() + shared &&
                                incoming.all { r -> r.id in shared || acceptedGroup.members.any { it.id == r.id && it.historyToken == r.historyToken } }) {
                                val old = group.id
                                installMerge(acceptedGroup.groupId, acceptedGroup.key, acceptedGroup.members, true)
                                if (group.id != old) {
                                    notePaired(pid, acceptedGroup.device.key)
                                    markPersist()
                                    emit(EngineEvent.Paired(group.id, pid, req.name, req.platform, joined = false))
                                }
                            } else {
                                log("merge does not match what was approved")
                            }
                        }
                    } finally {
                        post { if (join === op) join = null }
                    }
                } else {
                    val accept = call { inviterAccept(pid, req, null) } ?: throw HandshakeError("io")
                    conn.write(ch.seal(Plain.json(accept)))
                }
                false -> conn.write(ch.seal(Plain.json(Msg.PAIR_DECLINE)))
                null -> Unit
            }
        } catch (ex: Exception) {
            log("code pairing with ${pid.take(8)} ended: ${ex.message ?: ex.javaClass.simpleName}")
        } finally {
            val name = promptName
            post {
                if (codeInvite === ci) {
                    codeInvite = null
                    if (ci.prompt != null) emit(EngineEvent.PairPromptDismissed)
                }
                if (timedOut) emit(EngineEvent.PairFailed("timeout", name))
            }
            lingerClose(conn)
        }
    }

    private fun inviterAccept(pid: String, rec: MemberRecord, ticketSecret: ByteArray?, initiated: Boolean = false, incoming: List<MemberRecord> = emptyList()): JsonObject? {
        if (ticketSecret != null) {
            val t = ticket
            if (t == null || !t.secret.contentEquals(ticketSecret) || t.expiresAt <= clock()) return null
            ticket = null
        }
        val now = clock()
        val existing = st.members[pid]
        // Later than any pairing before, so that everybody takes the key it has now (PROTOCOL §16.2).
        val r = rec.copy(id = pid, addedAt = timeOfChange(existing?.addedAt ?: 0), updatedAt = timeOfChange(existing?.updatedAt ?: 0), removed = false)
        val added = listOf(r) + incoming.filter { it.id != pid }.map { m ->
            val known = st.members[m.id]
            // Listed in both groups: the device may be in this one, so the token it uses here stays (PROTOCOL §5.3).
            if (known?.removed == false) (if (m.updatedAt > known.updatedAt) m else known).copy(historyToken = known.historyToken, addedAt = known.addedAt, key = known.key ?: m.key)
            else m.copy(addedAt = timeOfChange(known?.addedAt ?: 0), updatedAt = maxOf(m.updatedAt, timeOfChange(known?.updatedAt ?: 0)))
        }
        for (m in added) {
            st.members[m.id] = m
            st.lastSession[m.id] = now
            if (m.id !in st.doubted) st.added[m.id] = m.key.orEmpty()
        }
        notePaired(pid, r.key)
        // Whoever was removed before is a member again.
        st.oldKeys = st.oldKeys.map { k -> k.copy(gone = k.gone - added.map { it.id }.toSet()) }
        markPersist()
        for ((opid, o) in online) if (opid != pid) o.sendJson(Msg.members(added))
        emit(EngineEvent.MembersChanged(memberList()))
        emit(EngineEvent.Paired(group.id, pid, r.name, r.platform, joined = initiated))
        return Msg.pairAccept(group.id, group.key, ownRecord, told())
    }

    // =====================================================================================
    // Pairing — joiner
    // =====================================================================================

    private fun runJoin(op: JoinOp, targets: List<DialCandidate>, handshake: (Conn) -> PairAccept?) {
        var conn: Conn? = null
        try {
            val (sock, cand) = try {
                Conn.race(targets, config.connectTimeoutMs, io)
            } catch (e: IOException) {
                log("no way to the inviter: ${e.message}")
                throw PairError("unreachable")
            }
            conn = Conn(sock)
            op.conn = conn
            op.endpoint = cand.address
            if (op.cancelled) throw PairError("cancelled")
            val accept = handshake(conn)
            if (accept != null) post { completeJoin(op, accept, cand.address) }
        } catch (e: PairError) {
            post { finishJoin(op, e.reason) }
        } catch (e: SocketTimeoutException) {
            post { finishJoin(op, "timeout") }
        } catch (e: Exception) {
            log("joining ended: ${e.message ?: e.javaClass.simpleName}")
            post { finishJoin(op, if (op.reachedInviter) "io" else "unreachable") }
        } finally {
            conn?.close()
        }
    }

    private fun finishJoin(op: JoinOp, reason: String) {
        if (join !== op) return
        join = null
        emit(EngineEvent.PairFailed(reason, op.peerName))
    }

    private fun openReply(frame: ByteArray, ch: SecureChannel): JsonObject {
        val plain = try { ch.open(frame) } catch (e: IOException) { throw e } catch (e: Exception) { throw PairError("protocol") }
        if (plain.isEmpty() || plain[0] != Plain.TYPE_JSON) throw PairError("protocol")
        return try { Wire.parseObject(plain, 1) } catch (_: Exception) { throw PairError("protocol") }
    }

    private fun parsePairResult(obj: JsonObject): PairAccept {
        when (obj.str("t")) {
            "pair_accept" -> {
                val g = obj.obj("group") ?: throw PairError("protocol")
                val gid = normalizeId(g.str("id")) ?: throw PairError("protocol")
                val key = B64u.decodeOrNull(g.str("key"))?.takeIf { it.size == 32 } ?: throw PairError("protocol")
                val device = MemberRecord.fromJson(obj.obj("device")) ?: throw PairError("protocol")
                return PairAccept(gid, key, device, parseMembers(obj))
            }
            "pair_decline" -> throw PairError("declined")
            "error" -> throw PairError(obj.str("code") ?: "error")
            else -> throw PairError("protocol")
        }
    }

    private fun qrHandshake(op: JoinOp, conn: Conn, uri: PairingUri, me: MemberRecord): PairAccept? {
        conn.setReadTimeout(config.handshakeTimeoutMs)
        val eph = P256.generate()
        val nc = Crypto.random(16)
        val helloC = Hello.pairQr(deviceId, eph.publicX963, nc)
        conn.write(helloC)
        val resp = HelloFrame(conn.read())
        if (resp.t == "error") throw PairError(resp.code ?: "error")
        op.reachedInviter = true
        if (resp.t != "hello" || resp.mode != "pair-qr") throw PairError("protocol")
        if (resp.version != 1L) throw PairError("version")
        val pid = resp.id ?: throw PairError("protocol")
        if (pid != uri.inviterId) throw PairError("wrong_device")
        val e = resp.ephemeral ?: throw PairError("protocol")
        val z = try { P256.ecdh(eph.private, e) } catch (_: Exception) { throw PairError("protocol") }
        val th = Crypto.sha256(helloC, resp.raw)
        val ch = SecureChannel.fromOkm(Crypto.hkdf(z, uri.ticket, concat("nearclip-pair-qr".utf8, th), 64), isClient = true)
        return sendPairRequest(op, conn, ch, pid, Sas.compute(th), me, uri.name, "")
    }

    private fun codeHandshake(op: JoinOp, conn: Conn, me: MemberRecord): PairAccept? {
        conn.setReadTimeout(config.handshakeTimeoutMs)
        val eph = P256.generate()
        val nc = Crypto.random(16)
        val helloC = Hello.pairCodeJoiner(deviceId, eph.publicX963, me.name, me.platform)
        conn.write(helloC)
        val resp = HelloFrame(conn.read())
        if (resp.t == "error") throw PairError(resp.code ?: "error")
        op.reachedInviter = true
        if (resp.t != "hello" || resp.mode != "pair-code") throw PairError("protocol")
        if (resp.version != 1L) throw PairError("version")
        val pid = resp.id ?: throw PairError("protocol")
        if (pid == deviceId) throw PairError("self")
        val e = resp.ephemeral ?: throw PairError("protocol")
        val commit = resp.commit?.takeIf { it.size == 32 } ?: throw PairError("protocol")
        resp.name?.takeIf { it.isNotBlank() }?.let { op.peerName = it }
        conn.write(Msg.pairNonce(nc))
        val nonce = HelloFrame(conn.read())
        if (nonce.t == "error") throw PairError(nonce.code ?: "error")
        if (nonce.t != "pair_nonce") throw PairError("protocol")
        val ns = nonce.nonce?.takeIf { it.isNotEmpty() } ?: throw PairError("protocol")
        val expected = Crypto.sha256("nearclip-commit".utf8, e, eph.publicX963, ns)
        if (!MessageDigest.isEqual(expected, commit)) throw PairError("commit")
        val z = try { P256.ecdh(eph.private, e) } catch (_: Exception) { throw PairError("protocol") }
        val th = Crypto.sha256(helloC, resp.raw, nc, ns)
        val sas = Sas.compute(th)
        val ch = SecureChannel.fromOkm(Crypto.hkdf(z, "nearclip-pair-code".utf8, th, 64), isClient = true)
        return sendPairRequest(op, conn, ch, pid, sas, me, resp.name ?: "", resp.platform ?: "")
    }

    private fun sendPairRequest(op: JoinOp, conn: Conn, ch: SecureChannel, pid: String, sas: String,
                                me: MemberRecord, peerName: String, platform: String): PairAccept? {
        val (start, groupId, local) = call {
            if (join !== op) throw PairError("cancelled")
            val start = pairingStart(pid)
            if (op.kind == "code" || start == PairingStart.OFFER) {
                op.sas = sas
                emit(EngineEvent.PairSas(sas, peerName, platform))
            }
            Triple(start, group.id, told(roster(pid)))
        }
        val offer = start == PairingStart.OFFER
        val request = if (start == PairingStart.JOIN) Msg.pairRequest(me)
            else Msg.pairRequest(if (offer) me.copy(historyToken = null) else me, offer, local, groupId)
        conn.write(ch.seal(Plain.json(request)))
        // A scanned code needs no decision on the other device, unless that device turns the request into an offer.
        conn.setReadTimeout(if (op.kind == "qr" && start == PairingStart.JOIN) 30_000 else (config.pairingDecisionMs + 10_000).toInt())
        val frame = try { conn.read() } catch (e: SocketTimeoutException) { throw e }
            catch (e: IOException) { throw if (offer) PairError("invite_here") else e }
        val reply = openReply(frame, ch)
        if (reply.str("t") != "pair_request" || start == PairingStart.JOIN) {
            if (offer && reply.str("t") == "pair_accept") throw PairError("protocol")
            return parsePairResult(reply).also { if (it.device.id != pid) throw PairError("wrong_device") }
        }
        val peer = MemberRecord.fromJson(reply.obj("device"))?.copy(id = pid)?.takeIf { it.historyToken != null } ?: throw PairError("protocol")
        val other = parseMembers(reply, "roster")
        val merging = other.isNotEmpty()
        val approval = CompletableFuture<Boolean>()
        call {
            if (join !== op) throw PairError("cancelled")
            op.sas = sas
            op.approval = approval
            if (merging && !validMerge(pid, local, other, tokens = true)) throw PairError("group_changed")
            val name = if (merging) (local + other).distinctBy { it.id }.joinToString { it.name } else peer.name
            emit(EngineEvent.PairSas(sas, name, peer.platform, confirmOffer = true, merge = merging))
        }
        val confirmed = try { approval.get(config.pairingDecisionMs, TimeUnit.MILLISECONDS) }
            catch (_: TimeoutException) { throw PairError("timeout") }
        val accept = call {
            if (!confirmed || join !== op || op.cancelled) throw PairError("cancelled")
            if (group.id != groupId || !rosterMatches(pid, local) || (merging && !validMerge(pid, local, other, tokens = true))) throw PairError("group_changed")
            join = null
            op.endpoint?.let { st.endpoints[pid] = mutableListOf(it) }
            inviterAccept(pid, peer, null, initiated = true, incoming = other)
        } ?: throw PairError("io")
        conn.write(ch.seal(Plain.json(accept)))
        post {
            if (group.id != groupId) return@post
            // An attempt at an old address may still be waiting for its timeout.
            dialing.remove(pid)
            backoff.remove(pid)
            dialMember(pid, dialCandidates(pid))
        }
        return null
    }

    private fun completeJoin(op: JoinOp, accept: PairAccept, ep: Endpoint?) {
        if (join !== op) return
        join = null
        val now = clock()
        val inviter = accept.device.id
        // Only 1.5.0 accepts a request that would cut off this device's others; newer versions turn it into an offer (§5.3).
        if (accept.groupId != group.id && hasOthers(inviter)) {
            emit(EngineEvent.PairFailed("group_conflict", accept.device.name))
            return
        }
        // A same-group repair must not broadcast a removal to current members.
        if (group.id != accept.groupId && st.members.values.any { it.id != deviceId && !it.removed }) {
            val gone = ownRecord.copy(removed = true, updatedAt = timeOfChange(ownRecord.updatedAt))
            for (o in online.values) o.sendJson(Msg.members(listOf(gone)))
        }
        closeAllSessions("leaving")
        switchGroup(Group(accept.groupId, accept.key, now))
        st.members.clear()
        for (r in accept.members + accept.device) {
            val cur = st.members[r.id]
            if (cur == null || r.updatedAt > cur.updatedAt || (r.updatedAt == cur.updatedAt && r.removed)) st.members[r.id] = r
        }
        notePaired(inviter, accept.device.key)
        val mine = st.members[deviceId]
        st.members[deviceId] = (mine ?: freshOwnRecord(now)).copy(
            name = st.deviceName, platform = config.platform, model = config.model, app = config.appVersion, key = st.identity.key,
            removed = false, updatedAt = timeOfChange(mine?.updatedAt ?: 0), historyToken = op.historyToken,
        )
        pruneRules()
        st.endpoints.clear()
        st.lastSeen.clear()
        if (ep != null) st.endpoints[inviter] = mutableListOf(ep)
        persistDirty = true
        writeNow()
        emit(EngineEvent.MembersChanged(memberList()))
        emit(EngineEvent.Paired(group.id, inviter, accept.device.name, accept.device.platform, joined = true))
        dialMember(inviter, dialCandidates(inviter))
        for (d in discovered.values.toList()) if (d.groupTag == group.tag && d.id != inviter) considerDial(d)
    }

    companion object {
        const val AUTOMATIC_TRANSFER_LIMIT = FileTransfers.AUTO_LIMIT
        const val DAY = 86_400_000L
        const val HOUR = 3_600_000L
        private const val HANDOVER_LIMIT = 6
        /** How long a device that was just added gets redialed every second when it does not know the group yet. */
        private const val SETTLING_MS = 10_000L
        const val SESSION_READ_TIMEOUT_MS = 60_000
        /** A transfer that makes no progress for this long is reported as failed (PROTOCOL §6.6). */
        const val TRANSFER_TIMEOUT_MS = 60_000L
        /** Pin changes remembered for clips that are not stored yet (PROTOCOL §12.4). */
        private const val MAX_PENDING_PINS = 1000
        /** Ids in one want message (PROTOCOL §6.2): Swift before 1.7 answers no more of them. */
        private const val WANTED = 500
        /** Results in one imgtext message (PROTOCOL §13.4). */
        private const val IMAGE_TEXTS = 50
        /** Items in one folder message, in one with titles, and in one with keywords (PROTOCOL §14.3, §14.4, §15.2). */
        private const val FOLDER_ITEMS = 200
        private const val TITLES = 50
        private const val KEYWORD_ITEMS = 200
        /** The first version that keeps to rules (PROTOCOL §14.5). */
        const val RULES_SINCE = "1.7.0"
        private const val MAX_RULES = 256
        private const val MAX_PASSED_OVER = 5000
        /**
         * Deletions that are remembered, and members that are taken from other devices, removed ones included. More than anybody has:
         * they are here for a device that lists millions.
         */
        internal const val MAX_TOMBSTONES = 20_000
        internal const val MAX_MEMBERS = 1000
        /** How long deletions and the clear marker are remembered (PROTOCOL §16.3). */
        private const val DELETIONS_KEPT = 365 * DAY
        /** How long a device that has another key may take to give it to this one (PROTOCOL §16.2). */
        private const val KEY_TIMEOUT_MS = 15_000L
        /** So far apart the clocks of two devices can be at most: one that is ahead by more is not believed that somebody was added again. */
        private const val CLOCKS_APART_MS = 2 * DAY
        /** This device says at most so often that the others know a wrong key of it. */
        private const val CORRECTION_MS = 60_000L
        /** So long a member with another key than before is not given a key of the group by itself (PROTOCOL §16.2). */
        private const val DOUBT_MS = 30 * DAY
        /** Folders that fill themselves, deleted ones included (PROTOCOL §16.4). */
        private const val MAX_AUTO_FOLDERS = 200
        /** The most that one day of another device counts for the progress. */
        private const val MOST_IN_A_DAY = 100_000
        private const val PUBLISH_EVERY_MS = 200L
        private const val REPORT_EVERY_NS = 250_000_000L
        private const val BATTERY_STEP = 5
        private const val BATTERY_INTERVAL_MS = 60_000L

        /**
         * The clips that [rule], one of the [rules], would put into its folder: those that follow it and were never in a folder (PROTOCOL §16.4). It goes through all
         * of them, so not on the thread of the interface.
         */
        fun following(clips: List<Clip>, rule: AutoFolder, rules: Collection<AutoFolder>, kinds: (Clip) -> Set<ItemKind> = TextKinds::of): List<Clip> = clips.filter { c ->
            if (!c.pinnable || c.snippet || c.folderTs > 0) return@filter false
            val item = AutoFolder.itemOf(c, kinds(c))
            // Most fit no rule at all.
            rule.fits(item) && AutoFolder.choose(rules, item)?.id == rule.id
        }
    }
}
