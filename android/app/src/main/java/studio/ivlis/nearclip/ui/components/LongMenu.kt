package studio.ivlis.nearclip.ui.components

import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp

/** A menu that can be longer than the screen. Then a bar at its edge says so: when it happens to end between two entries, nothing else would. */
@Composable
fun LongMenu(expanded: Boolean, onDismissRequest: () -> Unit, modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) {
    val scroll = rememberScrollState()
    val color = MaterialTheme.colorScheme.outline
    DropdownMenu(
        expanded, onDismissRequest,
        modifier.drawWithContent {
            drawContent()
            drawScrollBar(scroll, color)
        },
        scrollState = scroll, content = content,
    )
}

private fun DrawScope.drawScrollBar(scroll: ScrollState, color: Color) {
    val hidden = scroll.maxValue
    // The largest number until it has been measured.
    if (hidden !in 1 until Int.MAX_VALUE) return
    val (width, side, end) = Triple(3.dp.toPx(), 3.dp.toPx(), 6.dp.toPx())
    val room = size.height - 2 * end
    val length = room * size.height / (size.height + hidden)
    drawRoundRect(
        color,
        Offset(if (layoutDirection == LayoutDirection.Ltr) size.width - side - width else side, end + (room - length) * scroll.value / hidden),
        Size(width, length), CornerRadius(width / 2),
    )
}
