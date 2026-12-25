package studio.ivlis.nearclip.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.widget.Toast
import kotlinx.coroutines.launch
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.Nearclip

/** For what has to wait until the history has been read, when Nearclip was not running. */
fun BroadcastReceiver.finishLater(context: Context, block: suspend (Nearclip) -> Unit) {
    val runtime = Nearclip.get(context)
    val pending = goAsync()
    runtime.scope.launch { try { block(runtime) } finally { pending.finish() } }
}

/** Resume and "Take back" from the persistent notification, and at the end of a pause; Decline from the pairing notification; Copy from a code. */
class NotificationActionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val rt = Nearclip.get(context)
        when (intent.action) {
            ACTION_RESUME -> rt.setPaused(false)
            ACTION_PAUSE_OVER -> rt.resumeIfDue()
            ACTION_DECLINE_PAIRING -> rt.engine.answerPairPrompt(false)
            ACTION_COPY_CODE -> finishLater(context) {
                val copied = intent.getStringExtra(EXTRA_CLIP_ID)?.let { id -> rt.copyCode(id) } == true
                // Android 13 and later confirm a copy themselves.
                if (copied && Build.VERSION.SDK_INT < 33) Toast.makeText(context, R.string.copied, Toast.LENGTH_SHORT).show()
            }
            ACTION_TAKE_BACK -> intent.getStringExtra(EXTRA_CLIP_ID)?.let { rt.takeBack(listOf(it)) }
        }
    }

    companion object {
        const val ACTION_RESUME = "studio.ivlis.nearclip.action.RESUME"
        const val ACTION_PAUSE_OVER = "studio.ivlis.nearclip.action.PAUSE_OVER"
        const val ACTION_DECLINE_PAIRING = "studio.ivlis.nearclip.action.DECLINE_PAIRING"
        const val ACTION_COPY_CODE = "studio.ivlis.nearclip.action.COPY_CODE"
        const val ACTION_TAKE_BACK = "studio.ivlis.nearclip.action.TAKE_BACK"
        const val EXTRA_CLIP_ID = "studio.ivlis.nearclip.extra.CLIP_ID"
    }
}

/** Restarts the background connection after a reboot or an app update. */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
            Nearclip.get(context).ensureService()
        }
    }
}
