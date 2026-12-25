package studio.ivlis.nearclip.ui.home

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.SearchQuery
import studio.ivlis.nearclip.core.model.composed
import studio.ivlis.nearclip.ui.Format

/** Why a row is among the results (DESIGN §10.1, §8.6): those of its keywords that were looked for, and the line of an image's text. */
class Hit(val keywords: Set<String>, val line: String?)

/** What the search for [query] found: the ids of the rows, best first. */
class Found(val query: String, val hits: Map<String, Hit>) {
    companion object {
        /** Nothing is looked for. */
        val NOTHING = Found("", emptyMap())
    }
}

/**
 * The rows of the history as the search compares them (DESIGN §10.2, PROTOCOL §15.4). Each is prepared by the first search and then serves for
 * every letter that is typed, because a text can be megabytes long. [fieldsOf]: see [searchFields].
 */
class HistorySearch(clips: List<Clip>, fieldsOf: (Clip) -> List<String>) {
    private class Row(val clip: Clip, fieldsOf: (Clip) -> List<String>) {
        val keywords by lazy { clip.keywords.map { it.composed() } }
        val fields by lazy { fieldsOf(clip).map { it.composed() } }
    }

    private val rows = clips.map { Row(it, fieldsOf) }

    /** Rows that fit equally well stay in their order. */
    suspend fun find(text: String): Found = withContext(Dispatchers.Default) {
        val query = SearchQuery(text)
        val ranked = List(3) { ArrayList<Row>() }
        for (row in rows) {
            ensureActive()
            query.rank(row.keywords, row.fields)?.let { ranked[it].add(row) }
        }
        Found(text, ranked.flatten().associate { it.clip.id to hit(query, it) })
    }

    private fun hit(query: SearchQuery, row: Row) = Hit(
        row.clip.keywords.filterIndexedTo(HashSet()) { i, _ -> query.finds(row.keywords[i]) },
        row.clip.imageText?.composed()?.let { text -> query.firstIn(text)?.let { foundLine(text, it) } },
    )
}

/**
 * What the search looks through besides the keywords, with the longest at the end. [masked]: what shows of a sensitive item in place of its
 * text (DESIGN §7.1). [imageWord]: what an image is called. A link is found by its letters and by their codes.
 */
fun Clip.searchFields(sourceName: String, masked: String?, imageWord: String): List<String> {
    val shown = masked ?: text
    val legible = shown?.let(Format::legible)?.takeIf { it != shown }
    return listOfNotNull(title, app, folder.takeIf { pinned }, sourceName, imageWord.takeIf { isImage }, imageText, legible, shown)
}

/** The line of an image's [text] around the letters [at] that were found, shortened (DESIGN §8.6). */
fun foundLine(text: String, at: IntRange): String {
    val start = text.lastIndexOfAny(LINE_ENDS, at.first) + 1
    val end = text.indexOfAny(LINE_ENDS, at.last).let { if (it < 0) text.length else it }
    val from = text.offsetByCodePoints(at.first, -minOf(16, text.codePointCount(start, at.first)))
    val to = text.offsetByCodePoints(at.last + 1, minOf(40, text.codePointCount(at.last + 1, end)))
    return (if (from > start) "…" else "") + text.substring(from, to).trim() + (if (to < end) "…" else "")
}

private val LINE_ENDS = charArrayOf('\n', '\r')
