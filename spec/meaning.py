#!/usr/bin/env python3
"""Reference implementation of the words of a search that mean a kind of item or a day (PROTOCOL.md 16.7) and generator of
spec/meaning.json.

    python3 spec/meaning.py            # check the vectors in spec/meaning.json
    python3 spec/meaning.py --write    # regenerate them

terms() takes a search apart into words and phrases and says what they mean, and rank() is the one of spec/search.py with the items that
fit by meaning behind the others. Every engine has the same functions and runs the same vectors. WORDS and DAYS are complete lists: the
vectors have every entry of them.
"""
import datetime, json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from search import _tag, find, fold, rank as literal_rank, words
from text_tools import DATES, MONTHS

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "meaning.json")

# In all languages at once: people search in the language they think in, and not always in the one of the app.
WORDS = {
    "link": "링크, 웹사이트, link, links, url, urls, リンク, 链接, 網址, 网址, 連結, enlace, enlaces",
    "image": "이미지, 사진, 그림, image, images, photo, photos, picture, pictures, screenshot, screenshots, 스크린샷, 캡처, 画像, 写真, 图片, 照片, 截图, 圖片, 相片, 截圖, imagen, imágenes, foto, fotos, captura, capturas, bild, bilder",
    "color": "색상, 색깔, 컬러, color, colors, colour, colours, 色, カラー, 颜色, 顏色, colores, farbe, farben",
    "email": "이메일, 이메일 주소, 메일, 메일 주소, email, emails, e-mail, e-mails, email address, mail, メール, メールアドレス, 邮箱, 邮件, 电子邮件, 電郵, 信箱, 電子郵件, correo, correos, correo electrónico, e-mail-adresse",
    "phone": "전화, 전화번호, 전화 번호, 연락처, 휴대폰, 휴대폰 번호, 핸드폰, 핸드폰 번호, 폰번호, phone, phones, phone number, phone numbers, telephone, 電話, 電話番号, 电话, 电话号码, 手机号, 電話號碼, 手機號碼, teléfono, teléfonos, número de teléfono, telefon, telefonnummer, telefonnummern, handynummer",
    "address": "주소, address, addresses, 住所, 地址, dirección, direcciones, adresse, adressen",
    "date": "날짜, 일정, date, dates, 日付, 日期, fecha, fechas, datum",
    "account": "계좌, 계좌번호, 계좌 번호, 은행 계좌, bank account, account number, iban, 口座, 口座番号, 银行账号, 銀行帳號, cuenta bancaria, número de cuenta, kontonummer, bankverbindung",
}
DAYS = {
    "today": "오늘, today, 今日, 今天, hoy, heute",
    "yesterday": "어제, yesterday, 昨日, 昨天, ayer, gestern",
    "before": "그저께, 그제, 엊그제, day before yesterday, 一昨日, おととい, 前天, anteayer, vorgestern",
    "week": "이번 주, 이번주, 금주, this week, 今週, 本周, 这周, 本週, 這週, esta semana, diese woche",
    "last week": "지난 주, 지난주, 저번 주, 저번주, last week, 先週, 上周, 上週, semana pasada, la semana pasada, letzte woche",
    "month": "이번 달, 이번달, this month, 今月, 本月, 这个月, 這個月, este mes, diesen monat, dieser monat",
    "last month": "지난 달, 지난달, 저번 달, 저번달, last month, 先月, 上个月, 上個月, mes pasado, el mes pasado, letzten monat, letzter monat",
    "1": "월요일, monday, 月曜日, 月曜, 星期一, 周一, 週一, lunes, montag",
    "2": "화요일, tuesday, 火曜日, 火曜, 星期二, 周二, 週二, martes, dienstag",
    "3": "수요일, wednesday, 水曜日, 水曜, 星期三, 周三, 週三, miércoles, mittwoch",
    "4": "목요일, thursday, 木曜日, 木曜, 星期四, 周四, 週四, jueves, donnerstag",
    "5": "금요일, friday, 金曜日, 金曜, 星期五, 周五, 週五, viernes, freitag",
    "6": "토요일, saturday, 土曜日, 土曜, 星期六, 周六, 週六, sábado, samstag, sonnabend",
    "7": "일요일, sunday, 日曜日, 日曜, 星期日, 星期天, 周日, 週日, domingo, sonntag",
}
KIND = {fold(w): kind for kind, line in WORDS.items() for w in line.split(", ")}
DAY = {fold(w): day for day, line in DAYS.items() for w in line.split(", ")}
MONTH = re.compile("(1[0-2]|0?[1-9])[월月]")
# The longest phrase of the lists has four words.
MOST = 4


