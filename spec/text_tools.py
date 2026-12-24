#!/usr/bin/env python3
"""Reference implementation of the text tools of PROTOCOL.md 13.7 and generator of spec/text-tools.json.

    python3 spec/text_tools.py            # check the vectors in spec/text-tools.json
    python3 spec/text_tools.py --write    # regenerate them

Every engine has the same functions and runs the same vectors.
"""
import datetime, json, math, os, re, sys

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "text-tools.json")

# ---- links -------------------------------------------------------------------------------------------------------

TRACKING = set("""fbclid gclid gclsrc gbraid wbraid dclid msclkid yclid twclid ttclid igshid igsh mc_cid mc_eid _hsenc _hsmi
__hstc __hssc __hsfp hsctatracking mkt_tok vero_id vero_conv oly_anon_id oly_enc_id li_fat_id wickedid s_cid srsltid
napm n_media n_query n_rank n_ad_group n_ad n_keyword_id n_keyword n_campaign_type ref_src ref_url _branch_match_id
_branch_referrer epik""".split())
TRACKING_PREFIXES = ("utm_", "mtm_", "pk_", "hsa_")
TRACKING_BY_HOST = {
    "youtube.com": {"si", "feature", "pp", "ab_channel"}, "music.youtube.com": {"si", "feature"}, "youtu.be": {"si", "feature"},
    "open.spotify.com": {"si"}, "x.com": {"s", "t"}, "twitter.com": {"s", "t"},
    "tiktok.com": {"_t", "_r", "is_from_webapp", "sender_device", "is_copy_url"},
    "coupang.com": {"traceid", "wpcid", "wref", "wtime"},
}


def clean_link(text):
    """The link without tracking parameters, or None when the text is not one http(s) link or has nothing to remove."""
    url = text.strip(" \t\r\n")
    m = re.fullmatch(r"(https?)://([^/?#\s]+)([^?#\s]*)\?([^#\s]*)(#\S*)?", url, re.I)
    if not m:
        return None
    host = m.group(2).rsplit("@", 1)[-1].split(":")[0].lower()
    for prefix in ("www.", "m."):
        if host.startswith(prefix):
            host = host[len(prefix):]
    own = TRACKING_BY_HOST.get(host, set())
    pieces = m.group(4).split("&")
    kept = []
    for piece in pieces:
        name = piece.split("=", 1)[0].lower()
        if not (name in TRACKING or name.startswith(TRACKING_PREFIXES) or name in own):
            kept.append(piece)
    if len(kept) == len(pieces):
        return None
    start = url[:m.start(4) - 1]
    return start + ("?" + "&".join(kept) if any(kept) else "") + (m.group(5) or "")


# ---- colors ------------------------------------------------------------------------------------------------------

def _round(x):
    return int(math.floor(x + 0.5))


def _number(s):
    return float(s) if re.fullmatch(r"[0-9]{1,3}(?:\.[0-9]{1,4})?|\.[0-9]{1,4}", s) else None


def _alpha(s):
    if s is None:
        return 255
    v = _number(s[:-1]) if s.endswith("%") else _number(s)
    if v is None:
        return None
    v = v / 100 if s.endswith("%") else v
    return _round(v * 255) if v <= 1 else None


def parse_color(text):
    """(r, g, b, a) with 0-255 each, or None. The whole text has to be one CSS color."""
    t = text.strip(" \t\r\n").lower()
    m = re.fullmatch(r"#([0-9a-f]{3,8})", t)
    if m:
        h = m.group(1)
        if len(h) in (3, 4):
            h = "".join(c * 2 for c in h)
        if len(h) == 6:
            h += "ff"
        return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4, 6)) if len(h) == 8 else None
    m = re.fullmatch(r"(rgb|hsl)a?\(\s*([^()]*?)\s*\)", t)
    if not m:
        return None
    body = m.group(2)
    if "," in body:
        parts = [x.strip() for x in body.split(",")]
    else:
        main, _, alpha = body.partition("/")
        parts = main.split() + ([alpha.strip()] if alpha.strip() else [])
    if len(parts) not in (3, 4):
        return None
    a = _alpha(parts[3] if len(parts) == 4 else None)
    if a is None:
        return None
    if m.group(1) == "rgb":
        out = []
        for x in parts[:3]:
            v = _number(x[:-1]) if x.endswith("%") else _number(x)
            if v is None or v > (100 if x.endswith("%") else 255):
                return None
            out.append(_round(v * 255 / 100) if x.endswith("%") else _round(v))
        return (*out, a)
    hue = _number(parts[0][:-3] if parts[0].endswith("deg") else parts[0])
    if hue is None or hue > 360 or not parts[1].endswith("%") or not parts[2].endswith("%"):
        return None
    s, l = _number(parts[1][:-1]), _number(parts[2][:-1])
    if s is None or l is None or s > 100 or l > 100:
        return None
    s, l, hue = s / 100, l / 100, hue % 360

    def channel(n):
        k = (n + hue / 30) % 12
        return l - s * min(l, 1 - l) * max(-1, min(k - 3, 9 - k, 1))
    return (_round(channel(0) * 255), _round(channel(8) * 255), _round(channel(4) * 255), a)


