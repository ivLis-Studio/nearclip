package studio.ivlis.nearclip.core.model

import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.put
import studio.ivlis.nearclip.core.proto.normalizeId
import studio.ivlis.nearclip.core.proto.str
import studio.ivlis.nearclip.core.proto.time
import java.text.Normalizer

/** What a rule tells apart (PROTOCOL §14.5), in the order in which rules are written and shown. */
enum class RuleKind(val wire: String) {
    TEXT("text"), LINK("link"), IMAGE("image"),
    /** Copied files (§12.7). */
    FILE("file"),
    CODE("code"),
}

/** On these [days] (1 = Monday) from minute [from] of the day to minute [to], which is the next day when it is not later (PROTOCOL §14.5). */
data class RuleTimes(val days: Set<Int>, val from: Int, val to: Int)

/** What a device gets (PROTOCOL §14.5). No [kinds]: every kind. No [times]: at any time. Neither: no rule. */
data class DeviceRule(val kinds: Set<RuleKind>? = null, val times: RuleTimes? = null) {
    val isEmpty: Boolean get() = kinds == null && times == null

    fun toJson(): JsonObject = buildJsonObject {
        kinds?.let { given -> put("kinds", JsonArray(RuleKind.entries.filter { it in given }.map { JsonPrimitive(it.wire) })) }
        times?.let { t ->
            put("when", buildJsonObject {
                put("days", JsonArray(t.days.sorted().map(::JsonPrimitive)))
                put("from", t.from)
                put("to", t.to)
            })
        }
    }
}

/** The rule of a device as it is kept and sent (PROTOCOL §14.5), with the time it was set. An empty [rule] says that it was removed. */
data class RuleItem(val device: String, val ts: Long, val rule: DeviceRule) {
    fun toJson(): JsonObject = buildJsonObject {
        put("device", device)
        put("ts", ts)
        rule.toJson().forEach { (key, value) -> put(key, value) }
    }

    companion object {
        fun fromJson(obj: JsonObject): RuleItem? {
            val device = normalizeId(obj.str("device")) ?: return null
            return RuleItem(device, obj.time("ts") ?: return null, GroupRules.cleanRule(obj) ?: return null)
        }
    }
}

/** What to do with an offered file (PROTOCOL §14.6). */
enum class Reception(val wire: String) {
    ACCEPT("accept"),
    /** It would be taken on an ordinary connection. */
    WIFI("wifi"),
    ASK("ask"),
}

/**
 * What the devices of a group agree on (PROTOCOL §14.2, §14.5, §14.6). spec/group_rules.py is the reference; spec/group-rules.json
 * holds the cases every implementation must pass.
 */
object GroupRules {
    /** How long names are at most, in code points (§14.2). */
    const val MAX_FOLDER_NAME = 40
    const val MAX_APP_NAME = 60
    const val MAX_TITLE = 200
    /** Devices apply their own rule this many minutes more generously, because the sender's clock may differ (§14.5). */
    const val SLACK_MINUTES = 2
    private const val DAY = 24 * 60
    private const val WEEK = 7 * DAY
    private const val MAX_LINK_BYTES = 8192

    // ---- names ----

    /** White space as the reference sees it, spelled out because the JVM and Android disagree. */
    internal fun isSpace(c: Int): Boolean = when (c) {
        in 0x09..0x0D, 0x20, 0x85, 0xA0, 0x1680, in 0x2000..0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000 -> true
        else -> false
    }

    /** Control characters, marks that hide or reorder text, and halves of a character. */
    private fun isHidden(c: Int): Boolean = when (c) {
        in 0x00..0x1F, in 0x7F..0x9F, 0x200B, 0x200E, 0x200F, 0xFEFF, in 0x202A..0x202E, in 0x2060..0x2064, in 0x2066..0x2069, in 0xD800..0xDFFF -> true
        else -> false
    }

    /** The same for the names of files, which keep their spaces and whose characters may come in halves. */
    internal fun isHidden(c: Char): Boolean = !c.isSurrogate() && isHidden(c.code)

    /**
     * [text] in NFC as one line: every run of white space as one space, without hidden characters, cut to [limit] code points and
     * without spaces at the ends (§14.2).
     */
    fun oneLine(text: String, limit: Int): String {
        val out = StringBuilder()
        var length = 0
        eachCodePoint(Normalizer.normalize(beginning(text, limit), Normalizer.Form.NFC)) { c ->
            when {
                isSpace(c) -> if (length > 0 && out.last() != ' ') { out.append(' '); length++ }
                !isHidden(c) -> { out.appendCodePoint(c); length++ }
            }
            length < limit
        }
        return out.trimEnd(' ').toString()
    }

    /**
     * As much of [text] as [limit] composed characters can need. NFC takes quadratic time on a long run of combining marks, and the
     * name of a folder or a page can come from anywhere.
     */
    private fun beginning(text: String, limit: Int): String {
        var visible = 0
        var end = 0
        eachCodePoint(text) { c ->
            end += Character.charCount(c)
            if (!isSpace(c) && !isHidden(c)) visible++
            visible < limit * 8
        }
        return text.substring(0, end)
    }

    /** Calls [use] for one code point after the other, until it returns false. */
    private inline fun eachCodePoint(text: String, use: (Int) -> Boolean) {
        var i = 0
        while (i < text.length) {
            val c = text.codePointAt(i)
            if (!use(c)) return
            i += Character.charCount(c)
        }
    }

    /** The name of a folder as it is stored, compared and sent. Empty: no folder. */
    fun folderName(text: String): String = oneLine(text, MAX_FOLDER_NAME)

    /** The name of the app something was copied from. Empty: not known. */
    fun appName(text: String): String = oneLine(text, MAX_APP_NAME)

