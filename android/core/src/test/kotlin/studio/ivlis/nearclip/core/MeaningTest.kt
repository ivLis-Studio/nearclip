package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.Meaning
import studio.ivlis.nearclip.core.model.SearchQuery
import studio.ivlis.nearclip.core.model.SearchTerm
import studio.ivlis.nearclip.core.model.composed
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import java.io.File
import java.time.LocalDate
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** Every case in spec/meaning.json (PROTOCOL §16.7; spec/meaning.py is the reference). It has every word of the lists. */
class MeaningTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.meaning") ?: "../../spec/meaning.json").readText())
    private val today = LocalDate.parse(vectors.str("today"))

    private fun check(section: String, atLeast: Int, run: (JsonObject) -> JsonElement) {
        val cases = assertNotNull(vectors.arr(section)).objects()
        assertTrue(cases.size >= atLeast)
        assertEquals(emptyList(), cases.mapNotNull { case -> run(case).let { if (it == case["out"]) null else "$case: got $it" } })
    }

    private fun term(t: SearchTerm) = buildJsonObject {
        put("words", JsonArray(t.words.map(::JsonPrimitive)))
        t.kind?.let { put("kind", it.wire) }
        t.days?.let { put("from", it.start.toString()); put("to", it.endInclusive.toString()) }
    }

    @Test
    fun theListsAreComplete() {
        assertEquals(vectors.obj("words")!!.mapValues { (_, words) -> (words as JsonArray).strings() }, Meaning.WORDS.entries.associate { (kind, words) -> kind.wire to words.split(", ") })
        val days = vectors.arr("days")!!.objects()
        assertEquals(days.map { it.str("word") }, Meaning.DAYS.values.flatMap { it.split(", ") })
        for (day in days) {
            val term = Meaning.terms(day.str("word")!!.split(" "), today, 1).single()
            assertEquals<Any?>(day.str("from") to day.str("to"), term.days?.let { it.start.toString() to it.endInclusive.toString() }, day.str("word"))
        }
    }

    @Test
    fun terms() = check("terms", 62) { case ->
        val words = case.str("query")!!.split(" ").filter { it.isNotEmpty() }
        JsonArray(Meaning.terms(words, LocalDate.parse(case.str("today")), case.int("first")!!).map(::term))
    }

    @Test
    fun ranks() = check("rank", 28) { case ->
        val item = case.obj("item")!!
        fun list(name: String) = item.arr(name)!!.strings()
        JsonPrimitive(SearchQuery(case.str("query")!!, today, 1).rank(list("keywords").map { it.composed() }, list("fields").map { it.composed() },
            { list("kinds").map { name -> ItemKind.entries.first { it.wire == name } }.toSet() }, { LocalDate.parse(item.str("day")) }))
    }

    @Test
    fun whatTheWordsMeanIsOnlyAskedForWhenItMatters() {
        val query = SearchQuery("어제 010", today, 1)
        assertEquals(2, query.rank(emptyList(), listOf("어제 010-1234"), { error("kinds") }, { error("day") }))
        assertEquals(null, query.rank(emptyList(), listOf("어제"), { error("kinds") }, { error("day") }))
        assertEquals(3, query.rank(emptyList(), listOf("010-1234"), { error("kinds") }, { today.minusDays(1) }))
        assertEquals(null, SearchQuery("어제").rank(emptyList(), listOf("010"), day = { today.minusDays(1) }), "without a day it is a word like any other")
    }

    @Test
    fun aLongSearchIsQuick() {
        // The time of this thread, because the machine can be busy with something else.
        val clock = java.lang.management.ManagementFactory.getThreadMXBean()
        val started = clock.currentThreadCpuTime
        SearchQuery("가 ".repeat(300_000), today, 1).rank(listOf("나"), listOf("다"))
        SearchQuery("1월 ".repeat(50_000), today, 1).rank(listOf("나"), listOf("다"), day = { today })
        val took = (clock.currentThreadCpuTime - started) / 1_000_000
        assertTrue(took < 3_000, "took $took ms")
    }
}
