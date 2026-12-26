package studio.ivlis.nearclip.ui

import android.content.Context
import android.text.format.DateUtils
import androidx.compose.ui.graphics.Color
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.LinkTitles
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.TextColor
import studio.ivlis.nearclip.core.model.TextTools
import studio.ivlis.nearclip.runtime.AppSettings
import java.text.NumberFormat
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import java.time.ZoneId
import java.time.format.TextStyle
import java.util.Date
import java.util.Locale

object Format {
    private const val MINUTE = 60_000L
    private const val HOUR = 60 * MINUTE
    private const val DAY = 24 * HOUR

    private fun locale(context: Context): Locale = context.resources.configuration.locales[0] ?: Locale.getDefault()

    /** "just now", "5 min ago", "3 h ago", "2 d ago", then a date. */
    fun relative(context: Context, ts: Long, now: Long): String {
        val d = (now - ts).coerceAtLeast(0)
        val r = context.resources
        return when {
            d < MINUTE -> context.getString(R.string.just_now)
            d < HOUR -> (d / MINUTE).toInt().let { r.getQuantityString(R.plurals.minutes_ago, it, it) }
            d < DAY -> (d / HOUR).toInt().let { r.getQuantityString(R.plurals.hours_ago, it, it) }
            d < 7 * DAY -> (d / DAY).toInt().let { r.getQuantityString(R.plurals.days_ago, it, it) }
            else -> shortDate(context, ts, now)
        }
    }

    fun shortDate(context: Context, ts: Long, now: Long): String {
        val zone = ZoneId.systemDefault()
        val date = Instant.ofEpochMilli(ts).atZone(zone).toLocalDate()
        val sameYear = date.year == Instant.ofEpochMilli(now).atZone(zone).year
        // The locale's own order and words for "Dec 11" / "Dec 11, 2025" (12월 11일, 12月11日, 11. Dez.).
        val format = android.icu.text.DateFormat.getInstanceForSkeleton(if (sameYear) "MMMd" else "yMMMd", locale(context))
        format.timeZone = android.icu.util.TimeZone.getDefault()
        return format.format(java.util.Date(ts))
    }

    /** History section titles: Today / Yesterday / weekday / date (DESIGN §4.4). */
    fun dayTitle(context: Context, ts: Long, now: Long): String {
        val zone = ZoneId.systemDefault()
        val day = Instant.ofEpochMilli(ts).atZone(zone).toLocalDate()
        val today = Instant.ofEpochMilli(now).atZone(zone).toLocalDate()
        return when {
            day == today -> context.getString(R.string.today)
            day == today.minusDays(1) -> context.getString(R.string.yesterday)
            day.isAfter(today.minusDays(7)) -> day.dayOfWeek.getDisplayName(TextStyle.FULL, locale(context))
            else -> shortDate(context, ts, now)
        }
    }

    fun dayKey(ts: Long): LocalDate = Instant.ofEpochMilli(ts).atZone(ZoneId.systemDefault()).toLocalDate()

    fun lastSeen(context: Context, ts: Long?, now: Long): String =
        if (ts == null || ts <= 0) context.getString(R.string.not_nearby)
        else if (now - ts < MINUTE) context.getString(R.string.last_seen_just_now)
        else context.getString(R.string.last_seen, relative(context, ts, now))

    fun platformName(context: Context, platform: String): String = context.getString(
        when (platform) {
            Platform.MAC -> R.string.platform_mac
            Platform.WINDOWS -> R.string.platform_win
            Platform.ANDROID -> R.string.platform_android
            Platform.IOS -> R.string.platform_ios
            Platform.CLI -> R.string.platform_cli
            else -> R.string.platform_other
        },
    )

    /** "Thu, Dec 25, 2026, 5:31 PM", with the hours as the phone is set. */
    fun fullDateTime(context: Context, ts: Long): String = DateUtils.formatDateTime(
        context, ts,
        DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_SHOW_YEAR or DateUtils.FORMAT_SHOW_WEEKDAY or DateUtils.FORMAT_SHOW_TIME or DateUtils.FORMAT_ABBREV_ALL,
    )

    /** "12,480", or "12.480" in German. */
    fun number(context: Context, value: Int): String = NumberFormat.getIntegerInstance(locale(context)).format(value)

    /** "MacBook Pro, Office PC, and iPad". */
    fun list(context: Context, names: List<String>): String = android.icu.text.ListFormatter.getInstance(locale(context)).format(names)

    /** "5:31 PM" or "17:31", as the phone is set. */
    fun time(context: Context, ts: Long): String = android.text.format.DateFormat.getTimeFormat(context).format(Date(ts))

    /** "82%", or "82 %" in German. */
    fun percent(context: Context, value: Int): String = NumberFormat.getPercentInstance(locale(context)).format(value / 100.0)

    /** "Syncing paused", or when it goes on by itself (DESIGN §8.4). */
    fun paused(context: Context, settings: AppSettings): String =
        if (settings.pausedUntil > 0) context.getString(R.string.paused_until, time(context, settings.pausedUntil))
        else context.getString(R.string.syncing_paused)

