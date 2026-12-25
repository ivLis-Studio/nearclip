package studio.ivlis.nearclip.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.RuleItem
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.RuleTimes
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.int
import studio.ivlis.nearclip.core.proto.long
import studio.ivlis.nearclip.core.proto.obj
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** Every case in spec/group-rules.json (PROTOCOL §14.2, §14.5, §14.6; spec/group_rules.py is the reference), and input meant to hurt. */
class GroupRulesTest {
    private val vectors = Wire.parseObject(File(System.getProperty("nearclip.groupRules") ?: "../../spec/group-rules.json").readText())

    private fun check(section: String, atLeast: Int, out: String = "out", run: (JsonObject) -> JsonElement) {
        val cases = assertNotNull(vectors.arr(section)).objects()
        assertTrue(cases.size >= atLeast)
        assertEquals(emptyList(), cases.mapNotNull { case -> run(case).let { if (it == case[out]) null else "${case.toString().take(200)}: got $it" } })
    }

    private fun JsonObject.input() = assertNotNull(str("in"))

    private fun allows(case: JsonObject, slack: Int): JsonElement = JsonPrimitive(
        GroupRules.allows(
            assertNotNull(GroupRules.cleanRule(assertNotNull(case.obj("rule")))), RuleKind.entries.first { it.wire == case.str("kind") },
            assertNotNull(case.int("weekday")), assertNotNull(case.int("minute")), slack,
        ),
    )

    @Test
    fun folderNames() = check("folderNames", 18) { JsonPrimitive(GroupRules.folderName(it.input())) }

    @Test
    fun links() = check("links", 18) { JsonPrimitive(GroupRules.isLink(it.input())) }

    @Test
    fun cleanRules() = check("clean", 15) { GroupRules.cleanRule(assertNotNull(it.obj("in")))?.toJson() ?: JsonNull }

    @Test
    fun ruleKeys() = check("keys", 7, out = "key") { JsonPrimitive(GroupRules.key(assertNotNull(GroupRules.cleanRule(assertNotNull(it.obj("rule")))))) }

    @Test
    fun allowed() {
        check("allows", 22) { allows(it, slack = 0) }
        check("allows", 22, out = "slack2") { allows(it, slack = 2) }
    }

    @Test
    fun receptions() = check("reception", 14) {
        JsonPrimitive(GroupRules.reception(assertNotNull(it.long("size")), it.bool("metered") == true, it.long("wifi"), it.long("mobile")).wire)
    }

    @Test
    fun versions() = check("older", 11) { JsonPrimitive(GroupRules.isOlder(it.str("app"), assertNotNull(it.str("than")))) }

    @Test
    fun namesAreCutWithoutHalvesOfCharacters() {
        assertEquals("😀".repeat(40), GroupRules.folderName("😀".repeat(41)))
        assertEquals("a b", GroupRules.oneLine("a  \u200B \uD800b\uDC00", 40), "halves of a character are none")
        assertEquals("a", GroupRules.oneLine("a b", 2), "no space at the end")
        assertEquals("Hello", GroupRules.oneLine("\n".repeat(100_000) + "Hello", 200))
        assertNull(vectors.arr("folderNames")?.objects()?.firstOrNull { GroupRules.folderName(it.input()).let { n -> GroupRules.folderName(n) != n } }, "cleaning twice")
    }

    /** NFC sorts a run of combining marks, which takes quadratic time in the length of the run. */
    @Test
    fun namesThatAreMeantToHurtAreCutFirst() {
        val started = System.nanoTime()
        repeat(50) { GroupRules.folderName("a" + "\u0301".repeat(200_000) + "\u0323".repeat(200_000)) }
        GroupRules.isLink("https://" + "a".repeat(4_000_000))
        GroupRules.isLink(" ".repeat(4_000_000) + "https://a")
        assertTrue((System.nanoTime() - started) / 1_000_000 < 3_000, "took ${(System.nanoTime() - started) / 1_000_000} ms")
    }

    @Test
    fun namesCompareInUtf8Order() {
        val names = listOf("", "A", "Z", "a", "aa", "b", "é", "가", "\uE000", "\uFFFD", "😀", "😀a")
        for ((i, a) in names.withIndex()) for ((j, b) in names.withIndex()) assertEquals(i > j, GroupRules.isGreater(a, b), "$a > $b")
        assertTrue("\uE000" > "😀", "the order of a String is another one")
    }

    @Test
    fun rulesSurviveTheWayThereAndBack() {
        val rule = DeviceRule(setOf(RuleKind.CODE, RuleKind.TEXT), RuleTimes(setOf(5, 1), 540, 1080))
        val item = RuleItem("11111111-2222-4333-8444-555555555555", 7, rule)
        assertEquals("""{"device":"${item.device}","ts":7,"kinds":["text","code"],"when":{"days":[1,5],"from":540,"to":1080}}""", item.toJson().toString())
        assertEquals(item, RuleItem.fromJson(item.toJson()))
        assertTrue(DeviceRule().isEmpty)
        assertFalse(DeviceRule(kinds = emptySet()).isEmpty)
        for (bad in listOf("""{"ts":7}""", """{"device":"x","ts":7}""", """{"device":"${item.device}"}""", """{"device":"${item.device}","ts":0}""",
            """{"device":"${item.device}","ts":9223372036854775807}""", """{"device":"${item.device}","ts":1e300}""", """{"device":"${item.device}","ts":"7"}""",
            """{"device":"${item.device}","ts":7,"when":{"days":[8],"from":0,"to":1}}""")) assertNull(RuleItem.fromJson(Wire.parseObject(bad)), bad)
    }
}
