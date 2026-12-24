package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.Reception
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.Store
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.text.Normalizer

data class FileTransfer(
    val id: String,
    val peer: String,
    val group: String,
    val name: String,
    val size: Long,
    val sha: String,
    val outgoing: Boolean,
    val created: Long,
    val status: String,
    val bytes: Long = 0,
    val hidden: Boolean = false,
    val savedLocally: Boolean = true,
    val payloadId: String? = null,
    /** Why it does not go on: policy, peer_policy, wifi (it waits for a connection that is not metered, PROTOCOL §14.6) or stalled. */
    val waitReason: String? = null,
    /** Copied files (PROTOCOL §12.7): the batch, its file count and total size, and when it was copied (local clock). */
    val batch: String? = null,
    val batchCount: Int = 0,
    val batchTotal: Long = 0,
    val copiedAt: Long = 0,
    /** The user accepted it while it would use mobile data, so it goes on over mobile data (PROTOCOL §14.6). */
    val overMobile: Boolean = false,
    /** When it was complete here, 0 before that and on files from before 1.7. */
    val completedAt: Long = 0,
    /** Where the app put it outside Nearclip, and the name of the folder. Nearclip keeps no copy of it then. */
    val savedTo: String? = null,
    val savedIn: String? = null,
) {
    internal val storageId get() = payloadId ?: id
    val inLibrary get() = !outgoing && status == "completed" && savedLocally && bytes >= 0
    val terminal: Boolean get() = status in setOf("completed", "declined", "cancelled", "failed")
}

/** The copied batch a file belongs to (PROTOCOL §12.7). */
internal class BatchInfo(val batch: String, val count: Int, val total: Long, val copiedAt: Long)

