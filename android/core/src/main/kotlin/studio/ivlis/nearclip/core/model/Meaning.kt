package studio.ivlis.nearclip.core.model

import java.time.DateTimeException
import java.time.LocalDate
import java.time.YearMonth
import java.time.chrono.ChronoLocalDate

/** Words of a search that stand together, and what they mean: a [kind] of item, or some [days]. Neither: only what they say. */
data class SearchTerm(val words: List<String>, val kind: ItemKind? = null, val days: ClosedRange<ChronoLocalDate>? = null)

/**
 * The words and phrases of a search that mean a kind of item or a day (PROTOCOL §16.7), in all languages of the app at once: people search in the
 * language they think in. spec/meaning.py is the reference; spec/meaning.json holds the cases every implementation must pass.
 */
object Meaning {
    internal enum class Day { TODAY, YESTERDAY, BEFORE, WEEK, LAST_WEEK, MONTH, LAST_MONTH, MONDAY, TUESDAY, WEDNESDAY, THURSDAY, FRIDAY, SATURDAY, SUNDAY }

    internal val WORDS = mapOf(
        ItemKind.LINK to "링크, 웹사이트, link, links, url, urls, リンク, 链接, 網址, 网址, 連結, enlace, enlaces",
        ItemKind.IMAGE to "이미지, 사진, 그림, image, images, photo, photos, picture, pictures, screenshot, screenshots, 스크린샷, 캡처, 画像, 写真, 图片, 照片, 截图, 圖片, 相片, 截圖, imagen, imágenes, foto, fotos, captura, capturas, bild, bilder",
        ItemKind.COLOR to "색상, 색깔, 컬러, color, colors, colour, colours, 色, カラー, 颜色, 顏色, colores, farbe, farben",
        ItemKind.EMAIL to "이메일, 이메일 주소, 메일, 메일 주소, email, emails, e-mail, e-mails, email address, mail, メール, メールアドレス, 邮箱, 邮件, 电子邮件, 電郵, 信箱, 電子郵件, correo, correos, correo electrónico, e-mail-adresse",
        ItemKind.PHONE to "전화, 전화번호, 전화 번호, 연락처, 휴대폰, 휴대폰 번호, 핸드폰, 핸드폰 번호, 폰번호, phone, phones, phone number, phone numbers, telephone, 電話, 電話番号, 电话, 电话号码, 手机号, 電話號碼, 手機號碼, teléfono, teléfonos, número de teléfono, telefon, telefonnummer, telefonnummern, handynummer",
        ItemKind.ADDRESS to "주소, address, addresses, 住所, 地址, dirección, direcciones, adresse, adressen",
        ItemKind.DATE to "날짜, 일정, date, dates, 日付, 日期, fecha, fechas, datum",
        ItemKind.ACCOUNT to "계좌, 계좌번호, 계좌 번호, 은행 계좌, bank account, account number, iban, 口座, 口座番号, 银行账号, 銀行帳號, cuenta bancaria, número de cuenta, kontonummer, bankverbindung",
    )
    internal val DAYS = mapOf(
        Day.TODAY to "오늘, today, 今日, 今天, hoy, heute",
        Day.YESTERDAY to "어제, yesterday, 昨日, 昨天, ayer, gestern",
        Day.BEFORE to "그저께, 그제, 엊그제, day before yesterday, 一昨日, おととい, 前天, anteayer, vorgestern",
        Day.WEEK to "이번 주, 이번주, 금주, this week, 今週, 本周, 这周, 本週, 這週, esta semana, diese woche",
        Day.LAST_WEEK to "지난 주, 지난주, 저번 주, 저번주, last week, 先週, 上周, 上週, semana pasada, la semana pasada, letzte woche",
        Day.MONTH to "이번 달, 이번달, this month, 今月, 本月, 这个月, 這個月, este mes, diesen monat, dieser monat",
        Day.LAST_MONTH to "지난 달, 지난달, 저번 달, 저번달, last month, 先月, 上个月, 上個月, mes pasado, el mes pasado, letzten monat, letzter monat",
        Day.MONDAY to "월요일, monday, 月曜日, 月曜, 星期一, 周一, 週一, lunes, montag",
        Day.TUESDAY to "화요일, tuesday, 火曜日, 火曜, 星期二, 周二, 週二, martes, dienstag",
        Day.WEDNESDAY to "수요일, wednesday, 水曜日, 水曜, 星期三, 周三, 週三, miércoles, mittwoch",
        Day.THURSDAY to "목요일, thursday, 木曜日, 木曜, 星期四, 周四, 週四, jueves, donnerstag",
        Day.FRIDAY to "금요일, friday, 金曜日, 金曜, 星期五, 周五, 週五, viernes, freitag",
        Day.SATURDAY to "토요일, saturday, 土曜日, 土曜, 星期六, 周六, 週六, sábado, samstag, sonnabend",
        Day.SUNDAY to "일요일, sunday, 日曜日, 日曜, 星期日, 星期天, 周日, 週日, domingo, sonntag",
    )
    private val KIND = byWord(WORDS)
    private val DAY = byWord(DAYS)
    private val MONTH = Regex("(1[0-2]|0?[1-9])[월月]")
    /** The longest phrase of the lists has four words. */
    private const val MOST = 4
    /** A date without a year is looked for in this one and the eight before: February 29 is not in every year. */
    private const val YEARS = 9

