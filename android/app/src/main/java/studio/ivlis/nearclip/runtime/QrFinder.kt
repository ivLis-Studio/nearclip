package studio.ivlis.nearclip.runtime

import android.graphics.Bitmap
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.LuminanceSource
import com.google.zxing.Result
import com.google.zxing.ResultPoint
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.multi.qrcode.QRCodeMultiReader
import com.google.zxing.qrcode.QRCodeReader

/**
 * Finds the QR code in a picture (DESIGN §9.8) with ZXing: turned or upright, dark on light or light on dark. With several codes
 * the largest counts.
 */
object QrFinder {
    /** Pictures are read at this size at most. A small code in a screenshot needs every pixel. */
    const val MAX_SIDE = 4000
    /** Large codes are found faster, and more reliably, in a smaller picture. */
    private const val SMALLEST_SIDE = 1000
    private val HINTS = mapOf(DecodeHintType.TRY_HARDER to true)

    /** What the code in [bitmap] says, or null when there is none. */
    fun find(bitmap: Bitmap): String? {
        // Behind a transparent picture lies white or, for a light code, black.
        val behind = if (bitmap.hasAlpha()) listOf(255, 0) else listOf(255)
        return behind.firstNotNullOfOrNull { find(gray(bitmap, it)) }
    }

    internal fun find(picture: Gray): String? {
        val sizes = generateSequence(picture) { if (maxOf(it.width, it.height) > SMALLEST_SIDE) it.halved() else null }.toList()
        for (size in sizes.asReversed()) {
            val codes = codes(size) + codes(size.invert())
            codes.maxByOrNull(::extent)?.let { return it.text }
        }
        return null
    }

    private fun codes(source: LuminanceSource): List<Result> {
        val image = BinaryBitmap(HybridBinarizer(source))
        // Any picture can come here, and ZXing throws more than its own exceptions at some.
        return runCatching { QRCodeMultiReader().decodeMultiple(image, HINTS).toList() }
            .recoverCatching { listOf(QRCodeReader().decode(image, HINTS)) }
            .getOrDefault(emptyList())
            .filter { !it.text.isNullOrEmpty() }
    }

    /** The longest way between the corners of a code. */
    private fun extent(code: Result): Float {
        val points = code.resultPoints.orEmpty().filterNotNull()
        return points.maxOfOrNull { a -> points.maxOf { b -> ResultPoint.distance(a, b) } } ?: 0f
    }

    private fun gray(bitmap: Bitmap, behind: Int): Gray {
        val width = bitmap.width
        val row = IntArray(width)
        val out = ByteArray(width * bitmap.height)
        for (y in 0 until bitmap.height) {
            bitmap.getPixels(row, 0, width, 0, y, width, 1)
            for (x in 0 until width) {
                val p = row[x]
                val light = ((p shr 16 and 0xFF) * 306 + (p shr 8 and 0xFF) * 601 + (p and 0xFF) * 117) shr 10
                val alpha = p ushr 24
                out[y * width + x] = ((light * alpha + behind * (255 - alpha)) / 255).toByte()
            }
        }
        return Gray(width, bitmap.height, out)
    }

    /** A picture in shades of gray, one byte per pixel. */
    internal class Gray(width: Int, height: Int, private val pixels: ByteArray) : LuminanceSource(width, height) {
        override fun getMatrix(): ByteArray = pixels

        override fun getRow(y: Int, row: ByteArray?): ByteArray =
            (row?.takeIf { it.size >= width } ?: ByteArray(width)).also { pixels.copyInto(it, 0, y * width, (y + 1) * width) }

        /** Half as wide and high, each pixel the average of four. */
        fun halved(): Gray {
            val w = width / 2
            val h = height / 2
            fun at(x: Int, y: Int) = pixels[y * width + x].toInt() and 0xFF
            return Gray(w, h, ByteArray(w * h) { i ->
                val x = i % w * 2
                val y = i / w * 2
                ((at(x, y) + at(x + 1, y) + at(x, y + 1) + at(x + 1, y + 1)) / 4).toByte()
            })
        }
    }
}
