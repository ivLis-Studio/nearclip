#!/usr/bin/env python3
"""Reference implementation of what a text is (PROTOCOL.md 16.5), of the pieces it is pasted in (16.6), of the folders that fill
themselves (16.4) and of the accounts in a text (17.1), and generator of spec/kinds.json.

    python3 spec/kinds.py            # check the vectors in spec/kinds.json
    python3 spec/kinds.py --write    # regenerate them

kinds() says what a text is, for the search and for the rules of folders. pieces() takes a text apart into lines or cells. clean_autofolder()
makes a rule of a folder as it is stored and sent, and choose_autofolder() finds the one that an item follows. Every engine has the same
functions and runs the same vectors. accounts() is only for phones.
"""
import datetime, json, os, re, sys
from urllib.parse import quote

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from group_rules import SPACES, app_name, folder_name, is_link, one_line
from search import fold
from text_tools import PHONE, actions, parse_color

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "kinds.json")

# ---- what a text is ----------------------------------------------------------------------------------------------

# Something longer is a text that mentions a phone number, and not a phone number.
SHORT = 300
# Banks of Korea write their numbers with hyphens in many ways, so the text has to say that it is about an account.
BANK = re.compile("은행|뱅크|농협|신협|수협|축협|새마을금고|우체국|계좌|통장|입금|송금")
# The names of banks that are everyday words, too, count right before or after the number.
NAME = "(?:국민|신한|우리|하나|기업|산업|씨티|제일|대구|부산|경남|광주|전북|제주|저축|토스|KB|NH|IBK|SC|KDB)"
NAME_BEFORE = re.compile(NAME + "[ :]{0,3}\\Z")
NAME_AFTER = re.compile("[ (]{0,3}" + NAME)
NUMBER = re.compile(r"(?<![0-9A-Za-z-])[0-9]{2,6}(?:-[0-9]{1,8}){1,3}(?![0-9A-Za-z-])|(?<![0-9A-Za-z-])[0-9]{10,16}(?![0-9A-Za-z-])")
IBAN = re.compile(r"(?<![0-9A-Za-z])[A-Z]{2}[0-9]{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?(?![0-9A-Za-z])")


def _is_iban(text):
    s = text.replace(" ", "")
    if not 15 <= len(s) <= 34:
        return False
    rest = 0
    for c in s[4:] + s[:4]:
        value = ord(c) - 48 if c.isdigit() else ord(c) - 55
        rest = (rest * (10 if value < 10 else 100) + value) % 97
    return rest == 1


def is_account(text):
    """Whether a short text has the number of a bank account in it."""
    if any(_is_iban(m.group()) for m in IBAN.finditer(text)):
        return True
    # A phone number stays one, also next to the name of a bank.
    rest = PHONE.sub(lambda m: "." * len(m.group()), text)
    said = BANK.search(rest) is not None
    for m in NUMBER.finditer(rest):
        if 10 <= sum(c != "-" for c in m.group()) <= 16 and (said or NAME_BEFORE.search(rest[:m.start()]) or NAME_AFTER.match(rest, m.end())):
            return True
    return False


def kinds(text):
    """What a text is, in this order: "link" alone, else "text" and then "color", "email", "phone", "address", "date" and "account". The last five
    only count in a text of at most 300 characters without the white space around it."""
    if is_link(text):
        return ["link"]
    out = ["text"]
    t = text.strip(" \t\r\n")
    if len(t) > SHORT:
        return out
    if parse_color(t) is not None:
        return out + ["color"]
    found = {a["kind"] for a in actions(t, datetime.date(2000, 1, 1))}
    out += [k for k in ("email", "phone", "address", "date") if k in found]
    if is_account(t):
        out.append("account")
    return out


# ---- accounts to send money to -----------------------------------------------------------------------------------

