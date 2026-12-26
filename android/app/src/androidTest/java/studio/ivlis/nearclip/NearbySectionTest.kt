package studio.ivlis.nearclip

import android.bluetooth.BluetoothManager
import android.content.pm.PackageManager
import android.os.Build
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.After
import org.junit.Assert.assertFalse
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.AppSettings
import studio.ivlis.nearclip.runtime.BluetoothRadio
import studio.ivlis.nearclip.runtime.LocalNetwork
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes

/**
 * "Nearby over Bluetooth" on the devices page (DESIGN §11.12): the switch and what stands under it. An emulator has nobody to connect to over Bluetooth, and before
 * Android 12 the switch cannot be turned on.
 */
@RunWith(AndroidJUnit4::class)
class NearbySectionTest : WithComputer() {
    private val title = text(R.string.nearby_title)
    private val works = Build.VERSION.SDK_INT >= 31 && context.packageManager.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH_LE)
    private val wasOn = works && isOn()

    /** Only where it works: before Android 12 this takes another permission, which Nearclip has no use for. */
    private fun isOn() = context.getSystemService(BluetoothManager::class.java)?.adapter?.isEnabled == true

    private fun turnBluetooth(on: Boolean) {
        shell((if (Build.VERSION.SDK_INT >= 33) "cmd bluetooth_manager " else "svc bluetooth ") + if (on) "enable" else "disable")
        until("Bluetooth follows") { isOn() == on }
    }

    @Before
    fun isOff() = runtime.settings.update { it.copy(nearby = false) }

    @After
    fun asBefore() {
        if (works && isOn() != wasOn) turnBluetooth(wasOn)
        isOff()
        // The process ends after the last test, and the next ones start with what is on the disk.
        Thread.sleep(500)
    }

    private fun switch() = checkNotNull(around(find { it.text?.toString() == title }) { it.isCheckable })

    private fun says(line: Int) {
        waitUntil("it does not say: " + text(line)) { shows(text(line)) }
        val others = LINES - line
        assertFalse("there are two lines", others.any { shows(text(it)) })
    }

    private fun saysNothing() = waitUntil("there is still a line") { LINES.none { shows(text(it)) } }

    @Test
    fun itSaysWhatIsInTheWayAndThatItLooks() {
        assertFalse("it is on without a question", AppSettings().nearby)
        join()
        computer.stop()
        waitUntil("the computer is still there") { runtime.engine.state.value.onlineCount == 0 }
        open(MainActivity.routeIntent(context, Routes.DEVICES)) {
            scrollTo(title)
            assertFalse(isChecked(switch()))
            saysNothing()
            if (works) turnOnAndOff() else cannotBeTurnedOn()
        }
    }

    private fun cannotBeTurnedOn() {
        scrollTo(text(R.string.nearby_unsupported))
        assertFalse("it can be turned on", switch().isEnabled)
        shot("nearby/unsupported")
    }

    private fun turnOnAndOff() {
        // What Android was told stays when the test runs again.
        val isNew = BluetoothRadio.needsPermission(context)
        tap(title)
        if (isNew) refuseAndAllow()
        if (wasOn) {
            says(R.string.nearby_looking)
            shot("nearby/looking")
            turnBluetooth(false)
            says(R.string.nearby_off)
            shot("nearby/off")
            turnBluetooth(true)
            says(R.string.nearby_looking)
        } else {
            says(R.string.nearby_off)
        }
        tap(title)
        saysNothing()
        assertFalse("it stays on", isChecked(switch()))
    }

    private fun refuseAndAllow() {
        // The button has another name when Android asks for the second time, and after that it does not ask any more.
        waitUntil("Android does not ask") {
            shows(text(R.string.nearby_denied)) || find { it.viewIdResourceName?.contains("id/permission_deny_") == true }?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true
        }
        says(R.string.nearby_denied)
        waitUntil("nothing leads to the settings") { button(text(R.string.fix_open_settings)) != null }
        shot("nearby/denied")
        // As in the settings of the app, which have one switch for the group of these permissions.
        for (permission in BluetoothRadio.PERMISSIONS + LocalNetwork.missing(context)) instrumentation.uiAutomation.grantRuntimePermission(context.packageName, permission)
    }

    private companion object {
        val LINES = setOf(R.string.nearby_off, R.string.nearby_denied, R.string.nearby_looking)
    }
}
