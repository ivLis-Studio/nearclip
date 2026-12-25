package studio.ivlis.nearclip.core.model

import java.time.DateTimeException
import java.time.LocalDate
import kotlin.math.abs
import kotlin.math.floor

/** Something a text offers to do (PROTOCOL §13.7). A date is "2026-12-31" or, with a time, "2026-12-31T15:30". */
data class TextAction(val kind: Kind, val value: String) {
    enum class Kind(val wire: String) { URL("url"), EMAIL("email"), PHONE("phone"), ADDRESS("address"), DATE("date") }
}

/** A CSS color, 0–255 per channel, and how it is written as HEX, RGB and HSL (PROTOCOL §13.7). */
data class TextColor(val r: Int, val g: Int, val b: Int, val a: Int = 255) {
    private val percent = round(a / 255.0 * 100)
    private val alpha = if (percent % 100 == 0) "${percent / 100}" else "0." + percent.toString().padStart(2, '0').trimEnd('0')

    val hex: String get() = "#" + (if (a == 255) listOf(r, g, b) else listOf(r, g, b, a))
        .joinToString("") { it.toString(16).padStart(2, '0') }.uppercase()

    val rgb: String get() = if (a == 255) "rgb($r, $g, $b)" else "rgba($r, $g, $b, $alpha)"

    val hsl: String get() {
        val hi = maxOf(r, g, b)
        val lo = minOf(r, g, b)
        val span = (hi - lo).toDouble()
        val l = (hi + lo) / 510.0
        val s = if (hi == lo) 0.0 else (hi - lo) / 255.0 / (1 - abs(2 * l - 1))
        val h = when (hi) {
            lo -> 0.0
            r -> 60 * ((g - b) / span).mod(6.0)
            g -> 60 * ((b - r) / span + 2)
            else -> 60 * ((r - g) / span + 4)
        }
        val values = "${round(h) % 360}, ${round(s * 100)}%, ${round(l * 100)}%"
        return if (a == 255) "hsl($values)" else "hsla($values, $alpha)"
    }
}

private fun round(x: Double): Int = floor(x + 0.5).toInt()

/**
 * The text tools of PROTOCOL §13.7: links without tracking, colors, placeholders in snippets and things to act on.
 * spec/text_tools.py is the reference; spec/text-tools.json holds the cases every implementation must pass.
 */
object TextTools {
    /** Whitespace as the reference sees it, spelled out because \s differs between the JVM and Android. */
    internal const val WS = "\\t-\\r\\x1C-\\x20\\x85\\xA0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000"

    private fun isSpace(c: Char) = c.isWhitespace() || c == '\u0085'

    private fun trimmed(text: String) = text.trim(' ', '\t', '\r', '\n')

    // ---- links ----

    private val TRACKING = ("fbclid gclid gclsrc gbraid wbraid dclid msclkid yclid twclid ttclid igshid igsh mc_cid mc_eid _hsenc _hsmi " +
        "__hstc __hssc __hsfp hsctatracking mkt_tok vero_id vero_conv oly_anon_id oly_enc_id li_fat_id wickedid s_cid srsltid " +
        "napm n_media n_query n_rank n_ad_group n_ad n_keyword_id n_keyword n_campaign_type ref_src ref_url _branch_match_id " +
        "_branch_referrer epik").split(' ').toSet()
    private val TRACKING_PREFIXES = listOf("utm_", "mtm_", "pk_", "hsa_")
    private val TRACKING_BY_HOST = mapOf(
        "youtube.com" to setOf("si", "feature", "pp", "ab_channel"), "music.youtube.com" to setOf("si", "feature"),
        "youtu.be" to setOf("si", "feature"), "open.spotify.com" to setOf("si"),
        "x.com" to setOf("s", "t"), "twitter.com" to setOf("s", "t"),
        "tiktok.com" to setOf("_t", "_r", "is_from_webapp", "sender_device", "is_copy_url"),
        "coupang.com" to setOf("traceid", "wpcid", "wref", "wtime"),
    )
    /** The reference's pattern without its backtracking, which takes quadratic time on a long link that has no query. */
    private val LINK = Regex("[Hh][Tt][Tt][Pp][Ss]?://([^/?#$WS]++)[^?#$WS]*+\\?([^#$WS]*+)(#[^$WS]*+)?")

