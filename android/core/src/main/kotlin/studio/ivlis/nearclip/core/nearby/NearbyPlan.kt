package studio.ivlis.nearclip.core.nearby

import studio.ivlis.nearclip.core.model.HistoryDigest
import java.util.UUID

/** What a device does over Bluetooth at the moment (PROTOCOL §16.10). */
data class NearbyPlan(
    /** The service it offers today, and the tag that says which device it is. */
    val service: UUID,
    val tag: String,
    /** The services of yesterday, today and tomorrow, each with the members by their tags: the clocks of two devices can be on different days. */
    val members: Map<UUID, Map<String, String>>,
    /** The members that are not connected in any way. As long as there is one, it is worth looking. */
    val missing: Set<String>,
    /** The members that are connected over Bluetooth. */
    val near: Set<String>,
) {
    companion object {
        internal fun of(groupKey: ByteArray, now: Long, device: String, others: Collection<String>, missing: Set<String>, near: Set<String>): NearbyPlan {
            val today = HistoryDigest.dayOf(now)
            fun service(day: Long) = UUID.fromString(NearbyNames.service(groupKey, day))
            val members = (today - 1..today + 1).associate { day -> service(day) to others.associateBy { NearbyNames.tag(groupKey, day, it) } }
            return NearbyPlan(service(today), NearbyNames.tag(groupKey, today, device), members, missing, near)
        }
    }
}
