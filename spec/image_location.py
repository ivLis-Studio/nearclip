#!/usr/bin/env python3
"""Reference implementation of PROTOCOL.md 13.5 (photos without the place they were taken) and generator of
spec/image-location-vectors.json.

    python3 spec/image_location.py            # check
    python3 spec/image_location.py --write    # regenerate

The picture itself is never touched: only metadata segments change, so there is no recompression. Stray bytes are skipped and
a cut-off part ends the search, but a location that was found is gone in any case: programs still show such files.
"""
import base64, hashlib, json, os, struct, sys, zlib

VECTORS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "image-location-vectors.json")
EXIF = b"Exif\0\0"
XMP = b"http://ns.adobe.com/xap/1.0/\0"
XMP_EXT = b"http://ns.adobe.com/xmp/extension/\0"
TYPE_SIZE = {1: 1, 2: 1, 3: 2, 4: 4, 5: 8, 6: 1, 7: 1, 8: 2, 9: 4, 10: 8, 11: 4, 12: 8}
MAX_CLEARED = 1 << 29      # Entries that all cover a large block would take minutes. No camera writes that.


class Malformed(Exception):
    pass


def clear_gps(tiff):
    """The TIFF block with an empty GPS directory and zeroed coordinates; same length. None: there is no GPS directory."""
    b = bytearray(tiff)
    if len(b) < 8 or bytes(b[:2]) not in (b"II", b"MM"):
        raise Malformed
    e = "<" if b[:2] == b"II" else ">"

    def u16(o):
        if o + 2 > len(b):
            raise Malformed
        return struct.unpack_from(e + "H", b, o)[0]

    def u32(o):
        if o + 4 > len(b):
            raise Malformed
        return struct.unpack_from(e + "I", b, o)[0]
    if u16(2) != 42:
        raise Malformed
    ifd = u32(4)
    gps = None
    for i in range(u16(ifd)):
        entry = ifd + 2 + 12 * i
        if u16(entry) == 0x8825:
            gps = u32(entry + 8)
            break
        u32(entry + 8)
    if gps is None:
        return None
    count = u16(gps)
    if gps + 2 + 12 * count > len(b):
        raise Malformed
    if count == 0:
        return None
    cleared = 0
    for i in range(count):
        entry = gps + 2 + 12 * i
        size = TYPE_SIZE.get(u16(entry + 2), 1) * u32(entry + 4)
        if size > 4:
            at = u32(entry + 8)
            cleared += size
            if at + size > len(b) or cleared > MAX_CLEARED:
                raise Malformed
            b[at:at + size] = bytes(size)
    b[gps:gps + 2 + 12 * count] = bytes(2 + 12 * count)
    return bytes(b)


def _jpeg(d):
    out, i, changed = bytearray(d[:2]), 2, False
    while i + 4 <= len(d):
        if d[i] != 0xFF:
            out += d[i:i + 1]; i += 1            # stray byte
            continue
        marker = d[i + 1]
        if marker == 0xFF:                       # fill byte
            out += d[i:i + 1]; i += 1
            continue
        if marker == 0xDA or marker == 0xD9:     # the picture starts: everything from here stays as it is
            break
        if marker == 0x01 or 0xD0 <= marker <= 0xD7:
            out += d[i:i + 2]; i += 2
            continue
        size = struct.unpack_from(">H", d, i + 2)[0]
        if size < 2 or i + 2 + size > len(d):
            break                                # cut off
        segment, body = d[i:i + 2 + size], d[i + 4:i + 2 + size]
        i += 2 + size
        if marker == 0xE1 and body.startswith(EXIF):
            try:
                tiff = clear_gps(body[len(EXIF):])
            except Malformed:
                changed = True
                continue
            if tiff is not None:
                segment = segment[:4] + EXIF + tiff
                changed = True
        elif marker == 0xE1 and (body.startswith(XMP) or body.startswith(XMP_EXT)) and b"GPS" in body:
            changed = True
            continue
        out += segment
    return bytes(out) + d[i:] if changed else None


def _png(d):
    out, i, changed = bytearray(d[:8]), 8, False
    while i + 12 <= len(d):
        size = struct.unpack_from(">I", d, i)[0]
        if i + 12 + size > len(d):
            break                                # cut off
        kind, body, chunk = d[i + 4:i + 8], d[i + 8:i + 8 + size], d[i:i + 12 + size]
        i += 12 + size
        if kind == b"eXIf":
            try:
                tiff = clear_gps(body)
            except Malformed:
                changed = True
                continue
            if tiff is not None:
                chunk = struct.pack(">I", size) + kind + tiff + struct.pack(">I", zlib.crc32(kind + tiff))
                changed = True
        elif (kind == b"iTXt" and body.startswith(b"XML:com.adobe.xmp\0") and (b"GPS" in body or body[18:19] == b"\1")) or \
                (kind in (b"tEXt", b"zTXt", b"iTXt") and body.startswith((b"Raw profile type exif\0", b"Raw profile type APP1\0", b"Raw profile type xmp\0"))):
            changed = True
            continue
        out += chunk
    return bytes(out) + d[i:] if changed else None


def without_location(d):
    """The same JPEG or PNG without GPS metadata, or the input when there is none (or it is neither)."""
    if d[:3] == b"\xff\xd8\xff":
        return _jpeg(d) or d
    if d[:8] == b"\x89PNG\r\n\x1a\n":
        return _png(d) or d
    return d


