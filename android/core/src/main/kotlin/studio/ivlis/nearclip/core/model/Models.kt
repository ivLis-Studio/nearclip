package studio.ivlis.nearclip.core.model

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.jsonPrimitive
import studio.ivlis.nearclip.core.proto.arr
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str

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
    }

    companion object {
        fun fromJson(obj: JsonObject?): MemberRecord? {
            if (obj == null) return null
            val id = normalizeId(obj.str("id")) ?: return null
            val updatedAt = obj.long("updatedAt") ?: return null
            return MemberRecord(
                id = id,
                name = (obj.str("name") ?: "").take(64),
                platform = obj.str("platform") ?: "",
                model = obj.str("model"),
                app = obj.str("app"),
                addedAt = obj.long("addedAt") ?: updatedAt,
                updatedAt = updatedAt,
                removed = obj.bool("removed") ?: false,
                historyToken = normalizeId(obj.str("historyToken")),
            )
        }

        /**
         * Last-writer-wins by updatedAt; on a tie prefer the tombstone, otherwise keep the existing record.
         * Returns the record that should be stored, or null when [existing] stays.
         */
        fun merge(existing: MemberRecord?, incoming: MemberRecord): MemberRecord? {
            if (existing == null) return incoming
            val wins = incoming.updatedAt > existing.updatedAt ||
                (incoming.updatedAt == existing.updatedAt && incoming.removed && !existing.removed)
            return if (wins && incoming != existing) incoming else null
        }
    }
}

object ClipKind {
    const val TEXT = "text"
    const val IMAGE = "image"
}

/**
 * A clip as stored locally. The wire fields are those of PROTOCOL §6.1; [groupId], [pinned], [receivedAt],
 * [sourceName], [sourcePlatform], [localOnly] and [refused] never leave the device ([pinned] and [pinTs] travel as the
 * pin state of §12.4, [imageText] in messages of its own, §13.4).
 */
data class Clip(
    val id: String,
    val ts: Long,
    val src: String,
    val kind: String,
    val text: String? = null,
    val mime: String? = null,
    val size: Long? = null,
    val sha: String? = null,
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
    /** The same text as HTML and as b64u RTF (PROTOCOL §12.5). */
    val html: String? = null,
    val rtf: String? = null,
    /** Kind of sensitive information the origin found (PROTOCOL §12.6): card, token, privatekey, rrn or unknown. */
    val sensitive: String? = null,
    /** Text the user saved in the app rather than copied (PROTOCOL §12.4). */
    val snippet: Boolean = false,
    /** Why the recipient of this manual clip did not store it (PROTOCOL §12.3), until a retry or a receipt. */
    val refused: String? = null,
    /** What an image says (PROTOCOL §13.4): null until it was read, "" when it has no usable text. */
    val imageText: String? = null,
) {
    val orderingTs: Long get() = localOrder ?: minOf(ts, receivedAt.takeIf { it > 0 } ?: ts)
    val isImage: Boolean get() = kind == ClipKind.IMAGE
    val isText: Boolean get() = kind == ClipKind.TEXT
    val isCode: Boolean get() = otp && isText
    val isSensitive: Boolean get() = sensitive != null && isText
    /** Verification codes and sensitive text cannot be pinned (PROTOCOL §12.4). */
    val pinnable: Boolean get() = !isCode && !isSensitive
    fun isAddressedTo(device: String) = recipients == null || device in recipients || src == device
    fun isExpired(now: Long) = isCode && (ts <= now - 180_000 || ts > now + 60_000) ||
        isSensitive && orderingTs <= now - SensitiveText.TTL_MS

    fun wireJson(): JsonObject = buildJsonObject {
        put("id", id)
        put("ts", ts)
        put("src", src)
        put("kind", kind)
        recipients?.let { put("recipients", JsonArray(it.map(::JsonPrimitive))) }
        historyFor?.let { put("historyFor", JsonArray(it.map(::JsonPrimitive))) }
        if (receipt) put("receipt", true)
        when (kind) {
            ClipKind.TEXT -> {
                put("text", text ?: "")
                if (otp) put("otp", true)
                if (!otp) {
                    html?.let { put("html", it) }
                    rtf?.let { put("rtf", it) }
                    sensitive?.let { put("sensitive", it) }
                }
                if (snippet) put("snippet", true)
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
        /** html (UTF-8) and rtf (decoded) limits (PROTOCOL §12.5). */
        const val MAX_FORMAT_BYTES = 2 * 1024 * 1024

        /** [html] when it fits the limit (PROTOCOL §12.5), else null. */
        fun validHtml(html: String?): String? =
            html?.takeIf { it.isNotEmpty() && it.length <= MAX_FORMAT_BYTES && it.toByteArray(Charsets.UTF_8).size <= MAX_FORMAT_BYTES }

        /** [rtf] as canonical b64u when it decodes and fits the limit (PROTOCOL §12.5), else null. */
        fun validRtf(rtf: String?): String? {
            val bytes = B64u.decodeOrNull(rtf?.takeIf { it.length <= MAX_FORMAT_BYTES / 3 * 4 + 8 }) ?: return null
            return if (bytes.isEmpty() || bytes.size > MAX_FORMAT_BYTES) null else B64u.encode(bytes)
        }

        private fun validKind(kind: String?): String? = kind?.trim()?.takeIf { it.isNotEmpty() && it.length <= 32 }

        /** Parses and validates the "clip" object of a clip message. Returns null for invalid or unknown kinds. */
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
            val historyFor = obj.arr("historyFor")?.mapNotNull { normalizeId((it as? JsonPrimitive)?.contentOrNull) }
            val receipt = obj.bool("receipt") == true
            return when (obj.str("kind")) {
                ClipKind.TEXT -> {
                    val text = obj.str("text") ?: return null
                    if (text.toByteArray(Charsets.UTF_8).size > MAX_TEXT_BYTES) return null
                    val otp = obj.bool("otp") == true
                    val snippet = obj.bool("snippet") == true
                    // Codes never carry formats, and snippets are never sensitive (§12.4, §12.5): a receiver keeps the clip.
                    Clip(id, ts, src, ClipKind.TEXT, text = text, groupId = groupId, receivedAt = now, otp = otp, recipients = obj.arr("recipients")?.mapNotNull { normalizeId(it.jsonPrimitive.content) }, historyFor = historyFor, receipt = receipt,
                        html = if (otp) null else validHtml(obj.str("html")), rtf = if (otp) null else validRtf(obj.str("rtf")),
                        sensitive = if (otp || snippet) null else validKind(obj.str("sensitive")), snippet = snippet)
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
                    )
                }
                else -> null
            }
        }
    }
}

data class Tombstone(val id: String, val ts: Long) {
    fun toJson(): JsonObject = buildJsonObject {
        put("id", id)
        put("ts", ts)
    }

    companion object {
        fun fromJson(obj: JsonObject): Tombstone? {
            val id = normalizeId(obj.str("id")) ?: return null
            return Tombstone(id, obj.long("ts") ?: return null)
        }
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
