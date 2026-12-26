package studio.ivlis.nearclip.ui.home

import android.os.SystemClock
import androidx.annotation.DrawableRes
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DatePicker
import androidx.compose.material3.DatePickerDialog
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SelectableDates
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberDatePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleStartEffect
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.LongMenu
import studio.ivlis.nearclip.ui.components.RemovableChip
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.components.platformIcon
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.ZoneOffset

/** The days of the history to show (DESIGN §9.4). */
sealed class Days(val key: String) {
    data object Today : Days("today")
    data object Yesterday : Days("yesterday")
    /** The last seven, today included. */
    data object Week : Days("week")
    data class One(val date: LocalDate) : Days(date.toString())

    fun has(day: LocalDate, today: LocalDate): Boolean = when (this) {
        Today -> day == today
        Yesterday -> day == today.minusDays(1)
        Week -> day > today.minusDays(7)
        is One -> day == date
    }

    companion object {
        fun of(key: String): Days? = listOf(Today, Yesterday, Week).firstOrNull { it.key == key } ?: runCatching { One(LocalDate.parse(key)) }.getOrNull()
    }
}

/** A device with items in the history. */
data class Source(val id: String, val name: String, val platform: String)

/** What a text can be besides a text, in the order in which it is shown (DESIGN §11.5). */
val SPECIAL_KINDS = listOf(ItemKind.PHONE, ItemKind.EMAIL, ItemKind.ADDRESS, ItemKind.ACCOUNT, ItemKind.DATE, ItemKind.COLOR)

@get:StringRes
val ItemKind.label: Int get() = when (this) {
    ItemKind.TEXT -> R.string.filter_text
    ItemKind.LINK -> R.string.filter_links
    ItemKind.IMAGE -> R.string.filter_images
    ItemKind.PHONE -> R.string.kind_phone
    ItemKind.EMAIL -> R.string.kind_email
    ItemKind.ADDRESS -> R.string.kind_address
    ItemKind.ACCOUNT -> R.string.kind_account
    ItemKind.DATE -> R.string.kind_date
    ItemKind.COLOR -> R.string.kind_color
}

@get:DrawableRes
val ItemKind.icon: Int get() = when (this) {
    ItemKind.TEXT -> R.drawable.ic_notes
    ItemKind.LINK -> R.drawable.ic_link
    ItemKind.IMAGE -> R.drawable.ic_image
    ItemKind.PHONE -> R.drawable.ic_call
    ItemKind.EMAIL -> R.drawable.ic_mail
    ItemKind.ADDRESS -> R.drawable.ic_location_on
    ItemKind.ACCOUNT -> R.drawable.ic_account_balance
    ItemKind.DATE -> R.drawable.ic_event
    ItemKind.COLOR -> R.drawable.ic_palette
}

/**
 * The filters by kind, device and date (DESIGN §9.4, §11.5). They stay while other screens of Nearclip are open, and end when it was left for 10
 * minutes: nobody should look for a new item in a list that hides it.
 */
@Stable
class HistoryFilters(source: Source? = null, days: Days? = null, kind: ItemKind? = null, private var leftAt: Long = 0) {
    var source by mutableStateOf(source)
    var days by mutableStateOf(days)
    var kind by mutableStateOf(kind)
    val areOn: Boolean get() = source != null || days != null || kind != null

    fun clear() {
        source = null
        days = null
        kind = null
    }

    /** What is chosen, to be kept until [choose] brings it back. */
    fun chosen(): List<String> = listOf(source?.id.orEmpty(), source?.name.orEmpty(), source?.platform.orEmpty(), days?.key.orEmpty(), kind?.wire.orEmpty())

    fun choose(kept: List<String>) {
        val (id, name, platform, day, what) = kept
        source = if (id.isEmpty()) null else Source(id, name, platform)
        days = Days.of(day)
        kind = ItemKind.entries.firstOrNull { it.wire == what }
    }

    fun onLeave(now: Long) {
        leftAt = now
    }

    fun onReturn(now: Long) {
        if (leftAt > 0 && now - leftAt >= AWAY_MS) clear()
        leftAt = 0
    }

    companion object {
        const val AWAY_MS = 10 * 60_000L

        val Saver = listSaver<HistoryFilters, String>(
            save = { it.chosen() + it.leftAt.toString() },
            restore = { saved -> HistoryFilters(leftAt = saved.last().toLong()).apply { choose(saved) } },
        )
    }
}

/** Call where the whole app is: the filters follow the activity that comes and goes. */
@Composable
fun rememberHistoryFilters(): HistoryFilters {
    val filters = rememberSaveable(saver = HistoryFilters.Saver) { HistoryFilters() }
    LifecycleStartEffect(filters) {
        filters.onReturn(SystemClock.elapsedRealtime())
        onStopOrDispose { filters.onLeave(SystemClock.elapsedRealtime()) }
    }
    return filters
}

@Composable
private fun label(days: Days): String {
    val context = LocalContext.current
    return when (days) {
        Days.Today -> stringResource(R.string.today)
        Days.Yesterday -> stringResource(R.string.yesterday)
        Days.Week -> stringResource(R.string.filter_week)
        is Days.One -> Format.shortDate(context, days.date.atStartOfDay(ZoneId.systemDefault()).toInstant().toEpochMilli(), System.currentTimeMillis())
    }
}

