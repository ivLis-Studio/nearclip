package studio.ivlis.nearclip

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.Ocr
import java.io.File

/** "Copy text" (DESIGN §7.1): the bundled Korean and English models read text on the device. */
@RunWith(AndroidJUnit4::class)
class OcrTest {
    @Test
    fun readsKoreanAndEnglishOnTheDevice() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val bitmap = Bitmap.createBitmap(1400, 420, Bitmap.Config.ARGB_8888)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.BLACK; textSize = 72f }
        Canvas(bitmap).apply {
            drawColor(Color.WHITE)
            drawText("Nearclip copies text", 60f, 150f, paint)
            drawText("안녕하세요 반갑습니다", 60f, 330f, paint)
        }
        val file = File(context.cacheDir, "ocr-test.png")
        file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
        val recognized = runBlocking { Ocr.recognize(context, file) }
        file.delete()
        assertNotNull("the image could not be read", recognized)
        val text = recognized!!
        val lines = Ocr.lines(text)
        assertEquals(text, 2, lines.size)
        assertTrue(text, lines[0].contains("Nearclip"))
        assertTrue(text, lines[1].replace(" ", "").contains("안녕하세요"))
    }
}