    /** What {date}, {time}, {weekday} and {clipboard} in a snippet stand for right now (PROTOCOL §13.7). */
    fun placeholders(context: Context, clipboard: String?): Map<String, String> {
        val now = System.currentTimeMillis()
        return mapOf(
            TextTools.DATE to android.text.format.DateFormat.getMediumDateFormat(context).format(Date(now)),
            TextTools.TIME to time(context, now),
            TextTools.WEEKDAY to LocalDate.now().dayOfWeek.getDisplayName(TextStyle.FULL, locale(context)),
            TextTools.CLIPBOARD to clipboard.orEmpty(),
        )
    }

    /** A date found in a text ("2026-12-31" or "2026-12-31T15:30"): "Dec 31", "Dec 31, 3:30 PM", with the year when it is another one. */
    fun foundDate(context: Context, value: String): String {
        val date = LocalDate.parse(value.take(10))
        val time = if (value.length > 10) LocalTime.parse(value.drop(11)) else null
        val hours = when {
            time == null -> ""
            android.text.format.DateFormat.is24HourFormat(context) -> "Hm"
            else -> "hm"
        }
        val format = android.icu.text.DateFormat.getInstanceForSkeleton((if (date.year == LocalDate.now().year) "MMMd" else "yMMMd") + hours, locale(context))
        format.timeZone = android.icu.util.TimeZone.getDefault()
        return format.format(Date.from(date.atTime(time ?: LocalTime.NOON).atZone(ZoneId.systemDefault()).toInstant()))
    }

    fun countdown(seconds: Long): String {
        val s = seconds.coerceAtLeast(0)
        return "%d:%02d".format(Locale.ROOT, s / 60, s % 60)
    }

    /** At most [max] characters, without cutting one in half. */
    fun shortened(text: String, max: Int): String =
        if (text.codePointCount(0, text.length) <= max) text else text.substring(0, text.offsetByCodePoints(0, max))

    /**
     * A link with its letters in place of their codes, as in a browser: "…/wiki/대한민국" for "…/wiki/%EB%8C%80%ED%95%9C…" (DESIGN §10.3). Every
     * other text stays as it is.
     */
    fun legible(text: String): String {
        val address = text.trim()
        val isLink = GroupRules.isLink(if (address.startsWith("www.", ignoreCase = true)) "https://$address" else address)
        return if (isLink) LinkTitles.legible(text) else text
    }

    /** A line for a list. A tab is hardly wider than a hair there, and the cells of a table would run together. */
    fun spaced(line: String): String = line.replace("\t", "   ")
}

/** How a clip is presented in the history (DESIGN §4.4 row rules). */
sealed interface ClipLook {
    data class Text(val preview: String) : ClipLook
    /** [url] is the address as it was copied, [host] and [rest] are how it shows. */
    data class Link(val url: String, val host: String, val rest: String) : ClipLook {
        /** Without "https://" and "www.". */
        val address: String get() = host + rest
    }
    data class ColorCode(val code: String, val color: Color, val formats: TextColor) : ClipLook
    data object Image : ClipLook

    companion object {
        private val LINK = Regex("^(?:(https?)://)?((?:[a-z0-9-]+\\.)+[a-z]{2,63})(?::\\d{1,5})?(/\\S*)?$", RegexOption.IGNORE_CASE)

        fun of(clip: Clip): ClipLook {
            if (clip.isImage) return Image
            val body = clip.body
            // A long text is neither a color nor a link, and stays in its file (§11.2).
            if (body?.isLong == true) return Text(preview(body.start))
            val text = body?.start.orEmpty()
            TextTools.color(text)?.let { c ->
                val code = text.trim()
                return ColorCode(if (code.startsWith("#")) code.uppercase() else code, Color(c.r, c.g, c.b, c.a), c)
            }
            val t = text.trim()
            if (t.length <= 2048 && !t.contains(Regex("\\s"))) {
                val m = LINK.matchEntire(t)
                if (m != null && (m.groupValues[1].isNotEmpty() || t.startsWith("www.", ignoreCase = true))) {
                    val host = m.groupValues[2].lowercase().removePrefix("www.")
                    val afterHost = t.substring(t.indexOf(m.groupValues[2]) + m.groupValues[2].length)
                    val url = if (m.groupValues[1].isEmpty()) "https://${t}" else t
                    return Link(url, host, LinkTitles.legible(afterHost).trimEnd('/'))
                }
            }
            // Also a link, when its host is not one of the usual kind.
            return Text(preview(Format.legible(t)))
        }

        fun isLink(clip: Clip) = of(clip) is Link

        /** The first lines that say something. They are looked for at the beginning only, however long the text is. */
        private fun preview(text: String): String {
            val from = text.indexOfFirst { !it.isWhitespace() }.coerceAtLeast(0)
            return text.substring(from, minOf(text.length, from + 4_000)).lineSequence().map { Format.spaced(it.trimEnd()) }.filter { it.isNotEmpty() }.take(3).joinToString("\n").take(400)
        }
    }
}
