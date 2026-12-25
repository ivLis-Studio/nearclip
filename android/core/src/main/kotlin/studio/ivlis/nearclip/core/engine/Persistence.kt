package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.utf8
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.ClipText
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
import studio.ivlis.nearclip.core.store.KeyProtector
import studio.ivlis.nearclip.core.store.Store
import java.util.concurrent.ConcurrentHashMap

/** The clear marker of PROTOCOL §12.2: clips of [group] ordered at or before [at] (local clock) were cleared. */
internal data class ClearMarker(val id: String, val at: Long, val group: String)

/** A pin change for a clip that is not stored yet (PROTOCOL §12.4), remembered since [at]. */
internal data class PendingPin(val pinned: Boolean, val ts: Long, val at: Long)

/** A folder change for a clip that is not stored yet (PROTOCOL §14.3), remembered since [at]. */
internal data class PendingFolder(val name: String, val ts: Long, val at: Long)

/** Keywords for a clip that is not stored yet (PROTOCOL §15.2), remembered since [at]. */
internal data class PendingKeywords(val words: List<String>, val ts: Long, val at: Long)

/** Everything the engine persists apart from the history and the deletions (state.json). */
internal class PersistedState(
    var deviceId: String,
    var deviceName: String,
    var groupId: String,
    var groupKey: ByteArray?,
    var joinedAt: Long,
    /** Who this installation is to the others (PROTOCOL §16.2). */
    val identity: Identity,
    val members: LinkedHashMap<String, MemberRecord> = LinkedHashMap(),
    val endpoints: HashMap<String, MutableList<Endpoint>> = HashMap(),
    val lastSeen: HashMap<String, Long> = HashMap(),
    var newestLocalTs: Long = 0,
    val policies: HashMap<String, studio.ivlis.nearclip.core.model.SyncPolicy> = HashMap(),
    var clearMarker: ClearMarker? = null,
    val pendingPins: LinkedHashMap<String, PendingPin> = LinkedHashMap(),
    val pendingFolders: LinkedHashMap<String, PendingFolder> = LinkedHashMap(),
    val pendingKeywords: LinkedHashMap<String, PendingKeywords> = LinkedHashMap(),
    /** What the active members get, by device id (PROTOCOL §14.5). */
    val rules: LinkedHashMap<String, RuleItem> = LinkedHashMap(),
    /** The folders that fill themselves, by the id of the rule; also those that were deleted (PROTOCOL §16.4). */
    val autoFolders: LinkedHashMap<String, AutoFolderItem> = LinkedHashMap(),
    /** When this device installed a rotated group key (PROTOCOL §12.8); 0 = never in this group. */
    var rekeyedAt: Long = 0,
    /** When each member's latest session started (or when it became known), for §12.8. */
    val lastSession: HashMap<String, Long> = HashMap(),
    /** Earlier keys that some members may still have, oldest first (PROTOCOL §5.3, §16.2). */
    var oldKeys: List<OldKey> = emptyList(),
    /** The members this very device was paired with, in this group, with the identity they had then ("" for none). */
    val added: HashMap<String, String> = HashMap(),
    /** The members that have shown the key in their record themselves, with the current key of the group (PROTOCOL §16.2). */
    val shown: HashSet<String> = HashSet(),
    /** The members whose key took the place of another one, and when. */
    val doubted: HashMap<String, Long> = HashMap(),
    /** The deletions of versions before 1.9, which had them in this file. */
    val deletions: Map<String, Deletion> = emptyMap(),
)

internal object Persistence {
    const val STATE = "state"
    /** The history of versions before 1.9, all of it in one file. */
    const val HISTORY = "history"
    /** What the names of the files begin with that have the history and the deletions now. */
    const val CLIPS = "history-"
    const val DELETIONS = "deletions-"

