package studio.ivlis.nearclip.core.model

/**
 * The sensitive-text detector of PROTOCOL §12.6 (spec/sensitive.py is the reference). Only the device that copied a text
 * runs it; receivers keep the kind the origin sent.
 */
object SensitiveText {
    const val CARD = "card"
    const val TOKEN = "token"
    const val PRIVATE_KEY = "privatekey"
    const val RRN = "rrn"

    /** Sensitive clips are deleted this long after their local ordering time. */
    const val TTL_MS = 10 * 60_000L
    private const val MAX_BYTES = 8192

    private val privateKey = Regex("-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----")

    private val tokenAlternatives = listOf(
        "sk-[A-Za-z0-9_-]{20,}",
        "gh[pousr]_[A-Za-z0-9]{36,}",
        "github_pat_[A-Za-z0-9_]{22,}",
        "glpat-[A-Za-z0-9_-]{20,}",
        "xox[abprs]-[A-Za-z0-9-]{10,}",
        "(?:AKIA|ASIA)[A-Z0-9]{16}",
        "AIza[A-Za-z0-9_-]{35}",
        "ya29\\.[A-Za-z0-9_-]{20,}",
        "(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}",
        "npm_[A-Za-z0-9]{36}",
        "pypi-[A-Za-z0-9_-]{50,}",
        "hf_[A-Za-z0-9]{30,}",
        "SG\\.[A-Za-z0-9_-]{16,}\\.[A-Za-z0-9_-]{16,}",
        "eyJ[A-Za-z0-9_-]{8,}\\.eyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}",
        "[0-9]{8,10}:AA[A-Za-z0-9_-]{33}",
    )
    private val token = Regex("(?<![A-Za-z0-9_-])(?:" + tokenAlternatives.joinToString("|") + ")(?![A-Za-z0-9_-])")

    private val cardCandidates = listOf(Regex("(?<![0-9A-Za-z])[0-9]{13,19}(?![0-9A-Za-z])")) +
        listOf(" ", "-").flatMap { s ->
            listOf(
                Regex("(?<![0-9A-Za-z])[0-9]{4}(?:${s}[0-9]{4}){2,3}(?:${s}[0-9]{1,4})?(?![0-9A-Za-z])"),
                Regex("(?<![0-9A-Za-z])[0-9]{4}${s}[0-9]{6}${s}[0-9]{4,5}(?![0-9A-Za-z])"),
            )
        }
    private val cardPrefix = Regex("^(?:4|5[1-5]|2[2-7]|3|6|9)")

    private val rrn = Regex("(?<![0-9])[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])-[1-8][0-9]{6}(?![0-9])")

    /** The kind of sensitive information in [text], or null. The first matching rule wins. */
    fun detect(text: String): String? {
        val t = text.trim { it == ' ' || it in '\u0009'..'\u000D' }
        if (t.isEmpty() || t.toByteArray(Charsets.UTF_8).size > MAX_BYTES) return null
        if (privateKey.containsMatchIn(t)) return PRIVATE_KEY
        if (token.containsMatchIn(t)) return TOKEN
        for (pattern in cardCandidates) {
            if (pattern.findAll(t).any { isCard(it.value) }) return CARD
        }
        if (rrn.containsMatchIn(t)) return RRN
        return null
    }

    private fun isCard(candidate: String): Boolean {
        val digits = candidate.replace(" ", "").replace("-", "")
        return digits.length in 13..19 && luhn(digits) && cardPrefix.containsMatchIn(digits)
    }

    private fun luhn(digits: String): Boolean {
        var total = 0
        for ((i, ch) in digits.reversed().withIndex()) {
            var d = ch - '0'
            if (i % 2 == 1) {
                d *= 2
                if (d > 9) d -= 9
            }
            total += d
        }
        return total % 10 == 0
    }

    /** The last four digits of a card number in [text] (for "Card number •••• 4242"), when there is one. */
    fun cardLast4(text: String): String? {
        val t = text.trim { it == ' ' || it in '\u0009'..'\u000D' }
        for (pattern in cardCandidates) {
            val m = pattern.findAll(t).firstOrNull { isCard(it.value) } ?: continue
            return m.value.filter { it in '0'..'9' }.takeLast(4)
        }
        return null
    }
}
