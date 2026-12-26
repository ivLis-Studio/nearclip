package studio.ivlis.nearclip.ui.devices

import android.icu.text.DateFormatSymbols
import android.icu.text.ListFormatter
import android.text.format.DateFormat
import androidx.annotation.StringRes
import androidx.compose.foundation.background
import androidx.compose.foundation.indication
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TimeInput
import androidx.compose.material3.TimePicker
import androidx.compose.material3.TimePickerDialog
import androidx.compose.material3.TimePickerDialogDefaults
import androidx.compose.material3.TimePickerDisplayMode
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.material3.rememberTimePickerState
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.model.DeviceRule
import studio.ivlis.nearclip.core.model.GroupRules
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.model.SyncPolicy
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import studio.ivlis.nearclip.ui.components.SectionHeader
import studio.ivlis.nearclip.ui.components.SettingsGroup
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.components.SwitchRow

/**
 * The sync settings of a device (DESIGN §9.12): what goes between it and this device, and what it gets from every device of the
 * group. This device only has the latter. Everything counts at once.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DeviceSyncSheet(device: MemberRecord, snapshot: EngineSnapshot, engine: NearclipEngine, onDismiss: () -> Unit) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        // The color of a screen, so that the groups on it look the same as there.
        containerColor = MaterialTheme.colorScheme.surface,
    ) {
        Column(
            Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(bottom = 16.dp),
        ) {
            if (device.id == snapshot.deviceId) {
                Text(stringResource(R.string.rules_title_this), Modifier.padding(horizontal = 20.dp), style = MaterialTheme.typography.headlineSmall)
                Spacer(Modifier.height(8.dp))
            } else {
                Text(device.name, Modifier.padding(horizontal = 20.dp), style = MaterialTheme.typography.headlineSmall)
                if (snapshot.routes[device.id] == PeerRoute.NEARBY) {
                    Spacer(Modifier.height(8.dp))
                    Hint(stringResource(R.string.nearby_waits))
                }
                SectionHeader(stringResource(R.string.sync_settings))
                PolicyGroup(device.id, engine)
                SectionHeader(stringResource(R.string.rules_title, device.name))
            }
            RuleGroups(device, snapshot, engine)
        }
    }
}

@Composable
private fun PolicyGroup(device: String, engine: NearclipEngine) {
    var policy by remember(device) { mutableStateOf(engine.policyFor(device)) }
    // From before the rules, for those who use them. A switch that was just turned on does not go away under the finger.
    val limited = rememberSaveable(device) { !policy.images || !policy.codes }
    fun change(to: SyncPolicy) {
        policy = to
        engine.setPolicy(device, to)
    }
    SettingsGroup {
        SwitchRow(stringResource(R.string.sync_policy_send), policy.send) { change(policy.copy(send = it)) }
        SwitchRow(stringResource(R.string.sync_policy_receive), policy.receive) { change(policy.copy(receive = it)) }
        if (limited) {
            SwitchRow(stringResource(R.string.sync_policy_images), policy.images) { change(policy.copy(images = it)) }
            SwitchRow(stringResource(R.string.sync_policy_codes), policy.codes) { change(policy.copy(codes = it)) }
        }
    }
}

/** The kinds and the times of one device (PROTOCOL §14.5). */
@Composable
private fun RuleGroups(device: MemberRecord, snapshot: EngineSnapshot, engine: NearclipEngine) {
    val stored = snapshot.rules[device.id] ?: DeviceRule()
    // What was just switched counts before the engine has stored it, so that the next switch builds on it.
    var rule by remember(device.id, stored) { mutableStateOf(stored) }
    var lastTimes by remember(device.id) { mutableStateOf(stored.times ?: Rules.FIRST_TIMES) }
    fun change(to: DeviceRule) {
        rule = to
        to.times?.let { lastTimes = it }
        engine.setRule(device.id, to)
    }

    Hint(stringResource(R.string.rules_info))
    Spacer(Modifier.height(12.dp))
    SettingsGroup {
        for (kind in Rules.kinds(device.platform)) {
            SwitchRow(stringResource(Rules.label(kind)), Rules.has(rule, kind)) { change(Rules.switched(rule, kind, it, device.platform)) }
        }
    }
    Spacer(Modifier.height(16.dp))
    SettingsGroup {
        SwitchRow(stringResource(R.string.rules_times), rule.times != null) { change(rule.copy(times = if (it) lastTimes else null)) }
        rule.times?.let { times ->
            DaysRow(times.days) { change(rule.copy(times = times.copy(days = it))) }
            TimeRow(R.string.rules_from, times.from) { change(rule.copy(times = times.copy(from = it))) }
            TimeRow(R.string.rules_to, times.to) { change(rule.copy(times = times.copy(to = it))) }
        }
    }
    if (rule.times != null) {
        Spacer(Modifier.height(12.dp))
        Hint(stringResource(R.string.rules_times_info))
    }
    val older = snapshot.otherMembers.filter { GroupRules.isOlder(it.app, NearclipEngine.RULES_SINCE) }
    if (!rule.isEmpty && older.isNotEmpty()) {
        val names = ListFormatter.getInstance(LocalConfiguration.current.locales[0]).format(older.map { it.name })
        Spacer(Modifier.height(12.dp))
        Hint(stringResource(R.string.rules_old_devices, names))
    }
}

