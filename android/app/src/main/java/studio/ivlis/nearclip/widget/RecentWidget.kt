package studio.ivlis.nearclip.widget

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.view.View
import android.widget.RemoteViews
import android.widget.Toast
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.service.finishLater
import studio.ivlis.nearclip.ui.ClipLook
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.SendActivity
import studio.ivlis.nearclip.ui.home.ClipGroups

/**
 * Home-screen widget "Recent" (DESIGN §7.4): up to three recent items that are neither sensitive nor codes, a tap copies
 * one on this device only; "Send clipboard" opens the transparent activity of the Quick Settings tile. With App lock on
 * it shows "Nearclip is locked" without contents.
 */
class RecentWidget : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, appWidgetIds: IntArray) {
        finishLater(context) { runtime -> render(context, runtime.widgetContent(), manager, appWidgetIds) }
    }

    data class Item(val id: String, val title: String)

    data class Content(val locked: Boolean, val items: List<Item>)

    companion object {
        private val rows = listOf(R.id.widget_item_0, R.id.widget_item_1, R.id.widget_item_2)

        /** The newest rows of history (DESIGN §4.4), without sensitive items and codes. */
        fun content(context: Context, snap: EngineSnapshot, locked: Boolean, hidden: Set<String>, now: Long): Content {
            if (locked) return Content(true, emptyList())
            val recent = snap.history.asSequence().filter { it.groupId == snap.groupId && it.id !in hidden }.take(60).toList()
            val items = ClipGroups.of(recent, snap.groupId, snap.deviceId).clips.asSequence()
                .filter { !it.isSensitive && !it.isCode && !it.isExpired(now) }
                .take(rows.size)
                .map { Item(it.id, title(context, it)) }
                .toList()
            return Content(false, items)
        }

        fun update(context: Context, content: Content) {
            val manager = AppWidgetManager.getInstance(context) ?: return
            val ids = runCatching { manager.getAppWidgetIds(ComponentName(context, RecentWidget::class.java)) }.getOrNull() ?: return
            if (ids.isNotEmpty()) render(context, content, manager, ids)
        }

        private fun render(context: Context, content: Content, manager: AppWidgetManager, ids: IntArray) {
            val views = RemoteViews(context.packageName, R.layout.widget_recent)
            val flags = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
            views.setOnClickPendingIntent(R.id.widget_send, PendingIntent.getActivity(context, 20, SendActivity.clipboardIntent(context), flags))
            val open = PendingIntent.getActivity(
                context, 21,
                Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP), flags,
            )
            views.setOnClickPendingIntent(R.id.widget_title, open)
            rows.forEachIndexed { i, row ->
                val item = content.items.getOrNull(i)
                if (item == null) {
                    views.setViewVisibility(row, View.GONE)
                } else {
                    views.setViewVisibility(row, View.VISIBLE)
                    views.setTextViewText(row, item.title)
                    views.setContentDescription(row, context.getString(R.string.widget_copy_item, item.title))
                    views.setOnClickPendingIntent(row, PendingIntent.getBroadcast(context, 30 + i, WidgetCopyReceiver.intent(context, item.id), flags))
                }
            }
            val message = when {
                content.locked -> R.string.app_lock_locked
                content.items.isEmpty() -> R.string.empty_title
                else -> null
            }
            if (message == null) {
                views.setViewVisibility(R.id.widget_message_box, View.GONE)
            } else {
                views.setViewVisibility(R.id.widget_message_box, View.VISIBLE)
                views.setTextViewText(R.id.widget_message, context.getString(message))
                views.setTextViewCompoundDrawablesRelative(R.id.widget_message, 0, if (content.locked) R.drawable.ic_widget_lock else 0, 0, 0)
                views.setOnClickPendingIntent(R.id.widget_message_box, open)
            }
            runCatching { manager.updateAppWidget(ids, views) }
        }

        private fun title(context: Context, c: Clip): String {
            if (c.isImage) {
                val w = c.w
                val h = c.h
                return if (w != null && h != null) context.getString(R.string.image_title_size, w, h) else context.getString(R.string.image_title)
            }
            val page = c.title
            val look = if (page != null) ClipLook.of(c) else null
            // What the page is called, and where it is (DESIGN §9.7).
            if (look is ClipLook.Link) return page + "\n" + look.address
            return Format.legible(c.body?.start.orEmpty()).trim().lines().map { Format.spaced(it.trim()) }.filter { it.isNotEmpty() }.take(2).joinToString("\n").take(200)
        }
    }
}

/** A tap on a widget row: copies that item on this device only. */
class WidgetCopyReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val id = intent.getStringExtra(EXTRA_CLIP_ID) ?: return
        finishLater(context) { runtime ->
            // Android 13 and later confirm a copy themselves.
            if (runtime.copyFromWidget(id) && Build.VERSION.SDK_INT < 33) Toast.makeText(context, R.string.copied, Toast.LENGTH_SHORT).show()
        }
    }

    companion object {
        private const val ACTION_COPY = "studio.ivlis.nearclip.action.WIDGET_COPY"
        private const val EXTRA_CLIP_ID = "studio.ivlis.nearclip.extra.CLIP_ID"

        fun intent(context: Context, clipId: String): Intent =
            Intent(context, WidgetCopyReceiver::class.java).setAction(ACTION_COPY).putExtra(EXTRA_CLIP_ID, clipId)
    }
}
