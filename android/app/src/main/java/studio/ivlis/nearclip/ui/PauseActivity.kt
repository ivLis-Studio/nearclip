package studio.ivlis.nearclip.ui

import android.content.Context
import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LocalTextStyle
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.Hyphens
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.runtime.Nearclip
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.theme.NearclipTheme

/** "Pause" on the persistent notification: asks for how long, over whatever is on screen (DESIGN §8.4). */
class PauseActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val runtime = Nearclip.get(this)
        followHideCapture(runtime.settings)
        setContent {
            NearclipTheme {
                PauseDialog(onPause = { runtime.setPaused(true, it); finish() }, onDismiss = { finish() })
            }
        }
    }

    companion object {
        fun intent(context: Context): Intent = Intent(context, PauseActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION or Intent.FLAG_ACTIVITY_EXCLUDE_FROM_RECENTS)
    }
}

private val PAUSES = listOf(R.string.pause_15 to 15 * 60_000L, R.string.pause_60 to 60 * 60_000L, R.string.pause_indefinitely to null)

/** For 15 minutes, for an hour, or until it is turned back on. */
@Composable
fun PauseDialog(onPause: (Long?) -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        icon = { Sym(R.drawable.ic_pause, null) },
        title = { Text(stringResource(R.string.pause_syncing), style = LocalTextStyle.current.copy(hyphens = Hyphens.Auto)) },
        text = {
            Column {
                for ((label, ms) in PAUSES) {
                    Box(
                        Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(12.dp))
                            .clickable(role = Role.Button) { onPause(ms) }
                            .heightIn(min = 52.dp)
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                        contentAlignment = Alignment.CenterStart,
                    ) {
                        Text(stringResource(label), style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
