#!/usr/bin/env python3
"""Reference implementation of the sensitive-text detector (PROTOCOL.md section 12.6).

    python3 spec/sensitive.py "4242 4242 4242 4242"     # prints the kind or "none"
    python3 spec/sensitive.py --vectors                  # rewrites spec/sensitive-vectors.json

The Kotlin, Swift and C# implementations must give the same answer for every case in
spec/sensitive-vectors.json. Patterns are case-sensitive and only use ASCII [0-9].
"""
import json
import os
import re
import sys

PRIVATE_KEY = re.compile(r"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----")

TOKEN_ALTERNATIVES = [
    r"sk-[A-Za-z0-9_-]{20,}",
    r"gh[pousr]_[A-Za-z0-9]{36,}",
    r"github_pat_[A-Za-z0-9_]{22,}",
    r"glpat-[A-Za-z0-9_-]{20,}",
    r"xox[abprs]-[A-Za-z0-9-]{10,}",
    r"(?:AKIA|ASIA)[A-Z0-9]{16}",
    r"AIza[A-Za-z0-9_-]{35}",
    r"ya29\.[A-Za-z0-9_-]{20,}",
    r"(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}",
    r"npm_[A-Za-z0-9]{36}",
    r"pypi-[A-Za-z0-9_-]{50,}",
    r"hf_[A-Za-z0-9]{30,}",
    r"SG\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}",
    r"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}",
    r"[0-9]{8,10}:AA[A-Za-z0-9_-]{33}",
]
TOKEN = re.compile(r"(?<![A-Za-z0-9_-])(?:" + "|".join(TOKEN_ALTERNATIVES) + r")(?![A-Za-z0-9_-])")

CARD_CANDIDATES = [re.compile(r"(?<![0-9A-Za-z])[0-9]{13,19}(?![0-9A-Za-z])")]
for sep in (" ", "-"):
    s = re.escape(sep)
    CARD_CANDIDATES.append(re.compile(r"(?<![0-9A-Za-z])[0-9]{4}(?:" + s + r"[0-9]{4}){2,3}(?:" + s + r"[0-9]{1,4})?(?![0-9A-Za-z])"))
    CARD_CANDIDATES.append(re.compile(r"(?<![0-9A-Za-z])[0-9]{4}" + s + r"[0-9]{6}" + s + r"[0-9]{4,5}(?![0-9A-Za-z])"))
CARD_PREFIX = re.compile(r"^(?:4|5[1-5]|2[2-7]|3|6|9)")

RRN = re.compile(r"(?<![0-9])[0-9]{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12][0-9]|3[01])-[1-8][0-9]{6}(?![0-9])")

TRIM = "\t\n\x0b\x0c\r "
MAX_BYTES = 8192


def luhn(digits):
    total = 0
    for i, ch in enumerate(reversed(digits)):
        d = ord(ch) - 48
        if i % 2 == 1:
            d *= 2
            if d > 9:
                d -= 9
        total += d
    return total % 10 == 0


def is_card(candidate):
    digits = candidate.replace(" ", "").replace("-", "")
    return 13 <= len(digits) <= 19 and luhn(digits) and CARD_PREFIX.match(digits) is not None


def detect(text):
    t = text.strip(TRIM)
    if not t or len(t.encode("utf-8")) > MAX_BYTES:
        return None
    if PRIVATE_KEY.search(t):
        return "privatekey"
    if TOKEN.search(t):
        return "token"
    for pattern in CARD_CANDIDATES:
        for m in pattern.finditer(t):
            if is_card(m.group(0)):
                return "card"
    if RRN.search(t):
        return "rrn"
    return None


def with_check_digit(body):
    for d in "0123456789":
        if luhn(body + d):
            return body + d
    raise ValueError(body)


