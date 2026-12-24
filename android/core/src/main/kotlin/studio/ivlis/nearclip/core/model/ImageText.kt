package studio.ivlis.nearclip.core.model

/** The recognized text of an image clip as it is stored and sent (PROTOCOL §13.4). */
object ImageText {
    const val MAX_BYTES = 8192

    /**
     * Line ends as \n, at most [MAX_BYTES] of UTF-8 cut at a character boundary, and nothing at all when it is sensitive (§12.6;
     * no pattern spans lines, so the check of the whole text covers each of them). "" means that the image was read and has no
     * usable text.
     */
    fun normalize(text: String): String {
        val cut = truncated(text.replace("\r\n", "\n").replace('\r', '\n'))
        return if (SensitiveText.detect(cut) != null) "" else cut
    }

    fun fits(text: String): Boolean = text.length <= MAX_BYTES && text.toByteArray(Charsets.UTF_8).size <= MAX_BYTES

    private fun truncated(text: String): String {
        if (fits(text)) return text
        var bytes = 0
        var end = 0
        while (end < text.length) {
            val c = text.codePointAt(end)
            bytes += when {
                c < 0x80 -> 1
                c < 0x800 -> 2
                c < 0x10000 -> 3
                else -> 4
            }
            if (bytes > MAX_BYTES) break
            end += Character.charCount(c)
        }
        return text.substring(0, end)
    }
}