    /** The link without tracking parameters, or null when [text] is not one http(s) link or has nothing to remove. */
    fun cleanLink(text: String): String? {
        val url = trimmed(text)
        val m = LINK.matchEntire(url) ?: return null
        val (authority, query, fragment) = m.destructured
        val host = authority.substringAfterLast('@').substringBefore(':').lowercase().removePrefix("www.").removePrefix("m.")
        val own = TRACKING_BY_HOST[host].orEmpty()
        val pieces = query.split('&')
        val kept = pieces.filterNot { piece ->
            val name = piece.substringBefore('=').lowercase()
            name in TRACKING || TRACKING_PREFIXES.any(name::startsWith) || name in own
        }
        if (kept.size == pieces.size) return null
        val start = url.dropLast(1 + query.length + fragment.length)
        return start + (if (kept.any { it.isNotEmpty() }) "?" + kept.joinToString("&") else "") + fragment
    }

    // ---- colors ----

    private val NUMBER = Regex("[0-9]{1,3}(?:\\.[0-9]{1,4})?|\\.[0-9]{1,4}")

    /**
     * The color when all of [text] is one CSS color. Parsed by hand: the reference's pattern takes cubic time on a text such as
     * "rgb(" followed by thousands of spaces, and any device can send one.
     */
    fun color(text: String): TextColor? {
        val t = trimmed(text)
        return when (t.firstOrNull()) {
            '#' -> hexColor(t.drop(1))
            'r', 'R', 'h', 'H' -> if (t.endsWith(')')) functionColor(t.dropLast(1).lowercase()) else null
            else -> null
        }
    }

    private fun hexColor(digits: String): TextColor? {
        if (digits.length !in listOf(3, 4, 6, 8) || !digits.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) return null
        val long = if (digits.length <= 4) digits.map { "$it$it" }.joinToString("") else digits
        val v = long.chunked(2).map { it.toInt(16) }
        return TextColor(v[0], v[1], v[2], v.getOrElse(3) { 255 })
    }

    private fun functionColor(t: String): TextColor? {
        val name = t.substringBefore('(', "")
        if (name !in listOf("rgb", "rgba", "hsl", "hsla")) return null
        val body = t.drop(name.length + 1).trim(::isSpace)
        if (body.any { it == '(' || it == ')' }) return null
        val parts = if (',' in body) body.split(',').map { it.trim(::isSpace) } else {
            val alpha = body.substringAfter('/', "").trim(::isSpace)
            words(body.substringBefore('/')) + listOfNotNull(alpha.takeIf { it.isNotEmpty() })
        }
        if (parts.size !in 3..4) return null
        val a = alpha(parts.getOrNull(3)) ?: return null
        if (name.startsWith("rgb")) {
            val v = parts.take(3).map { channel(it) ?: return null }
            return TextColor(v[0], v[1], v[2], a)
        }
        val hue = number(parts[0].removeSuffix("deg"))?.takeIf { it <= 360 } ?: return null
        val s = percentage(parts[1]) ?: return null
        val l = percentage(parts[2]) ?: return null
        fun channel(n: Int): Int {
            val k = (n + hue % 360 / 30) % 12
            return round((l - s * minOf(l, 1 - l) * maxOf(-1.0, minOf(k - 3, 9 - k, 1.0))) * 255)
        }
        return TextColor(channel(0), channel(8), channel(4), a)
    }

    private fun words(text: String): List<String> {
        val out = ArrayList<String>()
        var start = -1
        for (i in 0..text.length) {
            val space = i == text.length || isSpace(text[i])
            if (!space && start < 0) start = i
            if (space && start >= 0) {
                out.add(text.substring(start, i))
                start = -1
            }
        }
        return out
    }

    private fun number(s: String): Double? = if (NUMBER.matches(s)) s.toDouble() else null

    /** "89%" as 0.89. */
    private fun percentage(s: String): Double? = if (s.endsWith('%')) number(s.dropLast(1))?.takeIf { it <= 100 }?.div(100) else null

    private fun channel(s: String): Int? =
        if (s.endsWith('%')) number(s.dropLast(1))?.takeIf { it <= 100 }?.let { round(it * 255 / 100) }
        else number(s)?.takeIf { it <= 255 }?.let(::round)

    private fun alpha(s: String?): Int? {
        if (s == null) return 255
        val v = if (s.endsWith('%')) number(s.dropLast(1))?.div(100) else number(s)
        return v?.takeIf { it <= 1 }?.let { round(it * 255) }
    }

    // ---- placeholders in snippets ----

    const val DATE = "date"
    const val TIME = "time"
    const val WEEKDAY = "weekday"
    const val CLIPBOARD = "clipboard"
    private val PLACEHOLDER = Regex("\\{\\{(date|time|weekday|clipboard)\\}\\}|\\{(date|time|weekday|clipboard)\\}")

