package studio.ivlis.nearclip.core.engine

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.model.Tombstone
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str

/**
 * When a clip was deleted. [back]: it was taken back (PROTOCOL §16.8). [cleared]: by clearing the history, which does not count for a device where the clip
 * is pinned (§12.2).
 */
internal data class Deletion(val ts: Long, val back: Boolean = false, val cleared: Boolean = false)

/** The deletions this device remembers, and the files they are kept in. Engine thread. */
internal class Deletions(private val pieces: Pieces<Deletion>) {
    private val all = HashMap<String, Deletion>()

    operator fun get(id: String): Deletion? = all[id]
    operator fun contains(id: String): Boolean = all.containsKey(id)

    operator fun set(id: String, deletion: Deletion) {
        all[id] = deletion
        pieces.put(id, deletion)
    }

    /** What was read from the files. One from the future, as versions before 1.7 stored them, would never expire, so it counts from [now]. */
    fun load(read: Map<String, Deletion>, now: Long) {
        for ((id, deletion) in read) if (deletion.ts <= now) all[id] = deletion else set(id, deletion.copy(ts = now))
    }

    /** As the other devices hear of it. */
    fun tombstone(id: String): Tombstone? = all[id]?.let { Tombstone(id, it.ts, it.back) }

    /** Those from [start] on; [cleared]: also the ones that come from clearing the history. */
    fun since(start: Long, cleared: Boolean): List<Tombstone> =
        all.filter { (_, it) -> it.ts >= start && (cleared || !it.cleared) }.map { (id, it) -> Tombstone(id, it.ts, it.back) }

    /** Forgets what is from before [start], and of more than [most] the oldest. */
    fun expire(start: Long, most: Int) {
        val old = all.filterValues { it.ts < start }.keys.toList()
        old.forEach(::forget)
        if (all.size <= most) return
        val newest = compareByDescending<Map.Entry<String, Deletion>> { it.value.ts }.thenBy { it.key }
        all.entries.sortedWith(newest).drop(most).map { it.key }.forEach(::forget)
    }

    private fun forget(id: String) {
        all.remove(id)
        pieces.remove(id)
    }

    companion object {
        fun json(id: String, d: Deletion): JsonObject = buildJsonObject {
            put("id", id)
            put("ts", d.ts)
            if (d.back) put("back", true)
            if (d.cleared) put("cleared", true)
        }

        fun fromJson(o: JsonObject): Pair<String, Deletion>? =
            (normalizeId(o.str("id")) ?: return null) to Deletion(o.long("ts") ?: return null, o.bool("back") == true, o.bool("cleared") == true)
    }
}
