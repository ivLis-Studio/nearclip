#!/usr/bin/env python3
"""Reference implementation of what devices agree on in 1.9 (PROTOCOL.md section 16) and generator of spec/devices.json.

    python3 spec/devices.py            # check the vectors in spec/devices.json
    python3 spec/devices.py --write    # regenerate them

proof() shows who a device is (16.2), digests() sums up a history by day (16.3), pairing_link() and read_pairing_link() are the content of the
QR code (16.9), and nearby_service() and nearby_tag() are what devices call themselves over Bluetooth (16.10). The keys are the ones of
spec/test-vectors.json. The arithmetic on the curve is only good for vectors: it takes its time and lets others measure it.
"""
import base64, hashlib, hmac, json, os, sys, urllib.parse

HERE = os.path.dirname(os.path.abspath(__file__))
VECTORS = os.path.join(HERE, "devices.json")

# ---- the curve P-256 ---------------------------------------------------------------------------------------------

P = 0xffffffff00000001000000000000000000000000ffffffffffffffffffffffff
A = P - 3
B = 0x5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b
G = (0x6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296, 0x4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5)


def _add(p, q):
    if p is None or q is None:
        return p or q
    if p[0] == q[0] and (p[1] + q[1]) % P == 0:
        return None
    slope = (3 * p[0] * p[0] + A) * pow(2 * p[1], -1, P) if p == q else (q[1] - p[1]) * pow(q[0] - p[0], -1, P)
    x = (slope * slope - p[0] - q[0]) % P
    return x, (slope * (p[0] - x) - p[1]) % P


def _times(n, p):
    out = None
    while n:
        out = _add(out, p) if n & 1 else out
        p, n = _add(p, p), n >> 1
    return out


def public_key(private):
    x, y = _times(int.from_bytes(private, "big"), G)
    return b"\x04" + x.to_bytes(32, "big") + y.to_bytes(32, "big")


def shared_secret(private, public):
    x, y = int.from_bytes(public[1:33], "big"), int.from_bytes(public[33:], "big")
    if len(public) != 65 or public[0] != 4 or x >= P or y >= P or (y * y - x * x * x - A * x - B) % P:
        raise ValueError("not a point of the curve")
    return _times(int.from_bytes(private, "big"), (x, y))[0].to_bytes(32, "big")


# ---- keys --------------------------------------------------------------------------------------------------------


def derive(key, label, length):
    """derive() of section 0: HKDF-SHA256."""
    secret, out, block, n = hmac.digest(b"nearclip-v1", key, "sha256"), b"", b"", 1
    while len(out) < length:
        block = hmac.digest(secret, block + label.encode() + bytes([n]), "sha256")
        out, n = out + block, n + 1
    return out[:length]


