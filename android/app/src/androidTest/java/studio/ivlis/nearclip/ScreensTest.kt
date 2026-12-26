package studio.ivlis.nearclip

import android.app.LocaleManager
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.net.Uri
import android.os.Build
import android.os.LocaleList
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.After
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import studio.ivlis.nearclip.core.engine.NearclipEngine
import studio.ivlis.nearclip.core.engine.NearclipEngine.Filling
import studio.ivlis.nearclip.core.model.AutoFolder
import studio.ivlis.nearclip.core.model.ItemKind
import studio.ivlis.nearclip.core.model.Platform
import studio.ivlis.nearclip.core.pairing.PairingUri
import studio.ivlis.nearclip.core.store.FileStore
import studio.ivlis.nearclip.core.store.Store
import studio.ivlis.nearclip.ui.MainActivity
import studio.ivlis.nearclip.ui.Routes
import studio.ivlis.nearclip.ui.SendActivity
import java.io.File
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale
import java.util.UUID

/**
 * Pictures of every screen that 1.9 and 1.10 change (DESIGN §11, §12), in Korean and English, light and dark, for somebody to look at. They are in the folder of
 * [shot]. It is also a walk through all of these screens. Before Android 13 an app has the language of the phone, so there it is one.
 */
@RunWith(AndroidJUnit4::class)
class ScreensTest : WithComputer() {
    /** What is in the history, from the newest item to the oldest. */
    private class Words(
        val meeting: String, val shopping: String, val phone: String, val account: String, val link: String, val driver: String, val receipt: String, val slip: String, val search: String,
        val notes: String, val browser: String, val colors: String, val receipts: String, val receiptWord: String, val office: String,
    )

    private val korean = Words(
        "금요일 2시, 북문 1번 출구", "우유, 달걀, 식빵, 사과 6개", "숙소 사장님\n010-0732-1180", "회비 통장\n100-20-304050 신하루", "https://stay.example.com/rooms", "버스 기사님 010-0288-7714",
        "장보기 120,700원 (영수증 제출)", "이건 잘못 보냈어요", "어제 전화번호", "메모", "Safari", "색상", "영수증", "영수증", "회사 PC",
    )
    private val english = Words(
        "Friday 2 PM, north gate, Exit 1", "Milk, eggs, bread, six apples", "Front desk\n(415) 555-0186", "Team dues\nGB82 WEST 1234 5698 7654 32", "https://stay.example.com/rooms",
        "Bus driver (415) 555-0147", "Groceries $120.70 (receipt for expenses)", "This was not for everybody", "yesterday phone", "Notes", "Safari", "Colors", "Receipts", "receipt", "Office PC",
    )

    private val officeDir = File(context.cacheDir, "office-$stamp")
    private var office: NearclipEngine? = null
    private var spoken: Context = context
    private var folder = ""
    private var rules = emptyList<String>()
    private val canSpeak = Build.VERSION.SDK_INT >= 33

    @After
    fun asBefore() {
        for (id in rules) runtime.engine.setAutoFolder(AutoFolder(id))
        office?.shutdown()
        officeDir.deleteRecursively()
        shell("cmd uimode night no")
        if (canSpeak) context.getSystemService(LocaleManager::class.java).applicationLocales = LocaleList.getEmptyLocaleList()
    }

    override fun text(id: Int, vararg values: Any): String = spoken.getString(id, *values)

    /** It takes a moment for each long text. Otherwise the history of the computer is here before anybody can see that it comes. */
    @Volatile private var isSlow = false

    override fun diskOf(dir: File): Store = FileStore(dir).let { disk ->
        object : Store by disk {
            override fun readFile(name: String): ByteArray {
                if (isSlow) Thread.sleep(150)
                return disk.readFile(name)
            }
        }
    }

    /** A moment after the last change, so that nothing is moving any more. */
    private fun picture(name: String) {
        Thread.sleep(900)
        shot("$folder/$name")
    }

    @Test fun koreanAndLight() = pictures("ko", isDark = false)
    @Test fun koreanAndDark() = pictures("ko", isDark = true)
    @Test fun englishAndLight() = pictures("en", isDark = false)
    @Test fun englishAndDark() = pictures("en", isDark = true)