    /** Whether [fill] would change [text]. */
    fun hasPlaceholder(text: String): Boolean = PLACEHOLDER.containsMatchIn(text)

    /** Replaces {date}, {time}, {weekday} and {clipboard}. Doubled braces keep the word: {{date}} becomes {date}. */
    fun fill(text: String, values: Map<String, String>): String = PLACEHOLDER.replace(text) { m ->
        val (escaped, name) = m.destructured
        if (escaped.isNotEmpty()) "{$escaped}" else values[name].orEmpty()
    }

    /** Where [text] has a placeholder that is going to be filled in. */
    fun placeholders(text: String): List<IntRange> = PLACEHOLDER.findAll(text).filter { it.groupValues[1].isEmpty() }.map { it.range }.toList()

    // ---- things to act on ----

    const val MAX_ACTION_BYTES = 10_000
    private const val MAX_ACTIONS = 5

    private val URL = Regex("[Hh][Tt][Tt][Pp][Ss]?://[^$WS<>\"'`]{4,2000}")
    /** At most 127 labels, which no domain exceeds: the JVM would run out of stack repeating the group without a limit. */
    private val EMAIL = Regex(
        "(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\\.[A-Za-z0-9-]{1,63}){0,125}\\.[A-Za-z]{2,24}(?![A-Za-z0-9-])",
    )
    internal val PHONE = Regex(
        "(?<![0-9A-Za-z+])\\+[1-9](?:[ .()-]{0,3}[0-9]){7,14}(?![0-9A-Za-z])" +
            "|(?<![0-9A-Za-z+.-])\\(?0[0-9]{1,2}\\)?[ .-]?[0-9]{3,4}[ .-]?[0-9]{4}(?![0-9A-Za-z-])" +
            "|(?<![0-9A-Za-z+.-])1[568][0-9]{2}-[0-9]{4}(?![0-9A-Za-z-])" +
            "|(?<![0-9A-Za-z+.-])\\(?[2-9][0-9]{2}\\)?[ .-][2-9][0-9]{2}[ .-][0-9]{4}(?![0-9A-Za-z-])",
    )
    private val ADDRESS = Regex(
        "(?<![가-힣])(?:[가-힣]{2,7}(?:특별자치시|특별자치도|특별시|광역시|도|시)[ ]+)?(?:[가-힣]{1,6}[시군구][ ]+){1,2}" +
            "(?:[가-힣]{1,6}[읍면][ ]+)?[가-힣0-9·.]{1,20}(?:로|길)(?:[ ]?[0-9]{1,4}번?길)?[ ]?[0-9]{1,5}(?:-[0-9]{1,5})?(?![0-9])",
    )
    private val MONTHS = listOf("jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec")
    /** Written out before short, so that the longer form is taken. */
    private val MONTH_NAMES = listOf("january", "february", "march", "april", "june", "july", "august", "september", "sept", "october", "november", "december") + MONTHS
    private val MONTH = "(${anyCase(MONTH_NAMES)})\\.?"
    private const val DAY = "(3[01]|[12][0-9]|0?[1-9])"
    private val NTH = "(?:${anyCase(listOf("st", "nd", "rd", "th"))})?"

    /** ASCII letters in either case. IGNORE_CASE would also take a long s for an s. */
    private fun anyCase(words: List<String>) = words.joinToString("|") { word -> word.map { "[${it.uppercase()}$it]" }.joinToString("") }

    /** A way to write a date, with the groups of its year, month and day. */
    internal class DatePattern(pattern: String, private val year: Int, private val month: Int, private val day: Int) {
        val regex = Regex(pattern)

        /** The year, if there is one, the month and the day of a match. */
        fun parts(m: MatchResult): Triple<Int?, Int, Int> {
            val named = m.groupValues[month]
            return Triple(m.groupValues[year].toIntOrNull(), named.toIntOrNull() ?: (MONTHS.indexOf(named.take(3).lowercase()) + 1), m.groupValues[day].toInt())
        }
    }

