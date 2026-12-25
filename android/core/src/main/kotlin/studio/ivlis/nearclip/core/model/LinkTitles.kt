package studio.ivlis.nearclip.core.model

import studio.ivlis.nearclip.core.model.TextTools.WS
import java.net.IDN
import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.Charset

/**
 * Which links a device opens by itself, the title and the picture that the page has for previews, and how an address shows (PROTOCOL §14.4,
 * §15.3, §15.4).
 * spec/link_titles.py is the reference; spec/link-titles.json holds the cases every implementation must pass.
 */
object LinkTitles {
    /** Not more of a page is looked at. Some have most of a megabyte in front of their title. */
    const val MAX_PAGE_BYTES = 2_097_152
    private const val MAX_URL_BYTES = 2048
    private const val MAX_PICTURE_URL_BYTES = 4096

    // ---- which links ----

    /** Names that only exist inside a network. */
    private val PRIVATE = setOf("local", "localhost", "localdomain", "internal", "intranet", "lan", "home", "corp", "private", "test", "invalid", "onion", "arpa")
    /** Words of links that do something when they are opened, or that open only once. */
    private val ONCE = ("accept activate activation approve auth callback cancel checkout confirm confirmation decline delete download invite " +
        "invitation login logout magic magiclink oauth optout otp passcode passwd password pay payment recover recovery reject remove reset " +
        "rsvp saml secret session sessions signature signin signout sso subscribe ticket token tokens unsubscribe verification verify").split(' ').toSet()
    /** Names of query values that carry a secret, when the value looks like one. */
    private val SECRET = "apikey code credential hash hmac jwt key pwd sid sig state".split(' ').toSet()
    private val NO_WORD = Regex("[^a-z]+")
    private val NO_NAME = Regex("[^A-Za-z0-9]+")
    private val ID = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")

    /** The address a device opens for a copied link, without tracking parameters (§13.7), or null when it leaves the link alone. */
    fun addressToRead(text: String): String? {
        val url = text.trim(' ', '\t', '\r', '\n')
        return (TextTools.cleanLink(url) ?: url).takeIf(::isReadable)
    }

    /**
     * Whether a device may open this address by itself: https on the usual port of a public name, and nothing in it looks as if it
     * worked only once. Also what every redirect has to pass.
     */
    fun isReadable(url: String): Boolean {
        if (url.length > MAX_URL_BYTES || url.toByteArray(Charsets.UTF_8).size > MAX_URL_BYTES || url.any(GroupRules::endsLink)) return false
        val scheme = url.substringBefore("://", "")
        if (!scheme.all(::isLetter) || scheme.lowercase() != "https") return false
        val address = url.drop(scheme.length + 3).substringBefore('#')
        val authority = address.takeWhile { it != '/' && it != '?' }
        val path = address.drop(authority.length).substringBefore('?')
        val query = address.substringAfter('?', "")
        return isPublic(authority) && !worksOnce(path, query)
    }

    /**
     * Whether this is a host that anybody can look up, with the usual port or none. Android asks for it in ASCII, and what that is can be an
     * address in this network: a full-width digit becomes a digit, an ideographic full stop a dot, and a soft hyphen nothing. So the name
     * is looked at in both forms.
     */
    private fun isPublic(authority: String): Boolean {
        val host = authority.lowercase().removeSuffix(":443").removeSuffix(".")
        val asked = try { IDN.toASCII(host, IDN.ALLOW_UNASSIGNED) } catch (_: IllegalArgumentException) { return false }
        return isPublicName(host) && isPublicName(asked.lowercase().removeSuffix("."))
    }

    private fun isPublicName(host: String): Boolean {
        if (host.any { it in "@:[]%\\" || it <= ' ' }) return false
        val labels = host.split('.')
        val last = labels.last()
        return labels.size >= 2 && labels.none { it.isEmpty() } && last !in PRIVATE && labels.takeLast(2) != listOf("ts", "net") &&
            !last.all { it in '0'..'9' } && !last.startsWith("0x")
    }

