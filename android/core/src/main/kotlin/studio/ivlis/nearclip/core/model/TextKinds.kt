package studio.ivlis.nearclip.core.model

import java.time.LocalDate

/** What an item is (PROTOCOL §16.5), in the order in which rules are written and shown. A text can be several of them. */
enum class ItemKind(val wire: String) {
    TEXT("text"), LINK("link"), IMAGE("image"), COLOR("color"), EMAIL("email"), PHONE("phone"), ADDRESS("address"), DATE("date"),
    /** The number of a bank account. */
    ACCOUNT("account"),
}

/**
 * What a text is, and the pieces it is pasted in (PROTOCOL §16.5, §16.6). spec/kinds.py is the reference; spec/kinds.json holds the cases every
 * implementation must pass.
 */
object TextKinds {
    /** Something longer is a text that mentions a phone number, and not a phone number. In code points. */
    private const val SHORT = 300
    private val PLAIN = setOf(ItemKind.TEXT)
    /** Any day does: only the kinds of what is found count. */
    private val SOME_DAY = LocalDate.of(2000, 1, 1)

    /** A link is nothing else. Every other text is a text, and what it says besides. */
    fun of(text: String): Set<ItemKind> {
        if (GroupRules.isLink(text)) return setOf(ItemKind.LINK)
        val t = short(text) ?: return PLAIN
        if (TextTools.color(t) != null) return setOf(ItemKind.TEXT, ItemKind.COLOR)
        val found = TextTools.actions(t, SOME_DAY).mapNotNullTo(HashSet()) { action ->
            when (action.kind) {
                TextAction.Kind.EMAIL -> ItemKind.EMAIL
                TextAction.Kind.PHONE -> ItemKind.PHONE
                TextAction.Kind.ADDRESS -> ItemKind.ADDRESS
                TextAction.Kind.DATE -> ItemKind.DATE
                TextAction.Kind.URL -> null
            }
        }
        if (hasAccount(t)) found.add(ItemKind.ACCOUNT)
        return if (found.isEmpty()) PLAIN else ItemKind.entries.filterTo(LinkedHashSet()) { it == ItemKind.TEXT || it in found }
    }

    /** What an item of the history is. */
    fun of(clip: Clip): Set<ItemKind> = if (clip.isImage) setOf(ItemKind.IMAGE) else if (clip.body?.isLong != false) PLAIN else of(clip.body.start)

    /** [text] without the white space around it, or null when it is longer than that. */
    internal fun short(text: String): String? = text.trim(' ', '\t', '\r', '\n').takeIf { it.length <= 2 * SHORT && it.codePointCount(0, it.length) <= SHORT }

    // ---- numbers of bank accounts ----

    /** Banks of Korea write their numbers with hyphens in many ways, so the text has to say that it is about an account. */
    private val BANK = Regex("은행|뱅크|농협|신협|수협|축협|새마을금고|우체국|계좌|통장|입금|송금")
    /** The names of banks that are everyday words, too, count right before or after the number. */
    private const val NAME = "(?:국민|신한|우리|하나|기업|산업|씨티|제일|대구|부산|경남|광주|전북|제주|저축|토스|KB|NH|IBK|SC|KDB)"
    private val NAME_BEFORE = Regex("$NAME[ :]{0,3}\\z")
    private val NAME_AFTER = Regex("[ (]{0,3}$NAME")
    private val NUMBER = Regex(
        "(?<![0-9A-Za-z-])[0-9]{2,6}(?:-[0-9]{1,8}){1,3}(?![0-9A-Za-z-])|(?<![0-9A-Za-z-])[0-9]{10,16}(?![0-9A-Za-z-])",
    )
    private val IBAN = Regex("(?<![0-9A-Za-z])[A-Z]{2}[0-9]{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?(?![0-9A-Za-z])")

    private fun hasAccount(text: String): Boolean {
        if (IBAN.findAll(text).any { isIban(it.value) }) return true
        val rest = withoutPhoneNumbers(text)
        val said = BANK.containsMatchIn(rest)
        return accountNumbers(rest).any { m -> said || NAME_BEFORE.containsMatchIn(rest.substring(0, m.range.first)) || NAME_AFTER.matchAt(rest, m.range.last + 1) != null }
    }

    /** A phone number stays one, also next to the name of a bank. Dots take its place. */
    internal fun withoutPhoneNumbers(text: String): String = TextTools.PHONE.replace(text) { ".".repeat(it.value.length) }

    internal fun accountNumbers(text: String): Sequence<MatchResult> = NUMBER.findAll(text).filter { m -> m.value.count { it != '-' } in 10..16 }

    private fun isIban(text: String): Boolean {
        val s = text.replace(" ", "")
        if (s.length !in 15..34) return false
        var rest = 0
        for (c in s.drop(4) + s.take(4)) {
            val value = if (c in '0'..'9') c - '0' else c - 'A' + 10
            rest = (rest * (if (value < 10) 10 else 100) + value) % 97
        }
        return rest == 1
    }

    // ---- pieces to paste one after another ----

    /** The cells of a text with tabs in it, row by row, the way spreadsheets copy them, or else its lines. Without the white space around them and without empty ones. */
    fun pieces(text: String): List<String> {
        val t = text.replace("\r\n", "\n").replace('\r', '\n')
        return (if ('\t' in t) cells(t) else t.split('\n')).map { piece -> piece.trim { GroupRules.isSpace(it.code) } }.filter { it.isNotEmpty() }
    }

    private fun cells(t: String): List<String> {
        val out = ArrayList<String>()
        var i = 0
        while (i <= t.length) {
            val quoted = if (i < t.length && t[i] == '"') endOfQuoted(t, i + 1) else -1
            val end = if (quoted >= 0) quoted + 1 else t.indexOfAny(charArrayOf('\t', '\n'), i).let { if (it < 0) t.length else it }
            out.add(if (quoted >= 0) t.substring(i + 1, quoted).replace("\"\"", "\"") else t.substring(i, end))
            i = end + 1
        }
        return out
    }

    /**
     * A cell with a line break, a tab or a quotation mark stands in quotation marks, and those in it are doubled. Where the last one stands
     * of a cell whose content begins at [start], or -1 when it is none.
     */
    private fun endOfQuoted(t: String, start: Int): Int {
        var i = t.indexOf('"', start)
        while (i >= 0 && i + 1 < t.length && t[i + 1] == '"') i = t.indexOf('"', i + 2)
        return if (i + 1 >= t.length || t[i + 1] == '\t' || t[i + 1] == '\n') i else -1
    }
}
