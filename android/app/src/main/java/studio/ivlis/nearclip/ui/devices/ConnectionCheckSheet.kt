package studio.ivlis.nearclip.ui.devices

import android.content.Intent
import android.provider.Settings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.tailnet.PeerRoute
import studio.ivlis.nearclip.runtime.Finding
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.runtime.checkConnection
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.theme.Brand

/** "Check connection" (DESIGN §8.7): what stands between this phone and the other devices, with a button where one helps. When the local network is allowed, it checks again. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ConnectionCheckSheet(runtime: Nearclip, onAllowNetwork: () -> Unit, onPairAgain: () -> Unit, onOpenSettings: () -> Unit, onDismiss: () -> Unit) {
    var run by remember { mutableIntStateOf(0) }
    val mayUseNetwork by runtime.localNetwork.isAllowed.collectAsStateWithLifecycle()
    val findings by produceState<List<Finding>?>(null, run, mayUseNetwork) {
        value = null
        value = runtime.checkConnection()
    }
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(
            Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(horizontal = 24.dp)
                .padding(bottom = 16.dp),
        ) {
            Text(stringResource(R.string.check_title), style = MaterialTheme.typography.headlineSmall)
            Spacer(Modifier.height(20.dp))
            Column(
                Modifier
                    .heightIn(min = 120.dp)
                    .semantics { liveRegion = LiveRegionMode.Polite },
                verticalArrangement = Arrangement.spacedBy(20.dp),
            ) {
                val found = findings
                if (found == null) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.width(16.dp))
                        Text(stringResource(R.string.check_running), style = MaterialTheme.typography.bodyLarge)
                    }
                } else {
                    if (found.all { it.kind.tone == Finding.Tone.GOOD }) {
                        Text(stringResource(R.string.check_ok), style = MaterialTheme.typography.titleMedium)
                    }
                    for (finding in found) {
                        FindingRow(
                            finding,
                            suggestRemote = runtime.remoteAvailable && !runtime.settings.value.remoteEnabled,
                            onFix = {
                                when (finding.kind) {
                                    Finding.Kind.PAUSED -> { runtime.setPaused(false); run++ }
                                    Finding.Kind.NO_PERMISSION -> onAllowNetwork()
                                    Finding.Kind.BACKGROUND_OFF -> { runtime.setStayConnected(true); run++ }
                                    Finding.Kind.PAIRING -> { onDismiss(); onPairAgain() }
                                    // It needs a sign-in, which is in Settings.
                                    Finding.Kind.MISSING -> { runtime.setRemoteEnabled(true); onDismiss(); onOpenSettings() }
                                    else -> Unit
                                }
                            },
                        )
                    }
                }
            }
            Spacer(Modifier.height(24.dp))
            OutlinedButton(
                onClick = { run++ },
                enabled = findings != null,
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 48.dp),
            ) { Text(stringResource(R.string.check_again)) }
        }
    }
}

@Composable
private fun FindingRow(finding: Finding, suggestRemote: Boolean, onFix: () -> Unit) {
    val context = LocalContext.current
    val name = finding.device?.name.orEmpty()
    val title: String
    var detail: String? = null
    var fix: Int? = null
    var fixAction = onFix
    when (finding.kind) {
        Finding.Kind.PAUSED -> {
            title = stringResource(R.string.check_paused)
            fix = R.string.resume
        }
        Finding.Kind.NO_NETWORK -> {
            title = stringResource(R.string.check_no_network)
            fix = R.string.fix_open_settings
            fixAction = { runCatching { context.startActivity(Intent(Settings.ACTION_WIFI_SETTINGS)) } }
        }
        Finding.Kind.NO_PERMISSION -> {
            title = stringResource(R.string.check_local_network)
            fix = R.string.allow
        }
        Finding.Kind.BACKGROUND_OFF -> {
            title = stringResource(R.string.check_background)
            detail = stringResource(R.string.check_background_info)
            fix = R.string.fix_turn_on
        }
        Finding.Kind.PAIRING -> {
            title = stringResource(R.string.check_repair, name)
            detail = stringResource(R.string.check_repair_info)
            fix = R.string.fix_pair
        }
        Finding.Kind.BLOCKED -> {
            title = stringResource(R.string.check_unreachable, name)
            detail = stringResource(R.string.check_unreachable_info)
        }
        Finding.Kind.MISSING -> {
            title = stringResource(R.string.check_not_found, name)
            detail = stringResource(R.string.check_not_found_info) + if (suggestRemote) " " + stringResource(R.string.check_not_found_remote) else ""
            fix = if (suggestRemote) R.string.fix_turn_on else null
        }
        Finding.Kind.WAITING -> title = stringResource(R.string.pair_merge_waiting, name)
        Finding.Kind.OLD_VERSION -> {
            title = stringResource(R.string.check_old_version, name, finding.device?.app.orEmpty())
            detail = stringResource(R.string.check_old_version_info)
        }
        Finding.Kind.CONNECTED -> {
            title = name
            detail = stringResource(
                when (finding.route) {
                    PeerRoute.REMOTE -> R.string.connected_remote
                    PeerRoute.NEARBY -> R.string.connected_nearby
                    else -> R.string.connected_same_network
                },
            )
        }
    }
    val (icon, tint) = when (finding.kind.tone) {
        Finding.Tone.PROBLEM -> R.drawable.ic_error_filled to MaterialTheme.colorScheme.error
        Finding.Tone.HINT -> R.drawable.ic_warning_filled to Brand.Warning
        Finding.Tone.GOOD -> R.drawable.ic_check_circle_filled to Brand.Online
    }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.Top) {
        Sym(icon, null, Modifier.size(24.dp), tint = tint)
        Spacer(Modifier.width(16.dp))
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.titleMedium)
            if (detail != null) {
                Spacer(Modifier.height(2.dp))
                Text(detail, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            if (fix != null) {
                Spacer(Modifier.height(6.dp))
                FilledTonalButton(onClick = fixAction) { Text(stringResource(fix)) }
            }
        }
    }
}
