package studio.ivlis.nearclip.ui.settings

import android.content.Intent
import androidx.core.net.toUri
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.text.format.Formatter
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.IconButton
import androidx.compose.material3.LargeTopAppBar
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.VerticalDivider
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import studio.ivlis.nearclip.BuildConfig
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.StorageUsage
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.tailnet.TailnetStatus
import studio.ivlis.nearclip.runtime.AppSettings
import studio.ivlis.nearclip.runtime.CaptureSetup
import studio.ivlis.nearclip.runtime.CaptureStatus
import studio.ivlis.nearclip.runtime.CodeStatus
import studio.ivlis.nearclip.runtime.OcrLanguage
import studio.ivlis.nearclip.ui.Actions
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.PauseDialog
import studio.ivlis.nearclip.ui.components.SectionHeader
import studio.ivlis.nearclip.ui.components.SettingsGroup
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.home.EarlierHistory
import studio.ivlis.nearclip.ui.home.EarlierHistoryRow
import studio.ivlis.nearclip.ui.theme.Brand

class SettingsActions(
    /** For this long, or until it is turned off (DESIGN §8.4). */
    val setPaused: (paused: Boolean, forMs: Long?) -> Unit,
    val update: ((AppSettings) -> AppSettings) -> Unit,
    val setStayConnected: (Boolean) -> Unit,
    val clearHistory: () -> Unit,
    val openLicenses: () -> Unit,
    val setRemoteEnabled: (Boolean) -> Unit = {},
    val signIn: () -> Unit = {},
    val signOut: () -> Unit = {},
    val retryRemote: () -> Unit = {},
    val setInstantCapture: (Boolean) -> Unit = {},
    val allowInstantCapture: () -> Unit = {},
    val refreshCapture: () -> Unit = {},
    val setForwardCodes: (Boolean) -> Unit = {},
    val refreshCodes: () -> Unit = {},
    val unhideCodes: () -> Unit = {},
    val openCodeAccess: () -> Unit = {},
    val openAppInfo: () -> Unit = {},
    val copyCodesCommand: () -> Unit = {},
    /** App lock (DESIGN §7.3). */
    val setAppLock: (Boolean) -> Unit = {},
    /** Storage (PROTOCOL §12.9): deletes every received file on this device. */
    val deleteReceivedFiles: () -> Unit = {},
    /** Where received files go, null for Nearclip itself (DESIGN §9.13). */
    val chooseFilesFolder: (Uri?) -> Unit = {},
    /** Backup (DESIGN §9.11). */
    val createBackup: () -> Unit = {},
    val restoreBackup: () -> Unit = {},
    /** Everything the other devices still have from before this one was added (DESIGN §11.3). */
    val getHistory: () -> Unit = {},
    /** The editor for a rule, or for a new one (DESIGN §11.4). */
    val openRule: (AutoFolder?) -> Unit = {},
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    settings: AppSettings,
    actions: SettingsActions,
    onBack: () -> Unit,
    tailnet: TailnetStatus = TailnetStatus.OFF,
    remoteAvailable: Boolean = false,
    signingIn: Boolean = false,
    capture: CaptureStatus = CaptureStatus(CaptureSetup.NOT_INSTALLED),
    codes: CodeStatus = CodeStatus(),
    codesRestricted: Boolean = false,
    codesCommand: String = "",
    storage: StorageUsage? = null,
    /** Nothing can be written to the folder for received files. */
    filesFolderFailing: Boolean = false,
    /** There is something in the history. */
    canBackUp: Boolean = true,
    earlier: EarlierHistory = EarlierHistory(),
    /** Folders that fill themselves. */
    rules: List<AutoFolder> = emptyList(),
    /** What a device is called, by its id. */
    nameOf: (String) -> String = { it },
    /** Biometrics or a screen lock is set up (checked again whenever Settings is shown). */
    lockAvailable: () -> Boolean = { true },
    /** App lock engaged: nothing opens over the lock screen. */
    locked: Boolean = false,
) {
    val context = LocalContext.current
    val scroll = TopAppBarDefaults.exitUntilCollapsedScrollBehavior()
    var textRetentionOpen by rememberSaveable { mutableStateOf(false) }
    var imageRetentionOpen by rememberSaveable { mutableStateOf(false) }
    var languagesOpen by rememberSaveable { mutableStateOf(false) }
    var clearOpen by rememberSaveable { mutableStateOf(false) }
    var captureOpen by rememberSaveable { mutableStateOf(false) }
    var codesOpen by rememberSaveable { mutableStateOf(false) }
    var batteryOk by rememberSaveable { mutableStateOf(true) }
    var notificationsOk by rememberSaveable { mutableStateOf(true) }
    var lockAfterOpen by rememberSaveable { mutableStateOf(false) }
    var deleteFilesOpen by rememberSaveable { mutableStateOf(false) }
    var fileSetting by rememberSaveable { mutableStateOf<FileSetting?>(null) }
    var pauseOpen by rememberSaveable { mutableStateOf(false) }
    var canLock by remember { mutableStateOf(true) }
    LifecycleResumeEffect(Unit) {
        val pm = context.getSystemService(PowerManager::class.java)
        batteryOk = pm?.isIgnoringBatteryOptimizations(context.packageName) == true
        notificationsOk = NotificationManagerCompat.from(context).areNotificationsEnabled()
        canLock = lockAvailable()
        actions.refreshCapture() // Shizuku may have been installed or started meanwhile
        actions.refreshCodes() // notification access may have been allowed meanwhile
        onPauseOrDispose {}
    }

    @Composable
    fun toggle(title: Int, summary: Int?, icon: Int, checked: Boolean, enabled: Boolean = true, onChange: (Boolean) -> Unit) {
        SettingsRow(
            title = stringResource(title),
            summary = summary?.let { stringResource(it) },
            icon = icon,
            onClick = { onChange(!checked) },
            checked = checked,
            enabled = enabled,
            trailing = { Switch(checked = checked, onCheckedChange = null, enabled = enabled) },
        )
    }

    Scaffold(
        modifier = Modifier.nestedScroll(scroll.nestedScrollConnection),
        topBar = {
            LargeTopAppBar(
                title = { Text(stringResource(R.string.settings)) },
                navigationIcon = { IconButton(onClick = onBack) { Sym(R.drawable.ic_arrow_back, stringResource(R.string.back)) } },
                scrollBehavior = scroll,
            )
        },
    ) { padding ->
        LazyColumn(contentPadding = PaddingValues(top = padding.calculateTopPadding(), bottom = padding.calculateBottomPadding() + 32.dp)) {
            item("sync") {
                SectionHeader(stringResource(R.string.section_sync))
                SettingsGroup {
                    PauseRow(settings, onOpen = { pauseOpen = true }, onSwitch = { actions.setPaused(it, null) })
                    toggle(R.string.auto_apply, R.string.auto_apply_summary, R.drawable.ic_content_paste, settings.autoApply) { v -> actions.update { it.copy(autoApply = v) } }
                    InstantCaptureRow(
                        settings, capture,
                        onOpen = { captureOpen = true },
                        // Turning on always goes through the sheet: it says what is needed and what happens.
                        onSwitch = { on -> if (on) captureOpen = true else actions.setInstantCapture(false) },
                    )
                    toggle(R.string.sync_images, R.string.sync_images_summary, R.drawable.ic_image, settings.syncImages) { v -> actions.update { it.copy(syncImages = v) } }
                    toggle(R.string.setting_photo_location, R.string.setting_photo_location_info, R.drawable.ic_location_off, settings.removePhotoLocation) { v ->
                        actions.update { it.copy(removePhotoLocation = v) }
                    }
                    toggle(R.string.setting_clean_links, R.string.setting_clean_links_info, R.drawable.ic_cleaning_services, settings.cleanLinks) { v ->
                        actions.update { it.copy(cleanLinks = v) }
                    }
                    toggle(R.string.setting_open_links, R.string.setting_open_links_info, R.drawable.ic_open_in_new, settings.openLinks) { v ->
                        actions.update { it.copy(openLinks = v) }
                    }
                    // Copied files from computers wait for the user on phones by default (PROTOCOL §12.7).
                    toggle(R.string.receive_copied_files, R.string.receive_copied_files_summary, R.drawable.ic_folder_zip, settings.receiveCopiedFiles) { v ->
                        actions.update { it.copy(receiveCopiedFiles = v) }
                    }
                    FilesFolderRow(settings.filesFolder, filesFolderFailing, onOpen = { fileSetting = FileSetting.FOLDER })
                    CodeForwardingRow(
                        settings, codes,
                        onOpen = { codesOpen = true },
                        onSwitch = { on ->
                            actions.setForwardCodes(on)
                            if (on && !codes.access) codesOpen = true
                        },
                    )
                }
            }
            item("receive") {
                SectionHeader(stringResource(R.string.receive_auto))
                SettingsGroup { ReceiveRows(settings, onOpen = { fileSetting = it }) }
                Text(
                    stringResource(R.string.receive_auto_info),
                    Modifier.padding(start = 20.dp, end = 20.dp, top = 12.dp),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                )
            }
            if (remoteAvailable) {
                item("remote") {
                    SectionHeader(stringResource(R.string.section_remote))
                    SettingsGroup {
                        toggle(R.string.remote_toggle, R.string.remote_summary, R.drawable.ic_public, settings.remoteEnabled) { actions.setRemoteEnabled(it) }
                        if (settings.remoteEnabled) RemoteRows(tailnet, signingIn, actions, paused = settings.paused)
                    }
                }
            }
            item("open") {
                SectionHeader(stringResource(R.string.section_on_open))
                SettingsGroup {
                    toggle(R.string.send_on_open, R.string.send_on_open_summary, R.drawable.ic_send, settings.sendOnOpen) { v -> actions.update { it.copy(sendOnOpen = v) } }
                    toggle(R.string.copy_newest_on_open, R.string.copy_newest_on_open_summary, R.drawable.ic_content_copy, settings.copyNewestOnOpen) { v -> actions.update { it.copy(copyNewestOnOpen = v) } }
                }
            }
            item("background") {
                SectionHeader(stringResource(R.string.section_background))
                SettingsGroup {
                    toggle(R.string.stay_connected, R.string.stay_connected_summary, R.drawable.ic_sync, settings.stayConnected) { actions.setStayConnected(it) }
                    SettingsRow(
                        title = stringResource(R.string.battery_title),
                        summary = stringResource(if (batteryOk) R.string.battery_unrestricted else R.string.battery_optimized),
                        icon = R.drawable.ic_battery_charging_full,
                        onClick = { Actions.openBatterySettings(context) },
                    )
                    SettingsRow(
                        title = stringResource(R.string.notifications_title),
                        summary = stringResource(if (notificationsOk) R.string.notifications_on else R.string.notifications_off),
                        icon = R.drawable.ic_notifications,
                        onClick = {
                            val intent = Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                            runCatching { context.startActivity(intent) }
                        },
                    )
                }
            }
            item("privacy") {
                SectionHeader(stringResource(R.string.section_privacy))
                SettingsGroup {
                    SettingsRow(
                        title = stringResource(R.string.skip_password_managers),
                        summary = stringResource(R.string.skip_password_managers_summary),
                        icon = R.drawable.ic_password,
                        trailing = { Sym(R.drawable.ic_check_circle_filled, stringResource(R.string.always_on), tint = MaterialTheme.colorScheme.primary) },
                    )
                    SettingsRow(
                        title = stringResource(R.string.no_server),
                        summary = stringResource(R.string.local_only_summary),
                        icon = R.drawable.ic_lock,
                    )
                    toggle(R.string.detect_sensitive, R.string.detect_sensitive_summary, R.drawable.ic_visibility_off, settings.detectSensitive) { v ->
                        actions.update { it.copy(detectSensitive = v) }
                    }
                    toggle(
                        R.string.setting_clear_sensitive, R.string.setting_clear_sensitive_info, R.drawable.ic_content_paste_off,
                        settings.clearSensitive, enabled = settings.detectSensitive,
                    ) { v -> actions.update { it.copy(clearSensitive = v) } }
                    AppLockRows(settings, canLock, onSwitch = actions.setAppLock, onLockAfter = { lockAfterOpen = true })
                    toggle(R.string.setting_hide_capture, R.string.setting_hide_capture_info, R.drawable.ic_visibility_lock, settings.hideCapture) { v ->
                        actions.update { it.copy(hideCapture = v) }
                    }
                }
            }
            item("history") {
                SectionHeader(stringResource(R.string.section_history))
                SettingsGroup {
                    if (earlier.shows) EarlierHistoryRow(earlier, actions.getHistory)
                    SettingsRow(
                        title = stringResource(R.string.retention_text),
                        summary = stringResource(retentionLabel(settings.retentionDays)),
                        icon = R.drawable.ic_history,
                        onClick = { textRetentionOpen = true },
                    )
                    SettingsRow(
                        title = stringResource(R.string.retention_images),
                        summary = stringResource(retentionLabel(settings.retentionImageDays)),
                        icon = R.drawable.ic_image,
                        onClick = { imageRetentionOpen = true },
                    )
                    Note(stringResource(R.string.history_limit))
                    toggle(R.string.setting_link_previews, R.string.setting_link_previews_info, R.drawable.ic_link, settings.linkPreviews) { v ->
                        actions.update { it.copy(linkPreviews = v) }
                    }
                    toggle(R.string.setting_image_search, R.string.setting_image_search_info, R.drawable.ic_image_search, settings.searchImages) { v ->
                        actions.update { it.copy(searchImages = v) }
                    }
                    SettingsRow(
                        title = stringResource(R.string.ocr_languages),
                        summary = languageNames(OcrLanguage.chosen(context, settings)),
                        icon = R.drawable.ic_translate,
                        onClick = { languagesOpen = true },
                    )
                    SettingsRow(
                        title = stringResource(R.string.clear_history),
                        summary = stringResource(R.string.clear_history_summary),
                        icon = R.drawable.ic_delete_sweep,
                        titleColor = MaterialTheme.colorScheme.error,
                        iconTint = MaterialTheme.colorScheme.error,
                        onClick = { clearOpen = true },
                    )
                }
            }
            item("sorting") {
                SectionHeader(stringResource(R.string.sorting_title))
                AutoFolderRows(rules, nameOf, actions.openRule)
                Text(
                    stringResource(R.string.sorting_info),
                    Modifier.padding(start = 20.dp, end = 20.dp, top = 12.dp),
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    style = MaterialTheme.typography.bodyMedium,
                )
            }
            item("backup") {
                SectionHeader(stringResource(R.string.backup_title))
                SettingsGroup {
                    SettingsRow(
                        title = stringResource(R.string.backup_create),
                        summary = stringResource(R.string.backup_info),
                        icon = R.drawable.ic_archive,
                        enabled = canBackUp,
                        onClick = actions.createBackup,
                    )
                    SettingsRow(title = stringResource(R.string.backup_restore), icon = R.drawable.ic_settings_backup_restore, onClick = actions.restoreBackup)
                }
            }
            item("storage") {
                SectionHeader(stringResource(R.string.section_storage))
                SettingsGroup {
                    val files = storage?.let {
                        pluralStringResource(R.plurals.storage_files, it.files, it.files, Formatter.formatShortFileSize(context, it.fileBytes))
                    }
                    val images = storage?.let {
                        stringResource(R.string.storage_images_value, it.images, Formatter.formatShortFileSize(context, it.imageBytes))
                    }
                    SettingsRow(title = stringResource(R.string.transfer_library), summary = files ?: " ", icon = R.drawable.ic_download)
                    SettingsRow(title = stringResource(R.string.storage_images), summary = images ?: " ", icon = R.drawable.ic_image)
                    SettingsRow(
                        title = stringResource(R.string.storage_delete_files),
                        icon = R.drawable.ic_delete,
                        titleColor = MaterialTheme.colorScheme.error,
                        iconTint = MaterialTheme.colorScheme.error,
                        onClick = if ((storage?.files ?: 0) > 0) ({ deleteFilesOpen = true }) else null,
                    )
                }
            }
            item("about") {
                SectionHeader(stringResource(R.string.section_about))
                SettingsGroup {
                    UpdateRow()
                    SettingsRow(
                        title = stringResource(R.string.app_name),
                        summary = stringResource(R.string.version_line, BuildConfig.VERSION_NAME) + "\n" + stringResource(R.string.local_only),
                        icon = R.drawable.ic_info,
                    )
                    SettingsRow(
                        title = stringResource(R.string.licenses),
                        icon = R.drawable.ic_description,
                        onClick = actions.openLicenses,
                        trailing = { Sym(R.drawable.ic_chevron_right, null, tint = MaterialTheme.colorScheme.onSurfaceVariant) },
                    )
                }
            }
        }
    }

    if (pauseOpen && !locked) {
        PauseDialog(onPause = { actions.setPaused(true, it); pauseOpen = false }, onDismiss = { pauseOpen = false })
    }
    fileSetting?.takeIf { !locked }?.let { FileSettingDialog(it, settings, actions, onDismiss = { fileSetting = null }) }
    if (textRetentionOpen) {
        RetentionDialog(R.string.retention_text, settings.retentionDays, onDismiss = { textRetentionOpen = false }) { days -> actions.update { it.copy(retentionDays = days) } }
    }
    if (imageRetentionOpen) {
        RetentionDialog(R.string.retention_images, settings.retentionImageDays, onDismiss = { imageRetentionOpen = false }) { days -> actions.update { it.copy(retentionImageDays = days) } }
    }
    if (languagesOpen) {
        LanguagesDialog(OcrLanguage.chosen(context, settings), onDismiss = { languagesOpen = false }) { languages -> actions.update { it.copy(ocrLanguages = languages) } }
    }
    if (clearOpen) {
        AlertDialog(
            onDismissRequest = { clearOpen = false },
            icon = { Sym(R.drawable.ic_delete_sweep, null) },
            title = { Text(stringResource(R.string.clear_history_title)) },
            text = { Text(stringResource(R.string.clear_history_body)) },
            confirmButton = {
                TextButton(onClick = { actions.clearHistory(); clearOpen = false }) {
                    Text(stringResource(R.string.clear), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = { clearOpen = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    if (deleteFilesOpen) {
        AlertDialog(
            onDismissRequest = { deleteFilesOpen = false },
            icon = { Sym(R.drawable.ic_delete, null) },
            text = { Text(stringResource(R.string.storage_delete_body)) },
            confirmButton = {
                TextButton(onClick = { actions.deleteReceivedFiles(); deleteFilesOpen = false }) {
                    Text(stringResource(R.string.delete), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = { deleteFilesOpen = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    if (lockAfterOpen) {
        var choice by rememberSaveable { mutableIntStateOf(settings.lockAfterMinutes) }
        AlertDialog(
            onDismissRequest = { lockAfterOpen = false },
            title = { Text(stringResource(R.string.app_lock_after)) },
            text = {
                Column {
                    for (minutes in LOCK_AFTER) {
                        Row(
                            Modifier
                                .fillMaxWidth()
                                .selectable(selected = choice == minutes, onClick = { choice = minutes }, role = Role.RadioButton)
                                .padding(vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            RadioButton(selected = choice == minutes, onClick = null)
                            Spacer(Modifier.padding(start = 12.dp))
                            Text(stringResource(lockAfterLabel(minutes)), style = MaterialTheme.typography.bodyLarge)
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    actions.update { it.copy(lockAfterMinutes = choice) }
                    lockAfterOpen = false
                }) { Text(stringResource(R.string.ok)) }
            },
            dismissButton = { TextButton(onClick = { lockAfterOpen = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    if (captureOpen) {
        InstantCaptureSheet(
            on = settings.instantCapture,
            stayConnected = settings.stayConnected,
            st = capture,
            actions = CaptureSheetActions(
                turnOn = { actions.setInstantCapture(true) },
                turnOff = { actions.setInstantCapture(false) },
                getShizuku = { Actions.getShizuku(context) },
                openShizuku = { Actions.openShizuku(context) },
                allow = actions.allowInstantCapture,
            ),
            onDismiss = { captureOpen = false },
        )
    }
    if (codesOpen) {
        CodeForwardingSheet(
            on = settings.forwardCodes,
            hidden = settings.codesHidden,
            st = codes,
            shizuku = capture,
            restricted = codesRestricted,
            command = codesCommand,
            actions = CodeSheetActions(
                turnOn = { actions.setForwardCodes(true) },
                turnOff = { actions.setForwardCodes(false) },
                openAccess = actions.openCodeAccess,
                openAppInfo = actions.openAppInfo,
                unhide = actions.unhideCodes,
                getShizuku = { Actions.getShizuku(context) },
                openShizuku = { Actions.openShizuku(context) },
                copyCommand = actions.copyCodesCommand,
            ),
            onDismiss = { codesOpen = false },
        )
    }
    @Suppress("UNUSED_VARIABLE") val sdk = Build.VERSION.SDK_INT
    Spacer(Modifier.height(0.dp))
}

/** What there is to know about the rows above it, in line with their text. */
@Composable
private fun Note(text: String) = Surface(color = MaterialTheme.colorScheme.surfaceContainer, shape = RoundedCornerShape(4.dp), modifier = Modifier.fillMaxWidth()) {
    Text(text, Modifier.padding(start = 62.dp, end = 20.dp, top = 12.dp, bottom = 14.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
}

fun retentionLabel(days: Int): Int = when (days) {
    1 -> R.string.retention_1
    7 -> R.string.retention_7
    30 -> R.string.retention_30
    else -> R.string.retention_forever
}

/** How long text with links or images are kept (DESIGN §9.10). */
@Composable
private fun RetentionDialog(title: Int, current: Int, onDismiss: () -> Unit, onChoose: (Int) -> Unit) {
    var choice by rememberSaveable { mutableIntStateOf(current) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(title)) },
        text = {
            Column {
                for (days in listOf(1, 7, 30, 0)) {
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .selectable(selected = choice == days, onClick = { choice = days }, role = Role.RadioButton)
                            .padding(vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        RadioButton(selected = choice == days, onClick = null)
                        Spacer(Modifier.padding(start = 12.dp))
                        Text(stringResource(retentionLabel(days)), style = MaterialTheme.typography.bodyLarge)
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = { onChoose(choice); onDismiss() }) { Text(stringResource(R.string.ok)) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

/** "Pause syncing": the row asks for how long, the switch pauses until it is turned off again (DESIGN §8.4). */
@Composable
private fun PauseRow(settings: AppSettings, onOpen: () -> Unit, onSwitch: (Boolean) -> Unit) {
    val title = stringResource(R.string.pause_syncing)
    SettingsRow(
        title = title,
        summary = if (settings.paused && settings.pausedUntil > 0) Format.paused(LocalContext.current, settings) else stringResource(R.string.pause_syncing_summary),
        icon = R.drawable.ic_pause,
        onClick = { if (settings.paused) onSwitch(false) else onOpen() },
        trailing = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                VerticalDivider(Modifier.height(32.dp))
                Spacer(Modifier.width(16.dp))
                Switch(checked = settings.paused, onCheckedChange = onSwitch, modifier = Modifier.semantics { contentDescription = title })
            }
        },
    )
}

/** "Lock after" choices in minutes (DESIGN §7.3). */
private val LOCK_AFTER = listOf(0, 1, 5, 15, 60)

private fun lockAfterLabel(minutes: Int): Int = when (minutes) {
    0 -> R.string.lock_after_immediately
    1 -> R.string.lock_after_1
    15 -> R.string.lock_after_15
    60 -> R.string.lock_after_60
    else -> R.string.lock_after_5
}

/**
 * "App lock" and, when it is on, "Lock after". Without biometrics or a screen lock it can't be turned on and says so,
 * but a lock that was left on (the screen lock was removed later) can still be turned off.
 */
@Composable
private fun AppLockRows(settings: AppSettings, available: Boolean, onSwitch: (Boolean) -> Unit, onLockAfter: () -> Unit) {
    val on = settings.appLock && available
    val switchable = available || settings.appLock
    SettingsRow(
        title = stringResource(R.string.app_lock),
        summary = stringResource(if (available) R.string.app_lock_summary else R.string.app_lock_unavailable),
        icon = R.drawable.ic_lock,
        onClick = if (switchable) ({ onSwitch(!settings.appLock) }) else null,
        checked = settings.appLock,
        trailing = { Switch(checked = settings.appLock, onCheckedChange = null, enabled = switchable) },
    )
    if (on) {
        SettingsRow(
            title = stringResource(R.string.app_lock_after),
            summary = stringResource(lockAfterLabel(settings.lockAfterMinutes)),
            icon = R.drawable.ic_schedule,
            onClick = onLockAfter,
        )
    }
}

/**
 * "Bring copies into Nearclip instantly": the row opens the setup sheet, the switch turns it off directly (or
 * opens the sheet to turn it on). Off by default.
 */
@Composable
private fun InstantCaptureRow(settings: AppSettings, st: CaptureStatus, onOpen: () -> Unit, onSwitch: (Boolean) -> Unit) {
    val on = settings.instantCapture
    val title = stringResource(R.string.instant_capture)
    val problem = captureProblem(on, settings.stayConnected, st)
    val summary = when {
        problem != null -> problem
        on -> R.string.instant_capture_on
        st.setup == CaptureSetup.BUILT_IN -> R.string.instant_capture_summary_builtin
        else -> R.string.instant_capture_summary
    }
    SettingsRow(
        title = title,
        summary = stringResource(summary),
        icon = R.drawable.ic_content_paste_go,
        iconTint = if (problem != null) Brand.Warning else MaterialTheme.colorScheme.onSurfaceVariant,
        onClick = onOpen,
        trailing = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                VerticalDivider(Modifier.height(32.dp))
                Spacer(Modifier.width(16.dp))
                Switch(checked = on, onCheckedChange = onSwitch, modifier = Modifier.semantics { contentDescription = title })
            }
        },
    )
}

/** "Send verification codes": the row opens the setup sheet, the switch turns it on or off. On by default. */
@Composable
private fun CodeForwardingRow(settings: AppSettings, st: CodeStatus, onOpen: () -> Unit, onSwitch: (Boolean) -> Unit) {
    val on = settings.forwardCodes
    val title = stringResource(R.string.forward_codes)
    val problem = codesProblem(on, settings.codesHidden, st)
    val summary = when {
        problem != null -> problem
        on -> R.string.forward_codes_on
        else -> R.string.forward_codes_summary
    }
    SettingsRow(
        title = title,
        summary = stringResource(summary),
        icon = R.drawable.ic_pin,
        iconTint = if (problem != null) Brand.Warning else MaterialTheme.colorScheme.onSurfaceVariant,
        onClick = onOpen,
        trailing = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                VerticalDivider(Modifier.height(32.dp))
                Spacer(Modifier.width(16.dp))
                Switch(checked = on, onCheckedChange = onSwitch, modifier = Modifier.semantics { contentDescription = title })
            }
        },
    )
}

/** Remote-connection status and actions (DESIGN §4.7). */
@Composable
private fun RemoteRows(st: TailnetStatus, signingIn: Boolean, actions: SettingsActions, paused: Boolean) {
    val title: String
    var detail: String? = null
    val tint: androidx.compose.ui.graphics.Color
    var busy = false
    var signIn = false
    var retry = false
    var signOut = false
    when {
        // Pausing stops the remote connection with everything else; it starts again when syncing resumes.
        paused -> {
            title = stringResource(R.string.remote_paused)
            detail = stringResource(R.string.remote_paused_hint)
            tint = MaterialTheme.colorScheme.onSurfaceVariant
        }
        st.isRunning -> {
            title = st.account?.let { stringResource(R.string.remote_on_account, it) } ?: stringResource(R.string.remote_on)
            detail = st.ip?.let { stringResource(R.string.remote_this_device, it) } + "\n" + stringResource(R.string.remote_hint)
            tint = Brand.OnlineText
            signOut = true
        }
        st.state == "needsLogin" -> {
            title = stringResource(if (signingIn) R.string.remote_waiting else R.string.remote_needs_login)
            tint = Brand.Warning
            busy = signingIn
            signIn = true
        }
        st.state == "needsApproval" -> {
            title = stringResource(R.string.remote_needs_approval)
            tint = Brand.Warning
            signOut = true
        }
        st.state == "error" -> {
            title = stringResource(R.string.remote_error, st.error ?: "")
            tint = MaterialTheme.colorScheme.error
            retry = true
        }
        else -> {
            title = stringResource(R.string.remote_starting)
            tint = MaterialTheme.colorScheme.onSurfaceVariant
            busy = true
        }
    }
    SettingsRow(
        title = title,
        summary = detail,
        icon = R.drawable.ic_public,
        iconTint = tint,
        trailing = if (busy) ({ CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp) }) else null,
    )
    if (signIn) {
        SettingsRow(
            title = stringResource(R.string.remote_sign_in),
            icon = R.drawable.ic_login,
            titleColor = MaterialTheme.colorScheme.primary,
            iconTint = MaterialTheme.colorScheme.primary,
            onClick = actions.signIn,
        )
    }
    if (retry) {
        SettingsRow(title = stringResource(R.string.remote_retry), icon = R.drawable.ic_sync, onClick = actions.retryRemote)
    }
    if (signOut) {
        SettingsRow(
            title = stringResource(R.string.remote_sign_out),
            icon = R.drawable.ic_logout,
            titleColor = MaterialTheme.colorScheme.error,
            iconTint = MaterialTheme.colorScheme.error,
            onClick = actions.signOut,
        )
    }
}

@Composable
private fun UpdateRow() {
    val context = LocalContext.current
    if (remember { studio.ivlis.nearclip.runtime.UpdateChecker.isPlayInstall(context) }) {
        SettingsRow(title = "Google Play", summary = stringResource(R.string.store_updates), icon = R.drawable.ic_info,
            onClick = { context.startActivity(Intent(Intent.ACTION_VIEW, ("https://play.google.com/store/apps/details?id=" + context.packageName).toUri())) })
        return
    }
    var version by remember { mutableStateOf<String?>(null) }
    var failed by remember { mutableStateOf(false) }
    var retry by remember { mutableIntStateOf(0) }
    LaunchedEffect(retry) {
        runCatching { studio.ivlis.nearclip.runtime.UpdateChecker.check(context, BuildConfig.VERSION_NAME, force = retry > 0) }
            .onSuccess { version = it; failed = false }.onFailure { failed = true }
    }
    SettingsRow(title = stringResource(if (version != null) R.string.update_available else R.string.check_updates),
        summary = version ?: if (failed) stringResource(R.string.update_failed) else stringResource(R.string.update_check_detail),
        icon = R.drawable.ic_info,
        onClick = {
            if (version != null) context.startActivity(Intent(Intent.ACTION_VIEW, studio.ivlis.nearclip.runtime.UpdateChecker.RELEASE_URL.toUri()))
            else retry++
        })
}
