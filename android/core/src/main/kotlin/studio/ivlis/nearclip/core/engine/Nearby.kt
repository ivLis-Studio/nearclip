package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.crypto.utf8Size
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Endpoint
import studio.ivlis.nearclip.core.model.Formats
import studio.ivlis.nearclip.core.nearby.NearbyBridge
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import java.net.ServerSocket

/**
 * Members that are close but share no network (PROTOCOL §16.10). The app looks for them over Bluetooth, tells them that this device is there and carries the bytes.
 * Between its bridge and the engine there are connections of the loopback address, like those of the tailnet (§10.1). Engine thread.
 */
internal class Nearby {
    /** [port]: where the bridge listens. [token]: the word that lets the engine in. */
    private class Bridge(val port: Int, val token: String, val met: (Int, String) -> Unit)
    private class Seen(val since: Long, val last: Long)

    /** Null while it is off. */
    private var bridge: Bridge? = null
    /** Takes the connections that others open. */
    private var server: ServerSocket? = null
    private val seen = HashMap<String, Seen>()

    fun start(port: Int, token: String, met: (Int, String) -> Unit): ServerSocket {
        stop()
        bridge = Bridge(port, token, met)
        return NearbyBridge.loopback().also { server = it }
    }

    /** False: there is another bridge by now. */
    fun stop(token: String? = bridge?.token): Boolean {
        if (bridge?.token != token) return false
        bridge = null
        try { server?.close() } catch (_: Exception) {}
        server = null
        seen.clear()
        return true
    }

    /** A member was seen. True: it has just come close. */
    fun note(id: String): Boolean {
        if (bridge == null) return false
        val isNew = !isClose(id)
        val now = now()
        seen[id] = Seen(if (isNew) now else seen.getValue(id).since, now)
        return isNew
    }

    fun isClose(id: String): Boolean = seen[id]?.let { now() - it.last <= MEMORY_MS } == true

    /** The way to a member that is close. The one with the greater id waits for its turn. */
    fun candidate(id: String, deviceId: String): DialCandidate? {
        val bridge = bridge ?: return null
        if (!isClose(id) || deviceId > id && now() - seen.getValue(id).since < TURN_MS) return null
        return DialCandidate(Endpoint("127.0.0.1", bridge.port), null, "NCBT1 ${bridge.token} $id\n", route = PeerRoute.NEARBY)
    }

    /** Without a tag nobody knows before who a device is. The bridge hears it when it has connected one, by the port of this side. */
    fun met(s: MemberSession) {
        if (s.isClient) bridge?.met?.invoke(s.conn.socket.localPort, s.peerId)
    }

    private fun now() = System.nanoTime() / 1_000_000

    companion object {
        /** Bluetooth starts this much later than the networks. */
        const val DELAY_MS = 2_000L
        /** Of two devices that have just seen each other the one with the greater id lets the other one call first (§4.5). Two connections at once are a burden for Bluetooth. */
        const val TURN_MS = 3_000L
        /** A member that calls over Bluetooth has lost its connection on a network. This one ends when nobody answers on it for so long, and does not wait for the silence of §3. */
        const val PROOF_MS = 5_000L
        /** So long after it was seen last a member still counts as close. */
        private const val MEMORY_MS = 30_000L
        /** The largest text or image that goes over it, in bytes, how many clips an inventory lists, and how long after it was copied something still goes. */
        private const val LIMIT = 200_000L
        const val CLIPS = 20
        const val AGE_MS = 3_600_000L
        /** Images go in small pieces, so that something arrives before the other side takes the silence for the end (§3). */
        const val PIECE = 16_384

        /** A larger clip would take minutes. It follows on the next network, like all that is known about it. */
        fun fits(c: Clip): Boolean = (if (c.isImage) c.size ?: 0 else c.body?.bytes?.toLong() ?: 0) <= LIMIT

        /** The formats of a text go along when all of it stays small. */
        fun formats(c: Clip, all: Formats): Formats {
            val bytes = listOfNotNull(c.body?.bytes, all.html?.utf8Size(), all.rtf?.length).sumOf { it.toLong() }
            return if (bytes <= LIMIT) all else Formats.NONE
        }
    }
}
