package studio.ivlis.nearclip

import android.accessibilityservice.AccessibilityServiceInfo
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.view.accessibility.AccessibilityNodeInfo
import android.view.accessibility.AccessibilityWindowInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.fail
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes
import java.util.TimeZone
import java.util.concurrent.TimeoutException
import kotlin.math.abs

/**
 * The screenshots of the phone and the tablet for the pictures of the stores (promo/screens.json). tools/acceptance/store_screens_android.py runs this and is the other
 * devices. The two talk through files: this test makes "first" when it wants the items of the first round, and the script makes "first.done" when they are there.
 */
@RunWith(AndroidJUnit4::class)
class StoreScreensTest : OnScreen() {
    init {
        // The script gives the whole emulator a time zone, and makes the history for that.
        TimeZone.setDefault(null)
    }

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
        waitUntil("the status bar is not clean") { isStatusBarClean() }
        shell("screencap -p $FOLDER/$name.png")
    }

    /**
     * Whether there is only ten o'clock, the Wi-Fi, the full signal of the mobile network and the battery: five signs and three symbols that do not touch, from the edge on. Now and then
     * Android shows the Wi-Fi twice, a mobile network without internet, the real time, or everything further in.
     */
    private fun isStatusBarClean(): Boolean {
        val screen = checkNotNull(instrumentation.uiAutomation.takeScreenshot()).copy(Bitmap.Config.ARGB_8888, false)
        val density = context.resources.displayMetrics.density
        val background = Color.green(screen.getPixel(0, 0))
        val row = IntArray(screen.width)
        // How many pixels in each column belong to something.
        val used = IntArray(screen.width)
        for (y in 0 until (30 * density).toInt()) {
            screen.getPixels(row, 0, screen.width, 0, y, screen.width, 1)
            for (x in row.indices) if (abs(Color.green(row[x]) - background) > 60) used[x]++
        }
        val starts = used.indices.filter { used[it] > 0 && (it == 0 || used[it - 1] == 0) }
        if (starts.size != 8 || starts[0] >= 24 * density) return false
        /** The columns of a sign or a symbol. */
        fun shape(i: Int) = used.slice(starts[i] until starts[i + 1]).filter { it > 0 }
        // The zero comes three times in this time.
        if (shape(1) != shape(3) || shape(3) != shape(4)) return false
        // The full signal is a triangle, half of a square. Without internet only its outline is left.
        return shape(6).let { it.sum() > 0.4 * it.size * it.size }
    }

    /** The script sees to it while the home screen is in front: the symbols get their color when something with another background comes up. It does not always work at once. */
    private fun cleanStatusBar() {
        repeat(8) {
            goHome()
            ask("bar")
            var isClean = false
            // On a slow emulator one more symbol can come up a little later.
            open { isClean = happens(5) { isStatusBarClean() } && !happens(5) { !isStatusBarClean() } }
            if (isClean) return
        }
        fail("the status bar does not get clean")
    }

    /** The others do not look for anybody themselves. */
    private fun connect() {
        shell("touch $FOLDER/port-${runtime.engine.state.value.port}")
        ask("connected")
        waitUntil("not all of them are connected") { runtime.engine.state.value.let { it.onlineCount == it.otherMembers.size } }
    }

    /**
     * Brings up the keyboard. In some languages it asks for its layout first, and without an answer it takes the usual one. In a language it did not have before, on an emulator
     * that has just started again, it can take many seconds.
     */
    private fun openKeyboard() {
        val automation = instrumentation.uiAutomation
        automation.serviceInfo = automation.serviceInfo.apply { flags = flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS }
        waitUntil("the keyboard has no keys", seconds = 60) {
            // What is on its way is there when nothing changes for a second.
            try { automation.waitForIdle(1_000, 5_000) } catch (_: TimeoutException) {}
            val keyboard = automation.windows.firstOrNull { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }?.root
            // What can be tapped and has a text is a button below the question. Keys have a description.
            val answer = find(keyboard) { it.isClickable && !it.text.isNullOrEmpty() && it.contentDescription == null }
            (if (keyboard == null) field() else answer)?.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            answer == null && find(keyboard) { it.isClickable && !it.contentDescription.isNullOrEmpty() } != null
        }
    }

    @Test
    fun screens() {
        assumeTrue("only for the pictures of the stores", arguments.getString("store") == "true")
        val wanted = given("pictures").split(',')
        instrumentation.setInTouchMode(true)
        // Since Android 17 nobody can change this any more, so the pictures need an emulator with an older version.
        Build::class.java.getField("MODEL").apply { isAccessible = true }.set(null, given("model"))
        runtime.engine.start()
        runtime.engine.rename(given("name"))
        cleanStatusBar()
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
