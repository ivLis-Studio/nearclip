package studio.ivlis.nearclip.core.model

import studio.ivlis.nearclip.core.crypto.utf8Size
import java.lang.ref.WeakReference

/**
 * The text of a clip. A history can hold a hundred megabytes of them, which is more than some phones give to an app. So a long one stays in a file, and what is in
 * memory is how it begins (PROTOCOL §7, DESIGN §11.2).
 */
class ClipText private constructor(
    /** All of it, or what a list shows of a long one: the first letters. */
    val start: String,
    /** Longer than [LONG]. Such a text is no link (§14.4), and says too much to be anything else than a text (§16.5). */
    val isLong: Boolean,
    private val knownBytes: Int,
    private val knownKey: String?,
    private val held: String?,
    private val read: () -> String?,
) {
    @Volatile private var last = WeakReference(held)

    /** All of it. That of a long one comes from its file, and is null when this is gone, because the clip was deleted meanwhile. */
    val whole: String? get() = held ?: last.get() ?: read()?.also { last = WeakReference(it) }

    /** Its size in UTF-8. */
    val bytes: Int get() = if (isLong) knownBytes else start.utf8Size()

    /** See [ContentKey]. */
    val key: String get() = knownKey ?: ContentKey.text(whole.orEmpty())

    /** The same without holding a long one: from now on [read] gets it from its file. */
    fun inFile(read: () -> String?): ClipText = if (!isLong || held == null) this else ClipText(start, true, knownBytes, key, null, read).also { it.last = WeakReference(held) }

    override fun equals(other: Any?): Boolean =
        other is ClipText && other.isLong == isLong && other.start == start && (!isLong || other.knownBytes == knownBytes && other.key == key)

    override fun hashCode(): Int = start.hashCode()

    companion object {
        /** In bytes. */
        private const val LONG = 2 * 1024
        /** In UTF-16 units. More than any list shows. */
        private const val START = 600

        operator fun invoke(text: String): ClipText {
            val bytes = if (text.length > LONG / 3) text.utf8Size() else 0
            return if (bytes <= LONG || GroupRules.isLink(text)) ClipText(text, false, 0, null, text) { text } else ClipText(startOf(text), true, bytes, null, text) { text }
        }

        /** A long one that is in its file. */
        fun inFile(start: String, bytes: Int, key: String, read: () -> String?) = ClipText(start, true, bytes, key, null, read)

        private fun startOf(text: String): String {
            val from = text.indexOfFirst { !it.isWhitespace() }.coerceAtLeast(0)
            val to = minOf(from + START, text.length)
            return text.substring(from, if (to < text.length && text[to - 1].isHighSurrogate()) to - 1 else to)
        }
    }
}
