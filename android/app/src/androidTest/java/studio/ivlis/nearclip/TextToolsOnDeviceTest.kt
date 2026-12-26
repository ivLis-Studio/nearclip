package studio.ivlis.nearclip

import android.provider.CalendarContract
import android.util.Base64
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.model.BankAccount
import studio.ivlis.nearclip.core.model.ImageLocation
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.ui.Actions
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.util.TimeZone

/**
 * The cases of spec/ (PROTOCOL §13.5, §13.7, §17.1) on a device: Android's regular expressions are not the JVM's, which the unit tests in
 * core run on. They fold case for all of Unicode and give up on a text that takes too much backtracking.
 */
@RunWith(AndroidJUnit4::class)
class TextToolsOnDeviceTest {
    private fun spec(name: String) =
        JSONObject(InstrumentationRegistry.getInstrumentation().context.assets.open(name).bufferedReader().use { it.readText() })

    private fun JSONArray.objects() = List(length()) { getJSONObject(it) }
    private fun JSONObject.text(name: String) = if (isNull(name)) null else getString(name)

    @Test
    fun textToolsGiveTheReferencesResults() {
        val spec = spec("text-tools.json")
        for (case in spec.getJSONArray("links").objects()) assertEquals(case.getString("in"), case.text("out"), TextTools.cleanLink(case.getString("in")))
        for (case in spec.getJSONArray("colors").objects()) {
            val want = if (case.isNull("out")) null else case.getJSONObject("out").let { listOf(it.getString("hex"), it.getString("rgb"), it.getString("hsl")) }
            assertEquals(case.getString("in"), want, TextTools.color(case.getString("in"))?.let { listOf(it.hex, it.rgb, it.hsl) })
        }
        val fills = spec.getJSONObject("placeholders")
        val values = fills.getJSONObject("values").let { o -> o.keys().asSequence().associateWith { o.getString(it) } }
        for (case in fills.getJSONArray("cases").objects()) assertEquals(case.getString("out"), TextTools.fill(case.getString("in"), values))
        val actions = spec.getJSONObject("actions")
        val today = LocalDate.parse(actions.getString("today"))
        for (case in actions.getJSONArray("cases").objects()) {
            val want = case.getJSONArray("out").objects().map { it.getString("kind") to it.getString("value") }
            assertEquals(case.getString("in"), want, TextTools.actions(case.getString("in"), today).map { it.kind.wire to it.value })
        }
        assertEquals(emptyList<Any>(), TextTools.actions("ſep 5, 5 ſep, auguſt 5", today))
    }

    @Test
    fun accountsAreTheOnesOfTheReference() {
        for (case in spec("kinds.json").getJSONArray("accounts").objects()) {
            val want = case.getJSONArray("out").objects().map { listOf(it.getString("bank"), it.getString("number"), it.getString("toss"), it.getString("kakaopay")) }
            assertEquals(case.getString("in"), want, BankAccount.find(case.getString("in")).map { listOf(it.bank, it.number, it.tossLink, it.kakaoPayLink) })
        }
    }

    /** A clip from another device must not freeze or crash the app that looks at it. */
    @Test
    fun hostileTextsAreHandledQuickly() {
        val spaces = " ".repeat(200_000)
        val all = listOf(
            "rgb($spaces", "rgb($spaces)", "rgb(1,2,3$spaces", "hsl(" + "(".repeat(200_000), "https://a?" + "&".repeat(200_000), "https://" + "a".repeat(200_000),
        )
        val short = listOf(
            "a@a" + ".a".repeat(4_900), "a@".repeat(4_900), "가시 ".repeat(1_400), "가시" + " ".repeat(9_000), "(".repeat(9_900), "+1" + " ".repeat(9_900),
            "010".repeat(3_300), "https://".repeat(1_200), "https://a" + ")".repeat(9_900), "2026-12-31 ".repeat(900), "jan ".repeat(2_400), "12월".repeat(2_400),
            "1".repeat(9_900), "a.".repeat(4_900) + "@",
        )
        val today = LocalDate.of(2026, 12, 24)
        // The patterns are made with the first text, and on a busy emulator that takes a while.
        TextTools.actions("Friday", today)
        for (text in all + short) {
            val started = System.nanoTime()
            TextTools.color(text)
            TextTools.cleanLink(text)
            TextTools.hasPlaceholder(text)
            TextTools.actions(text, today)
            val ms = (System.nanoTime() - started) / 1_000_000
            assertTrue(text.take(12) + " took $ms ms", ms < 1_000)
        }
    }

    @Test
    fun imagesLoseTheirLocation() {
        for (case in spec("image-location-vectors.json").getJSONArray("cases").objects()) {
            assertArrayEquals(case.optString("name"), Base64.decode(case.getString("out"), Base64.DEFAULT), ImageLocation.remove(Base64.decode(case.getString("in"), Base64.DEFAULT)))
        }
    }

    /** "Add to calendar" (DESIGN §8.1), wherever the phone is. */
    @Test
    fun eventsAreOnTheRightDay() {
        val before = TimeZone.getDefault()
        try {
            for (name in listOf("Asia/Seoul", "America/Los_Angeles", "Pacific/Kiritimati", "Pacific/Pago_Pago", "UTC")) {
                TimeZone.setDefault(TimeZone.getTimeZone(name))
                val zone = ZoneId.systemDefault()
                val allDay = Actions.newEvent("2027-01-15", "\n  Team lunch\nOffice")
                assertEquals("Team lunch", allDay.getStringExtra(CalendarContract.Events.TITLE))
                assertTrue(allDay.getBooleanExtra(CalendarContract.EXTRA_EVENT_ALL_DAY, false))
                for (extra in listOf(CalendarContract.EXTRA_EVENT_BEGIN_TIME, CalendarContract.EXTRA_EVENT_END_TIME)) {
                    val at = Instant.ofEpochMilli(allDay.getLongExtra(extra, 0))
                    assertEquals(name, LocalDate.of(2027, 1, 15), at.atZone(zone).toLocalDate())
                    assertEquals(name, LocalDate.of(2027, 1, 15), at.atZone(ZoneOffset.UTC).toLocalDate())
                }
                val dinner = Actions.newEvent("2026-12-31T19:30", "Dinner")
                val begin = dinner.getLongExtra(CalendarContract.EXTRA_EVENT_BEGIN_TIME, 0)
                assertEquals(name, LocalDateTime.of(2026, 12, 31, 19, 30), Instant.ofEpochMilli(begin).atZone(zone).toLocalDateTime())
                assertEquals(60 * 60_000L, dinner.getLongExtra(CalendarContract.EXTRA_EVENT_END_TIME, 0) - begin)
                assertEquals(false, dinner.getBooleanExtra(CalendarContract.EXTRA_EVENT_ALL_DAY, true))
            }
        } finally {
            TimeZone.setDefault(before)
        }
    }
}
