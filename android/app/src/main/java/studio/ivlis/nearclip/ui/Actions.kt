package studio.ivlis.nearclip.ui

import android.content.ClipData
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.CalendarContract
import android.provider.Settings
import androidx.core.content.FileProvider
import androidx.core.net.toUri
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.OpenUrl
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.TextAction
import studio.ivlis.nearclip.runtime.InstantCapture
import studio.ivlis.nearclip.runtime.SendOutcome
import studio.ivlis.nearclip.runtime.UiMessage
import java.io.File
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import java.time.ZoneOffset

object Actions {
    fun share(context: Context, clip: Clip, file: File?) {
        val intent = if (clip.isImage && file != null) {
            val uri = FileProvider.getUriForFile(context, context.packageName + ".files", file)
            Intent(Intent.ACTION_SEND).setType(clip.mime ?: "image/png").putExtra(Intent.EXTRA_STREAM, uri)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                // With this the permission to read it also goes to the share sheet, which shows the image.
                .apply { clipData = ClipData.newRawUri(null, uri) }
        } else {
            Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, clip.text ?: "")
        }
        val chooser = Intent.createChooser(intent, null)
            .putExtra(Intent.EXTRA_EXCLUDE_COMPONENTS, arrayOf(ComponentName(context, SendActivity::class.java)))
        // Android refuses to hand on a text that is too long.
        try { context.startActivity(chooser) } catch (_: Exception) {}
    }

    fun openLink(context: Context, url: String): Boolean = try {
        // Browsers register for the scheme in lower case, and QR codes often are in capitals.
        context.startActivity(Intent(Intent.ACTION_VIEW, url.toUri().normalizeScheme()).addCategory(Intent.CATEGORY_BROWSABLE))
        true
    } catch (_: Exception) {
        false
    }

    /**
     * Opens a link another device sent (DESIGN §8.1): a web link in the browser, a number in the dialer, which does not call by
     * itself. Null for everything else, whatever the engine let through.
     */
    fun linkIntent(url: String): Intent? = when {
        OpenUrl.isLink(url) -> Intent(Intent.ACTION_VIEW, url.toUri().normalizeScheme()).addCategory(Intent.CATEGORY_BROWSABLE)
        OpenUrl.isCall(url) -> dial(url.substringAfter(':'))
        else -> null
    }?.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)

    private fun dial(number: String) = Intent(Intent.ACTION_DIAL, Uri.fromParts("tel", number, null))

    /** Does what a text offers (DESIGN §8.1): dial, write a mail, look at a map, open a link or prepare a calendar event. */
    fun perform(context: Context, action: TextAction, text: String): Boolean {
        val intent = when (action.kind) {
            TextAction.Kind.PHONE -> dial(action.value)
            TextAction.Kind.EMAIL -> Intent(Intent.ACTION_SENDTO, Uri.fromParts("mailto", action.value, null))
            TextAction.Kind.ADDRESS -> Intent(Intent.ACTION_VIEW, ("geo:0,0?q=" + Uri.encode(action.value)).toUri())
            TextAction.Kind.URL -> return openLink(context, action.value)
            TextAction.Kind.DATE -> newEvent(action.value, text)
        }
        return try {
            context.startActivity(intent)
            true
        } catch (_: Exception) {
            // Phones without a maps app still have a browser.
            action.kind == TextAction.Kind.ADDRESS && openLink(context, "https://www.google.com/maps/search/?api=1&query=" + Uri.encode(action.value))
        }
    }

    /** A new event at a date found in [text], titled with its first line: an hour long, or all day without a time. The user saves it. */
    internal fun newEvent(value: String, text: String): Intent {
        val date = LocalDate.parse(value.take(10))
        val time = if (value.length > 10) LocalTime.parse(value.drop(11)) else null
        val zone = ZoneId.systemDefault()
        // Some calendars read the start of an all-day event in local time and others in UTC: at this moment it is that day in both.
        val begin: Instant = if (time != null) date.atTime(time).atZone(zone).toInstant()
        else maxOf(date.atStartOfDay(zone).toInstant(), date.atStartOfDay(ZoneOffset.UTC).toInstant())
        val title = text.lineSequence().map { it.trim() }.firstOrNull { it.isNotEmpty() }.orEmpty()
        return Intent(Intent.ACTION_INSERT, CalendarContract.Events.CONTENT_URI)
            .putExtra(CalendarContract.Events.TITLE, Format.shortened(title, 80))
            .putExtra(CalendarContract.EXTRA_EVENT_BEGIN_TIME, begin.toEpochMilli())
            .putExtra(CalendarContract.EXTRA_EVENT_END_TIME, begin.toEpochMilli() + 60 * 60_000L)
            .putExtra(CalendarContract.EXTRA_EVENT_ALL_DAY, time == null)
    }

    /**
     * Tailscale's sign-in page in a Custom Tab (in-app browser; sign-in providers reject WebViews). Built by hand —
     * the Custom Tabs protocol is just these extras — so no androidx.browser dependency is needed.
     */
    fun openSignIn(context: Context, url: String) {
        val intent = Intent(Intent.ACTION_VIEW, url.toUri()).addCategory(Intent.CATEGORY_BROWSABLE)
            .putExtras(Bundle().apply { putBinder("android.support.customtabs.extra.SESSION", null) })
            .putExtra("android.support.customtabs.extra.TITLE_VISIBILITY", 1)
            .putExtra("androidx.browser.customtabs.extra.SHARE_STATE", 2)
        try { context.startActivity(intent) } catch (_: Exception) { openLink(context, url) }
    }

    /** Lets the user review Android's current battery policy for Nearclip. */
    fun openBatterySettings(context: Context) {
        runCatching {
            context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, "package:${context.packageName}".toUri()))
        }
    }

    /** Shizuku on Google Play, or its download page where there is no Play Store (instant capture setup). */
    fun getShizuku(context: Context) {
        val market = Intent(Intent.ACTION_VIEW, "market://details?id=${InstantCapture.SHIZUKU_PACKAGE}".toUri())
        try { context.startActivity(market) } catch (_: Exception) { openLink(context, "https://shizuku.rikka.app/download/") }
    }

    fun openShizuku(context: Context) {
        val intent = context.packageManager.getLaunchIntentForPackage(InstantCapture.SHIZUKU_PACKAGE)
        if (intent == null) getShizuku(context) else runCatching { context.startActivity(intent) }
    }

    /** User-facing text for a send result (snackbar in the app, toast from background surfaces). */
    fun sendMessage(context: Context, outcome: SendOutcome): String = when (outcome) {
        is SendOutcome.Sent -> when {
            outcome.peers > 0 -> context.resources.getQuantityString(R.plurals.sent_to_devices, outcome.peers, outcome.peers)
            outcome.members > 0 -> context.getString(R.string.sent_saved)
            else -> context.getString(R.string.sent_no_devices)
        }
        SendOutcome.Paused -> context.getString(R.string.send_paused)
        SendOutcome.Empty -> context.getString(R.string.clipboard_empty)
        SendOutcome.Sensitive -> context.getString(R.string.clipboard_sensitive)
        SendOutcome.AlreadySynced -> context.getString(R.string.clipboard_already_synced)
        SendOutcome.FileQueued -> context.getString(R.string.transfer_queued)
    SendOutcome.TooLarge -> context.getString(R.string.too_large_to_sync)
        SendOutcome.Unreadable -> context.getString(R.string.image_unreadable)
        SendOutcome.ImagesOff -> context.getString(R.string.images_off)
        SendOutcome.Failed -> context.getString(R.string.send_failed)
    }

    /** What became of "Take back" (DESIGN §11.11). */
    fun takenBack(context: Context, message: UiMessage.TakenBack): String =
        if (message.old.isEmpty()) context.getString(R.string.taken_back) else context.getString(R.string.taken_back_old, Format.list(context, message.old))
}
