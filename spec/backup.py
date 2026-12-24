#!/usr/bin/env python3
"""Reference implementation of the backup file (PROTOCOL.md 14.7) and generator of spec/backup-vectors.json.

    python3 spec/backup.py                    # check the vectors in spec/backup-vectors.json
    python3 spec/backup.py --write            # regenerate them
    python3 spec/backup.py --show <file> <password>

Needs the cryptography package for AES-GCM. Every engine reads the files in the vectors and writes files this script reads.
"""
import base64, hashlib, json, os, struct, sys, unicodedata

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "backup-vectors.json")
MAGIC, VERSION = b"NCBK", 1
ITERATIONS = 600_000
MOST_ITERATIONS = 5_000_000   # a file cannot keep a device busy for minutes
LONGEST_HEADER, LONGEST_RECORD = 4096, 17_825_792
CHUNK = 1_048_576


class BackupError(Exception):
    """format: no backup file, version: made by a newer Nearclip, password: wrong password, damaged: cut off or changed."""


def b64u(data): return base64.urlsafe_b64encode(data).decode().rstrip("=")
def unb64u(text): return base64.urlsafe_b64decode(text + "=" * (-len(text) % 4))


def key_of(password, salt, iterations):
    return hashlib.pbkdf2_hmac("sha256", unicodedata.normalize("NFC", password).encode("utf-8"), salt, iterations, 32)


def _aes(key):
    from cryptography.hazmat.primitives.ciphers.aead import AESGCM
    return AESGCM(key)


