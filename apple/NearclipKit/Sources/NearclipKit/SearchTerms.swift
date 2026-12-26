import Foundation

/// A day of the calendar everybody uses, whatever the time zone. Counted from 1970, so that days can be compared and added to.
struct CivilDay: Hashable, Comparable, Strideable, Sendable {
    var number: Int

    init(number: Int) { self.number = number }

    /// nil when there is no such day.
    init?(_ year: Int, _ month: Int, _ day: Int) {
        guard (1...12).contains(month), day >= 1 else { return nil }
        // Years begin in March here, so that a leap day is the last one.
        let y = month <= 2 ? year - 1 : year, era = (y >= 0 ? y : y - 399) / 400, m = (month + 9) % 12
        let ofEra = (y - era * 400) * 365 + (y - era * 400) / 4 - (y - era * 400) / 100 + (153 * m + 2) / 5 + day - 1
        number = era * 146_097 + ofEra - 719_468
        guard self.month == month, self.day == day else { return nil }
    }

    init(_ date: Date, in calendar: Calendar) {
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        self = CivilDay(c.year ?? 1970, c.month ?? 1, c.day ?? 1) ?? CivilDay(number: 0)
    }

    private var parts: (year: Int, month: Int, day: Int) {
        let z = number + 719_468, era = (z >= 0 ? z : z - 146_096) / 146_097, ofEra = z - era * 146_097
        let y = (ofEra - ofEra / 1460 + ofEra / 36_524 - ofEra / 146_096) / 365, ofYear = ofEra - (365 * y + y / 4 - y / 100), m = (5 * ofYear + 2) / 153
        return (y + era * 400 + (m < 10 ? 0 : 1), m < 10 ? m + 3 : m - 9, ofYear - (153 * m + 2) / 5 + 1)
    }

    var year: Int { parts.year }
    var month: Int { parts.month }
    var day: Int { parts.day }
    /// 1 = Monday.
    var weekday: Int { ((number + 3) % 7 + 7) % 7 + 1 }
    /// "2026-12-24"
    var iso: String { String(format: "%04d-%02d-%02d", year, month, day) }

    init?(iso: String) {
        let p = iso.split(separator: "-").compactMap { Int($0) }
        guard p.count == 3, let day = CivilDay(p[0], p[1], p[2]) else { return nil }
        self = day
    }

    static func < (a: CivilDay, b: CivilDay) -> Bool { a.number < b.number }
    func distance(to other: CivilDay) -> Int { other.number - number }
    func advanced(by n: Int) -> CivilDay { CivilDay(number: number + n) }

    /// The moment it begins at in a time zone.
    func start(in calendar: Calendar) -> Int64 {
        let date = calendar.date(from: DateComponents(year: year, month: month, day: day)) ?? .distantPast
        return Int64(date.timeIntervalSince1970 * 1000)
    }
}

/// Words and phrases of a search that mean a kind of item or days (PROTOCOL.md §16.7; spec/meaning.py is the reference, spec/meaning.json the
/// cases every app passes). In all languages at once: people search in the language they think in, and not always in the one of the app.
struct SearchTerm: Equatable, Sendable {
    enum Meaning: Equatable, Sendable { case kind(TextKind), days(ClosedRange<CivilDay>) }
    var words: [String]
    var meaning: Meaning?

    /// The longest phrase of the lists has four words.
    private static let most = 4

    private static let kinds = lists([
        TextKind.link: "링크, 웹사이트, link, links, url, urls, リンク, 链接, 網址, 网址, 連結, enlace, enlaces",
        .image: "이미지, 사진, 그림, image, images, photo, photos, picture, pictures, screenshot, screenshots, 스크린샷, 캡처, 画像, 写真, 图片, 照片, 截图, 圖片, 相片, 截圖, imagen, imágenes, foto, fotos, captura, capturas, bild, bilder",
        .color: "색상, 색깔, 컬러, color, colors, colour, colours, 色, カラー, 颜色, 顏色, colores, farbe, farben",
        .email: "이메일, 이메일 주소, 메일, 메일 주소, email, emails, e-mail, e-mails, email address, mail, メール, メールアドレス, 邮箱, 邮件, 电子邮件, 電郵, 信箱, 電子郵件, correo, correos, correo electrónico, e-mail-adresse",
        .phone: "전화, 전화번호, 전화 번호, 연락처, 휴대폰, 휴대폰 번호, 핸드폰, 핸드폰 번호, 폰번호, phone, phones, phone number, phone numbers, telephone, 電話, 電話番号, 电话, 电话号码, 手机号, 電話號碼, 手機號碼, teléfono, teléfonos, número de teléfono, telefon, telefonnummer, telefonnummern, handynummer",
        .address: "주소, address, addresses, 住所, 地址, dirección, direcciones, adresse, adressen",
        .date: "날짜, 일정, date, dates, 日付, 日期, fecha, fechas, datum",
        .account: "계좌, 계좌번호, 계좌 번호, 은행 계좌, bank account, account number, iban, 口座, 口座番号, 银行账号, 銀行帳號, cuenta bancaria, número de cuenta, kontonummer, bankverbindung",
    ])

