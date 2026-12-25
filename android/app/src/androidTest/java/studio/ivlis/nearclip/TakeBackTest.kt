package studio.ivlis.nearclip

import android.app.NotificationManager
import android.content.Intent
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import studio.ivlis.nearclip.runtime.Notifications
import studio.ivlis.nearclip.ui.SendActivity

/** Taking back what was sent (DESIGN §11.11): from the notice, from the menu of an item, and from the notification when the app sent in the background. */
@RunWith(AndroidJUnit4::class)
class TakeBackTest : WithComputer() {
    @Test
    fun theNoticeAfterSendingTakesItBack() {
        val slip = "Sent by mistake $stamp"
        join()
        open {
            copy(slip)
            tap(text(R.string.send_clipboard))
            waitUntil("the computer does not get it") { has(computer, slip) }
            assertEquals(slip, copied())
            tap(text(R.string.take_back_short))
            waitUntil("nothing says that it worked") { shows(text(R.string.taken_back)) }
            waitUntil("somebody still has it") { listOf(computer, runtime.engine).none { has(it, slip) } }
            waitUntil("it is still on the clipboard") { copied() == null }
        }
    }

    @Test
    fun theMenuHasItForAnHour() {
        val now = System.currentTimeMillis()
        val slip = "Copied on the computer $stamp"
        filled(listOf(Filling(now - 61 * 60_000, "An hour old $stamp")))
        join()
        open {
            made(computer.sendText(slip).clip!!)
            waitUntil("it does not arrive") { row(slip) != null }
            // Also on the clipboard, because the computer copied it last.
            waitUntil("it is not on the clipboard") { copied() == slip }
            type(stamp)
            waitUntil("the older one does not show") { entry("An hour old", R.string.action_delete) != null }
            assertNotNull(entry(slip, R.string.take_back))
            assertNull(entry("An hour old", R.string.take_back))
            choose(slip, R.string.take_back)
            waitUntil("somebody still has it") { listOf(computer, runtime.engine).none { has(it, slip) } }
            waitUntil("it is still on the clipboard") { copied() == null }
        }
    }

    @Test
    fun theNotificationTakesBackWhatWasSentInTheBackground() {
        val slip = "Shared by mistake $stamp"
        val manager = context.getSystemService(NotificationManager::class.java)
        fun action() = manager.activeNotifications.firstOrNull { it.id == Notifications.ID_SYNC }?.notification?.actions?.firstOrNull { it.title?.toString() == text(R.string.take_back_short) }
        runtime.settings.update { it.copy(stayConnected = true) }
        join()
        try {
            open {
                waitUntil("the service does not run") { runtime.serviceRunning }
                assertNull(action())
                goHome()
            }
            context.startActivity(
                Intent(context, SendActivity::class.java).setAction(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, slip).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            )
            waitUntil("the computer does not get it") { has(computer, slip) }
            waitUntil("the notification cannot take it back") { action() != null }
            checkNotNull(action()).actionIntent.send()
            waitUntil("somebody still has it") { listOf(computer, runtime.engine).none { has(it, slip) } }
            waitUntil("it is still offered") { action() == null }
        } finally {
            instrumentation.runOnMainSync { runtime.setStayConnected(false) }
        }
    }
}
