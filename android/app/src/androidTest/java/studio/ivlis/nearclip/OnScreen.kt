package studio.ivlis.nearclip

import android.content.ClipData
import android.content.Intent
import android.graphics.Rect
import android.os.Bundle
import android.os.ParcelFileDescriptor
import android.os.PersistableBundle
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Assert.fail
import org.junit.Before
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.MainActivity
import java.time.Instant
import java.time.ZoneOffset
import java.util.TimeZone

/** For tests that use the app like somebody in front of it. Its settings and history are afterwards what they were. */
abstract class OnScreen {
    init {
        // The app runs in this process, and for it, it is noon. When a test goes on over midnight, what it copied "yesterday" would not be from yesterday any more.
        TimeZone.setDefault(TimeZone.getTimeZone(ZoneOffset.ofHours(12 - Instant.now().atOffset(ZoneOffset.UTC).hour)))
    }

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
        if (made.isNotEmpty()) {
            runtime.engine.delete(made)
            waitUntil("the items of the test stay") { made.none { runtime.engine.clip(it) != null } }
            // After the last test the process ends, and the deletion has to be on the disk by then.
            Thread.sleep(800)
        }
        runtime.settings.update { original }
        TimeZone.setDefault(null)
    }

    /** This item goes with the end of the test. */
    protected fun made(clip: Clip): Clip = clip.also { made.add(it.id) }

    /** Items that were copied some time ago. They go with the end of the test, too. */
    protected fun filled(items: List<NearclipEngine.Filling>): List<Clip> = runtime.engine.fill(items).map { made(checkNotNull(runtime.engine.clip(it))) }

    /** Whether this happens within ten seconds, or within as many as something takes on a slow emulator. What is seen in the middle of an animation counts too. */
    protected fun happens(seconds: Int = 10, condition: () -> Boolean): Boolean {
        val end = System.nanoTime() + seconds * 1_000_000_000L
        while (System.nanoTime() < end) if (condition()) return true else Thread.sleep(50)
        return false
    }

    protected fun waitUntil(message: String, seconds: Int = 10, condition: () -> Boolean) {
        if (happens(seconds, condition)) return
        shot("failed/${javaClass.simpleName}-${System.currentTimeMillis()}")
        fail(message)
    }

    /** A picture of the screen, which tools/acceptance/android_ci.sh fetches. */
    protected fun shot(name: String) {
        shell("mkdir -p $SHOTS/${name.substringBeforeLast('/', "")}")
        shell("screencap -p $SHOTS/$name.png")
    }

    /** Runs a program of the system as adb would, and returns what it says. */
    protected fun shell(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(instrumentation.uiAutomation.executeShellCommand(command)).bufferedReader().use { it.readText() }

    protected fun open(intent: Intent = Intent(context, MainActivity::class.java), block: () -> Unit) {
        ActivityScenario.launch<MainActivity>(intent).use {
            waitUntil("Nearclip does not open", seconds = 60) { instrumentation.uiAutomation.rootInActiveWindow?.packageName == context.packageName }
            Thread.sleep(1_500)
            block()
        }
    }

    protected fun find(what: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
        // Android remembers nodes and does not hear of every change. This makes it forget them.
        instrumentation.uiAutomation.run { serviceInfo = serviceInfo }
        return find(instrumentation.uiAutomation.rootInActiveWindow, what)
    }

    protected fun find(root: AccessibilityNodeInfo?, what: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo? {
        fun look(node: AccessibilityNodeInfo?): AccessibilityNodeInfo? {
            if (node == null || what(node)) return node
            for (i in 0 until node.childCount) look(node.getChild(i))?.let { return it }
            return null
        }
        return look(root)
    }

    protected open fun text(id: Int, vararg values: Any): String = context.getString(id, *values)

    /** Whether this text is on the screen, or something that TalkBack calls so. */
    protected fun shows(text: String) = find { isCalled(it, text) } != null

    private fun isCalled(node: AccessibilityNodeInfo, text: String) = node.text?.toString() == text || node.contentDescription?.toString() == text

    /** The row of an item, by a part of what TalkBack says about it. */
    protected fun row(part: String) = find { it.contentDescription?.contains(part) == true }
    /** Where it is now. */
    protected fun box(node: AccessibilityNodeInfo) = Rect().also { node.refresh(); node.getBoundsInScreen(it) }
    /** The field for a search, or the one of the editor when that is open. */
    protected fun field() = find { it.isEditable }

    protected fun type(text: String) {
        waitUntil("nothing to type in") { field() != null }
        write(checkNotNull(field()), text)
    }

    /** The field that TalkBack calls so. Its name is in it. */
    protected fun field(label: String) = find { field -> field.isEditable && (0 until field.childCount).any { field.getChild(it)?.contentDescription?.toString() == label } }

    protected fun write(label: String, text: String) {
        waitUntil("there is no field for $label") { field(label) != null }
        write(checkNotNull(field(label)), text)
    }

    private fun write(field: AccessibilityNodeInfo, text: String) =
        field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text) })

    protected fun press(key: Int) = instrumentation.sendKeyDownUpSync(key)

    /** Copies something in the way another app does. The emulator is asked not to show what was copied in a corner of the screen. */
    protected fun copy(text: String) {
        val clip = ClipData.newPlainText("", text).apply { description.extras = PersistableBundle().apply { putBoolean("com.android.systemui.SUPPRESS_CLIPBOARD_OVERLAY", true) } }
        val clipboard = systemClipboard()
        instrumentation.runOnMainSync { clipboard.setPrimaryClip(clip) }
    }

    /** What the clipboard holds while the app is in front. */
    protected fun copied(): String? {
        val clipboard = systemClipboard()
        var text: String? = null
        instrumentation.runOnMainSync { text = clipboard.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text?.toString() }
        return text?.ifEmpty { null }
    }

    /** As with the button of the system. */
    protected fun goHome() {
        context.startActivity(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        waitUntil("Nearclip stayed in front") { !runtime.uiVisible }
    }

    /** What TalkBack stops at is around the node that says it. */
    protected fun around(node: AccessibilityNodeInfo?, has: (AccessibilityNodeInfo) -> Boolean) = generateSequence(node) { it.parent }.firstOrNull(has)

    /** For a switch or a box. Since Android 16 there is a call that also knows a state in between, which nothing here has. */
    @Suppress("DEPRECATION")
    protected fun isChecked(node: AccessibilityNodeInfo) = node.isChecked

    /** What takes the taps for this text, or would take them. */
    protected fun button(label: String): AccessibilityNodeInfo? {
        fun target(node: AccessibilityNodeInfo) = around(node) { it.isClickable || !it.isEnabled }
        return find { isCalled(it, label) && target(it) != null }?.let(::target)
    }

    /** A button may need a moment until it takes a tap. */
    protected fun tap(label: String) = waitUntil("$label cannot be tapped") { button(label)?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true }

    /** The entry of the menu of a row, as TalkBack offers it; null when there is none. */
    protected fun entry(part: String, entry: Int): Pair<AccessibilityNodeInfo, Int>? {
        fun action(node: AccessibilityNodeInfo) = node.actionList.firstOrNull { it.label == context.getString(entry) }
        return around(row(part)) { action(it) != null }?.let { it to action(it)!!.id }
    }

    /** Chooses it. */
    protected fun choose(part: String, entry: Int) = waitUntil("no row with $part offers " + context.getString(entry)) { entry(part, entry)?.let { (node, action) -> node.performAction(action) } == true }

    /** Opens the menu of an item as a long press does, and with [more] what stands under "More" as well (DESIGN §12.4). */
    protected fun hold(part: String, more: Boolean = false) {
        waitUntil("no row with $part can be held") { around(row(part)) { it.isLongClickable }?.performAction(AccessibilityNodeInfo.ACTION_LONG_CLICK) == true }
        waitUntil("no menu opens") { shows(text(R.string.action_delete)) }
        if (more) tap(text(R.string.menu_more))
        // The sheet comes up, and grows.
        Thread.sleep(700)
    }

    /** Opens the menu that stands in one line with this title. */
    protected fun openMenu(title: String) = waitUntil("$title has no menu") {
        val line = find { it.text?.toString() == title }?.let { box(it).centerY() }
        val menu = find { it.contentDescription?.toString() == text(R.string.more_actions) && line in box(it).top..box(it).bottom }
        around(menu) { it.isClickable }?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true
    }

    /** Goes on in the list. False at its end. */
    protected fun scroll(back: Boolean = false): Boolean {
        val list = find { it.isScrollable && it.collectionInfo != null } ?: find { it.isScrollable }
        return list?.performAction(if (back) AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD else AccessibilityNodeInfo.ACTION_SCROLL_FORWARD) == true
    }

    /** Goes on until this is on the screen. */
    protected fun scrollUntil(message: String, isThere: () -> Boolean) = waitUntil(message) {
        isThere() || run {
            scroll()
            Thread.sleep(300)
            isThere()
        }
    }

    protected fun scrollTo(text: String) = scrollUntil("$text is not there") { shows(text) }

    private companion object {
        const val SHOTS = "/data/local/tmp/nearclip-shots"
    }
}
