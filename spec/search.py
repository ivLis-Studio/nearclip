#!/usr/bin/env python3
"""Reference implementation of the keywords of items and of the search in the history (PROTOCOL.md 15.2 and 15.4) and generator of
spec/search.json.

    python3 spec/search.py            # check the vectors in spec/search.json
    python3 spec/search.py --write    # regenerate them

clean_keywords() makes the keywords of an item as they are stored and sent, find() looks for one word in a text the way it is typed,
and rank() says how well an item fits a search. Every engine has the same functions and runs the same vectors.
"""
import json, os, sys, unicodedata

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from group_rules import SPACES, one_line

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "search.json")

# ---- letters -----------------------------------------------------------------------------------------------------


def fold(text):
    """A text as it is compared: NFC, full-width letters and digits as the usual ones, and lower case where that is one character too."""
    out = []
    for c in unicodedata.normalize("NFC", text):
        if 0xFF01 <= ord(c) <= 0xFF5E:
            c = chr(ord(c) - 0xFEE0)
        lower = c.lower()
        out.append(lower if len(lower) == 1 else c)
    return "".join(out)


LEADS = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ"
VOWELS = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ"
TAILS = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ"
# Consonants of two keys. Keyboards make one letter of them when no vowel comes in between, so "ㄳ" can be the beginning of "감사".
PAIRS = {"ㄳ": "ㄱㅅ", "ㄵ": "ㄴㅈ", "ㄶ": "ㄴㅎ", "ㄺ": "ㄹㄱ", "ㄻ": "ㄹㅁ", "ㄼ": "ㄹㅂ", "ㄽ": "ㄹㅅ", "ㄾ": "ㄹㅌ", "ㄿ": "ㄹㅍ", "ㅀ": "ㄹㅎ", "ㅄ": "ㅂㅅ"}
# Vowels that become another one with one more key.
GROWING = {"ㅗ": "ㅘㅙㅚ", "ㅜ": "ㅝㅞㅟ", "ㅡ": "ㅢ"}


