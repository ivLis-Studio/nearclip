package studio.ivlis.nearclip.ui.home

import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.SearchQuery
import studio.ivlis.nearclip.core.model.composed
import studio.ivlis.nearclip.ui.Format
import java.time.LocalDate

/** Why a row is among the results (DESIGN §10.1, §8.6): those of its keywords that were looked for, and the line of an image's text. */
class Hit(val keywords: Set<String>, val line: String?)

/** What the search for [query] found: the ids of the rows, best first. [isAll]: also the ends of long texts were looked at. */
class Found(val query: String, val hits: Map<String, Hit>, val isAll: Boolean)

/**
 * The rows of the history as the search compares them (DESIGN §10.2, PROTOCOL §15.4, §16.7). Each is prepared by the first search and then serves for
 * every letter that is typed. [fieldsOf]: see [searchFields].
 */
class HistorySearch(clips: List<Clip>, fieldsOf: (Clip) -> List<String>) {
    private class Row(val clip: Clip, fieldsOf: (Clip) -> List<String>) {
        val keywords by lazy { clip.keywords.map { it.composed() } }
        val fields by lazy { fieldsOf(clip).map { it.composed() } }
        // A sensitive one does not tell what it is.
        val kinds get() = if (clip.isSensitive) PLAIN else ClipFacts.kinds(clip)
        val day by lazy { Format.dayKey(clip.orderingTs) }
        /** The search has only seen how its text begins (§11.2). */
        val hasMore get() = clip.body?.isLong == true && !clip.isSensitive

        fun rank(query: SearchQuery, whole: String? = null): Int? = query.rank(keywords, if (whole == null) fields else fields + whole, { kinds }, { day })
    }

    private val rows = clips.map { Row(it, fieldsOf) }

    /**
     * Rows that fit equally well stay in their order. Words can stand for a kind or for days: [today] is the day now, and a week begins with [firstDay], 1 for Monday.
     * Long texts are read from the disk, which takes its time, so [soFar] gets the results without them.
     */
    suspend fun find(text: String, today: LocalDate = LocalDate.now(), firstDay: Int = 1, soFar: suspend (Found) -> Unit = {}): Found {
        val query = SearchQuery(text, today, firstDay)
        val ranks = rows.inParallel { it.rank(query) }.toTypedArray()
        fun found(isAll: Boolean): Found {
            val ranked = List(4) { ArrayList<Row>() }
            for ((i, rank) in ranks.withIndex()) if (rank != null) ranked[rank].add(rows[i])
            return Found(text, ranked.flatten().associate { it.clip.id to hit(query, it) }, isAll)
        }
        // One that only fits by what it is may still say the word itself.
        val more = rows.indices.filter { rows[it].hasMore && ranks[it].let { rank -> rank == null || rank == 3 } }
        if (more.isEmpty() || query.isEmpty) return found(isAll = true)
        soFar(found(isAll = false))
        for (some in portions(more)) {
            val found = some.inParallel(part = 1) { i -> rows[i].clip.text?.let { rows[i].rank(query, it.composed()) } }
            for ((i, rank) in some.zip(found)) if (rank != null) ranks[i] = rank
        }
        return found(isAll = true)
    }

    /** Long texts, as many at a time as a small phone has memory for. */
    private fun portions(places: List<Int>): List<List<Int>> {
        val out = ArrayList<ArrayList<Int>>()
        var bytes = 0
        for (i in places) {
            val size = rows[i].clip.body?.bytes ?: 0
            if (out.isEmpty() || bytes + size > PORTION) {
                out.add(ArrayList())
                bytes = 0
            }
            out.last().add(i)
            bytes += size
        }
        return out
    }

    private fun hit(query: SearchQuery, row: Row) = Hit(
        row.clip.keywords.filterIndexedTo(HashSet()) { i, _ -> query.finds(row.keywords[i]) },
        row.clip.imageText?.composed()?.let { text -> query.firstIn(text)?.let { foundLine(text, it) } },
    )

    private companion object {
        val PLAIN = setOf(ItemKind.TEXT)
        const val PORTION = 4_000_000
    }
}

/**
 * What the search looks through besides the keywords, with the longest at the end; of a long text only how it begins. [masked]: what shows of a sensitive item
 * in place of its text (DESIGN §7.1). [imageWord]: what an image is called. A link is found by its letters and by their codes.
 */
fun Clip.searchFields(sourceName: String, masked: String?, imageWord: String): List<String> {
    val shown = masked ?: body?.start
    val legible = shown?.let(Format::legible)?.takeIf { it != shown }
    return listOfNotNull(title, app, folder.takeIf { pinned }, sourceName, imageWord.takeIf { isImage }, imageText, legible, shown)
}

/** The line of an image's [text] around the letters [at] that were found, shortened (DESIGN §8.6). */
fun foundLine(text: String, at: IntRange): String {
    val start = text.lastIndexOfAny(LINE_ENDS, at.first) + 1
    val end = text.indexOfAny(LINE_ENDS, at.last).let { if (it < 0) text.length else it }
    val from = text.offsetByCodePoints(at.first, -minOf(16, text.codePointCount(start, at.first)))
    val to = text.offsetByCodePoints(at.last + 1, minOf(40, text.codePointCount(at.last + 1, end)))
    return (if (from > start) "…" else "") + Format.spaced(text.substring(from, to).trim()) + (if (to < end) "…" else "")
}

private val LINE_ENDS = charArrayOf('\n', '\r')
