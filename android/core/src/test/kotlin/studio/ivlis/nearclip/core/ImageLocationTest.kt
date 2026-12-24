package studio.ivlis.nearclip.core

import studio.ivlis.nearclip.core.crypto.Crypto
import studio.ivlis.nearclip.core.crypto.Hex
import studio.ivlis.nearclip.core.model.ImageLocation
import studio.ivlis.nearclip.core.proto.Wire
import studio.ivlis.nearclip.core.proto.arr
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.objects
import studio.ivlis.nearclip.core.proto.str
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.util.Base64
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertSame
import kotlin.test.assertTrue

/** Every case in spec/image-location-vectors.json (PROTOCOL §13.5; spec/image_location.py is the reference), and damaged files. */
class ImageLocationTest {
    class Vector(val name: String, val input: ByteArray, val output: ByteArray, val changed: Boolean, val sha: String)

    private fun copied(data: ByteArray) = ByteArrayOutputStream().also { ImageLocation.copy(data.inputStream(), it) }.toByteArray()

    @Test
    fun vectors() {
        assertTrue(cases.size >= 17)
        for (v in cases) {
            val got = ImageLocation.remove(v.input)
            assertContentEquals(v.output, got, v.name)
            assertEquals(v.sha, Hex.encode(Crypto.sha256(got)), v.name)
            if (v.changed) assertContentEquals(got, ImageLocation.remove(got), v.name) else assertSame(v.input, got, v.name)
            assertContentEquals(v.output, copied(v.input), "${v.name}, as a stream")
        }
    }

    /** What was found before the damage still goes. */
    @Test
    fun damagedFilesLoseTheLocationThatWasFound() {
        val jpeg = case("jpeg exif big endian")
        val picture = jpeg.input.size - TAIL
        val garbage = byteArrayOf(0, 1, 2, 3)
        fun with(d: ByteArray) = d.copyOf(picture) + garbage + d.copyOfRange(picture, d.size)
        assertContentEquals(with(jpeg.output), ImageLocation.remove(with(jpeg.input)))
        assertContentEquals(with(jpeg.output), copied(with(jpeg.input)))

        val png = case("png exif")
        val trailing = ByteArray(40) { 0x7F }
        assertContentEquals(png.output + trailing, ImageLocation.remove(png.input + trailing))
        assertContentEquals(png.output + trailing, copied(png.input + trailing))
    }

    @Test
    fun brokenImagesNeverThrow() {
        val random = Random(16)
        for (v in cases) repeat(3_000) {
            val data = v.input.copyOf()
            if (data.isEmpty()) return@repeat
            repeat(random.nextInt(1, 5)) { data[random.nextInt(data.size)] = random.nextInt(256).toByte() }
            val cut = if (random.nextInt(4) == 0) data.copyOf(random.nextInt(data.size + 1)) else data
            val once = ImageLocation.remove(cut)
            assertTrue(once.size <= cut.size)
            assertContentEquals(once, copied(cut))
        }
    }

    /** Only the start of a file that is no real JPEG is kept in memory, and what is behind it still arrives. */
    @Test
    fun largeFilesWithoutAPictureAreCopiedAsTheyAre() {
        // An empty segment, and then only bytes that belong to none.
        val start = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte(), 0, 2)
        val zeros = 300L * 1024 * 1024
        val input = object : InputStream() {
            var at = 0L
            override fun read(): Int = if (at >= start.size + zeros) -1 else (if (at < start.size) start[at.toInt()].toInt() and 0xFF else 0).also { at++ }
            override fun read(b: ByteArray, off: Int, len: Int): Int {
                if (at >= start.size + zeros) return -1
                if (at < start.size) { b[off] = read().toByte(); return 1 }
                val n = minOf(len.toLong(), start.size + zeros - at).toInt()
                b.fill(0, off, off + n)
                at += n
                return n
            }
        }
        var written = 0L
        ImageLocation.copy(input, object : OutputStream() {
            override fun write(b: Int) { written++ }
            override fun write(b: ByteArray, off: Int, len: Int) { written += len }
        })
        assertEquals(start.size + zeros, written)
    }

    companion object {
        /** The picture in the vectors' JPEGs: the start of scan and what follows. */
        private const val TAIL = 19

        val cases: List<Vector> by lazy {
            val path = System.getProperty("nearclip.imageLocationVectors") ?: "../../spec/image-location-vectors.json"
            assertNotNull(Wire.parseObject(File(path).readText()).arr("cases")).objects().map { o ->
                fun bytes(key: String) = Base64.getDecoder().decode(assertNotNull(o.str(key)))
                Vector(assertNotNull(o.str("name")), bytes("in"), bytes("out"), assertNotNull(o.bool("changed")), assertNotNull(o.str("sha256")))
            }
        }

        fun case(name: String) = cases.first { it.name == name }
    }
}
