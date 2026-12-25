package studio.ivlis.nearclip.core.model

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.jsonPrimitive
import studio.ivlis.nearclip.core.proto.arr
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.Identity
import studio.ivlis.nearclip.core.crypto.utf8Size
import studio.ivlis.nearclip.core.proto.LATEST_TIME
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.time

object Platform {
    const val MAC = "mac"
    const val WINDOWS = "win"
    const val ANDROID = "android"
    const val IOS = "ios"
    const val CLI = "cli"
}

/** A group: id + secret key, with the derived public tag and session auth key (PROTOCOL §1). */
class Group(val id: String, val key: ByteArray, val createdAt: Long) {
    init { require(key.size == 32) { "group key must be 32 bytes" } }
    val tag: String = Hex.encode(Crypto.derive(key, "group-tag", 8))
    val authKey: ByteArray = Crypto.derive(key, "auth", 32)

    companion object {
        fun create(now: Long): Group = Group(newId(), Crypto.random(32), now)
    }
}

fun newId(): String = java.util.UUID.randomUUID().toString().lowercase()

/** Member record (PROTOCOL §1.1). */
data class MemberRecord(
    val id: String,
    val name: String,
    val platform: String,
    val model: String? = null,
    val app: String? = null,
    val addedAt: Long,
    val updatedAt: Long,
    val removed: Boolean = false,
    val historyToken: String? = null,
    /** The public key of its identity (PROTOCOL §16.2), null while it is not known. */
    val key: String? = null,
) {
    fun toJson(): JsonObject = buildJsonObject {
        put("id", id)
        put("name", name)
        put("platform", platform)
        if (model != null) put("model", model)
        if (app != null) put("app", app)
        put("addedAt", addedAt)
        put("updatedAt", updatedAt)
        put("removed", removed)
        historyToken?.let { put("historyToken", it) }
        key?.let { put("key", it) }
    }

    companion object {
        /** [updatedAt] is 0 when it is no time that counts (PROTOCOL §0). */
        fun fromJson(obj: JsonObject?): MemberRecord? {
            if (obj == null) return null
            val id = normalizeId(obj.str("id")) ?: return null
            val updatedAt = obj.time("updatedAt") ?: 0
            // More than any device calls itself (§1). A record goes to every other device and into its list.
            return MemberRecord(
                id = id,
                name = obj.str("name").orEmpty().cut(256),
                platform = obj.str("platform").orEmpty().cut(64),
                model = obj.str("model")?.cut(256),
                app = obj.str("app")?.cut(64),
                addedAt = obj.time("addedAt") ?: updatedAt,
                updatedAt = updatedAt,
                removed = obj.bool("removed") ?: false,
                historyToken = normalizeId(obj.str("historyToken")),
                key = Identity.validKey(obj.str("key")),
            )
        }

        private fun String.cut(most: Int) = if (length <= most) this else take(if (this[most - 1].isHighSurrogate()) most - 1 else most)

        /**
         * Last-writer-wins by updatedAt; on a tie prefer the tombstone, otherwise keep the existing record.
         * The key counts by itself (§16.2): the one that is known stays, unless the device was paired again.
         * Returns the record that should be stored, or null when [existing] stays.
         */
        fun merge(existing: MemberRecord?, incoming: MemberRecord): MemberRecord? {
            if (existing == null) return incoming
            val wins = incoming.updatedAt > existing.updatedAt ||
                (incoming.updatedAt == existing.updatedAt && incoming.removed && !existing.removed)
            val key = if (incoming.addedAt > existing.addedAt) incoming.key ?: existing.key else existing.key ?: incoming.key
            return (if (wins) incoming else existing).copy(key = key).takeIf { it != existing }
        }
    }
}

object ClipKind {
    const val TEXT = "text"
    const val IMAGE = "image"
}

/**
 * A clip as stored locally. The wire fields are those of PROTOCOL §6.1; [groupId], [pinned], [receivedAt],
 * [sourceName], [sourcePlatform], [localOnly], [refused], [restoredAt], [renewed] and [keptHere] never leave the device ([pinned]
 * and [pinTs] travel as the pin state of §12.4, [folder] and [folderTs] as the folder of §14.3, [keywords] and [keywordsTs] as the
 * keywords of §15.2, [imageText], [title] and the picture of a link in messages of their own, §13.4, §14.4 and §15.3).
 */
