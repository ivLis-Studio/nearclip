using System.Globalization;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>A word of a search, or the words of a phrase that stands for more than itself: for a kind of item, or for the days from one to another.</summary>
public sealed record SearchTerm(IReadOnlyList<string> Words, ItemKind? Kind = null, (DateOnly From, DateOnly To)? Days = null);

/// <summary>Words that mean something in a search (PROTOCOL.md §16.7; reference: spec/meaning.py, vectors: spec/meaning.json). In all languages at once: people search in the
/// language they think in, and not always in the one of the app.</summary>
public static partial class SearchMeaning
{
    /// <summary>The longest phrase has four words.</summary>
    const int MostWords = 4;

    static readonly Dictionary<string, ItemKind> Kinds = Table(
    [
        ("링크, 웹사이트, link, links, url, urls, リンク, 链接, 網址, 网址, 連結, enlace, enlaces",
            ItemKind.Link),
        ("이미지, 사진, 그림, image, images, photo, photos, picture, pictures, screenshot, screenshots, 스크린샷, 캡처, 画像, 写真, 图片, 照片, 截图, 圖片, 相片, 截圖, imagen, imágenes, foto, fotos, captura, capturas, bild, bilder",
            ItemKind.Image),
        ("색상, 색깔, 컬러, color, colors, colour, colours, 色, カラー, 颜色, 顏色, colores, farbe, farben",
            ItemKind.Color),
        ("이메일, 이메일 주소, 메일, 메일 주소, email, emails, e-mail, e-mails, email address, mail, メール, メールアドレス, 邮箱, 邮件, 电子邮件, 電郵, 信箱, 電子郵件, correo, correos, correo electrónico, e-mail-adresse",
            ItemKind.Email),
        ("전화, 전화번호, 전화 번호, 연락처, 휴대폰, 휴대폰 번호, 핸드폰, 핸드폰 번호, 폰번호, phone, phones, phone number, phone numbers, telephone, 電話, 電話番号, 电话, 电话号码, 手机号, 電話號碼, 手機號碼, teléfono, teléfonos, número de teléfono, telefon, telefonnummer, telefonnummern, handynummer",
            ItemKind.Phone),
        ("주소, address, addresses, 住所, 地址, dirección, direcciones, adresse, adressen",
            ItemKind.Address),
        ("날짜, 일정, date, dates, 日付, 日期, fecha, fechas, datum",
            ItemKind.Date),
        ("계좌, 계좌번호, 계좌 번호, 은행 계좌, bank account, account number, iban, 口座, 口座番号, 银行账号, 銀行帳號, cuenta bancaria, número de cuenta, kontonummer, bankverbindung",
            ItemKind.Account),
    ]);

    static readonly Dictionary<string, Func<DateOnly, int, (DateOnly, DateOnly)>> Days = Table<Func<DateOnly, int, (DateOnly, DateOnly)>>(
    [
        ("오늘, today, 今日, 今天, hoy, heute", (today, _) => Day(today)),
        ("어제, yesterday, 昨日, 昨天, ayer, gestern", (today, _) => Day(today.AddDays(-1))),
        ("그저께, 그제, 엊그제, day before yesterday, 一昨日, おととい, 前天, anteayer, vorgestern", (today, _) => Day(today.AddDays(-2))),
        ("이번 주, 이번주, 금주, this week, 今週, 本周, 这周, 本週, 這週, esta semana, diese woche", Week),
        ("지난 주, 지난주, 저번 주, 저번주, last week, 先週, 上周, 上週, semana pasada, la semana pasada, letzte woche", (today, first) => Week(today.AddDays(-7), first)),
        ("이번 달, 이번달, this month, 今月, 本月, 这个月, 這個月, este mes, diesen monat, dieser monat", (today, _) => Month(today, 0)),
        ("지난 달, 지난달, 저번 달, 저번달, last month, 先月, 上个月, 上個月, mes pasado, el mes pasado, letzten monat, letzter monat", (today, _) => Month(today, 1)),
        ("월요일, monday, 月曜日, 月曜, 星期一, 周一, 週一, lunes, montag", (today, _) => Day(Last(today, 1))),
        ("화요일, tuesday, 火曜日, 火曜, 星期二, 周二, 週二, martes, dienstag", (today, _) => Day(Last(today, 2))),
        ("수요일, wednesday, 水曜日, 水曜, 星期三, 周三, 週三, miércoles, mittwoch", (today, _) => Day(Last(today, 3))),
        ("목요일, thursday, 木曜日, 木曜, 星期四, 周四, 週四, jueves, donnerstag", (today, _) => Day(Last(today, 4))),
        ("금요일, friday, 金曜日, 金曜, 星期五, 周五, 週五, viernes, freitag", (today, _) => Day(Last(today, 5))),
        ("토요일, saturday, 土曜日, 土曜, 星期六, 周六, 週六, sábado, samstag, sonnabend", (today, _) => Day(Last(today, 6))),
        ("일요일, sunday, 日曜日, 日曜, 星期日, 星期天, 周日, 週日, domingo, sonntag", (today, _) => Day(Last(today, 7))),
    ]);

