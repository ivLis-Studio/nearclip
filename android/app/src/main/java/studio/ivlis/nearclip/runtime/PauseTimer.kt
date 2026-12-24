package studio.ivlis.nearclip.runtime

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.service.NotificationActionReceiver

/**
 * Ends a pause for a while at its time (DESIGN §8.4), which is kept in the settings. A timer in the process is exact while the
 * phone is awake, an alarm wakes it when it sleeps; setAndAllowWhileIdle needs no permission. A pause that ended while the
 * phone was off ends when Nearclip starts or comes to the front.
 */
class PauseTimer(private val context: Context, private val scope: CoroutineScope, private val onDue: () -> Unit) {
    private var timer: Job? = null

    /** [until]: 0 for no end. */
    fun schedule(until: Long) {
        timer?.cancel()
        timer = null
        val alarms = context.getSystemService(AlarmManager::class.java)
        val due = PendingIntent.getBroadcast(
            context, 9, Intent(context, NotificationActionReceiver::class.java).setAction(NotificationActionReceiver.ACTION_PAUSE_OVER),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        alarms?.cancel(due)
        if (until <= 0) return
        runCatching { alarms?.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, until, due) }
        timer = scope.launch {
            // The delay stands still while the phone sleeps, so look at the clock again.
            while (System.currentTimeMillis() < until) delay(until - System.currentTimeMillis())
            onDue()
        }
    }
}
