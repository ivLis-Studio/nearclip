#!/usr/bin/env python3
"""Reference implementation of the titles and pictures of links (PROTOCOL.md 14.4 and 15.3) and generator of spec/link-titles.json.

    python3 spec/link_titles.py            # check the vectors in spec/link-titles.json
    python3 spec/link_titles.py --write    # regenerate them

readable() decides which links a device opens to read the title of the page, page_title() finds the title in what it got, and
page_picture() the address of its picture. legible() is how the history shows an address.
Every engine has the same functions and runs the same vectors.
"""
import base64, codecs, json, os, re, sys, unicodedata

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from group_rules import one_line
from text_tools import clean_link

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "link-titles.json")

# ---- which links -------------------------------------------------------------------------------------------------

# Names that only exist inside a network. Asking for them would tell a page's script or the network about the link.
PRIVATE = {"local", "localhost", "localdomain", "internal", "intranet", "lan", "home", "corp", "private", "test", "invalid", "onion", "arpa"}
# Words of links that do something when they are opened, or that open only once.
ONCE = set("""accept activate activation approve auth callback cancel checkout confirm confirmation decline delete download invite
invitation login logout magic magiclink oauth optout otp passcode passwd password pay payment recover recovery reject remove reset
rsvp saml secret session sessions signature signin signout sso subscribe ticket token tokens unsubscribe verification verify""".split())
# Names of query values that carry a secret, when the value looks like one: 8 or more characters with a letter and a digit.
SECRET = set("apikey code credential hash hmac jwt key pwd sid sig state".split())


def _public(host):
    """Whether a host is a name that anybody can look up, and no address."""
    if host.endswith("."):
        host = host[:-1]
    if any(c in "@:[]%\\" or ord(c) <= 0x20 for c in host):
        return False
    labels = host.split(".")
    if len(labels) < 2 or not all(labels):
        return False
    last = labels[-1]
    return not (last in PRIVATE or "ts.net" == ".".join(labels[-2:]) or all("0" <= c <= "9" for c in last) or last.startswith("0x"))


def readable(url):
    """Whether a device may open this link by itself: https on a public name, and nothing in it looks as if it worked only once."""
    if len(url.encode("utf-8")) > 2048:
        return False
    m = re.fullmatch(r"([A-Za-z]{5})://([^/?#\s]+)([^?#\s]*)(?:\?([^#\s]*))?(?:#\S*)?", url)
    if not m or m.group(1).lower() != "https":
        return False
    host, path, query = m.group(2).lower(), m.group(3), m.group(4) or ""
    if host.endswith(":443"):
        host = host[:-4]
    # As it is written, and as the system looks it up: there a full-width digit is a digit, and a soft hyphen nothing.
    try:
        looked_up = host.encode("idna").decode()
    except UnicodeError:
        return False
    if not _public(host) or not _public(looked_up):
        return False
    rest = path + "?" + query
    words = [w for w in re.split(r"[^a-z]+", rest.lower()) if w]
    if any(w in ONCE for w in words):
        return False
    for pair in query.split("&"):
        name, _, value = pair.partition("=")
        if name.lower() in SECRET and len(value) >= 8 and re.search(r"[A-Za-z]", value) and re.search(r"[0-9]", value):
            return False
    # A long run of letters and digits is a key rather than a name. Words of a title are separated.
    for piece in re.split(r"[^A-Za-z0-9]+", rest):
        if len(piece) >= 20 and re.search(r"[A-Za-z]", piece) and re.search(r"[0-9]", piece):
            return False
    return re.search(r"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", rest, re.I) is None


def to_read(text):
    """The address a device opens for a copied link, or None."""
    url = text.strip(" \t\r\n")
    url = clean_link(url) or url
    return url if readable(url) else None


# ---- the title of a page -----------------------------------------------------------------------------------------

LIMIT = 2_097_152  # 1 MiB before 1.8. YouTube has more than 800 KB in front of its title.
CHARSETS = {}
for canonical, names in {
    "utf-8": "utf-8 utf8 unicode-1-1-utf-8", "utf-16le": "utf-16 utf-16le", "utf-16be": "utf-16be",
    "cp949": "euc-kr euckr ks_c_5601-1987 ks_c_5601-1989 ksc5601 ksc_5601 korean cp949 ms949 windows-949",
    "cp932": "shift_jis shift-jis sjis x-sjis windows-31j ms932 cp932", "euc_jp": "euc-jp x-euc-jp",
    "gb18030": "gb2312 gb_2312-80 gbk x-gbk gb18030 chinese", "big5hkscs": "big5 big5-hkscs x-x-big5 cn-big5",
    "cp1252": "iso-8859-1 iso8859-1 latin1 l1 us-ascii ascii windows-1252 cp1252", "iso8859-15": "iso-8859-15 latin-9",
    "cp1251": "windows-1251 cp1251", "koi8-r": "koi8-r koi8",
}.items():
    for name in names.split():
        CHARSETS[name] = canonical
