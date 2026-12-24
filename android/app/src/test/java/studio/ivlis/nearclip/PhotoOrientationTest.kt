package studio.ivlis.nearclip

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.runtime.PhotoOrientation
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.random.Random

/** The note in a photo about how it has to be turned. Any file can come here. */
class PhotoOrientationTest {
    private fun segment(marker: Int, data: ByteArray) =
        ByteBuffer.allocate(4 + data.size).putShort(marker.toShort()).putShort((data.size + 2).toShort()).put(data).array()

    private fun exif(orientation: Int, order: ByteOrder): ByteArray {
        val tiff = ByteBuffer.allocate(8 + 2 + 2 * 12 + 4).order(order)
        tiff.put((if (order == ByteOrder.BIG_ENDIAN) "MM" else "II").toByteArray()).putShort(42).putInt(8).putShort(2)
        tiff.putShort(0x010F).putShort(2).putInt(4).putInt(0)
        tiff.putShort(0x0112).putShort(3).putInt(1).putShort(orientation.toShort()).putShort(0)
        return segment(0xFFE1, "Exif\u0000\u0000".toByteArray() + tiff.array())
    }

    private fun jpeg(vararg segments: ByteArray) =
        byteArrayOf(0xFF.toByte(), 0xD8.toByte()) + segments.fold(ByteArray(0), ByteArray::plus) + segment(0xFFDA, ByteArray(6)) + ByteArray(40) { 0x11 }

    @Test
    fun readsTheNoteInBothByteOrders() {
        val jfif = segment(0xFFE0, "JFIF\u0000".toByteArray() + ByteArray(9))
        val other = segment(0xFFE1, "http://ns.adobe.com/xap/1.0/\u0000<x/>".toByteArray())
        for (order in listOf(ByteOrder.BIG_ENDIAN, ByteOrder.LITTLE_ENDIAN)) for (o in 1..8) {
            assertEquals(o, PhotoOrientation.of(jpeg(exif(o, order))))
            assertEquals(o, PhotoOrientation.of(jpeg(jfif, other, exif(o, order))))
        }
    }

    @Test
    fun whatMakesNoSenseIsUpright() {
        val photo = jpeg(exif(6, ByteOrder.BIG_ENDIAN))
        assertEquals(PhotoOrientation.UPRIGHT, PhotoOrientation.of(ByteArray(0)))
        assertEquals(PhotoOrientation.UPRIGHT, PhotoOrientation.of(jpeg()))
        assertEquals(PhotoOrientation.UPRIGHT, PhotoOrientation.of(jpeg(exif(0, ByteOrder.BIG_ENDIAN))))
        assertEquals(PhotoOrientation.UPRIGHT, PhotoOrientation.of(jpeg(exif(9, ByteOrder.BIG_ENDIAN))))
        assertEquals(PhotoOrientation.UPRIGHT, PhotoOrientation.of("\u0089PNG\r\n".toByteArray(Charsets.ISO_8859_1)))
        // Cut off anywhere, or with any byte changed, it ends with some answer.
        for (length in photo.indices) assert(PhotoOrientation.of(photo.copyOf(length)) in 1..8)
        val random = Random(3)
        repeat(20_000) {
            val broken = photo.copyOf()
            repeat(3) { broken[random.nextInt(broken.size)] = random.nextInt().toByte() }
            assert(PhotoOrientation.of(broken) in 1..8)
        }
    }
}
