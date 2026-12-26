package studio.ivlis.nearclip

import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import java.io.File
import kotlin.random.Random

/** What a history at its limits costs a phone (DESIGN §11.2, PROTOCOL §7). */
@RunWith(AndroidJUnit4::class)
class LargeHistoryOnDeviceTest {
    private val dir = File(InstrumentationRegistry.getInstrumentation().targetContext.cacheDir, "large-history-test")
    private val now = System.currentTimeMillis()

    @After
    fun clean() {
        dir.deleteRecursively()
    }

    private fun used(): Long {
        repeat(3) {
            Runtime.getRuntime().gc()
            Thread.sleep(100)
        }
        return Runtime.getRuntime().let { it.totalMemory() - it.freeMemory() }
    }

    /** Starts the engine again, and returns it with the milliseconds until the whole history is there and the megabytes it holds. */
    private fun startAgain(): Triple<NearclipEngine, Long, Long> {
        val before = used()
        val started = System.nanoTime()
        val engine = testEngine(dir, "Phone")
        until("the history is read") { !engine.state.value.isReading }
        val ms = (System.nanoTime() - started) / 1_000_000
        return Triple(engine, ms, (used() - before) / 1_000_000)
    }

    /** A text of a megabyte, no two alike. */
    private fun long(i: Int) = Filling(now - i * 1_000L, "$i. The quick brown fox jumps over the lazy dog. ".repeat(20_000))

    /** All of them at once can be more than there is memory for. */
    private fun NearclipEngine.fill(count: Int, atOnce: Int, item: (Int) -> Filling) {
        for (some in (0 until count).chunked(atOnce)) fill(some.map(item))
    }

    @Test
    fun tenThousandTextsAndAThousandImages() {
        testEngine(dir, "Phone").run {
            fill(9_880, 29)
            fill(20, atOnce = 5, ::long)
            fill(1_000, atOnce = 100) { i -> Filling(now - i * 2_000_000L, image = Random(i).nextBytes(20_000)) }
            val html = "<p>" + "formatted ".repeat(10_000) + "</p>"
            repeat(100) { sendText("formatted $it", html = html) }
            shutdown()
        }
        val (engine, ms, mb) = startAgain()
        Log.i(TAG, "10,000 texts and 1,000 images: start $ms ms, $mb MB")
        assertEquals(11_000, engine.state.value.history.size)
        engine.shutdown()
        assertTrue("$ms ms", ms < 10_000)
        assertTrue("$mb MB", mb < 50)
    }

    @Test
    fun asMuchTextAsThereCanBe() {
        testEngine(dir, "Phone").run {
            fill(110, atOnce = 5, ::long)
            shutdown()
        }
        val (engine, ms, mb) = startAgain()
        val history = engine.state.value.history
        Log.i(TAG, "100 MB of text: start $ms ms, $mb MB, ${history.size} items")
        assertTrue(history.sumOf { it.body!!.bytes.toLong() } in 99_000_000..100_000_000)
        assertTrue("the last one is not whole", history.last().text!!.endsWith("the lazy dog. "))
        engine.shutdown()
        assertTrue("$mb MB", mb < 50)
    }

    private companion object {
        const val TAG = "LargeHistoryTest"
    }
}