    private enum Name: Hashable { case ago(Int), week(Int), month(Int), weekday(Int) }

    private static let days = lists([
        Name.ago(0): "오늘, today, 今日, 今天, hoy, heute",
        .ago(1): "어제, yesterday, 昨日, 昨天, ayer, gestern",
        .ago(2): "그저께, 그제, 엊그제, day before yesterday, 一昨日, おととい, 前天, anteayer, vorgestern",
        .week(0): "이번 주, 이번주, 금주, this week, 今週, 本周, 这周, 本週, 這週, esta semana, diese woche",
        .week(1): "지난 주, 지난주, 저번 주, 저번주, last week, 先週, 上周, 上週, semana pasada, la semana pasada, letzte woche",
        .month(0): "이번 달, 이번달, this month, 今月, 本月, 这个月, 這個月, este mes, diesen monat, dieser monat",
        .month(1): "지난 달, 지난달, 저번 달, 저번달, last month, 先月, 上个月, 上個月, mes pasado, el mes pasado, letzten monat, letzter monat",
        .weekday(1): "월요일, monday, 月曜日, 月曜, 星期一, 周一, 週一, lunes, montag",
        .weekday(2): "화요일, tuesday, 火曜日, 火曜, 星期二, 周二, 週二, martes, dienstag",
        .weekday(3): "수요일, wednesday, 水曜日, 水曜, 星期三, 周三, 週三, miércoles, mittwoch",
        .weekday(4): "목요일, thursday, 木曜日, 木曜, 星期四, 周四, 週四, jueves, donnerstag",
        .weekday(5): "금요일, friday, 金曜日, 金曜, 星期五, 周五, 週五, viernes, freitag",
        .weekday(6): "토요일, saturday, 土曜日, 土曜, 星期六, 周六, 週六, sábado, samstag, sonnabend",
        .weekday(7): "일요일, sunday, 日曜日, 日曜, 星期日, 星期天, 周日, 週日, domingo, sonntag",
    ])

    private static func lists<T>(_ all: [T: String]) -> [String: T] {
        Dictionary(all.flatMap { meaning, line in line.components(separatedBy: ", ").map { (HistorySearch.fold($0), meaning) } }, uniquingKeysWith: { a, _ in a })
    }

    /// The words of a search, where the words of a phrase that means something are together. The longest phrase counts. first: the
    /// day a week begins with, from 1 for Monday to 7.
    static func terms(_ words: [String], today: CivilDay, first: Int) -> [SearchTerm] {
        var out: [SearchTerm] = [], left = words[...]
        while !left.isEmpty {
            let found = (1...min(most, left.count)).reversed().lazy.compactMap { n -> SearchTerm? in
                meaning(of: HistorySearch.fold(left.prefix(n).joined(separator: " ")), today: today, first: first).map { SearchTerm(words: Array(left.prefix(n)), meaning: $0) }
            }.first ?? SearchTerm(words: [left.first!], meaning: nil)
            out.append(found)
            left = left.dropFirst(found.words.count)
        }
        return out
    }

    private static func meaning(of phrase: String, today: CivilDay, first: Int) -> Meaning? {
        if let kind = kinds[phrase] { return .kind(kind) }
        switch days[phrase] {
        case .ago(let n): return .days(today.advanced(by: -n)...today.advanced(by: -n))
        case .week(let n):
            let start = today.advanced(by: -((today.weekday - first + 7) % 7) - 7 * n)
            return .days(start...start.advanced(by: 6))
        case .month(let n): return .days(month(before: today, by: n))
        case .weekday(let day):
            // The last such day. Today counts.
            let last = today.advanced(by: -((today.weekday - day + 7) % 7))
            return .days(last...last)
        case nil: break
        }
        if let day = TextTools.day(in: phrase, today: today) { return .days(day...day) }
        // "12월": the last one that has begun.
        guard let end = phrase.last, end == "월" || end == "月", (2...3).contains(phrase.count), phrase.utf8.first.map({ (48...57).contains($0) }) == true,
              let month = Int(phrase.dropLast()), (1...12).contains(month) else { return nil }
        return .days(Self.month(before: today, by: (today.month - month + 12) % 12))
    }

    private static func month(before day: CivilDay, by n: Int) -> ClosedRange<CivilDay> {
        let m = day.year * 12 + day.month - 1 - n
        return CivilDay(m / 12, m % 12 + 1, 1)!...CivilDay((m + 1) / 12, (m + 1) % 12 + 1, 1)!.advanced(by: -1)
    }
}