data class Clip(
    val id: String,
    val ts: Long,
    val src: String,
    val kind: String,
    /** What a text says. */
    val body: ClipText? = null,
    val mime: String? = null,
    val size: Long? = null,
    val sha: String? = null,
    /** Pixels of an image, or here only of the picture of a link. */
    val w: Int? = null,
    val h: Int? = null,
    val groupId: String,
    val pinned: Boolean = false,
    val receivedAt: Long = ts,
    val sourceName: String? = null,
    val sourcePlatform: String? = null,
    /** Set when the clip exceeded the protocol limits: kept in local history but never synced. */
    val localOnly: Boolean = false,
    /** A verification code a phone found in a message (PROTOCOL §6.7): offered, not copied, by the devices receiving it. */
    val otp: Boolean = false,
    val recipients: List<String>? = null,
    val historyFor: List<String>? = null,
    val receipt: Boolean = false,
    val delivered: Boolean = false,
    val localOrder: Long? = null,
    /** Time of the last pin change (PROTOCOL §12.4), 0 when never changed. */
    val pinTs: Long = 0,
    /** Which [Formats] of the text there are (PROTOCOL §12.5). */
    val hasHtml: Boolean = false,
    val hasRtf: Boolean = false,
    /** Kind of sensitive information the origin found (PROTOCOL §12.6): card, token, privatekey, rrn or unknown. */
    val sensitive: String? = null,
    /** Text the user saved in the app rather than copied (PROTOCOL §12.4). */
    val snippet: Boolean = false,
    /** Why the recipient of this manual clip did not store it (PROTOCOL §12.3), until a retry or a receipt. */
    val refused: String? = null,
    /** What an image says (PROTOCOL §13.4): null until it was read, "" when it has no usable text. */
    val imageText: String? = null,
    /** Name of the app it was copied from, when it is known (PROTOCOL §14.1). */
    val app: String? = null,
    /** On a snippet: the id of the one this is an edit of (PROTOCOL §14.1). */
    val replaces: String? = null,
    /** The folder it is in while it is pinned, "" for none, and the time of its last change, 0 when never changed (PROTOCOL §14.3). */
    val folder: String = "",
    val folderTs: Long = 0,
    /** Title of the page behind a link (PROTOCOL §14.4). */
    val title: String? = null,
    /** Words that the search finds it by (PROTOCOL §15.2), and the time of their last change, 0 when never changed. */
    val keywords: List<String> = emptyList(),
    val keywordsTs: Long = 0,
    /**
     * SHA-256 of the picture of the page behind a link (PROTOCOL §15.3), null until one is known. "": the page has none, which stays on
     * this device.
     */
    val linkPicture: String? = null,
    /** When it came back from a backup (PROTOCOL §14.7), 0 when it did not. */
    val restoredAt: Long = 0,
    /** It got a new id then or later, so no deletion of it can be from before (PROTOCOL §14.7). */
    val renewed: Boolean = false,
    /** Restored and not pinned since: it stays on this device (PROTOCOL §14.7). */
    val keptHere: Boolean = false,
) {
    /** When it was copied, in this device's clock. Within the times that count, whatever an older version stored. */
    val orderingTs: Long get() = (localOrder ?: minOf(ts, receivedAt.takeIf { it > 0 } ?: ts)).coerceIn(0, LATEST_TIME)
    /** What retention and a clear marker go by: a restored item is as old as its return (PROTOCOL §14.7). */
    val keptSince: Long get() = if (restoredAt > 0) restoredAt else orderingTs
    val isImage: Boolean get() = kind == ClipKind.IMAGE
    val isText: Boolean get() = kind == ClipKind.TEXT
    /** The whole text. A long one is read from its file, so lists and whatever goes through the history look at the [body]. */
    val text: String? get() = body?.whole
    val isCode: Boolean get() = otp && isText
    val isSensitive: Boolean get() = sensitive != null && isText
    /** The text is one http(s) address (PROTOCOL §14.4). */
    val isLink: Boolean get() = isText && body != null && !body.isLong && GroupRules.isLink(body.start)
    val hasLinkPicture: Boolean get() = !linkPicture.isNullOrEmpty()
    val hasFormats: Boolean get() = hasHtml || hasRtf
    /** Verification codes and sensitive text cannot be pinned (PROTOCOL §12.4), and so have neither folder nor keywords. */
    val pinnable: Boolean get() = !isCode && !isSensitive
    /** Whether the other devices may hear of it at all. */
    val shareable: Boolean get() = !localOnly && !keptHere
    /** What a rule takes it for (PROTOCOL §14.5). */
    val ruleKind: RuleKind get() = when {
        isImage -> RuleKind.IMAGE
        isCode -> RuleKind.CODE
        isLink -> RuleKind.LINK
        else -> RuleKind.TEXT
    }
    fun isAddressedTo(device: String) = recipients == null || device in recipients || src == device
    /** The user sent it to one device by hand, which no rule keeps from it (PROTOCOL §14.5). */
    fun isByHandFor(device: String) = receipt && recipients?.singleOrNull() == device
    fun isExpired(now: Long) = isCode && (ts <= now - 180_000 || ts > now + 60_000) ||
        isSensitive && orderingTs <= now - SensitiveText.TTL_MS

    fun wireJson(formats: Formats = Formats.NONE): JsonObject = buildJsonObject {
        put("id", id)
        put("ts", ts)
        put("src", src)
        put("kind", kind)
        recipients?.let { put("recipients", JsonArray(it.map(::JsonPrimitive))) }
        historyFor?.let { put("historyFor", JsonArray(it.map(::JsonPrimitive))) }
        if (receipt) put("receipt", true)
        app?.let { put("app", it) }
        when (kind) {
            ClipKind.TEXT -> {
                put("text", text ?: "")
                if (otp) put("otp", true)
                if (!otp) {
                    formats.html?.let { put("html", it) }
                    formats.rtf?.let { put("rtf", it) }
                    sensitive?.let { put("sensitive", it) }
                }
                if (snippet) {
                    put("snippet", true)
                    replaces?.let { put("replaces", it) }
                }
            }
            ClipKind.IMAGE -> {
                put("mime", mime)
                put("size", size)
                put("sha", sha)
                if (w != null) put("w", w)
                if (h != null) put("h", h)
            }
        }
    }

    companion object {
        const val MAX_TEXT_BYTES = 4 * 1024 * 1024
        const val MAX_IMAGE_BYTES = 32L * 1024 * 1024
        const val MAX_CATCHUP_IMAGE_BYTES = 16L * 1024 * 1024
        /** Members whose history tokens a clip can carry (PROTOCOL §6.2). */
        private const val MAX_TOKENS = 1000

        private fun validKind(kind: String?): String? = kind?.takeIf { it.isNotEmpty() && it.length <= 64 }

        /** [app] as it is stored and sent (PROTOCOL §14.2), or null when it says nothing. */
        fun validApp(app: String?): String? = app?.let(GroupRules::appName)?.takeIf { it.isNotEmpty() }

        /** Parses and validates the "clip" object of a clip message, apart from its [Formats]. Returns null for invalid or unknown kinds. */
        fun fromWire(obj: JsonObject?, groupId: String, now: Long): Clip? {
            if (obj == null) return null
            val id = normalizeId(obj.str("id")) ?: return null
            val ts = obj.long("ts") ?: return null
            val src = normalizeId(obj.str("src")) ?: return null
            val rawRecipients = obj["recipients"]
            if (rawRecipients != null && rawRecipients !is kotlinx.serialization.json.JsonNull) {
                val array = rawRecipients as? JsonArray ?: return null
                if (array.size > 256 || array.any { it !is JsonPrimitive || normalizeId(it.content) == null }) return null
            }
            if ((obj.arr("historyFor")?.size ?: 0) > MAX_TOKENS) return null
            val historyFor = obj.arr("historyFor")?.mapNotNull { normalizeId((it as? JsonPrimitive)?.contentOrNull) }
            val receipt = obj.bool("receipt") == true
            return when (obj.str("kind")) {
                ClipKind.TEXT -> {
                    val text = obj.str("text") ?: return null
                    if (text.utf8Size() > MAX_TEXT_BYTES) return null
                    val otp = obj.bool("otp") == true
                    val snippet = !otp && obj.bool("snippet") == true
                    val sensitive = if (otp || snippet) null else validKind(obj.str("sensitive"))
                    // Codes are nothing else, and snippets are never sensitive (§12.4): a receiver keeps the clip.
                    Clip(id, ts, src, ClipKind.TEXT, ClipText(text), groupId = groupId, receivedAt = now, otp = otp, recipients = obj.arr("recipients")?.mapNotNull { normalizeId(it.jsonPrimitive.content) }, historyFor = historyFor, receipt = receipt,
                        sensitive = sensitive, snippet = snippet, app = if (otp || snippet || sensitive != null) null else validApp(obj.str("app")),
                        replaces = if (snippet) normalizeId(obj.str("replaces"))?.takeIf { it != id } else null)
                }
                ClipKind.IMAGE -> {
                    val mime = obj.str("mime")?.lowercase() ?: return null
                    if (mime != "image/png" && mime != "image/jpeg") return null
                    val size = obj.long("size") ?: return null
                    if (size < 1 || size > MAX_IMAGE_BYTES) return null
                    val sha = obj.str("sha")?.lowercase() ?: return null
                    if (!Hex.isLowerHex(sha, 64)) return null
                    Clip(
                        id, ts, src, ClipKind.IMAGE, mime = mime, size = size, sha = sha,
                        w = obj.int("w")?.takeIf { it > 0 }, h = obj.int("h")?.takeIf { it > 0 },
                        groupId = groupId, receivedAt = now, recipients = obj.arr("recipients")?.mapNotNull { normalizeId(it.jsonPrimitive.content) }, historyFor = historyFor, receipt = receipt,
                        app = validApp(obj.str("app")),
                    )
                }
                else -> null
            }
        }
    }
}

