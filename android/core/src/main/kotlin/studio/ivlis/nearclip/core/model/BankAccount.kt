package studio.ivlis.nearclip.core.model

import java.net.URLEncoder

/**
 * An account at a Korean bank, as it stands in a text, to send money to (PROTOCOL §17.1). spec/kinds.py is the reference; spec/kinds.json holds the cases every
 * phone app must pass. [bank]: the code that the banks use among themselves, "088" for 신한. [number]: as it is written, with its hyphens.
 */
data class BankAccount(val bank: String, val number: String) {
    val digits: String get() = number.replace("-", "")
    /** What Toss calls the bank. With "국민은행" or "K뱅크" its page stays empty. */
    val bankName: String get() = BANKS[bank]?.name ?: bank

    /** The pages for sending money, with the bank and the number filled in. */
    val tossLink: String get() = "supertoss://send?bank=${URLEncoder.encode(bankName, "UTF-8")}&accountNo=$digits&origin=qr"
    val kakaoPayLink: String get() = "https://link.kakaopay.com/t/money/to/bank?bank_code=$bank&bank_account_number=$digits"

    /**
     * How people write the name of a bank. [clear] means the bank wherever it stands. [short] is an everyday word, too, and only counts right before or after the
     * number.
     */
    private class Bank(val name: String, clear: String, short: String = "") {
        private val names = "(?:$clear" + (if (short.isEmpty()) "" else "|(?<!$LETTER)(?:$short)(?!$LETTER)") + ")"
        val before = Regex("$names$GAP\\z")
        val after = Regex("$GAP$names")
        val anywhere = Regex(clear)
    }

    companion object {
        private const val LETTER = "[가-힣A-Za-z]"
        /** "신한은행 110-234-567890", "[신한] 110-234-567890", "110-234-567890 (신한)" */
        private const val GAP = "[ \\t\\r\\n:;,.()|/\\\\\\[\\]-]{0,4}"
        private const val MOST = 3
        private val BANKS = mapOf(
            "002" to Bank("산업", "KDB산업(?:은행)?|산업은행", "산업|KDB"),
            "003" to Bank("기업", "IBK기업(?:은행)?|기업은행", "기업|IBK"),
            "004" to Bank("국민", "KB국민(?:은행)?|국민은행", "국민|KB"),
            "007" to Bank("수협", "(?:Sh)?수협(?:은행)?"),
            "011" to Bank("농협", "(?:NH)?농협(?:은행)?", "NH"),
            "020" to Bank("우리", "우리은행", "우리"),
            "023" to Bank("SC제일", "SC제일(?:은행)?|제일은행", "제일|SC"),
            "027" to Bank("씨티", "한국씨티(?:은행)?|씨티은행", "씨티"),
            "031" to Bank("대구", "iM뱅크|아이엠뱅크|DGB대구(?:은행)?|대구은행", "대구|iM"),
            "032" to Bank("부산", "BNK부산(?:은행)?|부산은행", "부산"),
            "034" to Bank("광주", "광주은행", "광주"),
            "035" to Bank("제주", "제주은행", "제주"),
            "037" to Bank("전북", "전북은행", "전북"),
            "039" to Bank("경남", "BNK경남(?:은행)?|경남은행", "경남"),
            "045" to Bank("새마을", "새마을금고", "새마을|MG"),
            "048" to Bank("신협", "신협"),
            "071" to Bank("우체국", "우체국(?! ?(?:택배|등기|소포|쇼핑))"),
            "081" to Bank("하나", "KEB하나(?:은행)?|하나은행", "하나|KEB"),
            "088" to Bank("신한", "신한은행", "신한"),
            "089" to Bank("케이뱅크", "케이뱅크|K뱅크|케뱅"),
            "090" to Bank("카카오뱅크", "카카오뱅크|카뱅", "카카오"),
            "092" to Bank("토스뱅크", "토스뱅크|토뱅", "토스"),
        )

        /**
         * The accounts in a short text, in reading order and at most three. The bank is the one right before or after the number, or else the only one that the text
         * names.
         */
        fun find(text: String): List<BankAccount> {
            val rest = TextKinds.withoutPhoneNumbers(TextKinds.short(text) ?: return emptyList())
            val named by lazy { BANKS.filterValues { it.anywhere.containsMatchIn(rest) }.keys }
            val out = LinkedHashSet<BankAccount>()
            val order = compareBy<Pair<Int, String>>({ it.first }, { it.second })
            var taken = 0
            for (number in TextKinds.accountNumbers(rest)) {
                // The name behind a number belongs to it, and not to the next one. Of two names the one closer to the number counts.
                val front = rest.substring(0, number.range.first)
                val before = BANKS.mapNotNull { (code, bank) -> bank.before.find(front, taken)?.let { it.range.first to code } }.maxWithOrNull(order)
                val after = if (before != null) null
                    else BANKS.mapNotNull { (code, bank) -> bank.after.matchAt(rest, number.range.last + 1)?.let { it.range.last + 1 to code } }.minWithOrNull(order)
                if (after != null) taken = after.first
                val bank = (before ?: after)?.second ?: named.singleOrNull() ?: continue
                out.add(BankAccount(bank, number.value))
            }
            return out.take(MOST)
        }
    }
}
