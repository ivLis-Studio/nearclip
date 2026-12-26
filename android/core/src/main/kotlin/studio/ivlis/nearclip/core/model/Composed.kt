package studio.ivlis.nearclip.core.model

import java.text.Normalizer

/** No language puts so many marks on one letter. */
private const val MAX_MARKS = 100

/**
 * So many letters of a long text are looked at in one go, out of an array. After the start Android can take seconds until it has got around to compiling a loop, and until then every call in
 * it costs a hundred times as much. With one for each letter, a search in a few megabytes would take as long as that.
 */
internal const val LETTERS_AT_ONCE = 4_096

/**
 * This text in NFC, which is the text itself most of the time. One with more marks in a row than any language has stays as it is: putting
 * them in order takes quadratic time, finding out whether they are as well, and any device can send such a text. Android takes its time for
 * the others too, so it only sees the parts of a long text that can need it.
 */
fun String.composed(): String {
    var i = firstNotPlain(this)
    if (i == length) return this
    var isComposed = true
    /** Where a part began that is not plain. The letter in front of it belongs to it, because a mark can change that one. */
    var part = -1
    var marks = 0
    while (i <= length) {
        if (i == length || isPlain(this[i])) {
            if (part >= 0) isComposed = isComposed && Normalizer.isNormalized(substring(part, i), Normalizer.Form.NFC)
            part = -1
            marks = 0
            i++
            continue
        }
        val c = codePointAt(i)
        if (part < 0) part = maxOf(i - 1, 0)
        marks = if (isMark(c)) marks + 1 else 0
        if (marks > MAX_MARKS) return this
        i += Character.charCount(c)
    }
    return if (isComposed) this else Normalizer.normalize(this, Normalizer.Form.NFC)
}

/** Where the first character is that is not plain, or the length. */
private fun firstNotPlain(text: String): Int {
    val letters = CharArray(minOf(LETTERS_AT_ONCE, text.length))
    var from = 0
    while (from < text.length) {
        val count = minOf(letters.size, text.length - from)
        text.toCharArray(letters, 0, from, from + count)
        for (k in 0 until count) if (!isPlain(letters[k])) return from + k
        from += count
    }
    return from
}

/** The same in NFC wherever it stands: Latin letters, Korean syllables, ideographs, kana and their punctuation, so nearly all of most texts. */
@Suppress("NOTHING_TO_INLINE")
private inline fun isPlain(c: Char): Boolean =
    c < '\u0300' || c in '\uAC00'..'\uD7A3' || c in '\u3400'..'\u9FFF' || c in '\u2010'..'\u2027' || c in '\u3000'..'\u3029' || c in '\u3030'..'\u3098' || c in '\u309B'..'\u30FF'

private fun isMark(c: Int): Boolean =
    Character.getType(c).toByte().let { it == Character.NON_SPACING_MARK || it == Character.COMBINING_SPACING_MARK || it == Character.ENCLOSING_MARK }
