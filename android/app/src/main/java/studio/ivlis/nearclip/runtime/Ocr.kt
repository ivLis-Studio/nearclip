package studio.ivlis.nearclip.runtime

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.googlecode.tesseract.android.TessBaseAPI
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import studio.ivlis.nearclip.BuildConfig
import java.io.File

/**
 * "Copy text" on image clips (DESIGN §7.1): Tesseract (Tesseract4Android) with the bundled tessdata_fast Korean and
 * English models. The models are copied from the APK to app storage on first use; the image never leaves the device and
 * nothing is downloaded.
 */
object Ocr {
    private const val LANGUAGES = "kor+eng"
    private val models = listOf("kor.traineddata", "eng.traineddata")
    /** Longest image side handed to Tesseract; larger photos are downsampled. */
    private const val MAX_SIDE = 3000
    private val mutex = Mutex()

    /** The recognized text, "" when there is none, or null when the image could not be read. */
    suspend fun recognize(context: Context, image: File): String? = withContext(Dispatchers.Default) {
        mutex.withLock {
            val root = prepare(context) ?: return@withLock null
            val bitmap = decode(image) ?: return@withLock null
            val api = TessBaseAPI()
            try {
                if (!api.init(root.path, LANGUAGES)) return@withLock null
                api.setPageSegMode(TessBaseAPI.PageSegMode.PSM_AUTO)
                api.setImage(bitmap)
                api.getUTF8Text() ?: ""
            } catch (_: Throwable) {
                null
            } finally {
                api.recycle()
                bitmap.recycle()
            }
        }
    }

    /** Lines with text, trailing spaces removed: what "Copy text" puts on the clipboard. */
    fun lines(text: String): List<String> = text.lines().map { it.trimEnd() }.filter { it.isNotBlank() }

    /** filesDir/tesseract/tessdata: the models, copied once per app version. */
    private fun prepare(context: Context): File? = runCatching {
        val root = File(context.filesDir, "tesseract")
        val data = File(root, "tessdata").apply { mkdirs() }
        val marker = File(data, "version")
        val version = BuildConfig.VERSION_CODE.toString()
        if (marker.isFile && marker.readText() == version && models.all { File(data, it).isFile }) return@runCatching root
        for (name in models) {
            val part = File(data, "$name.part")
            context.assets.open("tessdata/$name").use { input -> part.outputStream().use { input.copyTo(it) } }
            check(part.renameTo(File(data, name))) { "cannot store $name" }
        }
        marker.writeText(version)
        root
    }.getOrNull()

    private fun decode(file: File): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / sample > MAX_SIDE) sample *= 2
        val options = BitmapFactory.Options().apply { inSampleSize = sample; inPreferredConfig = Bitmap.Config.ARGB_8888 }
        return BitmapFactory.decodeFile(file.path, options)
    }
}
