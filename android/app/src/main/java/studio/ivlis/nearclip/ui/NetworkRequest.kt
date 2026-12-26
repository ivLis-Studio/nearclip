package studio.ivlis.nearclip.ui

import android.Manifest
import android.annotation.SuppressLint
import android.os.SystemClock
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.CodeForwarding
import studio.ivlis.nearclip.runtime.LocalNetwork
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.components.Sym

/**
 * Asks for the local network when it is not allowed yet (DESIGN §12.7). Something that needs it follows as [then], whatever the answer was. A button has nothing to do
 * after it: when Android does not ask any more, it leads to the settings of the app.
 */
// Only Android 17 and later are ever asked.
@SuppressLint("InlinedApi")
@Composable
fun rememberNetworkRequest(runtime: Nearclip): (then: (() -> Unit)?) -> Unit {
    val context = LocalContext.current
    var next by remember { mutableStateOf<(() -> Unit)?>(null) }
    /** When Android was asked, until there is an answer. */
    var askedAt by remember { mutableStateOf<Long?>(null) }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { isAllowed ->
        val then = next
        // After the second no Android does not ask any more. Nobody says no that fast.
        val isFinal = !isAllowed && askedAt?.let { SystemClock.elapsedRealtime() - it < 500 } == true
        next = null
        askedAt = null
        runtime.localNetwork.look()
        if (then != null) then() else if (isFinal) CodeForwarding.openAppInfo(context)
    }
    return { then ->
        when {
            LocalNetwork.isAllowed(context) -> then?.invoke()
            askedAt == null -> {
                next = then
                askedAt = SystemClock.elapsedRealtime()
                ask.launch(Manifest.permission.ACCESS_LOCAL_NETWORK)
            }
        }
    }
}

/** Stands above the history and above the ways to add a device until the local network is allowed. */
@Composable
fun NetworkCard(onAllow: () -> Unit, modifier: Modifier = Modifier) {
    Surface(
        color = MaterialTheme.colorScheme.secondaryContainer,
        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        shape = RoundedCornerShape(24.dp),
        modifier = modifier.fillMaxWidth(),
    ) {
        Row(Modifier.padding(horizontal = 20.dp, vertical = 16.dp)) {
            Sym(R.drawable.ic_wifi, null)
            Spacer(Modifier.width(16.dp))
            Column {
                Text(stringResource(R.string.network_allow), style = MaterialTheme.typography.titleSmall)
                Spacer(Modifier.height(2.dp))
                Text(stringResource(R.string.network_allow_info), style = MaterialTheme.typography.bodySmall)
                Spacer(Modifier.height(8.dp))
                Button(onClick = onAllow) { Text(stringResource(R.string.allow)) }
            }
        }
    }
}
