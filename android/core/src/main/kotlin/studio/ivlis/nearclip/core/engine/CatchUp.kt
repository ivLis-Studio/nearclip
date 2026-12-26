package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.DayDigest

/** How many clips of another device's earlier history have come, and how many there are (PROTOCOL §16.3). */
data class HistoryProgress(val received: Int, val total: Int)

/** What a device still gets of the earlier history of another one (PROTOCOL §16.3). It lives as long as the session. Engine thread. */
internal class CatchUp(
    /** What the other device has in all; null when it was asked without an inventory. */
    val all: String?,
) {
    /** The days that are left, newest first; null until the answer is here. */
    var days: List<DayDigest>? = null
        private set
    /** The days that are compared now, and the ones of them whose clips are not all named yet. */
    var asked: List<DayDigest> = emptyList()
        private set
    val open = HashSet<Long>()
    /** What is missing from them, and what of it has not come yet. */
    val wanted = ArrayList<String>()
    val expected = HashSet<String>()
    var mark = 0
    /** Clips that came and that the app has not heard of. */
    var arrived = ArrayList<Clip>()
    var received = 0
    private var total = 0
    /** When something of it came last, and when the app heard of it (monotonic). */
    var movedAt = System.nanoTime()
    var reportedAt = 0L

    val progress: HistoryProgress get() = HistoryProgress(received, maxOf(total, received))

    /** [missing]: about how many clips they hold that are not here. */
    fun begin(days: List<DayDigest>, missing: Int) {
        this.days = days
        total = missing
    }

    /** The next days to ask for, newest first; none at the end. */
    fun nextDays(): List<DayDigest> {
        val left = days.orEmpty()
        var clips = 0L
        asked = left.take(DAYS_AT_ONCE).takeWhile { day -> (clips == 0L || clips + day.count <= CLIPS_AT_ONCE).also { clips += day.count } }
        days = left.drop(asked.size)
        asked.mapTo(open) { it.day }
        wanted.clear()
        expected.clear()
        return asked
    }

    companion object {
        private const val DAYS_AT_ONCE = 14
        private const val CLIPS_AT_ONCE = 1000
        /** Days in one answer, and clips in one message about a day. */
        const val MAX_DAYS = 5000
        const val DAY_ENTRIES = 1000
        /** Without anything new for so long the history of the next device is looked at. */
        const val PATIENCE_NS = 60_000_000_000L
    }
}

/** What of another device's history was compared to the end, although it is not the same: this device does not keep everything (PROTOCOL §16.3). */
internal class ComparedHistory {
    var all: String? = null
    val days = HashMap<Long, String>()
}