    private fun pictures(language: String, isDark: Boolean) {
        assumeTrue("the phone has its own language", canSpeak || language == "en")
        assumeTrue("there is no dark mode", !isDark || Build.VERSION.SDK_INT >= 29)
        folder = language + if (isDark) "-dark" else "-light"
        shell("cmd uimode night " + if (isDark) "yes" else "no")
        if (canSpeak) context.getSystemService(LocaleManager::class.java).applicationLocales = LocaleList.forLanguageTags(language)
        spoken = context.createConfigurationContext(Configuration(context.resources.configuration).apply { setLocale(Locale.forLanguageTag(language)) })
        val words = if (language == "ko") korean else english
        runtime.settings.update { it.copy(historyOfferClosed = false, stayConnected = true) }
        devices(words)
        joining()
        history(words)
        menus(words)
        rules(words)
        takingBack(words)
        others()
    }

    /** A computer with a history, and one with an older version. */
    private fun devices(words: Words) {
        val now = System.currentTimeMillis()
        fun yesterday(hour: Int) = LocalDate.now().minusDays(1).atTime(hour, 20).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
        val pc = testEngine(officeDir, words.office, Platform.WINDOWS, version = "1.8.0").also { office = it }
        computer.start()
        pc.start()
        pc.joinWithUri(PairingUri.parse(computer.createTicket().uri)!!)
        until("the computers are connected") { computer.state.value.onlineCount == 1 }
        computer.fill(
            listOf(
                Filling(now - 60_000, words.meeting, app = words.notes), Filling(now - 26 * 60_000, words.link, app = words.browser), Filling(now - 41 * 60_000, "#F2B705"),
                Filling(now - 64 * 60_000, words.shopping, app = words.notes), Filling(now - 72 * 60_000, words.receipt),
                Filling(yesterday(17), words.phone, src = pc.deviceId), Filling(yesterday(14), words.account, app = words.notes), Filling(yesterday(11), words.driver), Filling(yesterday(10), "#1F7A5C"),
                Filling(now - 9 * 86_400_000L, "#2F6DB5"),
            ) + List(1_500) { i -> Filling(now - 20 * 86_400_000L - i * 60_000L, "Line ${i + 1} of the log") } +
                List(20) { i -> Filling(now - 25 * 86_400_000L - i * 60_000L, "Page ${i + 1} of the report. ".repeat(200)) },
        )
        val made = listOf(
            AutoFolder(UUID.randomUUID().toString(), words.colors, now - 2, kinds = listOf(ItemKind.COLOR)),
            AutoFolder(UUID.randomUUID().toString(), words.receipts, now - 1, kinds = listOf(ItemKind.TEXT), words = listOf(words.receiptWord)),
        )
        made.forEach(computer::setAutoFolder)
        rules = made.map { it.id }
    }

    /** Asked by the page behind the code, and the earlier history that this device did not take along at first (§11.3, §11.10). */
    private fun joining() {
        runtime.engine.start()
        val link = Uri.parse(computer.createTicket().link)
        open(Intent(context, MainActivity::class.java).setAction(Intent.ACTION_VIEW).setData(link)) {
            waitUntil("nothing asks") { shows(text(R.string.pair)) }
            picture("01-pair")
            tap(text(R.string.pair))
            tap(text(R.string.done))
            waitUntil("the earlier history is not offered") { shows(text(R.string.history_get)) }
            picture("02-earlier-history")
        }
        open(MainActivity.routeIntent(context, Routes.MY_QR)) { picture("03-my-code") }
        open(MainActivity.routeIntent(context, Routes.SETTINGS)) {
            scrollTo(text(R.string.history_get))
            scroll()
            picture("04-settings-history")
        }
        open {
            isSlow = true
            tap(text(R.string.history_get))
            waitUntil("nothing comes") { (runtime.historyProgress.value?.received ?: 0) > 0 }
            shot("$folder/05-getting-the-history")
            waitUntil("nothing says that it is here", seconds = 60) { shows(text(R.string.history_got)) }
            picture("06-the-history-is-here")
            isSlow = false
        }
    }

