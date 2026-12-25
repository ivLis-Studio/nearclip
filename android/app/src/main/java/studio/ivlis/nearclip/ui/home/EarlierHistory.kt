package studio.ivlis.nearclip.ui.home

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.engine.HistoryProgress
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.Sym

/**
 * The history of the others from before this device was added (DESIGN §11.3). [isOffered]: this device joined without it and can still get it. [progress]: while it
 * comes in, with a total of 0 before anybody has answered. [isHere]: all of it has just come.
 */
data class EarlierHistory(val isOffered: Boolean = false, val progress: HistoryProgress? = null, val isHere: Boolean = false) {
    val shows: Boolean get() = isOffered || progress != null || isHere
}

/** Above the history. [onClose]: the user does not want to see the offer there any more. */
@Composable
fun EarlierHistoryCard(earlier: EarlierHistory, onGet: () -> Unit, onClose: () -> Unit, modifier: Modifier = Modifier) = Content(
    earlier, onGet, onClose, RoundedCornerShape(24.dp), MaterialTheme.colorScheme.secondaryContainer, MaterialTheme.colorScheme.onSecondaryContainer,
    MaterialTheme.colorScheme.onSecondaryContainer, minHeight = 48.dp, modifier.padding(horizontal = 16.dp, vertical = 8.dp),
)

/** The same in a group of settings, where it stays until it was used. */
@Composable
fun EarlierHistoryRow(earlier: EarlierHistory, onGet: () -> Unit) = Content(
    earlier, onGet, onClose = null, RoundedCornerShape(4.dp), MaterialTheme.colorScheme.surfaceContainer, MaterialTheme.colorScheme.onSurface,
    MaterialTheme.colorScheme.onSurfaceVariant, minHeight = 64.dp,
)

@Composable
private fun Content(
    earlier: EarlierHistory, onGet: () -> Unit, onClose: (() -> Unit)?, shape: Shape, color: Color, ink: Color, quiet: Color, minHeight: Dp, modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    val progress = earlier.progress
    val canGet = progress == null && !earlier.isHere
    Surface(shape = shape, color = color, contentColor = ink, modifier = modifier.fillMaxWidth()) {
        Row(
            Modifier
                .then(if (canGet) Modifier.clickable(role = Role.Button, onClick = onGet) else Modifier)
                .heightIn(min = minHeight)
                .padding(start = 20.dp, top = 12.dp, bottom = 12.dp, end = if (canGet && onClose != null) 4.dp else 20.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Sym(if (earlier.isHere) R.drawable.ic_check else R.drawable.ic_history, null, tint = quiet)
            Spacer(Modifier.width(16.dp))
            Column(Modifier.weight(1f).semantics(mergeDescendants = true) { if (earlier.isHere) liveRegion = LiveRegionMode.Polite }) {
                when {
                    progress != null && progress.total == 0 -> {
                        Text(stringResource(R.string.history_get), style = MaterialTheme.typography.titleSmall)
                        LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 2.dp))
                    }
                    progress != null -> {
                        Text(
                            stringResource(R.string.history_getting, Format.number(context, progress.received), Format.number(context, maxOf(progress.total, progress.received))),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        LinearProgressIndicator(
                            progress = { progress.received.toFloat() / maxOf(progress.total, progress.received) },
                            modifier = Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 2.dp),
                        )
                    }
                    earlier.isHere -> Text(stringResource(R.string.history_got), style = MaterialTheme.typography.titleSmall)
                    else -> {
                        Text(stringResource(R.string.history_get), style = MaterialTheme.typography.titleSmall)
                        Text(stringResource(R.string.history_get_info), style = MaterialTheme.typography.bodySmall, color = quiet)
                    }
                }
            }
            if (canGet && onClose != null) IconButton(onClick = onClose) { Sym(R.drawable.ic_close, stringResource(R.string.not_now)) }
        }
    }
}
