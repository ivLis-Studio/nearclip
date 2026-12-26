package studio.ivlis.nearclip

import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes

/** Folders that fill themselves (DESIGN §11.4): the editor for a rule, and where the items show that one puts into its folder. */
@RunWith(AndroidJUnit4::class)
class FolderRulesTest : OnScreen() {
    private val stamp = System.nanoTime().toString()
    private val folder = "Colors $stamp"
    private val now = System.currentTimeMillis()

    private fun rule() = runtime.engine.state.value.autoFolders.firstOrNull { stamp in it.folder }

    @After
    fun forget() {
        rule()?.let { runtime.engine.setAutoFolder(AutoFolder(it.id)) }
    }

    @Test
    fun aRuleIsMadeChangedAndDeleted() {
        val (old, number) = filled(listOf(Filling(now - 60_000, "#FF${stamp.takeLast(4)}"), Filling(now - 120_000, "010-1234-${stamp.takeLast(4)}")))
        open(MainActivity.routeIntent(context, Routes.SETTINGS)) {
            scrollTo(text(R.string.sorting_new))
            tap(text(R.string.sorting_new))
            waitUntil("nothing says what is missing") { shows(text(R.string.sorting_needs)) }
            fun canSave() = button(text(R.string.save))!!.isEnabled
            assertFalse("a rule without a folder can be saved", canSave())
            // With folders that are there already, the name of a new one has to be asked for.
            Thread.sleep(500)
            if (field(text(R.string.folder_name)) == null) {
                tap(text(R.string.folder_none))
                tap(text(R.string.folder_new))
            }
            write(text(R.string.folder_name), folder)
            assertFalse("a rule without a condition can be saved", canSave())
            scrollTo(text(R.string.kind_color))
            tap(text(R.string.kind_color))
            waitUntil("it cannot be saved") { canSave() }
            scrollUntil("there is no field for words") { field(text(R.string.sorting_words)) != null }
            write(text(R.string.sorting_words), old.text!!)
            val existing = text(R.string.sorting_existing, "1")
            scrollTo(existing)
            val box = checkNotNull(around(find { it.text?.toString() == existing }) { it.isCheckable })
            assertFalse("what is here already is sorted without a question", isChecked(box))
            tap(existing)
            tap(text(R.string.save))
            waitUntil("the rule is not there") { rule() != null }
            assertEquals(listOf(ItemKind.COLOR), rule()!!.kinds)
            assertEquals(listOf(old.text), rule()!!.words)
            waitUntil("what was here already is not in the folder") { runtime.engine.clip(old.id)?.folder == folder }
            assertEquals("", runtime.engine.clip(number.id)!!.folder)
            waitUntil("the settings do not show it") { shows(folder) && shows(text(R.string.kind_color) + " · " + old.text) }

            tap(folder)
            waitUntil("it cannot be changed") { shows(text(R.string.sorting_edit)) }
            scrollUntil("there is no field for words") { field(text(R.string.sorting_words)) != null }
            write(text(R.string.sorting_words), "blue, $stamp")
            tap(text(R.string.save))
            waitUntil("the words are not in the rule") { rule()?.words == listOf("blue", stamp) }
            waitUntil("the settings do not say the words") { shows(text(R.string.kind_color) + " · blue, " + stamp) }

            tap(folder)
            scrollTo(text(R.string.sorting_delete))
            tap(text(R.string.sorting_delete))
            waitUntil("the rule is still there") { rule() == null && !shows(folder) }
            assertEquals("what is in the folder stays there", folder, runtime.engine.clip(old.id)!!.folder)
        }
    }

    /** What was just copied is at the top, as always, and does not vanish into a folder. */
    @Test
    fun aFolderFromARuleIsClosedAndItsItemsStandAtTheirTime() {
        runtime.engine.start()
        waitUntil("the folders are not known yet") { !runtime.engine.state.value.isReading }
        runtime.engine.setAutoFolder(AutoFolder(java.util.UUID.randomUUID().toString(), folder, now, words = listOf("receipt $stamp")))
        waitUntil("the rule is not there") { rule() != null }
        open {
            waitUntil("the folder is open") { folder in runtime.settings.value.closedFolders }
            made(runtime.engine.sendText("The receipt $stamp").clip!!)
            waitUntil("it does not say its folder") { row("The receipt $stamp")?.contentDescription?.contains(folder) == true }
            val (header, item) = listOf(checkNotNull(find { it.text?.toString() == folder }), row("The receipt $stamp")!!).map { box(it).top }
            assertTrue("the item at $item stands above its folder at $header", header < item)
            // Open, the folder has it, and only there.
            tap(folder)
            waitUntil("it does not stand in the folder") { row("The receipt $stamp")?.contentDescription?.contains(folder) == false }
            tap(folder)
            // Only what is pinned: a closed folder shows nothing of what is in it.
            val filter = text(R.string.filter_pinned)
            if (button(filter) == null) find { it.isScrollable && it.collectionInfo?.rowCount == 1 }?.performAction(AccessibilityNodeInfo.ACTION_SCROLL_FORWARD)
            tap(filter)
            waitUntil("it shows outside of its folder") { row("The receipt $stamp") == null && shows(folder) }
            // Its menu leads to the rule.
            openMenu(folder)
            tap(text(R.string.sorting_fill))
            waitUntil("the rule does not open") { shows(text(R.string.sorting_edit)) }
            scrollUntil("it does not have the words") { find { it.isEditable && it.text?.toString() == "receipt $stamp" } != null }
        }
    }
}
