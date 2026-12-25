package studio.ivlis.nearclip

import android.content.Intent
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Assert.assertTrue
import org.junit.Before
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.MainActivity

/** For tests that use the app like somebody in front of it. Its settings and history are afterwards what they were. */
abstract class OnScreen {
    protected val instrumentation = InstrumentationRegistry.getInstrumentation()!!
    protected val context = instrumentation.targetContext!!
    protected val runtime = Nearclip.get(context)
    private val original = runtime.settings.value
    private val made = ArrayList<String>()

    @Before
    fun quiet() = runtime.settings.update {
        it.copy(onboardingDone = true, sendOnOpen = false, copyNewestOnOpen = false, appLock = false, hideCapture = false, linkPreviews = false)
    }

    @After
    fun restore() {
        runtime.engine.delete(made)
        runtime.settings.update { original }
    }

    /** This item goes with the end of the test. */
    protected fun made(clip: Clip): Clip = clip.also { made.add(it.id) }

    /** Whether this happens within ten seconds. What is seen in the middle of an animation counts too. */
    protected fun happens(condition: () -> Boolean): Boolean {
        val end = System.nanoTime() + 10_000_000_000L
        while (System.nanoTime() < end) if (condition()) return true else Thread.sleep(50)
        return false
    }

    protected fun waitUntil(message: String, condition: () -> Boolean) = assertTrue(message, happens(condition))

    protected fun open(intent: Intent = Intent(context, MainActivity::class.java), block: () -> Unit) {
        ActivityScenario.launch<MainActivity>(intent).use {
            waitUntil("Nearclip does not open") { instrumentation.uiAutomation.rootInActiveWindow?.packageName == context.packageName }
            Thread.sleep(1_500)
            block()
        }
    }

    protected fun find(what: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
        fun look(node: AccessibilityNodeInfo?): AccessibilityNodeInfo? {
            if (node == null || what(node)) return node
            for (i in 0 until node.childCount) look(node.getChild(i))?.let { return it }
            return null
        }
        return look(instrumentation.uiAutomation.rootInActiveWindow)
    }
}
