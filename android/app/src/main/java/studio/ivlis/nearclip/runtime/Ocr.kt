package studio.ivlis.nearclip.runtime

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ColorMatrix
import android.graphics.ColorMatrixColorFilter
import android.graphics.Paint
import android.os.Process
import androidx.core.graphics.createBitmap
import com.googlecode.tesseract.android.TessBaseAPI
import com.googlecode.tesseract.android.TessBaseAPI.PageIteratorLevel.RIL_TEXTLINE
import com.googlecode.tesseract.android.TessBaseAPI.PageSegMode
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.BuildConfig
import java.io.File
import java.util.concurrent.Executors

/**
 * "Copy text" on image clips (DESIGN §7.1) and the text that history search finds (§8.6): Tesseract (Tesseract4Android) with
 * the bundled tessdata_fast models of the languages the user chose (§9.17). Those are copied from the APK to app storage when
 * they are first used; the image never leaves the device and nothing is downloaded.
 */
object Ocr {
    /** Longest image side handed to Tesseract; larger photos are downsampled. */
    private const val MAX_SIDE = 3000
    /** Tesseract's confidence in a line, 0–100. Below are the letters it sees in leaves and waves; lines of text have 70 and more. */
    private const val MIN_CONFIDENCE = 60
    /** With this mean confidence nothing was missed. */
    private const val SURE = 94
    private val asked = Mutex()
    private val models = Mutex()

    /** Reading for search: one image at a time, behind everything else the phone does. */
    private val quiet by lazy {
        Executors.newSingleThreadExecutor { task ->
            Thread({
                Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND)
                task.run()
            }, "nearclip-ocr").apply { isDaemon = true }
        }.asCoroutineDispatcher()
    }

    /** The recognized text, "" when there is none, or null when the image could not be read. */
    suspend fun recognize(context: Context, image: File, languages: Set<OcrLanguage>): String? =
        withContext(Dispatchers.Default) { asked.withLock { read(context, image, languages, inOrder = true) } }

    /** The same for search, without making "Copy text" wait. The order of the lines does not matter there. */
    suspend fun recognizeQuietly(context: Context, image: File, languages: Set<OcrLanguage>): String? =
        withContext(quiet) { read(context, image, languages, inOrder = false) }

    private class Page(val text: String, val confidence: Int)

    /**
     * Reads the picture as one column, which works for nearly everything on a screen. Taking a page apart into its columns keeps their
     * order but loses much of an East Asian page, so [inOrder] does it first and keeps the result only when that found as much.
     */
    private suspend fun read(context: Context, image: File, languages: Set<OcrLanguage>, inOrder: Boolean): String? {
        val picture = ImageTools.decode(image, MAX_SIDE)?.let(::gray) ?: return null
        val api = TessBaseAPI()
        return try {
            val ordered = languages.sorted().map { it.model }
            // Tesseract reads the models when it starts: until then another choice must not take them away.
            val ready = models.withLock { prepare(context, ordered)?.let { api.init(it.path, ordered.joinToString("+")) } }
            if (ready != true) return null
            // Evenly spaced East Asian lines look like vertical writing, for which there are no models here.
            api.setVariable("textord_tabfind_vertical_text", "0")
            val columns = if (inOrder) page(api, picture, PageSegMode.PSM_AUTO) else null
            if (columns != null && columns.confidence >= SURE && columns.text.isNotEmpty()) return columns.text
            val lines = page(api, picture, PageSegMode.PSM_SINGLE_COLUMN)
            if (columns != null && columns.text.length >= lines.text.length * 9 / 10) columns.text else lines.text
        } catch (_: Throwable) {
            null
        } finally {
            api.recycle()
            picture.recycle()
        }
    }

    /** The lines Tesseract trusts. */
    private fun page(api: TessBaseAPI, picture: Bitmap, mode: Int): Page {
        api.setPageSegMode(mode)
        api.setImage(picture)
        val all = api.getUTF8Text().orEmpty()
        val trusted = StringBuilder()
        val line = if (all.isBlank()) null else api.resultIterator
        if (line != null) {
            line.begin()
            do {
                if (line.confidence(RIL_TEXTLINE) >= MIN_CONFIDENCE) trusted.append(line.getUTF8Text(RIL_TEXTLINE).orEmpty())
            } while (line.next(RIL_TEXTLINE))
            line.delete()
        }
        return Page(trusted.toString(), api.meanConfidence())
    }

    /** Without colors: Tesseract looks at each color by itself and takes a yellow chat bubble, which is dark in blue, for ink. */
    private fun gray(picture: Bitmap): Bitmap {
        val out = createBitmap(picture.width, picture.height)
        // What is transparent is white, as on a page.
        out.eraseColor(Color.WHITE)
        Canvas(out).drawBitmap(picture, 0f, 0f, Paint().apply { colorFilter = ColorMatrixColorFilter(ColorMatrix().apply { setSaturation(0f) }) })
        picture.recycle()
        return out
    }

    /** Lines with text, trailing spaces removed: what "Copy text" puts on the clipboard. */
    fun lines(text: String): List<String> = text.lines().map { it.trimEnd() }.filter { it.isNotBlank() }

    /** filesDir/tesseract/tessdata: these [models], copied once per app version, and no others. */
    private fun prepare(context: Context, models: List<String>): File? = runCatching {
        val root = File(context.filesDir, "tesseract")
        val data = File(root, "tessdata").apply { mkdirs() }
        val marker = File(data, "version")
        val version = BuildConfig.VERSION_CODE.toString()
        val files = models.map { "$it.traineddata" }
        val current = marker.isFile && marker.readText() == version
        data.listFiles()?.forEach { if (it != marker && (!current || it.name !in files)) it.delete() }
        for (name in files) if (!File(data, name).isFile) {
            val part = File(data, "$name.part")
            context.assets.open("tessdata/$name").use { input -> part.outputStream().use { input.copyTo(it) } }
            check(part.renameTo(File(data, name))) { "cannot store $name" }
        }
        if (!current) marker.writeText(version)
        root
    }.getOrNull()
}
