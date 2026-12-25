package studio.ivlis.nearclip.core

import studio.ivlis.nearclip.core.model.LinkTitles
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import java.util.Base64
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** Every case in spec/link-titles.json (PROTOCOL §14.4, §15.3, §15.4; spec/link_titles.py is the reference), and pages meant to hurt. */
class LinkTitlesTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.linkTitles") ?: "../../spec/link-titles.json").readText())
    private val page = assertNotNull(vectors.str("page"))

    @Test
    fun links() {
        val cases = assertNotNull(vectors.arr("links")).objects()
        assertTrue(cases.size >= 46)
        assertEquals(emptyList(), cases.mapNotNull { case ->
            val got = LinkTitles.addressToRead(assertNotNull(case.str("in")))
            if (got == case.str("open")) null else "${case.str("in")}: got $got"
        })
    }

    @Test
    fun pages() {
        val cases = assertNotNull(vectors.arr("pages")).objects()
        assertTrue(cases.size >= 39)
        assertEquals(emptyList(), cases.mapNotNull { case ->
            val body = Base64.getDecoder().decode(case.str("body"))
            val got = LinkTitles.pageTitle(body, case.str("type").orEmpty()) to LinkTitles.pagePicture(body, case.str("type").orEmpty(), page)
            if (got == case.str("title") to case.str("picture")) null else "${case.str("title")}, ${case.str("picture")}: got $got"
        })
    }

    @Test
    fun pictures() {
        val cases = assertNotNull(vectors.arr("pictures")).objects()
        assertTrue(cases.size >= 38)
        assertEquals(emptyList(), cases.mapNotNull { case ->
            val got = LinkTitles.pictureAddress(assertNotNull(case.str("in")), page)
            if (got == case.str("out")) null else "${case.str("in")}: got $got"
        })
        for ((page, folder) in listOf("https://a.example" to "", "https://a.example/" to "", "https://a.example/b" to "", "https://a.example/b/" to "/b", "https://a.example?c=/d/" to "")) {
            assertEquals("https://a.example$folder/x.png", LinkTitles.pictureAddress("x.png", page), page)
        }
    }

    @Test
    fun addresses() {
        val cases = assertNotNull(vectors.arr("addresses")).objects()
        assertTrue(cases.size >= 14)
        assertEquals(emptyList(), cases.mapNotNull { case ->
            val got = LinkTitles.legible(assertNotNull(case.str("in")))
            if (got == case.str("out")) null else "${case.str("in")}: got $got"
        })
        // One code after the other and nothing between them, up to the end.
        assertEquals("가".repeat(100_000), LinkTitles.legible("%EA%B0%80".repeat(100_000)))
    }

    /** Wherever a page is cut off, what is known by then is what all of it says, or nothing is known yet. */
    @Test
    fun halfAPageTellsNothingWrong() {
        for (case in assertNotNull(vectors.arr("pages")).objects()) {
            val body = Base64.getDecoder().decode(case.str("body"))
            fun preview(length: Int, more: Boolean) = LinkTitles.preview(body, length, case.str("type").orEmpty(), page, more)
            val all = assertNotNull(preview(body.size, more = false))
            assertEquals(LinkTitles.Preview(case.str("title").orEmpty(), case.str("picture")), all)
            for (length in 0..body.size) preview(length, more = true)?.let { assertEquals(all, it, "$length of ${body.size} bytes of ${String(body)}") }
        }
    }

    @Test
    fun theRestOfAPageIsLeftOutOnceItCannotChangeAnything() {
        fun isKnown(start: String) = LinkTitles.preview(start.toByteArray(), start.toByteArray().size, "text/html", page, more = true) != null
        val title = "<meta property=og:title content=Title>"
        val picture = "<meta property=og:image content=/a.png>"
        assertTrue(isKnown(title + picture))
        assertTrue(isKnown("<title>Title</title><body>"), "only the head counts")
        for (start in listOf(title, picture, "<title>Title</title>$picture", "<meta name=twitter:title content=Title>$picture", title + "<meta property=og:image content=http://nas/a.png>",
            title + picture.dropLast(1), "<title><body>", "<body>", "<meta property=og:title content=' '>$picture")) assertFalse(isKnown(start), start)
    }

    /** A redirect passes the same check, but nothing is taken off it. */
    @Test
    fun redirectsKeepTheirTracking() {
        val url = "https://example.com/a?utm_source=x"
        assertTrue(LinkTitles.isReadable(url))
        assertEquals("https://example.com/a", LinkTitles.addressToRead(url))
        for (bad in listOf("http://example.com/a", "https://example.com/login", "https://10.0.0.1/", "http\u017F://example.com/", "", "https:", "//example.com", "/a"))
            assertFalse(LinkTitles.isReadable(bad), bad)
        assertTrue(LinkTitles.isReadable("https://example.com/" + "a".repeat(2_028)))
        assertFalse(LinkTitles.isReadable("https://example.com/" + "a".repeat(2_029)))
    }

    /** Android asks for a host in ASCII, and what it makes of other characters can be an address in this network. */
    @Test
    fun hostsThatAreSomethingElseInAscii() {
        for (host in listOf("192.168.0.\uFF11", "192\u3002168\u30020\u30021", "192.168.0.1\u00AD", "127.0.0.\u2460", "router.\uFF4Cocal", "router.l\u00ADocal", "router.lo\u200Dcal",
            "nas.\u24C1an", "router.local\uFE0F", "tail.ts.\uFF4Eet", "a.\u3002b")) assertFalse(LinkTitles.isReadable("https://$host/x"), host)
        for (link in listOf("https://예시.kr/길", "https://bücher.example/a", "https://пример.рф:443/", "https://my_site.example.com./")) assertTrue(LinkTitles.isReadable(link), link)
    }

    /** A title that a page cuts off in the middle of a character ends where it ends all the same. */
    @Test
    fun halfACharacterDoesNotTakeTheEndOfTheTitleWithIt() {
        for ((name, title) in listOf("euc-kr" to "네이버 뉴스", "shift_jis" to "日本語のページ", "gb18030" to "中文网页", "big5" to "中文網頁", "euc-jp" to "日本語のページ")) {
            val text = title.toByteArray(java.nio.charset.Charset.forName(if (name == "euc-kr") "windows-949" else name))
            fun page(text: ByteArray) = "<title>".toByteArray() + text + "</title><p>No title</p>".toByteArray()
            assertEquals(title, LinkTitles.pageTitle(page(text), "text/html; charset=$name"))
            assertEquals(title.dropLast(1) + "\uFFFD", LinkTitles.pageTitle(page(text.copyOf(text.size - 1)), "text/html; charset=$name"), name)
        }
    }

    /** Pages from Hong Kong say Big5 and use characters that only its larger version has. Browsers read them that way. */
    @Test
    fun big5HasTheCharactersOfHongKong() {
        val title = "恒生指數の裏"
        val page = "<title>".toByteArray() + title.toByteArray(java.nio.charset.Charset.forName("Big5-HKSCS")) + "</title>".toByteArray()
        for (name in listOf("big5", "big5-hkscs")) assertEquals(title, LinkTitles.pageTitle(page, "text/html; charset=$name"))
    }

    @Test
    fun aTitleSaysMoreThanItsLink() {
        val link = " https://www.Example.com/a?b=c\n"
        for (empty in listOf("", " ", "https://www.example.com/a?b=c", "example.com/a?b=c/", "http://example.com/", "www.example.com", "example.com", "EXAMPLE.COM"))
            assertFalse(LinkTitles.isUseful(empty, link), empty)
        for (title in listOf("Example", "example.com - Home", "a")) assertTrue(LinkTitles.isUseful(title, link), title)
    }

    @Test
    fun onlyTheStartOfAPageCounts() {
        val late = " ".repeat(LinkTitles.MAX_PAGE_BYTES) + "<title>Late</title>"
        assertEquals("", LinkTitles.pageTitle(late.toByteArray()))
        assertEquals("Early", LinkTitles.pageTitle(("<title>Early</title>" + late).toByteArray()))
    }

    /** Whoever owns a page decides what is in it. */
    @Test
    fun pagesThatAreMeantToHurtAreQuick() {
        val size = LinkTitles.MAX_PAGE_BYTES
        fun page(head: String, repeated: String) = (head + repeated.repeat(size / repeated.length)).toByteArray()
        val pages = listOf(
            page("", "<title>"), page("", "<title"), page("", "<"), page("", "<meta "), page("", "<meta charset"), page("", "<!--"), page("", "<!-->"), page("", "<script>"),
            page("<title>", "\u0301\u0323"), page("<title>", "&#x202E;"), page("<title>", "&"), page("<a ", "a='"), page("<a ", "a "), page("<a ", "="), page("<a ", "/"),
            page("<meta property=og:title content='", "\u0323\u0301"), page("", "</title"), page("", "<svg></svg>"), page("", "<a href=\"<title>"),
        )
        for ((i, body) in pages.withIndex()) {
            val started = System.nanoTime()
            LinkTitles.pageTitle(body, "text/html; charset=" + "utf-8 ".repeat(1000))
            LinkTitles.preview(body, body.size, "text/html", page, more = true)
            val took = (System.nanoTime() - started) / 1_000_000
            assertTrue(took < 1_500, "page $i took $took ms")
        }
    }
}
