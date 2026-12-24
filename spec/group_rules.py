#!/usr/bin/env python3
"""Reference implementation of what the devices of a group agree on in 1.7 (PROTOCOL.md 14.2, 14.5 and 14.6) and generator of
spec/group-rules.json.

    python3 spec/group_rules.py            # check the vectors in spec/group-rules.json
    python3 spec/group_rules.py --write    # regenerate them

Every engine has the same functions and runs the same vectors.
"""
import json, os, re, sys, unicodedata

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "group-rules.json")

# ---- names -------------------------------------------------------------------------------------------------------

SPACES = set("\t\n\v\f\r \u0085\u00a0\u1680\u2028\u2029\u202f\u205f\u3000") | {chr(c) for c in range(0x2000, 0x200B)}
HIDDEN = {0x200B, 0x200E, 0x200F, 0xFEFF, *range(0x202A, 0x202F), *range(0x2060, 0x2065), *range(0x2066, 0x206A)}


def one_line(text, limit):
    """NFC, every run of white space as one space, no control characters and no marks that hide or reorder text, cut to
    `limit` code points, without spaces at the ends."""
    out = []
    for c in unicodedata.normalize("NFC", text):
        if c in SPACES:
            if out and out[-1] != " ":
                out.append(" ")
        elif ord(c) >= 0x20 and not 0x7F <= ord(c) <= 0x9F and ord(c) not in HIDDEN:
            out.append(c)
    return "".join(out).strip(" ")[:limit].rstrip(" ")


def folder_name(text):
    """The name of a folder as it is stored, compared and sent. Empty: no folder."""
    return one_line(text, 40)


def app_name(text):
    """The name of the app something was copied from. Empty: not known."""
    return one_line(text, 60)


# ---- what a device gets ------------------------------------------------------------------------------------------

KINDS = ("text", "link", "image", "file", "code")


def is_link(text):
    """A text that is one http(s) address, apart from spaces around it."""
    t = text.strip(" \t\r\n")
    m = re.fullmatch(r"([A-Za-z]{4,5})://[^/?#\s]\S*", t)  # no re.I: it would take a long s (U+017F) for an s
    return m is not None and m.group(1).lower() in ("http", "https") and len(t.encode("utf-8")) <= 8192


def clean_rule(item):
    """A received rule without what this version does not know, or None when it is malformed. No "kinds": every kind.
    No "when": at any time."""
    rule = {}
    if item.get("kinds") is not None:
        if not isinstance(item["kinds"], list):
            return None
        kinds = [k for k in KINDS if k in item["kinds"]]
        if len(kinds) < len(KINDS):
            rule["kinds"] = kinds
    when = item.get("when")
    if when is not None:
        def whole(v, low, high):
            return isinstance(v, int) and not isinstance(v, bool) and low <= v <= high
        if not isinstance(when, dict) or not isinstance(when.get("days"), list) or not when["days"]:
            return None
        if not all(whole(d, 1, 7) for d in when["days"]) or not whole(when.get("from"), 0, 1439) or not whole(when.get("to"), 0, 1439):
            return None
        rule["when"] = {"days": sorted(set(when["days"])), "from": when["from"], "to": when["to"]}
    return rule


def rule_key(rule):
    """Decides between two rules of the same moment: the one with the greater key wins. Plain ASCII, compared byte by byte."""
    when = rule.get("when")
    hours = "%s %d-%d" % (",".join(map(str, when["days"])), when["from"], when["to"]) if when else ""
    return (",".join(rule["kinds"]) if "kinds" in rule else "*") + "|" + hours


def allows(rule, kind, weekday, minute, slack=0):
    """Whether a device with this rule gets something of `kind` that was copied on `weekday` (1 = Monday) at `minute` of the day,
    both in local time. `slack` widens the time by that many minutes at both ends."""
    if "kinds" in rule and kind not in rule["kinds"]:
        return False
    if "when" not in rule:
        return True
    days, start, end = rule["when"]["days"], rule["when"]["from"], rule["when"]["to"]
    length = (end - start) % 1440 or 1440
    now = (weekday - 1) * 1440 + minute
    for day in days:
        since = (now - ((day - 1) * 1440 + start - slack)) % 10080
        if since < length + 2 * slack:
            return True
    return False


# ---- files that arrive by themselves -----------------------------------------------------------------------------

def reception(size, metered, wifi, mobile):
    """What to do with an offered file of `size` bytes: "accept", "wifi" (wait for a connection that is not metered) or "ask".
    `wifi` and `mobile` are the largest sizes taken without asking, None for any size. 0 takes nothing."""
    def fits(limit):
        return limit is None or (limit > 0 and size <= limit)
    if not fits(wifi):
        return "ask"
    return "accept" if not metered or fits(mobile) else "wifi"


def older(app, version):
    """Whether an app version such as "1.6.0" is older than `version`. An unknown one is."""
    m = re.match(r"([0-9]{1,6})\.([0-9]{1,6})(?:\.([0-9]{1,6}))?", app or "")
    return m is None or tuple(int(x or 0) for x in m.groups()) < tuple(int(x) for x in version.split("."))


# ---- vectors -----------------------------------------------------------------------------------------------------

