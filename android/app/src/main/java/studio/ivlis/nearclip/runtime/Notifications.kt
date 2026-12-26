package studio.ivlis.nearclip.runtime

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.IncomingTransfer
import studio.ivlis.nearclip.core.engine.PairPromptInfo
import studio.ivlis.nearclip.core.engine.Sas
import studio.ivlis.nearclip.service.NotificationActionReceiver
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.PauseActivity
import studio.ivlis.nearclip.ui.Routes
import studio.ivlis.nearclip.ui.SendActivity
import java.util.Locale

object Notifications {
    const val CHANNEL_SYNC = "sync"
    const val CHANNEL_PAIRING = "pairing"
    const val CHANNEL_TRANSFERS = "incoming_images"
    const val CHANNEL_CODES = "codes"
    const val CHANNEL_LINKS = "links"
    const val ID_SYNC = 7
    const val ID_PAIRING = 8
    const val ID_TRANSFER = 9
    const val ID_CODE = 10
    const val ID_CODES_HIDDEN = 11
    const val ID_LINK = 12
    private const val GROUP_LINKS = "links"
    private const val LINK_MS = 10 * 60_000L
    private const val IRIS = 0xFF4C5BF5.toInt()
    /** The transfer notification currently shows progress (not "Copied from …" or a failure). */
    @Volatile private var transferProgressShown = false
    /** The clip the transfer notification shows as arrived, so its thumbnail can be filled in later. */
    @Volatile var transferDoneFor: String? = null
        private set

