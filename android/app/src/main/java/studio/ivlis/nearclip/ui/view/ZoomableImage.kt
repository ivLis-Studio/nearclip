package studio.ivlis.nearclip.ui.view

import android.graphics.RectF
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.animation.splineBasedDecay
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.rememberTransformableState
import androidx.compose.foundation.gestures.transformable
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Canvas
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.ImageShader
import androidx.compose.ui.graphics.Paint
import androidx.compose.ui.graphics.ShaderBrush
import androidx.compose.ui.graphics.TileMode
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.util.VelocityTracker
import androidx.compose.ui.input.pointer.util.addPointerInputChange
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.toSize
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.ui.components.Sym
import studio.ivlis.nearclip.ui.theme.LocalReduceMotion
import java.io.File
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.roundToInt

/**
 * A picture that fits its window first and can be looked at up to 800 % (DESIGN §9.3): with two fingers, a double tap, Ctrl with the
 * wheel, or + − 0 on a keyboard. Dragging moves it. [file]: the one of the item [id], which may still have to be written.
 */
@Composable
fun ZoomableImage(id: String, file: () -> File, description: String, modifier: Modifier = Modifier) {
    BoxWithConstraints(modifier, contentAlignment = Alignment.Center) {
        val window = Size(constraints.maxWidth.toFloat(), constraints.maxHeight.toFloat())
        // The result is null when the file cannot be read.
        val opened by produceState<Result<Picture?>?>(null, id, window) {
            value = Result.success(withContext(Dispatchers.IO) { if (window.minDimension > 0) Picture.open(file(), window) else null })
        }
        val picture = opened?.getOrNull()
        when {
            picture != null -> ZoomedPicture(picture, window, description)
            opened != null -> Sym(R.drawable.ic_image, description, Modifier.size(48.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            else -> SlowProgress()
        }
    }
}

/** Shows only when opening takes a while. */
@Composable
private fun SlowProgress() {
    var shown by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) {
        delay(400)
        shown = true
    }
    if (shown) CircularProgressIndicator()
}

/** A sharper piece over the picture. [area]: in pixels of the picture. */
private class Closeup(val area: Rect, val image: ImageBitmap)

@Composable
private fun ZoomedPicture(picture: Picture, window: Size, description: String) {
    var zoom by remember(picture, window) { mutableStateOf(Zoom(window, picture.size)) }
    var closeup by remember(picture) { mutableStateOf<Closeup?>(null) }
    val scope = rememberCoroutineScope()
    var motion by remember { mutableStateOf<Job?>(null) }
    val decay = splineBasedDecay<Offset>(LocalDensity.current)
    val still = LocalReduceMotion.current
    val focus = remember { FocusRequester() }
    val middle = Offset(window.width / 2, window.height / 2)
    val gestures = rememberTransformableState { at, factor, pan, _ -> zoom = zoom.moved(pan).by(factor, if (at.isValid()) at else middle) }

    fun zoomTo(scale: Float, at: Offset = middle) {
        motion?.cancel()
        val start = zoom
        motion = scope.launch {
            if (still) zoom = start.by(scale / start.scale, at)
            else animate(start.scale, scale.coerceIn(start.fit, Zoom.MOST), animationSpec = tween(220)) { now, _ -> zoom = start.by(now / start.scale, at) }
        }
    }

    // When the picture rests, the part in the window comes in as sharp as the file has it.
    LaunchedEffect(picture, window) {
        snapshotFlow { zoom }.collectLatest { z ->
            delay(120)
            closeup = if (z.scale <= picture.detail || picture.detail >= 1) null else {
                val sample = Picture.sampleFor(z.scale)
                fun first(edge: Float) = floor(edge / z.scale / sample).coerceAtLeast(0f) * sample
                fun last(edge: Float, end: Float) = (ceil(edge / z.scale / sample) * sample).coerceAtMost(end)
                val all = z.area
                val area = Rect(
                    first(-all.left), first(-all.top),
                    last(window.width - all.left, picture.size.width), last(window.height - all.top, picture.size.height),
                )
                withContext(Dispatchers.IO) { picture.part(RectF(area.left, area.top, area.right, area.bottom), sample) }?.let { Closeup(area, it) }
            }
        }
    }
    LaunchedEffect(Unit) { focus.requestFocus() }

    val zoomIn = stringResource(R.string.zoom_in)
    val zoomOut = stringResource(R.string.zoom_out)
    val fit = stringResource(R.string.zoom_fit)
    val backdrop = if (picture.hasAlpha) rememberCheckerboard() else null
    Canvas(
        Modifier
            .fillMaxSize()
            .clipToBounds()
            .semantics {
                role = Role.Image
                contentDescription = description
                customActions = listOf(
                    CustomAccessibilityAction(zoomIn) { zoomTo(zoom.scale * STEP); true },
                    CustomAccessibilityAction(zoomOut) { zoomTo(zoom.scale / STEP); true },
                    CustomAccessibilityAction(fit) { zoomTo(zoom.fit); true },
                )
            }
            .focusRequester(focus)
            .focusable()
            .onKeyEvent { event ->
                val scale = when (event.key) {
                    Key.Plus, Key.Equals, Key.NumPadAdd -> zoom.scale * STEP
                    Key.Minus, Key.NumPadSubtract -> zoom.scale / STEP
                    Key.Zero, Key.NumPad0 -> zoom.fit
                    else -> return@onKeyEvent false
                }
                if (event.type == KeyEventType.KeyDown) zoomTo(scale)
                true
            }
            .pointerInput(picture, window) { detectTapGestures(onDoubleTap = { zoomTo(zoom.toggled, it) }) }
            .pointerInput(picture, window) {
                // A picture that is pushed glides on, and a finger on it stops it.
                awaitEachGesture {
                    val finger = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                    motion?.cancel()
                    val speed = VelocityTracker()
                    var pinched = false
                    do {
                        val event = awaitPointerEvent(PointerEventPass.Initial)
                        if (event.changes.size > 1) pinched = true
                        event.changes.firstOrNull { it.id == finger.id }?.let(speed::addPointerInputChange)
                    } while (event.changes.any { it.pressed })
                    val push = speed.calculateVelocity().let { Offset(it.x, it.y) }
                    if (!pinched && !zoom.isFit && !still && push.getDistance() > viewConfiguration.minimumFlingVelocity) {
                        val start = zoom
                        motion = scope.launch { Animatable(Offset.Zero, Offset.VectorConverter).animateDecay(push, decay) { zoom = start.moved(value) } }
                    }
                }
            }
            .transformable(gestures),
    ) {
        val area = zoom.area
        if (backdrop != null) drawRect(backdrop, area.topLeft, area.size)
        drawImage(picture.whole, area)
        closeup?.let { c ->
            drawImage(c.image, Rect(area.topLeft + c.area.topLeft * zoom.scale, c.area.size * zoom.scale))
        }
    }
}

private fun DrawScope.drawImage(image: ImageBitmap, to: Rect) {
    val left = to.left.roundToInt()
    val top = to.top.roundToInt()
    drawImage(image, dstOffset = IntOffset(left, top), dstSize = IntSize(to.right.roundToInt() - left, to.bottom.roundToInt() - top))
}

/** Behind what is transparent: gray enough that both black and white show on it. */
@Composable
internal fun rememberCheckerboard(): ShaderBrush {
    val cell = with(LocalDensity.current) { 8.dp.roundToPx() }
    return remember(cell) {
        val tile = ImageBitmap(cell * 2, cell * 2)
        val canvas = Canvas(tile)
        canvas.drawRect(Rect(Offset.Zero, IntSize(cell * 2, cell * 2).toSize()), Paint().apply { color = Color(0xFFC4C4C4) })
        val dark = Paint().apply { color = Color(0xFFABABAB) }
        val size = Size(cell.toFloat(), cell.toFloat())
        canvas.drawRect(Rect(Offset.Zero, size), dark)
        canvas.drawRect(Rect(Offset(size.width, size.height), size), dark)
        ShaderBrush(ImageShader(tile, TileMode.Repeated, TileMode.Repeated))
    }
}

/** One step of the keys and of TalkBack's actions. */
private const val STEP = 1.5f