/** A deletion. [back]: the clip was taken back, so clipboards that still hold it are cleared (PROTOCOL §16.8). */
data class Tombstone(val id: String, val ts: Long, val back: Boolean = false) {
    fun toJson(): JsonObject = buildJsonObject {
        put("id", id)
        put("ts", ts)
        if (back) put("back", true)
    }

    companion object {
        fun fromJson(obj: JsonObject): Tombstone? =
            Tombstone(normalizeId(obj.str("id")) ?: return null, obj.time("ts") ?: return null, obj.bool("back") == true)
    }
}

data class Endpoint(val host: String, val port: Int) {
    init { require(port in 1..65535) { "port out of range" } }

    fun toJson(): JsonObject = buildJsonObject {
        put("h", host)
        put("p", port)
    }

    override fun toString(): String = if (host.contains(':')) "[$host]:$port" else "$host:$port"

    companion object {
        fun fromJson(obj: JsonObject): Endpoint? {
            val h = obj.str("h")?.trim()?.takeIf { it.isNotEmpty() } ?: return null
            val p = obj.int("p") ?: return null
            if (p !in 1..65535) return null
            return Endpoint(h, p)
        }

        /** Parses "host:port" or "[v6]:port". */
        fun parse(text: String, defaultPort: Int? = null): Endpoint? {
            val t = text.trim()
            if (t.isEmpty()) return null
            if (t.startsWith("[")) {
                val close = t.indexOf(']')
                if (close < 0) return null
                val host = t.substring(1, close)
                val rest = t.substring(close + 1)
                val port = if (rest.startsWith(":")) rest.substring(1).toIntOrNull() else defaultPort
                return if (port != null && port in 1..65535) Endpoint(host, port) else null
            }
            val colon = t.lastIndexOf(':')
            if (colon < 0 || t.count { it == ':' } > 1) {
                return if (defaultPort != null) Endpoint(t, defaultPort) else null
            }
            val port = t.substring(colon + 1).toIntOrNull() ?: return null
            val host = t.substring(0, colon)
            return if (host.isNotEmpty() && port in 1..65535) Endpoint(host, port) else null
        }
    }
}
