package studio.ivlis.nearclip

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.home.ClipFacts
import studio.ivlis.nearclip.ui.home.ClipGroups
import studio.ivlis.nearclip.ui.home.Days
import studio.ivlis.nearclip.ui.home.Found
import studio.ivlis.nearclip.ui.home.HistoryFilter
import studio.ivlis.nearclip.ui.home.HistoryFilters
import studio.ivlis.nearclip.ui.home.HistoryOrder
import studio.ivlis.nearclip.ui.home.HistoryRow
import studio.ivlis.nearclip.ui.home.HistorySearch
import studio.ivlis.nearclip.ui.home.PagePicture
import studio.ivlis.nearclip.ui.home.Question
import studio.ivlis.nearclip.ui.home.Source
import studio.ivlis.nearclip.ui.home.folderNames
import studio.ivlis.nearclip.ui.home.historyRows
import studio.ivlis.nearclip.ui.home.searchFields
import studio.ivlis.nearclip.ui.home.splitKeywords
import studio.ivlis.nearclip.ui.view.countsOf
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale

/** Filters, search, folders and rows of the history (DESIGN §9.4 to §9.7, §10.1 to §10.3, §11.2 to §11.7). */
class HistoryListTest {
    private val today = LocalDate.of(2026, 12, 25)

    private fun clip(id: String, text: String = id, src: String = "mac", day: LocalDate = today) =
        day.atTime(12, 0).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli().let { Clip(id = id, ts = it, src = src, kind = ClipKind.TEXT, body = ClipText(text), groupId = "g") }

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
        val clips = listOf(
            clip("text", "Dinner at 7"), clip("link", "https://example.com"), clip("phone", "010-1234-5678", src = "pc"),
            clip("old", "Call (415) 555-0186", src = "pc", day = today.minusDays(1)), clip("secret", "010-9876-5432").copy(sensitive = "card"),
            Clip(id = "image", ts = clip("x").ts, src = "pc", kind = ClipKind.IMAGE, sha = "ab", groupId = "g"),
        )
        fun shown(question: Question) = runBlocking { question.chooseFrom(clips, today) }.map { it.id }
        assertEquals(clips.map { it.id }, shown(Question()))
        assertEquals(listOf("phone", "old", "image"), shown(Question(source = "pc")))
        assertEquals(listOf("phone", "image"), shown(Question(source = "pc", days = Days.Today)))
        assertEquals(listOf("phone", "old"), shown(Question(kind = ItemKind.PHONE)))
        assertEquals(listOf("old"), shown(Question(kind = ItemKind.PHONE, days = Days.Yesterday)))
        assertEquals(listOf("text", "phone", "old", "secret"), shown(Question(HistoryFilter.Text)))
        assertEquals(listOf("phone", "old"), shown(Question(HistoryFilter.Text, kind = ItemKind.PHONE)))
        assertEquals(listOf("link"), shown(Question(HistoryFilter.Links)))
        assertEquals(emptyList<String>(), shown(Question(HistoryFilter.Links, kind = ItemKind.PHONE)))

        val filters = HistoryFilters()
        filters.source = Source("pc", "Office PC", "win")
        filters.kind = ItemKind.PHONE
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
    fun theWayBackBringsTheFiltersBack() {
        val filters = HistoryFilters(Source("pc", "Office PC", "win"), Days.One(today), ItemKind.ACCOUNT)
        val kept = filters.chosen()
        filters.clear()
        assertFalse(filters.areOn)
        filters.choose(kept)
        assertEquals(listOf(Source("pc", "Office PC", "win"), Days.One(today), ItemKind.ACCOUNT), listOf(filters.source, filters.days, filters.kind))
        filters.choose(HistoryFilters().chosen())
        assertFalse(filters.areOn)
    }

    /** The lines of a list as words: titles, "[folder count]" with a minus when it is closed, and items with the folder they say they are in. */
    private fun lines(clips: List<Clip>, order: HistoryOrder, closed: Set<String> = emptySet()): List<String> =
        historyRows(clips, order, closed, "Pinned", Locale.ENGLISH) { ts -> java.time.Instant.ofEpochMilli(ts).atZone(ZoneId.systemDefault()).toLocalDate().let { "${it.dayOfMonth}." } }.map { row ->
            when (row) {
                is HistoryRow.Title -> row.text
                is HistoryRow.Folder -> "[${if (row.closed) "-" else ""}${row.name} ${row.count}]"
                is HistoryRow.Item -> row.clip.id + (row.folder?.let { " in $it" } ?: "")
            }
        }