def color_formats(text):
    """{"hex", "rgb", "hsl"} for a color, or None."""
    c = parse_color(text)
    if c is None:
        return None
    r, g, b, a = c
    alpha = ("%.2f" % (_round(a / 255 * 100) / 100)).rstrip("0").rstrip(".")
    hi, lo = max(r, g, b), min(r, g, b)
    l = (hi + lo) / 510
    d = (hi - lo) / 255
    s = 0 if hi == lo else d / (1 - abs(2 * l - 1))
    if hi == lo:
        h = 0
    elif hi == r:
        h = 60 * (((g - b) / (hi - lo)) % 6)
    elif hi == g:
        h = 60 * ((b - r) / (hi - lo) + 2)
    else:
        h = 60 * ((r - g) / (hi - lo) + 4)
    hsl = f"{_round(h) % 360}, {_round(s * 100)}%, {_round(l * 100)}%"
    if a == 255:
        return {"hex": f"#{r:02X}{g:02X}{b:02X}", "rgb": f"rgb({r}, {g}, {b})", "hsl": f"hsl({hsl})"}
    return {"hex": f"#{r:02X}{g:02X}{b:02X}{a:02X}", "rgb": f"rgba({r}, {g}, {b}, {alpha})", "hsl": f"hsla({hsl}, {alpha})"}


# ---- placeholders in snippets ------------------------------------------------------------------------------------

def fill(text, values):
    """Replaces {date}, {time}, {weekday} and {clipboard}. Doubled braces keep the word: {{date}} becomes {date}."""
    def one(m):
        return "{" + m.group(1) + "}" if m.group(1) else values.get(m.group(2), "")
    return re.sub(r"\{\{(date|time|weekday|clipboard)\}\}|\{(date|time|weekday|clipboard)\}", one, text)


# ---- things to act on --------------------------------------------------------------------------------------------

EMAIL = re.compile(r"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\.[A-Za-z0-9-]{1,63})*\.[A-Za-z]{2,24}(?![A-Za-z0-9-])")
URL = re.compile(r"https?://[^\s<>\"'`]{4,2000}", re.I)
PHONE = re.compile(
    r"(?<![0-9A-Za-z+])\+[1-9](?:[ .()-]{0,3}[0-9]){7,14}(?![0-9A-Za-z])"
    r"|(?<![0-9A-Za-z+.-])\(?0[0-9]{1,2}\)?[ .-]?[0-9]{3,4}[ .-]?[0-9]{4}(?![0-9A-Za-z-])"
    r"|(?<![0-9A-Za-z+.-])1[568][0-9]{2}-[0-9]{4}(?![0-9A-Za-z-])"
    r"|(?<![0-9A-Za-z+.-])\(?[2-9][0-9]{2}\)?[ .-][2-9][0-9]{2}[ .-][0-9]{4}(?![0-9A-Za-z-])")
ADDRESS = re.compile(
    r"(?<![가-힣])(?:[가-힣]{2,7}(?:특별자치시|특별자치도|특별시|광역시|도|시)[ ]+)?(?:[가-힣]{1,6}[시군구][ ]+){1,2}"
    r"(?:[가-힣]{1,6}[읍면][ ]+)?[가-힣0-9·.]{1,20}(?:로|길)(?:[ ]?[0-9]{1,4}번?길)?[ ]?[0-9]{1,5}(?:-[0-9]{1,5})?(?![0-9])")
MONTHS = "jan feb mar apr may jun jul aug sep oct nov dec".split()
# Compiled with re.A: letters like the long s (U+017F) would otherwise match an s.
_MONTH = ("(Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?"
          "|Nov(?:ember)?|Dec(?:ember)?)\\.?")
