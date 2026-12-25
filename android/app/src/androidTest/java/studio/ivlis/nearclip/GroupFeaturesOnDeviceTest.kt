package studio.ivlis.nearclip

import android.content.res.Configuration
import android.util.Base64
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.Backup
import studio.ivlis.nearclip.core.engine.BackupException
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.LinkTitles
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.RuleTimes
import studio.ivlis.nearclip.core.model.Search
import studio.ivlis.nearclip.ui.devices.Rules
import java.nio.file.Files
import java.util.Locale

/**
 * The cases of spec/ for PROTOCOL §14 and §15 on a device, which brings its own Unicode tables, regular expressions, character sets and
 * cryptography. A backup from a phone has to open on a computer.
 */
@RunWith(AndroidJUnit4::class)
class GroupFeaturesOnDeviceTest {
    private fun spec(name: String) =
        Json.parseToJsonElement(InstrumentationRegistry.getInstrumentation().context.assets.open(name).bufferedReader().use { it.readText() }).jsonObject

    private fun JsonObject.objects(name: String) = getValue(name).jsonArray.map { it.jsonObject }
    private fun JsonObject.cases(name: String) = objects(name).also { assertTrue(name, it.isNotEmpty()) }
    private fun JsonObject.text(name: String) = get(name)?.jsonPrimitive?.contentOrNull
    private fun JsonObject.texts(name: String) = getValue(name).jsonArray.map { it.jsonPrimitive.content }
    private fun JsonObject.number(name: String) = getValue(name).jsonPrimitive.intOrNull!!

    @Test
    fun namesLinksAndRulesAreTheReferences() {
        val spec = spec("group-rules.json")
        for (case in spec.cases("folderNames")) assertEquals(case.toString(), case.text("out"), GroupRules.folderName(case.text("in")!!))
        for (case in spec.cases("links")) assertEquals(case.toString(), case["out"], JsonPrimitive(GroupRules.isLink(case.text("in")!!)))
        for (case in spec.cases("clean")) assertEquals(case.toString(), case["out"], GroupRules.cleanRule(case.getValue("in").jsonObject)?.toJson() ?: JsonNull)
        for (case in spec.cases("allows")) {
            val rule = GroupRules.cleanRule(case.getValue("rule").jsonObject)!!
            val kind = RuleKind.entries.first { it.wire == case.text("kind") }
            assertEquals(case.toString(), case["out"], JsonPrimitive(GroupRules.allows(rule, kind, case.number("weekday"), case.number("minute"))))
        }
    }

    /** What stands under a device in the list (DESIGN §9.12). */
    @Test
    fun rulesReadAsOneLine() {
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        fun line(language: String, rule: DeviceRule, platform: String = Platform.MAC): String? {
            val context = app.createConfigurationContext(Configuration(app.resources.configuration).apply { setLocale(Locale.forLanguageTag(language)) })
            val hours = rule.times?.let { (Rules.time(context, it.from) + "–" + Rules.time(context, it.to)).replace(' ', '\u00A0') }
            return Rules.summary(context, rule, platform)?.let { if (hours == null) it else it.replace(hours, "<hours>") }
        }
        val work = RuleTimes(setOf(1, 2, 3, 4, 5), 540, 1080)
        assertEquals("Links · Weekdays <hours>", line("en-US", DeviceRule(setOf(RuleKind.LINK), work)))
        assertEquals("Mon, Wed <hours>", line("en-US", DeviceRule(times = work.copy(days = setOf(3, 1)))))
        assertEquals("Text, Links · Weekends", line("en-US", DeviceRule(setOf(RuleKind.LINK, RuleKind.TEXT), RuleTimes(setOf(6, 7), 600, 600))))
        assertEquals("텍스트, 링크 · 월, 수 <hours>", line("ko-KR", DeviceRule(setOf(RuleKind.TEXT, RuleKind.LINK), work.copy(days = setOf(1, 3)))))
        assertEquals("テキスト、リンク · 月、水 <hours>", line("ja-JP", DeviceRule(setOf(RuleKind.TEXT, RuleKind.LINK), work.copy(days = setOf(1, 3)))))
        assertEquals("Mo, Mi <hours>", line("de-DE", DeviceRule(times = work.copy(days = setOf(1, 3)))))
        assertEquals("Nothing", line("en-US", DeviceRule(emptySet(), work)))
        assertNull("a phone has no switch for copied files", line("en-US", DeviceRule(RuleKind.entries.toSet() - RuleKind.FILE), Platform.IOS))
        assertNull(line("en-US", DeviceRule()))
    }

    @Test
    fun titlesAndPicturesOfPagesAreTheReferences() {
        val spec = spec("link-titles.json")
        val page = spec.text("page")!!
        for (case in spec.cases("links")) assertEquals(case.toString(), case.text("open"), LinkTitles.addressToRead(case.text("in")!!))
        for (case in spec.cases("pages")) {
            val body = Base64.decode(case.text("body"), Base64.DEFAULT)
            assertEquals(case.toString(), case.text("title"), LinkTitles.pageTitle(body, case.text("type").orEmpty()))
            assertEquals(case.toString(), case.text("picture"), LinkTitles.pagePicture(body, case.text("type").orEmpty(), page))
        }
        for (case in spec.cases("pictures")) assertEquals(case.toString(), case.text("out"), LinkTitles.pictureAddress(case.text("in")!!, page))
        for (case in spec.cases("addresses")) assertEquals(case.toString(), case.text("out"), LinkTitles.legible(case.text("in")!!))
    }

    @Test
    fun theSearchFindsWhatTheReferenceFinds() {
        val spec = spec("search.json")
        for (case in spec.cases("find")) assertEquals(case.toString(), case.text("out"), Search.find(case.text("word")!!, case.text("text")!!))
        for (case in spec.cases("rank")) assertEquals(case.toString(), case["out"], JsonPrimitive(Search.rank(case.text("query")!!, case.texts("keywords"), case.texts("fields"))))
        for (case in spec.cases("keywords")) assertEquals(case.toString(), case.texts("out"), Search.cleanKeywords(case.texts("in")))
    }

    @Test
    fun backupsOfTheReferenceOpen() {
        val dir = Files.createTempDirectory(InstrumentationRegistry.getInstrumentation().targetContext.cacheDir.toPath(), "backup-vectors").toFile()
        try {
            for ((n, case) in spec("backup-vectors.json").cases("cases").withIndex()) {
                val name = case.text("name")!!
                val bytes = Base64.decode(case.text("file"), Base64.DEFAULT)
                val out = case.getValue("out").jsonObject
                val backup = try { Backup.read(case.text("password")!!) { bytes.inputStream() } } catch (e: BackupException) {
                    assertEquals(name, out.text("error"), e.error.wire)
                    continue
                }
                assertEquals(name, null, out.text("error"))
                val clips = out.objects("clips")
                val engine = testEngine(dir.resolve("$n"), "Phone")
                assertEquals(name, clips.size, engine.restoreBackup(backup).added)
                val history = engine.snapshot().history.associateBy { it.id }
                for (entry in clips) {
                    val clip = entry.getValue("clip").jsonObject
                    val restored = history.getValue(clip.text("id")!!)
                    assertEquals(name, clip.text("text"), restored.text)
                    entry.text("blob")?.let { assertArrayEquals(name, Base64.decode(it, Base64.DEFAULT), engine.blobFile(restored).readBytes()) }
                }
                engine.shutdown()
            }
        } finally {
            dir.deleteRecursively()
        }
    }
}