    fun loadState(store: Store, protector: KeyProtector = store.keyProtector): PersistedState? {
        val text = store.read(STATE) ?: return null
        val o = try { Wire.parseObject(text) } catch (_: Exception) { return null }
        val id = normalizeId(o.str("deviceId")) ?: return null
        fun secret(o: JsonObject, name: String): ByteArray? = o.str(name)?.let { runCatching { protector.unprotect(it) }.getOrNull() }
        fun ids(o: JsonObject, name: String): Set<String> = o.arr(name)?.strings().orEmpty().mapNotNull(::normalizeId).toSet()
        val cleared = ids(o, "clearTombstones")
        val st = PersistedState(
            deviceId = id,
            deviceName = o.str("deviceName") ?: "",
            groupId = normalizeId(o.str("groupId")) ?: "",
            groupKey = secret(o, "groupKey")?.takeIf { it.size == 32 },
            joinedAt = o.long("joinedAt") ?: 0,
            identity = secret(o, "identity")?.let { runCatching { Identity.decode(it) }.getOrNull() } ?: Identity.generate(),
            newestLocalTs = o.long("clipboardOrder") ?: 0,
            deletions = o.obj("tombstones")?.let { all -> all.keys.mapNotNull { cid -> all.long(cid)?.let { cid to Deletion(it, cleared = cid in cleared) } }.toMap() }.orEmpty(),
        )
        o.arr("members")?.objects()?.forEach { MemberRecord.fromJson(it)?.let { r -> st.members[r.id] = r } }
        o.obj("endpoints")?.forEach { (pid, v) ->
            val list = (v as? JsonArray)?.objects()?.mapNotNull { Endpoint.fromJson(it) }?.toMutableList()
            if (list != null && list.isNotEmpty()) st.endpoints[pid] = list
        }
        o.obj("lastSeen")?.forEach { (pid, _) -> o.obj("lastSeen")?.long(pid)?.let { st.lastSeen[pid] = it } }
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
        o.arr("autoFolders")?.objects()?.forEach { AutoFolderItem.fromJson(it)?.let { r -> st.autoFolders[r.rule.id] = r } }
        st.rekeyedAt = o.long("rekeyedAt") ?: 0
        o.obj("lastSession")?.let { m -> m.keys.forEach { pid -> m.long(pid)?.let { st.lastSession[pid] = it } } }
        // Versions before 1.9 only kept the keys of groups that this device merged out of, and all of each.
        val merged = o.arr("previous")?.objects().orEmpty().mapNotNull { k ->
            val gid = normalizeId(k.str("id")) ?: return@mapNotNull null
            val group = Group(gid, secret(k, "key")?.takeIf { it.size == 32 } ?: return@mapNotNull null, 0)
            OldKey(gid, group.tag, group.authKey, k.long("mergedAt") ?: 0, ids(k, "waiting"), ids(k, "members"))
        }
        st.oldKeys = merged + o.arr("oldKeys")?.objects().orEmpty().mapNotNull { k ->
            OldKey(normalizeId(k.str("group")) ?: return@mapNotNull null, k.str("tag") ?: return@mapNotNull null,
                secret(k, "auth")?.takeIf { it.size == 32 } ?: return@mapNotNull null, k.long("since") ?: 0, ids(k, "waiting"), ids(k, "members"), ids(k, "gone"))
        }
        o.obj("added")?.let { m -> m.keys.forEach { pid -> m.str(pid)?.let { st.added[pid] = it } } }
        st.shown.addAll(ids(o, "shown"))
        o.obj("doubted")?.let { m -> m.keys.forEach { pid -> m.long(pid)?.let { st.doubted[pid] = it } } }
        return st
    }