DATES = [
    # year, month, day
    (re.compile(r"(?<![0-9])(20[0-9]{2})[ ]?[./-][ ]?(1[0-2]|0?[1-9])[ ]?[./-][ ]?(3[01]|[12][0-9]|0?[1-9])(?![0-9])\.?"), (1, 2, 3)),
    (re.compile(r"(?<![0-9])(?:(20[0-9]{2})[ ]?[년年][ ]?)?(1[0-2]|0?[1-9])[ ]?[월月][ ]?(3[01]|[12][0-9]|0?[1-9])[ ]?[일日号號]"), (1, 2, 3)),
    (re.compile(r"(?<![A-Za-z])" + _MONTH + r"[ ](3[01]|[12][0-9]|0?[1-9])(?:st|nd|rd|th)?(?![0-9])(?:,?[ ](20[0-9]{2})(?![0-9]))?", re.I | re.A), (3, 1, 2)),
    (re.compile(r"(?<![0-9])(3[01]|[12][0-9]|0?[1-9])(?:st|nd|rd|th)?[ ]" + _MONTH + r"(?![A-Za-z])(?:,?[ ](20[0-9]{2})(?![0-9]))?", re.I | re.A), (3, 2, 1)),
]
TIME = re.compile(
    r"(?:[ ]?\([^()]{1,4}\))?[ ,T]{0,3}(?:at[ ])?(?:(오전|오후|午前|午後|上午|下午)[ ]?)?([01]?[0-9]|2[0-3])"
    r"(?::([0-5][0-9])|[ ]?[시時时点點](?:[ ]?([0-5]?[0-9])[ ]?[분分])?)(?:[ ]?(AM|PM)(?![A-Za-z]))?", re.I)
PM = {"오후", "午後", "下午", "pm"}
AM = {"오전", "午前", "上午", "am"}


def _trim_url(u):
    while u:
        c = u[-1]
        if c in ".,;:!?'\"`»”’…" or c in "]}" or (c == ")" and u.count("(") < u.count(")")):
            u = u[:-1]
        else:
            break
    return u


def _date(m, order, text, today):
    year, month, day = (m.group(i) for i in order)
    month = MONTHS.index(month[:3].lower()) + 1 if month[0].isalpha() and month[0].isascii() else int(month)
    try:
        if year:
            d = datetime.date(int(year), month, int(day))
        else:
            d = datetime.date(today.year, month, int(day))
            if d < today:
                d = datetime.date(today.year + 1, month, int(day))
    except ValueError:
        return None
    end = m.end()
    t = TIME.match(text, end)
    if not t:
        return d.isoformat(), end
    hour, minute = int(t.group(2)), int(t.group(3) or t.group(4) or 0)
    half = (t.group(1) or t.group(5) or "").lower()
    if half in PM and hour < 12:
        hour += 12
    if half in AM and hour == 12:
        hour = 0
    return f"{d.isoformat()}T{hour:02d}:{minute:02d}", t.end()


def actions(text, today):
    """What a text offers to do, in reading order: at most 5 of {"kind", "value"} with the kinds url, email, phone, address
    and date. Earlier kinds win where two overlap."""
    if len(text.encode("utf-8")) > 10_000:
        return []
    found = []

    def add(start, end, kind, value):
        if value and all(end <= s or start >= e for s, e, _, _ in found):
            found.append((start, end, kind, value))
    for m in URL.finditer(text):
        u = _trim_url(m.group())
        add(m.start(), m.start() + len(u), "url", u if len(u) > 10 else None)
    for m in EMAIL.finditer(text):
        add(m.start(), m.end(), "email", m.group())
    for m in PHONE.finditer(text):
        add(m.start(), m.end(), "phone", ("+" if m.group().startswith("+") else "") + re.sub(r"[^0-9]", "", m.group()))
    for m in ADDRESS.finditer(text):
        add(m.start(), m.end(), "address", m.group())
    for pattern, order in DATES:
        for m in pattern.finditer(text):
            d = _date(m, order, text, today)
            if d:
                add(m.start(), d[1], "date", d[0])
    out = []
    for _, _, kind, value in sorted(found):
        if (kind, value) not in out:
            out.append((kind, value))
    return [{"kind": k, "value": v} for k, v in out[:5]]


# ---- vectors -----------------------------------------------------------------------------------------------------

