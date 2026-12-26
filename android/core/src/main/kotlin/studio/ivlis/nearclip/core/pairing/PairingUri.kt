package studio.ivlis.nearclip.core.pairing

import studio.ivlis.nearclip.core.crypto.B64u
import studio.ivlis.nearclip.core.proto.normalizeId
import java.io.ByteArrayOutputStream

/**
 * nearclip://pair?v=1&id=…&nm=…&pf=…&h=ip1,ip2&p=…&s=… (PROTOCOL §5.1), or the address of a page with the same values behind the #, which a phone without
 * Nearclip can open (§16.9). spec/devices.py is the reference; spec/devices.json has the vectors.
 */
data class PairingUri(
    val inviterId: String,
    val name: String,
    val platform: String,
    val hosts: List<String>,
    val port: Int,
    val ticket: ByteArray,
) {
    fun build(): String = buildString {
        append("nearclip://pair?v=1")
        append("&id=").append(encode(inviterId))
        append("&nm=").append(encode(name))
        append("&pf=").append(encode(platform))
        append("&h=").append(hosts.joinToString(",") { encode(it) })
        append("&p=").append(port)
        append("&s=").append(B64u.encode(ticket))
    }

    /** What the QR code holds. */
    fun link(): String = link(build())

    override fun equals(other: Any?): Boolean = other is PairingUri && other.inviterId == inviterId &&
        other.name == name && other.platform == platform && other.hosts == hosts && other.port == port &&
        other.ticket.contentEquals(ticket)

    override fun hashCode(): Int = inviterId.hashCode() * 31 + ticket.contentHashCode()

    companion object {
        private const val PAGE = "https://ivlis-studio.github.io/nearclip/pair/"
        private val STARTS = listOf("nearclip://pair?", "nearclip://pair/?", "$PAGE#", PAGE.dropLast(1) + "#")
        private val FIELDS = setOf("v", "id", "nm", "pf", "h", "p", "s")

        /** The address of the page for a nearclip://pair address. */
        fun link(uri: String): String = PAGE + "#" + uri.substringAfter('?')

        /** The values in what was scanned or opened, in either form, or null when it is no pairing link. */
        fun fields(text: String): Map<String, String>? {
            val t = text.trim(' ', '\t', '\r', '\n')
            val start = STARTS.firstOrNull { t.take(it.length).lowercase() == it } ?: return null
            return t.drop(start.length).split('&').map { it.substringBefore('=') to it.substringAfter('=', "") }
                .filter { (name, _) -> name in FIELDS }.associate { (name, value) -> name to decode(value) }
        }

        /** Null when it is no pairing link, or not a valid one of version 1. */
        fun parse(text: String): PairingUri? {
            val values = fields(text) ?: return null
            if (values["v"] != "1") return null
            val id = normalizeId(values["id"]) ?: return null
            val port = values["p"]?.toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
            val ticket = B64u.decodeOrNull(values["s"]) ?: return null
            if (ticket.size != 16) return null
            val hosts = values["h"].orEmpty().split(',').map { it.trim() }.filter { it.isNotEmpty() }
            return PairingUri(id, values["nm"] ?: "", values["pf"] ?: "", hosts, port, ticket)
        }

        private const val UNRESERVED = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~"

        /** RFC 3986 percent-encoding of everything outside the unreserved set (space becomes %20). */
        fun encode(value: String): String {
            val out = StringBuilder()
            for (b in value.toByteArray(Charsets.UTF_8)) {
                val c = (b.toInt() and 0xFF).toChar()
                if (b >= 0 && UNRESERVED.indexOf(c) >= 0) out.append(c)
                else out.append('%').append("0123456789ABCDEF"[(b.toInt() shr 4) and 0xF]).append("0123456789ABCDEF"[b.toInt() and 0xF])
            }
            return out.toString()
        }

        /** Percent-decoding. A + is one, and what is no code stays as it is. */
        private fun decode(value: String): String {
            val out = ByteArrayOutputStream()
            var i = 0
            val bytes = value.toByteArray(Charsets.UTF_8)
            while (i < bytes.size) {
                val hi = if (bytes[i] == '%'.code.toByte() && i + 2 < bytes.size) hex(bytes[i + 1]) else -1
                val lo = if (hi >= 0) hex(bytes[i + 2]) else -1
                if (lo >= 0) {
                    out.write((hi shl 4) or lo)
                    i += 3
                } else {
                    out.write(bytes[i].toInt())
                    i++
                }
            }
            return String(out.toByteArray(), Charsets.UTF_8)
        }

        private fun hex(b: Byte): Int = if (b < 0) -1 else Character.digit(b.toInt().toChar(), 16)
    }
}
