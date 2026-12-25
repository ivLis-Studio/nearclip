package studio.ivlis.nearclip

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.util.Log
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.runtime.Ocr
import studio.ivlis.nearclip.runtime.OcrLanguage
import studio.ivlis.nearclip.runtime.OcrLanguage.CHINESE_SIMPLIFIED
import studio.ivlis.nearclip.runtime.OcrLanguage.CHINESE_TRADITIONAL
import studio.ivlis.nearclip.runtime.OcrLanguage.ENGLISH
import studio.ivlis.nearclip.runtime.OcrLanguage.GERMAN
import studio.ivlis.nearclip.runtime.OcrLanguage.JAPANESE
import studio.ivlis.nearclip.runtime.OcrLanguage.KOREAN
import studio.ivlis.nearclip.runtime.OcrLanguage.SPANISH
import java.io.File

/** "Copy text" (DESIGN §7.1) in the languages the user chose (§9.17): the bundled models read text on the device. */
@RunWith(AndroidJUnit4::class)
class OcrTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext

    private fun <T> withPicture(lines: List<String>, size: Float = 72f, use: (File) -> T): T {
        val bitmap = Bitmap.createBitmap(1400, (60 + lines.size * size * 2.5f).toInt(), Bitmap.Config.ARGB_8888)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.BLACK; textSize = size }
        Canvas(bitmap).apply {
            drawColor(Color.WHITE)
            lines.forEachIndexed { i, line -> drawText(line, 60f, 30 + size * (2.5f * i + 1.7f), paint) }
        }
        return withFile(bitmap, use)
    }

    private fun <T> withFile(bitmap: Bitmap, use: (File) -> T): T {
        val file = File(context.cacheDir, "ocr-test.png")
        file.outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
        return use(file).also { file.delete() }
    }

    private fun read(lines: List<String>, vararg languages: OcrLanguage): List<String> {
        val text = withPicture(lines) { runBlocking { Ocr.recognize(context, it, languages.toSet()) } }
        assertNotNull("the image could not be read", text)
        return Ocr.lines(text!!).map { it.replace(" ", "") }
    }

    @Test
    fun readsKoreanAndEnglishOnTheDevice() {
        val lines = read(listOf("Nearclip copies text", "안녕하세요 반갑습니다"), KOREAN, ENGLISH)
        assertEquals(lines.toString(), 2, lines.size)
        assertTrue(lines.toString(), lines[0].contains("Nearclip"))
        assertTrue(lines.toString(), lines[1].contains("안녕하세요"))
    }

    /** How many of [lines] search finds. */
    private fun found(bitmap: Bitmap, lines: List<String>): Int {
        val text = withFile(bitmap) { runBlocking { Ocr.recognizeQuietly(context, it, setOf(KOREAN, ENGLISH)) } }
        assertNotNull("the image could not be read", text)
        // One letter may be wrong here and there: half a line is enough to find it.
        return lines.count { line -> line.chunked((line.length + 1) / 2).any { it.replace(" ", "") in text!!.replace(" ", "") } }
    }

    private val korean = listOf(
        "이번 분기 실적이 예상보다 좋아서", "연말 행사를 조금 크게 열기로 했습니다.", "장소는 마포구 양화로에 있는 공연장입니다.", "주문하신 상품은 내일 발송되며,",
        "배송 상황은 앱에서 확인할 수 있습니다.", "문의는 고객센터로 연락해 주세요.", "회의가 목요일 오후로 바뀌었어요.", "인쇄한 도면을 가져와 주세요.",
    )

    /** Tesseract takes evenly spaced Korean lines for columns of vertical writing, unless it is told that there is one column. */
    @Test
    fun findsKoreanLinesOnAPage() {
        val page = Bitmap.createBitmap(1080, 900, Bitmap.Config.ARGB_8888)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = 0xFF202124.toInt(); textSize = 42f }
        Canvas(page).apply {
            drawColor(Color.WHITE)
            korean.forEachIndexed { i, line -> drawText(line, 60f, 120f + i * 66, paint) }
        }
        val found = found(page, korean)
        assertTrue("$found of ${korean.size}", found >= korean.size - 1)
    }

    /** It looks at each color by itself, and yellow is dark in blue. */
    @Test
    fun findsTextInChatBubblesOfAnyColor() {
        val chat = Bitmap.createBitmap(1080, 1700, Bitmap.Config.ARGB_8888)
        val text = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = 0xFF191919.toInt(); textSize = 40f }
        val bubble = Paint(Paint.ANTI_ALIAS_FLAG)
        Canvas(chat).apply {
            drawColor(0xFFB2C7D9.toInt())
            korean.forEachIndexed { i, line ->
                val width = text.measureText(line)
                val left = if (i % 2 == 0) 60f else 1020 - width - 60
                bubble.color = if (i % 2 == 0) Color.WHITE else 0xFFFEE500.toInt()
                drawRoundRect(left, 60f + i * 200, left + width + 60, 170f + i * 200, 28f, 28f, bubble)
                drawText(line, left + 30, 130f + i * 200, text)
            }
        }
        val found = found(chat, korean)
        assertTrue("$found of ${korean.size}", found >= korean.size - 1)
    }

    @Test
    fun aPhotoOfThingsHasNoText() {
        // Waves and leaves: soft shapes of every size.
        val random = java.util.Random(4)
        val photo = Bitmap.createBitmap(1200, 900, Bitmap.Config.ARGB_8888)
        val paint = Paint(Paint.ANTI_ALIAS_FLAG)
        Canvas(photo).apply {
            drawColor(0xFF6E8FA8.toInt())
            repeat(900) {
                val x = random.nextInt(1200).toFloat()
                val y = random.nextInt(900).toFloat()
                paint.color = Color.argb(120, random.nextInt(160), 80 + random.nextInt(140), 60 + random.nextInt(120))
                drawOval(x, y, x + 8 + random.nextInt(90), y + 6 + random.nextInt(40), paint)
            }
        }
        val text = withFile(photo) { runBlocking { Ocr.recognizeQuietly(context, it, setOf(KOREAN, ENGLISH)) } }
        assertTrue("invented: $text", text!!.trim().length <= 3)
    }

    @Test
    fun readsTheOtherLanguages() {
        for ((language, line, expected) in listOf(
            Triple(JAPANESE, "会議は木曜日の午後三時です", "木曜日"),
            Triple(CHINESE_SIMPLIFIED, "会议改到星期四下午三点", "星期四"),
            Triple(CHINESE_TRADITIONAL, "會議改到星期四下午三點", "星期四"),
            Triple(SPANISH, "La reunión será mañana", "reunión"),
            Triple(GERMAN, "Schöne Grüße aus Köln", "Grüße"),
        )) {
            val lines = read(listOf(line, "Meeting room 12"), language, ENGLISH)
            assertTrue("$language: $lines", lines.any { it.contains(expected) })
            assertTrue("$language: $lines", lines.any { it.contains("Meeting") })
        }
    }

    @Test
    fun modelsOnTheDeviceFollowTheChoice() {
        fun models() = File(context.filesDir, "tesseract/tessdata").list().orEmpty().filter { it.endsWith(".traineddata") }.toSet()
        read(listOf("One"), ENGLISH)
        assertEquals(setOf("eng.traineddata"), models())
        read(listOf("Two"), GERMAN, ENGLISH)
        assertEquals(setOf("eng.traineddata", "deu.traineddata"), models())
        read(listOf("Three"), KOREAN, ENGLISH)
        assertEquals(setOf("eng.traineddata", "kor.traineddata"), models())
    }

    /** Not a check: how long a screenful of text takes with one, two and all languages (-e measure true, result in the log). */
    @Test
    fun howLongReadingTakes() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("measure") == "true")
        val english = "The quick brown fox jumps over the lazy dog, twice a day."
        val mixed = List(24) { if (it % 2 == 0) korean[it / 2 % korean.size] else english }
        for ((name, page) in listOf("English" to List(24) { english }, "Korean and English" to mixed)) {
            for (languages in listOf(setOf(ENGLISH), setOf(KOREAN, ENGLISH), OcrLanguage.entries.toSet())) {
                val times = withPicture(page, size = 46f) { file ->
                    runBlocking { Ocr.recognizeQuietly(context, file, languages) }
                    List(3) {
                        val started = System.nanoTime()
                        runBlocking { Ocr.recognizeQuietly(context, file, languages) }
                        (System.nanoTime() - started) / 1_000_000
                    }
                }
                Log.i("OcrTest", "$name page, ${languages.size} language(s): ${times.sorted()[1]} ms $times")
            }
        }
    }
}
