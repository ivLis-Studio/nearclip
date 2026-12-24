package studio.ivlis.nearclip.core.model

import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.util.zip.CRC32

/**
 * Takes the place a photo was taken out of a JPEG or PNG (PROTOCOL §13.5): the EXIF GPS directory is emptied in place, XMP
 * that mentions GPS is dropped, and so is metadata that cannot be parsed. The picture data is copied as it is. Stray bytes are
 * skipped, as readers do, and a cut-off part ends the search; what was found before it still goes.
 * spec/image_location.py is the reference; spec/image-location-vectors.json holds the cases.
 */
object ImageLocation {
    private val JPEG = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte())
    private val PNG = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A)
    private val EXIF = ascii("Exif\u0000\u0000")
    private val XMP = ascii("http://ns.adobe.com/xap/1.0/\u0000")
    private val XMP_EXTENSION = ascii("http://ns.adobe.com/xmp/extension/\u0000")
    private val PNG_XMP = ascii("XML:com.adobe.xmp\u0000")
    private val PNG_PROFILES = listOf("exif", "APP1", "xmp").map { ascii("Raw profile type $it\u0000") }
    private val PNG_METADATA = setOf("eXIf", "iTXt", "tEXt", "zTXt")
    private val GPS = ascii("GPS")
    private val NOTHING = ByteArray(0)

    /** The EXIF tag that points to the GPS directory. */
    private const val GPS_DIRECTORY = 0x8825
    /** Bytes per value of the TIFF field types; index 0 is unused. */
    private val TYPE_SIZE = intArrayOf(1, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8)
    /** More is not read into memory when an image is copied as a stream. No camera writes that much. */
    private const val MAX_METADATA = 16 * 1024 * 1024
    /** Entries that all cover a large block would take minutes. No camera writes that. */
    private const val MAX_CLEARED = 1L shl 29

    private class Malformed : Exception()

    /** The bytes [from] until [to] become [with]. */
    private class Edit(val from: Int, val to: Int, val with: ByteArray)

    /** [data] without its location, or [data] itself when there is none (or it is neither a JPEG nor a PNG). */
    fun remove(data: ByteArray): ByteArray {
        val edits = when {
            data.hasAt(0, JPEG) -> jpeg(data)
            data.hasAt(0, PNG) -> png(data)
            else -> emptyList()
        }
        if (edits.isEmpty()) return data
        val out = ByteArray(data.size + edits.sumOf { it.with.size - (it.to - it.from) })
        var read = 0
        var written = 0
        for (e in edits) {
            data.copyInto(out, written, read, e.from)
            written += e.from - read
            e.with.copyInto(out, written)
            written += e.with.size
            read = e.to
        }
        data.copyInto(out, written, read)
        return out
    }

    /** The same for an image that is too large to hold in memory: copies [source] to [out] and buffers only its metadata. */
    fun copy(source: InputStream, out: OutputStream) {
        val input = source.buffered()
        val start = Head()
        start.read(input, PNG.size)
        val bytes = start.toByteArray()
        when {
            bytes.hasAt(0, JPEG) -> {
                readJpegHead(start, input)
                out.write(remove(start.toByteArray()))
            }
            bytes.hasAt(0, PNG) -> {
                out.write(bytes)
                copyPng(input, out)
            }
            else -> out.write(bytes)
        }
        input.copyTo(out)
    }

    /** The bytes read so far from a stream. */
    private class Head : ByteArrayOutputStream() {
        fun u8(at: Int): Int = buf[at].toInt() and 0xFF

        /** Reads until [size] bytes are here; false when the stream ends before. */
        fun read(input: InputStream, size: Int): Boolean = copyExactly(input, (size - count).toLong(), this)
    }

    // ---- JPEG: segments of marker, length and body, up to the one that starts the picture ----

    private fun jpeg(d: ByteArray): List<Edit> {
        val edits = ArrayList<Edit>()
        var i = 2
        while (i + 4 <= d.size) {
            val next = nextSegment(i) { d.u8(it) } ?: break
            if (next > d.size) break
            if (next - i > 4 && d.u8(i + 1) == 0xE1) app1(d, i, next)?.let(edits::add)
            i = next
        }
        return edits
    }

    /** Where the segment after the one at [i] starts; null at the picture or when the file ends there. */
    private fun nextSegment(i: Int, u8: (Int) -> Int): Int? {
        val marker = u8(i + 1)
        val size = (u8(i + 2) shl 8) or u8(i + 3)
        return when {
            u8(i) != 0xFF -> i + 1 // a stray byte
            marker == 0xDA || marker == 0xD9 -> null
            marker == 0xFF -> i + 1 // a fill byte
            marker == 0x01 || marker in 0xD0..0xD7 -> i + 2 // no length, no body
            size < 2 -> null
            else -> i + 2 + size
        }
    }

    /** EXIF or XMP between [start] and [end]. */
    private fun app1(d: ByteArray, start: Int, end: Int): Edit? {
        val body = start + 4
        if (d.hasAt(body, EXIF, end)) {
            val tiff = body + EXIF.size
            return try {
                clearGps(d.copyOfRange(tiff, end))?.let { Edit(tiff, end, it) }
            } catch (_: Malformed) {
                Edit(start, end, NOTHING)
            }
        }
        val xmp = d.hasAt(body, XMP, end) || d.hasAt(body, XMP_EXTENSION, end)
        return if (xmp && d.contains(GPS, body, end)) Edit(start, end, NOTHING) else null
    }

    /** Reads as far as [jpeg] would look, but not all of a large file that only starts like a JPEG. */
    private fun readJpegHead(head: Head, input: InputStream) {
        var i = 2
        while (i < MAX_METADATA && head.read(input, i + 4)) {
            i = nextSegment(i, head::u8) ?: return
            if (!head.read(input, i)) return
        }
    }

    // ---- PNG: chunks of length, kind, body and checksum ----

    private fun png(d: ByteArray): List<Edit> {
        val edits = ArrayList<Edit>()
        var i = PNG.size
        while (i + 12 <= d.size) {
            val size = d.u32(i)
            if (i + 12 + size > d.size) break
            val end = i + 12 + size.toInt()
            val kind = String(d, i + 4, 4, Charsets.ISO_8859_1)
            if (kind in PNG_METADATA) chunk(kind, d.copyOfRange(i + 8, end - 4))?.let { edits.add(Edit(i, end, it)) }
            i = end
        }
        return edits
    }

    private fun copyPng(input: InputStream, out: OutputStream) {
        while (true) {
            val head = Head()
            if (!head.read(input, 8)) return head.writeTo(out)
            val bytes = head.toByteArray()
            val size = bytes.u32(0)
            val kind = String(bytes, 4, 4, Charsets.ISO_8859_1)
            if (kind !in PNG_METADATA || size > MAX_METADATA) {
                head.writeTo(out)
                if (!copyExactly(input, size + 4, out)) return
                continue
            }
            val complete = head.read(input, 12 + size.toInt())
            val changed = if (complete) chunk(kind, head.toByteArray().copyOfRange(8, 8 + size.toInt())) else null
            if (changed != null) out.write(changed) else head.writeTo(out)
        }
    }

    /** The chunk to write instead, empty to drop it, or null when it stays. */
    private fun chunk(kind: String, body: ByteArray): ByteArray? {
        if (kind == "eXIf") {
            val tiff = try { clearGps(body) ?: return null } catch (_: Malformed) { return NOTHING }
            val out = ByteArray(12 + tiff.size)
            out.putU32(0, tiff.size.toLong())
            ascii(kind).copyInto(out, 4)
            tiff.copyInto(out, 8)
            out.putU32(8 + tiff.size, CRC32().apply { update(out, 4, 4 + tiff.size) }.value)
            return out
        }
        // The byte after the keyword says that the packet is compressed: it cannot be searched, so it goes as well.
        val xmp = kind == "iTXt" && body.hasAt(0, PNG_XMP) && (body.contains(GPS, 0, body.size) || body.getOrNull(PNG_XMP.size)?.toInt() == 1)
        return if (xmp || PNG_PROFILES.any { body.hasAt(0, it) }) NOTHING else null
    }

    // ---- EXIF ----

    /** Empties the GPS directory of the TIFF block [b] and zeroes the coordinates, in place. Null when there is none. */
    private fun clearGps(b: ByteArray): ByteArray? {
        val little = b.hasAt(0, ascii("II"))
        if (b.size < 8 || !little && !b.hasAt(0, ascii("MM"))) throw Malformed()

        // Offsets are unsigned 32-bit numbers from the file, so they stay Long until they are known to be inside.
        fun u16(at: Long): Int {
            if (at + 2 > b.size) throw Malformed()
            val first = b.u8(at.toInt())
            val second = b.u8(at.toInt() + 1)
            return if (little) first or (second shl 8) else (first shl 8) or second
        }
        fun u32(at: Long): Long {
            val first = u16(at).toLong()
            val second = u16(at + 2).toLong()
            return if (little) first or (second shl 16) else (first shl 16) or second
        }

        if (u16(2) != 42) throw Malformed()
        val main = u32(4)
        var gps = -1L
        for (i in 0 until u16(main)) {
            val entry = main + 2 + 12L * i
            val value = u32(entry + 8)
            if (u16(entry) == GPS_DIRECTORY) {
                gps = value
                break
            }
        }
        if (gps < 0) return null
        val count = u16(gps)
        val end = gps + 2 + 12L * count
        if (end > b.size) throw Malformed()
        if (count == 0) return null
        var cleared = 0L
        for (i in 0 until count) {
            val entry = gps + 2 + 12L * i
            val size = (TYPE_SIZE.getOrNull(u16(entry + 2)) ?: 1) * u32(entry + 4)
            if (size <= 4) continue // the value is in the entry itself
            val at = u32(entry + 8)
            cleared += size
            if (at + size > b.size || cleared > MAX_CLEARED) throw Malformed()
            b.fill(0, at.toInt(), (at + size).toInt())
        }
        b.fill(0, gps.toInt(), end.toInt())
        return b
    }

    // ---- bytes ----

    private fun ascii(text: String): ByteArray = text.toByteArray(Charsets.ISO_8859_1)

    private fun ByteArray.u8(at: Int): Int = this[at].toInt() and 0xFF

    private fun ByteArray.u32(at: Int): Long = (0..3).fold(0L) { value, i -> (value shl 8) or u8(at + i).toLong() }

    private fun ByteArray.putU32(at: Int, value: Long) {
        for (i in 0..3) this[at + i] = (value ushr (24 - 8 * i)).toByte()
    }

    private fun ByteArray.hasAt(at: Int, bytes: ByteArray, end: Int = size): Boolean {
        if (at + bytes.size > end) return false
        for (i in bytes.indices) if (this[at + i] != bytes[i]) return false
        return true
    }

    private fun ByteArray.contains(bytes: ByteArray, from: Int, end: Int): Boolean {
        for (at in from..end - bytes.size) if (hasAt(at, bytes, end)) return true
        return false
    }

    /** False when [input] ends before [size] bytes. */
    private fun copyExactly(input: InputStream, size: Long, out: OutputStream): Boolean {
        var left = size
        if (left <= 0) return true
        val buffer = ByteArray(minOf(left, 64L * 1024).toInt())
        while (left > 0) {
            val n = input.read(buffer, 0, minOf(left, buffer.size.toLong()).toInt())
            if (n < 0) return false
            out.write(buffer, 0, n)
            left -= n
        }
        return true
    }
}