def b64u(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode()


def from_b64u(text):
    return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


def proof(private, ephemeral, transcript):
    """Shows that a device has the private key of its identity (16.2), to the one that made the ephemeral key of this session. That one gets the
    same from its own private key and the public one of the identity. transcript: TH of 4.1."""
    return b64u(hmac.digest(derive(shared_secret(private, ephemeral), "identity", 32), transcript, "sha256"))


# ---- the history by day ------------------------------------------------------------------------------------------

DAY = 86_400_000


def _short(text):
    return hashlib.sha256(text.encode()).hexdigest()[:16]


def digests(clips):
    """What a device says about its clips, each with "id" and "ts" (16.3): for every day, newest first, how many there are and what they are,
    and one value for all of it."""
    days = {}
    for clip in clips:
        days.setdefault(clip["ts"] // DAY, []).append(clip["id"])
    items = [{"d": d, "n": len(days[d]), "x": _short("\n".join(sorted(days[d])))} for d in sorted(days, reverse=True)]
    return {"all": _short("\n".join("%d %s" % (i["d"], i["x"]) for i in items)), "items": items}


# ---- the QR code -------------------------------------------------------------------------------------------------

PAGE = "https://ivlis-studio.github.io/nearclip/pair/"
FIELDS = ("v", "id", "nm", "pf", "h", "p", "s")


def pairing_link(uri):
    """The address in the QR code for a nearclip://pair address (5.1)."""
    return PAGE + "#" + uri.split("?", 1)[1]


def read_pairing_link(text):
    """The fields of 5.1 in what was scanned or opened, in either form, or None. Whether they are any good is checked as before."""
    t = text.strip(" \t\r\n")
    for start in ("nearclip://pair?", "nearclip://pair/?", PAGE + "#", PAGE[:-1] + "#"):
        if t[:len(start)].lower() == start:
            out = {}
            for part in t[len(start):].split("&"):
                name, _, value = part.partition("=")
                if name in FIELDS:
                    out[name] = urllib.parse.unquote(value)
            return out
    return None


# ---- Bluetooth ---------------------------------------------------------------------------------------------------


def nearby_service(key, day):
    """The name of the service that the devices of a group offer on a day, a UUID (16.10)."""
    b = bytearray(derive(key, "nearby-%d" % day, 16))
    b[6], b[8] = b[6] & 0x0F | 0x40, b[8] & 0x3F | 0x80
    h = b.hex()
    return "-".join((h[:8], h[8:12], h[12:16], h[16:20], h[20:]))


def nearby_tag(key, day, device):
    """What a device adds to it, so that the others know which one it is."""
    return derive(key, "nearby-%d-%s" % (day, device), 4).hex()


# ---- vectors -----------------------------------------------------------------------------------------------------

TIME = 1_798_200_000_000
CLIPS = [
    [], [{"id": "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10", "ts": TIME}],
    [{"id": "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10", "ts": TIME}, {"id": "0c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f", "ts": TIME + 1}, {"id": "ffffffff-0000-4000-8000-000000000001", "ts": TIME - 40 * DAY}],
    [{"id": "0c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f", "ts": TIME - TIME % DAY}, {"id": "3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10", "ts": TIME - TIME % DAY - 1}, {"id": "ffffffff-0000-4000-8000-000000000001", "ts": 0}],
]
LINKS = [
    "nearclip://pair?v=1&id=3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10&nm=%EC%A4%80%EC%84%9C%EC%9D%98%20Mac%20%26%20co&pf=mac&h=192.168.0.12,10.0.0.5&p=45821&s=AAECAwQFBgcICQoLDA0ODw",
    PAGE + "#v=1&id=3f2b8c1e-9a4d-4c47-b0d2-6c1f5e8a9b10&nm=a%2Bb+c&pf=win&h=&p=45821&s=AAECAwQFBgcICQoLDA0ODw", PAGE[:-1] + "#v=1&id=x&later=1", " " + PAGE.upper().replace("/NEARCLIP/PAIR/", "/nearclip/pair/") + "#v=1\n", "NEARCLIP://pair?v=1",
    "https://ivlis-studio.github.io/nearclip/#v=1", "https://ivlis-studio.github.io.example.com/nearclip/pair/#v=1", PAGE + "?v=1", PAGE, "http://ivlis-studio.github.io/nearclip/pair/#v=1", "nearclip://share?v=1", "",
]


def build():
    with open(os.path.join(HERE, "test-vectors.json"), encoding="utf-8") as f:
        known = json.load(f)
    ecdh, key = known["ecdh"], bytes.fromhex(known["group"]["key"])
    identity, ephemeral = hashlib.sha256(b"nearclip-vector-identity").digest(), bytes.fromhex(ecdh["server_private"])
    transcript = hashlib.sha256(b"nearclip-vector-transcript").digest()
    assert public_key(ephemeral).hex() == ecdh["server_public_x963"]
    shown = proof(identity, public_key(ephemeral), transcript)
    device, day = known["ids"]["client"], TIME // DAY
    return {
        "about": "PROTOCOL.md section 16. Generated by spec/devices.py. Byte strings are lowercase hex unless the key ends in _b64u. read: null for what is no pairing link.",
        "identity": {"private": identity.hex(), "public_b64u": b64u(public_key(identity)), "ephemeral_private": ephemeral.hex(), "ephemeral_public_b64u": b64u(public_key(ephemeral)), "transcript": transcript.hex(), "proof_b64u": shown},
        "days": [{"clips": c, "out": digests(c)} for c in CLIPS],
        "links": {"make": [{"in": LINKS[0], "out": pairing_link(LINKS[0])}], "read": [{"in": t, "out": read_pairing_link(t)} for t in LINKS + [pairing_link(LINKS[0])]]},
        "nearby": [{"key": key.hex(), "day": d, "device": device, "service": nearby_service(key, d), "tag": nearby_tag(key, d, device)} for d in (day, day + 1)],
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