NAMES = ["Work", "  Work  ", "회사", "\u1112\u116c\u1109\u1161", "A\tB\n C", "\u3000旅行\u3000メモ ", "", "   ", "\u200b", "a\u202eb", "Cafe\u0301",
         "👨\u200d👩\u200d👧 Family", "x" * 45, "ab " * 20, "Tel\u0000\u0007", "\ufeffNote", "a\u00a0\u00a0b", "\u0085next"]
LINKS = ["https://example.com", " https://example.com/a?b=c#d \n", "HTTP://EXAMPLE.COM/ü", "http://localhost:3000", "https://", "https:///a", "https://example.com/a b",
         "see https://example.com", "ftp://example.com", "example.com", "https://예시.kr/길", "https://example.com\nhttps://example.org", "",
         "http\u017f://example.com", "https://example.com/a\u3000b", "https://example.com/" + "a" * 8172, "https://example.com/" + "a" * 8173, "https://?q=1"]
WORK = {"kinds": ["link"], "when": {"days": [1, 2, 3, 4, 5], "from": 540, "to": 1080}}
NIGHT = {"when": {"days": [5], "from": 1320, "to": 120}}
RULES = [({}, "image", 7, 0), ({"kinds": []}, "text", 1, 0), ({"kinds": ["link"]}, "link", 1, 0), ({"kinds": ["link"]}, "text", 1, 0),
         (WORK, "link", 1, 540), (WORK, "link", 1, 539), (WORK, "link", 5, 1079), (WORK, "link", 5, 1080), (WORK, "link", 6, 600), (WORK, "text", 1, 600),
         (NIGHT, "text", 5, 1320), (NIGHT, "text", 6, 0), (NIGHT, "text", 6, 119), (NIGHT, "text", 6, 120), (NIGHT, "text", 5, 60), (NIGHT, "text", 5, 1319),
         ({"when": {"days": [7], "from": 1380, "to": 60}}, "text", 1, 30), ({"when": {"days": [7], "from": 1380, "to": 60}}, "text", 7, 30),
         ({"when": {"days": [3], "from": 0, "to": 0}}, "text", 3, 1439), ({"when": {"days": [3], "from": 0, "to": 0}}, "text", 4, 0),
         ({"when": {"days": [3], "from": 600, "to": 600}}, "text", 4, 599), ({"when": {"days": [3], "from": 600, "to": 600}}, "text", 4, 600)]
RAW = [{}, {"kinds": ["link", "text"]}, {"kinds": ["text", "link", "image", "file", "code"]}, {"kinds": ["video"]}, {"kinds": "link"}, {"kinds": None, "when": None},
       {"when": {"days": [5, 1, 1], "from": 540, "to": 1080}}, {"when": {"days": [], "from": 0, "to": 0}}, {"when": {"days": [0], "from": 0, "to": 0}},
       {"when": {"days": [1], "from": 0, "to": 1440}}, {"when": {"days": [1], "from": -1, "to": 5}}, {"when": {"days": [1], "from": 5}}, {"when": []},
       {"when": {"days": [1, "2"], "from": 0, "to": 5}}, {"kinds": ["code", "image", "image"], "when": {"days": [7], "from": 1, "to": 1}}]
MB = 1_000_000
SIZES = [(5 * MB, False, 30 * MB, 10 * MB), (30 * MB, False, 30 * MB, 10 * MB), (30 * MB + 1, False, 30 * MB, 10 * MB), (5 * MB, True, 30 * MB, 10 * MB),
         (20 * MB, True, 30 * MB, 10 * MB), (40 * MB, True, 30 * MB, 10 * MB), (5 * MB, True, 30 * MB, 0), (0, True, 30 * MB, 0), (0, False, 0, 0),
         (900 * MB, False, None, 10 * MB), (900 * MB, True, None, 10 * MB), (900 * MB, True, None, None), (20 * MB, True, 10 * MB, None), (5 * MB, True, 10 * MB, None)]
VERSIONS = ["1.6.0", "1.7.0", "1.7", "1.10.0", "2.0.0", "", None, "dev", "1.6.9-beta", "1.7.0-beta", "0.9"]


def build():
    return {
        "about": "PROTOCOL.md 14.2, 14.5 and 14.6. Generated by spec/group_rules.py.",
        "folderNames": [{"in": s, "out": folder_name(s)} for s in NAMES],
        "links": [{"in": s, "out": is_link(s)} for s in LINKS],
        "clean": [{"in": r, "out": clean_rule(r)} for r in RAW],
        "keys": [{"rule": r, "key": rule_key(r)} for r in filter(lambda r: r is not None, map(clean_rule, RAW))],
        "allows": [{"rule": r, "kind": k, "weekday": d, "minute": m, "out": allows(r, k, d, m), "slack2": allows(r, k, d, m, 2)} for r, k, d, m in RULES],
        "reception": [{"size": s, "metered": n, "wifi": a, "mobile": b, "out": reception(s, n, a, b)} for s, n, a, b in SIZES],
        "older": [{"app": v, "than": "1.7.0", "out": older(v, "1.7.0")} for v in VERSIONS],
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