ENTITIES = {"amp": 0x26, "lt": 0x3C, "gt": 0x3E, "quot": 0x22, "apos": 0x27, "nbsp": 0xA0, "iexcl": 0xA1, "cent": 0xA2, "pound": 0xA3, "yen": 0xA5,
            "sect": 0xA7, "copy": 0xA9, "laquo": 0xAB, "reg": 0xAE, "deg": 0xB0, "middot": 0xB7, "raquo": 0xBB, "iquest": 0xBF, "times": 0xD7,
            "agrave": 0xE0, "aacute": 0xE1, "auml": 0xE4, "ccedil": 0xE7, "egrave": 0xE8, "eacute": 0xE9, "iacute": 0xED, "ntilde": 0xF1,
            "oacute": 0xF3, "ouml": 0xF6, "uacute": 0xFA, "uuml": 0xFC, "szlig": 0xDF, "ndash": 0x2013, "mdash": 0x2014, "lsquo": 0x2018,
            "rsquo": 0x2019, "ldquo": 0x201C, "rdquo": 0x201D, "bull": 0x2022, "hellip": 0x2026, "euro": 0x20AC, "trade": 0x2122}


def _charset(label):
    return CHARSETS.get(label.strip(" \t\"'").lower())


def decode(data, content_type):
    """The text of a page: byte order mark, then the charset of the Content-Type, then the one in the first 4 KB, else UTF-8.
    Bytes that do not fit become U+FFFD."""
    for mark, name in ((b"\xef\xbb\xbf", "utf-8"), (b"\xff\xfe", "utf-16le"), (b"\xfe\xff", "utf-16be")):
        if data.startswith(mark):
            return data[len(mark):].decode(name, "replace")
    m = re.search(r"charset\s*=\s*[\"']?([^\s\"';,]+)", content_type or "", re.I)
    name = _charset(m.group(1)) if m else None
    if name is None:
        head = data[:4096].decode("latin-1")
        m = re.search(r"<meta[^>]{0,400}?charset\s*=\s*[\"']?\s*([^\s\"'/>;]+)", head, re.I)
        name = _charset(m.group(1)) if m else None
        if name in ("utf-16le", "utf-16be"):  # the declaration could be read, so it is not
            name = "utf-8"
    return data.decode(name or "utf-8", "replace")


def _unescape(s):
    def one(m):
        name = m.group(1)
        if name.startswith("#"):
            digits = name[1:]
            value = int(digits[1:], 16) if digits[:1] in "xX" else int(digits)
        else:
            value = ENTITIES.get(name)
        if value is None:
            return m.group()
        return chr(value) if 0 < value <= 0x10FFFF and not 0xD800 <= value <= 0xDFFF else "\ufffd"
    return re.sub(r"&(#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[a-z]{2,6});", one, s)


SPACE = " \t\r\n\f"
SKIPPED = ("script", "style", "svg", "noscript", "template", "textarea", "iframe")


def _tag(t, i):
    """Reads the tag that starts at t[i] == "<": (name, attributes, position after it), or None when this is no opening tag."""
    n = len(t)
    j = i + 1
    while j < n and (t[j].isascii() and t[j].isalnum()):
        j += 1
    name = t[i + 1:j].lower()
    if not name or not name[0].isalpha():
        return None
    attributes = {}
    while j < n and t[j] != ">":
        if t[j] in SPACE or t[j] == "/":
            j += 1
            continue
        k = j
        while j < n and t[j] not in SPACE and t[j] not in "=/>":
            j += 1
        key = t[k:j].lower()
        while j < n and t[j] in SPACE:
            j += 1
        value = ""
        if j < n and t[j] == "=":
            j += 1
            while j < n and t[j] in SPACE:
                j += 1
            if j < n and t[j] in "\"'":
                quote = t[j]
                end = t.find(quote, j + 1)
                end = n if end < 0 else end
                value = t[j + 1:end]
                j = min(end + 1, n)
            else:
                k = j
                while j < n and t[j] not in SPACE and t[j] != ">":
                    j += 1
                value = t[k:j]
        elif j == k:  # a stray "="
            j += 1
        attributes.setdefault(key, value)
    return name, attributes, min(j + 1, n)


TITLES = ("og:title", "twitter:title", "title")
PICTURES = ("og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src")