    fun ensureChannels(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java) ?: return
        nm.createNotificationChannels(
            listOf(
                NotificationChannel(CHANNEL_SYNC, context.getString(R.string.channel_sync), NotificationManager.IMPORTANCE_LOW).apply {
                    description = context.getString(R.string.channel_sync_description)
                    setShowBadge(false)
                },
                NotificationChannel(CHANNEL_PAIRING, context.getString(R.string.channel_pairing), NotificationManager.IMPORTANCE_HIGH).apply {
                    description = context.getString(R.string.channel_pairing_description)
                },
                // A quiet banner, like the toast on a computer: once when an image starts coming, once when it is in.
                NotificationChannel(CHANNEL_TRANSFERS, context.getString(R.string.channel_transfers), NotificationManager.IMPORTANCE_HIGH).apply {
                    description = context.getString(R.string.channel_transfers_description)
                    setShowBadge(false)
                    setSound(null, null)
                    enableVibration(false)
                },
                // "A verification code arrived from MacBook Pro. Copy it?" — a banner, like the popup on a computer.
                NotificationChannel(CHANNEL_CODES, context.getString(R.string.channel_codes), NotificationManager.IMPORTANCE_HIGH).apply {
                    description = context.getString(R.string.channel_codes_description)
                    setShowBadge(false)
                },
                // A link the user just sent here from another device: it needs a tap, so it shows as a banner.
                NotificationChannel(CHANNEL_LINKS, context.getString(R.string.open_channel), NotificationManager.IMPORTANCE_HIGH).apply {
                    setShowBadge(false)
                },
            ),
        )
    }

    private fun openApp(context: Context, requestCode: Int): PendingIntent = PendingIntent.getActivity(
        context, requestCode,
        Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_NEW_TASK),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    /**
     * "Nearclip · Connected to 2 devices" with Send clipboard + Pause/Resume (DESIGN §5 Android). With instant
     * capture on and Shizuku stopped (it does when the phone restarts), the header says so. [justSent]: a clip that was sent in the
     * background a moment ago, with "Take back" (DESIGN §11.11). Without [mayUseNetwork] a tap asks for the permission (DESIGN §12.7).
     */
    fun sync(
        context: Context, snap: EngineSnapshot, settings: AppSettings, capture: CaptureStatus? = null, justSent: String? = null, mayUseNetwork: Boolean = true,
    ): Notification {
        val others = snap.otherMembers
        val online = others.filter { it.id in snap.online }
        val needsNetwork = !mayUseNetwork && !settings.paused
        val title = when {
            settings.paused -> Format.paused(context, settings)
            others.isEmpty() -> context.getString(R.string.notification_no_devices)
            online.isEmpty() && needsNetwork -> context.getString(R.string.status_not_connected)
            online.isEmpty() -> context.getString(R.string.notification_looking)
            else -> context.resources.getQuantityString(R.plurals.connected_to_devices, online.size, online.size)
        }
        val text = when {
            settings.paused -> context.getString(R.string.notification_paused_text)
            needsNetwork -> context.getString(R.string.network_notification)
            online.isNotEmpty() -> online.joinToString(", ") { it.name }
            others.isNotEmpty() -> context.getString(R.string.notification_looking_text)
            else -> null
        }
        val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val send = PendingIntent.getActivity(context, 1, SendActivity.clipboardIntent(context), flags)
        // Pausing asks for how long (DESIGN §8.4).
        val toggle = if (settings.paused) {
            PendingIntent.getBroadcast(context, 2, Intent(context, NotificationActionReceiver::class.java).setAction(NotificationActionReceiver.ACTION_RESUME), flags)
        } else {
            PendingIntent.getActivity(context, 2, PauseActivity.intent(context), flags)
        }
        val takeBack = justSent?.let {
            PendingIntent.getBroadcast(context, 9, Intent(context, NotificationActionReceiver::class.java)
                .setAction(NotificationActionReceiver.ACTION_TAKE_BACK).putExtra(NotificationActionReceiver.EXTRA_CLIP_ID, it), flags)
        }
        val open = if (needsNetwork) PendingIntent.getActivity(context, 10, MainActivity.routeIntent(context, Routes.ALLOW_NETWORK).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), flags)
            else openApp(context, 0)
        return NotificationCompat.Builder(context, CHANNEL_SYNC)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(title)
            .setContentText(text)
            .setSubText(if (shizukuStopped(settings, capture)) context.getString(R.string.notification_shizuku_off) else null)
            .setOngoing(true)
            .setSilent(true)
            .setShowWhen(false)
            .setOnlyAlertOnce(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .setContentIntent(open)
            .apply {
                if (takeBack != null) addAction(R.drawable.ic_undo, context.getString(R.string.take_back_short), takeBack)
                if (!settings.paused) addAction(R.drawable.ic_content_paste_go, context.getString(R.string.send_clipboard), send)
            }
            .addAction(
                if (settings.paused) R.drawable.ic_play_arrow else R.drawable.ic_pause,
                context.getString(if (settings.paused) R.string.resume else R.string.pause),
                toggle,
            )
            .build()
    }

    @SuppressLint("MissingPermission")
    fun showPairPrompt(context: Context, prompt: PairPromptInfo) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val decline = PendingIntent.getBroadcast(
            context, 4,
            Intent(context, NotificationActionReceiver::class.java).setAction(NotificationActionReceiver.ACTION_DECLINE_PAIRING),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val n = NotificationCompat.Builder(context, CHANNEL_PAIRING)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.pair_inviter_title, prompt.name))
            .setContentText(context.getString(R.string.pair_prompt_notification, prompt.name, Sas.display(prompt.sas)))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setAutoCancel(true)
            .setTimeoutAfter(120_000)
            .setContentIntent(openApp(context, 3))
            .addAction(0, context.getString(R.string.decline), decline)
            .build()
        try { nm.notify(ID_PAIRING, n) } catch (_: SecurityException) {}
    }

    fun cancelPairPrompt(context: Context) {
        NotificationManagerCompat.from(context).cancel(ID_PAIRING)
    }

    fun shizukuStopped(settings: AppSettings, capture: CaptureStatus?): Boolean =
        settings.instantCapture && capture?.setup == CaptureSetup.NOT_RUNNING

    // ---------------------------------------------------------------- images on their way (PROTOCOL §6.6)

    /** "3.1 / 8.4 MB": both in the unit of the total, so the numbers don't jump between units. */
    fun progressText(context: Context, t: IncomingTransfer): String = when {
        t.total <= 0 -> context.getString(R.string.transfer_preparing)
        t.total >= 1_000_000 -> String.format(Locale.ROOT, "%.1f / %.1f MB", t.received / 1e6, t.total / 1e6)
        else -> String.format(Locale.ROOT, "%d / %d KB", t.received / 1000, maxOf(1L, t.total / 1000))
    }

    /**
     * "Receiving an image from MacBook Pro…" with a progress bar, while Nearclip is not on screen. Only the first post
     * shows the banner; progress updates are quiet. No setSilent: it would put these in one bundle with the sync
     * notification (NotificationCompat's "silent" group), hiding the bar. The channel itself makes no sound.
     */
    @SuppressLint("MissingPermission")
    fun transfer(context: Context, name: String, t: IncomingTransfer) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val percent = ((t.fraction ?: 0f) * 100).toInt()
        val n = NotificationCompat.Builder(context, CHANNEL_TRANSFERS)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.receiving_image_from, name))
            .setContentText(progressText(context, t))
            .setProgress(100, percent, t.total <= 0)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setContentIntent(openApp(context, 5))
            .build()
        transferProgressShown = true
        transferDoneFor = null
        try { nm.notify(ID_TRANSFER, n) } catch (_: SecurityException) {}
    }

    /** The image is in: "Copied from MacBook Pro" (or "Image from …" when it was not copied) for a few seconds. It
     *  replaces the progress notification at once with a banner; the thumbnail comes in a quiet second call. */
    @SuppressLint("MissingPermission")
    fun transferDone(context: Context, clipId: String, title: String, text: String?, thumb: Bitmap?) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val update = transferDoneFor == clipId
        val n = NotificationCompat.Builder(context, CHANNEL_TRANSFERS)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(title)
            .setContentText(text)
            .apply { if (thumb != null) setLargeIcon(thumb) }
            .setOnlyAlertOnce(update)
            .setAutoCancel(true)
            .setTimeoutAfter(4_000)
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setContentIntent(openApp(context, 5))
            .build()
        transferProgressShown = false
        transferDoneFor = clipId
        try { nm.notify(ID_TRANSFER, n) } catch (_: SecurityException) {}
    }

    @SuppressLint("MissingPermission")
    fun transferFailed(context: Context, name: String) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val n = NotificationCompat.Builder(context, CHANNEL_TRANSFERS)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.transfer_failed))
            .setContentText(context.getString(R.string.transfer_failed_body, name))
            .setAutoCancel(true)
            .setTimeoutAfter(8_000)
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setContentIntent(openApp(context, 5))
            .build()
        transferProgressShown = false
        transferDoneFor = null
        try { nm.notify(ID_TRANSFER, n) } catch (_: SecurityException) {}
    }

    /** Removes the progress notification (a "Copied from …" one stays until it times out). */
    fun cancelTransferProgress(context: Context) {
        if (!transferProgressShown) return
        transferProgressShown = false
        NotificationManagerCompat.from(context).cancel(ID_TRANSFER)
    }

    fun cancelTransfer(context: Context) {
        transferProgressShown = false
        transferDoneFor = null
        NotificationManagerCompat.from(context).cancel(ID_TRANSFER)
    }

    // ---------------------------------------------------------------- verification codes (PROTOCOL §6.7)

    /**
     * "Verification code from Junseo's iPhone · 482915 · Copy it?" with a Copy button, while Nearclip is not on screen.
     * The lock screen shows only that a code arrived. Codes expire quickly, and so does the notification. [hidden]: App
     * lock is engaged, so only "New item from …" shows (DESIGN §7.3).
     */
    @SuppressLint("MissingPermission")
    fun code(context: Context, clipId: String, name: String, code: String, expiresAt: Long, hidden: Boolean = false) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val copy = PendingIntent.getBroadcast(
            context, 6,
            Intent(context, NotificationActionReceiver::class.java)
                .setAction(NotificationActionReceiver.ACTION_COPY_CODE)
                .putExtra(NotificationActionReceiver.EXTRA_CLIP_ID, clipId),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val public = NotificationCompat.Builder(context, CHANNEL_CODES)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.code_arrived_public))
            .build()
        val n = NotificationCompat.Builder(context, CHANNEL_CODES)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(if (hidden) R.string.app_lock_new_item else R.string.code_arrived_title, name))
            .setContentText(if (hidden) null else context.getString(R.string.code_arrived_text, code))
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPublicVersion(public)
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setTimeoutAfter((expiresAt - System.currentTimeMillis()).coerceIn(1, Nearclip.CODE_OFFER_MS))
            .setContentIntent(openApp(context, 7))
            .addAction(R.drawable.ic_content_copy, context.getString(R.string.copy), copy)
            .build()
        try { nm.notify(ID_CODE, n) } catch (_: SecurityException) {}
    }

    fun cancelCode(context: Context) {
        NotificationManagerCompat.from(context).cancel(ID_CODE)
    }

    // ---------------------------------------------------------------- links from other devices (PROTOCOL §13.2)

    /**
     * "Link from MacBook Pro · Tap to open", while Nearclip is not on screen: Android lets only a tap open something then. One per
     * link, for ten minutes. False when it cannot be shown.
     */
    @SuppressLint("MissingPermission")
    fun link(context: Context, requestId: String, name: String, open: Intent): Boolean {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return false
        if (nm.getNotificationChannel(CHANNEL_LINKS)?.importance == NotificationManager.IMPORTANCE_NONE) return false
        val tap = PendingIntent.getActivity(context, requestId.hashCode(), open, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = NotificationCompat.Builder(context, CHANNEL_LINKS)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.open_from_title, name))
            .setContentText(context.getString(R.string.open_from_tap))
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setTimeoutAfter(LINK_MS)
            .setContentIntent(tap)
            .setGroup(GROUP_LINKS)
            .build()
        // Several of them share one group, which has no text of its own; a tap on it while it is closed opens the newest link. A
        // group that Android makes on its own would open Nearclip and throw all links away.
        val group = NotificationCompat.Builder(context, CHANNEL_LINKS)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setTimeoutAfter(LINK_MS)
            .setContentIntent(tap)
            .setGroup(GROUP_LINKS)
            .setGroupSummary(true)
            .setGroupAlertBehavior(NotificationCompat.GROUP_ALERT_CHILDREN)
            .build()
        return try {
            nm.notify(requestId, ID_LINK, n)
            nm.notify(ID_LINK, group)
            true
        } catch (_: SecurityException) {
            false
        }
    }

    /** Once: Android 15+ hid a code from Nearclip; the fix is in Settings. */
    @SuppressLint("MissingPermission")
    fun codesHidden(context: Context) {
        val nm = NotificationManagerCompat.from(context)
        if (!nm.areNotificationsEnabled()) return
        val open = PendingIntent.getActivity(
            context, 8,
            MainActivity.routeIntent(context, Routes.SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val n = NotificationCompat.Builder(context, CHANNEL_CODES)
            .setSmallIcon(R.drawable.ic_stat_nearclip)
            .setColor(IRIS)
            .setContentTitle(context.getString(R.string.codes_hidden_title))
            .setContentText(context.getString(R.string.codes_hidden_text))
            .setStyle(NotificationCompat.BigTextStyle().bigText(context.getString(R.string.codes_hidden_text)))
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_DEFAULT)
            .setAutoCancel(true)
            .setContentIntent(open)
            .build()
        try { nm.notify(ID_CODES_HIDDEN, n) } catch (_: SecurityException) {}
    }
}
