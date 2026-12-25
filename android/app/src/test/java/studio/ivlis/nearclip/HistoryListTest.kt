package studio.ivlis.nearclip

import kotlinx.coroutines.runBlocking
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.home.ClipGroups
import studio.ivlis.nearclip.ui.home.Days
import studio.ivlis.nearclip.ui.home.Found
import studio.ivlis.nearclip.ui.home.HistoryFilters
import studio.ivlis.nearclip.ui.home.HistorySearch
import studio.ivlis.nearclip.ui.home.PagePicture
import studio.ivlis.nearclip.ui.home.Source
import studio.ivlis.nearclip.ui.home.folderNames
import studio.ivlis.nearclip.ui.home.searchFields
import studio.ivlis.nearclip.ui.home.splitKeywords
import studio.ivlis.nearclip.ui.view.countsOf
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale

/** Filters, search, folders and rows of the history (DESIGN §9.4 to §9.7, §10.1 to §10.3). */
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

    private fun search(query: String, vararg clips: Clip): Found = runBlocking {
        HistorySearch(clips.asList()) { c -> c.searchFields("MacBook Pro", if (c.isSensitive) "Card ending in 4242" else null, "Image") }.find(query)
    }

    @Test
    fun searchFindsAppsTitlesFoldersAndImages() {
        val link = clip("a", "https://example.com/a?id=7").copy(app = "Safari", title = "Winter concert", folder = "Tickets", pinned = true)
        for (query in listOf("EXAMPLE", "safari", "winter", "tickets", "macbook", "concert safari")) assertEquals(setOf("a"), search(query, link).hits.keys, query)
        for (query in listOf("chrome", "concert chrome")) assertTrue(search(query, link).hits.isEmpty(), query)
        // The folder shows only while it is pinned.
        assertTrue(search("tickets", link.copy(pinned = false)).hits.isEmpty())
        // Sensitive text is found by what shows of it, not by what it hides.
        val card = clip("b", "5555 1234 5678 4242").copy(sensitive = "card")
        assertTrue(search("1234", card).hits.isEmpty())
        for (query in listOf("card", "4242", "macbook")) assertEquals(setOf("b"), search(query, card).hits.keys, query)
        val image = Clip(id = "c", ts = 1, src = "mac", kind = ClipKind.IMAGE, sha = "ab", groupId = "g")
        assertEquals(setOf("c"), search("image", link, image).hits.keys)
    }

    private val wiki = "https://ko.wikipedia.org/wiki/%EB%8C%80%ED%95%9C%EB%AF%BC%EA%B5%AD"

    @Test
    fun aLinkShowsItsLettersAndOpensAsItWasCopied() {
        fun link(text: String) = ClipLook.of(clip("a", text)) as ClipLook.Link
        assertEquals("ko.wikipedia.org/wiki/대한민국", link(wiki).address)
        assertEquals(wiki, link(wiki).url)
        assertEquals("example.com/회의%20자료.pdf?q=가%26나", link("www.example.com/%ED%9A%8C%EC%9D%98%20%EC%9E%90%EB%A3%8C.pdf?q=%EA%B0%80%26%EB%82%98").address)
        // Links with another kind of host are shown as texts.
        for ((text, shown) in listOf(
            " https://예시.kr/%EA%B8%B8\n" to "https://예시.kr/길", "http://192.168.0.1:8080/%EA%B8%B8" to "http://192.168.0.1:8080/길",
            "%EA%B8%B8" to "%EA%B8%B8", "See https://example.com/%EA%B8%B8" to "See https://example.com/%EA%B8%B8",
        )) assertEquals(ClipLook.Text(shown), ClipLook.of(clip("a", text)))
    }

    @Test
    fun aLinkIsFoundByItsLettersAndByTheirCodes() {
        for (query in listOf("대한민국", "ㄷㅎㅁㄱ", "국 wikipedia", "%eb%8c%80")) assertEquals(setOf("a"), search(query, clip("a", wiki)).hits.keys, query)
        assertTrue(search("대한", clip("a", wiki).copy(sensitive = "card")).hits.isEmpty())
        fun texts(text: String) = clip("a", text).searchFields("Mac", null, "Image").drop(1)
        assertEquals(listOf("https://ko.wikipedia.org/wiki/대한민국", wiki), texts(wiki))
        // What is the same is compared once, and only links have codes.
        for (text in listOf("https://ko.wikipedia.org/wiki/대한민국", "https://example.com/a%20b", "대한민국 is $wiki")) assertEquals(listOf(text), texts(text))
    }

    @Test
    fun theBestResultsComeFirst() {
        val found = search(
            "account", clip("text", "The account of last year"), clip("begins").copy(keywords = listOf("accounts")), clip("other"), clip("whole", "account"),
            clip("exact").copy(keywords = listOf("bank", "Account")),
        )
        assertEquals(listOf("exact", "begins", "text", "whole"), found.hits.keys.toList())
        // Those that were looked for are filled.
        assertEquals(listOf(setOf("Account"), setOf("accounts"), emptySet(), emptySet()), found.hits.values.map { it.keywords })
    }

    @Test
    fun anImageShowsTheLineThatWasFound() {
        val text = "Invoice 2026\nPlease transfer the amount to the account below before the end of the month, and keep this letter.\r\nThank you\n" + "😀".repeat(30) + "x" + "😀".repeat(60)
        val image = Clip(id = "a", ts = 1, src = "mac", kind = ClipKind.IMAGE, sha = "ab", groupId = "g", imageText = text)
        fun line(query: String) = search(query, image).hits.getValue("a").line
        assertEquals("Invoice 2026", line("invoice"))
        assertEquals("…e amount to the account below before the end of the month, and…", line("account"))
        assertEquals("Thank you", line("YOU"))
        assertEquals("…" + "😀".repeat(16) + "x" + "😀".repeat(40) + "…", line("x"))
        // The first word of the search that the text has.
        assertEquals("Thank you", line("image you invoice"))
        assertNull(line("macbook"))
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
    fun aRowHasTheKeywordsThatWereChangedLastAndThePictureOfAnyCopy() {
        val newest = clip("new", "https://example.com")
        val pictured = clip("old", "https://example.com").copy(keywords = listOf("map"), keywordsTs = 5, linkPicture = "ab", w = 640, h = 336)
        val changed = clip("older", "https://example.com").copy(keywords = listOf("way"), keywordsTs = 9, linkPicture = "cd", w = 100, h = 100)
        val groups = ClipGroups.of(listOf(newest, pictured, changed))
        val row = groups.clips.single()
        assertEquals(listOf("way"), row.keywords)
        // Its file belongs to that copy.
        assertEquals("old", groups.pictured(row)?.id)
        // Taking all keywords away is a change as well.
        assertEquals(emptyList<String>(), ClipGroups.of(listOf(newest.copy(keywordsTs = 10), changed)).clips.single().keywords)
        // Somebody looked for a picture, and the page had none.
        assertNull(ClipGroups.of(listOf(newest.copy(linkPicture = ""))).pictured(newest))
    }

    @Test
    fun largeWidePicturesGetAWideTile() {
        fun isWide(width: Int?, height: Int?) = PagePicture.of(clip("a").copy(linkPicture = "ab", w = width, h = height)) { null }?.isWide
        assertEquals(true, isWide(640, 336))
        assertEquals(true, isWide(480, 400))
        assertEquals(false, isWide(480, 401))
        assertEquals(false, isWide(399, 100))
        assertEquals(false, isWide(300, 640))
        // A file that does not say how large it is.
        assertNull(isWide(null, null))
    }

    @Test
    fun everyCommaEndsAKeyword() {
        assertEquals(listOf("account", " bank", "계좌", "口座", ""), splitKeywords("account, bank，계좌、口座,"))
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