# Banks of Korea by the code they use among themselves. The first names mean the bank wherever they stand. The second ones are everyday words, too, and only count
# right before or after the number.
BANKS = {
    "002": ("KDB산업(?:은행)?|산업은행", "산업|KDB"), "003": ("IBK기업(?:은행)?|기업은행", "기업|IBK"), "004": ("KB국민(?:은행)?|국민은행", "국민|KB"), "007": ("(?:Sh)?수협(?:은행)?", ""),
    "011": ("(?:NH)?농협(?:은행)?", "NH"), "020": ("우리은행", "우리"), "023": ("SC제일(?:은행)?|제일은행", "제일|SC"), "027": ("한국씨티(?:은행)?|씨티은행", "씨티"),
    "031": ("iM뱅크|아이엠뱅크|DGB대구(?:은행)?|대구은행", "대구|iM"), "032": ("BNK부산(?:은행)?|부산은행", "부산"), "034": ("광주은행", "광주"), "035": ("제주은행", "제주"), "037": ("전북은행", "전북"),
    "039": ("BNK경남(?:은행)?|경남은행", "경남"), "045": ("새마을금고", "새마을|MG"), "048": ("신협", ""), "071": ("우체국(?! ?(?:택배|등기|소포|쇼핑))", ""), "081": ("KEB하나(?:은행)?|하나은행", "하나|KEB"),
    "088": ("신한은행", "신한"), "089": ("케이뱅크|K뱅크|케뱅", ""), "090": ("카카오뱅크|카뱅", "카카오"), "092": ("토스뱅크|토뱅", "토스"),
}
# What Toss calls them. With "국민은행" or "K뱅크" its page stays empty.
TOSS = {"002": "산업", "003": "기업", "004": "국민", "007": "수협", "011": "농협", "020": "우리", "023": "SC제일", "027": "씨티", "031": "대구", "032": "부산", "034": "광주", "035": "제주",
        "037": "전북", "039": "경남", "045": "새마을", "048": "신협", "071": "우체국", "081": "하나", "088": "신한", "089": "케이뱅크", "090": "카카오뱅크", "092": "토스뱅크"}
# "신한은행 110-234-567890", "[신한] 110-234-567890", "110-234-567890 (신한)"
GAP = "[ \t\r\n:;,.()|/\\[\\]-]{0,4}"


def _next_to_number(clear, short):
    return clear + ("|(?<![가-힣A-Za-z])(?:" + short + ")(?![가-힣A-Za-z])" if short else "")


BANK_BEFORE = {code: re.compile("(?:" + _next_to_number(*names) + ")" + GAP + r"\Z") for code, names in BANKS.items()}
BANK_AFTER = {code: re.compile(GAP + "(?:" + _next_to_number(*names) + ")") for code, names in BANKS.items()}
BANK_ANYWHERE = {code: re.compile(clear) for code, (clear, _) in BANKS.items()}


def accounts(text):
    """The accounts at Korean banks in a short text, in reading order and at most three: {"bank", "number"} with the code of the bank and the number as it
    is written. The bank is the one right before or after the number, or else the only one that the text names."""
    t = text.strip(" \t\r\n")
    if len(t) > SHORT:
        return []
    rest = PHONE.sub(lambda m: "." * len(m.group()), t)
    named = [code for code, name in BANK_ANYWHERE.items() if name.search(rest)]
    out, taken = [], 0
    for m in NUMBER.finditer(rest):
        if not 10 <= sum(c != "-" for c in m.group()) <= 16:
            continue
        # The name behind a number belongs to it, and not to the next one. Of two names the one closer to the number counts.
        before = [(b.start(), code) for code, name in BANK_BEFORE.items() if (b := name.search(rest, taken, m.start()))]
        after = [(a.end(), code) for code, name in BANK_AFTER.items() if (a := name.match(rest, m.end()))]
        if before:
            bank = max(before)[1]
        elif after:
            taken, bank = min(after)
        elif len(named) == 1:
            bank = named[0]
        else:
            continue
        if {"bank": bank, "number": m.group()} not in out:
            out.append({"bank": bank, "number": m.group()})
    return out[:3]


def toss_link(account):
    """The page of Toss for sending money, with the bank and the number filled in."""
    return "supertoss://send?bank=" + quote(TOSS[account["bank"]], safe="") + "&accountNo=" + account["number"].replace("-", "") + "&origin=qr"


def kakaopay_link(account):
    """The same page of KakaoPay, which takes the code of the bank."""
    return "https://link.kakaopay.com/t/money/to/bank?bank_code=" + account["bank"] + "&bank_account_number=" + account["number"].replace("-", "")


# ---- pieces to paste one after another ---------------------------------------------------------------------------

CELL = re.compile(r'"((?:[^"]|"")*)"(?=[\t\n]|\Z)|([^\t\n]*)')


