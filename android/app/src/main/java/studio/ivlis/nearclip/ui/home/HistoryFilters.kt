package studio.ivlis.nearclip.ui.home

import android.os.SystemClock
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DatePicker
import androidx.compose.material3.DatePickerDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.InputChip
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
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleStartEffect
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.ui.Format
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

/**
 * The filters by device and date (DESIGN §9.4). They stay while other screens of Nearclip are open, and end when it was left for 10
 * minutes: nobody should look for a new item in a list that hides it.
 */
@Stable
class HistoryFilters(source: Source? = null, days: Days? = null, private var leftAt: Long = 0) {
    var source by mutableStateOf(source)
    var days by mutableStateOf(days)
    val areOn: Boolean get() = source != null || days != null

    fun clear() {
        source = null
        days = null
    }

    fun onLeave(now: Long) {
        leftAt = now
    }

    fun onReturn(now: Long) {
        if (leftAt > 0 && now - leftAt >= AWAY_MS) clear()
        leftAt = 0
    }

    fun shows(clip: Clip, today: LocalDate): Boolean =
        (source == null || clip.src == source?.id) && days?.has(Format.dayKey(clip.orderingTs), today) != false

    companion object {
        const val AWAY_MS = 10 * 60_000L

        val Saver = listSaver<HistoryFilters, String>(
            save = { f -> listOf(f.source?.id.orEmpty(), f.source?.name.orEmpty(), f.source?.platform.orEmpty(), f.days?.key.orEmpty(), f.leftAt.toString()) },
            restore = { (id, name, platform, days, leftAt) ->
                HistoryFilters(if (id.isEmpty()) null else Source(id, name, platform), Days.of(days), leftAt.toLong())
            },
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

/** What history search looks through (DESIGN §4.4, §8.6, §9.4). Masked sensitive text is not searchable (§7.1). */
fun Clip.matches(query: String, sourceName: String): Boolean =
    !isSensitive && text?.contains(query, ignoreCase = true) == true ||
        listOfNotNull(imageText, title, app, folder.takeIf { pinned }, sourceName).any { it.contains(query, ignoreCase = true) }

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

/** "Filter by device and date" at the end of the search field; filled while a filter is on. [calendar]: the days that have items. */
@Composable
fun FilterButton(sources: List<Source>, source: Source?, days: Days?, calendar: Set<LocalDate>, onSource: (Source?) -> Unit, onDays: (Days?) -> Unit) {
    var open by remember { mutableStateOf(false) }
    var picking by rememberSaveable { mutableStateOf(false) }

    @Composable
    fun choice(text: String, chosen: Boolean, icon: Int? = null, onClick: () -> Unit) = DropdownMenuItem(
        text = { Text(text, maxLines = 2, overflow = TextOverflow.Ellipsis) },
        leadingIcon = icon?.let { { Sym(it, null) } },
        trailingIcon = if (chosen) ({ Sym(R.drawable.ic_check, null, tint = MaterialTheme.colorScheme.primary) }) else null,
        modifier = Modifier.semantics { role = Role.RadioButton; selected = chosen },
        onClick = {
            open = false
            onClick()
        },
    )

    Box {
        IconButton(
            onClick = { open = true },
            colors = if (source == null && days == null) IconButtonDefaults.iconButtonColors() else IconButtonDefaults.filledIconButtonColors(),
        ) {
            Sym(R.drawable.ic_filter_list, stringResource(R.string.filter_button))
        }
        DropdownMenu(open, onDismissRequest = { open = false }) {
            MenuTitle(stringResource(R.string.filter_device))
            choice(stringResource(R.string.filter_all_devices), source == null, R.drawable.ic_devices) { onSource(null) }
            for (s in sources) choice(s.name, s.id == source?.id, platformIcon(s.platform)) { onSource(s) }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))
            MenuTitle(stringResource(R.string.filter_date))
            choice(stringResource(R.string.filter_any_time), days == null) { onDays(null) }
            for (d in listOf(Days.Today, Days.Yesterday, Days.Week)) choice(label(d), days == d) { onDays(d) }
            choice(stringResource(R.string.filter_day), days is Days.One) { picking = true }
        }
    }
    if (picking) DayDialog(calendar, (days as? Days.One)?.date, onPick = { picking = false; onDays(Days.One(it)) }, onDismiss = { picking = false })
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

/** The filters that are on, under the search field. A tap takes one off. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun FilterChips(source: Source?, days: Days?, onSource: (Source?) -> Unit, onDays: (Days?) -> Unit, modifier: Modifier = Modifier) {
    FlowRow(modifier, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        if (source != null) ActiveFilter(source.name, platformIcon(source.platform)) { onSource(null) }
        if (days != null) ActiveFilter(label(days), R.drawable.ic_calendar_month) { onDays(null) }
    }
}

@Composable
private fun ActiveFilter(name: String, icon: Int, onRemove: () -> Unit) {
    val remove = stringResource(R.string.filter_remove, name)
    InputChip(
        selected = true,
        onClick = onRemove,
        label = { Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.widthIn(max = 220.dp)) },
        leadingIcon = { Sym(icon, null, Modifier.size(18.dp)) },
        trailingIcon = { Sym(R.drawable.ic_close, null, Modifier.size(18.dp)) },
        modifier = Modifier.clearAndSetSemantics {
            role = Role.Button
            contentDescription = remove
            onClick { onRemove(); true }
        },
    )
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