    private fun worksOnce(path: String, query: String): Boolean {
        val rest = "$path?$query"
        if (rest.lowercase().split(NO_WORD).any { it in ONCE }) return true
        val secret = query.split('&').any { pair ->
            val value = pair.substringAfter('=', "")
            pair.substringBefore('=').lowercase() in SECRET && value.codePointCount(0, value.length) >= 8 && isMixed(value)
        }
        // A long run of letters and digits is a key rather than a name. Words of a title are separated.
        return secret || rest.split(NO_NAME).any { it.length >= 20 && isMixed(it) } || ID.containsMatchIn(rest)
    }

    private fun isLetter(c: Char) = c in 'a'..'z' || c in 'A'..'Z'

    private fun isMixed(s: String) = s.any(::isLetter) && s.any { it in '0'..'9' }

    /** Whether [title] says more than [link] or its host, with or without the scheme, "www." and a slash at the end (§14.4). */
    fun isUseful(title: String, link: String): Boolean {
        fun bare(text: String) = text.trim().lowercase().removePrefix("https://").removePrefix("http://").removePrefix("www.").removeSuffix("/")
        val said = bare(title)
        val address = bare(link)
        return said.isNotEmpty() && said != address && said != address.takeWhile { it !in "/?#:" }
    }

    // ---- an address to look at ----

    /**
     * An [address] with its letters of other languages in place of their codes: "/wiki/%EB%8C%80…" is "/wiki/대…". What is no UTF-8, or has
     * something in it that cannot be seen, stays as it is, and so does everything that means something in an address.
     */
    fun legible(address: String): String {
        val out = StringBuilder(address.length)
        var i = 0
        while (i < address.length) {
            var end = i
            while (isCode(address, end)) end += 3
            if (end == i) {
                out.append(address[i++])
                continue
            }
            val codes = address.substring(i, end)
            out.append(letters(codes) ?: codes)
            i = end
        }
        return out.toString()
    }

    /** Whether a byte from 0x80 on is written at [i]. Everything below that is ASCII, where the code can be needed. */
    private fun isCode(t: String, i: Int) = i + 2 < t.length && t[i] == '%' && t[i + 1] in "89ABCDEFabcdef" && t[i + 2] in "0123456789ABCDEFabcdef"