def _said(data, content_type):
    """What an HTML page says about itself: the first value of each of these names, as it is written there."""
    t = decode(data[:LIMIT], content_type)
    lower = t.lower() if len(t.lower()) == len(t) else "".join(c.lower() if c.isascii() else c for c in t)
    found = {}
    i = t.find("<")
    while i >= 0:
        if t.startswith("<!--", i):
            end = t.find("-->", i + 4)
            i = t.find("<", end + 3) if end >= 0 else -1
            continue
        tag = _tag(t, i)
        if tag is None:
            i = t.find("<", i + 1)
            continue
        name, attributes, i = tag
        if name == "body" and any(key in found for key in TITLES):
            break
        if name == "title":
            end = lower.find("</title", i)
            found.setdefault("title", t[i:end if end >= 0 else i])
            i = end if end >= 0 else i
        elif name in SKIPPED:
            end = lower.find("</" + name, i)
            if end < 0:
                break
            i = end
        elif name == "meta":
            key = (attributes.get("property") or attributes.get("name") or "").strip(SPACE).lower()
            if key in TITLES[:2] + PICTURES and attributes.get("content"):
                found.setdefault(key, attributes["content"])
        i = t.find("<", i)
    return found


def page_title(data, content_type=""):
    """The title of an HTML page: og:title, else twitter:title, else <title>. Empty when it has none."""
    found = _said(data, content_type)
    for key in TITLES:
        title = one_line(_unescape(found.get(key, "")), 200)
        if title:
            return title
    return ""


# ---- the picture of a page ---------------------------------------------------------------------------------------


def picture_address(value, page):
    """The address a device asks for the picture a page names, or None. It has to be https on a public name like the page, but may look like a
    key: every visitor gets it. http becomes https, and what is missing comes from the address of the page (https://host/path)."""
    value = value.strip(SPACE).split("#")[0]
    if not value or value[0] == "?" or "\\" in value or any(ord(c) <= 0x20 or ord(c) == 0x7F for c in value):
        return None
    host, path = re.match(r"https://([^/?#]+)([^?#]*)", page, re.I).groups()
    scheme = re.match(r"([A-Za-z][A-Za-z0-9+.\-]*):(.*)", value, re.S)
    if scheme:
        if scheme.group(1).lower() not in ("http", "https"):
            return None
        value = scheme.group(2)
    elif value.startswith("/") and not value.startswith("//"):
        value = "//" + host + value
    elif not value.startswith("//"):
        value = "//" + host + (path[:path.rfind("/") + 1] or "/") + value
    m = re.match(r"//([^/?]+)", value)
    if not m or len(("https:" + value).encode("utf-8")) > 4096:
        return None
    host = m.group(1).lower()
    if host.endswith(":443"):
        host = host[:-4]
    try:
        looked_up = host.encode("idna").decode()
    except UnicodeError:
        return None
    return "https:" + value if _public(host) and _public(looked_up) else None


def page_picture(data, content_type, page):
    """The address of the picture an HTML page offers for previews: og:image, else twitter:image. None when it has none that can be asked for."""
    found = _said(data, content_type)
    for key in PICTURES:
        address = picture_address(_unescape(found.get(key, "")), page)
        if address:
            return address
    return None


# ---- an address to look at ---------------------------------------------------------------------------------------


def legible(address):
    """An address with its letters of other languages in place of their codes: "/wiki/%EB%8C%80…" is "/wiki/대…". What is no UTF-8, or has something in it that cannot be
    seen, stays as it is, and so does everything that means something in an address."""
    def letters(run):
        try:
            text = bytes.fromhex(run.group().replace("%", "")).decode("utf-8")
        except UnicodeDecodeError:
            return run.group()
        return run.group() if any(unicodedata.category(c)[0] in "CZ" for c in text) else text
    return re.sub(r"(?:%[89A-Fa-f][0-9A-Fa-f])+", letters, address)


# ---- vectors -----------------------------------------------------------------------------------------------------