    static Dictionary<string, T> Table<T>((string Phrases, T Meaning)[] lines) =>
        lines.SelectMany(line => line.Phrases.Split(", ").Select(phrase => (Phrase: Search.Fold(phrase), line.Meaning))).ToDictionary(e => e.Phrase, e => e.Meaning);

    /// <summary>The words of a search, those of a phrase that means something together. The longest phrase counts.</summary>
    /// <param name="first">The day a week begins with, from 1 for Monday to 7.</param>
    public static IReadOnlyList<SearchTerm> Terms(IReadOnlyList<string> words, DateOnly today, int first)
    {
        var terms = new List<SearchTerm>();
        for (var at = 0; at < words.Count; at += terms[^1].Words.Count)
        {
            SearchTerm? term = null;
            for (var length = Math.Min(MostWords, words.Count - at); term is null && length > 0; length--)
            {
                var phrase = words.Skip(at).Take(length).ToArray();
                var folded = Search.Fold(string.Join(' ', phrase));
                if (Kinds.TryGetValue(folded, out var kind)) term = new(phrase, Kind: kind);
                else if ((Days.TryGetValue(folded, out var days) ? days(today, first) : Date(folded, today)) is { } range) term = new(phrase, Days: range);
            }
            terms.Add(term ?? new([words[at]]));
        }
        return terms;
    }

    /// <summary>1 for Monday to 7.</summary>
    static int Weekday(DateOnly day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;

    static (DateOnly, DateOnly) Day(DateOnly day) => (day, day);

    /// <summary>The last such day of a week. Today counts.</summary>
    static DateOnly Last(DateOnly today, int weekday) => today.AddDays(-((Weekday(today) - weekday + 7) % 7));

    static (DateOnly, DateOnly) Week(DateOnly day, int first)
    {
        var start = Last(day, first);
        return (start, start.AddDays(6));
    }

    /// <summary>The month that is this many before the one of a day.</summary>
    static (DateOnly, DateOnly) Month(DateOnly day, int back)
    {
        var start = new DateOnly(day.Year, day.Month, 1).AddMonths(-back);
        return (start, start.AddMonths(1).AddDays(-1));
    }

    [GeneratedRegex(@"\A(1[0-2]|0?[1-9])[월月]\z", RegexOptions.CultureInvariant)]
    private static partial Regex MonthAlone();

    /// <summary>A date (§13.7) or a month in a phrase that is nothing else. Without a year it is the last one that has begun.</summary>
    static (DateOnly, DateOnly)? Date(string phrase, DateOnly today)
    {
        foreach (var (pattern, year, month, day) in TextTools.Dates)
        {
            if (pattern.Match(phrase) is not { Success: true, Index: 0 } m || m.Length != phrase.Length) continue;
            var (monthNumber, dayNumber) = (TextTools.MonthNumberOf(m.Groups[month].Value), int.Parse(m.Groups[day].Value, CultureInfo.InvariantCulture));
            int? given = m.Groups[year].Success ? int.Parse(m.Groups[year].Value, CultureInfo.InvariantCulture) : null;
            // February 29 can be eight years ago.
            for (var y = given ?? today.Year; y >= (given ?? today.Year - 8); y--)
                if (dayNumber <= DateTime.DaysInMonth(y, monthNumber) && new DateOnly(y, monthNumber, dayNumber) is var date && (given is not null || date <= today)) return Day(date);
            return null;
        }
        return MonthAlone().Match(phrase) is { Success: true } alone
            ? Month(today, (today.Month - int.Parse(alone.Groups[1].Value, CultureInfo.InvariantCulture) + 12) % 12) : null;
    }
}
