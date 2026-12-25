package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Group
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import studio.ivlis.nearclip.core.proto.time
import studio.ivlis.nearclip.core.store.Store

/** The clear marker of PROTOCOL §12.2: clips of [group] ordered at or before [at] (local clock) were cleared. */
internal data class ClearMarker(val id: String, val at: Long, val group: String)

/** A pin change for a clip that is not stored yet (PROTOCOL §12.4), remembered since [at]. */
internal data class PendingPin(val pinned: Boolean, val ts: Long, val at: Long)

/** A folder change for a clip that is not stored yet (PROTOCOL §14.3), remembered since [at]. */
internal data class PendingFolder(val name: String, val ts: Long, val at: Long)

/** Keywords for a clip that is not stored yet (PROTOCOL §15.2), remembered since [at]. */
internal data class PendingKeywords(val words: List<String>, val ts: Long, val at: Long)

/**
 * A group this device merged out of (PROTOCOL §5.3). Its key is kept for a while, so that members that were away can still
 * be handed the new group. [members] know the key: once one of them is removed, it must not open anything any more.
 * [waiting]: members not seen in the new group yet.
 */
internal data class PreviousGroup(val group: Group, val mergedAt: Long, val members: Set<String>, val waiting: Set<String>) {
    companion object {
        const val LIFETIME_MS = 30 * 86_400_000L
        const val LIMIT = 8
    }
}

/** Everything the engine persists apart from the history (state.json). */
internal class PersistedState(
    var deviceId: String,
    var deviceName: String,
    var groupId: String,
    var groupKey: ByteArray?,
    var joinedAt: Long,
    val members: LinkedHashMap<String, MemberRecord> = LinkedHashMap(),
    val endpoints: HashMap<String, MutableList<Endpoint>> = HashMap(),
    val lastSeen: HashMap<String, Long> = HashMap(),
    val tombstones: HashMap<String, Long> = HashMap(),
    var newestLocalTs: Long = 0,
    val policies: HashMap<String, studio.ivlis.nearclip.core.model.SyncPolicy> = HashMap(),
    var clearMarker: ClearMarker? = null,
    /** Ids of the tombstones made by applying a clear marker (PROTOCOL §12.2); each goes when its tombstone goes. */
    val clearTombstones: HashSet<String> = HashSet(),
    val pendingPins: LinkedHashMap<String, PendingPin> = LinkedHashMap(),
    val pendingFolders: LinkedHashMap<String, PendingFolder> = LinkedHashMap(),
    val pendingKeywords: LinkedHashMap<String, PendingKeywords> = LinkedHashMap(),
    /** What the active members get, by device id (PROTOCOL §14.5). */
    val rules: LinkedHashMap<String, RuleItem> = LinkedHashMap(),
    /** When this device installed a rotated group key (PROTOCOL §12.8); 0 = never in this group. */
    var rekeyedAt: Long = 0,
    /** When each member's latest session started (or when it became known), for §12.8. */
    val lastSession: HashMap<String, Long> = HashMap(),
    /** Groups this device merged out of whose members have not all followed yet, oldest first (PROTOCOL §5.3). */
    var previous: List<PreviousGroup> = emptyList(),
)

internal object Persistence {
    const val STATE = "state"
    const val HISTORY = "history"
    const val INLINE_TEXT_LIMIT = 256 * 1024