URLS = """https://example.com/article
https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=42s
https://youtu.be/dQw4w9WgXcQ?si=AbCdEfGhIjKlMnOp
https://n.news.naver.com/article/001/0015123456?sid=105
https://github.com/ivLis-Studio/nearclip/pull/10
https://x.com/user/status/1871234567890123456?s=46&t=abc
https://www.instagram.com/p/DCabcdefghi/?igsh=MzRlODBiNWFlZA==
https://www.coupang.com/vp/products/7335597976?itemId=18741704367
https://example.com/a?utm_source=newsletter&fbclid=IwAR0abcdefghijklmnop1234567890
https://ko.wikipedia.org/wiki/%ED%81%B4%EB%A6%BD%EB%B3%B4%EB%93%9C
https://예시.kr/길
https://192.168.0.１/
https://192。168。0。1/
https://router.l\u00adocal/
HTTPS://EXAMPLE.COM:443/A
https://example.com.
https://blog.example.com/2026/12/how-to-install-python-3-12-on-a-mac
http://example.com/article
https://example.com:8443/article
https://user:pass@example.com/
https://192.168.0.1/
https://[fe80::1]/
https://0x7f.0x1/
https://2130706433/
https://printer.local/status
https://localhost/
https://intranet/page
https://nas.home/
https://laptop.tail1234.ts.net/
https://example.com/reset-password?user=1
https://example.com/account/verify/abc
https://example.com/newsletter/unsubscribe?u=5
https://example.com/login?next=/home
https://finance.example.com/item/main.naver?code=005930
https://example.com/cb?code=4f9a77e1c
https://example.com/f?key=1
https://example.com/f?key=AIzaSyA9
https://example.com/s?state=California
https://example.com/magic/3Hq8
https://example.com/s/aZ3kP09fQ1mX7vB2cD4e
https://example.com/s/abcdefghijklmnopqrstuvwxyz
https://example.com/id/12345678901234567890123
https://example.com/o/550e8400-e29b-41d4-a716-446655440000
https://docs.google.com/document/d/1AbCdEfGhIjKlMnOpQrStUvWxYz0123456789/edit
https://example.com/a b
https://
https://example..com/
https://example.com\\@evil.example/
example.com""".split("\n")
KO = "네이버 뉴스"
PAGES = [
    ("", b"<html><head><title>Hello</title></head>"),
    ("text/html; charset=utf-8", "<title>\n  여기서 복사하고,\n  저기서 붙여넣기 </title>".encode()),
    ("text/html", '<meta charset="utf-8"><title>a</title><meta property="og:title" content="Nearclip &amp; friends &#8211; 1 &lt; 2">'.encode()),
    ("text/html", b"<META NAME='twitter:title' CONTENT='From a card'><title>Page</title>"),
    ("text/html", b"<meta content='Reversed' property=og:title><title>Page</title>"),
    ("text/html", b"<meta property='og:title' content=''><title>Kept</title>"),
    ("text/html;charset=euc-kr", f"<title>{KO}</title>".encode("cp949")),
    ("text/html", (f'<meta http-equiv="Content-Type" content="text/html; charset=ks_c_5601-1987"><title>{KO}</title>').encode("cp949")),
    ("text/html", "<meta charset=Shift_JIS><title>日本語のページ</title>".encode("cp932")),
    ("text/html; charset=gb2312", "<title>中文网页</title>".encode("gb18030")),
    ("text/html; charset=big5", "<title>中文網頁</title>".encode("big5")),
    ("text/html; charset=iso-8859-1", "<title>Caf\xe9 – “ok”</title>".encode("cp1252")),
    ("text/html; charset=klingon", "<title>Übung</title>".encode()),
    ("text/html", b"\xef\xbb\xbf<title>Marked</title>"),
    ("text/html", b"\xff\xfe" + "<title>Sechzehn ß</title>".encode("utf-16le")),
    ("text/html", b"<svg><title>Icon</title></svg><title>Real</title>"),
    ("text/html", b"<!-- <title>Old</title> --><script>var a='<title>Script</title>'</script><title>New</title>"),
    ("text/html", b"<title>First</title><title>Second</title>"),
    ("text/html", b"<title>No end"),
    ("text/html", b"<h1>No title</h1>"),
    ("text/html", b"<body><title>Late</title>"),
    ("text/html", b"<title>Head</title><body><meta property=og:title content=Body>"),
    ("text/html", '<title>a\u202eb\u200b &#x202E;c&#0;&#1114112; &nbsp;d &bogus; &AMP; &amp;lt;</title>'.encode()),
    ("text/html", b"<title>" + b"x" * 250 + b"</title>"),
    ("text/html", b"<title data-x='a>b'>Quoted &gt; tag</title>"),
    ("text/html", b"a < b <title>Loose</title>"),
    ("text/html", b"<meta name = \"og:title\"   content = \"Spaced\" />"),
    ("text/html", b"<title>\xff\xfe broken</title>"),
    ("text/html", b"<titlebar>x</titlebar><title>Exact</title>"),
    ("text/html", b""),
    ("text/html", b"<title>T</title><meta property='og:image' content='https://cdn.example.com/a.png?w=1200&amp;h=630'>"),
    ("text/html", b"<meta name='twitter:image' content='/card.jpg'><meta property='og:image' content=''><title>T</title>"),
    ("text/html", b"<meta property='og:image' content='http://cdn.example.com/a.png'><meta property='og:image:secure_url' content='https://secure.example.com/a.png'>"),
    ("text/html", b"<meta property='og:image' content='http://192.168.0.1/a.png'><meta property='twitter:image:src' content='https://cdn.example.com/b.png'>"),
    ("text/html", b"<meta property=og:image content=https://cdn.example.com/1.png><meta property=og:image content=https://cdn.example.com/2.png>"),
    ("text/html", b"<meta property=og:image content=//cdn.example.com/1.png><body><title>Late</title><meta property=og:title content=Card>"),
    ("text/html", b"<title>T</title><body><meta property=og:image content=https://cdn.example.com/late.png>"),
    ("text/html", b"<meta property=og:image:width content=1200><meta itemprop=image content=https://cdn.example.com/item.png><title>T</title>"),
    ("text/html", b"<title>T</title><meta property='og:image' content='https:&#x2F;&#x2F;cdn.example.com/a.jpg?type&#x3D;w800'>"),
]
PAGE = "https://www.example.com/news/today.html?id=7"
NAMED = [
    "https://cdn.example.com/a.png", " https://cdn.example.com/a.png\n", "HTTPS://CDN.EXAMPLE.COM/A.PNG", "http://cdn.example.com/a.png", "http://cdn.example.com:80/a.png",
    "//cdn.example.com/a.png", "/a.png", "a.png", "../a.png", "img/a:b.png", "?a.png", "#a", "", "/a.png#top", "https://cdn.example.com", "https://cdn.example.com?a=1", "https:/a.png", "https:a.png", "///a.png",
    "https://opengraph.example.com/0ad94ed400c38de2e4e23d4918aa53eca632cfc6ae42d604d9c85ad20030813c/a", "https://cdn.example.com/token/550e8400-e29b-41d4-a716-446655440000.png",
    "https://cdn.example.com:443/a.png", "https://cdn.example.com:8443/a.png", "https://user:pass@cdn.example.com/a.png", "https://192.168.0.1/a.png", "https://192.168.0.１/a.png", "https://[fe80::1]/a.png",
    "https://printer.local/a.png", "https://nas/a.png", "https://laptop.tail1234.ts.net/a.png", "https://예시.kr/사진.png", "https://cdn.example.com/a b.png", "https://cdn.example.com\\@evil.example/a.png",
    "data:image/png;base64,AAAA", "javascript:alert(1)", "file:///etc/passwd", "https://cdn.example.com/" + "a" * 4072, "https://cdn.example.com/" + "a" * 4073,
]
ADDRESSES = """https://ko.wikipedia.org/wiki/%EB%8C%80%ED%95%9C%EB%AF%BC%EA%B5%AD
https://namu.wiki/w/%ed%81%b4%eb%a6%bd%eb%b3%b4%eb%93%9c
https://ko.wikipedia.org/wiki/클립보드
https://de.wikipedia.org/wiki/M%C3%BCnchen
https://example.com/%ED%9A%8C%EC%9D%98%20%EC%9E%90%EB%A3%8C.pdf?q=%EA%B0%80%26%EB%82%98&r=%2F%25#%EB%81%9D
https://example.com/%F0%9F%93%8B/%E2%80%94
https://example.com/%E1%84%92%E1%85%A1%E1%86%AB
https://example.com/?q=%C5%AC%B8%B3%BA%B8%B5%E5
https://example.com/%ED%95%9C%EA%B5
https://example.com/%C0%AF%ED%A0%80%F4%90%80%80
https://example.com/a%E2%80%AEb%E2%80%8Bc%C2%A0d%E2%80%A8e%EE%80%80f%C2%85
https://example.com/%ED%95%9C%E2%80%8D%EA%B8%80
https://example.com/100%/%zz/%E/%
https://example.com/a""".split("\n")


def build():
    return {
        "about": "PROTOCOL.md 14.4, 15.3 and 15.4. Generated by spec/link_titles.py. open: the address to read, null when the link is left alone. page: where the pages come from. "
                 "addresses: how they show.",
        "links": [{"in": u, "open": to_read(u)} for u in URLS],
        "page": PAGE,
        "pages": [{"type": t, "body": base64.b64encode(b).decode(), "title": page_title(b, t), "picture": page_picture(b, t, PAGE)} for t, b in PAGES],
        "pictures": [{"in": v, "out": picture_address(v, PAGE)} for v in NAMED],
        "addresses": [{"in": a, "out": legible(a)} for a in ADDRESSES],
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