def pieces(text):
    """The cells of a text with tabs in it, row by row, the way spreadsheets copy them, or else its lines. Without the white space around them
    and without empty ones."""
    t = text.replace("\r\n", "\n").replace("\r", "\n")
    out = []
    if "\t" in t:
        i = 0
        while i <= len(t):
            # A cell with a line break, a tab or a quotation mark stands in quotation marks, and those in it are doubled.
            m = CELL.match(t, i)
            out.append(m.group(2) if m.group(1) is None else m.group(1).replace('""', '"'))
            i = m.end() + 1
    else:
        out = t.split("\n")
    return [p for p in (p.strip("".join(SPACES)) for p in out) if p]


# ---- folders that fill themselves --------------------------------------------------------------------------------

RULE_KINDS = ("text", "link", "image", "color", "email", "phone", "address", "date", "account")
MOST = 10
ID = re.compile(r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}")
LISTS = ("kinds", "words", "apps", "src")


def clean_autofolder(item):
    """A rule without what this version does not know, {"id"} alone when it was removed, or None when it is malformed. A list that is there
    but has nothing left that is known stays as an empty one, which no item fits."""
    id = item.get("id")
    if not isinstance(id, str) or not ID.fullmatch(id.lower()):
        return None
    folder = folder_name(item["folder"]) if isinstance(item.get("folder"), str) else ""
    if not folder:
        return {"id": id.lower()}
    at = item.get("at")
    rule = {"id": id.lower(), "folder": folder, "at": at if type(at) is int and 1 <= at < 1 << 53 else 0}
    if item.get("kinds") is not None:
        if not isinstance(item["kinds"], list):
            return None
        rule["kinds"] = [k for k in RULE_KINDS if k in item["kinds"]]
    for name, clean in (("words", lambda s: one_line(s, 60)), ("apps", app_name), ("src", lambda s: s.lower() if ID.fullmatch(s.lower()) else "")):
        if item.get(name) is not None:
            if not isinstance(item[name], list) or not all(isinstance(s, str) for s in item[name]):
                return None
            kept = []
            for s in map(clean, item[name]):
                if s and fold(s) not in map(fold, kept) and len(kept) < MOST:
                    kept.append(s)
            rule[name] = kept
    return rule if any(name in rule for name in LISTS) else None


def autofolder_key(rule):
    """Decides between two changes of the same moment: the one with the greater key in UTF-8 byte order wins."""
    return "\n".join([rule.get("folder", "")] + [name + "=" + "\t".join(rule[name]) for name in LISTS if name in rule])


def fits_autofolder(rule, item):
    """Whether an item belongs into the folder of a rule: everything the rule names has to fit, of each list one thing. The item has "kinds"
    (["image"] for a picture), "texts" (what can be read in it), "app" and "src"."""
    if not rule.get("folder"):
        return False
    if "kinds" in rule and not any(k in item["kinds"] for k in rule["kinds"]):
        return False
    if "words" in rule and not any(fold(w) in fold(t) for w in rule["words"] for t in item["texts"]):
        return False
    if "apps" in rule and fold(item.get("app") or "") not in map(fold, rule["apps"]):
        return False
    return "src" not in rule or item.get("src") in rule["src"]


def choose_autofolder(rules, item):
    """The rule that an item follows: of those that fit the one that names more, then the one that was made first. None for none."""
    fitting = [r for r in rules if fits_autofolder(r, item)]
    return min(fitting, key=lambda r: (-sum(name in r for name in LISTS), r["at"], r["id"])) if fitting else None


# ---- vectors -----------------------------------------------------------------------------------------------------

TEXTS = ["안녕하세요", "https://github.com/ivLis-Studio/nearclip", " https://example.com/a \n", "#4C5BF5", "rgb(76, 91, 245)", "junseo@example.com", "문의는 junseo@example.com 으로 주세요", "010-1234-5678",
         "홍길동 010-1234-5678", "서울특별시 종로구 세종대로 175", "12월 31일 오후 7시 저녁", "Dinner on December 31 at 7:30 PM, call 415-555-0132", "국민은행 123456-78-901234", "국민 12345678901234 홍길동",
         "123456-78-901234", "신한 110-234-567890", "카카오뱅크 3333-01-1234567", "토스뱅크 1000-1234-5678", "우리 010-1234-5678", "하나 둘 셋", "우리 회의 2026-12-31", "DE89 3704 0044 0532 0130 00", "DE89370400440532013000",
         "DE89 3704 0044 0532 0130 01", "GB82 WEST 1234 5698 7654 32", "ES91 2100 0418 4502 0005 1332", "de89 3704 0044 0532 0130 00", "계좌번호 알려 주세요", "", " ", "x" * 301 + " 010-1234-5678", " " * 400 + "010-1234-5678",
         "가" * 280 + " 010-1234-5678", "주문번호 20261225-0001234", "은행 업무 02-123-4567", "NH농협 302-1234-5678-91", "Order 1234567890123", "국민은행 010-1234-5678", "우리 주문번호 20261225-0001234",
         "110-234-567890 (신한) 홍길동", "3333-01-1234567 하나 둘", "우리: 1002-123-456789, 010-1234-5678", "입금 부탁드려요 1002123456789"]
