package studio.ivlis.nearclip

import android.app.Notification
import android.app.NotificationManager
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.After
import org.junit.Assume.assumeFalse
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.LocalNetwork
import studio.ivlis.nearclip.runtime.Notifications
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes

/**
 * The permission for the local network (DESIGN §12.7): what asks for it while it is missing, and that all of this goes once it is there. Android ends Nearclip when it is taken
 * away, so tools/acceptance/android_ci.sh does that before. The computer of the test is on this device, and there nobody needs it.
 */
@RunWith(AndroidJUnit4::class)
class LocalNetworkTest : WithComputer() {
    private val title = text(R.string.network_allow)
    private val line = text(R.string.network_notification)

    @After
    fun endTheService() = instrumentation.runOnMainSync { runtime.setStayConnected(false) }

    /** What the notification for the background connection says. */
    private fun notification() = context.getSystemService(NotificationManager::class.java).activeNotifications
        .firstOrNull { it.id == Notifications.ID_SYNC }?.notification?.extras?.getCharSequence(Notification.EXTRA_TEXT)?.toString()

    /** Somebody reads the question first. An answer that is there at once is from Android itself, and leads to the settings. */
    private fun answer(button: String) {
        fun button() = find { it.viewIdResourceName?.contains("id/permission_$button") == true }
        waitUntil("Android does not ask") { button() != null }
        Thread.sleep(600)
        button()!!.performAction(AccessibilityNodeInfo.ACTION_CLICK)
    }

    @Test
    fun everythingAsksForItUntilItIsAllowed() {
        assumeFalse("it is allowed", LocalNetwork.isAllowed(context))
        runtime.settings.update { it.copy(onboardingDone = false, stayConnected = true) }
        open {
            tap(text(R.string.get_started))
            waitUntil("the first start does not ask") { shows(title) }
            Thread.sleep(500)
            shot("network/first-start")
        }
        runtime.settings.update { it.copy(onboardingDone = true) }
        join()
        computer.stop()
        waitUntil("the computer is still there") { runtime.engine.state.value.onlineCount == 0 }
        open(MainActivity.routeIntent(context, Routes.DEVICES)) {
            scrollTo(text(R.string.check_title))
            tap(text(R.string.check_title))
            waitUntil("the check does not say it") { shows(text(R.string.check_local_network)) }
            Thread.sleep(500)
            shot("network/check")
        }
        open {
            waitUntil("the history does not ask") { shows(title) }
            waitUntil("the notification does not ask") { notification() == line }
            shot("network/history")
            tap(text(R.string.allow))
            answer("deny_")
            waitUntil("the history does not ask any more") { button(text(R.string.allow)) != null }
            tap(text(R.string.allow))
            answer("allow_button")
            waitUntil("the history still asks") { !shows(title) }
            waitUntil("the notification still asks") { notification().let { it != null && it != line } }
        }
    }
}
