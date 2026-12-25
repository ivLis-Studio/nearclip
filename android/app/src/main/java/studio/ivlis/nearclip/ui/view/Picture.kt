package studio.ivlis.nearclip.ui.view

import android.graphics.BitmapFactory
import android.graphics.BitmapRegionDecoder
import android.graphics.Matrix
import android.graphics.RectF
import android.os.Build
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.core.graphics.toRect
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.runtime.PhotoOrientation
import java.io.File

/**
 * A picture file to look at closely. Only as much of it is decoded as the window can show: [whole] for all of it and [part] for a
 * closer look, so that a picture of 100 megapixels needs no more memory than a small one.
 */
class Picture private constructor(
    private val file: File,
    private val stored: Size,
    private val orientation: Int,
    /** In pixels, the way it is seen. */
    val size: Size,
    val whole: ImageBitmap,
    /** It may be transparent. */
    val hasAlpha: Boolean,
) {
    /** Pixels of [whole] per pixel of the picture. */
    val detail: Float get() = whole.width / size.width

    /** What is in [area], in whole pixels of the picture, with every [sample]th of them. Null when Android cannot read parts of the file. */
    fun part(area: RectF, sample: Int): ImageBitmap? = runCatching {
        val back = Matrix()
        PhotoOrientation.matrix(orientation, stored.width.toInt(), stored.height.toInt()).invert(back)
        val inFile = RectF().also { back.mapRect(it, area) }.toRect()
        val decoder = checkNotNull(if (Build.VERSION.SDK_INT >= 31) BitmapRegionDecoder.newInstance(file.path) else @Suppress("DEPRECATION") BitmapRegionDecoder.newInstance(file.path, false))
        val bitmap = try {
            check(inFile.intersect(0, 0, decoder.width, decoder.height))
            decoder.decodeRegion(inFile, BitmapFactory.Options().apply { inSampleSize = sample })
        } finally {
            decoder.recycle()
        }
        ImageTools.upright(bitmap, orientation).asImageBitmap()
    }.getOrNull()

    companion object {
        /** Null when the file is no picture. */
        fun open(file: File, window: Size): Picture? {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeFile(file.path, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
            val stored = Size(bounds.outWidth.toFloat(), bounds.outHeight.toFloat())
            val orientation = ImageTools.orientation(file)
            val size = if (PhotoOrientation.swapsSides(orientation)) Size(stored.height, stored.width) else stored
            val bitmap = BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sampleFor(Zoom.fit(window, size)) }) ?: return null
            return Picture(file, stored, orientation, size, ImageTools.upright(bitmap, orientation).asImageBitmap(), bitmap.hasAlpha())
        }

        /** The largest power of two that leaves at least one pixel for each on the screen. */
        fun sampleFor(scale: Float): Int = Integer.highestOneBit((1 / scale).toInt().coerceAtLeast(1))
    }
}
