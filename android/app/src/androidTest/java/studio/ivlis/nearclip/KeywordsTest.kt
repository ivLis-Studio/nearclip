package studio.ivlis.nearclip

import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Rect
import android.os.Bundle
import android.view.KeyEvent
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.Search
import java.io.ByteArrayOutputStream
import kotlin.math.abs

/** Keywords, addresses and the pictures of links on the screen (DESIGN §10.1 to §10.3): the editor, the rows with what a search found, the large view. */
@RunWith(AndroidJUnit4::class)
class KeywordsTest : OnScreen() {
    private val stamp = System.nanoTime().toString()

    private fun now(clip: Clip) = runtime.engine.state.value.history.first { it.id == clip.id }

    private fun waitFor(clip: Clip, vararg keywords: String) {
        happens { now(clip).keywords == keywords.asList() }
        assertEquals(keywords.asList(), now(clip).keywords)
    }

    /** The row of an item, by a part of what TalkBack says about it. */
    private fun row(part: String) = find { it.contentDescription?.contains(part) == true }
    /** Where it is now. Android remembers nodes and does not hear of every move. */
    private fun box(node: AccessibilityNodeInfo) = Rect().also { node.refresh(); node.getBoundsInScreen(it) }
    /** The field for a search, or the one of the editor when that is open. */
    private fun field() = find { it.isEditable }