def records_of(manifest, clips):
    """The plaintext records: the manifest, every clip with its picture in chunks, and the end."""
    yield b"\x01" + json.dumps({"t": "backup", "v": 1, **manifest}, ensure_ascii=False, separators=(",", ":")).encode()
    for entry, blob in clips:
        yield b"\x01" + json.dumps({"t": "clip", **entry}, ensure_ascii=False, separators=(",", ":")).encode()
        for index in range(0, (len(blob or b"") + CHUNK - 1) // CHUNK):
            yield b"\x02" + entry["clip"]["id"].encode() + struct.pack(">I", index) + blob[index * CHUNK:(index + 1) * CHUNK]
    yield b"\x01" + json.dumps({"t": "end", "clips": len(clips)}, separators=(",", ":")).encode()


def write(password, manifest, clips, salt=None, iterations=ITERATIONS):
    salt = salt or os.urandom(16)
    header = json.dumps({"kdf": "pbkdf2-sha256", "iterations": iterations, "salt": b64u(salt)}, separators=(",", ":")).encode()
    aes = _aes(key_of(password, salt, iterations))
    out = [MAGIC, bytes([VERSION]), struct.pack(">I", len(header)), header]
    for counter, plain in enumerate(records_of(manifest, clips)):
        sealed = aes.encrypt(struct.pack(">IQ", 0, counter), plain, header)
        out += [struct.pack(">I", len(sealed)), sealed]
    return b"".join(out)


def read(data, password):
    """(manifest, [(entry, blob or None)]). Nothing is returned unless the whole file is intact."""
    if data[:4] != MAGIC or len(data) < 9:
        raise BackupError("format")
    if data[4] != VERSION:
        raise BackupError("version")
    length = struct.unpack(">I", data[5:9])[0]
    header = data[9:9 + length]
    try:
        assert 2 <= length <= LONGEST_HEADER and len(header) == length
        info = json.loads(header)
        salt, iterations = unb64u(info["salt"]), info["iterations"]
        assert info["kdf"] == "pbkdf2-sha256" and type(iterations) is int and 1 <= iterations <= MOST_ITERATIONS and 8 <= len(salt) <= 64
    except (AssertionError, KeyError, TypeError, ValueError):
        raise BackupError("damaged") from None
    aes, at, counter, plain = _aes(key_of(password, salt, iterations)), 9 + length, 0, []
    while at < len(data):
        size = struct.unpack(">I", data[at:at + 4])[0] if at + 4 <= len(data) else 0
        sealed = data[at + 4:at + 4 + size]
        if not 17 <= size <= LONGEST_RECORD or len(sealed) != size:
            raise BackupError("damaged")
        try:
            plain.append(aes.decrypt(struct.pack(">IQ", 0, counter), sealed, header))
        except Exception:
            raise BackupError("damaged" if counter else "password") from None
        at += 4 + size
        counter += 1
    manifest, clips, ended = None, [], False
    for record in plain:
        if ended:
            raise BackupError("damaged")
        if record[:1] == b"\x02":
            entry, blob = clips[-1] if clips else (None, None)
            if entry is None or blob is None or record[1:37].decode("ascii", "replace") != entry["clip"]["id"] \
                    or struct.unpack(">I", record[37:41])[0] * CHUNK != len(blob):
                raise BackupError("damaged")
            blob += record[41:]
        elif record[:1] == b"\x01":
            message = json.loads(record[1:])
            if message.get("t") == "backup" and manifest is None:
                manifest = {k: v for k, v in message.items() if k not in ("t", "v")}
            elif message.get("t") == "clip" and manifest is not None:
                clips.append(({k: v for k, v in message.items() if k != "t"}, bytearray() if message["clip"]["kind"] == "image" else None))
            elif message.get("t") == "end":
                ended = message.get("clips") == len(clips)
                if not ended:
                    raise BackupError("damaged")
    if manifest is None or not ended:
        raise BackupError("damaged")
    for entry, blob in clips:
        if blob is not None and (len(blob) != entry["clip"]["size"] or hashlib.sha256(blob).hexdigest() != entry["clip"]["sha"]):
            raise BackupError("damaged")
    return manifest, [(entry, bytes(blob) if blob is not None else None) for entry, blob in clips]


# ---- vectors -----------------------------------------------------------------------------------------------------

PASSWORD = "비밀번호 correct horse"
SALT = bytes(range(16))
PICTURE = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAF0lEQVR4nGPwif76//9/hv///+vvLwQAPwcI9qo6rRkAAAAASUVORK5CYII=")
MANIFEST = {"created": 1798126208000, "app": "1.7.0", "platform": "mac", "clips": 4, "pinned": 2, "images": 1}
CLIPS = [
    ({"clip": {"id": "0b7f6a0e-1111-4a6b-8c2d-000000000001", "ts": 1798000000000, "src": "11111111-2222-4333-8444-555555555555", "kind": "text",
               "text": "서울시 중구 세종대로 110", "snippet": True}, "at": 1798000000000, "pin": {"pinned": True, "ts": 1798000000000},
      "folder": {"name": "주소", "ts": 1798000001000}, "srcName": "MacBook Pro", "srcPlatform": "mac"}, None),
    ({"clip": {"id": "0b7f6a0e-1111-4a6b-8c2d-000000000002", "ts": 1798000100000, "src": "11111111-2222-4333-8444-666666666666", "kind": "text",
               "text": "https://example.com/a", "app": "Safari"}, "at": 1798000100500, "pin": {"pinned": True, "ts": 1798000200000},
      "title": "Example — 예시", "srcName": "iPhone", "srcPlatform": "ios"}, None),
    ({"clip": {"id": "0b7f6a0e-1111-4a6b-8c2d-000000000003", "ts": 1798000300000, "src": "11111111-2222-4333-8444-555555555555", "kind": "image",
               "mime": "image/png", "size": len(PICTURE), "sha": hashlib.sha256(PICTURE).hexdigest(), "w": 2, "h": 2}, "at": 1798000300000,
      "imageText": "", "srcName": "MacBook Pro", "srcPlatform": "mac"}, PICTURE),
    ({"clip": {"id": "0b7f6a0e-1111-4a6b-8c2d-000000000004", "ts": 1798000400000, "src": "11111111-2222-4333-8444-555555555555", "kind": "text",
               "text": "bold", "html": "<b>bold</b>", "rtf": b64u(b"{\\rtf1 {\\b bold}}")}, "at": 1798000400000, "srcName": "MacBook Pro", "srcPlatform": "mac"}, None),
]


def outcome(data, password):
    try:
        manifest, clips = read(data, password)
        return {"manifest": manifest, "clips": [{**entry, "blob": base64.b64encode(blob).decode()} if blob is not None else entry for entry, blob in clips]}
    except BackupError as e:
        return {"error": str(e)}


def build():
    good = write(PASSWORD, MANIFEST, CLIPS, SALT)
    empty = write("a", {**MANIFEST, "clips": 0, "pinned": 0, "images": 0}, [], SALT[::-1], 1000)
    header = 9 + struct.unpack(">I", good[5:9])[0]
    first = header + 4 + struct.unpack(">I", good[header:header + 4])[0]
    changed = bytearray(good)
    changed[first + 30] ^= 1
    last = len(good)
    at = header
    while at < len(good):
        last, at = at, at + 4 + struct.unpack(">I", good[at:at + 4])[0]
    greedy = b'{"kdf":"pbkdf2-sha256","iterations":2000000000,"salt":"AAECAwQFBgcICQoLDA0ODw"}'
    cases = [("a backup", good, PASSWORD), ("the password as macOS file dialogs and some keyboards write it", good, unicodedata.normalize("NFD", PASSWORD)),
             ("no items, fewer iterations", empty, "a"), ("wrong password", good, "비밀번호 correct horsf"), ("a changed byte", bytes(changed), PASSWORD),
             ("without the end", good[:last], PASSWORD), ("cut off in a record", good[:-3], PASSWORD), ("only the header", good[:header], PASSWORD),
             ("another file", b"PK\x03\x04 something else", "a"), ("an empty file", b"", "a"), ("from a newer version", b"NCBK\x02" + good[5:], PASSWORD),
             ("too many iterations", b"NCBK\x01" + struct.pack(">I", len(greedy)) + greedy + good[header:], PASSWORD)]
    return {"about": "PROTOCOL.md 14.7. Generated by spec/backup.py.", "chunk": CHUNK,
            "cases": [{"name": n, "password": p, "file": base64.b64encode(d).decode(), "out": outcome(d, p)} for n, d, p in cases]}


if __name__ == "__main__":
    if "--show" in sys.argv:
        with open(sys.argv[2], "rb") as f:
            shown = outcome(f.read(), sys.argv[3])
        for entry in shown.get("clips", []):
            entry.pop("blob", None)
        print(json.dumps(shown, ensure_ascii=False, indent=1))
        sys.exit("error" in shown)
    data = build()
    if "--write" in sys.argv:
        with open(VECTORS, "w", encoding="utf-8") as f:
            f.write(json.dumps(data, ensure_ascii=True, indent=1) + "\n")
    with open(VECTORS, encoding="utf-8") as f:
        same = json.load(f) == data
    print("vectors match" if same else "vectors differ")
    sys.exit(0 if same else 1)
