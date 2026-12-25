package studio.ivlis.nearclip.core.model

/** The pictures of links as they are stored and sent (PROTOCOL §15.3): small JPEG files. */
object LinkPicture {
    /** What another device may send. Those that are made here are smaller. */
    const val MAX_BYTES = 100_000

    fun isValid(file: ByteArray): Boolean =
        file.size in 3..MAX_BYTES && file[0] == 0xFF.toByte() && file[1] == 0xD8.toByte() && file[2] == 0xFF.toByte()

    /** Width and height as the file says, or null when it does not. Nothing is decoded. */
    fun size(jpeg: ByteArray): Pair<Int, Int>? {
        fun u8(at: Int) = jpeg[at].toInt() and 0xFF
        fun u16(at: Int) = u8(at) shl 8 or u8(at + 1)
        var i = 2
        while (i + 8 < jpeg.size && u8(i) == 0xFF && u8(i + 1) != 0xDA) {
            // The header of the picture has one of 13 markers. The three between them are something else.
            if (u8(i + 1) in 0xC0..0xCF && u8(i + 1) !in listOf(0xC4, 0xC8, 0xCC)) return (u16(i + 7) to u16(i + 5)).takeIf { (w, h) -> w > 0 && h > 0 }
            i += 2 + u16(i + 2)
        }
        return null
    }
}