/** "Filter by kind, device and date" at the end of the search field; filled while a filter is on. [calendar]: the days that have items. */
@Composable
fun FilterButton(filters: HistoryFilters, sources: List<Source>, calendar: Set<LocalDate>, onChange: () -> Unit) {
    var open by remember { mutableStateOf(false) }
    var picking by rememberSaveable { mutableStateOf(false) }
    val (kind, source, days) = Triple(filters.kind, filters.source, filters.days)

    @Composable
    fun choice(text: String, chosen: Boolean, icon: Int? = null, changes: Boolean = true, onClick: () -> Unit) = DropdownMenuItem(
        text = { Text(text, maxLines = 2, overflow = TextOverflow.Ellipsis) },
        leadingIcon = icon?.let { { Sym(it, null) } },
        trailingIcon = if (chosen) ({ Sym(R.drawable.ic_check, null, tint = MaterialTheme.colorScheme.primary) }) else null,
        modifier = Modifier.semantics { role = Role.RadioButton; selected = chosen },
        onClick = {
            open = false
            onClick()
            if (changes) onChange()
        },
    )

    Box {
        IconButton(
            onClick = { open = true },
            colors = if (filters.areOn) IconButtonDefaults.filledIconButtonColors() else IconButtonDefaults.iconButtonColors(),
        ) {
            Sym(R.drawable.ic_filter_list, stringResource(R.string.filter_button))
        }
        // It is longer than most phones. Under its button it leaves the rest of the screen alone.
        val room = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() } - 248.dp
        LongMenu(open, onDismissRequest = { open = false }, Modifier.heightIn(max = room.coerceAtLeast(240.dp))) {
            MenuTitle(stringResource(R.string.filter_kind))
            choice(stringResource(R.string.filter_any_kind), kind == null, R.drawable.ic_category) { filters.kind = null }
            for (k in SPECIAL_KINDS) choice(stringResource(k.label), k == kind, k.icon) { filters.kind = k }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            MenuTitle(stringResource(R.string.filter_device))
            choice(stringResource(R.string.filter_all_devices), source == null, R.drawable.ic_devices) { filters.source = null }
            for (s in sources) choice(s.name, s.id == source?.id, platformIcon(s.platform)) { filters.source = s }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            MenuTitle(stringResource(R.string.filter_date))
            choice(stringResource(R.string.filter_any_time), days == null) { filters.days = null }
            for (d in listOf(Days.Today, Days.Yesterday, Days.Week)) choice(label(d), days == d) { filters.days = d }
            choice(stringResource(R.string.filter_day), days is Days.One, changes = false) { picking = true }
        }
    }
    if (picking) DayDialog(calendar, (days as? Days.One)?.date, onPick = { picking = false; filters.days = Days.One(it); onChange() }, onDismiss = { picking = false })
}

@Composable
private fun MenuTitle(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.titleSmall,
        color = MaterialTheme.colorScheme.primary,
        modifier = Modifier
            .padding(horizontal = 12.dp, vertical = 8.dp)
            .semantics { heading() },
    )
}

/** The filters that are on, under the search field. A tap takes one off. [source]: with the name that the device has now. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun FilterChips(filters: HistoryFilters, source: Source?, modifier: Modifier = Modifier) {
    FlowRow(modifier, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        filters.kind?.let { kind -> stringResource(kind.label).let { RemovableChip(it, stringResource(R.string.filter_remove, it), kind.icon) { filters.kind = null } } }
        if (source != null) RemovableChip(source.name, stringResource(R.string.filter_remove, source.name), platformIcon(source.platform)) { filters.source = null }
        filters.days?.let { days -> label(days).let { RemovableChip(it, stringResource(R.string.filter_remove, it), R.drawable.ic_calendar_month) { filters.days = null } } }
    }
}

/** One day of those in the history. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DayDialog(calendar: Set<LocalDate>, chosen: LocalDate?, onPick: (LocalDate) -> Unit, onDismiss: () -> Unit) {
    // The picker counts days in UTC.
    fun millis(day: LocalDate) = day.atStartOfDay(ZoneOffset.UTC).toInstant().toEpochMilli()
    fun day(millis: Long) = Instant.ofEpochMilli(millis).atZone(ZoneOffset.UTC).toLocalDate()
    val newest = calendar.maxOrNull() ?: LocalDate.now()
    val state = rememberDatePickerState(
        initialSelectedDateMillis = chosen?.let(::millis),
        initialDisplayedMonthMillis = millis(chosen ?: newest),
        yearRange = (calendar.minOrNull() ?: newest).year..newest.year,
        selectableDates = remember(calendar) {
            object : SelectableDates {
                override fun isSelectableDate(utcTimeMillis: Long) = day(utcTimeMillis) in calendar
                override fun isSelectableYear(year: Int) = calendar.any { it.year == year }
            }
        },
    )
    DatePickerDialog(
        onDismissRequest = onDismiss,
        confirmButton = {
            TextButton(onClick = { state.selectedDateMillis?.let { onPick(day(it)) } }, enabled = state.selectedDateMillis != null) { Text(stringResource(R.string.ok)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    ) {
        // Material's heading says "Selected date" also while there is none. The month is enough to start with.
        DatePicker(state, Modifier.verticalScroll(rememberScrollState()).padding(top = 12.dp), title = null, headline = null, showModeToggle = false)
    }
}
