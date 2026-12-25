package studio.ivlis.nearclip.core.engine

import studio.ivlis.nearclip.core.model.Clip
import java.util.concurrent.ConcurrentHashMap

/**
 * Clips in parts, newest first. A change makes a new list that shares every part but one with the old one, which stays as it is: that takes the same for
 * ten items and for ten thousand, and whoever looks at the old list can go on.
 */
internal class ClipList private constructor(private val parts: List<Array<Clip>>) : AbstractList<Clip>(), RandomAccess {
    /** Where each part begins, and where the last one ends. */
    private val starts = IntArray(parts.size + 1).also { for ((i, part) in parts.withIndex()) it[i + 1] = it[i] + part.size }

    override val size: Int get() = starts.last()

    override fun get(index: Int): Clip {
        if (index !in 0 until size) throw IndexOutOfBoundsException("$index of $size")
        val part = partAt(index)
        return parts[part][index - starts[part]]
    }

    private fun partAt(index: Int): Int = starts.binarySearch(index).let { if (it >= 0) it else -it - 2 }

    override fun iterator(): Iterator<Clip> = object : Iterator<Clip> {
        private var part = 0
        private var next = 0

        override fun hasNext() = part < parts.size

        override fun next(): Clip {
            if (!hasNext()) throw NoSuchElementException()
            val clip = parts[part][next++]
            if (next == parts[part].size) {
                part++
                next = 0
            }
            return clip
        }
    }

    /** Where a clip of this time belongs: in front of all that are not newer. */
    private fun placeFor(ts: Long): Int {
        var low = 0
        var high = size
        while (low < high) {
            val middle = (low + high) ushr 1
            if (this[middle].orderingTs > ts) low = middle + 1 else high = middle
        }
        return low
    }

    private fun placeOf(clip: Clip): Int {
        var i = placeFor(clip.orderingTs)
        while (this[i].id != clip.id) i++
        return i
    }

    fun plus(clip: Clip): ClipList {
        if (parts.isEmpty()) return ClipList(listOf(arrayOf(clip)))
        val index = placeFor(clip.orderingTs)
        val part = partAt(minOf(index, size - 1))
        val old = parts[part]
        val at = index - starts[part]
        val new = Array(old.size + 1) { if (it < at) old[it] else if (it == at) clip else old[it - 1] }
        return change(part, if (new.size <= 2 * PART) listOf(new) else listOf(new.copyOfRange(0, PART), new.copyOfRange(PART, new.size)))
    }

    /** With [clip] in place of the one that has its id. */
    fun with(clip: Clip): ClipList {
        val index = placeOf(clip)
        val part = partAt(index)
        return change(part, listOf(parts[part].copyOf().also { it[index - starts[part]] = clip }))
    }

    fun minus(clip: Clip): ClipList {
        val index = placeOf(clip)
        val part = partAt(index)
        val old = parts[part]
        val at = index - starts[part]
        return change(part, if (old.size == 1) emptyList() else listOf(Array(old.size - 1) { if (it < at) old[it] else old[it + 1] }))
    }

    private fun change(part: Int, by: List<Array<Clip>>) = ClipList(parts.subList(0, part) + by + parts.subList(part + 1, parts.size))

    override fun equals(other: Any?): Boolean =
        other is ClipList && other.parts.size == parts.size && parts.indices.all { parts[it] === other.parts[it] } || super.equals(other)

    override fun hashCode(): Int = super.hashCode()

    companion object {
        private const val PART = 128
        val EMPTY = ClipList(emptyList())

        fun of(clips: Collection<Clip>) = ClipList(clips.sortedByDescending { it.orderingTs }.chunked(PART).map { it.toTypedArray() })
    }
}

/** What the history holds at most, pinned items not counted (PROTOCOL §7): so many texts with links, bytes of text without its formats, and images. */
internal data class HistoryLimits(val texts: Int, val textBytes: Long, val images: Int)

/**
 * The history of this device and the files it is kept in. It changes on the engine thread. Looking a clip up by its id works on any thread, and so does
 * going through a [list].
 */
