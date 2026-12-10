#!/usr/bin/env python3
"""Fill the Store listing languages a new package added, without uploading any images again.

    python3 docs/store/fill-listing-languages.py EXPORT.csv --version 1.4.0 [--assets-from en-us] [--out listing.csv]

EXPORT.csv is Partner Center's "Export listings" after the new package is uploaded. Every language column whose
description is empty gets its text from docs/store/microsoft-listing.json and reuses the screenshots, art and trailer
that the --assets-from column already has (Partner Center accepts those asset URLs back). Columns that already have a
listing keep everything except "What's new", which every language gets from docs/releases/VERSION/play/whatsnew-*.
Pick the result in "Import listings > Upload .csv". (build-listing-csv.py is the full refresh with local assets.)
"""
from __future__ import annotations

import argparse
import csv
import io
import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
NOTES = {"en-us": "en-US", "ko-kr": "ko-KR", "ja-jp": "ja-JP", "zh-hans": "zh-CN", "zh-hant": "zh-TW",
         "es-es": "es-ES", "de-de": "de-DE"}
ASSETS = ["DesktopScreenshot%d" % i for i in range(1, 11)] + [
    "StoreLogo720x1080", "StoreLogo1080x1080", "StoreLogo300x300", "PromoImage1920x1080",
    "TrailerToPlayAtTopOfListing", "Trailer1", "TrailerThumbnail1"]


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("export", type=Path)
    ap.add_argument("--version", required=True)
    ap.add_argument("--assets-from", default="en-us")
    ap.add_argument("--listing", type=Path, default=REPO / "docs/store/microsoft-listing.json")
    ap.add_argument("--out", type=Path, default=Path("listing.csv"))
    args = ap.parse_args()

    listing = json.loads(args.listing.read_text(encoding="utf-8"))
    rows = list(csv.reader(io.StringIO(args.export.read_bytes().decode("utf-8-sig"))))
    header, body = rows[0], rows[1:]
    if header[:4] != ["Field", "ID", "Type (Type)", "default"]:
        sys.exit(f"unexpected header {header[:4]} — is this a Partner Center listing export?")
    while header and header[-1] == "":
        header.pop()
    body = [r + [""] * (len(header) - len(r)) if len(r) < len(header) else r[:len(header)] for r in body]
    index = {r[0]: r for r in body if r and r[0]}
    codes = [c.strip().lower() for c in header[4:]]
    source = 4 + codes.index(args.assets_from)
    for col, code in enumerate(codes, start=4):
        note = REPO / "docs/releases" / args.version / "play" / ("whatsnew-" + NOTES.get(code, ""))
        if code in NOTES and note.is_file():
            index["ReleaseNotes"][col] = note.read_text(encoding="utf-8").strip()
        if index["Description"][col].strip():
            print(f"{code:<8} kept, What's new updated")
            continue
        if code not in listing:
            print(f"! no copy for {code}; left empty", file=sys.stderr)
            continue
        item = listing[code]
        values = {"Description": item["description"], "ShortDescription": item["shortDescription"],
                  "DevStudio": item["developedBy"], "CopyrightTrademarkInformation": item["copyright"],
                  "AdditionalLicenseTerms": item["additionalLicenseTerms"], "TrailerTitle1": item["trailerTitle"]}
        values.update({f"DesktopScreenshotCaption{i}": c for i, c in enumerate(item["screenshotCaptions"], 1)})
        values.update({f"Feature{i}": f for i, f in enumerate(item["features"], 1)})
        values.update({f"SearchTerm{i}": t for i, t in enumerate(item["searchTerms"], 1)})
        values.update({field: index[field][source] for field in ASSETS if field in index})
        for field, text in values.items():
            if field not in index:
                sys.exit(f"field {field} is not in the export")
            index[field][col] = text
        print(f"{code:<8} filled, assets from {args.assets_from}")
    out = io.StringIO(newline="")
    csv.writer(out, lineterminator="\r\n").writerows([header] + body)
    args.out.write_bytes(b"\xef\xbb\xbf" + out.getvalue().encode("utf-8"))
    print(args.out)
    return 0


if __name__ == "__main__":
    sys.exit(main())

