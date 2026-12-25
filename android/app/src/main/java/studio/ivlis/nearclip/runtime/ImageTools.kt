package studio.ivlis.nearclip.runtime

import android.content.ContentValues
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.Paint
import android.graphics.Rect
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.util.LruCache
import androidx.core.graphics.createBitmap
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer
import kotlin.math.roundToInt

object ImageTools {
    const val MAX_IMAGE = 32 * 1024 * 1024
    private const val MAX_READ = 96 * 1024 * 1024

    class Prepared(val bytes: ByteArray, val mime: String, val width: Int, val height: Int)

    /** Reads an image and returns PNG/JPEG bytes (PROTOCOL §7: PNG, or JPEG q90 when the PNG exceeds 32 MiB). */
    fun prepare(context: Context, uri: Uri): Prepared? {
        val bytes = try {
            context.contentResolver.openInputStream(uri)?.use { readLimited(it) }
        } catch (_: Exception) {
            null
        } ?: return null
        return prepare(bytes)
    }

    fun prepare(bytes: ByteArray): Prepared? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        val sniffed = sniff(bytes)
        if (sniffed != null) return Prepared(bytes, sniffed, bounds.outWidth, bounds.outHeight)
        val bmp = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
        var out = compress(bmp, Bitmap.CompressFormat.PNG, 100)
        var mime = "image/png"
        if (out.size > MAX_IMAGE) {
            out = compress(bmp, Bitmap.CompressFormat.JPEG, 90)
            mime = "image/jpeg"
        }
        return Prepared(out, mime, bmp.width, bmp.height)
    }

    private fun compress(bmp: Bitmap, format: Bitmap.CompressFormat, quality: Int): ByteArray =
        ByteArrayOutputStream().also { bmp.compress(format, quality, it) }.toByteArray()

    private fun readLimited(input: InputStream): ByteArray? {
        val out = ByteArrayOutputStream()
        val buf = ByteArray(256 * 1024)
        while (true) {
            val n = input.read(buf)
            if (n < 0) break
            out.write(buf, 0, n)
            if (out.size() > MAX_READ) return null
        }
        return out.toByteArray()
    }

    fun sniff(b: ByteArray): String? = when {
        b.size >= 8 && b[0] == 0x89.toByte() && b[1] == 'P'.code.toByte() && b[2] == 'N'.code.toByte() && b[3] == 'G'.code.toByte() -> "image/png"
        b.size >= 3 && b[0] == 0xFF.toByte() && b[1] == 0xD8.toByte() && b[2] == 0xFF.toByte() -> "image/jpeg"
        else -> null
    }

    private val cache = object : LruCache<String, Bitmap>(24 * 1024 * 1024) {
        override fun sizeOf(key: String, value: Bitmap) = value.byteCount
    }

    /** For the small pictures of the history. However many rows fly past, no more than two images are in memory at a time. */
    val decoding: CoroutineDispatcher = Dispatchers.IO.limitedParallelism(2)

    /** Pixel size of an image file without decoding it, as it is seen. */
    fun bounds(file: File): Pair<Int, Int>? {
        if (!file.isFile) return null
        val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, o)
        if (o.outWidth <= 0 || o.outHeight <= 0) return null
        return if (PhotoOrientation.swapsSides(orientation(file))) o.outHeight to o.outWidth else o.outWidth to o.outHeight
    }

    /** How the photo in [file] has to be turned. */
    fun orientation(file: File): Int = try {
        val head = ByteArray(PhotoOrientation.HEAD_BYTES)
        PhotoOrientation.of(head.copyOf(file.inputStream().use { it.read(head) }.coerceAtLeast(0)))
    } catch (_: IOException) {
        PhotoOrientation.UPRIGHT
    }

    /** A picture as it was decoded, turned the way it is seen. */
    fun upright(bitmap: Bitmap, orientation: Int): Bitmap =
        if (orientation == PhotoOrientation.UPRIGHT) bitmap
        else Bitmap.createBitmap(bitmap, 0, 0, bitmap.width, bitmap.height, PhotoOrientation.matrix(orientation, bitmap.width, bitmap.height), true)

    /** The picture as it is seen, halved until neither side is longer than [maxSide]; null when it cannot be read. */
    fun decode(file: File, maxSide: Int, config: Bitmap.Config = Bitmap.Config.ARGB_8888): Bitmap? {
        val (width, height) = bounds(file) ?: return null
        var sample = 1
        while (maxOf(width, height) / sample > maxSide) sample *= 2
        val options = BitmapFactory.Options().apply { inSampleSize = sample; inPreferredConfig = config }
        return BitmapFactory.decodeFile(file.path, options)?.let { upright(it, orientation(file)) }
    }

    /**
     * A small one of an image in the history, with at least [px] pixels on its longer side when it has them (cached under its [id]). [read] gets its bytes, so that
     * no copy of them comes on the disk for each of a thousand images.
     */
    fun thumbnail(id: String, px: Int, read: () -> ByteArray?): Bitmap? {
        val key = "$id@$px"
        cache.get(key)?.let { return it }
        val bytes = read() ?: return null
        val (width, height) = sizeOf(bytes)
        if (width <= 0) return null
        val options = BitmapFactory.Options().apply { inSampleSize = sampleFor(width, height, px) }
        return BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)?.let { upright(it, PhotoOrientation.of(bytes)) }?.also { cache.put(key, it) }
    }

    /** The one that is there already, for the first frame. */
    fun knownThumbnail(id: String, px: Int): Bitmap? = cache.get("$id@$px")

    /** Pixel size of an image without decoding it, as it is seen. */
    fun bounds(bytes: ByteArray): Pair<Int, Int>? {
        val (width, height) = sizeOf(bytes)
        return if (width <= 0 || height <= 0) null else if (PhotoOrientation.swapsSides(PhotoOrientation.of(bytes))) height to width else width to height
    }

    // ---- pictures of links (PROTOCOL §15.3) ----

    private const val LINK_PICTURE_SIDE = 640
    private const val LINK_PICTURE_BYTES = 80_000
    private const val MIN_SIDE = 64
    /** What the header may say of a picture from the web, and of one that another device made small. A little file can claim any size. */
    private const val MAX_WEB_PIXELS = 50_000_000L
    private const val MAX_LINK_PIXELS = 4_000_000L

    /**
     * What is kept of the picture a page has for previews: a new small JPEG on white, without metadata, and of a moving picture the first
     * frame. Null when it is no picture, cut off, tiny or huge.
     */
    fun reducedForLink(file: ByteArray): ByteArray? {
        val picture = runCatching { decodeFromWeb(file) }.getOrNull() ?: return null
        var side = LINK_PICTURE_SIDE
        while (true) {
            val scale = minOf(1f, side.toFloat() / maxOf(picture.width, picture.height))
            val area = Rect(0, 0, (picture.width * scale).roundToInt().coerceAtLeast(1), (picture.height * scale).roundToInt().coerceAtLeast(1))
            val small = createBitmap(area.width(), area.height()).apply { eraseColor(Color.WHITE) }
            Canvas(small).drawBitmap(picture, null, area, Paint(Paint.FILTER_BITMAP_FLAG))
            for (quality in 85 downTo 45 step 10) compress(small, Bitmap.CompressFormat.JPEG, quality).let { if (it.size <= LINK_PICTURE_BYTES) return it }
            side = side * 3 / 4
        }
    }

    private fun decodeFromWeb(file: ByteArray): Bitmap? {
        val (width, height) = sizeOf(file)
        if (minOf(width, height) < MIN_SIDE || width.toLong() * height > MAX_WEB_PIXELS) return null
        val sample = sampleFor(width, height, LINK_PICTURE_SIDE)
        if (Build.VERSION.SDK_INT >= 28) {
            // Stands a photo upright by itself, and refuses a picture that is cut off.
            return ImageDecoder.decodeBitmap(ImageDecoder.createSource(ByteBuffer.wrap(file))) { decoder, _, _ ->
                decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                decoder.setTargetSampleSize(sample)
            }
        }
        return BitmapFactory.decodeByteArray(file, 0, file.size, BitmapFactory.Options().apply { inSampleSize = sample })?.let { upright(it, PhotoOrientation.of(file)) }
    }

    /** The picture of a link with at least [px] pixels on its longer side when it has them (cached under its [sha]); null when it cannot be read. */
    fun linkPicture(sha: String, px: Int, read: () -> ByteArray?): Bitmap? {
        val key = "$sha@$px"
        cache.get(key)?.let { return it }
        val file = read() ?: return null
        val (width, height) = sizeOf(file)
        if (width <= 0 || height <= 0 || width.toLong() * height > MAX_LINK_PIXELS) return null
        val options = BitmapFactory.Options().apply { inSampleSize = sampleFor(width, height, px) }
        return BitmapFactory.decodeByteArray(file, 0, file.size, options)?.also { cache.put(key, it) }
    }

    /** The one that is shown already, for the first frame. */
    fun knownLinkPicture(sha: String, px: Int): Bitmap? = cache.get("$sha@$px")

    /** What the header says, without decoding; -1 when it is no picture. */
    private fun sizeOf(file: ByteArray): Pair<Int, Int> =
        BitmapFactory.Options().apply { inJustDecodeBounds = true }.let { BitmapFactory.decodeByteArray(file, 0, file.size, it); it.outWidth to it.outHeight }

    /** The largest power of two that leaves [px] pixels on the longer side. */
    private fun sampleFor(width: Int, height: Int, px: Int): Int = Integer.highestOneBit((maxOf(width, height) / px).coerceAtLeast(1))

    /** Saves an image clip to Pictures/Nearclip. Needs WRITE_EXTERNAL_STORAGE below Android 10. */
    fun saveToGallery(context: Context, file: File, mime: String, displayName: String): Boolean {
        return try {
            if (Build.VERSION.SDK_INT >= 29) {
                val values = ContentValues().apply {
                    put(MediaStore.Images.Media.DISPLAY_NAME, displayName)
                    put(MediaStore.Images.Media.MIME_TYPE, mime)
                    put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/Nearclip")
                    put(MediaStore.Images.Media.IS_PENDING, 1)
                }
                val resolver = context.contentResolver
                val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: return false
                resolver.openOutputStream(uri)?.use { out -> file.inputStream().use { it.copyTo(out) } } ?: return false
                values.clear()
                values.put(MediaStore.Images.Media.IS_PENDING, 0)
                resolver.update(uri, values, null, null)
                true
            } else {
                @Suppress("DEPRECATION")
                val dir = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES), "Nearclip")
                dir.mkdirs()
                val target = File(dir, displayName)
                file.inputStream().use { input -> FileOutputStream(target).use { input.copyTo(it) } }
                @Suppress("DEPRECATION")
                context.sendBroadcast(android.content.Intent(android.content.Intent.ACTION_MEDIA_SCANNER_SCAN_FILE, Uri.fromFile(target)))
                true
            }
        } catch (_: Exception) {
            false
        }
    }
}
