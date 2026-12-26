package studio.ivlis.nearclip.core.model

import java.time.LocalDate

/**
 * The keywords of items (PROTOCOL §15.2) and how the search in the history compares (§15.4). spec/search.py is the reference;
 * spec/search.json holds the cases every implementation must pass.
 */
object Search {
    const val MAX_KEYWORDS = 8
    /** How long a keyword is at most, in code points. */
    const val MAX_KEYWORD = 20

    /** The keywords of an item as they are stored and sent: names (§14.2) without a # in front, none twice, and not too many. */
    fun cleanKeywords(items: List<String>): List<String> {
        val out = LinkedHashMap<String, String>()
        for (item in items) {
            if (out.size == MAX_KEYWORDS) break
            val word = GroupRules.oneLine(GroupRules.oneLine(item, 2 * MAX_KEYWORD).trimStart('#', ' '), MAX_KEYWORD)
            if (word.isNotEmpty()) out.putIfAbsent(fold(word), word)
        }
        return out.values.toList()
    }

    /** Decides between two changes of the same moment (§15.2): the one with the greater key wins. */
    internal fun key(keywords: List<String>): String = keywords.joinToString("\n")

    /** The first piece of [text] that [word] stands for, or null. */
    fun find(word: String, text: String): String? = text.composed().let { t -> locate(fold(word), t)?.let(t::substring) }

    /** [SearchQuery.rank] for texts that are not composed yet. */
    fun rank(query: String, keywords: List<String>, fields: List<String>): Int? = SearchQuery(query).rank(keywords.map { it.composed() }, fields.map { it.composed() })

    // ---- letters ----

    /** A text as it is compared: composed, full-width letters and digits as the usual ones, and without capitals. */
    internal fun fold(text: String): String = text.composed().let { t -> CharArray(t.length) { folded(t, it) }.concatToString() }

    /** The character of [t] at [i] as it is compared. So a long text can be looked through without a copy. */
    private fun folded(t: String, i: Int): Char {
        val c = t[i]
        return when {
            isSimple(c) -> small(c)
            c in '\uFF01'..'\uFF5E' -> small(c - 0xFEE0)
            // The one capital whose small letter is two characters.
            c == '\u0130' -> c
            c.isLowSurrogate() && i > 0 && t[i - 1].isHighSurrogate() -> Character.lowSurrogate(Character.toLowerCase(Character.toCodePoint(t[i - 1], c)))
            else -> c.lowercaseChar()
        }
    }

    private fun small(c: Char) = if (c in 'A'..'Z') c + 32 else c

    /** Nearly every letter of most texts: only A to Z have capitals here. Those of East Asia have none, and Android takes its time to say so. */
    @Suppress("NOTHING_TO_INLINE")
    private inline fun isSimple(c: Char) = c < '\u0080' || c in '\u2E80'..'\uA63F' || c in '\uAC00'..'\uD7FF'

    private const val LEADS = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ"
    private const val VOWELS = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ"
    /** A space for none. */
    private const val TAILS = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ"
    /**
     * Consonants of two keys, by their distance from ㄱ. Keyboards make one letter of them when no vowel comes in between, so "ㄳ" can be the
     * beginning of "감사".
     */
    private val PAIRS = arrayOfNulls<String>('ㅎ' - 'ㄱ' + 1).also { pairs ->
        for (p in listOf("ㄳㄱㅅ", "ㄵㄴㅈ", "ㄶㄴㅎ", "ㄺㄹㄱ", "ㄻㄹㅁ", "ㄼㄹㅂ", "ㄽㄹㅅ", "ㄾㄹㅌ", "ㄿㄹㅍ", "ㅀㄹㅎ", "ㅄㅂㅅ")) pairs[p[0] - 'ㄱ'] = p.drop(1)
    }
    /** Vowels that become another one with one more key. */
    private val GROWING = mapOf('ㅗ' to "ㅘㅙㅚ", 'ㅜ' to "ㅝㅞㅟ", 'ㅡ' to "ㅢ")

    private fun isConsonant(c: Char) = c in 'ㄱ'..'ㅎ'
    private fun isSyllable(c: Char) = c in '가'..'힣'
    private fun lead(syllable: Char) = LEADS[(syllable - '가') / 588]
    private fun vowel(syllable: Char) = VOWELS[(syllable - '가') % 588 / 28]
    private fun tail(syllable: Char) = TAILS[(syllable - '가') % 28]
    private fun pair(c: Char): String? = if (isConsonant(c)) PAIRS[c - 'ㄱ'] else null

    /** Whether there is this consonant at [i], or a syllable that begins with it. */
    private fun begins(consonant: Char, t: String, i: Int): Boolean =
        i < t.length && (t[i] == consonant || isSyllable(t[i]) && lead(t[i]) == consonant)

