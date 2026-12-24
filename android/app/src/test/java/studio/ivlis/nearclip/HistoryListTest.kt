package studio.ivlis.nearclip

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.ui.home.ClipGroups
import studio.ivlis.nearclip.ui.home.Days
import studio.ivlis.nearclip.ui.home.HistoryFilters
import studio.ivlis.nearclip.ui.home.Source
import studio.ivlis.nearclip.ui.home.folderNames
import studio.ivlis.nearclip.ui.home.matches
import studio.ivlis.nearclip.ui.view.countsOf
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale

/** Filters, search, folders and rows of the history (DESIGN §9.4 to §9.7). */
class HistoryListTest {
    private val today = LocalDate.of(2026, 12, 25)

    private fun clip(id: String, text: String = id, src: String = "mac", day: LocalDate = today) =
        day.atTime(12, 0).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli().let { Clip(id = id, ts = it, src = src, kind = ClipKind.TEXT, text = text, groupId = "g") }

    @Test
    fun daysFollowTheCalendar() {
        fun shown(days: Days) = (0L..9L).filter { days.has(today.minusDays(it), today) }
        assertEquals(listOf(0L), shown(Days.Today))
        assertEquals(listOf(1L), shown(Days.Yesterday))
        assertEquals((0L..6L).toList(), shown(Days.Week))
        assertEquals(listOf(4L), shown(Days.One(LocalDate.of(2026, 12, 21))))
        for (days in listOf(Days.Today, Days.Yesterday, Days.Week, Days.One(today))) assertEquals(days, Days.of(days.key))
        assertNull(Days.of(""))
        assertNull(Days.of("2026-13-45"))
    }

    @Test
    fun filtersCombineAndEndAfterTenMinutesAway() {
        val filters = HistoryFilters()
        val old = clip("a", src = "pc", day = today.minusDays(1))
        assertTrue(filters.shows(old, today))
        filters.source = Source("pc", "Office PC", "win")
        assertTrue(filters.shows(old, today))
        filters.days = Days.Today
        assertFalse(filters.shows(old, today))
        assertFalse(filters.shows(clip("b"), today))
        assertTrue(filters.shows(clip("c", src = "pc"), today))
        filters.onLeave(1_000)
        filters.onReturn(1_000 + HistoryFilters.AWAY_MS - 1)
        assertTrue(filters.areOn)
        filters.onLeave(2_000)
        filters.onReturn(2_000 + HistoryFilters.AWAY_MS)
        assertFalse(filters.areOn)
        // Coming back without having left changes nothing.
        filters.days = Days.Week
        filters.onReturn(Long.MAX_VALUE)
        assertTrue(filters.areOn)
    }

    @Test
    fun searchFindsAppsTitlesAndFolders() {
        val link = clip("a", "https://example.com/a?id=7").copy(app = "Safari", title = "Winter concert", folder = "Tickets", pinned = true)
        for (query in listOf("EXAMPLE", "safari", "winter", "tickets", "macbook")) assertTrue(link.matches(query, "MacBook Pro"), query)
        assertFalse(link.matches("chrome", "MacBook Pro"))
        // The folder shows only while it is pinned.
        assertFalse(link.copy(pinned = false).matches("tickets", "MacBook Pro"))
        // Sensitive text is found by its device, not by what it hides.
        val card = clip("b", "4242 4242 4242 4242").copy(sensitive = "card")
        assertFalse(card.matches("4242", "MacBook Pro"))
        assertTrue(card.matches("macbook", "MacBook Pro"))
    }

    @Test
    fun foldersAreSortedAsTheUserReadsThem() {
        val clips = listOf("Zoo", "apple", "Österreich", "회사", "Obst", "").mapIndexed { i, name -> clip("c$i").copy(folder = name, pinned = true) } +
            clip("x").copy(folder = "Not pinned")
        assertEquals(listOf("apple", "Obst", "Österreich", "Zoo", "회사"), folderNames(clips, Locale.GERMAN))
    }

    @Test
    fun aRowHasWhatAnyCopyOfTheContentHas() {
        val newest = clip("new", "https://example.com")
        val pinned = clip("old", "https://example.com").copy(pinned = true, folder = "Work", folderTs = 5, title = "Example")
        val moved = clip("older", "https://example.com").copy(pinned = true, folder = "Home", folderTs = 9)
        val row = ClipGroups.of(listOf(newest, pinned, moved)).clips.single()
        assertEquals("new", row.id)
        assertTrue(row.pinned)
        assertEquals("Home", row.folder)
        assertEquals("Example", row.title)
        // An unpinned copy does not put the row into its folder.
        assertEquals("Work", ClipGroups.of(listOf(newest.copy(folder = "Left", folderTs = 99), pinned)).clips.single().folder)
    }

    @Test
    fun countsCharactersAsPeopleDo() {
        assertEquals(0 to 1, countsOf(""))
        assertEquals(5 to 1, countsOf("Hello"))
        assertEquals(4 to 2, countsOf("ab\r\nc"))
        assertEquals(3 to 1, countsOf("ab\n"))
        assertEquals(2 to 1, countsOf("한글"))
    }
}
