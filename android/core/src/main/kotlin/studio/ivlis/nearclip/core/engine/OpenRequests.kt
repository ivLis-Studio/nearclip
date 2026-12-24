package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonObject
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str
import java.util.ArrayDeque

/** What became of a link that was sent to another device (PROTOCOL §13.2). [TAP]: it opens once the user taps a notification there. */
enum class OpenResult(val wire: String) {
    OPENED("opened"), TAP("tap"), REFUSED("refused"), FAILED("failed");

    companion object {
        /** Any other value is a failure. */
        fun of(wire: String?): OpenResult = entries.firstOrNull { it.wire == wire } ?: FAILED
    }
}

/** What a device may be asked to open (PROTOCOL §13.2): an absolute http(s) link, or a phone number to call. */
object OpenUrl {
    private const val MAX_BYTES = 8192
    private val call = Regex("[Tt][Ee][Ll]:[0-9+*#]{3,20}")
    private val scheme = Regex("[Hh][Tt][Tt][Pp][Ss]?://")

    fun isCall(url: String): Boolean = call.matches(url)

    fun isLink(url: String): Boolean {
        if (url.length > MAX_BYTES || url.toByteArray(Charsets.UTF_8).size > MAX_BYTES) return false
        if (url.any { it.isWhitespace() || it.isISOControl() }) return false
        val start = scheme.matchAt(url, 0)?.value?.length ?: return false
        // Browsers read a backslash as a slash.
        val authority = url.substring(start).takeWhile { it !in "/?#\\" }.substringAfterLast('@')
        val host = if (authority.startsWith('[')) authority.substringBefore(']').drop(1) else authority.substringBefore(':')
        return host.isNotEmpty()
    }
}

/**
 * Links this device asked others to open, and links it was asked to open (PROTOCOL §13.2). Everything from a peer is
 * checked here; [onRequest] only gets requests the app should carry out. Engine thread only.
 */
internal class OpenRequests(
    private val clock: () -> Long,
    /** Computers refuse tel: links. */
    private val takesCalls: Boolean,
    private val onRequest: (id: String, url: String, from: String) -> Unit,
) {
    private class Sent(val session: MemberSession, val completion: (OpenResult) -> Unit)

    /** [result] is null until the app has answered. */
    private class Asked(val from: String, val at: Long, var result: OpenResult?)

    /** "Open links from my devices". */
    var opensLinks = true

    private val sent = HashMap<String, Sent>()
    private val asked = LinkedHashMap<String, Asked>()
    /** When each device asked lately, for the limit of 10 a minute. */
    private val times = HashMap<String, ArrayDeque<Long>>()

    /** Returns the id to [expire] when no answer came in time. */
    fun send(url: String, session: MemberSession, completion: (OpenResult) -> Unit): String {
        val id = newId()
        sent[id] = Sent(session, completion)
        session.sendJson(Msg.open(id, url))
        return id
    }

    fun expire(id: String) {
        sent.remove(id)?.completion?.invoke(OpenResult.FAILED)
    }

    fun disconnected(session: MemberSession) {
        for (id in sent.filterValues { it.session === session }.keys.toList()) expire(id)
    }

    fun handleResult(s: MemberSession, obj: JsonObject) {
        val id = normalizeId(obj.str("id")) ?: return
        if (sent[id]?.session?.peerId != s.peerId) return
        sent.remove(id)?.completion?.invoke(OpenResult.of(obj.str("result")))
    }

    /** [receives]: this device takes content from the sender. */
    fun handleRequest(s: MemberSession, obj: JsonObject, receives: Boolean) {
        val id = normalizeId(obj.str("id")) ?: return
        val now = clock()
        asked.values.removeAll { now - it.at !in 0..REMEMBERED_MS }
        asked[id]?.let { known ->
            // Asked again: the same answer, once there is one. The link is not opened twice.
            known.result?.let { s.sendJson(Msg.openResult(id, it)) }
            return
        }
        val recent = times.getOrPut(s.peerId) { ArrayDeque() }
        recent.removeAll { now - it !in 0 until MINUTE_MS }
        recent.addLast(now)
        if (recent.size > PER_MINUTE + 1) recent.removeFirst()

        val url = obj.str("url").orEmpty()
        val age = (obj.long("ageMs") ?: 0L).coerceAtLeast(0L)
        val allowed = opensLinks && receives && age <= MINUTE_MS && recent.size <= PER_MINUTE &&
            (OpenUrl.isLink(url) || takesCalls && OpenUrl.isCall(url))
        asked[id] = Asked(s.peerId, now, if (allowed) null else OpenResult.REFUSED)
        while (asked.size > MAX_REMEMBERED) asked.remove(asked.keys.first())
        if (allowed) onRequest(id, url, s.peerId) else s.sendJson(Msg.openResult(id, OpenResult.REFUSED))
    }

    /** The app's answer. It goes to the session the device has now, which may not be the one it asked on. */
    fun answer(id: String, result: OpenResult, session: (String) -> MemberSession?) {
        val request = asked[id]?.takeIf { it.result == null } ?: return
        request.result = result
        session(request.from)?.sendJson(Msg.openResult(id, result))
    }

    private companion object {
        const val PER_MINUTE = 10
        const val MINUTE_MS = 60_000L
        const val REMEMBERED_MS = 10 * MINUTE_MS
        const val MAX_REMEMBERED = 1000
    }
}