    fun loadState(store: Store): PersistedState? {
        val text = store.read(STATE) ?: return null
        val o = try { Wire.parseObject(text) } catch (_: Exception) { return null }
        val id = normalizeId(o.str("deviceId")) ?: return null
        val key = o.str("groupKey")?.let { k ->
            try { store.keyProtector.unprotect(k).takeIf { it.size == 32 } } catch (_: Exception) { null }
        }
        val st = PersistedState(
            deviceId = id,
            deviceName = o.str("deviceName") ?: "",
            groupId = normalizeId(o.str("groupId")) ?: "",
            groupKey = key,
            joinedAt = o.long("joinedAt") ?: 0,
            newestLocalTs = o.long("clipboardOrder") ?: 0,
        )
        o.arr("members")?.objects()?.forEach { MemberRecord.fromJson(it)?.let { r -> st.members[r.id] = r } }
        o.obj("endpoints")?.forEach { (pid, v) ->
            val list = (v as? JsonArray)?.objects()?.mapNotNull { Endpoint.fromJson(it) }?.toMutableList()
            if (list != null && list.isNotEmpty()) st.endpoints[pid] = list
        }
        o.obj("lastSeen")?.forEach { (pid, _) -> o.obj("lastSeen")?.long(pid)?.let { st.lastSeen[pid] = it } }
        o.obj("tombstones")?.let { t -> t.keys.forEach { cid -> t.long(cid)?.let { st.tombstones[cid] = it } } }
        o.arr("clearTombstones")?.forEach { e ->
            (e as? JsonPrimitive)?.contentOrNull?.takeIf { st.tombstones.containsKey(it) }?.let { st.clearTombstones.add(it) }
        }
        o.obj("policies")?.forEach { (id, v) -> (v as? JsonObject)?.let { st.policies[id] = studio.ivlis.nearclip.core.model.SyncPolicy.from(it) } }
        o.obj("clearMarker")?.let { m ->
            val mid = normalizeId(m.str("id"))
            val at = m.long("at")
            val group = normalizeId(m.str("group"))
            if (mid != null && at != null && group != null) st.clearMarker = ClearMarker(mid, at, group)
        }
        o.obj("pendingPins")?.forEach { (cid, v) ->
            val p = v as? JsonObject ?: return@forEach
            val pinned = p.bool("pinned") ?: return@forEach
            val ts = p.time("ts") ?: return@forEach
            normalizeId(cid)?.let { st.pendingPins[it] = PendingPin(pinned, ts, p.long("at") ?: 0) }
        }
        o.obj("pendingFolders")?.forEach { (cid, v) ->
            val p = v as? JsonObject ?: return@forEach
            val name = p.str("name") ?: return@forEach
            val ts = p.time("ts") ?: return@forEach
            normalizeId(cid)?.let { st.pendingFolders[it] = PendingFolder(name, ts, p.long("at") ?: 0) }
        }
        o.obj("pendingKeywords")?.forEach { (cid, v) ->
            val p = v as? JsonObject ?: return@forEach
            val words = p.arr("words")?.strings() ?: return@forEach
            val ts = p.time("ts") ?: return@forEach
            normalizeId(cid)?.let { st.pendingKeywords[it] = PendingKeywords(words, ts, p.long("at") ?: 0) }
        }
        o.arr("rules")?.objects()?.forEach { RuleItem.fromJson(it)?.let { r -> st.rules[r.device] = r } }
        st.rekeyedAt = o.long("rekeyedAt") ?: 0
        o.obj("lastSession")?.let { m -> m.keys.forEach { pid -> m.long(pid)?.let { st.lastSession[pid] = it } } }
        st.previous = o.arr("previous")?.objects()?.mapNotNull { g ->
            val gid = normalizeId(g.str("id")) ?: return@mapNotNull null
            val secret = try { store.keyProtector.unprotect(g.str("key") ?: "").takeIf { it.size == 32 } } catch (_: Exception) { null }
            val at = g.long("mergedAt") ?: 0
            fun ids(name: String) = g.arr(name)?.mapNotNull { normalizeId((it as? JsonPrimitive)?.contentOrNull) }.orEmpty().toSet()
            secret?.let { PreviousGroup(Group(gid, it, at), at, ids("members"), ids("waiting")) }
        }.orEmpty()
        return st
    }