    internal val DATES = listOf(
        DatePattern("(?<![0-9])(20[0-9]{2})[ ]?[./-][ ]?(1[0-2]|0?[1-9])[ ]?[./-][ ]?$DAY(?![0-9])\\.?", 1, 2, 3),
        DatePattern("(?<![0-9])(?:(20[0-9]{2})[ ]?[년年][ ]?)?(1[0-2]|0?[1-9])[ ]?[월月][ ]?$DAY[ ]?[일日号號]", 1, 2, 3),
        DatePattern("(?<![A-Za-z])$MONTH[ ]$DAY$NTH(?![0-9])(?:,?[ ](20[0-9]{2})(?![0-9]))?", 3, 1, 2),
        DatePattern("(?<![0-9])$DAY$NTH[ ]$MONTH(?![A-Za-z])(?:,?[ ](20[0-9]{2})(?![0-9]))?", 3, 2, 1),
    )
    private val CLOCK = Regex(
        "(?:[ ]?\\([^()]{1,4}\\))?[ ,T]{0,3}(?:at[ ])?(?:(오전|오후|午前|午後|上午|下午)[ ]?)?([01]?[0-9]|2[0-3])" +
            "(?::([0-5][0-9])|[ ]?[시時时点點](?:[ ]?([0-5]?[0-9])[ ]?[분分])?)(?:[ ]?(AM|PM)(?![A-Za-z]))?",
        RegexOption.IGNORE_CASE,
    )
    private val AFTERNOON = setOf("오후", "午後", "下午", "pm")
    private val MORNING = setOf("오전", "午前", "上午", "am")

    private class Found(val start: Int, val end: Int, val action: TextAction)

    /** What [text] offers to do, in reading order, at most 5. Where two overlap, the kind listed first wins. */
    fun actions(text: String, today: LocalDate): List<TextAction> {
        if (text.length > MAX_ACTION_BYTES || text.toByteArray(Charsets.UTF_8).size > MAX_ACTION_BYTES) return emptyList()
        val found = ArrayList<Found>()
        fun add(start: Int, end: Int, kind: TextAction.Kind, value: String) {
            if (found.all { end <= it.start || start >= it.end }) found.add(Found(start, end, TextAction(kind, value)))
        }
        for (m in URL.findAll(text)) {
            val url = trimUrl(m.value)
            if (url.codePointCount(0, url.length) > 10) add(m.range.first, m.range.first + url.length, TextAction.Kind.URL, url)
        }
        for (m in EMAIL.findAll(text)) add(m.range.first, m.range.last + 1, TextAction.Kind.EMAIL, m.value)
        for (m in PHONE.findAll(text)) {
            val number = (if (m.value.startsWith("+")) "+" else "") + m.value.filter { it in '0'..'9' }
            add(m.range.first, m.range.last + 1, TextAction.Kind.PHONE, number)
        }
        for (m in ADDRESS.findAll(text)) add(m.range.first, m.range.last + 1, TextAction.Kind.ADDRESS, m.value)
        for (pattern in DATES) for (m in pattern.regex.findAll(text)) {
            val day = date(m, pattern, today) ?: continue
            val end = m.range.last + 1
            val clock = CLOCK.matchAt(text, end)
            if (clock == null) add(m.range.first, end, TextAction.Kind.DATE, day.toString())
            else add(m.range.first, clock.range.last + 1, TextAction.Kind.DATE, "${day}T${time(clock)}")
        }
        return found.sortedBy { it.start }.map { it.action }.distinct().take(MAX_ACTIONS)
    }

    /** Punctuation after a link belongs to the sentence, and so does a bracket that the link does not open. */
    private fun trimUrl(url: String): String {
        var end = url.length
        var open = url.count { it == '(' } - url.count { it == ')' }
        while (end > 0) {
            val c = url[end - 1]
            if (c == ')' && open < 0) open++ else if (c !in ".,;:!?'\"`»”’…]}") break
            end--
        }
        return url.substring(0, end)
    }

    /** A date without a year is the next one from [today] on. */
    private fun date(m: MatchResult, p: DatePattern, today: LocalDate): LocalDate? {
        val (year, month, day) = p.parts(m)
        return try {
            if (year != null) LocalDate.of(year, month, day)
            else LocalDate.of(today.year, month, day).let { if (it < today) LocalDate.of(today.year + 1, month, day) else it }
        } catch (_: DateTimeException) {
            null
        }
    }

    private fun time(m: MatchResult): String {
        val (before, hours, minutes, spelled, after) = m.destructured
        val half = before.ifEmpty { after }.lowercase()
        var hour = hours.toInt()
        if (half in AFTERNOON && hour < 12) hour += 12
        if (half in MORNING && hour == 12) hour = 0
        return hour.toString().padStart(2, '0') + ":" + minutes.ifEmpty { spelled }.ifEmpty { "0" }.padStart(2, '0')
    }
}
