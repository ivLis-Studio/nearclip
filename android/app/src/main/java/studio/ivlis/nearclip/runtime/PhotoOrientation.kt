package studio.ivlis.nearclip.runtime

import android.graphics.Matrix
import android.graphics.RectF
import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * How a photo has to be turned to stand upright. Cameras store it the way the sensor lies and leave a note in the EXIF data
 * (tag 0x0112, 1 to 8), which Android's decoders do not follow.
 */
object PhotoOrientation {
    const val UPRIGHT = 1
    /** Where the EXIF data can start and end, with another block of metadata in front of it. */
    const val HEAD_BYTES = 192 * 1024

    /** What the beginning of a JPEG file says, [UPRIGHT] when it says nothing or makes no sense. */
    fun of(head: ByteArray): Int = runCatching { exif(head)?.let(::orientation) }.getOrNull()?.takeIf { it in 1..8 } ?: UPRIGHT

    /** The picture lies on its side: width and height change places. */
    fun swapsSides(orientation: Int) = orientation >= 5

    /** From the pixels of a stored picture of this size to where they are seen. */
    fun matrix(orientation: Int, width: Int, height: Int): Matrix {
        val m = Matrix()
        when (orientation) {
            2 -> m.setScale(-1f, 1f)
            3 -> m.setRotate(180f)
            4 -> m.setScale(1f, -1f)
            5 -> { m.setRotate(90f); m.postScale(-1f, 1f) }
            6 -> m.setRotate(90f)
            7 -> { m.setRotate(-90f); m.postScale(-1f, 1f) }
            8 -> m.setRotate(-90f)
        }
        val seen = RectF(0f, 0f, width.toFloat(), height.toFloat())
        m.mapRect(seen)
        m.postTranslate(-seen.left, -seen.top)
        return m
    }

    /** The TIFF structure in the APP1 segment "Exif". */
    private fun exif(jpeg: ByteArray): ByteBuffer? {
        val b = ByteBuffer.wrap(jpeg)
        if (b.getShort(0) != 0xFFD8.toShort()) return null
        var at = 2
        while (true) {
            val marker = b.getShort(at).toInt() and 0xFFFF
            // Metadata ends where the picture starts.
            if (marker < 0xFFC0 || marker == 0xFFDA) return null
            val length = b.getShort(at + 2).toInt() and 0xFFFF
            if (marker == 0xFFE1 && String(jpeg, at + 4, 6, Charsets.ISO_8859_1) == "Exif\u0000\u0000") {
                return ByteBuffer.wrap(jpeg.copyOfRange(at + 10, minOf(at + 2 + length, jpeg.size)))
            }
            at += 2 + length
        }
    }

    private fun orientation(tiff: ByteBuffer): Int? {
        tiff.order(if (tiff.get(0) == 'I'.code.toByte()) ByteOrder.LITTLE_ENDIAN else ByteOrder.BIG_ENDIAN)
        val directory = tiff.getInt(4)
        for (i in 0 until (tiff.getShort(directory).toInt() and 0xFFFF)) {
            val entry = directory + 2 + i * 12
            if (tiff.getShort(entry).toInt() == 0x0112) return tiff.getShort(entry + 8).toInt()
        }
        return null
    }
}