@Composable
private fun Hint(text: String) {
    Text(text, Modifier.padding(horizontal = 20.dp), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

/** Seven round buttons in the order of the user's calendar. One of them stays on. */
@Composable
private fun DaysRow(days: Set<Int>, onChange: (Set<Int>) -> Unit) {
    val context = LocalContext.current
    Surface(color = MaterialTheme.colorScheme.surfaceContainer, shape = RoundedCornerShape(4.dp), modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(top = 14.dp, bottom = 8.dp)) {
            Text(stringResource(R.string.rules_days), Modifier.padding(horizontal = 20.dp), style = MaterialTheme.typography.titleMedium)
            Row(
                Modifier
                    .padding(horizontal = 14.dp)
                    .widthIn(max = 400.dp),
            ) {
                for (day in Rules.week()) {
                    val on = day in days
                    val name = Rules.dayName(context, day, DateFormatSymbols.WIDE)
                    val touches = remember { MutableInteractionSource() }
                    Box(
                        Modifier
                            .weight(1f)
                            .heightIn(min = 48.dp)
                            .toggleable(on, touches, indication = null, enabled = !on || days.size > 1, role = Role.Checkbox) {
                                onChange(if (it) days + day else days - day)
                            }
                            .semantics { contentDescription = name },
                        contentAlignment = Alignment.Center,
                    ) {
                        Box(
                            Modifier
                                .widthIn(max = 40.dp)
                                .aspectRatio(1f)
                                .clip(CircleShape)
                                .background(if (on) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.surfaceContainerHighest)
                                .indication(touches, ripple()),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                Rules.dayName(context, day, DateFormatSymbols.NARROW),
                                Modifier.clearAndSetSemantics {},
                                color = if (on) MaterialTheme.colorScheme.onPrimary else MaterialTheme.colorScheme.onSurfaceVariant,
                                style = MaterialTheme.typography.labelLarge,
                                softWrap = false,
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun TimeRow(@StringRes title: Int, minute: Int, onChange: (Int) -> Unit) {
    var open by rememberSaveable { mutableStateOf(false) }
    SettingsRow(
        title = stringResource(title),
        onClick = { open = true },
        trailing = { Text(Rules.time(LocalContext.current, minute), color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.titleMedium) },
    )
    if (open) TimeDialog(title, minute, onDismiss = { open = false }, onChoose = onChange)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TimeDialog(@StringRes title: Int, minute: Int, onDismiss: () -> Unit, onChoose: (Int) -> Unit) {
    val time = rememberTimePickerState(minute / 60, minute % 60, DateFormat.is24HourFormat(LocalContext.current))
    var typing by rememberSaveable { mutableStateOf(false) }
    // A phone on its side has no room for the clock.
    val clockFits = LocalWindowInfo.current.containerDpSize.height > TimePickerDialogDefaults.MinHeightForTimePicker
    TimePickerDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(title), Modifier.padding(bottom = 16.dp), style = MaterialTheme.typography.labelLarge) },
        modeToggleButton = {
            if (clockFits) TimePickerDialogDefaults.DisplayModeToggle(
                onDisplayModeChange = { typing = !typing },
                displayMode = if (typing) TimePickerDisplayMode.Input else TimePickerDisplayMode.Picker,
            )
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
        confirmButton = {
            TextButton(onClick = {
                onChoose(time.hour * 60 + time.minute)
                onDismiss()
            }) { Text(stringResource(R.string.ok)) }
        },
    ) {
        if (typing || !clockFits) TimeInput(time) else TimePicker(time)
    }
}
