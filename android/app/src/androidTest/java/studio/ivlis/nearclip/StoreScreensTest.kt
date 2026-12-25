package studio.ivlis.nearclip

import android.accessibilityservice.AccessibilityServiceInfo
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityWindowInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes

/**
 * The screenshots of the phone and the tablet for the pictures of the stores (promo/screens.json). tools/acceptance/store_screens_android.py runs this and is the other
 * devices. The two talk through files: this test makes "first" when it wants the items of the first round, and the script makes "first.done" when they are there.
 */
@RunWith(AndroidJUnit4::class)
class StoreScreensTest : OnScreen() {
    private val arguments = InstrumentationRegistry.getArguments()

    private fun given(name: String): String = checkNotNull(arguments.getString(name)) { "$name is not given" }

    /** Has the script do something, and returns when it has. */
    private fun ask(what: String) {
        shell("touch $FOLDER/$what")
        val end = System.nanoTime() + 180_000_000_000L
        while ("$what.done" !in shell("ls $FOLDER")) {
            check(System.nanoTime() < end) { "the script did not answer '$what'" }
            Thread.sleep(300)
        }
        shell("rm $FOLDER/$what.done")
    }

    private fun picture(name: String) {
        Thread.sleep(1_500)
        shell("screencap -p $FOLDER/$name.png")
    }

    /** The others do not look for anybody themselves. */
    private fun connect() {
        shell("touch $FOLDER/port-${runtime.engine.state.value.port}")
        ask("connected")
        waitUntil("not all of them are connected") { runtime.engine.state.value.let { it.onlineCount == it.otherMembers.size } }
    }

    /** Brings up the keyboard. In some languages it asks for its layout first, and without an answer it takes the usual one. */
    private fun openKeyboard() {
        checkNotNull(field()).performAction(AccessibilityNodeInfo.ACTION_CLICK)
        Thread.sleep(2_500)
        val automation = instrumentation.uiAutomation
        automation.serviceInfo = automation.serviceInfo.apply { flags = flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS }
        val keyboard = checkNotNull(automation.windows.firstOrNull { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }) { "there is no keyboard" }
        // What can be tapped and has a text is a button below the question. Keys have a description.
        find(keyboard.root) { it.isClickable && !it.text.isNullOrEmpty() && it.contentDescription == null }?.performAction(AccessibilityNodeInfo.ACTION_CLICK)
    }

    @Test
    fun screens() {
        assumeTrue("only for the pictures of the stores", arguments.getString("store") == "true")
        val wanted = given("pictures").split(',')
        instrumentation.setInTouchMode(true)
        Build::class.java.getField("MODEL").apply { isAccessible = true }.set(null, given("model"))
        runtime.engine.start()
        runtime.engine.rename(given("name"))
        ask("invite")
        open(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_VIEW).setData(Uri.parse(shell("cat $FOLDER/link").trim()))) {
            waitUntil("the address opens nothing") { shows(text(R.string.pair_import_history)) }
            checkNotNull(find { it.isCheckable }).performAction(AccessibilityNodeInfo.ACTION_CLICK)
            tap(text(R.string.pair))
            waitUntil("it does not join") { button(text(R.string.done)) != null }
            tap(text(R.string.done))
            ask("first")
            // Titles and pictures of links come after the items.
            waitUntil("not everything of the first round is here") {
                val history = runtime.engine.state.value.history
                history.size == given("items").toInt() && history.filter { it.isLink }.all { it.title != null && it.hasLinkPicture }
            }
        }
        // Again, so that no notice of what has just come in is on the screen.
        open {
            connect()
            if ("history" in wanted) picture("history")
        }
        if ("sent" in wanted) open {
            copy(given("sent"))
            tap(text(R.string.send_clipboard))
            tap(text(R.string.transfer_all_devices))
            waitUntil("it cannot be taken back") { shows(text(R.string.take_back_short)) }
            picture("sent")
            ask("sent")
        }
        open {
            ask("second")
            waitUntil("not everything of the second round is here") { runtime.engine.state.value.history.count { it.folder.isNotEmpty() } == given("sorted").toInt() }
            connect()
        }
        if ("folders" in wanted) open {
            tap(text(R.string.filter_pinned))
            tap(given("folder"))
            picture("folders")
        }
        if ("search" in wanted) open {
            // The keyboard would offer what was just sent.
            instrumentation.runOnMainSync { runtime.clipboard.clear() }
            openKeyboard()
            type(given("search"))
            waitUntil("the search does not end") { runtime.finder.last?.hits?.size == 2 }
            picture("search")
        }
        if ("add" in wanted) open(MainActivity.routeIntent(context, Routes.MY_QR)) { picture("add") }
        if ("devices" in wanted) open(MainActivity.routeIntent(context, Routes.DEVICES)) {
            connect()
            picture("devices")
        }
    }

    private companion object {
        const val FOLDER = "/data/local/tmp/nearclip-store"
    }
}