    private fun type(text: String) {
        waitUntil("nothing to type in") { field() != null }
        checkNotNull(field()).performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text) })
    }

    private fun press(key: Int) = instrumentation.sendKeyDownUpSync(key)

    /**
     * Faster than anybody types, but not so fast that the keyboard app mixes up the order. Digits are the same in all languages. In the end
     * [left] is in the field: an Enter could overtake the last one.
     */
    private fun pressEach(text: String, left: String = text) {
        text.forEach { instrumentation.sendStringSync(it.toString()); Thread.sleep(40) }
        waitUntil("$left is not in the field") { field()?.text?.toString() == left }
    }

    /** What TalkBack stops at is around the node that says it. */
    private fun around(node: AccessibilityNodeInfo?, has: (AccessibilityNodeInfo) -> Boolean) = generateSequence(node) { it.parent }.firstOrNull(has)

    /** A button may need a moment until it takes a tap. */
    private fun tap(label: String) = waitUntil("$label cannot be tapped") {
        around(find { it.contentDescription == label || it.text?.toString() == label }) { it.isClickable || !it.isEnabled }?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true
    }

    /** Chooses an entry of the menu of a row, as TalkBack offers it. */
    private fun choose(part: String, entry: Int) {
        fun action(node: AccessibilityNodeInfo) = node.actionList.firstOrNull { it.label == context.getString(entry) }
        waitUntil("no row with $part offers " + context.getString(entry)) { around(row(part)) { action(it) != null }?.run { performAction(action(this)!!.id) } == true }
    }

    @Test
    fun keywordsAreTypedKeptAndFound() {
        val number = made(runtime.engine.sendText("Number $stamp").clip!!)
        val text = made(runtime.engine.sendText("The rent of $stamp, account and 계좌").clip!!)
        open {
            // Other items may stand above them.
            type(stamp)
            choose("Number $stamp", R.string.keywords_add)
            waitUntil("the editor has no field") { find { it.text?.toString() == context.getString(R.string.done) } != null && field()?.isFocused == true }
            // A comma ends a keyword, and so do Enter and the button. What is left in the field counts when the editor closes.
            type("account,")
            waitFor(number, "account")
            assertTrue("it is something to keep now", now(number).pinned)
            pressEach("110,234,56 78", left = "56 78")
            press(KeyEvent.KEYCODE_ENTER)
            waitFor(number, "account", "110", "234", "56 78")
            // Sooner it would be a key that is held, which takes no keyword away.
            Thread.sleep(300)
            press(KeyEvent.KEYCODE_DEL)
            waitFor(number, "account", "110", "234")
            type("계좌")
            tap(context.getString(R.string.add))
            waitFor(number, "account", "110", "234", "계좌")
            type("rent")
            tap(context.getString(R.string.done))
            waitFor(number, "account", "110", "234", "계좌", "rent")
            waitUntil("the row does not say its keywords") { row("Number $stamp")?.contentDescription?.contains("account, 110, 234, 계좌, rent") == true }
            // The keyword counts for more than the newer text. The last syllable is still on its way.
            type("계조")
            waitUntil("not found") {
                val (first, second) = row("Number $stamp") to row("The rent of $stamp")
                first != null && second != null && box(first).top < box(second).top
            }
            // One word is a keyword, the other one is in the text.
            type("$stamp rent")
            waitUntil("not found by both") { row("Number $stamp") != null }
            type("$stamp nothing")
            waitUntil("everything is found") { row(stamp) == null }
            type("")
            choose("Number $stamp", R.string.keywords_edit)
            tap(context.getString(R.string.keywords_remove, "account"))
            waitFor(number, "110", "234", "계좌", "rent")
        }
        assertFalse(now(text).pinned)
    }

    @Test
    fun theEditorTakesEight() {
        val clip = made(runtime.engine.sendText("Full $stamp").clip!!)
        val words = List(Search.MAX_KEYWORDS) { "10$it" }
        runtime.engine.setKeywords(listOf(clip.id), words.dropLast(1))
        open {
            // Buttons only take the focus after a key, and the keyboard app can keep those in a field for itself.
            press(KeyEvent.KEYCODE_MOVE_END)
            type(stamp)
            choose("Full $stamp", R.string.keywords_edit)
            waitUntil("the editor has no field") { field()?.isFocused == true && find { it.contentDescription == context.getString(R.string.keywords_remove, words[0]) } != null }
            pressEach(words.last())
            press(KeyEvent.KEYCODE_ENTER)
            waitFor(clip, *words.toTypedArray())
            waitUntil("the field does not say that it is full") { find { it.text?.toString() == context.getString(R.string.keywords_full, "8") } != null }
            assertNull("it still takes letters", field())
            // Enter closes the editor now and takes nothing away.
            val done = context.getString(R.string.done)
            waitUntil("$done has no focus") { around(find { it.text?.toString() == done }) { it.isClickable }?.isFocused == true }
            // The keyboard app can keep the first one for itself while it is on its way out.
            waitUntil("the editor is still open") {
                if (row("Full $stamp") == null) press(KeyEvent.KEYCODE_ENTER)
                Thread.sleep(500)
                row("Full $stamp") != null
            }
            assertEquals(words, now(clip).keywords)
        }
    }

    /** The results get the room of everything that is none (DESIGN §10.2), and give it back when the search ends. */
    @Test
    fun aSearchHasTheListForItself() {
        made(runtime.engine.sendText("Result $stamp").clip!!)
        fun isThere(label: Int) = context.getString(label).let { text -> find { it.text?.toString() == text || it.contentDescription?.toString() == text } != null }
        open {
            waitUntil("nothing to send with") { isThere(R.string.send_clipboard) }
            // The card is there on a phone that has no other devices yet.
            val others = listOf(R.string.send_clipboard, R.string.no_devices_title).filter(::isThere)
            type(stamp)
            waitUntil("the results have no room") { row("Result $stamp") != null && others.none(::isThere) }
            type("")
            waitUntil("it does not come back") { others.all(::isThere) }
        }
    }

    // ---- links ----

    /** In its row, and for the search. The large view shows it as it was copied. */
    @Test
    fun anAddressShowsItsLetters() {
        val address = "https://ko.wikipedia.org/wiki/%EB%8C%80%ED%95%9C%EB%AF%BC%EA%B5%AD?id=$stamp"
        made(runtime.engine.sendText(address).clip!!)
        open {
            type("대한민국 $stamp")
            choose("ko.wikipedia.org/wiki/대한민국?id=$stamp", R.string.view_large)
            waitUntil("the large view does not show the address as it is") { find { it.text?.toString() == address } != null }
        }
    }

    private fun jpeg(width: Int, height: Int, color: Int): ByteArray =
        ByteArrayOutputStream().also { Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888).apply { eraseColor(color) }.compress(Bitmap.CompressFormat.JPEG, 90, it) }.toByteArray()

    private fun link(name: String, width: Int, height: Int): Clip {
        val clip = made(runtime.engine.sendText("https://example.com/$name/$stamp").clip!!)
        runtime.engine.setTitle(clip.id, "$name $stamp")
        runtime.engine.setLinkPicture(clip.id, jpeg(width, height, Color.RED))
        runtime.engine.setKeywords(listOf(clip.id), listOf(name))
        return clip
    }

    private fun isRed(color: Int) = abs(Color.red(color) - 255) < 30 && Color.green(color) < 30 && Color.blue(color) < 30

    /** The colors from left to right through the middle of a row. */
    private fun across(row: AccessibilityNodeInfo): List<Int> =
        box(row).let { box -> instrumentation.uiAutomation.takeScreenshot().let { screen -> (box.left until box.right).map { screen.getPixel(it, box.centerY()) } } }

    @Test
    fun aLinkShowsThePictureOfItsPage() {
        link("Wide", 640, 336)
        link("Logo", 100, 100)
        val density = context.resources.displayMetrics.density
        open {
            type(stamp)
            for ((name, width) in listOf("Wide" to 48 * 1.6f, "Logo" to 48f)) {
                // The edges are round and have a line around them.
                waitUntil("no row of $name with a picture $width dp wide") { row("$name $stamp")?.let { abs(across(it).count(::isRed) / density - width) < 4 } == true }
            }
            choose("Wide $stamp", R.string.view_large)
            waitUntil("no picture in the large view") {
                val screen = instrumentation.uiAutomation.takeScreenshot()
                find { it.text?.toString() == "Wide $stamp" }?.let { title -> isRed(screen.getPixel((60 * density).toInt(), box(title).top - (40 * density).toInt())) } == true
            }
            assertTrue("the large view does not say the keywords", find { it.contentDescription == context.getString(R.string.keywords_title) + " Wide" } != null)
        }
    }
}
