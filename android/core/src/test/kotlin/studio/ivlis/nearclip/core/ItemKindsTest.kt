package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.AutoFolderItem
import studio.ivlis.nearclip.core.model.BankAccount
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.TextKinds
import studio.ivlis.nearclip.core.model.newId
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.strings
import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** Every case in spec/kinds.json (PROTOCOL §16.4 to §16.6 and §17.1; spec/kinds.py is the reference), and texts that are meant to hurt. */
class ItemKindsTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.kinds") ?: "../../spec/kinds.json").readText())

    private fun check(section: String, atLeast: Int, out: String = "out", run: (JsonObject) -> JsonElement) {
        val cases = assertNotNull(vectors.arr(section)).objects()
        assertTrue(cases.size >= atLeast)
        assertEquals(emptyList(), cases.mapNotNull { case -> run(case).let { if (it == case[out]) null else "${case.toString().take(300)}: got $it" } })
    }

    private fun strings(items: List<String>) = JsonArray(items.map(::JsonPrimitive))

    /** The cases leave out what a rule on its way always has. */
    private fun rule(obj: JsonObject) = assertNotNull(AutoFolder.clean(JsonObject(mapOf("id" to JsonPrimitive(newId())) + obj)))

    private fun item(obj: JsonObject) = AutoFolder.Item(
        obj.arr("kinds")!!.strings().map { name -> ItemKind.entries.first { it.wire == name } }.toSet(), { obj.arr("texts")!!.strings() }, obj.str("app"), obj.str("src")!!,
    )

    @Test
    fun kinds() = check("kinds", 43) { case -> strings(TextKinds.of(case.str("in")!!).map { it.wire }) }

    @Test
    fun pieces() = check("pieces", 21) { strings(TextKinds.pieces(it.str("in")!!)) }

    @Test
    fun accounts() = check("accounts", 40) { case ->
        JsonArray(BankAccount.find(case.str("in")!!).map {
            JsonObject(mapOf("bank" to it.bank, "number" to it.number, "toss" to it.tossLink, "kakaopay" to it.kakaoPayLink).mapValues { (_, value) -> JsonPrimitive(value) })
        })
    }

    @Test
    fun cleanRules() {
        check("clean", 24) { AutoFolder.clean(it.obj("in")!!)?.toJson() ?: JsonNull }
        check("clean", 24, out = "key") { JsonPrimitive(AutoFolder.clean(it.obj("in")!!)?.key.orEmpty()) }
    }

    @Test
    fun fittingItems() = check("fits", 18) { JsonPrimitive(rule(it.obj("rule")!!).fits(item(it.obj("item")!!))) }

    @Test
    fun theRuleThatNamesMoreCounts() = check("choose", 5) { case ->
        JsonPrimitive(AutoFolder.choose(case.arr("rules")!!.objects().map(::rule), item(case.obj("item")!!))?.id)
    }

    @Test
    fun ofTwoChangesTheLaterOneCounts() {
        val id = newId()
        fun change(ts: Long, folder: String) = AutoFolderItem(ts, AutoFolder(id, folder, 1, words = listOf("a")))
        assertTrue(change(1, "A").wins(null))
        assertTrue(change(2, "A").wins(change(1, "B")))
        assertFalse(change(1, "B").wins(change(2, "A")))
        // UTF-8 puts the emoji behind U+FFFD, the characters of a String would put it before.
        assertTrue(change(1, "😀").wins(change(1, "\uFFFD")))
        assertFalse(change(1, "A").wins(change(1, "A")))
        assertFalse(AutoFolderItem(1, AutoFolder(id)).wins(change(1, "A")), "a deletion of the same moment is the smaller one")
        val sent = change(7, "Work").toJson()
        assertEquals("""{"ts":7,"id":"$id","folder":"Work","at":1,"words":["a"]}""", sent.toString())
        assertEquals(change(7, "Work"), AutoFolderItem.fromJson(sent))
        for (ts in listOf("0", "-1", "9007199254740992", "1.5", "\"7\"", "null")) assertNull(AutoFolderItem.fromJson(Wire.parseObject(sent.toString().replace("\"ts\":7", "\"ts\":$ts"))), ts)
    }

    /** Any device of the group can send such a text or such a rule. */
    @Test
    fun whatIsMeantToHurtIsQuick() {
        val texts = listOf("\"a\t", "\"\"", "\"\t\"", "\"\"\"\t", "\"\n\"\"", "a\n", "\t").map { it.repeat(4_000_000 / it.length) } + listOf(" ".repeat(4_000_000) + "010-1234-5678", "rgb(" + " ".repeat(4_000_000))
        for (text in texts) {
            val started = System.nanoTime()
            TextKinds.pieces(text)
            TextKinds.of(text)
            BankAccount.find(text)
            assertTrue((System.nanoTime() - started) / 1_000_000 < 2_000, "${text.take(8)} took ${(System.nanoTime() - started) / 1_000_000} ms")
        }
        val started = System.nanoTime()
        val hostile = AutoFolder.clean(Wire.parseObject("""{"id":"${newId()}","folder":"x","words":[${List(500_000) { "\"\"" }.joinToString(",")},"${"a\u0301".repeat(500_000)}"]}"""))
        assertEquals(listOf("á".repeat(60)), assertNotNull(hostile).words)
        assertTrue((System.nanoTime() - started) / 1_000_000 < 3_000)
    }
}
