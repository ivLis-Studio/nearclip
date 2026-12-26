package studio.ivlis.nearclip.ui.devices

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.IconButton
import androidx.compose.material3.LargeTopAppBar
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.Battery
import studio.ivlis.nearclip.core.engine.Repair
import studio.ivlis.nearclip.core.engine.EngineSnapshot
import studio.ivlis.nearclip.core.model.MemberRecord
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import studio.ivlis.nearclip.runtime.DeviceInfo
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.DeviceAvatar
import studio.ivlis.nearclip.ui.components.Form
import studio.ivlis.nearclip.ui.components.SectionHeader
import studio.ivlis.nearclip.ui.components.SettingsGroup
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.home.rememberNow
import studio.ivlis.nearclip.ui.theme.Brand

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DevicesScreen(
    snapshot: EngineSnapshot,
    onBack: () -> Unit,
    onAddDevice: () -> Unit,
    onRename: (String) -> Unit,
    onRemove: (MemberRecord) -> Unit,
    onLeave: () -> Unit,
    suggestRemote: Boolean = false,
    onOpenSettings: () -> Unit = {},
    /** Asks for the permission to use the local network (DESIGN §12.7). */
    onAllowNetwork: () -> Unit = {},
    /** A device that needs pairing again (PROTOCOL §12.8): opens Add device. */
    onPairAgain: () -> Unit = {},
    /** App lock engaged: nothing opens over the lock screen. */
    locked: Boolean = false,
) {
    val scroll = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()
    var renaming by rememberSaveable { mutableStateOf(false) }
    var removeId by rememberSaveable { mutableStateOf<String?>(null) }
    /** The device whose sync settings are open. */
    var syncId by rememberSaveable { mutableStateOf<String?>(null) }
    var leaving by rememberSaveable { mutableStateOf(false) }
    var checking by rememberSaveable { mutableStateOf(false) }
    val context = LocalContext.current
    val rt = studio.ivlis.nearclip.runtime.Nearclip.get(context)
    val now = rememberNow(15_000)
    val others = snapshot.otherMembers.sortedWith(compareBy({ it.id !in snapshot.online }, { it.name.lowercase() }))

    Scaffold(
        modifier = Modifier.nestedScroll(scroll.nestedScrollConnection),
        topBar = {
            LargeTopAppBar(
                title = { Text(stringResource(R.string.my_devices)) },
                navigationIcon = {
                    IconButton(onClick = onBack) { Sym(R.drawable.ic_arrow_back, stringResource(R.string.back)) }
                },
                scrollBehavior = scroll,
            )
        },
    ) { padding ->
        LazyColumn(contentPadding = PaddingValues(top = padding.calculateTopPadding(), bottom = padding.calculateBottomPadding() + 24.dp)) {
            item("me") {
                ThisDeviceCard(
                    snapshot.me?.name ?: snapshot.deviceName, onRename = { renaming = true },
                    rule = snapshot.rules[snapshot.deviceId]?.let { Rules.summary(context, it, snapshot.platform) },
                    // Alone in its group it gets nothing anyway.
                    onRule = if (others.isNotEmpty()) ({ syncId = snapshot.deviceId }) else null,
                )
            }
            if (others.isNotEmpty()) {
                item("others-header") { SectionHeader(stringResource(R.string.other_devices)) }
                item("others") {
                    SettingsGroup {
                        for (m in others) {
                            DeviceRow(m, m.id in snapshot.online, snapshot.routes[m.id], snapshot.lastSeen[m.id], now, onRemove = { removeId = m.id }, onSync = { syncId = m.id },
                                repair = snapshot.repair[m.id], onPairAgain = onPairAgain, battery = snapshot.batteries[m.id], onCheck = { checking = true },
                                rule = snapshot.rules[m.id]?.let { Rules.summary(context, it, m.platform) })
                        }
                    }
                }
                item("check") {
                    TextButton(onClick = { checking = true }, modifier = Modifier.padding(start = 12.dp, end = 12.dp, top = 4.dp)) {
                        Sym(R.drawable.ic_network_check, null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.check_title))
                    }
                }
                if (suggestRemote && others.any { it.id !in snapshot.online }) {
                    item("suggest-remote") {
                        TextButton(onClick = onOpenSettings, modifier = Modifier.padding(horizontal = 12.dp, vertical = 4.dp)) {
                            Sym(R.drawable.ic_public, null, Modifier.size(18.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(stringResource(R.string.remote_suggest))
                        }
                    }
                }
            } else {
                item("none") {
                    Text(
                        stringResource(R.string.no_other_devices),
                        style = MaterialTheme.typography.bodyLarge,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(horizontal = 24.dp, vertical = 20.dp),
                    )
                }
            }
            item("nearby") { NearbySection(rt, isMissing = !snapshot.paused && others.any { it.id !in snapshot.online }, Modifier.padding(top = 12.dp)) }
            item("add") {
                Button(
                    onClick = onAddDevice,
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 20.dp)
                        .heightIn(min = 56.dp),
                ) {
                    Sym(R.drawable.ic_add, null, Modifier.size(20.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.add_device), style = MaterialTheme.typography.titleSmall)
                }
            }
            // Leaving only means something while there is a group to leave.
            if (others.isNotEmpty()) {
                item("advanced") {
                    SectionHeader(stringResource(R.string.advanced))
                    SettingsGroup {
                        SettingsRow(
                            title = stringResource(R.string.leave_action),
                            summary = stringResource(R.string.leave_supporting),
                            icon = R.drawable.ic_logout,
                            titleColor = MaterialTheme.colorScheme.error,
                            iconTint = MaterialTheme.colorScheme.error,
                            onClick = { leaving = true },
                        )
                    }
                }
            }
        }
    }

    if (checking && !locked) ConnectionCheckSheet(rt, onAllowNetwork, onPairAgain = onPairAgain, onOpenSettings = onOpenSettings, onDismiss = { checking = false })
    // It goes when the device leaves the group.
    snapshot.members.firstOrNull { it.id == syncId && !it.removed && !locked }?.let { device ->
        DeviceSyncSheet(device, snapshot, rt.engine, onDismiss = { syncId = null })
    }
    if (renaming) {
        RenameDialog(snapshot.me?.name ?: snapshot.deviceName, onDismiss = { renaming = false }, onSave = { onRename(it); renaming = false })
    }
    val target = removeId?.let { id -> snapshot.members.firstOrNull { it.id == id } }
    if (target != null) {
        AlertDialog(
            onDismissRequest = { removeId = null },
            icon = { Sym(R.drawable.ic_link_off, null) },
            title = { Text(stringResource(R.string.remove_title, target.name)) },
            text = { Text(stringResource(R.string.remove_body)) },
            confirmButton = {
                TextButton(onClick = { onRemove(target); removeId = null }) {
                    Text(stringResource(R.string.remove), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = { removeId = null }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    if (leaving) {
        AlertDialog(
            onDismissRequest = { leaving = false },
            icon = { Sym(R.drawable.ic_logout, null) },
            title = { Text(stringResource(R.string.leave_title)) },
            text = { Text(stringResource(R.string.leave_body)) },
            confirmButton = {
                TextButton(onClick = { onLeave(); leaving = false }) {
                    Text(stringResource(R.string.leave_confirm), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = { leaving = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
private fun ThisDeviceCard(name: String, onRename: () -> Unit, rule: String?, onRule: (() -> Unit)?) {
    val muted = MaterialTheme.colorScheme.onPrimaryContainer.copy(alpha = 0.8f)
    Surface(
        color = MaterialTheme.colorScheme.primaryContainer,
        contentColor = MaterialTheme.colorScheme.onPrimaryContainer,
        shape = RoundedCornerShape(28.dp),
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 8.dp),
    ) {
        Column {
            Row(Modifier.padding(start = 20.dp, top = 20.dp, bottom = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                DeviceAvatar(
                    platform = Form.own(LocalContext.current),
                    size = 56.dp,
                    container = MaterialTheme.colorScheme.primary,
                    content = MaterialTheme.colorScheme.onPrimary,
                )
                Spacer(Modifier.width(16.dp))
                Column(Modifier.weight(1f)) {
                    Text(stringResource(R.string.this_device), style = MaterialTheme.typography.labelLarge)
                    Text(name, style = MaterialTheme.typography.headlineSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        DeviceInfo.model + " · " + DeviceInfo.osLabel,
                        style = MaterialTheme.typography.bodyMedium,
                        color = muted,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                IconButton(onClick = onRename) {
                    Sym(R.drawable.ic_edit, stringResource(R.string.rename_device))
                }
            }
            if (onRule != null) {
                HorizontalDivider(color = MaterialTheme.colorScheme.onPrimaryContainer.copy(alpha = 0.16f))
                Row(
                    Modifier
                        .clickable(onClick = onRule)
                        .heightIn(min = 56.dp)
                        .padding(horizontal = 20.dp, vertical = 12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Sym(R.drawable.ic_tune, null, Modifier.size(24.dp))
                    Spacer(Modifier.width(16.dp))
                    Column(Modifier.weight(1f)) {
                        Text(stringResource(R.string.rules_title_this), style = MaterialTheme.typography.titleSmall)
                        if (rule != null) Text(rule, style = MaterialTheme.typography.bodyMedium, color = muted)
                    }
                    Spacer(Modifier.width(8.dp))
                    Sym(R.drawable.ic_chevron_right, null)
                }
            }
        }
    }
}

@Composable
private fun DeviceRow(
    m: MemberRecord, online: Boolean, route: PeerRoute?, lastSeen: Long?, now: Long, onRemove: () -> Unit, onSync: () -> Unit,
    repair: String? = null, onPairAgain: () -> Unit = {}, battery: Battery? = null, onCheck: () -> Unit = {},
    /** What it gets, when that is not everything (DESIGN §9.12). */
    rule: String? = null,
) {
    val context = LocalContext.current
    var menu by remember { mutableStateOf(false) }
    val status = when {
        repair != null -> stringResource(R.string.repair_needed)
        !online -> Format.lastSeen(context, lastSeen, now)
        route == PeerRoute.REMOTE -> stringResource(R.string.connected_remote)
        route == PeerRoute.LAN -> stringResource(R.string.connected_same_network)
        route == PeerRoute.NEARBY -> stringResource(R.string.connected_nearby)
        else -> stringResource(R.string.connected)
    }
    val model = m.model?.takeIf { it.isNotBlank() } ?: Format.platformName(context, m.platform)
    SettingsRow(
        title = m.name,
        summary = null,
        onClick = onSync,
        trailing = {
            Box {
                IconButton(onClick = { menu = true }) { Sym(R.drawable.ic_more_vert, stringResource(R.string.more_actions)) }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.sync_settings)) },
                        leadingIcon = { Sym(R.drawable.ic_tune, null) },
                        onClick = { menu = false; onSync() },
                    )
                    if (!online) DropdownMenuItem(
                        text = { Text(stringResource(R.string.check_title)) },
                        leadingIcon = { Sym(R.drawable.ic_network_check, null) },
                        onClick = { menu = false; onCheck() },
                    )
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.remove_device), color = MaterialTheme.colorScheme.error) },
                        leadingIcon = { Sym(R.drawable.ic_link_off, null, tint = MaterialTheme.colorScheme.error) },
                        onClick = { menu = false; onRemove() },
                    )
                }
            }
        },
        leading = {
            DeviceAvatar(Form.of(m), online = online, container = MaterialTheme.colorScheme.secondaryContainer)
        },
        subtitle = {
            Column {
                StatusLine(
                    model, status,
                    color = when {
                        repair != null -> Brand.Warning
                        online -> Brand.OnlineText
                        else -> MaterialTheme.colorScheme.onSurfaceVariant
                    },
                    repair = repair != null,
                    remote = online && route == PeerRoute.REMOTE,
                    battery = battery.takeIf { online },
                )
                if (rule != null) RuleLine(rule)
                if (repair != null) {
                    // It missed a key change or uses another key: it has to be paired again (DESIGN §7.2).
                    Text(
                        stringResource(if (repair == Repair.MISMATCH) R.string.repair_mismatch else R.string.repair_rekey),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    TextButton(onClick = onPairAgain, contentPadding = PaddingValues(horizontal = 0.dp, vertical = 4.dp)) {
                        Text(stringResource(R.string.repair_pair_again))
                    }
                }
            }
        },
    )
}

@Composable
private fun SettingsRow(
    title: String,
    summary: String?,
    onClick: () -> Unit,
    leading: @Composable () -> Unit,
    subtitle: @Composable () -> Unit,
    trailing: @Composable () -> Unit,
) {
    Surface(color = MaterialTheme.colorScheme.surfaceContainer, shape = RoundedCornerShape(4.dp), modifier = Modifier.fillMaxWidth()) {
        Row(
            Modifier
                .clickable(onClickLabel = stringResource(R.string.sync_settings), onClick = onClick)
                .padding(start = 16.dp, top = 14.dp, bottom = 14.dp, end = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            leading()
            Spacer(Modifier.width(16.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Spacer(Modifier.height(2.dp))
                if (summary != null) Text(summary) else subtitle()
            }
            trailing()
        }
    }
}

/** "MacBook Pro · Connected · Same network · 82%" (DESIGN §8.7). What does not fit goes to the next line. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun StatusLine(model: String, status: String, color: Color, repair: Boolean, remote: Boolean, battery: Battery?) {
    val style = MaterialTheme.typography.bodyMedium
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    // The symbols grow with the letters.
    val symbol = Modifier.size(with(LocalDensity.current) { 14.sp.toDp() })
    FlowRow(itemVerticalAlignment = Alignment.CenterVertically) {
        Text("$model · ", style = style, color = muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (repair) {
                Sym(R.drawable.ic_error, null, symbol, tint = color)
                Spacer(Modifier.width(4.dp))
            }
            Text(status, Modifier.weight(1f, fill = false), style = style, color = color)
            if (remote) {
                Spacer(Modifier.width(4.dp))
                Sym(R.drawable.ic_public, null, symbol, tint = color)
            }
            if (battery != null) Text(" · ", Modifier.align(Alignment.Bottom), style = style, color = muted)
        }
        if (battery != null) {
            val spoken = stringResource(if (battery.charging) R.string.battery_charging else R.string.battery_a11y, battery.level.toString())
            Row(Modifier.clearAndSetSemantics { contentDescription = spoken }, verticalAlignment = Alignment.CenterVertically) {
                Sym(if (battery.charging) R.drawable.ic_battery_charging_full else R.drawable.ic_battery_full, null, symbol, tint = muted)
                Spacer(Modifier.width(2.dp))
                Text(Format.percent(LocalContext.current, battery.level), style = style, color = muted)
            }
        }
    }
}

@Composable
private fun RuleLine(rule: String) {
    val muted = MaterialTheme.colorScheme.onSurfaceVariant
    val (symbol, above) = with(LocalDensity.current) { 14.sp.toDp() to 3.sp.toDp() }
    Row {
        Sym(R.drawable.ic_tune, stringResource(R.string.sync_settings), Modifier.padding(top = above).size(symbol), tint = muted)
        Spacer(Modifier.width(4.dp))
        Text(rule, style = MaterialTheme.typography.bodyMedium, color = muted)
    }
}

@Composable
fun RenameDialog(current: String, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    // Opens focused with the current name selected, so typing replaces it.
    var value by remember { mutableStateOf(TextFieldValue(current, TextRange(0, current.length))) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }
    val trimmed = value.text.trim()
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.rename_device)) },
        text = {
            OutlinedTextField(
                value = value,
                onValueChange = { if (it.text.length <= 64) value = it },
                singleLine = true,
                label = { Text(stringResource(R.string.device_name)) },
                supportingText = { Text("${value.text.length} / 64") },
                keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Words, imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { if (trimmed.isNotEmpty()) onSave(trimmed) }),
                modifier = Modifier
                    .fillMaxWidth()
                    .focusRequester(focus),
            )
        },
        confirmButton = {
            TextButton(onClick = { onSave(trimmed) }, enabled = trimmed.isNotEmpty()) { Text(stringResource(R.string.save)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
