package studio.ivlis.nearclip

import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.ClipText
import studio.ivlis.nearclip.ui.home.HistorySearch
import studio.ivlis.nearclip.ui.home.searchFields

/** Typing in a long history (DESIGN §10.2): 1,000 items, ten of them megabytes long. */
@RunWith(AndroidJUnit4::class)
class HistorySearchTest {
    private val korean = "국민은행 계좌번호를 확인하고 감사 인사를 보냈다. "
    private val clips = List(1_000) { i ->
        val text = when {
            i % 100 == 7 -> korean.repeat(50_000) + i
            i % 2 == 0 -> "Item $i. The quick brown fox jumps over the lazy dog. ".repeat(4)
            else -> "$i. $korean"
        }
        Clip(id = "$i", ts = 1, src = "a", kind = ClipKind.TEXT, body = ClipText(text), groupId = "g", keywords = if (i % 50 == 0) listOf("keyword $i") else emptyList())
    }
    private val search = HistorySearch(clips) { it.searchFields("MacBook Pro", null, "Image") }

    private fun ms(run: () -> Unit): Long {
        val started = System.nanoTime()
        run()
        return (System.nanoTime() - started) / 1_000_000
    }

    @Test
    fun everyLetterIsAnsweredQuickly() = runBlocking {
        // The first search also prepares the texts.
        val times = listOf("ㅋ", "k", "ke", "key", "keyw", "keyword 95", "계", "계조", "계좌ㅂ", "zebra").map { query -> query to ms { runBlocking { search.find(query) } } }
        Log.i("HistorySearchTest", times.toString())
        // Well below that on a phone. The emulators of the CI are slow.
        for ((query, ms) in times.drop(1)) assertTrue("$query took $ms ms, all: $times", ms < 4_000)
        assertEquals("950", search.find("keyword 95").hits.keys.first())
        assertEquals(500, search.find("계좌ㅂ").hits.size)
    }

    /** The next letter does not wait for the search of the one before. */
    @Test
    fun aSearchStopsWhenTheNextLetterComes() = runBlocking {
        search.find("first")
        val whole = ms { runBlocking { search.find("zebra") } }
        val late = CoroutineScope(Dispatchers.Default).async { search.find("zebra") }
        val stopped = ms { runBlocking { late.cancelAndJoin() } }
        assertTrue("stopped after $stopped ms of $whole", stopped < whole)
    }
}
