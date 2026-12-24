package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import java.time.LocalDate
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** Every case in spec/text-tools.json (PROTOCOL §13.7; spec/text_tools.py is the reference), and texts meant to hurt. */
class TextToolsTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.textTools") ?: "../../spec/text-tools.json").readText())

    private fun check(cases: JsonArray?, atLeast: Int, tool: (String) -> JsonElement) {
        val list = assertNotNull(cases).objects()
        assertTrue(list.size >= atLeast)
        assertEquals(emptyList(), list.mapNotNull { case ->
            val text = assertNotNull(case.str("in"))
            val got = tool(text)
            if (got == case["out"]) null else "$text: want ${case["out"]}, got $got"
        })
    }

    @Test
    fun links() = check(vectors.arr("links"), 24) { TextTools.cleanLink(it)?.let(::JsonPrimitive) ?: JsonNull }

    @Test
    fun colors() = check(vectors.arr("colors"), 28) { text ->
        TextTools.color(text)?.let { c -> buildJsonObject { put("hex", c.hex); put("rgb", c.rgb); put("hsl", c.hsl) } } ?: JsonNull
    }

    @Test
    fun placeholders() {
        val section = assertNotNull(vectors.obj("placeholders"))
        val values = assertNotNull(section.obj("values")).mapValues { it.value.jsonPrimitive.content }
        check(section.arr("cases"), 8) { JsonPrimitive(TextTools.fill(it, values)) }
        for (case in assertNotNull(section.arr("cases")).objects()) {
            assertEquals(case.str("in") != case.str("out"), TextTools.hasPlaceholder(assertNotNull(case.str("in"))), case.str("in"))
        }
        assertEquals(listOf(0..5, 16..26), TextTools.placeholders("{date} {{time}} {clipboard} {x}"))
    }

    @Test
    fun actions() {
        val section = assertNotNull(vectors.obj("actions"))
        val today = LocalDate.parse(section.str("today"))
        check(section.arr("cases"), 37) { text ->
            JsonArray(TextTools.actions(text, today).map { a -> buildJsonObject { put("kind", a.kind.wire); put("value", a.value) } })
        }
    }

    @Test
    fun actionsStayWithinTheirLimits() {
        val today = LocalDate.of(2027, 1, 31)
        assertEquals(5, TextTools.actions((1..9).joinToString(" ") { "https://example.com/$it" }, today).size)
        assertEquals(emptyList(), TextTools.actions("010-1234-5678" + " ".repeat(10_000), today))
        assertEquals(emptyList(), TextTools.actions("Feb 29", today), "2027 has no such day")
        assertEquals(listOf(TextAction(TextAction.Kind.DATE, "2028-02-29")), TextTools.actions("2028-02-29", today))
        assertEquals(emptyList(), TextTools.actions("ſep 5, 5 ſep, auguſt 5", today), "case folding would take a long s for an s")
        assertEquals(listOf(TextAction(TextAction.Kind.DATE, "2027-09-01T15:00")), TextTools.actions("1ST SEPTEMBER 2027, 3:00 pm", today))
    }

    /** A clip from another device must not freeze or crash the app that looks at it. */
    @Test
    fun hostileTextsAreHandledQuickly() {
        val today = LocalDate.of(2026, 12, 24)
        val spaces = " ".repeat(200_000)
        val texts = listOf(
            "rgb($spaces", "rgb($spaces)", "rgb(1,2,3$spaces", "hsl(" + "(".repeat(200_000), "https://a?" + "&".repeat(200_000), "https://" + "a".repeat(200_000),
        )
        val actions = listOf(
            "a@a" + ".a".repeat(4_900), "a@".repeat(4_900), "가시 ".repeat(1_400), "가시" + " ".repeat(9_000), "(".repeat(9_900), "+1" + " ".repeat(9_900),
            "010".repeat(3_300), "https://".repeat(1_200), "https://a" + ")".repeat(9_900), "2026-12-31 ".repeat(900), "jan ".repeat(2_400), "12월".repeat(2_400),
            "1".repeat(9_900), "a.".repeat(4_900) + "@",
        )
        val started = System.nanoTime()
        for (t in texts) {
            TextTools.color(t)
            TextTools.cleanLink(t)
            TextTools.hasPlaceholder(t)
        }
        for (t in actions) TextTools.actions(t, today)
        val ms = (System.nanoTime() - started) / 1_000_000
        assertTrue(ms < 3_000, "took $ms ms")
        assertNotNull(TextTools.color("rgb(" + spaces + "1 2 3)"))
    }

    @Test
    fun whitespaceIsTheReferences() {
        assertNull(TextTools.cleanLink("https://example.com/a\u00A0b?utm_source=x"))
        assertNull(TextTools.cleanLink("https://example.com/a\u3000?utm_source=x"))
        assertEquals("#010203", TextTools.color("rgb(1\u00A02\u30003)")?.hex)
        assertFalse(TextTools.hasPlaceholder("{ date }"))
    }
}
