package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.Plain
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.store.Store
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream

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
    val waitReason: String? = null,
) {
    internal val storageId get() = payloadId ?: id
    val inLibrary get() = !outgoing && status == "completed" && savedLocally && bytes >= 0
    val terminal: Boolean get() = status in setOf("completed", "declined", "cancelled", "failed")
}

internal class FileTransfers(
    private val store: Store,
    private val clock: () -> Long,
    private val runIo: (() -> Unit) -> Unit,
    private val post: (() -> Unit) -> Unit,
) {
    companion object {
        const val AUTO_LIMIT = 30_000_000
        const val SIZE_LIMIT = 0x1_0000_0000L * Plain.CHUNK_SIZE
        private const val CAPACITY = 200
        private const val RETAINED_RECEIPTS = 800
        private const val JOURNAL = "file-transfers"
        private val shaPattern = Regex("[0-9a-f]{64}")
    }

    private val root = store.transferDirectory()
    private val payloads = TransferPayload(root, store.transferKey())
    private data class Pull(val session: MemberSession, var received: Long, val end: Long, var updated: Long, var retry: Int = 0)
    private val pulls = HashMap<String, Pull>()
    private val remotePaused = HashMap<String, MemberSession>()
    private val items = LinkedHashMap<String, FileTransfer>()
    private val verifying = HashMap<String, MemberSession>()

    init {
        root.mkdirs()
        val array = runCatching { Wire.json.parseToJsonElement(store.read(JOURNAL) ?: "[]") as JsonArray }.getOrNull()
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
            items[id] = FileTransfer(id, peer, group, safeName(obj.str("name") ?: "File"), size, sha,
                outgoing, obj.long("created") ?: 0, state, bytes,
                obj.bool("hidden") ?: false, obj.bool("savedLocally") ?: true, payloadId)
        }
        val legacy = items.values.filter { it.inLibrary || !it.terminal || it.outgoing && it.status == "failed" }
        if (legacy.isNotEmpty()) runIo { legacy.forEach { runCatching { payloads.migrate(it) } } }
    }

    fun list(group: String, mayTransfer: (FileTransfer) -> Boolean = { true }) = items.values
        .filter { it.inLibrary || it.group == group && it.bytes >= 0 && !it.hidden }
        .map { item ->
            if (item.group != group) item.copy(hidden = true)
            else if (item.status != "active" && !(item.outgoing && item.status == "waiting")) item
            else item.copy(waitReason = when {
                !mayTransfer(item) -> "policy"
                item.id in remotePaused -> "peer_policy"
                pulls[item.id]?.let { it.retry > 0 || clock() - it.updated >= 8_000 } == true -> "stalled"
                else -> null
            })
        }.sortedByDescending { it.created }

    fun discardStage(id: String) { payloads.delete(id) }
    private fun deletePayload(item: FileTransfer) {
        if (items.values.none { it.id != item.id && it.storageId == item.storageId }) payloads.delete(item.storageId)
    }
    private fun safeName(name: String): String = name.substringAfterLast('/').substringAfterLast('\\')
        .filterNot(Char::isISOControl).trim().take(160).takeUnless { it in setOf("", ".", "..") } ?: "File"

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

    fun enqueue(id: String, size: Long, sha: String, name: String, peer: String, group: String, session: MemberSession?, payloadId: String? = null): String {
        check(hasCapacity(group)) { "transfer journal is full" }
        val item = FileTransfer(id, peer, group, safeName(name), size, sha, true, clock(), "waiting", payloadId = payloadId)
        check(save(item)) { "could not persist a transfer" }
        if (session?.supportsFiles == true) offer(item, session)
        return id
    }

    private fun offer(item: FileTransfer, session: MemberSession) = session.sendJson(buildJsonObject {
        put("t", "file_offer"); put("id", item.id); put("name", item.name); put("size", item.size); put("sha", item.sha)
    })

    fun connected(session: MemberSession, group: String, canSend: Boolean) {
        if (!session.supportsFiles) return
        for (item in items.values) {
            if (item.peer != session.peerId || item.group != group) continue
            if (item.outgoing && !item.terminal && canSend) offer(item, session)
            else if (item.terminal && item.status != "completed") status(session, item.id, item.status)
        }
    }

    fun accept(id: String, group: String, getSession: (String) -> MemberSession?, permitted: (String) -> Boolean): Boolean {
        val item = items[id] ?: return false
        if (item.group != group || item.outgoing || item.status != "offered" || !permitted(item.peer)) return false
        if (!canStore(item.size)) return false
        val active = item.copy(status = "active")
        if (!save(active)) return false
        getSession(item.peer)?.takeIf { it.supportsFiles }?.let { pull(active, 0, it) }
        return true
    }

    fun cancel(id: String, group: String, getSession: (String) -> MemberSession?) {
        val item = items[id] ?: return
        if (item.group != group || item.terminal) return
        val updated = item.copy(status = if (item.status == "offered") "declined" else "cancelled")
        if (!save(updated)) return
        pulls.remove(id)
        remotePaused.remove(id)
        deletePayload(item)
        getSession(item.peer)?.takeIf { it.supportsFiles }?.let { status(it, id, updated.status) }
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

    fun policyChanged(session: MemberSession, group: String, old: studio.ivlis.nearclip.core.model.SyncPolicy,
                      new: studio.ivlis.nearclip.core.model.SyncPolicy) {
        if (!session.supportsFiles) return
        for (item in items.values.toList()) {
            if (item.peer != session.peerId || item.group != group || item.status != "active") continue
            val enabled = if (item.outgoing) new.send else new.receive
            val wasEnabled = if (item.outgoing) old.send else old.receive
            if (enabled == wasEnabled) continue
            if (!enabled) {
                pulls.remove(item.id)
                if (session.supportsFileWindow) session.sendJson(buildJsonObject {
                    put("t", "file_pause"); put("id", item.id)
                })
            } else if (!item.outgoing && item.id !in remotePaused) restartPull(item, session)
        }
        if (new.send && !old.send) connected(session, group, true)
    }

    fun disconnected(session: MemberSession) {
        pulls.entries.removeAll { it.value.session === session }
        remotePaused.entries.removeAll { it.value === session }
    }

    fun discardInactive(group: String) {
        for (item in items.values.toList()) {
            if (item.group == group || (item.terminal && !(item.outgoing && item.status == "failed"))) continue
            if (!save(item.copy(status = "cancelled", hidden = true))) continue
            pulls.remove(item.id)
            remotePaused.remove(item.id)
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
                        if (receive && pulls[id]?.session !== session) restartPull(existing, session)
                    }
                } else if (!receive || !hasCapacity(group)) {
                    status(session, id, "declined")
                } else {
                    val automatic = size <= AUTO_LIMIT && canStore(size)
                    val item = FileTransfer(id, session.peerId, group, safeName(name), size, sha, false, clock(),
                        if (automatic) "active" else "offered")
                    if (save(item) && automatic) pull(item, 0, session)
                }
            }
            "file_pause" -> {
                if (existing == null || existing.terminal || !session.supportsFileWindow) return
                remotePaused[id] = session
                pulls.remove(id)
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
                pulls.remove(id)
                remotePaused.remove(id)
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
                    if (save(item.copy(status = "completed", bytes = item.size))) status(latest, item.id, "completed")
                } else fail(item, latest)
            }
        }
    }

    private fun fail(item: FileTransfer, session: MemberSession) {
        if (save(item.copy(status = "failed"))) {
            pulls.remove(item.id)
            remotePaused.remove(item.id)
            if (!item.outgoing) deletePayload(item)
            status(session, item.id, "failed")
        }
    }
}
