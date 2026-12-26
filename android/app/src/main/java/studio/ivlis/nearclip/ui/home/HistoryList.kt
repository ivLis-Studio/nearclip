package studio.ivlis.nearclip.ui.home

import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.ui.Format
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.temporal.WeekFields
import java.util.Locale

/** A line in the list of the history. */
sealed interface HistoryRow {
    /** The list knows it by this when others come and go. */
    val key: String

    /** Above the pinned items, and above a day. */
    data class Title(override val key: String, val text: String) : HistoryRow

    /** Above the pinned items in a folder, which it folds up and opens (DESIGN §9.5). */
    data class Folder(val name: String, val count: Int, val closed: Boolean) : HistoryRow {
        override val key get() = "folder-$name"
    }

    /** [folder]: the one it is in, when it does not stand under its title. */
    data class Item(val clip: Clip, val folder: String?) : HistoryRow {
        override val key get() = clip.id
    }

    companion object {
        const val PINNED = "pinned"
    }
}

/** How a list is arranged. */
enum class HistoryOrder {
    /** Pinned items by folder, then the days. */
    USUAL,
    /** Only the pinned items. */
    PINNED,
    /** Only the days, and pinned items stand at their time. */
    DAYS,
    /** As they are: the best results come first, whatever their day and their folder (DESIGN §10.2). */
    FOUND,
}

/** The day of a time, for many that follow each other: looking up a date for each of thousands takes longer than everything else about them. */
class DayOf(private val zone: ZoneId = ZoneId.systemDefault()) {
    private var from = 0L
    private var to = 0L
    private var day = LocalDate.ofEpochDay(0)

    operator fun invoke(ts: Long): LocalDate {
        if (ts !in from until to) {
            day = Instant.ofEpochMilli(ts).atZone(zone).toLocalDate()
            from = day.atStartOfDay(zone).toInstant().toEpochMilli()
            to = day.plusDays(1).atStartOfDay(zone).toInstant().toEpochMilli()
        }
        return day
    }
}

/** The lines for [clips], which are newest first. [closed]: the folders that are folded up. [dayTitle]: what a day is called, by one of its times. */
fun historyRows(clips: List<Clip>, order: HistoryOrder, closed: Set<String>, pinnedTitle: String, locale: Locale, dayTitle: (Long) -> String): List<HistoryRow> {
    val out = ArrayList<HistoryRow>(clips.size + 40)
    fun item(c: Clip) = HistoryRow.Item(c, c.folder.takeIf { c.pinned && it.isNotEmpty() })
    fun days(of: Sequence<Clip>) {
        val dayOf = DayOf()
        var last: LocalDate? = null
        for (c in of) {
            val day = dayOf(c.orderingTs)
            if (day != last) out.add(HistoryRow.Title("day-$day", dayTitle(c.orderingTs)))
            last = day
            out.add(item(c))
        }
    }
    when (order) {
        HistoryOrder.FOUND -> clips.mapTo(out, ::item)
        HistoryOrder.DAYS -> days(clips.asSequence())
        HistoryOrder.USUAL, HistoryOrder.PINNED -> {
            val byFolder = clips.filter { it.pinned }.groupBy { it.folder }
            if (byFolder.isNotEmpty() && order == HistoryOrder.USUAL) out.add(HistoryRow.Title(HistoryRow.PINNED, pinnedTitle))
            // Items without a folder come first (DESIGN §9.5).
            byFolder[""]?.mapTo(out) { HistoryRow.Item(it, null) }
            for (name in byFolder.keys.filter { it.isNotEmpty() }.sortedWith(java.text.Collator.getInstance(locale))) {
                val inside = byFolder.getValue(name)
                out.add(HistoryRow.Folder(name, inside.size, name in closed))
                if (name !in closed) inside.mapTo(out) { HistoryRow.Item(it, null) }
            }
            // What is in a closed folder stands at its time, too: what was just copied is at the top, as always (DESIGN §11.4).
            if (order == HistoryOrder.USUAL) days(clips.asSequence().filter { !it.pinned || it.folder in closed })
        }
    }
    return out
}

/** What somebody wants to see of the history. */
data class Question(
    val filter: HistoryFilter = HistoryFilter.All,
    val source: String? = null,
    val days: Days? = null,
    val kind: ItemKind? = null,
    val query: String = "",
    /** All of it in the order of time, around an item that was found (DESIGN §11.7). */
    val isAround: Boolean = false,
) {
    /** Whether something is left out. */
    val narrows: Boolean get() = filter != HistoryFilter.All || source != null || days != null || kind != null || query.isNotEmpty()
    val order: HistoryOrder get() = when {
        query.isNotEmpty() -> HistoryOrder.FOUND
        isAround -> HistoryOrder.DAYS
        filter == HistoryFilter.All -> HistoryOrder.USUAL
        filter == HistoryFilter.Pinned -> HistoryOrder.PINNED
        else -> HistoryOrder.DAYS
    }

    /** Those of the [clips] that it asks for, before the [query] looks into them. */
    suspend fun chooseFrom(clips: List<Clip>, today: LocalDate): List<Clip> {
        val dayOf = DayOf()
        var chosen = if (source == null && days == null) clips
            else clips.filter { c -> (source == null || c.src == source) && days?.has(dayOf(c.orderingTs), today) != false }
        // A sensitive one does not tell what it is.
        if (kind != null) chosen = chosen.whichAre { !it.isSensitive && kind in ClipFacts.kinds(it) }
        return when (filter) {
            HistoryFilter.All -> chosen
            HistoryFilter.Text -> chosen.whichAre { it.isText && !ClipFacts.isLink(it) }
            HistoryFilter.Links -> chosen.whichAre { it.isText && ClipFacts.isLink(it) }
            HistoryFilter.Images -> chosen.filter { it.isImage }
            HistoryFilter.Pinned -> chosen.filter { it.pinned }
        }
    }

    /** What an item is may have to be found out first, and somebody waits for the answer. */
    private suspend fun List<Clip>.whichAre(what: (Clip) -> Boolean): List<Clip> = inParallel(work = what).let { fits -> filterIndexed { i, _ -> fits[i] } }
}

