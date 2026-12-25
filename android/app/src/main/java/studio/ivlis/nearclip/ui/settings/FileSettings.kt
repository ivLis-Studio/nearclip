package studio.ivlis.nearclip.ui.settings

import android.content.Context
import android.icu.text.MeasureFormat
import android.icu.util.Measure
import android.icu.util.MeasureUnit
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.AppSettings
import studio.ivlis.nearclip.runtime.FilesFolder
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.theme.Brand

/** A setting about received files that opens a dialog: where they go (DESIGN §9.13), and which come without asking (§9.14). */
enum class FileSetting { FOLDER, WIFI, MOBILE }

private const val MB = 1_000_000L
/** The largest size that is taken without asking: 0 for none, null for any. */
private val WIFI_LIMITS = listOf(0L, 10 * MB, 30 * MB, 100 * MB, 1000 * MB, null)
private val MOBILE_LIMITS = listOf(0L, 10 * MB, 30 * MB, 100 * MB, null)

private fun AppSettings.atMostOnWifi(limit: Long?) = limit == null || receiveWifi == null || limit <= receiveWifi

/** What is not taken on Wi-Fi is not taken over mobile data either (PROTOCOL §14.6), so a higher limit is the same as there. */
private val AppSettings.mobileLimit: Long? get() = receiveMobile.takeIf(::atMostOnWifi)

@Composable
fun FilesFolderRow(folder: FilesFolder?, failing: Boolean, onOpen: () -> Unit) {
    val problem = folder != null && failing
    SettingsRow(
        title = stringResource(R.string.files_folder),
        summary = when {
            folder == null -> stringResource(R.string.files_folder_app)
            problem -> stringResource(R.string.files_folder_missing, folder.name)
            else -> folder.name
        },
        icon = R.drawable.ic_folder,
        iconTint = if (problem) Brand.Warning else MaterialTheme.colorScheme.onSurfaceVariant,
        onClick = onOpen,
    )
}

/** "Receive files without asking". */
@Composable
fun ReceiveRows(settings: AppSettings, onOpen: (FileSetting) -> Unit) {
    SettingsRow(
        title = stringResource(R.string.receive_wifi),
        summary = limitLabel(settings.receiveWifi, R.string.receive_always_ask, R.string.receive_any),
        icon = R.drawable.ic_wifi,
        onClick = { onOpen(FileSetting.WIFI) },
    )
    SettingsRow(
        title = stringResource(R.string.receive_mobile),
        summary = limitLabel(settings.mobileLimit, R.string.receive_wait, R.string.receive_same),
        icon = R.drawable.ic_signal_cellular_alt,
        enabled = settings.receiveWifi != 0L,
        onClick = { onOpen(FileSetting.MOBILE) },
    )
}

@Composable
fun FileSettingDialog(setting: FileSetting, settings: AppSettings, actions: SettingsActions, onDismiss: () -> Unit) = when (setting) {
    FileSetting.FOLDER -> FolderDialog(settings.filesFolder, actions.chooseFilesFolder, onDismiss)
    FileSetting.WIFI -> LimitDialog(
        R.string.receive_wifi, WIFI_LIMITS, settings.receiveWifi, R.string.receive_always_ask, R.string.receive_any, onDismiss,
    ) { limit -> actions.update { it.copy(receiveWifi = limit) } }
    FileSetting.MOBILE -> LimitDialog(
        R.string.receive_mobile, MOBILE_LIMITS.filter(settings::atMostOnWifi), settings.mobileLimit, R.string.receive_wait, R.string.receive_same, onDismiss,
    ) { limit -> actions.update { it.copy(receiveMobile = limit) } }
}

/** Everything in it counts at once. */
@Composable
private fun FolderDialog(folder: FilesFolder?, onChoose: (Uri?) -> Unit, onDismiss: () -> Unit) {
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { chosen ->
        if (chosen != null) {
            onChoose(chosen)
            onDismiss()
        }
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.files_folder)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(stringResource(R.string.files_folder_info), style = MaterialTheme.typography.bodyMedium)
                Spacer(Modifier.height(12.dp))
                Choice(stringResource(R.string.files_folder_app), chosen = folder == null) {
                    if (folder != null) onChoose(null)
                    onDismiss()
                }
                if (folder != null) Choice(folder.name, chosen = true, onChoose = onDismiss)
                Choice(stringResource(R.string.files_folder_choose), chosen = false) { runCatching { pick.launch(null) } }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun LimitDialog(
    @StringRes title: Int, limits: List<Long?>, current: Long?, @StringRes none: Int, @StringRes any: Int, onDismiss: () -> Unit, onChoose: (Long?) -> Unit,
) {
    var choice by rememberSaveable { mutableStateOf(current) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(title)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                for (limit in limits) Choice(limitLabel(limit, none, any), chosen = choice == limit) { choice = limit }
            }
        },
        confirmButton = { TextButton(onClick = { onChoose(choice); onDismiss() }) { Text(stringResource(R.string.ok)) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun Choice(text: String, chosen: Boolean, onChoose: () -> Unit) {
    Row(
        Modifier
            .fillMaxWidth()
            .selectable(selected = chosen, onClick = onChoose, role = Role.RadioButton)
            .padding(vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(selected = chosen, onClick = null)
        Spacer(Modifier.width(12.dp))
        Text(text, style = MaterialTheme.typography.bodyLarge)
    }
}

/** "Up to 30 MB", [none] for 0 and [any] without a limit. */
@Composable
private fun limitLabel(limit: Long?, @StringRes none: Int, @StringRes any: Int): String = when (limit) {
    null -> stringResource(any)
    0L -> stringResource(none)
    else -> stringResource(R.string.receive_up_to, roundSize(LocalContext.current, limit))
}

/** "30 MB" and "1 GB". The system's own formatter makes "1.0 GB" of it. */
private fun roundSize(context: Context, bytes: Long): String {
    val size = if (bytes >= 1000 * MB) Measure(bytes / (1000 * MB), MeasureUnit.GIGABYTE) else Measure(bytes / MB, MeasureUnit.MEGABYTE)
    return MeasureFormat.getInstance(context.resources.configuration.locales[0], MeasureFormat.FormatWidth.SHORT).format(size)
}