    /**
     * Where something ends that begins at [i] and that [syllable] can still become with the next keys: "조" is on the way to "좌", "달" to
     * "닭" and "각" to "가구". -1 when it is something else.
     */
    private fun grown(syllable: Char, t: String, i: Int): Int {
        if (!isSyllable(syllable) || i >= t.length || !isSyllable(t[i]) || lead(t[i]) != lead(syllable)) return -1
        val vowel = vowel(syllable)
        val tail = tail(syllable)
        if (tail == ' ') return if (vowel(t[i]) == vowel || vowel(t[i]) in GROWING[vowel].orEmpty()) i + 1 else -1
        if (vowel(t[i]) != vowel) return -1
        if (tail(t[i]) == tail || pair(tail(t[i]))?.get(0) == tail) return i + 1
        // The last consonant can also be the first one of the next syllable.
        val pair = pair(tail)
        val stays = pair?.get(0) ?: ' '
        val goes = pair?.get(1) ?: tail
        return if (tail(t[i]) == stays && i + 1 < t.length && isSyllable(t[i + 1]) && lead(t[i + 1]) == goes) i + 2 else -1
    }

    /** Where the match of [w] ends that begins at [start], or -1. [w] is folded, [t] composed. */
    internal fun end(w: String, t: String, start: Int): Int {
        var i = start
        for (k in w.indices) {
            val c = w[k]
            if (i < t.length && folded(t, i) == c) {
                i++
                continue
            }
            // Only Korean letters can stand for something else.
            if (c < 'ㄱ') return -1
            val pair = pair(c)
            i = when {
                pair != null -> if (begins(pair[0], t, i) && begins(pair[1], t, i + 1)) i + 2 else -1
                isConsonant(c) && c in LEADS && begins(c, t, i) -> i + 1
                else -> if (k == w.length - 1) grown(c, t, i) else -1
            }
            if (i < 0) return -1
        }
        return i
    }

    /** The first place in [t] that [w] stands for, or null. [w] is folded, [t] composed. */
    internal fun locate(w: String, t: String): IntRange? {
        if (w.isEmpty()) return null
        val first = w[0]
        val capital = if (first in 'a'..'z') first - 32 else first
        // A letter that only stands for itself rules out most places at once.
        val isOpen = isConsonant(first) || w.length == 1 && isSyllable(first)
        val letters = CharArray(minOf(LETTERS_AT_ONCE, t.length))
        var from = 0
        while (from + w.length <= t.length) {
            val count = minOf(letters.size, t.length - from)
            t.toCharArray(letters, 0, from, from + count)
            for (k in 0 until count) {
                val c = letters[k]
                if (c != first && c != capital && !isOpen && (isSimple(c) || folded(t, from + k) != first)) continue
                val end = end(w, t, from + k)
                if (end >= 0) return from + k until end
            }
            from += count
        }
        return null
    }
}

/**
 * What somebody looks for, taken apart once for all the items it is compared with. Their texts have to be [composed]. With the day it is [today],
 * words can also stand for a kind of item or for days (§16.7). [firstDay]: the day a week begins with, 1 for Monday.
 */
class SearchQuery(text: String, today: LocalDate? = null, firstDay: Int = 1) {
    /** [tag]: without the # that keywords show in front. */
    private class Word(val text: String) {
        val tag = if (text.length > 1 && text[0] == '#') text.drop(1) else text
    }

    private class Term(val words: List<Word>, val meaning: SearchTerm)

    private val terms: List<Term>
    private val words: List<Word>
    private val whole: Word
    val isEmpty: Boolean get() = words.isEmpty()

    init {
        val parts = text.map { if (GroupRules.isSpace(it.code)) ' ' else it }.joinToString("").split(' ').filter { it.isNotEmpty() }
        val meanings = if (today != null) Meaning.terms(parts, today, firstDay) else parts.map { SearchTerm(listOf(it)) }
        terms = meanings.map { it.copy(words = it.words.map(Search::fold)) }.distinct().map { Term(it.words.map(::Word), it) }
        words = terms.flatMap { it.words }
        whole = Word(Search.fold(parts.joinToString(" ")))
    }

    /**
     * How well an item fits: 0 when a keyword is exactly this, 1 when one begins with it, 2 when every word is in one of its keywords or
     * fields, 3 when some words only fit by what they mean, null when it does not. Results come in this order, and within it as usual.
     * [kinds] and the [day] of the item are only asked for when a word can mean one.
     */
    fun rank(keywords: List<String>, fields: List<String>, kinds: () -> Set<ItemKind> = { emptySet() }, day: () -> LocalDate? = { null }): Int? {
        if (isEmpty) return null
        if (keywords.any { Search.fold(it) == whole.tag }) return 0
        if (keywords.any { Search.end(whole.tag, it, 0) >= 0 }) return 1
        var byMeaning = false
        for (term in terms) {
            if (term.words.all { w -> keywords.any { Search.locate(w.tag, it) != null } || fields.any { Search.locate(w.text, it) != null } }) continue
            val means = term.meaning
            if (means.kind?.let { it in kinds() } != true && means.days?.let { days -> day()?.let { it in days } } != true) return null
            byMeaning = true
        }
        return if (byMeaning) 3 else 2
    }

    /** Whether this keyword is one that was looked for. */
    fun finds(keyword: String): Boolean = words.any { Search.locate(it.tag, keyword) != null }

    /** Where the first word that is in [text] stands there, or null when none is. */
    fun firstIn(text: String): IntRange? = words.firstNotNullOfOrNull { Search.locate(it.text, text) }
}