    private fun letters(codes: String): String? {
        val bytes = ByteArray(codes.length / 3) { codes.substring(3 * it + 1, 3 * it + 3).toInt(16).toByte() }
        // Unlike a String made of them, a decoder says when they do not fit.
        val letters = try { Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(bytes)).toString() } catch (_: CharacterCodingException) { return null }
        return letters.takeIf { it.codePoints().noneMatch(::isUnseen) }
    }

    /** The categories C and Z: spaces, marks that show nothing or reorder a text, and what no font has to know. */
    private fun isUnseen(c: Int): Boolean = when (Character.getType(c).toByte()) {
        Character.CONTROL, Character.FORMAT, Character.SURROGATE, Character.PRIVATE_USE, Character.UNASSIGNED,
        Character.SPACE_SEPARATOR, Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR -> true
        else -> false
    }

    // ---- what a page says about itself ----

    /** With the characters of Hong Kong, as browsers read pages in Big5. */
    private val BIG5 = if (Charset.isSupported("Big5-HKSCS")) "Big5-HKSCS" else "Big5"
    private val CHARSETS: Map<String, String> = mapOf(
        "UTF-8" to "utf-8 utf8 unicode-1-1-utf-8", "UTF-16LE" to "utf-16 utf-16le", "UTF-16BE" to "utf-16be",
        "windows-949" to "euc-kr euckr ks_c_5601-1987 ks_c_5601-1989 ksc5601 ksc_5601 korean cp949 ms949 windows-949",
        "windows-31j" to "shift_jis shift-jis sjis x-sjis windows-31j ms932 cp932", "EUC-JP" to "euc-jp x-euc-jp",
        "GB18030" to "gb2312 gb_2312-80 gbk x-gbk gb18030 chinese", BIG5 to "big5 big5-hkscs x-x-big5 cn-big5",
        "windows-1252" to "iso-8859-1 iso8859-1 latin1 l1 us-ascii ascii windows-1252 cp1252", "ISO-8859-15" to "iso-8859-15 latin-9",
        "windows-1251" to "windows-1251 cp1251", "KOI8-R" to "koi8-r koi8",
    ).flatMap { (name, labels) -> labels.split(' ').map { it to name } }.toMap()
    private val MARKS = listOf("\u00EF\u00BB\u00BF" to "UTF-8", "\u00FF\u00FE" to "UTF-16LE", "\u00FE\u00FF" to "UTF-16BE")
    /** Encodings whose other characters have two or more bytes, the first one from 0x80 on. */
    private val OF_SEVERAL_BYTES = setOf("windows-949", "windows-31j", "EUC-JP", "GB18030", BIG5)
    private val TYPE_CHARSET = Regex("charset[$WS]*=[$WS]*[\"']?([^$WS\"';,]+)", RegexOption.IGNORE_CASE)
    private val META_CHARSET = Regex("<meta[^>]{0,400}?charset[$WS]*=[$WS]*[\"']?[$WS]*([^$WS\"'/>;]+)", RegexOption.IGNORE_CASE)
    private val ENTITY = Regex("&(#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[a-z]{2,6});")
    private val ENTITIES = mapOf(
        "amp" to 0x26, "lt" to 0x3C, "gt" to 0x3E, "quot" to 0x22, "apos" to 0x27, "nbsp" to 0xA0, "iexcl" to 0xA1, "cent" to 0xA2,
        "pound" to 0xA3, "yen" to 0xA5, "sect" to 0xA7, "copy" to 0xA9, "laquo" to 0xAB, "reg" to 0xAE, "deg" to 0xB0, "middot" to 0xB7,
        "raquo" to 0xBB, "iquest" to 0xBF, "times" to 0xD7, "agrave" to 0xE0, "aacute" to 0xE1, "auml" to 0xE4, "ccedil" to 0xE7,
        "egrave" to 0xE8, "eacute" to 0xE9, "iacute" to 0xED, "ntilde" to 0xF1, "oacute" to 0xF3, "ouml" to 0xF6, "uacute" to 0xFA,
        "uuml" to 0xFC, "szlig" to 0xDF, "ndash" to 0x2013, "mdash" to 0x2014, "lsquo" to 0x2018, "rsquo" to 0x2019, "ldquo" to 0x201C,
        "rdquo" to 0x201D, "bull" to 0x2022, "hellip" to 0x2026, "euro" to 0x20AC, "trade" to 0x2122,
    )
    private const val SPACE = " \t\r\n\u000C"
    /** Their text is no page: a title in there is not the title. */
    private val SKIPPED = setOf("script", "style", "svg", "noscript", "template", "textarea", "iframe")
    /** Where the title is, best place first; "title" is the element. */
    private val TITLES = listOf("og:title", "twitter:title", "title")
    private val PICTURES = listOf("og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src")
    private val META = (TITLES - "title" + PICTURES).toSet()
    private val SCHEME = Regex("[A-Za-z][A-Za-z0-9+.-]*:")

    /** What a page has for previews: its [title], "" when it has none, and the address of its [picture]. */
    data class Preview(val title: String, val picture: String?)

    /** The title of an HTML page: og:title, else twitter:title, else the title element. Empty when it has none. */
    fun pageTitle(body: ByteArray, contentType: String = ""): String = title(Page(decode(body, body.size, contentType)).says())

    /** The address of the picture the page at the address [page] offers for previews: og:image, else twitter:image. Null when it has none that can be asked for. */
    fun pagePicture(body: ByteArray, contentType: String, page: String): String? = picture(Page(decode(body, body.size, contentType)).says(), page)

    /**
     * Both, from the first [length] bytes of the page. While there is [more] of it null, unless nothing that follows can change them:
     * the rest of a page can be a megabyte.
     */
    fun preview(body: ByteArray, length: Int, contentType: String, page: String, more: Boolean): Preview? {
        val read = Page(decode(body, length, contentType), more)
        val says = read.says()
        val picture = picture(says, page)
        val hasBest = picture != null && clean(says["og:title"]).isNotEmpty()
        return if (!more || read.isOver || hasBest) Preview(title(says), picture) else null
    }

    private fun title(says: Map<String, String>): String = TITLES.map { clean(says[it]) }.firstOrNull { it.isNotEmpty() }.orEmpty()

    private fun clean(title: String?): String = GroupRules.oneLine(unescape(title.orEmpty()), GroupRules.MAX_TITLE)

    private fun picture(says: Map<String, String>, page: String): String? =
        PICTURES.firstNotNullOfOrNull { name -> says[name]?.let { pictureAddress(unescape(it), page) } }

    /**
     * The address a device asks for the picture that a page names, or null. It has to be https on a public name like the page, but may look
     * like a key: every visitor gets it. http becomes https, and what is missing comes from the address of the [page].
     */
    fun pictureAddress(value: String, page: String): String? {
        val named = value.trim { it in SPACE }.substringBefore('#')
        if (named.isEmpty() || named[0] == '?' || named.any { it <= ' ' || it == '\\' || it == '\u007F' }) return null
        val scheme = SCHEME.matchAt(named, 0)?.value?.lowercase()
        if (scheme != null && scheme != "https:" && scheme != "http:") return null
        val place = page.substringAfter("://").takeWhile { it !in "?#" }
        val host = place.substringBefore('/')
        val address = "https:" + when {
            scheme != null -> named.drop(scheme.length)
            named.startsWith("//") -> named
            named.startsWith("/") -> "//$host$named"
            else -> "//" + place.substringBeforeLast('/') + "/" + named
        }
        if (!address.startsWith("https://") || address.toByteArray(Charsets.UTF_8).size > MAX_PICTURE_URL_BYTES) return null
        val authority = address.substringAfter("://").takeWhile { it != '/' && it != '?' }
        return address.takeIf { authority.isNotEmpty() && isPublic(authority) }
    }

    /** The text of a page: byte order mark, then the charset of the Content-Type, then the one in the first 4 KB, else UTF-8. */
    private fun decode(body: ByteArray, size: Int, contentType: String): String {
        val length = minOf(size, MAX_PAGE_BYTES)
        val head = String(body, 0, minOf(length, 4096), Charsets.ISO_8859_1)
        for ((mark, name) in MARKS) if (head.startsWith(mark)) return String(body, mark.length, length - mark.length, Charset.forName(name))
        val declared = charset(TYPE_CHARSET.find(contentType))
            // The declaration in the page could be read, so the page is not UTF-16.
            ?: charset(META_CHARSET.find(head))?.let { if (it.startsWith("UTF-16")) "UTF-8" else it }
        val name = declared?.takeIf(Charset::isSupported) ?: "UTF-8"
        return if (name in OF_SEVERAL_BYTES) decodeInPieces(body, length, Charset.forName(name)) else String(body, 0, length, Charset.forName(name))
    }

    /**
     * The first half of a character that was cut off takes the byte after it with it, and that is the "<" of the tag that ends the
     * title. "<" is never part of a longer character in these encodings, so every piece from one to the next is decoded by itself.
     */
    private fun decodeInPieces(body: ByteArray, length: Int, charset: Charset): String {
        val out = StringBuilder(length)
        var start = 0
        for (i in 1..length) if (i == length || body[i] == '<'.code.toByte()) {
            out.append(String(body, start, i - start, charset))
            start = i
        }
        return out.toString()
    }

    private fun charset(m: MatchResult?): String? = m?.let { CHARSETS[it.groupValues[1].lowercase()] }

    private fun unescape(s: String): String = ENTITY.replace(s) { m ->
        val name = m.groupValues[1]
        val value = when {
            name.startsWith("#x") || name.startsWith("#X") -> name.drop(2).toInt(16)
            name.startsWith("#") -> name.drop(1).toInt()
            else -> ENTITIES[name] ?: return@replace m.value
        }
        if (value in 1..0x10FFFF && value !in 0xD800..0xDFFF) String(Character.toChars(value)) else "\uFFFD"
    }

    private class Tag(val name: String, val attributes: Map<String, String>, val end: Int, val isClosed: Boolean)

    /**
     * Finds what a page says about itself without building it. Every step goes forward, so a page made to hurt takes no longer than another
     * one. While there is [more] of it, what is cut off at the end does not count.
     */
    private class Page(private val t: String, private val more: Boolean = false) {
        /** The same length as [t]; lowercase() can change it, and it would take other letters for those of a tag. */
        private val lower = CharArray(t.length) { i -> t[i].let { if (it in 'A'..'Z') it + 32 else it } }.concatToString()
        /** The body began, and only the head counts. */
        var isOver = false
            private set

        /** The first value of each of the names, as it is written there. */
        fun says(): Map<String, String> {
            val found = HashMap<String, String>()
            var unclosed = false
            var i = t.indexOf('<')
            while (i >= 0) {
                if (t.startsWith("<!--", i)) {
                    val end = t.indexOf("-->", i + 4)
                    i = if (end >= 0) t.indexOf('<', end + 3) else -1
                    continue
                }
                val tag = tag(i)?.also { if (more && !it.isClosed) return found }
                if (tag == null) {
                    i = t.indexOf('<', i + 1)
                    continue
                }
                i = tag.end
                if (tag.name == "body" && TITLES.any { it in found }) {
                    isOver = true
                    break
                }
                when (tag.name) {
                    "title" -> {
                        val end = if (unclosed) -1 else lower.indexOf("</title", i)
                        if (more && end < 0) return found
                        unclosed = end < 0
                        found.putIfAbsent("title", t.substring(i, if (end >= 0) end else i))
                        if (end >= 0) i = end
                    }
                    in SKIPPED -> i = lower.indexOf("</" + tag.name, i).takeIf { it >= 0 } ?: break
                    "meta" -> {
                        val key = (tag.attributes["property"].orEmpty().ifEmpty { tag.attributes["name"].orEmpty() }).trim { it in SPACE }.lowercase()
                        val content = tag.attributes["content"].orEmpty()
                        if (key in META && content.isNotEmpty()) found.putIfAbsent(key, content)
                    }
                }
                i = t.indexOf('<', i)
            }
            return found
        }

        /** The opening tag that starts at [start], or null when there is none. */
        private fun tag(start: Int): Tag? {
            val n = t.length
            var j = start + 1
            while (j < n && (isLetter(t[j]) || t[j] in '0'..'9')) j++
            val name = lower.substring(start + 1, j)
            if (name.isEmpty() || !isLetter(name[0])) return null
            val attributes = HashMap<String, String>()
            while (j < n && t[j] != '>') {
                if (t[j] in SPACE || t[j] == '/') {
                    j++
                    continue
                }
                val from = j
                while (j < n && t[j] !in SPACE && t[j] !in "=/>") j++
                val key = t.substring(from, j).lowercase()
                while (j < n && t[j] in SPACE) j++
                var value = ""
                if (j < n && t[j] == '=') {
                    j++
                    while (j < n && t[j] in SPACE) j++
                    if (j < n && (t[j] == '"' || t[j] == '\'')) {
                        val end = t.indexOf(t[j], j + 1).let { if (it < 0) n else it }
                        value = t.substring(j + 1, end)
                        j = minOf(end + 1, n)
                    } else {
                        val first = j
                        while (j < n && t[j] !in SPACE && t[j] != '>') j++
                        value = t.substring(first, j)
                    }
                }
                attributes.putIfAbsent(key, value)
            }
            return Tag(name, attributes, minOf(j + 1, n), isClosed = j < n)
        }
    }
}