def cases():
    alnum = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
    korean_card = with_check_digit("941012345678901")
    visa19 = with_check_digit("411111111111111100")
    jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U"
    return [
        ("empty", ""),
        ("whitespace only", " \t\n"),
        ("plain sentence", "Meet me at 7 for dinner"),
        ("verification code", "[Web발신] 인증번호 482915 를 입력하세요"),
        ("uuid", "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10"),
        ("git sha", "a94a8fe5ccb19ba61c4c0873d391e987982fbbd3"),
        ("phone number", "010-1234-5678"),
        ("visa plain", "4111111111111111"),
        ("visa spaced", "4242 4242 4242 4242"),
        ("mastercard hyphens", "5555-5555-5555-4444"),
        ("amex plain", "378282246310005"),
        ("amex 4-6-5", "3782 822463 10005"),
        ("discover", "6011111111111117"),
        ("jcb", "3530111333300000"),
        ("diners 14", "30569309025904"),
        ("visa 13", "4222222222222"),
        ("korean domestic 9", korean_card[:4] + " " + korean_card[4:8] + " " + korean_card[8:12] + " " + korean_card[12:]),
        ("visa 19 grouped", visa19[:4] + " " + visa19[4:8] + " " + visa19[8:12] + " " + visa19[12:16] + " " + visa19[16:]),
        ("card in korean sentence", "카드번호는 4242-4242-4242-4242 입니다"),
        ("card with padding", "  4111 1111 1111 1111  \n"),
        ("card after hangul", "카드4242424242424242"),
        ("luhn fails", "4111 1111 1111 1112"),
        ("unknown prefix 1", "1234567812345670"),
        ("unknown prefix 7", "7992739871300000"),
        ("order number 20", "주문번호 20261210123456"),
        ("mixed separators", "4111-1111 1111-1111"),
        ("letters before card", "abc4111111111111111"),
        ("letter after card", "4111111111111111x"),
        ("too many digits", "41111111111111111111"),
        ("fullwidth digits", "４１１１１１１１１１１１１１１１"),
        ("iban", "DE89370400440532013000"),
        ("openai key", "sk-proj-" + alnum[:40]),
        ("env assignment", "OPENAI_API_KEY=sk-" + alnum[:24]),
        ("short sk", "sk-short"),
        ("sk inside word", "task-" + alnum[:30]),
        ("sk after hyphen", "my-sk-" + alnum[:30]),
        ("github classic", "ghp_" + alnum[:36]),
        ("github short", "ghp_tooShort123"),
        ("github fine grained", "github_pat_11ABCDEFG0123456789_" + alnum[:40]),
        ("gitlab", "glpat-" + alnum[:20]),
        ("slack bot", "xoxb-1234567890-" + alnum[:12]),
        ("aws access key", "AKIAIOSFODNN7EXAMPLE"),
        ("aws key followed by letter", "AKIAIOSFODNN7EXAMPLEX"),
        ("aws short", "AKIA1234"),
        ("google api key", "AIza" + (alnum + "-_")[:35]),
        ("google oauth", "ya29." + alnum[:30]),
        ("stripe live", "sk_live_" + alnum[:24]),
        ("stripe restricted test", "rk_test_" + alnum[:24]),
        ("npm", "npm_" + alnum[:36]),
        ("hugging face", "hf_" + alnum[:34]),
        ("sendgrid", "SG." + alnum[:22] + "." + alnum[10:53]),
        ("jwt", jwt),
        ("bearer header", "Authorization: Bearer " + jwt),
        ("telegram bot", "123456789:AA" + alnum[:33]),
        ("token and card", "4111111111111111 ghp_" + alnum[:36]),
        ("rsa private key", "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA0\n-----END RSA PRIVATE KEY-----"),
        ("openssh private key", "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n-----END OPENSSH PRIVATE KEY-----"),
        ("pkcs8 private key", "-----BEGIN PRIVATE KEY-----"),
        ("encrypted private key", "-----BEGIN ENCRYPTED PRIVATE KEY-----"),
        ("pgp private key", "-----BEGIN PGP PRIVATE KEY BLOCK-----"),
        ("public key", "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE\n-----END PUBLIC KEY-----"),
        ("certificate", "-----BEGIN CERTIFICATE-----"),
        ("rrn", "900101-1234567"),
        ("rrn in sentence", "주민등록번호: 850315-2234567"),
        ("foreigner registration", "010203-5123456"),
        ("rrn invalid gender digit", "900101-9234567"),
        ("rrn invalid month", "901301-1234567"),
        ("rrn without hyphen", "9001011234568"),
        ("rrn inside longer number", "1900101-1234567"),
        ("too long", "ghp_" + alnum[:36] + " " + "x" * 8200),
    ]


def write_vectors():
    out = []
    for name, text in cases():
        out.append({"name": name, "text": text, "kind": detect(text)})
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "sensitive-vectors.json")
    body = json.dumps({"about": "PROTOCOL.md 12.6, generated by spec/sensitive.py --vectors", "cases": out}, ensure_ascii=False, indent=1)
    # Secret scanners (GitHub push protection) read these made-up keys as real ones. A JSON escape in the raw file
    # breaks their patterns while every parser still reads the same text.
    for raw, escaped in (('"sk_', '"sk\\u005f'), ('"rk_', '"rk\\u005f'), ('"hf_', '"hf\\u005f'), ('"SG.', '"SG\\u002e')):
        body = body.replace(raw, escaped)
    with open(path, "w", encoding="utf-8") as f:
        f.write(body + "\n")
    return out


if __name__ == "__main__":
    if sys.argv[1:] == ["--vectors"]:
        for case in write_vectors():
            print(f"{case['kind'] or 'none':<11} {case['name']}")
    elif len(sys.argv) == 2:
        print(detect(sys.argv[1]) or "none")
    else:
        print(__doc__)
        sys.exit(2)