    /** Folders that are closed, kinds and days, and what was copied around an item (§11.4, §11.5, §11.7). */
    private fun history(words: Words) {
        for (id in rules) computer.sortHistory(id)
        waitUntil("the folders are open") { runtime.settings.value.closedFolders.containsAll(listOf(words.colors, words.receipts)) }
        waitUntil("the folders are not filled") { runtime.engine.state.value.history.count { it.folder.isNotEmpty() } == 4 }
        open {
            waitUntil("the folders do not show") { shows(words.colors) && shows(words.receipts) }
            waitUntil("it says for ever that the history is here") { !shows(text(R.string.history_got)) }
            picture("10-history")
            openMenu(words.colors)
            picture("11-folder-menu")
            back()
            tap(words.colors)
            picture("12-folder-open")
            tap(words.colors)
            tap(text(R.string.filter_button))
            picture("13-filters")
            tap(text(R.string.kind_phone))
            tap(text(R.string.filter_button))
            waitUntil("the menu does not open") { shows(text(R.string.filter_any_kind)) }
            scrollTo(text(R.string.yesterday))
            picture("14-filters-below")
            tap(text(R.string.yesterday))
            picture("15-filtered")
            for (chip in listOf(R.string.kind_phone, R.string.yesterday)) tap(text(R.string.filter_remove, text(chip)))
            type(words.search)
            waitUntil("the search finds nothing") { row(words.driver) != null && row(words.meeting) == null }
            picture("16-search")
            hold(words.driver)
            picture("17-item-menu")
            tap(text(R.string.menu_more))
            picture("18-item-menu-more")
            scrollTo(text(R.string.show_around))
            tap(text(R.string.show_around))
            waitUntil("nothing leads back") { shows(text(R.string.around_back)) }
            shot("$folder/19-around")
        }
    }

    /** The menus of a link and of a pinned color, and one that takes the place of the first (§12.4). */
    private fun menus(words: Words) {
        open {
            hold(words.link.substringAfter("//"))
            picture("26-menu-of-a-link")
            back()
            tap(words.colors)
            hold("#F2B705", more = true)
            picture("27-menu-of-a-color")
            tap(text(R.string.copy_as))
            picture("28-copy-as")
            tap("rgb(242, 183, 5)")
            tap(words.colors)
        }
    }

    private fun back() = shell("input keyevent KEYCODE_BACK")

    /** The rules in the settings, and their editor (§11.4). */
    private fun rules(words: Words) {
        open(MainActivity.routeIntent(context, Routes.SETTINGS)) {
            scrollTo(text(R.string.sorting_new))
            picture("20-rules")
            tap(words.receipts)
            waitUntil("the rule does not open") { shows(text(R.string.sorting_edit)) }
            picture("21-rule")
            while (scroll()) Thread.sleep(300)
            picture("22-rule-below")
            tap(text(R.string.cancel))
            tap(text(R.string.sorting_new))
            waitUntil("there is no new rule") { shows(text(R.string.sorting_needs)) }
            picture("23-new-rule")
            tap(text(R.string.folder_none))
            picture("24-new-rule-folders")
            tap(words.colors)
            tap(text(R.string.filter_links))
            picture("25-new-rule-links")
        }
    }

    /** The notice after sending, the menu, and the notification (§11.11). */
    private fun takingBack(words: Words) {
        open {
            copy(words.slip)
            tap(text(R.string.send_clipboard))
            // To which device?
            if (happens { shows(text(R.string.transfer_all_devices)) }) tap(text(R.string.transfer_all_devices))
            waitUntil("it cannot be taken back") { shows(text(R.string.take_back_short)) }
            picture("30-sent")
            hold(words.slip, more = true)
            scrollTo(text(R.string.take_back))
            picture("31-take-back-in-the-menu")
            tap(text(R.string.take_back))
            waitUntil("nothing says that it worked") { shows(text(R.string.taken_back_old, words.office)) }
            picture("32-taken-back")
            goHome()
        }
        context.startActivity(
            Intent(context, SendActivity::class.java).setAction(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, words.slip + " (2)").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
        )
        waitUntil("it does not go out") { has(computer, words.slip + " (2)") }
        Thread.sleep(3_000)
        shell("cmd statusbar expand-notifications")
        picture("33-notification")
        shell("cmd statusbar collapse")
        runtime.engine.state.value.history.filter { it.text == words.slip + " (2)" }.forEach(::made)
    }

    private fun others() {
        open(MainActivity.routeIntent(context, Routes.DEVICES)) {
            picture("40-devices")
            tap(text(R.string.more_actions))
            tap(text(R.string.remove_device))
            picture("41-remove")
        }
    }
}
