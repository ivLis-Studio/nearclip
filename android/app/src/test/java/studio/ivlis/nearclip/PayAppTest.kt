package studio.ivlis.nearclip

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Test
import studio.ivlis.nearclip.ui.PayApp

/** The entries for sending money that the menu of a text begins with (DESIGN §12.6). */
class PayAppTest {
    private fun offers(text: String, apps: List<PayApp>) = PayApp.offers(text, apps).map { (app, account) -> "${app.name} ${account.bankName} ${account.number}" }

    @Test
    fun everyAccountComesWithEachAppThatIsInstalled() {
        val text = "회비는 신한은행 110-234-567890\n안 되면 카카오뱅크 3333-01-2345678"
        assertEquals(
            listOf("TOSS 신한 110-234-567890", "KAKAO_PAY 신한 110-234-567890", "TOSS 카카오뱅크 3333-01-2345678", "KAKAO_PAY 카카오뱅크 3333-01-2345678"),
            offers(text, PayApp.entries),
        )
        assertEquals(listOf("KAKAO_PAY 신한 110-234-567890", "KAKAO_PAY 카카오뱅크 3333-01-2345678"), offers(text, listOf(PayApp.KAKAO_PAY)))
        assertEquals(emptyList<String>(), offers(text, emptyList()))
        assertEquals(emptyList<String>(), offers("금요일 2시, 북문 1번 출구", PayApp.entries))
    }
}