ACCOUNTS = ["신한은행 110-234-567890", "국민은행 123456-78-901234 홍길동", "카카오뱅크 3333-01-1234567", "토스뱅크 1000-1234-5678", "토스 1000-1234-5678", "110-234-567890 (신한) 홍길동", "[신한] 110-234-567890",
            "입금 계좌: 우리은행 홍길동 1002-123-456789", "입금 부탁드려요 1002123456789", "우리 집 앞 하나로마트 1002-123-456789", "계좌번호 110-234-567890", "국민은행 010-1234-5678", "은행: 농협\n계좌: 302-1234-5678-91\n예금주: 홍길동",
            "신랑 측 국민은행 123456-78-901234\n신부 측 신한은행 110-234-567890", "123456-78-901234 국민은행, 110-234-567890 신한은행", "국민 123456-78-901234 / 하나 123-456789-01234 / 농협 302-1234-5678-91 / 기업 010-123456-01-011",
            "신한은행 110-234-567890 신한은행 110-234-567890", "국민은행이나 신한은행으로 보내 주세요. 110-234-567890", "NH농협은행 3021234567891", "KB국민 12345678901234", "iM뱅크 508-12-345678-9", "K뱅크 100-123-456789", "케이뱅크: 100123456789",
            "우체국택배 6864012345678", "우체국 700123-01-001234", "새마을금고 1234-12-123456-7", "MG 1234-12-123456-7", "두산업 123-1234-1234-12", "우리집 1002-123-456789", "SC제일은행 123-20-123456", "부산 112-1234-5678-90", "DE89 3704 0044 0532 0130 00",
            "신한은행 02-123-4567", "신한은행 110-234-56789012345678", "x" * 301 + " 신한은행 110-234-567890", "", "하나은행 123-456789-01234 예금주 김우리", "토스뱅크 1000-1234-5678 카카오뱅크로는 안 돼요", "카뱅 3333011234567", "기업은행 010-1234-5678 말고 010-123456-01-011"]
PIECES = ["하나\n둘\n셋", "one line", "", " \n\t\n ", "a\r\nb\rc\n", "  a  \n\n\n b b ", "이름\t전화번호\t주소\n홍길동\t010-1234-5678\t서울", "a\t\tb\n\tc", "a\t\"b\nc\"\td", 'a\t"say ""hi"""\tb', '"a"\tb', '"a" b\tc', '"open\tb',
          '"quoted"\nline', "\ta", "a\t", 'a\t"b"', "\u00a0a\u3000\nb", "a\tb\n", '""\ta', "a\u2028b"]
