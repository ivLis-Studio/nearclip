package studio.ivlis.nearclip

import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel
import com.google.zxing.qrcode.encoder.Encoder
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.runtime.QrFinder
import kotlin.math.cos
import kotlin.math.sin
import kotlin.random.Random

/** QR codes in pictures (DESIGN §9.8). */
class QrFinderTest {
    /** A picture in shades of gray to draw codes on. */
    private class Sheet(val width: Int, val height: Int, private val paper: Int = 255, private val ink: Int = 0) {
        private val pixels = ByteArray(width * height) { paper.toByte() }

        /** Around the middle ([x], [y]), with [module] pixels for each module, turned by [degrees]. */
        fun code(text: String, x: Int, y: Int, module: Double, degrees: Double = 0.0): Sheet {
            val code = Encoder.encode(text, ErrorCorrectionLevel.M, mapOf(EncodeHintType.CHARACTER_SET to "UTF-8")).matrix
            val (sin, cos) = Math.toRadians(degrees).let { sin(it) to cos(it) }
            for (py in 0 until height) for (px in 0 until width) {
                val dx = (px - x) / module
                val dy = (py - y) / module
                val mx = dx * cos + dy * sin + code.width / 2.0
                val my = -dx * sin + dy * cos + code.height / 2.0
                if (mx >= 0 && my >= 0 && mx < code.width && my < code.height) pixels[py * width + px] = (if (code.get(mx.toInt(), my.toInt()).toInt() == 1) ink else paper).toByte()
            }
            return this
        }

        fun noise(random: Random): Sheet {
            for (i in pixels.indices) pixels[i] = random.nextInt(256).toByte()
            return this
        }

        fun find() = QrFinder.find(QrFinder.Gray(width, height, pixels))
    }

    @Test
    fun findsCodesUprightTurnedLightOnDarkSmallAndLarge() {
        val text = "https://example.com/ticket?id=4711"
        assertEquals(text, Sheet(600, 800).code(text, 300, 400, 8.0).find())
        for (degrees in listOf(17.0, 45.0, 90.0, 200.0)) assertEquals(text, Sheet(700, 700).code(text, 350, 350, 8.0, degrees).find(), "turned by $degrees")
        assertEquals(text, Sheet(600, 600, paper = 20, ink = 235).code(text, 300, 300, 8.0, 10.0).find())
        // In a corner of a large screenshot, and over all of a large photo.
        assertEquals(text, Sheet(1440, 3200).code(text, 1250, 2950, 4.0).find())
        assertEquals(text, Sheet(3000, 4000).code(text, 1500, 2000, 90.0, 5.0).find())
        assertEquals("한글과 émoji 🙂", Sheet(500, 500).code("한글과 émoji 🙂", 250, 250, 8.0).find())
    }

    @Test
    fun theLargestOfSeveralCounts() {
        val sheet = Sheet(1000, 1400).code("small", 200, 200, 5.0).code("large", 550, 900, 16.0).code("medium", 800, 250, 8.0)
        assertEquals("large", sheet.find())
    }

    @Test
    fun otherPicturesHaveNone() {
        assertNull(Sheet(800, 600).find())
        assertNull(Sheet(1, 1).find())
        assertNull(Sheet(3000, 2).find())
        assertNull(Sheet(900, 900).noise(Random(7)).find())
    }
}
