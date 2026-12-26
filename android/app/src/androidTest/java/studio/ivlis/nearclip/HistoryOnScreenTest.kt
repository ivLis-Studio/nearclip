package studio.ivlis.nearclip

import android.util.Log
import android.view.Choreographer
import android.view.KeyEvent
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import java.time.LocalDate
import java.time.ZoneId
import kotlin.math.abs

/** Kinds and days (DESIGN §11.5), what was copied around an item and the way back (§11.7), and a history at its limits (§11.2). */
@RunWith(AndroidJUnit4::class)
class HistoryOnScreenTest : OnScreen() {
    private val stamp = System.nanoTime().toString()
    private val now = System.currentTimeMillis()
    private val yesterday = LocalDate.now().minusDays(1).atTime(12, 0).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()

    /** [items] older ones, a phone number of yesterday noon in the middle of them. */
    private fun fill(items: Int) = filled(
        listOf(Filling(now - 1_000, "010-1234-5678, today $stamp"), Filling(yesterday, "010-9876-5432, the driver $stamp")) +
            List(items) { i -> Filling(yesterday + (items / 2 - i) * 1_000L - 500, "Number $i of $stamp") },
    )

    @Test
    fun kindsAndDaysNarrowTheHistory() {
        fill(6)
        open {
            type(stamp)
            waitUntil("not everything shows") { row("Number 0 of") != null && row("today $stamp") != null }
            tap(text(R.string.filter_button))
            tap(text(R.string.kind_phone))
            waitUntil("texts show, too") { row("Number 0 of") == null && row("today $stamp") != null && row("the driver") != null }
            tap(text(R.string.filter_button))
            waitUntil("the menu does not open") { shows(text(R.string.filter_any_kind)) }
            scrollTo(text(R.string.yesterday))
            tap(text(R.string.yesterday))
            waitUntil("today shows, too") { row("today $stamp") == null && row("the driver") != null }
            for (chip in listOf(R.string.kind_phone, R.string.yesterday)) tap(text(R.string.filter_remove, text(chip)))
            waitUntil("the filters stay") { row("Number 0 of") != null }
            // The same in words, in whatever language.
            type("어제 전화번호 $stamp")
            waitUntil("the search does not understand") { row("today $stamp") == null && row("Number 0 of") == null && row("the driver") != null }
            type("phone today $stamp")
            waitUntil("the search does not understand") { row("today $stamp") != null && row("the driver") == null }
        }
    }

    @Test
    fun aroundAnItemAndBack() {
        fill(300)
        val here = "the driver $stamp"
        open {
            assertNull("everything shows already", row(here)?.let { entry(here, R.string.show_around) })
            fun find() {
                type("driver $stamp")
                waitUntil("it is not found") { row(here) != null && row("Number 150 of $stamp") == null }
            }
            find()
            choose(here, R.string.show_around)
            waitUntil("it does not stand among the others") { listOf(here, "Number 149 of $stamp", "Number 150 of $stamp").all { row(it) != null } }
            waitUntil("the search goes on") { field()?.text?.toString()?.contains("driver") != true }
            Thread.sleep(500)
            val height = context.resources.displayMetrics.heightPixels
            assertTrue("it is not in the middle", abs(box(row(here)!!).centerY() - height / 2) < height / 4)
            tap(text(R.string.around_back))
            waitUntil("the search does not come back") { field()?.text?.toString() == "driver $stamp" && row("Number 150 of $stamp") == null && row(here) != null }
            assertFalse(shows(text(R.string.around_back)))
            // The back button does the same, and another search ends it.
            choose(here, R.string.show_around)
            waitUntil("it does not show") { shows(text(R.string.around_back)) }
            press(KeyEvent.KEYCODE_BACK)
            waitUntil("the search does not come back") { field()?.text?.toString() == "driver $stamp" }
            choose(here, R.string.show_around)
            waitUntil("it does not show") { shows(text(R.string.around_back)) }
            type("today $stamp")
            waitUntil("the way back stays") { !shows(text(R.string.around_back)) && row("today $stamp") != null }
        }
    }

    /** The longest time between two frames while something happens, in milliseconds. */
    private fun longestFrame(block: () -> Unit): Long {
        var longest = 0L
        var last = 0L
        val callback = object : Choreographer.FrameCallback {
            override fun doFrame(at: Long) {
                if (last > 0) longest = maxOf(longest, at - last)
                last = at
                if (last >= 0) Choreographer.getInstance().postFrameCallback(this)
            }
        }
        instrumentation.runOnMainSync { Choreographer.getInstance().postFrameCallback(callback) }
        block()
        instrumentation.runOnMainSync { Choreographer.getInstance().removeFrameCallback(callback) }
        return longest / 1_000_000
    }

    private fun ms(block: () -> Unit): Long {
        val started = System.nanoTime()
        block()
        return (System.nanoTime() - started) / 1_000_000
    }

    @Test
    fun tenThousandItemsScrollAndAreSearched() {
        waitUntil("the history is not read", seconds = 60) { !runtime.engine.state.value.isReading }
        // Items of somebody who uses this device would have to make room.
        assumeTrue("there is a history", runtime.engine.state.value.history.size < 100)
        filled(
            List(9_800) { i -> Filling(now - i * 240_000L, "Number $i of $stamp. " + (if (i % 7 == 0) "Call 010-1234-${1000 + i % 9000}" else "The quick brown fox jumps over the lazy dog.")) } +
                List(20) { i -> Filling(now - i * 90_000_000L, "Long $i. " + "All work and no play makes Jack a dull boy. ".repeat(20_000) + "The end of $i") },
        )
        val times = LinkedHashMap<String, Long>()
        open {
            // Something may stand above it.
            scrollUntil("nothing shows") { row("Number 0 of") != null }
            times["scrolling"] = longestFrame { repeat(25) { scroll(); Thread.sleep(60) } }
            waitUntil("the list does not move") { row("Number 0 of") == null && row(" of $stamp") != null }
            times["typing"] = longestFrame { times["search"] = ms { for (query in listOf("n", "nu", "numb", "number 77", "number 7777")) type(query); waitUntil("it is not found") { row("Number 7777 of") != null } } }
            times["search in long texts"] = ms {
                type("end of 13")
                // The first answer comes without them. A slow emulator takes its time for the megabytes, and the list is not complete before that.
                waitUntil("the search does not end", seconds = 60) { runtime.finder.last?.let { it.question.query == "end of 13" && it.isAll } == true }
            }
            waitUntil("the end of a long text is not found") { row("Long 13.") != null }
            times["kind"] = longestFrame { type("phone"); waitUntil("the numbers are not found") { row("Call 010-1234") != null } }
            type("")
            scrollUntil("the whole list does not come back") { row("Number 0 of") != null }
            while (scroll(back = true)) Thread.sleep(200)
            times["frames of a copy"] = longestFrame { times["copy"] = ms { made(runtime.engine.sendText("Just now $stamp").clip!!); waitUntil("a new copy does not show") { row("Just now") != null } } }
            choose("Just now", R.string.action_delete)
            waitUntil("it does not go") { row("Just now") == null }
        }
        Log.i("HistoryOnScreenTest", "10,000 items, in ms: $times")
        // An emulator without a graphics card draws slowly. Nothing may keep it from drawing for much longer than that.
        for (what in listOf("scrolling", "typing", "kind", "frames of a copy")) assertTrue("$times", times.getValue(what) < 1_500)
        for (what in listOf("search", "copy")) assertTrue("$times", times.getValue(what) < 8_000)
    }
}