internal class FileTransfers(
    private val store: Store,
    private val clock: () -> Long,
    private val runIo: (() -> Unit) -> Unit,
    private val post: (() -> Unit) -> Unit,
) {
    companion object {
        const val AUTO_LIMIT = 30_000_000
        /** Taken over mobile data without asking at first (PROTOCOL §14.6). */
        const val MOBILE_LIMIT = 10_000_000
        const val SIZE_LIMIT = 0x1_0000_0000L * Plain.CHUNK_SIZE
        /** A copied batch: at most 20 files and 200,000,000 bytes (PROTOCOL §12.7). */
        const val BATCH_FILES = 20
        const val BATCH_BYTES = 200_000_000L
        private const val CAPACITY = 200
        private const val RETAINED_RECEIPTS = 800
        private const val JOURNAL = "file-transfers"
        private val shaPattern = Regex("[0-9a-f]{64}")

        /**
         * Names travel, and are stored, in NFC (PROTOCOL §6.8), without control characters and the marks that reorder text: with one of
         * those a program can look like a picture.
         */
        internal fun safeName(name: String): String =
            Normalizer.normalize(name.substringAfterLast('/').substringAfterLast('\\'), Normalizer.Form.NFC)
                .filterNot(GroupRules::isHidden).trim().take(160).trimEnd { it.isHighSurrogate() }.takeUnless { it in setOf("", ".", "..") } ?: "File"
    }

    /** "Receive copied files automatically". */
    @Volatile var receiveCopiedFiles = true
    /** The largest sizes taken without asking, null for any size and 0 for none (PROTOCOL §14.6). */
    var wifiLimit: Long? = AUTO_LIMIT.toLong()
    var mobileLimit: Long? = MOBILE_LIMIT.toLong()
    /** Whether this session uses mobile data, or without one, whether the next would. */
    var usesMobileData: (MemberSession?) -> Boolean = { false }
    /** Whether this device's rule takes files that were copied at this time (PROTOCOL §14.5). */
    var takesFilesCopiedAt: (Long) -> Boolean = { true }
    /** Every file of a copied batch from a member is complete. */
    var onBatchComplete: (batch: String, peer: String, files: List<FileTransfer>) -> Unit = { _, _, _ -> }

    private val root = store.transferDirectory()
    private val payloads = TransferPayload(root, store.transferKey())
    private data class Pull(val session: MemberSession, var received: Long, val end: Long, var updated: Long, var retry: Int = 0)
    private val pulls = HashMap<String, Pull>()
    private val remotePaused = HashMap<String, MemberSession>()
    /** Accepted files that wait on this session until the connection is an ordinary one (PROTOCOL §14.6). */
    private val held = HashMap<String, MemberSession>()
    private val items = LinkedHashMap<String, FileTransfer>()
    private val verifying = HashMap<String, MemberSession>()

    init {
        root.mkdirs()
        val array = runCatching { store.read(JOURNAL)?.let { Wire.json.parseToJsonElement(it) as JsonArray } }.getOrNull()
        array?.forEach { value ->
            val obj = value as? JsonObject ?: return@forEach
            val id = normalizeId(obj.str("id")) ?: return@forEach
            val peer = normalizeId(obj.str("peer")) ?: return@forEach
            val group = normalizeId(obj.str("group")) ?: return@forEach
            val size = obj.long("size")?.takeIf { it in 0..SIZE_LIMIT } ?: return@forEach
            val sha = obj.str("sha")?.takeIf(shaPattern::matches) ?: return@forEach
            val state = obj.str("status") ?: return@forEach
            val outgoing = obj.bool("outgoing") ?: false
            val bytes = obj.long("bytes") ?: 0
            val payloadId = obj.str("payloadId")
            if (payloadId != null && normalizeId(payloadId) != payloadId) return@forEach
            val batch = normalizeId(obj.str("batch"))
            items[id] = FileTransfer(id, peer, group, safeName(obj.str("name") ?: "File"), size, sha,
                outgoing, obj.long("created") ?: 0, state, bytes,
                obj.bool("hidden") ?: false, obj.bool("savedLocally") ?: true, payloadId,
                batch = batch, batchCount = if (batch != null) (obj.long("batchCount") ?: 1).toInt() else 0,
                batchTotal = if (batch != null) obj.long("batchTotal") ?: size else 0, copiedAt = obj.long("copiedAt") ?: 0,
                overMobile = obj.bool("overMobile") ?: false, completedAt = obj.long("completedAt") ?: 0,
                savedTo = obj.str("savedTo"), savedIn = obj.str("savedIn"))
        }
        val needed = items.values.filter(::needsContent)
        if (needed.isNotEmpty()) runIo { needed.forEach { runCatching { payloads.migrate(it) } } }
        // Nearclip ended while it took in a file, for example. Without a journal it is not clear what is needed.
        val leftovers = if (array == null) emptyList() else payloads.leftovers(needed.map { it.storageId }.toSet())
        if (leftovers.isNotEmpty()) runIo { leftovers.forEach { it.delete() } }
    }

    fun list(group: String, getSession: (String) -> MemberSession? = { null }, mayTransfer: (FileTransfer) -> Boolean = { true }) = items.values
        .filter { it.inLibrary || it.group == group && it.bytes >= 0 && !it.hidden }
        .map { item ->
            if (item.group != group) item.copy(hidden = true)
            else if (item.terminal) item
            else item.copy(waitReason = waitReason(item, getSession(item.peer), mayTransfer(item)))
        }.sortedByDescending { it.created }

    private fun waitReason(item: FileTransfer, session: MemberSession?, permitted: Boolean): String? = when {
        item.status == "offered" -> if (permitted && reception(item, session) == Reception.WIFI) "wifi" else null
        !permitted -> "policy"
        item.id in remotePaused -> "peer_policy"
        !item.outgoing && waitsForWifi(item, session) -> "wifi"
        pulls[item.id]?.let { it.retry > 0 || clock() - it.updated >= 8_000 } == true -> "stalled"
        else -> null
    }

    fun discardStage(id: String) { payloads.delete(id) }

    /** A received file, a transfer that goes on, or one that can be sent again. */
    private fun needsContent(item: FileTransfer) = item.inLibrary || !item.terminal || item.outgoing && item.status == "failed"

    /** A file for several devices is stored once, and goes with the last transfer that needs it. */
    private fun deletePayload(item: FileTransfer) {
        if (items.values.none { it.id != item.id && it.storageId == item.storageId && needsContent(it) }) payloads.delete(item.storageId)
    }

    fun stage(input: InputStream): Triple<String, Long, String> {
        val id = newId()
        val (size, sha) = payloads.stage(input, id, SIZE_LIMIT)
        return Triple(id, size, sha)
    }

    private fun save(item: FileTransfer): Boolean {
        val old = items.put(item.id, item)
        return try {
            persist()
            true
        } catch (_: Exception) {
            if (old == null) items.remove(item.id) else items[item.id] = old
            false
        }
    }

    private fun persist() = store.write(JOURNAL, JsonArray(items.values.map { item -> buildJsonObject {
        put("id", item.id); put("peer", item.peer); put("group", item.group); put("name", item.name)
        put("size", item.size); put("sha", item.sha); put("outgoing", item.outgoing)
        put("created", item.created); put("status", item.status); put("bytes", item.bytes)
        put("hidden", item.hidden); put("savedLocally", item.savedLocally)
        item.payloadId?.let { put("payloadId", it) }
        item.batch?.let {
            put("batch", it); put("batchCount", item.batchCount); put("batchTotal", item.batchTotal); put("copiedAt", item.copiedAt)
        }
        if (item.overMobile) put("overMobile", true)
        if (item.completedAt > 0) put("completedAt", item.completedAt)
        item.savedTo?.let { put("savedTo", it); put("savedIn", item.savedIn) }
    } }).toString())

    private fun status(session: MemberSession, id: String, status: String) = session.sendJson(buildJsonObject {
        put("t", "file_status"); put("id", id); put("status", status)
    })

    private fun hasCapacity(group: String): Boolean {
        val expired = items.values.filter { (it.bytes < 0 || it.hidden) && !it.inLibrary }.sortedByDescending { it.created }.drop(RETAINED_RECEIPTS)
        if (expired.isNotEmpty()) {
            expired.forEach { items.remove(it.id) }
            runCatching { persist() }.onFailure { expired.forEach { item -> items[item.id] = item } }
        }
        return items.values.count { it.group == group && !it.terminal } < CAPACITY
    }

    fun enqueue(id: String, size: Long, sha: String, name: String, peer: String, group: String, session: MemberSession?, payloadId: String? = null,
                batch: BatchInfo? = null): String {
        check(hasCapacity(group)) { "transfer journal is full" }
        val item = FileTransfer(id, peer, group, safeName(name), size, sha, true, clock(), "waiting", payloadId = payloadId,
            batch = batch?.batch, batchCount = batch?.count ?: 0, batchTotal = batch?.total ?: 0, copiedAt = batch?.copiedAt ?: 0)
        check(save(item)) { "could not persist a transfer" }
        if (session?.supportsFiles == true) offer(item, session)
        return id
    }

    /** Copied files carry their batch, with the age measured from the copy every time they are offered (§12.7). */
    private fun offer(item: FileTransfer, session: MemberSession) = session.sendJson(buildJsonObject {
        put("t", "file_offer"); put("id", item.id); put("name", item.name); put("size", item.size); put("sha", item.sha)
        if (item.batch != null && session.supportsFileClip) putJsonObject("clip") {
            put("batch", item.batch); put("count", item.batchCount); put("total", item.batchTotal)
            put("ageMs", (clock() - item.copiedAt).coerceAtLeast(0))
        }
    })

    fun connected(session: MemberSession, group: String, canSend: (FileTransfer) -> Boolean) {
        if (!session.supportsFiles) return
        for (item in items.values) {
            if (item.peer != session.peerId || item.group != group) continue
            if (item.outgoing && !item.terminal && canSend(item)) offer(item, session)
            else if (item.terminal && item.status != "completed") status(session, item.id, item.status)
        }
    }

    /** The user takes a file: one that was offered, or one that waits for Wi-Fi, which then goes on over mobile data (PROTOCOL §14.6). */
    fun accept(id: String, group: String, getSession: (String) -> MemberSession?, permitted: (String) -> Boolean): Boolean {
        val item = items[id]?.takeIf { it.group == group && !it.outgoing && permitted(it.peer) } ?: return false
        val session = getSession(item.peer)?.takeIf { it.supportsFiles }
        val waits = item.status == "active" && waitsForWifi(item, session)
        if (!waits && (item.status != "offered" || !canStore(item.size))) return false
        val active = item.copy(status = "active", overMobile = usesMobileData(session))
        if (!save(active)) return false
        if (session != null && id !in remotePaused) resume(active, session)
        return true
    }

    fun cancel(id: String, group: String, getSession: (String) -> MemberSession?) {
        val item = items[id] ?: return
        if (item.group != group || item.terminal) return
        val updated = item.copy(status = if (item.status == "offered") "declined" else "cancelled")
        if (!save(updated)) return
        forget(id)
        deletePayload(item)
        getSession(item.peer)?.takeIf { it.supportsFiles }?.let { status(it, id, updated.status) }
    }

    /** Nothing goes on for this file any more. */
    private fun forget(id: String) {
        pulls.remove(id)
        remotePaused.remove(id)
        held.remove(id)
    }

    /** Accepts every waiting file of a copied batch, also those that wait for Wi-Fi; the batch's later files follow automatically. */
    fun acceptBatch(batch: String, group: String, getSession: (String) -> MemberSession?, permitted: (String) -> Boolean): List<Pair<String, Boolean>> =
        items.values.filter { !it.outgoing && it.batch == batch && it.group == group && (it.status == "offered" || it.status == "active" && waitsForWifi(it, getSession(it.peer))) }
            .map { it.id to accept(it.id, group, getSession, permitted) }

    /** Declines (or cancels) every unfinished file of a copied batch; its later files are declined too. */
    fun declineBatch(batch: String, group: String, getSession: (String) -> MemberSession?): Int {
        val files = items.values.filter { !it.outgoing && it.batch == batch && it.group == group && !it.terminal }
        files.forEach { cancel(it.id, group, getSession) }
        return files.size
    }

    fun retry(id: String, group: String, session: MemberSession?): Boolean {
        val old = items[id]?.takeIf { it.outgoing && it.group == group && it.status == "failed" } ?: return false
        if (!payloads.exists(old.storageId)) return false
        return runCatching {
            enqueue(newId(), old.size, old.sha, old.name, old.peer, group, session, old.storageId)
            dismiss(id, group)
            true
        }.getOrDefault(false)
    }

    fun received(id: String): FileTransfer? = items[id]?.takeIf { it.inLibrary }

    fun export(item: FileTransfer, out: OutputStream) = payloads.export(item, out)

    fun dismiss(id: String, group: String) {
        val item = items[id] ?: return
        if (!item.terminal || item.group != group && !item.inLibrary) return
        if (!item.outgoing) { save(item.copy(hidden = true)); return }
        items.remove(id)
        runCatching { persist() }.onFailure { items[id] = item; return }
        deletePayload(item)
    }

    fun deleteReceived(id: String): Boolean {
        val item = received(id) ?: return false
        if (!save(item.copy(hidden = true, savedLocally = false))) return false
        deletePayload(item)
        return true
    }

    /** The app wrote a received file to [place] in the folder called [folder]. Nearclip's own copy goes, the row in the list stays (DESIGN §9.13). */
    fun markSaved(id: String, place: String, folder: String): Boolean {
        val item = received(id) ?: return false
        if (!save(item.copy(savedLocally = false, savedTo = place, savedIn = folder))) return false
        deletePayload(item)
        return true
    }

    /** Received files kept on this device, in every group (PROTOCOL §12.9). */
    fun library(): List<FileTransfer> = items.values.filter { it.inLibrary }

    fun deleteAllReceived(): Int = library().count { deleteReceived(it.id) }

    fun policyChanged(session: MemberSession, group: String, old: studio.ivlis.nearclip.core.model.SyncPolicy,
                      new: studio.ivlis.nearclip.core.model.SyncPolicy, canSend: (FileTransfer) -> Boolean) {
        if (!session.supportsFiles) return
        for (item in items.values.toList()) {
            if (item.peer != session.peerId || item.group != group || item.status != "active") continue
            val enabled = if (item.outgoing) new.send else new.receive
            val wasEnabled = if (item.outgoing) old.send else old.receive
            if (enabled == wasEnabled) continue
            if (!enabled) {
                held.remove(item.id)
                pause(item, session)
            } else if (!item.outgoing && item.id !in remotePaused) resume(item, session)
        }
        if (new.send && !old.send) connected(session, group, canSend)
    }

    fun disconnected(session: MemberSession) {
        pulls.entries.removeAll { it.value.session === session }
        remotePaused.entries.removeAll { it.value === session }
        held.entries.removeAll { it.value === session }
    }

    fun discardInactive(group: String) {
        for (item in items.values.toList()) {
            if (item.group == group || (item.terminal && !(item.outgoing && item.status == "failed"))) continue
            if (!save(item.copy(status = "cancelled", hidden = true))) continue
            forget(item.id)
            deletePayload(item)
        }
    }

    fun tick(group: String, eligible: (MemberSession, String) -> Boolean) {
        val now = clock()
        for ((id, pull) in pulls.toList()) {
            if (now - pull.updated < (15_000L shl minOf(2, pull.retry))) continue
            val item = items[id]
            if (item == null || item.group != group || item.status != "active" ||
                id in remotePaused || !eligible(pull.session, item.peer)) pulls.remove(id)
            else restartPull(item, pull.session, minOf(2, pull.retry + 1))
        }
    }

    private fun canStore(size: Long): Boolean =
        size + (size + Plain.CHUNK_SIZE - 1) / Plain.CHUNK_SIZE * 28 <= root.usableSpace

    // ---- files that arrive by themselves (PROTOCOL §14.6) ----

    private fun batchFiles(batch: String, peer: String, group: String): List<FileTransfer> =
        items.values.filter { !it.outgoing && it.batch == batch && it.peer == peer && it.group == group }

    /** The bytes still to come: of the file, or of the whole copied batch it belongs to. */
    private fun missing(item: FileTransfer): Long =
        if (item.batch == null) item.size - item.bytes
        else (item.batchTotal - batchFiles(item.batch, item.peer, item.group).sumOf { it.bytes }).coerceAtLeast(0)

    /** What to do with an offered file that the user did not decide about. */
    private fun reception(item: FileTransfer, session: MemberSession?): Reception =
        if (item.batch != null && !receiveCopiedFiles) Reception.ASK
        else GroupRules.reception(missing(item), usesMobileData(session), wifiLimit, mobileLimit)

    /** An accepted file stays where it is rather than use mobile data, unless the user wanted that or little is missing. */
    private fun waitsForWifi(item: FileTransfer, session: MemberSession?): Boolean =
        !item.overMobile && item.bytes < item.size && usesMobileData(session) && !GroupRules.fits(missing(item), mobileLimit)

    /** Takes a waiting file when it may come without asking by now. */
    private fun takeWaiting(item: FileTransfer, session: MemberSession) {
        if (reception(item, session) != Reception.ACCEPT || !canStore(missing(item))) return
        val active = item.copy(status = "active")
        if (save(active)) resume(active, session)
    }

    /** Goes on with an accepted file where it stopped, now or when the connection is an ordinary one. */
    private fun resume(item: FileTransfer, session: MemberSession) {
        if (waitsForWifi(item, session)) {
            held[item.id] = session
            pause(item, session)
        } else {
            held.remove(item.id)
            restartPull(item, session)
        }
    }

    private fun pause(item: FileTransfer, session: MemberSession) {
        pulls.remove(item.id)
        if (session.supportsFileWindow) session.sendJson(buildJsonObject { put("t", "file_pause"); put("id", item.id) })
    }

    /**
     * The network or a setting changed: takes what may come without asking now, goes on with what waited for Wi-Fi, and pauses what
     * would use mobile data. After a change of the session the sender's fresh offer does the same.
     */
    fun reconsider(group: String, getSession: (String) -> MemberSession?, permitted: (String) -> Boolean) {
        for (item in items.values.toList()) {
            if (item.outgoing || item.terminal || item.group != group || !permitted(item.peer)) continue
            val session = getSession(item.peer)?.takeIf { it.supportsFiles } ?: continue
            if (item.status == "offered") takeWaiting(item, session)
            else if (item.id in held && !waitsForWifi(item, session) || item.id in pulls && waitsForWifi(item, session)) resume(item, session)
        }
    }

    private fun batchInfo(obj: JsonObject?, size: Long): BatchInfo? {
        obj ?: return null
        val batch = normalizeId(obj.str("batch")) ?: return null
        val count = obj.long("count")?.takeIf { it in 1..BATCH_FILES.toLong() }?.toInt() ?: return null
        val total = obj.long("total")?.takeIf { it in size..BATCH_BYTES } ?: return null
        val age = (obj.long("ageMs") ?: 0L).coerceIn(0L, 30 * 86_400_000L)
        return BatchInfo(batch, count, total, clock() - age)
    }

    /**
     * What happens with a new offer (§14.6). A file of a copied batch follows the batch: declined, or accepted, also over mobile data.
     * What says something else than the first offer of the batch, or is more than that said, is declined, because the user or the limit
     * took it for less.
     */
    private fun decided(item: FileTransfer, session: MemberSession): FileTransfer {
        val files = item.batch?.let { batchFiles(it, item.peer, item.group) }.orEmpty()
        val exceeds = item.batch != null && (files.any { it.batchCount != item.batchCount || it.batchTotal != item.batchTotal } ||
            files.size >= item.batchCount || files.sumOf { it.size } + item.size > item.batchTotal)
        return when {
            exceeds || files.any { it.status == "declined" } || item.batch != null && !takesFilesCopiedAt(item.copiedAt) -> item.copy(status = "declined")
            files.any { it.status == "active" || it.status == "completed" } ->
                if (canStore(item.size)) item.copy(status = "active", overMobile = files.any { it.overMobile }) else item
            reception(item, session) == Reception.ACCEPT && canStore(missing(item)) -> item.copy(status = "active")
            else -> item
        }
    }

    /** The member's copied batches other than [batch] that wait for the user as a whole (PROTOCOL §12.7). */
    private fun waitingBatches(peer: String, group: String, batch: String): Collection<List<FileTransfer>> =
        items.values.filter { !it.outgoing && it.peer == peer && it.group == group && it.batch != null && it.batch != batch }
            .groupBy { it.batch }.values
            .filter { files -> files.any { it.status == "offered" } && files.all { it.status == "offered" || it.terminal } }

    private fun newerBatchWaits(info: BatchInfo, peer: String, group: String): Boolean =
        waitingBatches(peer, group, info.batch).any { files -> files.maxOf { it.copiedAt } > info.copiedAt }

    /** Declines the member's older waiting batches; the sender hears it and closes them too. */
    private fun replaceWaitingBatches(info: BatchInfo, peer: String, group: String, session: MemberSession) {
        for (files in waitingBatches(peer, group, info.batch)) {
            if (files.maxOf { it.copiedAt } > info.copiedAt) continue
            files.filter { it.status == "offered" }.forEach { cancel(it.id, group) { session } }
        }
    }

    private fun checkBatch(item: FileTransfer) {
        val batch = item.batch ?: return
        val files = items.values.filter { !it.outgoing && it.batch == batch && it.peer == item.peer && it.group == item.group && it.status == "completed" }
        if (files.size < item.batchCount) return
        onBatchComplete(batch, item.peer, files.sortedBy { it.created })
    }

    fun message(obj: JsonObject, session: MemberSession, group: String, send: Boolean, receive: Boolean) {
        val id = normalizeId(obj.str("id")) ?: return
        val existing = items[id]
        if (existing != null && (existing.peer != session.peerId || existing.group != group)) return
        when (obj.str("t")) {
            "file_offer" -> {
                val size = obj.long("size")?.takeIf { it in 0..SIZE_LIMIT } ?: return
                val sha = obj.str("sha")?.takeIf(shaPattern::matches) ?: return
                val name = obj.str("name")?.takeIf { it.toByteArray().size <= 640 } ?: return
                if (existing != null) {
                    if (existing.outgoing || existing.size != size || existing.sha != sha) return
                    if (existing.terminal) status(session, id, existing.status)
                    else if (existing.status == "active") {
                        remotePaused.remove(id)
                        if (receive && pulls[id]?.session !== session) resume(existing, session)
                    } else if (receive) takeWaiting(existing, session)
                } else if (!receive) {
                    status(session, id, "declined")
                } else {
                    val info = if (session.supportsFileClip) batchInfo(obj.obj("clip"), size) else null
                    var item = decided(FileTransfer(id, session.peerId, group, safeName(name), size, sha, false, clock(), "offered",
                        batch = info?.batch, batchCount = info?.count ?: 0, batchTotal = info?.total ?: 0, copiedAt = info?.copiedAt ?: 0), session)
                    // Only the newest copy waiting for the user matters (§12.7): it replaces the member's older waiting copies,
                    // and a copy older than one already waiting is declined. This comes before the capacity check, so a
                    // journal that copies nobody opened filled up frees itself.
                    if (info != null && item.status == "offered") {
                        if (newerBatchWaits(info, session.peerId, group)) item = item.copy(status = "declined")
                        else replaceWaitingBatches(info, session.peerId, group, session)
                    }
                    if (item.status == "declined" || !hasCapacity(group)) {
                        status(session, id, "declined")
                        return
                    }
                    if (save(item) && item.status == "active") resume(item, session)
                }
            }
            "file_pause" -> {
                if (existing == null || existing.terminal || !session.supportsFileWindow) return
                remotePaused[id] = session
                pulls.remove(id)
                held.remove(id)
            }
            "file_pull" -> {
                val item = existing?.takeIf { it.outgoing && !it.terminal && send } ?: return
                val index = obj.long("index")?.takeIf { it in 0..0xffffffffL } ?: return
                val offset = index * Plain.CHUNK_SIZE
                if (offset >= item.size) return
                remotePaused.remove(id)
                val active = item.copy(status = "active", bytes = maxOf(offset, item.bytes))
                if (item.status != "active") {
                    if (!save(active)) return
                } else items[id] = active
                val count = if (session.supportsFileWindow) (obj.long("count") ?: 1L).coerceIn(1, 4).toInt() else 1
                try {
                    repeat(count) { n ->
                        val i = index + n
                        if (i * Plain.CHUNK_SIZE >= item.size || i > 0xffffffffL) return@repeat
                        session.sendFileChunk(id, i.toInt(), payloads.read(item, i))
                    }
                } catch (_: Exception) { fail(item, session) }
            }
            "file_status" -> {
                val item = existing?.takeUnless { it.terminal } ?: return
                val state = obj.str("status") ?: return
                val allowed = if (item.outgoing) setOf("completed", "declined", "failed", "cancelled") else setOf("failed", "cancelled")
                if (state !in allowed) return
                if (save(item.copy(status = state, bytes = if (state == "completed") item.size else item.bytes)) &&
                    (!item.outgoing || state != "failed")) deletePayload(item)
                forget(id)
            }
        }
    }

    fun chunk(session: MemberSession, group: String, id: String, index: Long, raw: ByteArray, receive: Boolean) {
        val item = items[id]?.takeIf { !it.outgoing && it.peer == session.peerId && it.group == group && it.status == "active" }
            ?: return
        val pull = pulls[id]?.takeIf { it.session === session && receive } ?: return
        val offset = index * Plain.CHUNK_SIZE
        val length = raw.size - Plain.CHUNK_HEADER
        if (offset != pull.received || offset >= pull.end ||
            length.toLong() != minOf(Plain.CHUNK_SIZE.toLong(), item.size - offset)) return
        try {
            payloads.append(item, index, raw, Plain.CHUNK_HEADER, length)
            pull.received += length
            pull.updated = clock()
            pull.retry = 0
            val updated = item.copy(bytes = pull.received)
            items[id] = updated
            if (pull.received == pull.end) pull(updated, pull.received, session)
        } catch (_: Exception) { fail(item, session) }
    }

    private fun restartPull(item: FileTransfer, session: MemberSession, retry: Int = 0) {
        try { pull(item, payloads.length(item, recover = true), session, retry) }
        catch (_: Exception) { fail(item, session) }
    }

    private fun pull(item: FileTransfer, received: Long, session: MemberSession, retry: Int = 0) {
        when {
            received == item.size -> { pulls.remove(item.id); finish(item, session) }
            received > item.size -> fail(item, session)
            else -> {
                val count = minOf((item.size - received + Plain.CHUNK_SIZE - 1) / Plain.CHUNK_SIZE,
                    if (session.supportsFileWindow) 4L else 1L)
                pulls[item.id] = Pull(session, received, minOf(item.size, received + count * Plain.CHUNK_SIZE), clock(), retry)
                session.sendJson(buildJsonObject {
                    put("t", "file_pull"); put("id", item.id); put("index", received / Plain.CHUNK_SIZE)
                    if (session.supportsFileWindow) put("count", count)
                })
            }
        }
    }

    private fun finish(item: FileTransfer, session: MemberSession) {
        if (verifying.put(item.id, session) != null) return
        runIo {
            val valid = runCatching { payloads.verify(item) }.getOrDefault(false)
            post verifyFinished@{
                val latest = verifying.remove(item.id) ?: return@verifyFinished
                if (items[item.id]?.status != "active" || latest.retired) {
                    return@verifyFinished
                }
                if (valid) {
                    val done = item.copy(status = "completed", bytes = item.size, completedAt = clock())
                    if (save(done)) {
                        status(latest, item.id, "completed")
                        checkBatch(done)
                    }
                } else fail(item, latest)
            }
        }
    }

    private fun fail(item: FileTransfer, session: MemberSession) {
        if (save(item.copy(status = "failed"))) {
            forget(item.id)
            if (!item.outgoing) deletePayload(item)
            status(session, item.id, "failed")
        }
    }
}
