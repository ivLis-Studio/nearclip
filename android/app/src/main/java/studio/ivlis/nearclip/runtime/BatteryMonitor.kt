package studio.ivlis.nearclip.runtime

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import androidx.core.content.ContextCompat

/**
 * This phone's battery level for the other devices (DESIGN §8.7, PROTOCOL §13.3). Android reports every small change, so
 * Nearclip listens only while a device is connected; without one, or while syncing is paused, nothing runs. Main thread.
 */
class BatteryMonitor(private val context: Context, private val onLevel: (level: Int?, charging: Boolean) -> Unit) {
    private var receiver: BroadcastReceiver? = null

    fun setWanted(on: Boolean) {
        if (on == (receiver != null)) return
        val old = receiver
        if (old != null) {
            receiver = null
            runCatching { context.unregisterReceiver(old) }
            // An old level must not be the first thing the next device hears.
            onLevel(null, false)
            return
        }
        val new = object : BroadcastReceiver() {
            private var last: Pair<Int?, Boolean>? = null

            override fun onReceive(context: Context, intent: Intent) {
                val told = read(intent)
                if (told == last) return
                last = told
                onLevel(told.first, told.second)
            }
        }
        receiver = new
        // Sticky: the current level arrives right away.
        ContextCompat.registerReceiver(context, new, IntentFilter(Intent.ACTION_BATTERY_CHANGED), ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    private fun read(intent: Intent): Pair<Int?, Boolean> {
        val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
        val present = intent.getBooleanExtra(BatteryManager.EXTRA_PRESENT, true)
        if (!present || level < 0 || scale <= 0) return null to false
        val status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
        return level * 100 / scale to (status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL)
    }
}