    /** Whether [a] is greater than [b] in UTF-8 byte order (§14.3), which is the order of the code points and not that of a String. */
    fun isGreater(a: String, b: String): Boolean {
        var i = 0
        while (i < a.length && i < b.length) {
            val x = a.codePointAt(i)
            val y = b.codePointAt(i)
            if (x != y) return x > y
            i += Character.charCount(x)
        }
        return a.length > b.length
    }

    // ---- what a device gets ----

    /** A text that is one http(s) address, apart from spaces around it. */
    fun isLink(text: String): Boolean {
        val t = text.trim(' ', '\t', '\r', '\n')
        if (t.length > MAX_LINK_BYTES) return false
        val scheme = t.substringBefore("://", "")
        val address = t.drop(scheme.length + 3)
        // Only ASCII letters: ignoring case would take a long s (U+017F) for an s.
        if (!scheme.all { it in 'a'..'z' || it in 'A'..'Z' } || scheme.lowercase() !in listOf("http", "https")) return false
        return address.isNotEmpty() && address[0] !in "/?#" && address.none(::endsLink) && t.toByteArray(Charsets.UTF_8).size <= MAX_LINK_BYTES
    }

    /** White space, and the separators U+001C to U+001F that the reference's regular expressions count as such. */
    internal fun endsLink(c: Char): Boolean = isSpace(c.code) || c in '\u001C'..'\u001F'

    /**
     * A received rule without what this version does not know, or null when it is malformed (§14.5). No "kinds": every kind. No
     * "when": at any time.
     */
    fun cleanRule(item: JsonObject): DeviceRule? {
        val kinds = when (val given = item["kinds"]) {
            null, JsonNull -> null
            is JsonArray -> {
                val names = given.mapNotNull { e -> (e as? JsonPrimitive)?.takeIf { it.isString }?.contentOrNull }
                RuleKind.entries.filter { it.wire in names }.toSet().takeIf { it.size < RuleKind.entries.size }
            }
            else -> return null
        }
        val times = when (val given = item["when"]) {
            null, JsonNull -> null
            is JsonObject -> {
                val days = (given["days"] as? JsonArray)?.map { whole(it, 1..7) ?: return null }.orEmpty()
                if (days.isEmpty()) return null
                RuleTimes(days.toSortedSet(), whole(given["from"], 0 until DAY) ?: return null, whole(given["to"], 0 until DAY) ?: return null)
            }
            else -> return null
        }
        return DeviceRule(kinds, times)
    }

    /** Written as digits only: longOrNull would take "54e1" for 540. */
    private fun whole(value: JsonElement?, range: IntRange): Int? =
        (value as? JsonPrimitive)?.takeIf { p -> !p.isString && p.content.all { it in '0'..'9' } }?.content?.toIntOrNull()?.takeIf { it in range }

    /**
     * Whether a rule takes the place of the one a device has (§14.5): the newer change wins. Of two at the same moment it is the one
     * with the greater key, so that every device keeps the same.
     */
    fun wins(item: RuleItem, known: RuleItem?): Boolean =
        known == null || item.ts > known.ts || item.ts == known.ts && key(item.rule) > key(known.rule)

    /** rule_key of the reference, such as "link,image|1,5 540-1080". "*" stands for every kind. */
    internal fun key(rule: DeviceRule): String {
        val kinds = rule.kinds?.let { given -> RuleKind.entries.filter { it in given }.joinToString(",") { it.wire } } ?: "*"
        val hours = rule.times?.let { "${it.days.sorted().joinToString(",")} ${it.from}-${it.to}" }.orEmpty()
        return "$kinds|$hours"
    }

    /**
     * Whether a device with this [rule] gets something of [kind] that was copied on [weekday] (1 = Monday) at [minute] of the day,
     * both in local time (§14.5). [slack] widens the time by that many minutes at both ends.
     */
    fun allows(rule: DeviceRule, kind: RuleKind, weekday: Int, minute: Int, slack: Int = 0): Boolean {
        if (rule.kinds != null && kind !in rule.kinds) return false
        val times = rule.times ?: return true
        val length = (times.to - times.from).mod(DAY).let { if (it == 0) DAY else it }
        val now = (weekday - 1) * DAY + minute
        return times.days.any { day -> (now - ((day - 1) * DAY + times.from - slack)).mod(WEEK) < length + 2 * slack }
    }

    // ---- files that arrive by themselves ----

    /** Whether [size] bytes are within [limit]: null is any size, 0 takes nothing (§14.6). */
    fun fits(size: Long, limit: Long?): Boolean = limit == null || limit > 0 && size <= limit

    /** What to do with an offered file of [size] bytes (§14.6). [wifi] and [mobile] are the largest sizes taken without asking. */
    fun reception(size: Long, metered: Boolean, wifi: Long?, mobile: Long?): Reception = when {
        !fits(size, wifi) -> Reception.ASK
        !metered || fits(size, mobile) -> Reception.ACCEPT
        else -> Reception.WIFI
    }

    private val VERSION = Regex("([0-9]{1,6})\\.([0-9]{1,6})(?:\\.([0-9]{1,6}))?")

    /** Whether an app version such as "1.6.0" is older than [than]. An unknown one is (§14.5). */
    fun isOlder(app: String?, than: String): Boolean {
        val version = numbers(app) ?: return true
        val other = numbers(than) ?: return false
        val differs = version.indices.firstOrNull { version[it] != other[it] } ?: return false
        return version[differs] < other[differs]
    }

    private fun numbers(version: String?): List<Int>? =
        VERSION.matchAt(version ?: return null, 0)?.destructured?.toList()?.map { it.ifEmpty { "0" }.toInt() }
}