UUID1, UUID2 = "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10", "0c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f"
RULES = [
    {"id": UUID1, "folder": "색상", "kinds": ["color"], "at": 1798200000000}, {"id": UUID1.upper(), "folder": "  색상 \n", "kinds": ["color", "link", "video", "color"], "at": 0}, {"id": UUID1}, {"id": UUID1, "folder": ""}, {"id": UUID1, "folder": " \u200b"},
    {"id": UUID1, "folder": "색상", "kinds": ["color"], "at": -5}, {"id": UUID1, "folder": "색상", "kinds": ["color"], "at": "1"}, {"id": UUID1, "folder": "색상", "kinds": ["color"], "at": 1 << 53}, {"id": UUID1, "folder": "색상", "at": 1},
    {"id": UUID1, "folder": "개발"}, {"id": UUID1, "folder": "개발", "kinds": []}, {"id": UUID1, "folder": "개발", "kinds": ["video"]}, {"id": UUID1, "folder": "개발", "kinds": "link"}, {"id": "x", "folder": "개발", "kinds": ["link"]},
    {"folder": "개발", "kinds": ["link"]}, {"id": UUID1, "folder": 3, "kinds": ["link"]}, {"id": UUID1, "folder": "개발", "words": ["github.com", " GitHub.com ", "", "gitlab.com"]}, {"id": UUID1, "folder": "개발", "words": [1]},
    {"id": UUID1, "folder": "개발", "words": [str(n) for n in range(12)]}, {"id": UUID1, "folder": "디자인", "apps": ["Figma", "figma", "Sketch"]}, {"id": UUID1, "folder": "업무", "src": [UUID2.upper(), "x"]},
    {"id": UUID1, "folder": "가" * 50, "words": ["나" * 70]}, {"id": UUID1, "folder": "모두", "kinds": ["link"], "words": ["a"], "apps": ["b"], "src": [UUID2], "later": 1}, {"id": UUID1, "folder": "x", "words": None},
]
LINK = {"kinds": ["link"], "texts": ["https://github.com/ivLis-Studio/nearclip", "Nearclip: one clipboard"], "app": "Safari", "src": UUID2}
FITS = [
    ({"folder": "색상", "kinds": ["color"]}, {"kinds": ["text", "color"], "texts": ["#4C5BF5"], "app": "Figma", "src": UUID2}), ({"folder": "색상", "kinds": ["color"]}, LINK),
    ({"folder": "개발", "kinds": ["link"], "words": ["github.com", "gitlab.com"]}, LINK), ({"folder": "개발", "words": ["GITHUB"]}, LINK), ({"folder": "개발", "words": ["clipboard"]}, LINK), ({"folder": "개발", "words": ["bitbucket"]}, LINK),
    ({"folder": "개발", "kinds": ["link"], "words": ["github"], "apps": ["chrome", "safari"]}, LINK), ({"folder": "개발", "kinds": ["link"], "apps": ["Chrome"]}, LINK), ({"folder": "업무", "src": [UUID2]}, LINK), ({"folder": "업무", "src": [UUID1]}, LINK),
    ({"folder": "앱", "apps": ["Safari"]}, {"kinds": ["text"], "texts": ["a"], "src": UUID2}), ({"folder": "빈", "kinds": []}, LINK), ({"folder": "빈", "words": []}, LINK), ({}, LINK),
    ({"folder": "영수증", "kinds": ["image"], "words": ["영수증"]}, {"kinds": ["image"], "texts": ["카드 영수증\n합계 42,000"], "src": UUID2}), ({"folder": "영수증", "kinds": ["image"], "words": ["영수증"]}, {"kinds": ["image"], "texts": [], "src": UUID2}),
    ({"folder": "글", "kinds": ["text"], "words": ["\u1100\u1168\u110c\u116a"]}, {"kinds": ["text"], "texts": ["내 계좌"], "src": UUID2}), ({"folder": "글", "words": ["ㄱㅈ"]}, {"kinds": ["text"], "texts": ["내 계좌"], "src": UUID2}),
]
CHOICES = [
    [{"id": UUID1, "folder": "링크", "kinds": ["link"], "at": 1}, {"id": UUID2, "folder": "개발", "kinds": ["link"], "words": ["github"], "at": 2}],
    [{"id": UUID1, "folder": "링크", "kinds": ["link"], "at": 5}, {"id": UUID2, "folder": "개발", "words": ["github"], "at": 2}],
    [{"id": UUID1, "folder": "링크", "kinds": ["link"], "at": 2}, {"id": UUID2, "folder": "개발", "words": ["github"], "at": 2}],
    [{"id": UUID1, "folder": "사진", "kinds": ["image"], "at": 1}, {"id": UUID2}], [],
]


def build():
    return {
        "about": "PROTOCOL.md 16.4 to 16.6 and 17.1. Generated by spec/kinds.py. accounts: with the links of Toss and KakaoPay. clean: null for a malformed rule, {id} for a removed one. key: of the clean rule. choose: the id of the rule that the item follows, null for none.",
        "kinds": [{"in": t, "out": kinds(t)} for t in TEXTS],
        "accounts": [{"in": t, "out": [{**a, "toss": toss_link(a), "kakaopay": kakaopay_link(a)} for a in accounts(t)]} for t in ACCOUNTS],
        "pieces": [{"in": t, "out": pieces(t)} for t in PIECES],
        "clean": [{"in": r, "out": clean_autofolder(r), "key": autofolder_key(clean_autofolder(r) or {})} for r in RULES],
        "fits": [{"rule": r, "item": i, "out": fits_autofolder(r, i)} for r, i in FITS],
        "choose": [{"rules": r, "item": LINK, "out": (choose_autofolder(r, LINK) or {}).get("id")} for r in CHOICES],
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
