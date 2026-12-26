package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.tailnet.TailnetOptions
import java.net.Inet4Address
import java.net.NetworkInterface
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId

data class EngineConfig(
    val platform: String,
    /** Name used when this installation is created; later renames go through [NearclipEngine.rename]. */
    val defaultName: String,
    val model: String? = null,
    val appVersion: String? = null,
    /** Preferred listener port; falls back to an OS-assigned port when taken. 0 = OS-assigned. */
    val port: Int = DEFAULT_PORT,
    val keepAliveMs: Long = 15_000,
    val idleTimeoutMs: Long = 45_000,
    /** Over Bluetooth a long text is one frame, which can take a slow phone a minute, and the system says itself when a connection is lost (PROTOCOL §16.10). */
    val nearbyIdleTimeoutMs: Long = 120_000,
    val tickMs: Long = 5_000,
    val dialIntervalMs: Long = 20_000,
    val maxBackoffMs: Long = 300_000,
    val connectTimeoutMs: Int = 4_000,
    val handshakeTimeoutMs: Int = 15_000,
    val pairingDecisionMs: Long = 120_000,
    /** The app may have to be installed first (PROTOCOL §16.9). */
    val ticketLifetimeMs: Long = 1_800_000,
    /** How long text and links are kept, and images; 0 = forever. */
    val retentionDays: Int = 30,
    val imageRetentionDays: Int = retentionDays,
    /** What the history holds at most, without what is pinned (PROTOCOL §7): texts with links, their bytes, and images. */
    val maxTexts: Int = 10_000,
    val maxTextBytes: Long = 100_000_000,
    val maxImages: Int = 1000,
    val syncImages: Boolean = true,
    /**
     * What was copied here last still goes out as a copy, and not as history, to a member that connects within this time
     * (PROTOCOL §6.2): a clip sent from a cold start (tile, share sheet) lands on the other clipboards like any other.
     * 0: never, for tests of the history (CLI default).
     */
    val liveRetryMs: Long = 0,
    /** Our own reachable IPv4 listener addresses (no loopback, no link-local). */
    val localAddresses: () -> List<String> = ::defaultLocalAddresses,
    /** Embedded Tailscale node for remote connection (PROTOCOL §10). null = not available. */
    val tailnet: TailnetOptions? = null,
    /** A member that missed a key rotation is reported (PROTOCOL §12.8) only this long after the rotation. */
    val repairGraceMs: Long = 30_000,
    /** "Receive copied files automatically" (PROTOCOL §12.7): computers on, phones off; see [NearclipEngine.setReceiveCopiedFiles]. */
    val receiveCopiedFiles: Boolean = true,
    /** A complete copied batch goes to this device's clipboard (computers and the CLI); phones keep it in their file list (§12.7). */
    val pastesCopiedFiles: Boolean = true,
    /** How long a device may take to answer a link it was sent (PROTOCOL §13.2). */
    val openTimeoutMs: Long = 5_000,
    /** A connection check reports after this long when a member is still missing (PROTOCOL §13.6). */
    val checkTimeoutMs: Long = 6_000,
    /** The date and time of a moment on this device's clock, which rules go by (PROTOCOL §14.5). */
    val localTime: (Long) -> LocalDateTime = { LocalDateTime.ofInstant(Instant.ofEpochMilli(it), ZoneId.systemDefault()) },
) {
    companion object {
        const val DEFAULT_PORT = 45821
        const val SERVICE_TYPE = "_nearclip._tcp"
        /** Tailnet port every Nearclip node accepts connections on (PROTOCOL §10.1). */
        const val TAILNET_PORT = 45821
        /** Tailnet candidates start this much later than LAN candidates (PROTOCOL §10.3). */
        const val TAILNET_DELAY_MS = 400L
    }
}

fun defaultLocalAddresses(): List<String> {
    val out = ArrayList<String>()
    try {
        val ifaces = NetworkInterface.getNetworkInterfaces() ?: return out
        for (nif in ifaces.toList()) {
            if (!nif.isUp || nif.isLoopback) continue
            for (addr in nif.inetAddresses.toList()) {
                if (addr !is Inet4Address || addr.isLoopbackAddress || addr.isLinkLocalAddress || addr.isAnyLocalAddress) continue
                val host = addr.hostAddress ?: continue
                if (host !in out) out.add(host)
            }
        }
    } catch (_: Exception) {
    }
    return out.sortedWith(compareBy({ !it.startsWith("192.168.") }, { !it.startsWith("10.") }, { it }))
}