def _syllable(c):
    """The first consonant, the vowel and the last consonant (a space for none) of a syllable of Korean, or None."""
    n = ord(c) - 0xAC00
    return (LEADS[n // 588], VOWELS[n % 588 // 28], TAILS[n % 28]) if 0 <= n < 11172 else None


def _begins(consonant, t, i):
    """Whether t[i] is this consonant or a syllable that begins with it."""
    if i >= len(t):
        return False
    s = _syllable(t[i])
    return t[i] == consonant or (s is not None and s[0] == consonant)


def _grown(syllable, t, i):
    """Where something ends that begins at t[i] and that this syllable can still become with the next keys: "조" is on the way to "좌", "달"
    to "닭" and "각" to "가구". None when it is something else."""
    want, have = _syllable(syllable), _syllable(t[i]) if i < len(t) else None
    if want is None or have is None or want[0] != have[0]:
        return None
    if want[2] == " ":
        return i + 1 if have[1] == want[1] or have[1] in GROWING.get(want[1], "") else None
    if have[1] != want[1]:
        return None
    if have[2] == want[2] or PAIRS.get(have[2], " ")[0] == want[2]:
        return i + 1
    # The last consonant can also be the first one of the next syllable.
    stays, goes = (PAIRS[want[2]][0], PAIRS[want[2]][1]) if want[2] in PAIRS else (" ", want[2])
    after = _syllable(t[i + 1]) if i + 1 < len(t) else None
    return i + 2 if have[2] == stays and after is not None and after[0] == goes else None


def _end(w, t, i):
    """Where the match of w ends that begins at t[i], or None. Both are folded."""
    for k, c in enumerate(w):
        if i < len(t) and t[i] == c:
            i += 1
        elif c in PAIRS:
            if not (_begins(PAIRS[c][0], t, i) and _begins(PAIRS[c][1], t, i + 1)):
                return None
            i += 2
        elif c in LEADS and _begins(c, t, i):
            i += 1
        else:
            return _grown(c, t, i) if k == len(w) - 1 else None
    return i


# ---- search ------------------------------------------------------------------------------------------------------


def find(word, text):
    """The first piece of the text (in NFC) that the word stands for, or None. A consonant stands for every syllable that begins with it,
    and the last syllable for every one it can still become. Everything else has to be the same, apart from capitals and full-width forms."""
    w, t = fold(word), fold(text)
    if w:
        for i in range(len(t)):
            end = _end(w, t, i)
            if end is not None:
                return unicodedata.normalize("NFC", text)[i:end]
    return None


def words(query):
    """The words of a search."""
    return "".join(" " if c in SPACES else c for c in query).split(" ")


def _tag(word):
    """Keywords show with a # in front, so they are also looked for with one."""
    return word[1:] if len(word) > 1 and word[0] == "#" else word


def rank(query, keywords, fields):
    """How well an item fits a search: 0 when a keyword is exactly this, 1 when one begins with it, 2 when every word is in one of its
    keywords or fields, None when it does not. Results come in this order, and within it as usual."""
    wanted = [w for w in words(query) if w]
    if not wanted:
        return None
    whole = _tag(fold(" ".join(wanted)))
    folded = [fold(k) for k in keywords]
    if whole in folded:
        return 0
    if any(_end(whole, k, 0) is not None for k in folded):
        return 1
    fits = all(any(find(_tag(fold(w)), k) is not None for k in keywords) or any(find(w, f) is not None for f in fields) for w in wanted)
    return 2 if fits else None


# ---- keywords ----------------------------------------------------------------------------------------------------

MOST_KEYWORDS = 8
KEYWORD_LENGTH = 20


def clean_keywords(items):
    """The keywords of an item as they are stored and sent: names (14.2) of at most 20 characters without a # in front, none twice, and at
    most 8. The first ones count."""
    out = []
    for item in items:
        word = one_line(one_line(item, 40).lstrip("# "), KEYWORD_LENGTH)
        if word and fold(word) not in map(fold, out) and len(out) < MOST_KEYWORDS:
            out.append(word)
    return out


def keywords_key(items):
    """Decides between two changes of the same moment: the one with the greater key in UTF-8 byte order wins."""
    return "\n".join(items)


# ---- vectors -----------------------------------------------------------------------------------------------------

ACCOUNT = "국민은행 계좌번호 000000-00-000000"
FIND = [
    # Everything but Korean: the same letters, whatever their size and width.
    ("near", "Nearclip"), ("CLIP", "Nearclip"), ("clop", "Nearclip"), ("ｎｅａｒ", "Nearclip"), ("near", "ＮＥＡＲ clip"), ("ü", "ÜBER"), ("uber", "Über"), ("é", "Cafe\u0301"),
    ("cafe\u0301", "CAFÉ"), ("σ", "ΟΔΟΣ"), ("メモ", "旅行のメモ"), ("め", "メモ"), ("は", "ば"), ("剪贴", "剪贴板"), ("1234", "010-1234-5678"), ("c++", "C++ and C#"), ("#4c", "#4C5BF5"),
    ("😀", "ok 😀!"), ("", "text"), ("text", ""), ("long word", "a long word"), ("k", "\u212a"), ("e", "e\u0301e"), ("cafe", "cafe\u0301"), ("→", "a → b"),
    # A finished word.
    ("계좌", ACCOUNT), ("좌번", ACCOUNT), ("은헹", ACCOUNT), ("계좌", "\u1100\u1168\u110c\u116a"), ("은행 계", ACCOUNT),
    # On the way to it: every state of the field while 계좌 is typed.
    ("ㄱ", "내 계좌"), ("겨", "내 계좌"), ("계", "내 계좌"), ("계ㅈ", "내 계좌"), ("계조", "내 계좌"), ("계좌", "내 계좌"),
    # A consonant that moves on to the next syllable, and one that is only the first half of two.
    ("각", "가구점"), ("강", "가이드"), ("닭", "달기"), ("닭", "닭이"), ("달", "닭이"), ("닥", "닭이"), ("넋", "넉시"), ("넉", "넋이"), ("깎", "까까"), ("있", "이씨"), ("없", "업소"), ("업", "없다"),
    ("앉", "안자"), ("않", "안해"), ("안", "앉아"), ("갂", "각기"), ("갈", "가락"), ("갈", "갈비"), ("값", "갑시다"),
    # Only the last syllable is open.
    ("가번", "강번"), ("고", "과자"), ("고", "괴물"), ("구", "권리"), ("그", "긔"), ("과", "괘"), ("거", "게"), ("가", "까"), ("가", "각"), ("각", "가"), ("간", "가"), ("간", "가마"),
    # First consonants, alone, with syllables, and as the letters keyboards make of two of them.
    ("ㄱㅈ", ACCOUNT), ("ㄱㅈㅂㅎ", ACCOUNT), ("계ㅈㅂ", ACCOUNT), ("ㄱ좌", ACCOUNT), ("ㄱㅁㅇㅎ", ACCOUNT), ("ㅈㄱ", ACCOUNT), ("ㄳ", "감사합니다"), ("ㄳ", "그럼 ㄳ!"), ("ㄱㅅ", "감사합니다"), ("ㅄ", "비상구"),
    ("ㅂㅅ", "비상구"), ("ㄳ", "ㄱㅅ"), ("ㅀ", "라하"), ("ㅎㄳ", "해감사"), ("ㄲ", "가까이"), ("ㄱ", "까치"), ("ㅋㅋ", "ㅋㅋㅋ"), ("ㅇ", "강"), ("ㄴ", "간"), ("ㅏ", "가"), ("ㅏ", "ㅏ다"), ("ㅠ", "ㅠㅠ"),
    ("회의ㅅ", "회의실 B, 3층"), ("3ㅊ", "회의실 B, 3층"), ("b,", "회의실 B, 3층"), ("nearㅋㄹ", "Near클립"), ("ㄱㄴ", "가\n나"),
    # The first place where it is.
    ("가", "나각가"), ("ㄱㄱ", "가나가가"),
]
ITEM = (["계좌", "국민은행 모임통장"], ["110-000-000000", "iPhone", "메모"])
RANK = [
    ("계좌", *ITEM), ("#계좌", *ITEM), (" 계좌 ", *ITEM), ("계", *ITEM), ("ㄱㅈ", *ITEM), ("#ㄱㅈ", *ITEM), ("국민은행", *ITEM), ("국민은행 모임통장", *ITEM), ("국민은행\u3000 모임", *ITEM), ("모임", *ITEM), ("#모임", *ITEM),
    ("110", *ITEM), ("110 계좌", *ITEM), ("계좌 110", *ITEM), ("iphone 메모", *ITEM), ("iphone 사진", *ITEM), ("신한", *ITEM), ("", *ITEM), ("  ", *ITEM), ("#", *ITEM),
    ("#1f", [], ["#1F2937"]), ("#", [], ["C#"]), ("110 ＃계좌", *ITEM), ("c#", ["c# 책"], []), ("Wi-Fi", ["WI-FI"], []), ("ａｂ", ["AB"], []), ("ab", ["abc", "AB"], []), ("회의 링크", ["회의"], ["회의실 링크"]), ("링크 회의", ["회의"], ["링크"]),
    ("a b", [], ["a", "b"]), ("a b", [], ["a"]), ("hello world", [], ["world, hello"]), ("각", ["가구"], []), ("가구", ["가구점", "가구"], []),
]
KEYWORDS = [["계좌"], ["#계좌", "계좌"], ["  # 계좌  번호 "], ["\u1100\u1168\u110c\u116a", "계좌"], ["Wi-Fi", "wi-fi", "ＷＩ-ＦＩ"], ["", " ", "#", "##", "\u200b"], ["C#", "C++"], ["a\nb", "a\tb"],
            ["1", "2", "3", "4", "5", "6", "7", "8", "9"], ["", "1", "1", "2", "3", "4", "5", "6", "7", "8", "9"], ["x" * 19 + " y"], ["가" * 30], ["👨\u200d👩\u200d👧 가족"], ["a,b"], ["#" * 45 + "x"], ["a\u202eb"], []]


def build():
    return {
        "about": "PROTOCOL.md 15.2 and 15.4. Generated by spec/search.py. find: the first piece that fits, null for none. rank: null when the item does not fit.",
        "find": [{"word": w, "text": t, "out": find(w, t)} for w, t in FIND],
        "rank": [{"query": q, "keywords": k, "fields": f, "out": rank(q, k, f)} for q, k, f in RANK],
        "keywords": [{"in": k, "out": clean_keywords(k)} for k in KEYWORDS],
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
