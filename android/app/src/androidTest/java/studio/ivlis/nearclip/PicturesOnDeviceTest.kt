package studio.ivlis.nearclip

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.os.Build
import android.util.Base64
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel
import com.google.zxing.qrcode.encoder.Encoder
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.model.Clip
import studio.ivlis.nearclip.core.model.ClipKind
import studio.ivlis.nearclip.core.model.LinkPicture
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.runtime.ImageTools
import studio.ivlis.nearclip.runtime.QrCodes
import studio.ivlis.nearclip.runtime.QrFinder
import studio.ivlis.nearclip.ui.view.Picture
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.ByteBuffer
import java.util.Random
import java.util.zip.CRC32
import kotlin.math.abs

/** Pictures as Android decodes them: photos that lie on their side, parts of large ones (DESIGN §9.3), QR codes (§9.8) and pictures of links (§10.3). */
@RunWith(AndroidJUnit4::class)
class PicturesOnDeviceTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val folder = File(context.cacheDir, "pictures-test").apply { mkdirs() }

    @After
    fun clean() {
        folder.deleteRecursively()
    }

    /** What is seen: red on the upper left, green on the upper right, blue below. */
    private fun seen(width: Int, height: Int): Bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888).also { b ->
        val paint = Paint()
        fun part(color: Int, left: Float, top: Float, right: Float, bottom: Float) = Canvas(b).drawRect(left * width, top * height, right * width, bottom * height, paint.apply { this.color = color })
        part(Color.RED, 0f, 0f, 0.5f, 0.5f)
        part(Color.GREEN, 0.5f, 0f, 1f, 0.5f)
        part(Color.BLUE, 0f, 0.5f, 1f, 1f)
    }

    /** The JPEG file a camera makes of it: the picture stored so that it has to be turned back, and the note that says so. */
    private fun photo(orientation: Int, width: Int = 320, height: Int = 480): File {
        val turn = android.graphics.Matrix().apply {
            when (orientation) {
                2 -> setScale(-1f, 1f)
                3 -> setRotate(180f)
                4 -> setScale(1f, -1f)
                5 -> { setRotate(90f); postScale(-1f, 1f) }
                6 -> setRotate(-90f)
                7 -> { setRotate(-90f); postScale(-1f, 1f) }
                8 -> setRotate(90f)
            }
        }
        val original = seen(width, height)
        val stored = Bitmap.createBitmap(original, 0, 0, width, height, turn, true)
        val jpeg = ByteArrayOutputStream().also { stored.compress(Bitmap.CompressFormat.JPEG, 95, it) }.toByteArray()
        val tiff = ByteBuffer.allocate(26).put("MM".toByteArray()).putShort(42).putInt(8).putShort(1)
            .putShort(0x0112).putShort(3).putInt(1).putShort(orientation.toShort()).putShort(0).putInt(0).array()
        val exif = ByteBuffer.allocate(4 + 6 + tiff.size).putShort(0xFFE1.toShort()).putShort((2 + 6 + tiff.size).toShort()).put("Exif\u0000\u0000".toByteArray()).put(tiff).array()
        return File(folder, "photo-$orientation.jpg").apply { writeBytes(jpeg.copyOf(2) + exif + jpeg.copyOfRange(2, jpeg.size)) }
    }

    private fun assertColor(name: String, want: Int, got: Int) {
        val far = maxOf(abs(Color.red(want) - Color.red(got)), abs(Color.green(want) - Color.green(got)), abs(Color.blue(want) - Color.blue(got)))
        assertTrue("$name: ${Integer.toHexString(got)}", far < 40)
    }

    private fun assertSeen(name: String, b: Bitmap) {
        assertColor("$name upper left", Color.RED, b.getPixel(b.width / 4, b.height / 4))
        assertColor("$name upper right", Color.GREEN, b.getPixel(b.width * 3 / 4, b.height / 4))
        assertColor("$name below", Color.BLUE, b.getPixel(b.width / 4, b.height * 3 / 4))
    }

    @Test
    fun photosStandUprightEverywhere() {
        for (orientation in 1..8) {
            val file = photo(orientation)
            assertEquals(orientation, ImageTools.orientation(file))
            assertEquals(320 to 480, ImageTools.bounds(file))
            assertEquals(320 to 480, ImageTools.bounds(file.readBytes()))
            assertSeen("thumbnail of $orientation", ImageTools.thumbnail("photo-$orientation", 120, file::readBytes)!!)
            assertSeen("decoded $orientation", ImageTools.decode(file, 240)!!.also { assertEquals(240, maxOf(it.width, it.height)) })
            val picture = Picture.open(file, Size(200f, 200f))!!
            assertEquals(Size(320f, 480f), picture.size)
            assertSeen("whole $orientation", picture.whole.asAndroidBitmap())
            // A part across the border between green and blue on the right.
            val part = picture.part(RectF(200f, 200f, 300f, 280f), 1)!!.asAndroidBitmap()
            assertEquals(100 to 80, part.width to part.height)
            assertColor("part of $orientation, above", Color.GREEN, part.getPixel(50, 10))
            assertColor("part of $orientation, below", Color.BLUE, part.getPixel(50, 70))
        }
    }

    @Test
    fun aHugePictureTakesLittleMemory() {
        val file = File(folder, "huge.png")
        // 100 megapixels, one color per quarter.
        val row = seen(1000, 1000)
        val scaled = Bitmap.createScaledBitmap(row, 10_000, 10_000, false)
        file.outputStream().use { scaled.compress(Bitmap.CompressFormat.PNG, 100, it) }
        scaled.recycle()
        val picture = Picture.open(file, Size(1080f, 1800f))!!
        assertEquals(Size(10_000f, 10_000f), picture.size)
        assertTrue("${picture.whole.width}", picture.whole.width in 1080..2160)
        assertSeen("huge", picture.whole.asAndroidBitmap())
        val part = picture.part(RectF(4_900f, 4_900f, 5_980f, 6_700f), 1)!!.asAndroidBitmap()
        assertEquals(1080 to 1800, part.width to part.height)
        assertColor("above the middle", Color.GREEN, part.getPixel(600, 20))
        assertColor("below the middle", Color.BLUE, part.getPixel(600, 1_500))
    }

    @Test
    fun whatIsNoPictureIsNotOpened() {
        val file = File(folder, "text.png").apply { writeText("no picture at all") }
        assertNull(Picture.open(file, Size(100f, 100f)))
        assertNull(Picture.open(File(folder, "missing.png"), Size(100f, 100f)))
        assertNull(ImageTools.bounds(file))
        assertNull(ImageTools.decode(file, 100))
        // Cut off in the middle, as after a full disk: whatever Android makes of it, it does not crash.
        val cut = File(folder, "cut.jpg").apply { writeBytes(photo(6).readBytes().let { it.copyOf(it.size / 2) }) }
        Picture.open(cut, Size(100f, 100f))?.part(RectF(0f, 0f, 100f, 400f), 1)
        ImageTools.thumbnail("cut", 100, cut::readBytes)
        assertNull(ImageTools.thumbnail("text", 100, file::readBytes))
        assertNull(ImageTools.thumbnail("missing", 100) { null })
    }

    // ---- pictures of links (PROTOCOL §15.3) ----

    private fun file(b: Bitmap, format: Bitmap.CompressFormat) = ByteArrayOutputStream().also { b.compress(format, 90, it) }.toByteArray()

    /** What is kept of the picture a page has, after looking whether other devices take it. */
    private fun kept(file: ByteArray): Bitmap {
        val jpeg = checkNotNull(ImageTools.reducedForLink(file)) { "not a picture" }
        assertTrue("${jpeg.size} bytes", LinkPicture.isValid(jpeg) && jpeg.size <= 80_000)
        assertFalse("metadata", "Exif" in String(jpeg, Charsets.ISO_8859_1))
        return BitmapFactory.decodeByteArray(jpeg, 0, jpeg.size).also { assertEquals(it.width to it.height, LinkPicture.size(jpeg)) }
    }

    @Test
    fun thePictureOfAPageIsKeptSmall() {
        for (format in listOf(Bitmap.CompressFormat.PNG, Bitmap.CompressFormat.JPEG, @Suppress("DEPRECATION") Bitmap.CompressFormat.WEBP)) {
            val large = kept(file(seen(2400, 1260), format))
            assertEquals(640 to 336, large.width to large.height)
            assertSeen("$format", large)
        }
        assertEquals("a small one keeps its size", 200 to 100, kept(file(seen(200, 100), Bitmap.CompressFormat.PNG)).let { it.width to it.height })
        for (orientation in 1..8) assertSeen("photo $orientation", kept(photo(orientation).readBytes()).also { assertEquals(320 to 480, it.width to it.height) })
        // Nothing is harder to make small than noise.
        val noise = Random(1).let { random -> Bitmap.createBitmap(IntArray(1200 * 1200) { random.nextInt() or (0xFF shl 24) }, 1200, 1200, Bitmap.Config.ARGB_8888) }
        assertTrue(kept(file(noise, Bitmap.CompressFormat.PNG)).width in 200..640)
        // Logos are often transparent.
        val logo = Bitmap.createBitmap(300, 300, Bitmap.Config.ARGB_8888).also { Canvas(it).drawRect(100f, 100f, 200f, 200f, Paint().apply { color = Color.BLUE }) }
        val onWhite = kept(file(logo, Bitmap.CompressFormat.PNG))
        assertColor("around the logo", Color.WHITE, onWhite.getPixel(20, 20))
        assertColor("the logo", Color.BLUE, onWhite.getPixel(150, 150))
        assertColor("the first frame", Color.RED, kept(Base64.decode(MOVING, Base64.DEFAULT)).getPixel(48, 32))
    }

    @Test
    fun whatIsNoUsefulPictureIsNotKept() {
        val png = file(seen(640, 336), Bitmap.CompressFormat.PNG)
        assertNull(ImageTools.reducedForLink(ByteArray(0)))
        assertNull(ImageTools.reducedForLink("<html>Not found</html>".toByteArray()))
        assertNull("a dot for counting visitors", ImageTools.reducedForLink(file(seen(1, 1), Bitmap.CompressFormat.PNG)))
        assertNull("a line", ImageTools.reducedForLink(file(seen(640, 63), Bitmap.CompressFormat.PNG)))
        // A little file that says it has 60 megapixels.
        val huge = png.copyOf()
        ByteBuffer.wrap(huge).putInt(16, 10_000).putInt(20, 6_000).putInt(29, CRC32().apply { update(huge, 12, 17) }.value.toInt())
        assertEquals(10_000, BitmapFactory.Options().apply { inJustDecodeBounds = true; BitmapFactory.decodeByteArray(huge, 0, huge.size, this) }.outWidth)
        assertNull("huge", ImageTools.reducedForLink(huge))
        if (Build.VERSION.SDK_INT >= 28) for (whole in listOf(png, file(seen(640, 336), Bitmap.CompressFormat.JPEG))) assertNull("cut off", ImageTools.reducedForLink(whole.copyOf(whole.size / 2)))
    }

    /** Any device of the group can send a picture, and what it says about itself may be a lie. */
    @Test
    fun picturesFromOtherDevicesDoNoHarm() {
        val jpeg = file(seen(640, 336), Bitmap.CompressFormat.JPEG)
        fun shown(name: String, file: ByteArray?) = ImageTools.linkPicture("$name-test", 200) { file }
        assertSeen("shown", shown("good", jpeg)!!)
        assertSeen("known", shown("good", null)!!)
        val header = (2 until jpeg.size).first { jpeg[it] == 0xFF.toByte() && jpeg[it + 1].toInt() and 0xFF in 0xC0..0xC2 }
        val huge = jpeg.copyOf().also { file -> for (i in 5..8) file[header + i] = 0xEA.toByte() }
        assertEquals(0xEAEA to 0xEAEA, LinkPicture.size(huge))
        assertNull(shown("huge", huge))
        assertNull(shown("broken", jpeg.copyOf(3) + ByteArray(1_000) { 7 }))
        assertNull(shown("gone", null))
        // Whatever Android makes of half a picture, it does not crash.
        shown("cut", jpeg.copyOf(jpeg.size / 2))
    }

    // ---- QR codes ----

    private fun code(text: String, ink: Int, paper: Int, module: Int = 6): Bitmap {
        val code = Encoder.encode(text, ErrorCorrectionLevel.M).matrix
        val side = (code.width + 8) * module
        return Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888).also { b ->
            b.eraseColor(paper)
            val paint = Paint().apply { color = ink }
            for (y in 0 until code.height) for (x in 0 until code.width) if (code.get(x, y).toInt() == 1) {
                Canvas(b).drawRect((x + 4f) * module, (y + 4f) * module, (x + 5f) * module, (y + 5f) * module, paint)
            }
        }
    }

    @Test
    fun findsCodesInAnyColorsAndOnTransparentPictures() {
        assertEquals("plain", QrFinder.find(code("plain", Color.BLACK, Color.WHITE)))
        assertEquals("light on dark", QrFinder.find(code("light on dark", 0xFFE8E8F0.toInt(), 0xFF101018.toInt())))
        assertEquals("colors", QrFinder.find(code("colors", 0xFF2030A0.toInt(), 0xFFF0E0A0.toInt())))
        assertEquals("black on nothing", QrFinder.find(code("black on nothing", Color.BLACK, Color.TRANSPARENT)))
        assertEquals("white on nothing", QrFinder.find(code("white on nothing", Color.WHITE, Color.TRANSPARENT)))
        assertNull(QrFinder.find(seen(300, 300)))
    }

    @Test
    fun resultsAreKeptEncryptedAndGoWithThePicture() = runBlocking {
        val store = FileStore(File(folder, "store"))
        val secret = "WIFI:T:WPA;S:Cafe;P:hello-2026;;"
        val file = File(folder, "code.png").apply { outputStream().use { code(secret, Color.BLACK, Color.WHITE).compress(Bitmap.CompressFormat.PNG, 100, it) } }
        val plain = File(folder, "plain.png").apply { outputStream().use { seen(200, 200).compress(Bitmap.CompressFormat.PNG, 100, it) } }
        fun clip(sha: String) = Clip(id = sha, ts = 1, src = "a", kind = ClipKind.IMAGE, sha = sha, groupId = "g")
        val codes = QrCodes(store)
        assertTrue(codes.isUnread(clip("one")))
        codes.read(clip("one"), file)
        codes.read(clip("two"), plain)
        assertEquals(mapOf("one" to secret, "two" to ""), codes.found.value)
        // Kept over a restart, but not for others to read.
        assertEquals(codes.found.value, QrCodes(FileStore(File(folder, "store"))).found.value)
        assertTrue(File(folder, "store").walk().filter { it.isFile }.none { "hello-2026" in it.readText(Charsets.ISO_8859_1) })
        codes.keepOnly(setOf("two", "three"))
        assertEquals(mapOf("two" to ""), QrCodes(FileStore(File(folder, "store"))).found.value)
        // A picture that cannot be read counts as not read yet.
        codes.read(clip("three"), File(folder, "missing.png"))
        assertTrue(codes.isUnread(clip("three")))
        assertEquals(200, BitmapFactory.decodeFile(plain.path).width)
    }

    private companion object {
        /** A GIF of two frames, the first one red and the second one blue. */
        const val MOVING = "R0lGODlhYABAAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAAYABAAAAIgAABCBxIsKDBgwgTKlzIsKHDhxAjSpxIsaLFixgzatzIsaPHjyBDihxJsqTJkyhTql" +
            "zJsqXLlzBjypxJs6bNmzhz6tzJs6fPn0CDCh1KtKjRo0iTKl3KtKnTp1CjSp1KtarVq1izat3KtavXr2DDih1LtqzZs2jTql3Ltq3bkwEBACH5BAEKAAEALAAAAABgAEAAgQAA/wAAAAAAAAAAAAiA" +
            "AAEIHEiwoMGDCBMqXMiwocOHECNKnEixosWLGDNq3Mixo8ePIEOKHEmypMmTKFOqXMmypcuXMGPKnEmzps2bOHPq3Mmzp8+fQIMKHUq0qNGjSJMqXcq0qdOnUKNKnUq1qtWrWLNq3cq1q9evYMOKHU" +
            "u2rNmzaNOqXcu2rduTAQEAOw=="
    }
}
