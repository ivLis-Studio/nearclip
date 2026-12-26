package studio.ivlis.nearclip.ui.devices

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.BluetoothProblem
import studio.ivlis.nearclip.runtime.BluetoothRadio
import studio.ivlis.nearclip.runtime.CodeForwarding
import studio.ivlis.nearclip.runtime.LocalNetwork
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.components.SettingsGroup
import studio.ivlis.nearclip.ui.components.SettingsRow
import studio.ivlis.nearclip.ui.theme.Brand

/**
 * "Nearby over Bluetooth" (DESIGN §11.12): the switch, which asks for the permission, and under it what keeps it from working, or that it is looking. A phone that cannot
 * do it says so, and the switch cannot be turned on. [isMissing]: there is a device to look for.
 */
@Composable
fun NearbySection(runtime: Nearclip, isMissing: Boolean, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val settings by runtime.settings.state.collectAsStateWithLifecycle()
    val problem by runtime.bluetooth.problem.collectAsStateWithLifecycle()
    val works = remember { BluetoothRadio.isSupported(context) }
    val isOn = works && settings.nearby
    // As long as Android asks, nothing is denied.
    var isAsking by rememberSaveable { mutableStateOf(false) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        isAsking = false
        runtime.bluetooth.wake()
        runtime.localNetwork.look()
    }
    val line = when {
        !isOn || isAsking -> null
        problem == BluetoothProblem.OFF -> R.string.nearby_off
        problem == BluetoothProblem.DENIED -> R.string.nearby_denied
        isMissing -> R.string.nearby_looking
        else -> null
    }
    // The switch can be the last thing on the screen. Whoever turns it on should see what comes of it.
    var isNew by remember { mutableStateOf(false) }
    val view = remember { BringIntoViewRequester() }
    LaunchedEffect(line, isNew) {
        if (line == null || !isNew) return@LaunchedEffect
        // The line has its place after this frame.
        withFrameNanos {}
        view.bringIntoView()
    }
    SettingsGroup(modifier.bringIntoViewRequester(view)) {
        SettingsRow(
            title = stringResource(R.string.nearby_title),
            mark = { BetaMark() },
            summary = stringResource(if (works) R.string.nearby_info else R.string.nearby_unsupported),
            icon = R.drawable.ic_bluetooth,
            onClick = if (works) ({
                runtime.settings.update { it.copy(nearby = !isOn) }
                isNew = !isOn
                if (!isOn && BluetoothRadio.needsPermission(context)) {
                    isAsking = true
                    // Android has one question for both (DESIGN §12.7).
                    ask.launch(BluetoothRadio.PERMISSIONS + LocalNetwork.missing(context))
                }
            }) else null,
            checked = isOn,
            trailing = { Switch(checked = isOn, onCheckedChange = null, enabled = works) },
        )
        if (line != null) {
            val isLooking = line == R.string.nearby_looking
            SettingsRow(
                title = stringResource(line),
                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                icon = if (isLooking) R.drawable.ic_devices else R.drawable.ic_error,
                iconTint = if (isLooking) MaterialTheme.colorScheme.onSurfaceVariant else Brand.Warning,
                trailing = if (isLooking) ({ CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp) }) else null,
            )
        }
        if (line == R.string.nearby_denied) {
            SettingsRow(
                title = stringResource(R.string.fix_open_settings),
                icon = R.drawable.ic_settings,
                titleColor = MaterialTheme.colorScheme.primary,
                iconTint = MaterialTheme.colorScheme.primary,
                onClick = { CodeForwarding.openAppInfo(context) },
            )
        }
    }
}

@Composable
private fun BetaMark() {
    Surface(color = MaterialTheme.colorScheme.primaryContainer, contentColor = MaterialTheme.colorScheme.onPrimaryContainer, shape = CircleShape) {
        Text(stringResource(R.string.beta), Modifier.padding(horizontal = 8.dp, vertical = 2.dp), style = MaterialTheme.typography.labelMedium)
    }
}
