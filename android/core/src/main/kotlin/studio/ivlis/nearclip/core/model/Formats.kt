package studio.ivlis.nearclip.core.model

import kotlinx.serialization.json.JsonObject
import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.crypto.utf8Size
import studio.ivlis.nearclip.core.proto.bool
import studio.ivlis.nearclip.core.proto.str

/**
 * A text as HTML and as b64u RTF (PROTOCOL §12.5), null for what it does not have. They can be a hundred times as long as the text, so they are kept
 * in files and only read when the text is sent or copied.
 */
data class Formats(val html: String? = null, val rtf: String? = null) {
    val isEmpty: Boolean get() = html == null && rtf == null

    companion object {
        /** The limits of html (UTF-8) and rtf (decoded). */
        const val MAX_BYTES = 2 * 1024 * 1024
        val NONE = Formats()

        /** Without what is malformed or too long. */
        fun valid(html: String?, rtf: String?) = Formats(validHtml(html), validRtf(rtf))

        /** The ones in the "clip" object of a message. Codes never carry any. */
        fun fromWire(obj: JsonObject): Formats =
            if (obj.str("kind") != ClipKind.TEXT || obj.bool("otp") == true) NONE else valid(obj.str("html"), obj.str("rtf"))

        private fun validHtml(html: String?): String? = html?.takeIf { it.isNotEmpty() && it.length <= MAX_BYTES && it.utf8Size() <= MAX_BYTES }

        /** As canonical b64u. */
        private fun validRtf(rtf: String?): String? {
            val bytes = B64u.decodeOrNull(rtf?.takeIf { it.length <= MAX_BYTES / 3 * 4 + 8 }) ?: return null
            return if (bytes.isEmpty() || bytes.size > MAX_BYTES) null else B64u.encode(bytes)
        }
    }
}
