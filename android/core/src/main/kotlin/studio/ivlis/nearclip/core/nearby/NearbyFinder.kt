package studio.ivlis.nearclip.core.nearby

import studio.ivlis.nearclip.core.crypto.Hex
import java.util.UUID

/**
 * Which of the devices that Bluetooth finds is which member, and so which one to connect to (PROTOCOL §16.10). Not every system has a place for the tag: who such a
 * device is shows when it is connected. [D] is how the system tells devices apart. A phone gets another address every few minutes, so it counts only for a while.
 * All times are in milliseconds by a clock that nobody can set. Any thread.
 */
class NearbyFinder<D : Any> {
    /** [member]: null without a tag, and when nobody has that one. [called]: when somebody wanted to connect to it the last time. */
    private data class Sighting(val service: UUID, val tag: String?, val member: String?, val first: Long, val last: Long, val called: Long = Long.MIN_VALUE)

    private val seen = LinkedHashMap<D, Sighting>()
    private var turn = 0

    /**
     * Something was received from [device]: the [services] it offers, what stands next to one of them ([serviceData]), and its [name], because Apple devices have no
     * other place for the tag. Returns the member that it is, or can be. Null: it is none, or nobody knows yet.
     */
    @Synchronized
    fun note(plan: NearbyPlan, device: D, services: Collection<UUID>, serviceData: Map<UUID, ByteArray>, name: String?, now: Long): String? {
        seen.values.removeAll { now - it.last > MEMORY_MS }
        val data = serviceData.entries.firstOrNull { it.key in plan.members && it.value.size >= TAG_BYTES }
        val service = data?.key ?: services.firstOrNull { it in plan.members } ?: seen[device]?.service ?: return null
        val members = plan.members[service] ?: return null
        val known = seen[device]?.takeIf { it.service == service }
        val tag = data?.let { Hex.encode(it.value.copyOf(TAG_BYTES)) } ?: known?.tag ?: name?.lowercase()?.takeIf(TAG::matches)
        // One with a tag that nobody has is a device of the group that this one has not heard of yet.
        val member = tag?.let(members::get)
        val sighting = known?.copy(tag = tag, member = member, last = now) ?: Sighting(service, tag, member, first = now, last = now)
        seen[device] = sighting
        if (tag != null || now - sighting.first < PATIENCE_MS || !canBeMissing(plan)) return member
        // It can be any member that nobody has seen. They take turns, so that the engine calls for all of them.
        val unseen = (plan.missing - seen.values.mapNotNull { it.member }.toSet()).sorted()
        return if (unseen.isEmpty()) null else unseen[turn++.mod(unseen.size)]
    }

    /** A device was connected and has said who it is. That counts like a tag. */
    @Synchronized
    fun met(plan: NearbyPlan, device: D, member: String) {
        val known = seen[device]?.takeIf { it.tag == null } ?: return
        val tag = plan.members[known.service]?.entries?.firstOrNull { it.value == member }?.key ?: return
        seen[device] = known.copy(tag = tag, member = member)
    }

    /**
     * The device to connect to for a member, and the service that it offers. Null also when it was not heard since [heardSince]: it can have another address by then.
     */
    @Synchronized
    fun find(plan: NearbyPlan, member: String, now: Long, heardSince: Long = now - MEMORY_MS): Pair<D, UUID>? {
        val there = seen.entries.filter { now - it.value.last <= MEMORY_MS }.sortedByDescending { it.value.last }
        // Those without a tag take turns too: the last one may have been somebody else, or it did not answer.
        val (device, found) = there.firstOrNull { it.value.member == member }
            ?: there.filter { it.value.tag == null && now - it.value.first >= PATIENCE_MS && canBeMissing(plan) }.minByOrNull { it.value.called }
            ?: return null
        if (found.last < heardSince) return null
        seen[device] = found.copy(called = now)
        return device to found.service
    }

    /**
     * Whether one without a tag can be a member that is missing. When there are not more of them than members that are connected over Bluetooth and not seen by their
     * tag, it is one of those: its address has changed, or it was the one that has called. A second connection to it would disturb the first one.
     */
    private fun canBeMissing(plan: NearbyPlan): Boolean {
        val last = seen.values.maxOf { it.last }
        val there = seen.values.filter { last - it.last < PATIENCE_MS }
        return there.count { it.tag == null } > plan.near.count { id -> there.none { it.member == id } }
    }

    private companion object {
        const val TAG_BYTES = 4
        val TAG = Regex("[0-9a-f]{8}")
        /**
         * The tag can come a little later than the service: most systems put it into what a device answers when it is asked. One that is there is heard again within
         * this time.
         */
        const val PATIENCE_MS = 3_000L
        const val MEMORY_MS = 30_000L
    }
}
