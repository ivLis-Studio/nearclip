package studio.ivlis.nearclip.core.model

import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.crypto.utf8
import java.security.MessageDigest

/** The clips of a day in short: how many there are, and a value that is the same when they are the same. */
data class DayDigest(val day: Long, val count: Int, val value: String)

/**
 * What devices compare to find out what one of them does not have (PROTOCOL §16.3). spec/devices.py is the reference; spec/devices.json holds the
 * cases every implementation must pass.
 */
object HistoryDigest {
    private const val DAY_MS = 86_400_000L

    /** The day of a clip, from its time at the origin, which is the same everywhere. */
    fun dayOf(ts: Long): Long = Math.floorDiv(ts, DAY_MS)

    /** The days of [clips], newest first. */
    fun days(clips: Iterable<Clip>): List<DayDigest> {
        val days = HashMap<Long, ArrayList<String>>()
        for (c in clips) days.getOrPut(dayOf(c.ts)) { ArrayList() }.add(c.id)
        return days.entries.sortedByDescending { it.key }.map { (day, ids) -> DayDigest(day, ids.size, short(ids.sorted())) }
    }

    /** One value for all of them. */
    fun all(days: List<DayDigest>): String = short(days.map { "${it.day} ${it.value}" })

    private fun short(lines: List<String>): String {
        val sha = MessageDigest.getInstance("SHA-256")
        lines.forEachIndexed { i, line ->
            if (i > 0) sha.update('\n'.code.toByte())
            sha.update(line.utf8)
        }
        return Hex.encode(sha.digest().copyOf(8))
    }
}