    private fun <T> byWord(lists: Map<T, String>): Map<String, T> = lists.flatMap { (what, words) -> words.split(", ").map { Search.fold(it) to what } }.toMap()

    /** [words] taken together where they mean something. The longest phrase counts. [firstDay]: the day a week begins with, 1 for Monday. */
    fun terms(words: List<String>, today: LocalDate, firstDay: Int): List<SearchTerm> {
        val out = ArrayList<SearchTerm>()
        var i = 0
        while (i < words.size) {
            val term = (minOf(MOST, words.size - i) downTo 1).firstNotNullOfOrNull { n -> meant(words.subList(i, i + n), today, firstDay) } ?: SearchTerm(listOf(words[i]))
            out.add(term)
            i += term.words.size
        }
        return out
    }

    private fun meant(words: List<String>, today: LocalDate, firstDay: Int): SearchTerm? {
        val phrase = Search.fold(words.joinToString(" "))
        KIND[phrase]?.let { return SearchTerm(words, it) }
        return days(phrase, today, firstDay)?.let { SearchTerm(words, days = it) }
    }

    /** The days that a phrase means, or null. */
    private fun days(phrase: String, today: LocalDate, firstDay: Int): ClosedRange<ChronoLocalDate>? = when (val day = DAY[phrase]) {
        null -> date(phrase, today)
        Day.TODAY, Day.YESTERDAY, Day.BEFORE -> only(today.minusDays(day.ordinal.toLong()))
        Day.WEEK, Day.LAST_WEEK -> {
            val start = today.minusDays((today.dayOfWeek.value - firstDay).mod(7) + if (day == Day.LAST_WEEK) 7L else 0L)
            start..start.plusDays(6)
        }
        Day.MONTH, Day.LAST_MONTH -> month(today, if (day == Day.MONTH) 0 else 1)
        // The last such day. Today counts.
        else -> only(today.minusDays((today.dayOfWeek.value - (day.ordinal - Day.MONDAY.ordinal + 1)).mod(7).toLong()))
    }

    private fun only(day: LocalDate): ClosedRange<ChronoLocalDate> = day..day

    /** The month that is so many months before the one of a day. */
    private fun month(today: LocalDate, back: Int): ClosedRange<ChronoLocalDate> = YearMonth.from(today).minusMonths(back.toLong()).let { it.atDay(1)..it.atEndOfMonth() }

    /** A date (§13.7) or a month in a phrase that is nothing else. Without a year it is the last one that has begun. */
    private fun date(phrase: String, today: LocalDate): ClosedRange<ChronoLocalDate>? {
        if (phrase.none { it in '0'..'9' }) return null
        for (pattern in TextTools.DATES) {
            val (year, month, day) = pattern.parts(pattern.regex.matchEntire(phrase) ?: continue)
            val years = if (year != null) listOf(year) else List(YEARS) { today.year - it }
            return years.firstNotNullOfOrNull { y ->
                try { LocalDate.of(y, month, day).takeIf { year != null || it <= today } } catch (_: DateTimeException) { null }
            }?.let(::only)
        }
        val m = MONTH.matchEntire(phrase) ?: return null
        return month(today, (today.monthValue - m.groupValues[1].toInt()).mod(12))
    }
}