def _month(day, back):
    """The first and the last day of the month that is this many months before the one of a day."""
    n = day.year * 12 + day.month - 1 - back
    first = datetime.date(n // 12, n % 12 + 1, 1)
    return first, datetime.date((n + 1) // 12, (n + 1) % 12 + 1, 1) - datetime.timedelta(1)


def _date(phrase, today):
    """A date (13.7) or a month in a phrase that is nothing else. Without a year it is the last one that has begun."""
    for pattern, order in DATES:
        m = pattern.fullmatch(phrase)
        if m:
            year, month, day = (m.group(i) for i in order)
            month = MONTHS.index(month[:3].lower()) + 1 if month[0].isalpha() and month[0].isascii() else int(month)
            for y in [int(year)] if year else range(today.year, today.year - 9, -1):
                try:
                    d = datetime.date(y, month, int(day))
                except ValueError:
                    continue
                if year or d <= today:
                    return d, d
            return None
    m = MONTH.fullmatch(phrase)
    if m:
        return _month(today, (today.month - int(m.group(1))) % 12)
    return None


def _days(phrase, today, first):
    """The first and the last day that a phrase means, or None. first: the day a week begins with, from 1 for Monday to 7."""
    name = DAY.get(phrase)
    if name is None:
        return _date(phrase, today)
    ago = lambda n: today - datetime.timedelta(n)
    if name in ("today", "yesterday", "before"):
        d = ago(("today", "yesterday", "before").index(name))
        return d, d
    if name in ("week", "last week"):
        start = ago((today.isoweekday() - first) % 7 + (7 if name == "last week" else 0))
        return start, start + datetime.timedelta(6)
    if name in ("month", "last month"):
        return _month(today, 0 if name == "month" else 1)
    # The last such day. Today counts.
    d = ago((today.isoweekday() - int(name)) % 7)
    return d, d


def terms(query, today, first):
    """The words of a search, where the words of a phrase that means something are together: {"words"} and, for those, "kind" or "from" and
    "to". The longest phrase counts."""
    left, out = [w for w in words(query) if w], []
    while left:
        for n in range(min(MOST, len(left)), 0, -1):
            phrase = fold(" ".join(left[:n]))
            kind, days = KIND.get(phrase), None
            if kind is None:
                days = _days(phrase, today, first)
            if kind or days:
                break
        term = {"words": left[:n]}
        if kind:
            term["kind"] = kind
        elif days:
            term["from"], term["to"] = days[0].isoformat(), days[1].isoformat()
        out.append(term)
        left = left[n:]
    return out


def rank(query, item, today, first):
    """What spec/search.py says, or else 3 when the item fits by what words mean. It has "keywords", "fields", "kinds" (16.5) and "day"."""
    found = literal_rank(query, item["keywords"], item["fields"])
    if found is not None:
        return found

    def fits(term):
        if "kind" in term and term["kind"] in item["kinds"] or "from" in term and term["from"] <= item["day"] <= term["to"]:
            return True
        return all(any(find(_tag(fold(w)), k) is not None for k in item["keywords"]) or any(find(w, f) is not None for f in item["fields"]) for w in term["words"])
    parts = terms(query, today, first)
    return 3 if parts and all(map(fits, parts)) else None


# ---- vectors -----------------------------------------------------------------------------------------------------

# A Saturday.
TODAY = "2026-12-26"
QUERIES = ["", "어제", "어제 링크", "지난 주 전화번호", "지난  주", "전화 번호 어제", "어", "엊", "#어제", "어제의", "YESTERDAY", "Ｔｏｄａｙ", "day before yesterday photos", "day before", "before yesterday", "회의 어제 링크", "ayer correo electrónico",
           "número de teléfono", "numero de telefono", "letzte Woche Bilder", "12월 24일", "12월24일", "12월 27일", "12/24", "2026-12-24", "2025. 3. 1.", "2030-01-01", "Dec 24", "24 December 2024", "February 29", "2월 30일", "2026-02-30", "12월", "1월", "03월",
           "13월", "12月", "12月24日", "12월 24일 링크", "Sat", "saturday", "토요일", "일요일", "next week", "이번 주 색상", "iban", "bank account last month", "account"]
OTHERS = [("이번 주", "2026-12-26", 7), ("지난주", "2026-12-26", 7), ("이번 주", "2026-12-27", 7), ("이번 주", "2026-12-27", 1), ("지난달", "2026-01-31", 1), ("이번 달", "2024-02-29", 1), ("2월 29일", "2026-03-01", 1), ("오늘", "2026-01-01", 1),
          ("어제", "2026-01-01", 1), ("지난주", "2026-01-01", 1), ("1월 2일", "2026-01-01", 1), ("월요일", "2026-12-28", 1), ("this week", "2026-12-26", 6), ("12월", "2026-11-30", 1)]
PHONE = {"keywords": [], "fields": ["010-1234-5678", "iPhone"], "kinds": ["text", "phone"], "day": "2026-12-25"}
LINK = {"keywords": ["전화"], "fields": ["https://example.com/a", "Mac"], "kinds": ["link"], "day": "2026-12-26"}
NOTE = {"keywords": [], "fields": ["어제 회의에서 전화번호 받기"], "kinds": ["text"], "day": "2026-12-20"}
RANK = [("전화번호", PHONE), ("전화", PHONE), ("전화번호 010", PHONE), ("전화번호 011", PHONE), ("전화번호 iphone", PHONE), ("어제", PHONE), ("오늘", PHONE), ("어제 전화번호", PHONE), ("오늘 전화번호", PHONE), ("어제 링크", PHONE), ("이번 주 전화 번호", PHONE),
        ("전화", LINK), ("전화 오늘", LINK), ("오늘 링크", LINK), ("오늘 example", LINK), ("링크", LINK), ("이미지", LINK), ("#오늘", LINK), ("전화번호", NOTE), ("어제", NOTE), ("어제 전화번호", NOTE), ("전화번호 어제", NOTE), ("지난 주 회의", NOTE), ("이번 주 회의", NOTE),
        ("일요일 회의", NOTE), ("", NOTE), ("12월 20일", NOTE), ("12월", NOTE)]


def build():
    date = datetime.date.fromisoformat
    return {
        "about": "PROTOCOL.md 16.7. Generated by spec/meaning.py. first: the day a week begins with, 1 for Monday. rank: null when the item does not fit.",
        "words": {kind: line.split(", ") for kind, line in WORDS.items()},
        "days": [{"word": w, "from": f.isoformat(), "to": t.isoformat()} for line in DAYS.values() for w in line.split(", ") for f, t in [_days(fold(w), date(TODAY), 1)]],
        "today": TODAY,
        "terms": [{"query": q, "today": t, "first": f, "out": terms(q, date(t), f)} for q, t, f in [(q, TODAY, 1) for q in QUERIES] + OTHERS],
        "rank": [{"query": q, "item": i, "out": rank(q, i, date(TODAY), 1)} for q, i in RANK],
    }


if __name__ == "__main__":
    data = build()
    if "--write" in sys.argv:
        with open(VECTORS, "w", encoding="utf-8") as f:
            f.write(json.dumps(data, ensure_ascii=True, indent=1) + "\n")
    with open(VECTORS, encoding="utf-8") as f:
        same = json.load(f) == data
    print("vectors match" if same else "vectors differ")
    sys.exit(0 if same else 1)
