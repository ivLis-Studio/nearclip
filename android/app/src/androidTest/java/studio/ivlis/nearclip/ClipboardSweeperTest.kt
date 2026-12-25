package studio.ivlis.nearclip

import android.content.ClipData
import android.content.Intent
import androidx.test.core.app.ActivityScenario
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.ClipboardSweeper
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.runtime.Secret
import studio.ivlis.nearclip.ui.MainActivity

/** Codes and sensitive text leave the real clipboard again (PROTOCOL §14.8), and nothing else does. */
@RunWith(AndroidJUnit4::class)
class ClipboardSweeperTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val runtime = Nearclip.get(context)
    private val clipboard = systemClipboard()
    private val original = runtime.settings.value
    private var cleared = 0

    private fun onMain(block: () -> Unit) = instrumentation.runOnMainSync(block)
    private fun sweeper() = ClipboardSweeper(runtime.clipboard, runtime.capture, runtime.settings, runtime.scope) { cleared++ }
    private fun soon() = System.currentTimeMillis() + 400

    private fun waitUntil(message: String, condition: () -> Boolean) {
        val end = System.nanoTime() + 10_000_000_000L
        while (!condition() && System.nanoTime() < end) Thread.sleep(50)
        assertTrue(message, condition())
    }

    @Before
    fun quiet() = runtime.settings.update { it.copy(onboardingDone = true, sendOnOpen = false, copyNewestOnOpen = false, instantCapture = false, detectSensitive = true, clearSensitive = true) }

    @After
    fun restore() {
        runtime.settings.clipboardSecret = null
        runtime.settings.update { original }
    }

    /** With the focus, as while Nearclip is open. */
    private fun open(block: () -> Unit) = ActivityScenario.launch(MainActivity::class.java).use {
        waitUntil("the clipboard is not visible") { var seen = false; onMain { clipboard.setPrimaryClip(ClipData.newPlainText("", "before")); seen = clipboard.hasPrimaryClip() }; seen }
        block()
    }

    @Test
    fun whatNearclipWroteIsClearedAtItsTime() = open {
        onMain {
            runtime.clipboard.writeText("4242 4242 4242 4242", "clip-1", sensitive = true)
            sweeper().plan(Secret("clip-1", runtime.clipboard.stamp(), soon(), isCode = false))
            assertNotNull("not yet", clipboard.primaryClip)
        }
        waitUntil("still there") { cleared == 1 }
        // Before Android 9 a clipboard cannot be emptied, only be given an empty text.
        onMain { assertTrue(clipboard.primaryClip?.getItemAt(0)?.text.isNullOrEmpty()) }
        assertNull(runtime.settings.clipboardSecret)
    }

    @Test
    fun aNewerCopyStays() = open {
        onMain {
            runtime.clipboard.writeText("4242 4242 4242 4242", "clip-1", sensitive = true)
            sweeper().plan(Secret("clip-1", runtime.clipboard.stamp(), soon(), isCode = false))
        }
        Thread.sleep(50)
        onMain { clipboard.setPrimaryClip(ClipData.newPlainText("", "something else")) }
        Thread.sleep(1_200)
        onMain { assertEquals("something else", clipboard.primaryClip?.getItemAt(0)?.text.toString()) }
        assertEquals(0, cleared)
        assertNull("it was decided", runtime.settings.clipboardSecret)
    }

    @Test
    fun theSettingIsForSensitiveTextOnly() = open {
        runtime.settings.update { it.copy(clearSensitive = false) }
        onMain {
            runtime.clipboard.writeText("4242 4242 4242 4242", "clip-1", sensitive = true)
            sweeper().plan(Secret("clip-1", runtime.clipboard.stamp(), soon(), isCode = false))
        }
        Thread.sleep(1_200)
        onMain { assertNotNull(clipboard.primaryClip) }
        onMain {
            runtime.clipboard.writeText("482915", "clip-2", sensitive = true)
            sweeper().plan(Secret("clip-2", runtime.clipboard.stamp(), soon(), isCode = true))
        }
        waitUntil("the code is still there") { cleared == 1 }
    }

    /** In the background Android hides the clipboard, and Nearclip does not touch what it cannot see. */
    @Test
    @SdkSuppress(minSdkVersion = 29) // Before Android 10 it does not hide it.
    fun whatIsDueInTheBackgroundGoesWhenNearclipOpensAgain() {
        open {
            context.startActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            waitUntil("Nearclip stayed in front") { !runtime.uiVisible }
            Thread.sleep(500)
            onMain {
                runtime.clipboard.writeText("4242 4242 4242 4242", "clip-1", sensitive = true)
                assertNull("the background sees the clipboard", runtime.clipboard.stamp())
                sweeper().plan(Secret("clip-1", null, soon(), isCode = false))
            }
            Thread.sleep(1_500)
            assertEquals(0, cleared)
            assertNotNull(runtime.settings.clipboardSecret)
        }
        ActivityScenario.launch(MainActivity::class.java).use {
            waitUntil("the clipboard is not visible") { var seen = false; onMain { seen = clipboard.hasPrimaryClip() }; seen }
            // As after a restart: another instance knows what is due.
            onMain { sweeper().look() }
            waitUntil("still there") { cleared == 1 }
            onMain { assertNull(clipboard.primaryClip) }
        }
    }
}
