#!/usr/bin/env python3
"""Holds promo/screens.json, the list of the real screenshots for the pictures of the stores, against the reference implementations in spec/,
and says which screenshots are missing or have the wrong size.

    python3 promo/tools/check-screens.py            # the data, then what is in the folder
    python3 promo/tools/check-screens.py --data     # the data alone
"""
import datetime, json, re, struct, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "spec"))
import kinds, meaning, sensitive
from link_titles import legible

PLAN = json.loads((ROOT / "promo/screens.json").read_text("utf-8"))
# Nothing of this may show in the App Store (guideline 2.3.10).
OTHERS = re.compile(r"android|windows|google|microsoft|galaxy|pixel|(?<![a-z])pc(?![a-z])", re.I)
TODAY = datetime.date(2026, 12, 29)
problems = []


def wrong(*words):
    problems.append(" ".join(map(str, words)))


def shown(item, texts):
    """The text or the title of an item in this language."""
    return item.get("text") or texts["items"].get(item["id"], "")


def on(item, folder):
    """An item as it is in the pictures of one folder."""
    return {key: value for key, value in {**item, **item.get("on", {}).get(folder, {})}.items() if value is not None}


def as_found(item, texts, group):
    """An item as the search sees it (PROTOCOL.md 15.4 and 16.7)."""
    text = shown(item, texts)
    app = {**texts["apps"], **PLAN["apps"][group]}[item["app"]] if "app" in item else ""
    fields = [texts[group][item["from"]], app, texts["folders"].get(item.get("folder"), "")]
    kind = item.get("kind", "text")
    fields += [text, item["url"], legible(item["url"])] if kind == "link" else [] if kind == "image" else [text]
    return {"keywords": texts["keywords"] if item.get("keywords") else [], "fields": [f for f in fields if f],
            "kinds": kinds.kinds(text) if kind == "text" else [kind], "day": (TODAY - datetime.timedelta(item.get("days", 0))).isoformat()}


def check_data():
    items, states = PLAN["items"], PLAN["states"]
    for language in PLAN["languages"]:
        texts = PLAN["texts"][language]
        for item in items:
            text = shown(item, texts)
            if item.get("kind") == "image":
                continue
            if not text:
                wrong(language, item["id"], "has no text")
                continue
            if sensitive.detect(text):
                wrong(language, item["id"], "would be hidden:", sensitive.detect(text))
            found = kinds.kinds(text)
            if item.get("folder") == "contacts" and "phone" not in found or item.get("folder") == "colors" and "color" not in found:
                wrong(language, item["id"], "is", found)
        if len(kinds.pieces(texts["items"]["row"])) != 4:
            wrong(language, "the row has", len(kinds.pieces(texts["items"]["row"])), "cells")
        if len(set(texts["folders"].values())) != 4:
            wrong(language, "two folders have the same name")
        for group in ("apple", "all"):
            ranks = [(meaning.rank(texts["search"], as_found(item, texts, group), TODAY, 1), n) for n, item in enumerate(items)]
            hits = [items[n]["id"] for rank, n in sorted((r, n) for r, n in ranks if r is not None)]
            if hits != states["search"]["hits"]:
                wrong(language, group, repr(texts["search"]), "finds", hits)
        if OTHERS.search(json.dumps([texts["apple"], texts["apps"], PLAN["apps"]["apple"], texts["items"], texts["sent"]], ensure_ascii=False)):
            wrong(language, "names another platform in what the App Store shows")
    for item in items:
        for key in ("file", "picture"):
            if key in item and not (ROOT / item[key]).exists():
                wrong(item[key], "does not exist")
    files = [picture["file"] for picture in PLAN["pictures"]]
    folders = {file.split("/")[0] for file in files}
    for item in items:
        for folder in item.get("on", {}):
            if folder not in folders or on(item, folder)["from"] not in PLAN["groups"]["all"]:
                wrong(item["id"], "changes for", folder, "in a way that nobody can follow")
    if len(set(files)) != len(files):
        wrong("a file is in the list twice")
    for picture in PLAN["pictures"]:
        kind = "computers" if picture["self"] in ("mac", "work") else "phones"
        if kind not in states[picture["state"]]:
            wrong(picture["file"], "has a state that is not described for", kind)
    print(f"{len(files)} pictures in {len(PLAN['languages'])} languages, {len({p['state'] for p in PLAN['pictures']})} states, {len(items)} items per language")


def size(file):
    """The width and height of a PNG, and whether it can be seen through."""
    head = file.read_bytes()[:33]
    if head[:8] != b"\x89PNG\r\n\x1a\n":
        return None
    width, height, _, color = struct.unpack(">IIBB", head[16:26])
    return width, height, color in (4, 6)


def check_files():
    folder, missing = ROOT / PLAN["folder"], []
    for picture in PLAN["pictures"]:
        for language in PLAN["languages"]:
            file = folder / picture["file"].replace("{lang}", language)
            if not file.exists():
                missing.append(str(file.relative_to(folder)))
                continue
            there = size(file)
            if there is None:
                wrong(file, "is no PNG")
            elif "size" in picture and list(there[:2]) != picture["size"]:
                wrong(file, "is", there[:2], "instead of", picture["size"])
    all_files = len(PLAN["pictures"]) * len(PLAN["languages"])
    print(f"{all_files - len(missing)} of {all_files} screenshots are in {PLAN['folder']}")
    if missing and len(missing) < all_files:
        print("missing:", *missing, sep="\n  ")


if __name__ == "__main__":
    check_data()
    if "--data" not in sys.argv:
        check_files()
    print("\n".join(problems) or "nothing is wrong")
    sys.exit(bool(problems))
