package studio.ivlis.nearclip.ui.devices

import android.content.Context
import android.icu.text.DateFormatSymbols
import android.text.format.DateFormat
import androidx.annotation.StringRes
import androidx.core.text.util.LocalePreferences
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.model.RuleKind
import studio.ivlis.nearclip.core.model.RuleTimes
import java.util.Date
import java.util.TimeZone

/** What a rule looks like to the user (DESIGN §9.12), in the switches of the sync settings and as "Links · Weekdays 09:00–18:00". */
object Rules {
    private val WEEKDAYS = setOf(1, 2, 3, 4, 5)
    private val WEEKEND = setOf(6, 7)
    /** Until the user says something else. */
    val FIRST_TIMES = RuleTimes(WEEKDAYS, 9 * 60, 18 * 60)

    /** The kinds with a switch, in the order they are named in. Copied files only go to computers by themselves. */
    fun kinds(platform: String): List<RuleKind> =
        RuleKind.entries.filter { it != RuleKind.FILE || platform != Platform.ANDROID && platform != Platform.IOS }

    @StringRes
    fun label(kind: RuleKind): Int = when (kind) {
        RuleKind.TEXT -> R.string.rules_text
        RuleKind.LINK -> R.string.rules_links
        RuleKind.IMAGE -> R.string.rules_images
        RuleKind.FILE -> R.string.rules_files
        RuleKind.CODE -> R.string.rules_codes
    }

    fun has(rule: DeviceRule, kind: RuleKind): Boolean = rule.kinds?.contains(kind) ?: true

    /** [rule] with the switch of [kind] turned [on] or off. Phones have none for copied files: they get them unless they get nothing. */
    fun switched(rule: DeviceRule, kind: RuleKind, on: Boolean, platform: String): DeviceRule {
        val shown = kinds(platform)
        val chosen = shown.filter { if (it == kind) on else has(rule, it) }
        return rule.copy(kinds = when (chosen.size) {
            0 -> emptySet()
            shown.size -> null
            else -> RuleKind.entries.filter { it in chosen || it !in shown }.toSet()
        })
    }

    /** The days, 1 = Monday, in the order of the user's calendar. */
    fun week(first: String = LocalePreferences.getFirstDayOfWeek()): List<Int> {
        val start = listOf("mon", "tue", "wed", "thu", "fri", "sat", "sun").indexOf(first).coerceAtLeast(0)
        return List(7) { (start + it) % 7 + 1 }
    }

    /** What a device with this [rule] gets, or null when it gets everything. */
    fun summary(context: Context, rule: DeviceRule, platform: String): String? {
        val shown = kinds(platform)
        val given = shown.filter { has(rule, it) }
        if (given.isEmpty()) return context.getString(R.string.rules_nothing)
        return listOfNotNull(
            if (given.size < shown.size) list(context, given.map { context.getString(label(it)) }) else null,
            rule.times?.let { days(context, it.days) + hours(context, it) },
        ).joinToString(" · ").ifEmpty { null }
    }

    private fun days(context: Context, days: Set<Int>): String = when (days) {
        (1..7).toSet() -> context.getString(R.string.rules_every_day)
        WEEKDAYS -> context.getString(R.string.rules_weekdays)
        WEEKEND -> context.getString(R.string.rules_weekend)
        else -> list(context, week().filter { it in days }.map { dayName(context, it, DateFormatSymbols.ABBREVIATED) })
    }

    /** Nothing when it is the whole day. */
    private fun hours(context: Context, times: RuleTimes): String =
        // A line does not end between "9:00" and "AM".
        if (times.from == times.to) "" else " " + (time(context, times.from) + "–" + time(context, times.to)).replace(' ', '\u00A0')

    /** A day in the [width] of [DateFormatSymbols]: "Monday", "Mon" or "M". */
    fun dayName(context: Context, day: Int, width: Int): String =
        // They begin with an empty name and Sunday.
        DateFormatSymbols.getInstance(locale(context)).getWeekdays(DateFormatSymbols.STANDALONE, width)[day % 7 + 1]

    /** A minute of the day as "09:00" or "9:00 AM", as the phone is set. */
    fun time(context: Context, minute: Int): String =
        DateFormat.getTimeFormat(context).apply { timeZone = TimeZone.getTimeZone("UTC") }.format(Date(minute * 60_000L))

    /** "Text, Links". The lists of the system end with an "and", which is too much for this line. */
    private fun list(context: Context, names: List<String>): String =
        names.joinToString(if (locale(context).language in setOf("ja", "zh")) "、" else ", ")

    private fun locale(context: Context) = context.resources.configuration.locales[0]
}
