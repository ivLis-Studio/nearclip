package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import studio.ivlis.nearclip.core.model.ContentKey
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.core.model.SearchQuery
import studio.ivlis.nearclip.core.model.composed
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import java.io.File
import java.text.Normalizer
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertSame
import kotlin.test.assertTrue

/** Every case in spec/search.json (PROTOCOL §15.2, §15.4; spec/search.py is the reference), and texts that are long or meant to hurt. */
class SearchTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.search") ?: "../../spec/search.json").readText())

    private fun check(section: String, atLeast: Int, run: (JsonObject) -> JsonElement) {
        val cases = assertNotNull(vectors.arr(section)).objects()
        assertTrue(cases.size >= atLeast)
        assertEquals(emptyList(), cases.mapNotNull { case -> run(case).let { if (it == case["out"]) null else "$case: got $it" } })
    }

    private fun JsonObject.list(name: String) = assertNotNull(arr(name)).strings()

    @Test
    fun words() = check("find", 96) { JsonPrimitive(Search.find(assertNotNull(it.str("word")), assertNotNull(it.str("text")))) }

    @Test
    fun ranks() = check("rank", 33) { JsonPrimitive(Search.rank(assertNotNull(it.str("query")), it.list("keywords"), it.list("fields"))) }

    @Test
    fun keywords() = check("keywords", 17) { JsonArray(Search.cleanKeywords(it.list("in")).map(::JsonPrimitive)) }

    @Test
    fun cleaningTwiceChangesNothing() {
        for (case in assertNotNull(vectors.arr("keywords")).objects()) Search.cleanKeywords(case.list("in")).let { assertEquals(it, Search.cleanKeywords(it)) }
        assertEquals(listOf("😀".repeat(20)), Search.cleanKeywords(listOf("😀".repeat(21), "\uD83D")), "no halves of characters")
    }

    @Test
    fun lettersCompareWithoutTheirSize() {
        assertEquals("𐐀x", Search.find("𐐨X", "a𐐀x"), "capitals outside the basic plane")
        assertEquals("İ", Search.find("İ", "aİ"))
        assertNull(Search.find("i", "İ"), "its small letter is two characters, so it stays as it is")
        assertEquals("Я", Search.find("я", "Я"))
    }

    @Test
    fun aSearchKnowsWhatItFound() {
        val query = SearchQuery("  #계ㅈ\u3000서류 계ㅈ ")
        assertTrue(query.finds("내 계좌") && query.finds("서류"))
        assertFalse(query.finds("통장"))
        fun first(text: String) = query.firstIn(text)?.let(text::substring)
        assertEquals("#계좌", first("필요한 서류: 계좌 사본 #계좌"), "the first word of the search, and the # is part of it in a text")
        assertEquals("서류", first("필요한 서류: 계좌 사본"))
        assertEquals("계좌", first("계좌 사본"))
        assertNull(query.firstIn("nothing"))
        assertTrue(SearchQuery(" \u3000\n").isEmpty)
        assertNull(SearchQuery("").rank(listOf("a"), listOf("a")))
        // Some keyboards type the wide forms.
        assertEquals(2, SearchQuery("＃계좌 １１０").rank(listOf("계좌"), listOf("110-000")))
    }

    @Test
    fun aTextIsOnlyCopiedWhenItHasTo() {
        val text = "계좌 ＡＢ Ünï"
        assertSame(text, text.composed())
        val apart = Normalizer.normalize(text, Normalizer.Form.NFD)
        assertEquals(text, apart.composed())
        assertEquals("계좌", Search.find("계ㅈ", apart))
    }

    /** Only the parts of a text that can need it are looked at. What comes out is what NFC says about all of it. */
    @Test
    fun composedIsNfc() {
        val letters = listOf(
            "a", "e", " ", "\n", "가", "각", "계", "字", "か", "は", "。", "“", "\u0301", "\u0323", "\u0308", "\u1100", "\u1161", "\u11A8", "\u3099", "\u309A", "\u212B", "\u2126", "\u2329", "\uF900",
            "é", "ệ", "e\u0301", "и", "\u0306", "й", "😀", "\uD834\uDD5E", "\uD834\uDD65", "\uD83D", "\uDE00", "ا", "\u0653", "ก", "\u0E33", "\u2ADC", "㎡", "Ａ",
        )
        val random = Random(15)
        repeat(100_000) {
            val text = List(random.nextInt(9)) { letters[random.nextInt(letters.size)] }.joinToString("")
            val want = Normalizer.normalize(text, Normalizer.Form.NFC)
            assertEquals(want, text.composed(), text.map { it.code.toString(16) }.toString())
            if (text == want) assertSame(text, text.composed())
        }
    }

    private fun took(what: String, most: Long, run: () -> Unit) {
        val started = System.nanoTime()
        run()
        val ms = (System.nanoTime() - started) / 1_000_000
        assertTrue(ms < most, "$what took $ms ms")
    }

    @Test
    fun longTextsAreQuick() {
        val korean = "국민은행 계좌번호를 확인하고 감사 인사를 보냈다. ".repeat(60_000)
        val english = "The quick brown fox jumps over the lazy dog. ".repeat(90_000)
        for (text in listOf(korean, english)) for (word in listOf("zebra", "얼룩말", "ㅋ", "ㄳㅋ", "퀵", "ㄱㅁㅇㅎㅋ", "x".repeat(5_000))) {
            Search.find(word, text)
            took("$word in ${text.length} characters", 1_000) { assertNull(Search.find(word, text)) }
        }
    }

    /** Putting marks in order takes quadratic time in the length of their run. Any device of the group can send one. */
    @Test
    fun textsThatAreMeantToHurtAreQuick() {
        val marks = listOf("\u0301\u0323".repeat(700_000), "\uD834\uDD65\uD834\uDD6D".repeat(300_000), "a" + "\u0323\u0301".repeat(50) + "\u0301", "\u1100\u1161".repeat(600_000))
        for ((i, text) in marks.withIndex()) took("text $i", 1_500) {
            Search.find("needle", "e\u0301$text")
            ContentKey.text("e\u0301$text")
        }
        val query = "가 ".repeat(300_000)
        took("a long search", 1_500) { SearchQuery(query).rank(listOf("나"), listOf("다".repeat(100_000))) }
        took("many keywords", 1_500) { Search.cleanKeywords(List(1_000_000) { "" } + "a\u0301".repeat(500_000)) }
    }
}
