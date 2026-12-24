package studio.ivlis.nearclip.ui.view

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size

/**
 * How a picture lies in its window (DESIGN §9.3). [scale]: pixels of the screen per pixel of the picture, [offset]: how far its
 * middle is from the middle of the window.
 */
data class Zoom(val window: Size, val picture: Size, val scale: Float = fit(window, picture), val offset: Offset = Offset.Zero) {
    /** The scale at which all of the picture shows. */
    val fit: Float get() = fit(window, picture)
    val isFit: Boolean get() = scale <= fit * 1.001f

    /** Where the picture is in the window. */
    val area: Rect
        get() {
            val size = Size(picture.width * scale, picture.height * scale)
            return Rect(Offset((window.width - size.width) / 2, (window.height - size.height) / 2) + offset, size)
        }

    /** Zooms around a point of the window, which keeps the part of the picture that is there. */
    fun by(factor: Float, at: Offset): Zoom {
        val next = (scale * factor).coerceIn(fit, MOST)
        val fromMiddle = at - Offset(window.width / 2, window.height / 2)
        return copy(scale = next, offset = fromMiddle - (fromMiddle - offset) * (next / scale)).kept()
    }

    fun moved(by: Offset): Zoom = copy(offset = offset + by).kept()

    /** The scale a double tap goes to: 100 %, but at least twice the whole picture, and from there back to all of it. */
    val toggled: Float get() = if (isFit) maxOf(1f, fit * 2).coerceAtMost(MOST) else fit

    /** The edges of the picture do not come further in than those of the window; where it is smaller, it stays in the middle. */
    private fun kept(): Zoom {
        val x = maxOf(0f, (picture.width * scale - window.width) / 2)
        val y = maxOf(0f, (picture.height * scale - window.height) / 2)
        return copy(offset = Offset(offset.x.coerceIn(-x, x), offset.y.coerceIn(-y, y)))
    }

    companion object {
        const val MOST = 8f

        /** Small pictures grow too, up to the largest zoom. */
        fun fit(window: Size, picture: Size): Float = minOf(window.width / picture.width, window.height / picture.height, MOST)
    }
}
