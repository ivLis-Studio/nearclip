package studio.ivlis.nearclip

import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import studio.ivlis.nearclip.runtime.PairingUi
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes

/** Joining from the page behind the QR code (DESIGN §11.10), and getting the history of the others then or later (§11.3). */
@RunWith(AndroidJUnit4::class)
class EarlierHistoryTest : WithComputer() {
    private val now = System.currentTimeMillis()

    private fun remember(items: Int) = computer.fill(List(items) { i -> Filling(now - i * 3_600_000L, "Before $i $stamp") })
    private fun before() = runtime.engine.state.value.history.count { it.src == computer.deviceId }

    /** The offer above the history and in the settings, until it has been used. */
    @Test
    fun theEarlierHistoryIsOfferedUntilItWasUsed() {
        remember(300)
        runtime.settings.update { it.copy(historyOfferClosed = false) }
        join(includeHistory = false)
        val offer = text(R.string.history_get)
        open {
            waitUntil("it is not offered") { shows(offer) }
            assertEquals(0, before())
            tap(text(R.string.not_now))
            waitUntil("it cannot be closed") { !shows(offer) }
        }
        open(MainActivity.routeIntent(context, Routes.SETTINGS)) {
            scrollTo(offer)
            tap(offer)
            waitUntil("nothing says that it is here") { shows(text(R.string.history_got)) }
            assertEquals(300, before())
            waitUntil("it says so for ever") { !shows(text(R.string.history_got)) }
            assertFalse("it is still offered", shows(offer))
        }
    }

    /** The title of a new day comes in above everything else. A list that is at its top stays there, and what was just copied is not behind the buttons. */
    @Test
    fun theFirstCopyOfADayIsSeen() {
        computer.fill(List(30) { i -> Filling(now - 30 * 3_600_000L - i * 60_000L, "Before $i $stamp") })
        join()
        waitUntil("the history does not come along") { before() == 30 }
        open {
            waitUntil("it is not in the list") { row("Before 0 $stamp") != null }
            val buttons = box(button(text(R.string.filter_all))!!)
            computer.sendText("Just now $stamp")
            waitUntil("it does not arrive") { has(runtime.engine, "Just now $stamp") }
            waitUntil("it is behind the buttons") { row("Just now $stamp")?.let { box(it).top > buttons.bottom } == true }
        }
    }

    /** The button of website/public/pair/index.html, and the address in the QR code itself. */
    @Test
    fun thePageBehindTheCodeOpensNearclip() {
        remember(20)
        computer.start()
        runtime.engine.start()
        val question = text(R.string.pair_link_title, "MacBook")
        val link = computer.createTicket().link
        val button = Intent.parseUri(
            "intent://pair?" + link.substringAfter('#') + "#Intent;scheme=nearclip;package=studio.ivlis.nearclip;S.browser_fallback_url=https%3A%2F%2Fplay.google.com%2F;end",
            Intent.URI_INTENT_SCHEME,
        ).addCategory(Intent.CATEGORY_BROWSABLE)
        val found = context.packageManager.resolveActivity(button, PackageManager.MATCH_DEFAULT_ONLY)
        assertEquals(MainActivity::class.java.name, found?.activityInfo?.name)
        open(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_VIEW).setData(Uri.parse(link))) {
            waitUntil("the address of the page asks nothing") { shows(question) }
            tap(text(R.string.cancel))
        }
        open(button.setClass(context, MainActivity::class.java)) {
            waitUntil("the button of the page asks nothing") { shows(question) }
            // Off at first. With it the whole history comes along.
            val switch = checkNotNull(find { it.isCheckable })
            assertFalse(isChecked(switch))
            assertTrue(shows(text(R.string.pair_import_info)))
            switch.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            tap(text(R.string.pair))
            waitUntil("it does not join") { runtime.pairing.value is PairingUi.Success }
            tap(text(R.string.done))
            waitUntil("the history does not come along") { before() == 20 }
            waitUntil("it is not in the list") { row("Before 0 $stamp") != null }
            assertFalse("there is nothing left to offer", shows(text(R.string.history_get)))
        }
    }
}
