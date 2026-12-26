package studio.ivlis.nearclip.ui.home

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.ui.Format
import studio.ivlis.nearclip.ui.components.PlainQrCode

/** Texts and links up to this many bytes can be shown as a QR code (DESIGN §8.1). */
const val MAX_QR_BYTES = 1000

/**
 * A text or link as a QR code, for a phone without Nearclip (DESIGN §8.1). White in dark mode too and on a bright screen, which
 * is what cameras read best.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun QrSheet(text: String, onDismiss: () -> Unit) {
    BrightScreen()
    // All of the code has to be on the screen, also when the phone lies on its side.
    val room = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() } - 120.dp
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = Color.White,
        contentColor = Color.Black,
        dragHandle = { BottomSheetDefaults.DragHandle(color = Color.Black.copy(alpha = 0.4f)) },
        properties = ModalBottomSheetProperties(isAppearanceLightStatusBars = !isSystemInDarkTheme(), isAppearanceLightNavigationBars = true),
    ) {
        Column(
            Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .navigationBarsPadding()
                .padding(horizontal = 24.dp)
                .padding(bottom = 24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            PlainQrCode(
                text, stringResource(R.string.show_qr),
                Modifier
                    .widthIn(max = minOf(360.dp, room))
                    .fillMaxWidth(),
            )
            Spacer(Modifier.height(16.dp))
            Text(stringResource(R.string.qr_hint), style = MaterialTheme.typography.bodyLarge, textAlign = TextAlign.Center)
            Spacer(Modifier.height(8.dp))
            Text(
                Format.spaced(Format.legible(text).trim().lineSequence().first()),
                style = MaterialTheme.typography.bodyMedium,
                color = Color.Black.copy(alpha = 0.65f),
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

/** Full brightness while it is shown; then whatever it was before. */
@Composable
private fun BrightScreen() {
    val window = LocalContext.current.findActivity()?.window ?: return
    DisposableEffect(window) {
        val before = window.attributes.screenBrightness
        fun set(value: Float) { window.attributes = window.attributes.apply { screenBrightness = value } }
        set(1f)
        onDispose { set(before) }
    }
}