    fun stateJson(st: PersistedState, protector: KeyProtector): String = buildJsonObject {
        fun secret(name: String, value: ByteArray, into: JsonObjectBuilder = this) = into.put(name, protector.protect(value))
        putJsonObject("policies") { st.policies.forEach { (id, p) -> put(id, p.json()) } }
        put("v", 1)
        put("deviceId", st.deviceId)
        put("deviceName", st.deviceName)
        put("groupId", st.groupId)
        st.groupKey?.let { secret("groupKey", it) }
        secret("identity", st.identity.encode())
        put("keyProtection", protector.kind)
        put("joinedAt", st.joinedAt)
        put("clipboardOrder", st.newestLocalTs)
        putJsonArray("members") { st.members.values.forEach { add(it.toJson()) } }
        putJsonObject("endpoints") {
            st.endpoints.forEach { (pid, list) -> put(pid, JsonArray(list.map { it.toJson() })) }
        }
        putJsonObject("lastSeen") { st.lastSeen.forEach { (pid, ts) -> put(pid, ts) } }
        st.clearMarker?.let { m -> putJsonObject("clearMarker") { put("id", m.id); put("at", m.at); put("group", m.group) } }
        putJsonObject("pendingPins") {
            st.pendingPins.forEach { (cid, p) -> putJsonObject(cid) { put("pinned", p.pinned); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonObject("pendingFolders") {
            st.pendingFolders.forEach { (cid, p) -> putJsonObject(cid) { put("name", p.name); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonObject("pendingKeywords") {
            st.pendingKeywords.forEach { (cid, p) -> putJsonObject(cid) { put("words", strings(p.words)); put("ts", p.ts); put("at", p.at) } }
        }
        putJsonArray("rules") { st.rules.values.forEach { add(it.toJson()) } }
        putJsonArray("autoFolders") { st.autoFolders.values.forEach { add(it.toJson()) } }
        put("rekeyedAt", st.rekeyedAt)
        putJsonObject("lastSession") { st.lastSession.forEach { (pid, ts) -> put(pid, ts) } }
        putJsonArray("oldKeys") {
            for (k in st.oldKeys) add(buildJsonObject {
                put("group", k.groupId)
                put("tag", k.tag)
                secret("auth", k.authKey, this)
                put("since", k.since)
                put("waiting", strings(k.waiting))
                if (k.members.isNotEmpty()) put("members", strings(k.members))
                if (k.gone.isNotEmpty()) put("gone", strings(k.gone))
            })
        }
        putJsonObject("added") { st.added.forEach { (pid, key) -> put(pid, key) } }
        put("shown", strings(st.shown))
        putJsonObject("doubted") { st.doubted.forEach { (pid, since) -> put(pid, since) } }
    }.toString()

    private fun strings(items: Collection<String>) = JsonArray(items.map(::JsonPrimitive))

    // ---- the history ----

    fun textFileName(id: String) = "$id.txt"

    /** Reads a long text. */
    fun textIn(store: Store, id: String): () -> String? = { runCatching { store.readFile(textFileName(id)).toString(Charsets.UTF_8) }.getOrNull() }

    fun htmlFileName(id: String) = "$id.html"

    fun rtfFileName(id: String) = "$id.rtf"

    fun blobFileName(clip: Clip) = clip.id + if (clip.mime == "image/jpeg") ".jpg" else ".png"

    /** The picture of a link (PROTOCOL §15.3). */
    fun linkPictureFileName(id: String) = "$id.link"

    /** The side files of a clip. */
    fun fileNames(c: Clip): List<String> = if (c.isImage) listOf(blobFileName(c)) else listOfNotNull(
        textFileName(c.id).takeIf { isLong(c) }, htmlFileName(c.id).takeIf { c.hasHtml }, rtfFileName(c.id).takeIf { c.hasRtf },
        linkPictureFileName(c.id).takeIf { c.hasLinkPicture },
    )

    /** Whether the text has a file of its own. */
    fun isLong(c: Clip): Boolean = c.body?.isLong == true

    /** About how many bytes [clipJson] has. */
    fun weigh(c: Clip): Int = 400 + 40 * (c.historyFor?.size ?: 0) + c.imageText.orEmpty().length + c.body?.start.orEmpty().length

    /** Ids and names that thousands of clips have in common are kept once. */
    class Shared {
        private val texts = ConcurrentHashMap<String, String>()
        private val lists = ConcurrentHashMap<List<String>, List<String>>()

        fun of(text: String): String = texts.putIfAbsent(text, text) ?: text
        fun of(list: List<String>): List<String> = lists.putIfAbsent(list, list) ?: list
    }

    /** A clip as it was stored, or null when it cannot be shown any more. [files]: the side files there are. */
    fun clip(o: JsonObject, store: Store, shared: Shared, files: Set<String>): Clip? {
        val id = normalizeId(o.str("id")) ?: return null
        val kind = o.str("kind") ?: return null
        val body = if (kind == ClipKind.TEXT && o.bool("textFile") == true) {
            if (textFileName(id) !in files) return null
            val read = textIn(store, id)
            // Versions before 1.9 had nothing but the file.
            o.str("start")?.let { ClipText.inFile(it, o.int("bytes") ?: 0, o.str("key").orEmpty(), read) } ?: ClipText(read() ?: return null).inFile(read)
        } else o.str("text")?.let { ClipText(it) }
        fun ids(name: String) = o.arr(name)?.strings()?.let(shared::of)
        val clip = Clip(
            id = id,
            ts = o.long("ts") ?: return null,
            src = shared.of(normalizeId(o.str("src")) ?: return null),
            kind = kind,
            body = body,
            mime = o.str("mime"),
            size = o.long("size"),
            sha = o.str("sha"),
            w = o.int("w"),
            h = o.int("h"),
            groupId = shared.of(o.str("groupId") ?: ""),
            pinned = o.bool("pinned") ?: false,
            receivedAt = o.long("receivedAt") ?: 0,
            sourceName = o.str("srcName")?.let(shared::of),
            sourcePlatform = o.str("srcPlatform")?.let(shared::of),
            localOnly = o.bool("localOnly") ?: false,
            otp = o.bool("otp") ?: false,
            historyFor = ids("historyFor"),
            receipt = o.bool("receipt") == true,
            delivered = o.bool("delivered") == true,
            localOrder = o.long("localOrder"),
            recipients = ids("recipients"),
            // Versions before 1.7 took any time from other devices, also one that no later change can follow (PROTOCOL §0).
            pinTs = o.time("pinTs") ?: 0,
            hasHtml = o.bool("htmlFile") == true,
            hasRtf = o.bool("rtfFile") == true,
            sensitive = o.str("sensitive"),
            snippet = o.bool("snippet") == true,
            refused = o.str("refused"),
            imageText = o.str("imageText"),
            app = o.str("app")?.let(shared::of),
            replaces = o.str("replaces"),
            folder = o.str("folder")?.let(shared::of) ?: "",
            folderTs = o.long("folderTs") ?: 0,
            title = o.str("title"),
            keywords = o.arr("keywords")?.strings().orEmpty(),
            keywordsTs = o.long("keywordsTs") ?: 0,
            linkPicture = o.str("linkPicture"),
            restoredAt = o.long("restoredAt") ?: 0,
            renewed = o.bool("renewed") == true,
            keptHere = o.bool("keptHere") == true,
        )
        // Nearclip ended right after the item was deleted.
        if (clip.isImage && blobFileName(clip) !in files) return null
        // A pin from before pins synced (1.3) has no pinTs: it counts as the oldest possible pin change, so it is
        // advertised and a later change on another device still wins (PROTOCOL §12.4). The next save keeps it.
        return if (clip.pinned && clip.pinnable && clip.pinTs == 0L) clip.copy(pinTs = 1) else clip
    }

    /** A clip as it is stored. Runs on the thread that saves; a long text that could not go into its file before does it now. */
    fun clipJson(c: Clip, store: Store): JsonObject {
        val long = isLong(c)
        if (long && !store.hasFile(textFileName(c.id))) c.text?.let { store.writeFile(textFileName(c.id), it.utf8) }
        return buildJsonObject {
            put("id", c.id)
            put("ts", c.ts)
            put("src", c.src)
            put("kind", c.kind)
            if (long) {
                put("textFile", true)
                put("start", c.body?.start)
                put("bytes", c.body?.bytes)
                put("key", c.body?.key)
            } else if (c.isText) put("text", c.body?.start)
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
            c.historyFor?.let { put("historyFor", strings(it)) }
            if (c.receipt) put("receipt", true)
            if (c.delivered) put("delivered", true)
            c.localOrder?.let { put("localOrder", it) }
            c.recipients?.let { put("recipients", strings(it)) }
            if (c.pinTs > 0) put("pinTs", c.pinTs)
            if (c.hasHtml) put("htmlFile", true)
            if (c.hasRtf) put("rtfFile", true)
            c.sensitive?.let { put("sensitive", it) }
            if (c.snippet) put("snippet", true)
            c.refused?.let { put("refused", it) }
            c.imageText?.let { put("imageText", it) }
            c.app?.let { put("app", it) }
            c.replaces?.let { put("replaces", it) }
            if (c.folderTs > 0) { put("folder", c.folder); put("folderTs", c.folderTs) }
            c.title?.let { put("title", it) }
            if (c.keywordsTs > 0) { put("keywords", strings(c.keywords)); put("keywordsTs", c.keywordsTs) }
            c.linkPicture?.let { put("linkPicture", it) }
            if (c.restoredAt > 0) put("restoredAt", c.restoredAt)
            if (c.renewed) put("renewed", true)
            if (c.keptHere) put("keptHere", true)
        }
    }

    /**
     * The clips of the one file that versions before 1.9 had, or null without one. Texts of up to 256 KB and their formats were in it. Formats and long texts get
     * files of their own, which are not yet safe on the disk: their names go into [written]. The old file is left alone.
     */
    fun oldHistory(store: Store, shared: Shared, files: Set<String>, written: MutableCollection<String>): List<Clip>? {
        val clips = Wire.parseObject(store.read(HISTORY) ?: return null).arr("clips")?.objects().orEmpty()
        return clips.mapNotNull { o ->
            val id = normalizeId(o.str("id")) ?: return@mapNotNull null
            fun keep(file: String, content: String) {
                store.writeFile(file, content.utf8, durable = false)
                written.add(file)
            }
            val formats = listOf("html" to htmlFileName(id), "rtf" to rtfFileName(id)).mapNotNull { (name, file) ->
                o.str(name)?.let { keep(file, it) }?.let { name + "File" to JsonPrimitive(true) }
            }
            val clip = clip(if (formats.isEmpty()) o else JsonObject(o - listOf("html", "rtf") + formats), store, shared, files) ?: return@mapNotNull null
            if (!isLong(clip) || textFileName(id) in files) clip else {
                keep(textFileName(id), clip.text.orEmpty())
                clip.copy(body = clip.body?.inFile(textIn(store, id)))
            }
        }
    }
}