internal class History(private val pieces: Pieces<Clip>, private val limits: HistoryLimits) {
    /** What counts toward the limits. */
    private class Total(var texts: Int = 0, var textBytes: Long = 0, var images: Int = 0) {
        fun add(c: Clip, sign: Int) {
            if (c.isImage) images += sign else {
                texts += sign
                textBytes += sign * (c.body?.bytes ?: 0).toLong()
            }
        }

        fun isOver(limits: HistoryLimits, image: Boolean) = if (image) images > limits.images else texts > limits.texts || textBytes > limits.textBytes
    }

    private val clips = ConcurrentHashMap<String, Clip>()
    @Volatile var list = ClipList.EMPTY
        private set
    /** Codes and sensitive text, which expire. */
    private val shortLived = HashSet<String>()
    private val own = Total()
    /** Restored items have limits of their own: they are older than the rest and would be the first to go (PROTOCOL §14.7). */
    private val restored = Total()

    operator fun get(id: String): Clip? = clips[id]
    operator fun contains(id: String): Boolean = clips.containsKey(id)

    /** What was read from the files. */
    fun load(all: Collection<Clip>) {
        for (c in all) {
            clips[c.id] = c
            count(c, 1)
        }
        list = ClipList.of(all)
    }

    fun add(c: Clip): Boolean {
        if (clips.putIfAbsent(c.id, c) != null) return false
        list = list.plus(c)
        count(c, 1)
        pieces.put(c.id, c)
        return true
    }

    /** Puts [c] in place of the one that has its id. */
    fun replace(c: Clip) {
        val old = clips.put(c.id, c) ?: return
        list = list.with(c)
        count(old, -1)
        count(c, 1)
        pieces.put(c.id, c)
    }

    /** Returns the ones that were there. */
    fun remove(ids: Collection<String>): List<Clip> {
        val gone = ids.mapNotNull(clips::remove)
        for (c in gone) {
            count(c, -1)
            pieces.remove(c.id)
        }
        list = if (gone.size < SOME) gone.fold(list) { rest, c -> rest.minus(c) } else ClipList.of(list.filter { clips.containsKey(it.id) })
        return gone
    }

    /** Codes and sensitive text whose time is over. */
    fun expired(now: Long): List<Clip> = shortLived.mapNotNull(clips::get).filter { it.isExpired(now) }

    private fun count(c: Clip, sign: Int) {
        if (c.isCode || c.isSensitive) if (sign > 0) shortLived.add(c.id) else shortLived.remove(c.id)
        if (!c.pinned) (if (c.restoredAt > 0) restored else own).add(c, sign)
    }

    /** The oldest items that are too many. */
    fun surplus(): List<String> {
        fun isOver(total: Total) = total.isOver(limits, image = true) || total.isOver(limits, image = false)
        if (!isOver(own) && !isOver(restored)) return emptyList()
        val left = listOf(own, restored).map { Total(it.texts, it.textBytes, it.images) }
        val out = ArrayList<String>()
        for (i in list.indices.reversed()) {
            if (left.none(::isOver)) break
            val c = list[i]
            val total = left[if (c.restoredAt > 0) 1 else 0]
            if (c.pinned || !total.isOver(limits, c.isImage)) continue
            total.add(c, -1)
            out.add(c.id)
        }
        return out
    }

    /** When the oldest item of a kind was copied, once there is no room for another one: what is older than that would not stay (PROTOCOL §16.3). */
    fun oldestWhenFull(image: Boolean): Long? {
        val isFull = if (image) own.images >= limits.images else own.texts >= limits.texts || own.textBytes > limits.textBytes - Clip.MAX_TEXT_BYTES
        return if (isFull) list.asReversed().firstOrNull { !it.pinned && it.restoredAt == 0L && it.isImage == image }?.orderingTs else null
    }

    private companion object {
        /** From so many on it is quicker to make the list anew. */
        const val SOME = 20
    }
}