    @Test
    fun whatIsInAClosedFolderStandsAtItsTimeToo() {
        val yesterday = today.minusDays(1)
        fun pinned(id: String, folder: String, day: LocalDate = today) = clip(id, day = day).copy(pinned = true, folder = folder)
        val clips = listOf(pinned("a", "Work"), clip("b"), pinned("c", ""), clip("d", day = yesterday), pinned("e", "Home", yesterday), pinned("f", "Work", yesterday))
        assertEquals(listOf("Pinned", "c", "[Home 1]", "e", "[Work 2]", "a", "f", "25.", "b", "24.", "d"), lines(clips, HistoryOrder.USUAL))
        // What a rule has just put into a folder is at the top, as always (DESIGN §11.4).
        assertEquals(listOf("Pinned", "c", "[Home 1]", "e", "[-Work 2]", "25.", "a in Work", "b", "24.", "d", "f in Work"), lines(clips, HistoryOrder.USUAL, closed = setOf("Work")))
        // Not where only pinned items show.
        assertEquals(listOf("c", "[Home 1]", "e", "[-Work 2]"), lines(clips.filter { it.pinned }, HistoryOrder.PINNED, closed = setOf("Work")))
        // Around an item every other one stands at its time, too, and says where it is (DESIGN §11.7).
        assertEquals(listOf("25.", "a in Work", "b", "c", "24.", "d", "e in Home", "f in Work"), lines(clips, HistoryOrder.DAYS, closed = setOf("Work")))
        assertEquals(listOf("a in Work", "b", "c", "d", "e in Home", "f in Work"), lines(clips, HistoryOrder.FOUND))
        // A folder that is only the name of something unpinned is none.
        assertEquals(listOf("25.", "g"), lines(listOf(clip("g").copy(folder = "Work")), HistoryOrder.USUAL))
    }

    @Test
    fun aListIsArrangedByWhatIsAskedFor() {
        assertEquals(HistoryOrder.USUAL, Question().order)
        assertFalse(Question(isAround = true).narrows)
        assertEquals(HistoryOrder.DAYS, Question(isAround = true).order)
        assertEquals(HistoryOrder.PINNED, Question(HistoryFilter.Pinned).order)
        assertEquals(HistoryOrder.DAYS, Question(HistoryFilter.Links).order)
        for (question in listOf(Question(HistoryFilter.Pinned, query = "a"), Question(query = "a"))) assertEquals(HistoryOrder.FOUND, question.order)
        for (question in listOf(Question(kind = ItemKind.DATE), Question(days = Days.Week), Question(source = "pc"), Question(query = "a"), Question(HistoryFilter.Text))) assertTrue(question.narrows)
    }

    private fun search(query: String, vararg clips: Clip): Found = runBlocking {
        HistorySearch(clips.asList()) { c -> c.searchFields("MacBook Pro", if (c.isSensitive) "Card ending in 4242" else null, "Image") }.find(query, today)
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

    @Test
    fun wordsCanStandForAKindAndForDays() {
        val clips = arrayOf(
            clip("today", "010-1234-5678"), clip("yesterday", "Office 010-9876-5432", day = today.minusDays(1)), clip("said", "The phone rings"),
            clip("secret", "010-1111-2222", day = today.minusDays(1)).copy(sensitive = "card"),
        )
        // What says the word itself comes first.
        assertEquals(listOf("said", "today", "yesterday"), search("phone", *clips).hits.keys.toList())
        assertEquals(listOf("yesterday"), search("어제 전화번호", *clips).hits.keys.toList())
        assertEquals(listOf("yesterday"), search("office yesterday", *clips).hits.keys.toList())
    }

    @Test
    fun longTextsAreFoundByTheirEndsALittleLater() = runBlocking {
        val filler = "The quick brown fox jumps over the lazy dog. ".repeat(200)
        val clips = listOf(clip("end", filler + "zebra"), clip("beginning", "Zebra. $filler"), clip("short", "A zebra"), clip("secret", filler + "zebra").copy(sensitive = "token"), clip("other", filler))
        val soFar = ArrayList<Found>()
        val found = HistorySearch(clips) { it.searchFields("Mac", if (it.isSensitive) "Key" else null, "Image") }.find("zebra", today) { soFar.add(it) }
        assertEquals(listOf("beginning", "short"), soFar.single().hits.keys.toList())
        assertFalse(soFar.single().isAll)
        assertEquals(listOf("end", "beginning", "short"), found.hits.keys.toList())
        assertTrue(found.isAll)
        // Its row shows how it begins.
        assertEquals(ClipLook.Text(filler.trim().take(400)), ClipLook.of(clips[0]))
    }

    /** What the texts of a large history are is found out before anybody asks. Whoever searches meanwhile does not stand in line behind that (DESIGN §11.2). */
    @Test
    fun aSearchComesBeforeWhatNobodyHasAskedForYet() = runBlocking {
        val many = List(25_000) { clip("many $it", "Dinner at 7 on December 24, call 010-1234-${1000 + it % 9000} or write to someone$it@example.com") }
        val long = List(8) { clip("long $it", "Nothing here. ".repeat(10_000) + "the end of $it") }
        val preparing = launch(Dispatchers.Default) { ClipFacts.prepare(many) }
        val found = HistorySearch(long) { it.searchFields("Mac", null, "Image") }.find("end of 5", today)
        assertEquals(setOf("long 5"), found.hits.keys)
        assertTrue(preparing.isActive, "it had to wait for all of them")
        preparing.cancelAndJoin()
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

    /** A line from Numbers or Excel has tabs in it, which are hardly wider than a hair in a list. */
    @Test
    fun theCellsOfATableStayApart() {
        val line = clip("a", "\tRobin Ashby\t(415) 555-0132\t\t8ABC214\t\nnext\tone")
        assertEquals(ClipLook.Text("Robin Ashby   (415) 555-0132      8ABC214\nnext   one"), ClipLook.of(line))
        val image = Clip(id = "b", ts = 1, src = "mac", kind = ClipKind.IMAGE, sha = "ab", groupId = "g", imageText = "Name\tPhone")
        assertEquals("Name   Phone", search("phone", image).hits.getValue("b").line)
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