# ---- vectors -----------------------------------------------------------------------------------------------------

def tiff(e, gps=True, gps_at=None, entries=None):
    """IFD0 with Orientation = 6 and, optionally, a GPS directory with a latitude."""
    n = 2 if gps else 1
    head = (b"II" if e == "<" else b"MM") + struct.pack(e + "HI", 42, 8)
    at = 8 + 2 + 12 * n + 4
    ifd = struct.pack(e + "H", n) + struct.pack(e + "HHIHH", 0x0112, 3, 1, 6, 0)
    if not gps:
        return head + ifd + struct.pack(e + "I", 0)
    ifd += struct.pack(e + "HHII", 0x8825, 4, 1, gps_at if gps_at is not None else at) + struct.pack(e + "I", 0)
    data = at + 2 + 12 * 2 + 4
    g = struct.pack(e + "H", 2 if entries is None else entries) + struct.pack(e + "HHI4s", 1, 2, 2, b"N\0\0\0")
    g += struct.pack(e + "HHII", 2, 5, 3, data) + struct.pack(e + "I", 0) + struct.pack(e + "6I", 37, 1, 33, 1, 5916, 100)
    return head + ifd + g


def jpeg(*segments):
    body = b"".join(b"\xff" + bytes([m]) + struct.pack(">H", len(s) + 2) + s for m, s in segments)
    return b"\xff\xd8" + body + b"\xff\xda\x00\x08\x01\x01\x00\x00\x3f\x00\x12\x34\xff\x00GPS\xff\xd9"


def png(*chunks):
    def c(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    ihdr = c(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0))
    return b"\x89PNG\r\n\x1a\n" + ihdr + b"".join(c(k, b) for k, b in chunks) + c(b"IDAT", zlib.compress(b"\0\x11\x22\x33")) + c(b"IEND", b"")


def build():
    jfif = (0xE0, b"JFIF\0\x01\x02\0\0\x01\0\x01\0\0")
    xmp = XMP + b"<x:xmpmeta><rdf:Description exif:GPSLatitude='37,33.98N'/></x:xmpmeta>"
    plain = XMP + b"<x:xmpmeta><rdf:Description xmp:Rating='5'/></x:xmpmeta>"
    cases = {
        "jpeg exif little endian": jpeg(jfif, (0xE1, EXIF + tiff("<"))),
        "jpeg exif big endian": jpeg((0xE1, EXIF + tiff(">")), (0xDB, bytes(65))),
        "jpeg exif without gps": jpeg((0xE1, EXIF + tiff("<", gps=False))),
        "jpeg xmp with gps": jpeg(jfif, (0xE1, xmp), (0xE1, XMP_EXT + bytes(40) + b"GPSLongitude")),
        "jpeg xmp without gps": jpeg(jfif, (0xE1, plain)),
        "jpeg exif and xmp": jpeg((0xE1, EXIF + tiff(">")), (0xE1, xmp), (0xE1, plain)),
        "jpeg gps outside the block": jpeg((0xE1, EXIF + tiff("<", gps_at=9999))),
        "jpeg gps with too many entries": jpeg((0xE1, EXIF + tiff("<", entries=60))),
        "jpeg no metadata": jpeg(jfif),
        "jpeg truncated segment": b"\xff\xd8\xff\xe1\xff\xff" + EXIF + tiff("<"),
        "jpeg stray byte after exif": jpeg((0xE1, EXIF + tiff(">")), (0xDB, bytes(65))).replace(b"\xff\xdb", b"\0\xff\xdb", 1),
        "jpeg stray byte before xmp": jpeg(jfif, (0xE1, xmp)).replace(b"\xff\xe1", b"\x7f\xff\xe1", 1),
        "jpeg cut off after exif": jpeg((0xE1, EXIF + tiff("<")), (0xDB, bytes(65)))[:-60],
        "png exif": png((b"eXIf", tiff(">"))),
        "png xmp": png((b"iTXt", b"XML:com.adobe.xmp\0\0\0\0\0<x exif:GPSLatitude='1'/>"), (b"tEXt", b"Comment\0GPS")),
        "png raw profile": png((b"tEXt", b"Raw profile type exif\0\nexif\n 8\n")),
        "png malformed exif": png((b"eXIf", b"XX")),
        "png no metadata": png(),
        "png cut off after exif": png((b"eXIf", tiff("<")))[:-20],
        "gif": b"GIF89aGPS",
        "empty": b"",
    }
    out = []
    for name, data in cases.items():
        clean = without_location(data)
        assert without_location(clean) == clean, name
        out.append({"name": name, "in": base64.b64encode(data).decode(), "out": base64.b64encode(clean).decode(),
                    "changed": clean != data, "sha256": hashlib.sha256(clean).hexdigest()})
    return {"about": "PROTOCOL.md 13.5. Generated by spec/image_location.py; in and out are base64.", "cases": out}


if __name__ == "__main__":
    data = build()
    if "--write" in sys.argv:
        with open(VECTORS, "w", encoding="utf-8") as f:
            f.write(json.dumps(data, indent=1) + "\n")
    with open(VECTORS, encoding="utf-8") as f:
        same = json.load(f) == data
    print("vectors match" if same else "vectors differ")
    sys.exit(0 if same else 1)