    fun stateJson(st: PersistedState, store: Store): String = buildJsonObject {
        putJsonObject("policies") { st.policies.forEach { (id, p) -> put(id, p.json()) } }
        put("v", 1)
        put("deviceId", st.deviceId)
        put("deviceName", st.deviceName)
        put("groupId", st.groupId)
        st.groupKey?.let { put("groupKey", store.keyProtector.protect(it)) }
        put("keyProtection", store.keyProtector.kind)
        put("joinedAt", st.joinedAt)
        put("clipboardOrder", st.newestLocalTs)
        putJsonArray("members") { st.members.values.forEach { add(it.toJson()) } }
        putJsonObject("endpoints") {
            st.endpoints.forEach { (pid, list) -> put(pid, JsonArray(list.map { it.toJson() })) }
        }
        putJsonObject("lastSeen") { st.lastSeen.forEach { (pid, ts) -> put(pid, ts) } }
        putJsonObject("tombstones") { st.tombstones.forEach { (cid, ts) -> put(cid, ts) } }
        put("clearTombstones", JsonArray(st.clearTombstones.map(::JsonPrimitive)))
        st.clearMarker?.let { m -> putJsonObject("clearMarker") { put("id", m.id); put("at", m.at); put("group", m.group) } }
        putJsonObject("pendingPins") {
            st.pendingPins.forEach { (cid, p) -> putJsonObject(cid) { put("pinned", p.pinned); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonObject("pendingFolders") {
            st.pendingFolders.forEach { (cid, p) -> putJsonObject(cid) { put("name", p.name); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonObject("pendingKeywords") {
            st.pendingKeywords.forEach { (cid, p) -> putJsonObject(cid) { put("words", JsonArray(p.words.map(::JsonPrimitive))); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonArray("rules") { st.rules.values.forEach { add(it.toJson()) } }
        put("rekeyedAt", st.rekeyedAt)
        putJsonObject("lastSession") { st.lastSession.forEach { (pid, ts) -> put(pid, ts) } }
        putJsonArray("previous") {
            for (g in st.previous) add(buildJsonObject {
                put("id", g.group.id)
                put("key", store.keyProtector.protect(g.group.key))
                put("mergedAt", g.mergedAt)
                put("members", JsonArray(g.members.map(::JsonPrimitive)))
                put("waiting", JsonArray(g.waiting.map(::JsonPrimitive)))
            })
        }
    }.toString()

    fun textFileName(id: String) = "$id.txt"

    fun htmlFileName(id: String) = "$id.html"

    fun rtfFileName(id: String) = "$id.rtf"

    fun blobFileName(clip: Clip) = clip.id + if (clip.mime == "image/jpeg") ".jpg" else ".png"

    /** The picture of a link (PROTOCOL §15.3). */
    fun linkPictureFileName(id: String) = "$id.link"

    fun loadHistory(store: Store): List<Clip> {
        val text = store.read(HISTORY) ?: return emptyList()
        val o = try { Wire.parseObject(text) } catch (_: Exception) { return emptyList() }
        val out = ArrayList<Clip>()
        for (c in o.arr("clips")?.objects().orEmpty()) {
            val id = normalizeId(c.str("id")) ?: continue
            val kind = c.str("kind") ?: continue
            var body = c.str("text")
            if (kind == ClipKind.TEXT && c.bool("textFile") == true) {
                body = try { store.readFile(textFileName(id)).toString(Charsets.UTF_8) } catch (_: Exception) { continue }
            }
            // Formats are optional: a side file that cannot be read only loses the format (PROTOCOL §12.5).
            val html = if (c.bool("htmlFile") == true) {
                runCatching { store.readFile(htmlFileName(id)).toString(Charsets.UTF_8) }.getOrNull()
            } else c.str("html")
            val rtf = if (c.bool("rtfFile") == true) {
                runCatching { store.readFile(rtfFileName(id)).toString(Charsets.UTF_8) }.getOrNull()
            } else c.str("rtf")
            out.add(
                Clip(
                    id = id,
                    ts = c.long("ts") ?: continue,
                    src = normalizeId(c.str("src")) ?: continue,
                    kind = kind,
                    text = body,
                    mime = c.str("mime"),
                    size = c.long("size"),
                    sha = c.str("sha"),
                    w = c.int("w"),
                    h = c.int("h"),
                    groupId = c.str("groupId") ?: "",
                    pinned = c.bool("pinned") ?: false,
                    receivedAt = c.long("receivedAt") ?: 0,
                    sourceName = c.str("srcName"),
                    sourcePlatform = c.str("srcPlatform"),
                    localOnly = c.bool("localOnly") ?: false,
                    otp = c.bool("otp") ?: false,
                    historyFor = c.arr("historyFor")?.mapNotNull { (it as? JsonPrimitive)?.contentOrNull },
                    receipt = c.bool("receipt") == true,
                    delivered = c.bool("delivered") == true,
                    localOrder = c.long("localOrder"),
                    recipients = c.arr("recipients")?.mapNotNull { (it as? kotlinx.serialization.json.JsonPrimitive)?.content },
                    // Versions before 1.7 took any time from other devices, also one that no later change can follow (PROTOCOL §0).
                    pinTs = c.time("pinTs") ?: 0,
                    html = html,
                    rtf = rtf,
                    sensitive = c.str("sensitive"),
                    snippet = c.bool("snippet") == true,
                    refused = c.str("refused"),
                    imageText = c.str("imageText"),
                    app = c.str("app"),
                    replaces = c.str("replaces"),
                    folder = c.str("folder") ?: "",
                    folderTs = c.long("folderTs") ?: 0,
                    title = c.str("title"),
                    keywords = c.arr("keywords")?.strings().orEmpty(),
                    keywordsTs = c.long("keywordsTs") ?: 0,
                    linkPicture = c.str("linkPicture"),
                    restoredAt = c.long("restoredAt") ?: 0,
                    renewed = c.bool("renewed") == true,
                    keptHere = c.bool("keptHere") == true,
                ).let { clip ->
                    // A pin from before pins synced (1.3) has no pinTs: it counts as the oldest possible pin change, so it is
                    // advertised and a later change on another device still wins (PROTOCOL §12.4). The next save keeps it.
                    if (clip.pinned && clip.pinnable && clip.pinTs == 0L) clip.copy(pinTs = 1) else clip
                },
            )
        }
        out.sortByDescending { it.orderingTs }
        // Files without an item: Nearclip ended while it restored a backup, or before it had saved what just arrived.
        val ids = out.mapTo(HashSet()) { it.id }
        store.files().filter { it.substringBefore('.') !in ids }.forEach(store::delete)
        return out
    }

    /** Serializes the history; texts and formats above [INLINE_TEXT_LIMIT] go to side files (written once). */
    fun historyJson(history: List<Clip>, store: Store): String {
        val clips = ArrayList<JsonObject>(history.size)
        for (c in history) {
            val big = c.isText && isBig(c.text)
            if (big) {
                if (!store.hasFile(textFileName(c.id))) store.writeFile(textFileName(c.id), (c.text ?: "").toByteArray(Charsets.UTF_8))
            }
            val bigHtml = isBig(c.html)
            if (bigHtml && !store.hasFile(htmlFileName(c.id))) store.writeFile(htmlFileName(c.id), (c.html ?: "").toByteArray(Charsets.UTF_8))
            val bigRtf = isBig(c.rtf)
            if (bigRtf && !store.hasFile(rtfFileName(c.id))) store.writeFile(rtfFileName(c.id), (c.rtf ?: "").toByteArray(Charsets.UTF_8))
            clips.add(
                buildJsonObject {
                    put("id", c.id)
                    put("ts", c.ts)
                    put("src", c.src)
                    put("kind", c.kind)
                    if (c.isText && !big) put("text", c.text)
                    if (big) put("textFile", true)
                    c.mime?.let { put("mime", it) }
                    c.size?.let { put("size", it) }
                    c.sha?.let { put("sha", it) }
                    c.w?.let { put("w", it) }
                    c.h?.let { put("h", it) }
                    put("groupId", c.groupId)
                    if (c.pinned) put("pinned", true)
                    put("receivedAt", c.receivedAt)
                    c.sourceName?.let { put("srcName", it) }
                    c.sourcePlatform?.let { put("srcPlatform", it) }
                    if (c.localOnly) put("localOnly", true)
                    if (c.otp) put("otp", true)
                    c.historyFor?.let { put("historyFor", JsonArray(it.map(::JsonPrimitive))) }
                    if (c.receipt) put("receipt", true)
                    if (c.delivered) put("delivered", true)
                    c.localOrder?.let { put("localOrder", it) }
                    c.recipients?.let { put("recipients", JsonArray(it.map { id -> kotlinx.serialization.json.JsonPrimitive(id) })) }
                    if (c.pinTs > 0) put("pinTs", c.pinTs)
                    if (bigHtml) put("htmlFile", true) else c.html?.let { put("html", it) }
                    if (bigRtf) put("rtfFile", true) else c.rtf?.let { put("rtf", it) }
                    c.sensitive?.let { put("sensitive", it) }
                    if (c.snippet) put("snippet", true)
                    c.refused?.let { put("refused", it) }
                    c.imageText?.let { put("imageText", it) }
                    c.app?.let { put("app", it) }
                    c.replaces?.let { put("replaces", it) }
                    if (c.folderTs > 0) { put("folder", c.folder); put("folderTs", c.folderTs) }
                    c.title?.let { put("title", it) }
                    if (c.keywordsTs > 0) { put("keywords", JsonArray(c.keywords.map(::JsonPrimitive))); put("keywordsTs", c.keywordsTs) }
                    c.linkPicture?.let { put("linkPicture", it) }
                    if (c.restoredAt > 0) put("restoredAt", c.restoredAt)
                    if (c.renewed) put("renewed", true)
                    if (c.keptHere) put("keptHere", true)
                },
            )
        }
        return JsonObject(mapOf("v" to kotlinx.serialization.json.JsonPrimitive(1), "clips" to JsonArray(clips))).toString()
    }

    private fun isBig(s: String?): Boolean =
        s != null && s.length > INLINE_TEXT_LIMIT / 4 && s.toByteArray(Charsets.UTF_8).size > INLINE_TEXT_LIMIT
}