/** What a list depends on besides the question, in the language of [context]. A new one stands for a change. [nameOf]: the device an item was copied on. */
class Look(val context: Context, val today: LocalDate, val closed: Set<String>, val revealed: Set<String>, val nameOf: (Clip) -> String) {
    val locale: Locale = context.resources.configuration.locales[0]
}

/** What there is in the whole history, for the menus: the folders, one item of each device it was copied on, and the days. */
class Contents(val folders: List<String> = emptyList(), val devices: List<Clip> = emptyList(), val days: Set<LocalDate> = emptySet())

/** What the screen shows: the answer to a [question]. [hits]: of a search, by the id of the row. [isAll] is false while long texts are still looked through. */
class HistoryList(
    val question: Question, val groups: ClipGroups, val rows: List<HistoryRow>, val hits: Map<String, Hit>? = null, val isAll: Boolean = true,
    val contents: Contents = Contents(),
) {
    /** Where the row is that has the clip [id], or a newer copy of its content; -1 when it is not shown. */
    fun placeOf(id: String): Int = groups.rowOf(id)?.id.let { row -> rows.indexOfFirst { it is HistoryRow.Item && it.clip.id == row } }
}

/**
 * Makes the lists of the history in the background (DESIGN §11.2), and keeps what the next one can use. The [last] one is there at once when somebody comes back
 * from another screen.
 */
class HistoryFinder {
    @Volatile var last: HistoryList? = null
        private set
    private val one = Mutex()
    private class Listed(val groups: ClipGroups, val question: Question, val today: LocalDate, val clips: List<Clip>)
    private class Searched(val listed: Listed, val look: Look, val search: HistorySearch)
    private var contents: Triple<ClipGroups, Locale, Contents>? = null
    private var listed: Listed? = null
    private var searched: Searched? = null

    /** A search can come twice: first without what long texts say further down. */
    fun lists(groups: ClipGroups, question: Question, look: Look): Flow<HistoryList> = flow {
        one.withLock {
            val contents = contents(groups, look.locale)
            val listed = listed(groups, question, look.today)
            fun list(clips: List<Clip>, found: Found? = null): HistoryList {
                val title = look.context.getString(R.string.section_pinned)
                val now = System.currentTimeMillis()
                val rows = historyRows(clips, question.order, look.closed, title, look.locale) { Format.dayTitle(look.context, it, now) }
                return HistoryList(question, groups, rows, found?.hits, found?.isAll != false, contents).also { last = it }
            }
            if (question.query.isEmpty()) {
                searched = null
                emit(list(listed.clips))
                return@withLock
            }
            fun list(found: Found) = list(found.hits.keys.mapNotNull(groups::rowOf), found)
            emit(list(search(listed, look).find(question.query, look.today, WeekFields.of(look.locale).firstDayOfWeek.value) { emit(list(it)) }))
        }
    }.flowOn(Dispatchers.Default)

    private fun contents(groups: ClipGroups, locale: Locale): Contents {
        contents?.takeIf { it.first === groups && it.second == locale }?.let { return it.third }
        val dayOf = DayOf()
        val made = Contents(folderNames(groups.clips, locale), groups.clips.distinctBy { it.src }, groups.clips.mapTo(HashSet()) { dayOf(it.orderingTs) })
        return made.also { contents = Triple(groups, locale, it) }
    }

    private suspend fun listed(groups: ClipGroups, question: Question, today: LocalDate): Listed {
        val all = question.copy(query = "", isAround = false)
        listed?.takeIf { it.groups === groups && it.question == all && it.today == today }?.let { return it }
        return Listed(groups, all, today, all.chooseFrom(groups.clips, today)).also { listed = it }
    }

    private fun search(listed: Listed, look: Look): HistorySearch {
        searched?.takeIf { it.listed === listed && it.look === look }?.let { return it.search }
        val resources = look.context.resources
        val image = resources.getString(R.string.image_title)
        val search = HistorySearch(listed.clips) { c -> c.searchFields(look.nameOf(c), if (c.isSensitive && c.id !in look.revealed) sensitiveTitle(c, resources) else null, image) }
        return search.also { searched = Searched(listed, look, it) }
    }
}