LINKS = """https://example.com/a?utm_source=x&id=7&utm_medium=y
https://example.com/a?utm_source=x
https://example.com/a?UTM_Source=x&b=1#part
https://example.com/a?b=1&c=2
https://example.com/a
https://example.com/?fbclid=IwAR0&gclid=1#:~:text=hello
https://www.youtube.com/watch?v=dQw4w9WgXcQ&si=AbCdEf&t=42s&feature=shared
https://youtu.be/dQw4w9WgXcQ?si=AbCdEf
https://m.youtube.com/watch?v=abc&pp=ygU
https://open.spotify.com/track/1?si=2&context=album
https://x.com/user/status/1?s=46&t=abc
https://twitter.com/user/status/1?ref_src=twsrc
https://www.instagram.com/p/abc/?igsh=xyz&img_index=2
https://shop.example.kr/item?NaPm=ct%3D1%7Cci%3D2&no=3
https://www.coupang.com/vp/products/1?itemId=2&traceid=V0&vendorItemId=3
https://example.com/a?s=46&t=abc&si=1
https://user:pass@www.youtube.com:443/watch?v=1&si=2
http://example.com?utm_campaign=a&=b&c
  https://example.com/a?gclid=1
https://example.com/a?utm_source=x and more
example.com/a?utm_source=x
ftp://example.com/a?utm_source=x
https://example.com/a?q=utm_source%3Dx
https://example.com/a?mc_cid=1&&x=2""".split("\n")
COLORS = ["#4C5BF5", "#4c5bf5", "#fff", "#0f08", "#4C5BF580", "#12345", "4C5BF5", "rgb(76, 91, 245)", "rgb(76 91 245)", "rgb(76 91 245 / 50%)",
          "rgba(76, 91, 245, 0.5)", "rgba(76, 91, 245, .25)", "rgb(100%, 0%, 50%)", "rgb(256, 0, 0)", "hsl(235, 89%, 63%)", "hsl(235deg 89% 63%)",
          "hsla(120, 100%, 25%, 0.3)", "hsl(360, 100%, 50%)", "hsl(0, 0%, 50%)", "hsl(120, 100, 50)", "RGB(1,2,3)", " #ABCDEF ", "#ABCDEF #123456",
          "rgb(1, 2)", "rgb(1, 2, 3, 2)", "#808080", "#010203", "rgb(0 0 0 / 0)"]
FILL_VALUES = {"date": "Dec 24, 2026", "time": "5:31 PM", "weekday": "Thursday", "clipboard": "a {date} b"}
FILLS = ["Today is {date}.", "{weekday}, {date} {time}", "{clipboard}!", "{{date}} is {date}", "{Date} {unknown} {", "{{{date}}}", "no tokens", "{date}{date}"]
TODAY = "2026-12-24"
ACTIONS = ["Call 010-1234-5678 or 02-123-4567", "대표번호 1588-1234", "+82 10-1234-5678", "+1 (415) 555-0132", "(415) 555-0132", "415-555-0132",
           "01012345678", "Order 110-123-456789", "4111 1111 1111 1111", "junseo@example.com, help@example.co.kr.", "See https://example.com/a(b)). Thanks",
           "서울특별시 종로구 세종대로 175", "부산광역시 해운대구 해운대해변로 264, 3층", "내일 회의", "2026-12-31", "2026. 12. 31.", "2026.12.31 15:30",
           "12월 31일(목) 오후 3시 30분에 만나요", "2027년 1월 2일", "1월 2일", "12月31日 午後3時", "2026/02/30", "Dec 31, 2026 at 3:30 PM", "31 December 2026",
           "March 3rd", "Meet on Jan 5 at 10:00", "Version 1.2.3", "10.0.0.1", "ISBN 978-3-16-148410-0", "https://example.com/2026-12-31 call 010 9999 0000",
           "a@b", "12:30", "010-1234-5678 010-1234-5678", "12월 24일", "오전 12시 2026-12-25", "2026-12-25 오전 12시", "2026-12-25 12:05 am",
           "Decide 5 things, 5 marches, Marathon 12", "Sept. 5", "5 June, 2027", "\u017fep 5"]


def build():
    today = datetime.date.fromisoformat(TODAY)
    return {
        "about": "PROTOCOL.md 13.7. Generated by spec/text_tools.py; null means the text is not a link with something to remove, or not a color.",
        "links": [{"in": s, "out": clean_link(s)} for s in LINKS],
        "colors": [{"in": s, "out": color_formats(s)} for s in COLORS],
        "placeholders": {"values": FILL_VALUES, "cases": [{"in": s, "out": fill(s, FILL_VALUES)} for s in FILLS]},
        "actions": {"today": TODAY, "cases": [{"in": s, "out": actions(s, today)} for s in ACTIONS]},
    }


if __name__ == "__main__":
    data = build()
    if "--write" in sys.argv:
        with open(VECTORS, "w", encoding="utf-8") as f:
            f.write(json.dumps(data, ensure_ascii=False, indent=1) + "\n")
    with open(VECTORS, encoding="utf-8") as f:
        same = json.load(f) == data
    print("vectors match" if same else "vectors differ")
    sys.exit(0 if same else 1)
