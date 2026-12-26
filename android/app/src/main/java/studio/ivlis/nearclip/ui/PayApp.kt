package studio.ivlis.nearclip.ui

import android.content.Context
import android.content.Intent
import androidx.annotation.StringRes
import androidx.core.net.toUri
import studio.ivlis.nearclip.R
import studio.ivlis.nearclip.core.model.BankAccount

/** The apps that send money to an account in a text (DESIGN §12.6, PROTOCOL §17.1), in the order of the menu. The manifest has their packages, too. */
enum class PayApp(val packageName: String, @param:StringRes val label: Int, private val link: (BankAccount) -> String) {
    TOSS("viva.republica.toss", R.string.pay_toss, BankAccount::tossLink),
    KAKAO_PAY("com.kakao.talk", R.string.pay_kakao, BankAccount::kakaoPayLink);

    fun isInstalled(context: Context): Boolean = runCatching { context.packageManager.getApplicationInfo(packageName, 0).enabled }.getOrDefault(false)

    /**
     * Opens it with the bank and the number filled in. Nobody else gets a link of its own scheme. One on the web leads into the app by itself, and to a page in the
     * browser where somebody has turned that off.
     */
    fun open(context: Context, account: BankAccount): Boolean = try {
        val page = link(account).toUri()
        context.startActivity(Intent(Intent.ACTION_VIEW, page).setPackage(packageName.takeIf { page.scheme != "https" }))
        true
    } catch (_: Exception) {
        false
    }

    companion object {
        /** What the menu of a text offers: every account with each of these apps, in the order of the text. */
        fun offers(text: String, apps: List<PayApp>): List<Pair<PayApp, BankAccount>> = BankAccount.find(text).flatMap { account -> apps.map { it to account } }
    }
}
