package studio.ivlis.nearclip

import android.view.KeyEvent
import android.view.accessibility.AccessibilityNodeInfo.AccessibilityAction
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The menu of an item (DESIGN §12.4): what is needed often, "More" that opens under its line, and a menu that takes the place of the first one. */
@RunWith(AndroidJUnit4::class)
class ItemMenuTest : OnScreen() {
    private val stamp = System.nanoTime().toString()

    /** What can be chosen on the screen, from the top to the bottom. */
    private fun entries(): List<String> = ArrayList<String>().also { out ->
        find { node ->
            if (node.isClickable) find(node) { it.text != null }?.let { out.add(it.text.toString()) }
            false
        }
    }

    private fun texts(vararg ids: Int) = ids.map { text(it) }

    /** Whether TalkBack can do this with "More". That is how it knows if it is open. */
    private fun moreCan(action: AccessibilityAction) = around(find { it.text?.toString() == text(R.string.menu_more) }) { it.isClickable }!!.actionList.any { it.id == action.id }

    @Test
    fun theRestOpensUnderMore() {
        val item = "Plain $stamp"
        made(runtime.engine.sendText(item).clip!!)
        val first = texts(R.string.action_copy, R.string.view_large, R.string.action_pin, R.string.action_share, R.string.menu_more, R.string.action_delete)
        val rest = texts(R.string.show_qr, R.string.keywords_add, R.string.select)
        open {
            assertNotNull("TalkBack has to open the menu for it", entry(item, R.string.select))
            hold(item)
            assertEquals(first, entries())
            assertTrue("nothing says that there is more", moreCan(AccessibilityAction.ACTION_EXPAND))
            tap(text(R.string.menu_more))
            waitUntil("the rest does not show") { entries().containsAll(rest) }
            assertTrue("nothing says that it is open", moreCan(AccessibilityAction.ACTION_COLLAPSE))
            tap(text(R.string.menu_more))
            waitUntil("it does not close") { entries() == first }
            tap(text(R.string.action_copy))
            waitUntil("it is not copied") { copied() == item }
            waitUntil("the menu stays") { row(item) != null && !shows(text(R.string.menu_more)) }
        }
    }

    @Test
    fun theFormatsOfAColorTakeThePlaceOfTheMenu() {
        made(runtime.engine.sendText("#F2B705").clip!!)
        open {
            hold("#F2B705")
            val formats = listOf(text(R.string.copy_as), "#F2B705", "rgb(242, 183, 5)", "hsl(45, 96%, 48%)")
            for (back in listOf({ tap(formats[0]) }, { press(KeyEvent.KEYCODE_BACK) })) {
                tap(formats[0])
                waitUntil("there are other formats") { entries() == formats }
                back()
                waitUntil("it does not lead back") { shows(text(R.string.action_delete)) }
            }
            tap(text(R.string.copy_as))
            tap(formats[2])
            waitUntil("it is not copied") { copied() == formats[2] }
        }
    }
}
