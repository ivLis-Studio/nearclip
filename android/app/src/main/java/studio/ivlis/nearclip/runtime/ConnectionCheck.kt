package studio.ivlis.nearclip.runtime

import kotlinx.coroutines.suspendCancellableCoroutine
import studio.ivlis.nearclip.BuildConfig
import studio.ivlis.nearclip.core.engine.MemberCheck
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import kotlin.coroutines.resume

/** One line of the connection check (DESIGN §8.7). */
data class Finding(val kind: Kind, val device: MemberRecord? = null, val route: PeerRoute? = null) {
    enum class Tone { PROBLEM, HINT, GOOD }

    /** Most urgent first. */
    enum class Kind(val tone: Tone) {
        PAUSED(Tone.PROBLEM),
        NO_NETWORK(Tone.PROBLEM),
        NO_PERMISSION(Tone.PROBLEM),
        PAIRING(Tone.PROBLEM),
        BLOCKED(Tone.PROBLEM),
        BACKGROUND_OFF(Tone.HINT),
        MISSING(Tone.HINT),
        WAITING(Tone.HINT),
        OLD_VERSION(Tone.HINT),
        CONNECTED(Tone.GOOD),
    }
}

/** Dials every device and says what stands between it and this one (PROTOCOL §13.6). */
suspend fun Nearclip.checkConnection(): List<Finding> {
    // Each of these explains every missing device.
    if (settings.value.paused) return listOf(Finding(Finding.Kind.PAUSED))
    val isAlone = engine.state.value.onlineCount == 0
    if (isAlone && !NetInfo.isConnected(app)) return listOf(Finding(Finding.Kind.NO_NETWORK))
    val mayUseNetwork = localNetwork.isAllowed.value
    if (isAlone && !mayUseNetwork) return listOf(Finding(Finding.Kind.NO_PERMISSION))
    val checked = suspendCancellableCoroutine { done -> engine.checkConnections { done.resume(it) } }
    val devices = engine.state.value.otherMembers.associateBy { it.id }
    val out = ArrayList<Finding>()
    if (!mayUseNetwork) out.add(Finding(Finding.Kind.NO_PERMISSION))
    if (!settings.value.stayConnected) out.add(Finding(Finding.Kind.BACKGROUND_OFF))
    for (member in checked) {
        val device = devices[member.id] ?: continue
        val kind = when (member.state) {
            MemberCheck.State.CONNECTED -> Finding.Kind.CONNECTED
            MemberCheck.State.WAITING -> Finding.Kind.WAITING
            MemberCheck.State.PAIRING -> Finding.Kind.PAIRING
            MemberCheck.State.BLOCKED -> Finding.Kind.BLOCKED
            MemberCheck.State.MISSING -> Finding.Kind.MISSING
        }
        out.add(Finding(kind, device, member.route))
        if (isOlder(device.app, BuildConfig.VERSION_NAME)) out.add(Finding(Finding.Kind.OLD_VERSION, device))
    }
    return out.sortedBy { it.kind }
}

/** 1.5 against 1.6: features come with these numbers, and the stores do not publish a 1.6.1 on the same day. */
private fun isOlder(version: String?, own: String): Boolean {
    fun numbers(v: String?): List<Int>? = v?.split('.')?.take(2)?.mapNotNull { it.toIntOrNull() }?.takeIf { it.size == 2 }
    val (major, minor) = numbers(version) ?: return false
    val (ownMajor, ownMinor) = numbers(own) ?: return false
    return major < ownMajor || major == ownMajor && minor < ownMinor
}
