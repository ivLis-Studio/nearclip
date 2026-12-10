#!/usr/bin/env python3
"""Localization helpers for the native apps (English is the source, Korean the reference translation).

    python3 tools/l10n/l10n.py export-apple ja > /tmp/ja-apple.json   # what to translate in the Apple catalogs
    python3 tools/l10n/l10n.py merge-apple ja /tmp/ja-apple.json       # write translations into the catalogs
    python3 tools/l10n/l10n.py check [ja ...]                          # placeholders, missing and extra keys
    python3 tools/l10n/l10n.py merge-store ja 1.4.0                    # listings and What's New from /tmp/nc-l10n/ja

Language codes are Apple's (ja, zh-Hans, zh-Hant, es, de). Android and Windows folders:
    ja       values-ja        Strings/ja-JP
    zh-Hans  values-zh-rCN    Strings/zh-Hans
    zh-Hant  values-zh-rTW    Strings/zh-Hant
    es       values-es        Strings/es-ES
    de       values-de        Strings/de-DE
merge-apple serializes concurrent runs with a lock and keeps Xcode's JSON layout.
"""
import fcntl, glob, json, os, re, sys
import xml.etree.ElementTree as ET

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
LANGS = {"ja": ("values-ja", "ja-JP"), "zh-Hans": ("values-zh-rCN", "zh-Hans"), "zh-Hant": ("values-zh-rTW", "zh-Hant"),
         "es": ("values-es", "es-ES"), "de": ("values-de", "de-DE")}
# Store locale codes per language: App Store Connect, Google Play, Partner Center (docs/store/microsoft-listing.json key).
STORE_LOCALES = {"ja": (["ja"], ["ja-JP"], "ja-jp"), "zh-Hans": (["zh-Hans"], ["zh-CN"], "zh-hans"),
                 "zh-Hant": (["zh-Hant"], ["zh-TW"], "zh-hant"), "es": (["es-ES", "es-MX"], ["es-ES", "es-419"], "es-es"),
                 "de": (["de-DE"], ["de-DE"], "de-de")}
ANDROID_RES = os.path.join(ROOT, "android/app/src/main/res")
WINDOWS_STRINGS = os.path.join(ROOT, "windows/src/Nearclip.App/Strings")
APPLE_FORMAT = re.compile(r"%(?:\d+\$)?(?:ll|l|h|hh|q|z|t|j)?[@dDuUxXoOfFeEgGcCsSpaA]|%%|\$\{[A-Za-z]+\}")
ANDROID_FORMAT = re.compile(r"%(?:\d+\$)?[-#+ 0,(]*\d*(?:\.\d+)?[sdfxXoc%]")
WINDOWS_FORMAT = re.compile(r"\{\d+(?:[,:][^}]*)?\}")


def catalogs():
    return sorted(p for p in glob.glob(os.path.join(ROOT, "apple", "**", "*.xcstrings"), recursive=True)
                  if "/build/" not in p and "/.build/" not in p)


def rel(path):
    return os.path.relpath(path, ROOT)


def apple_source(key, entry):
    en = entry.get("localizations", {}).get("en", {}).get("stringUnit", {}).get("value")
    return en if en is not None else key


def placeholders(pattern, text):
    """The arguments a format string uses, as (argument number, conversion): printf positions (%2$@) and implicit
    order (%@ %lld) compare equal, so translations may reorder positional arguments. ${name} tokens and
    Windows {0} placeholders are compared as they are."""
    out, implicit = [], 0
    for p in pattern.findall(text or ""):
        if p == "%%":
            continue
        if not p.startswith("%"):
            out.append(("0", p))
            continue
        m = re.match(r"%(\d+)\$(.*)", p)
        if m:
            out.append((m.group(1), m.group(2)))
        else:
            implicit += 1
            out.append((str(implicit), p[1:]))
    return sorted(out)


def export_apple(lang):
    out = {}
    for path in catalogs():
        d = json.load(open(path, encoding="utf-8"))
        rows = {}
        for key, entry in d["strings"].items():
            if entry.get("shouldTranslate") is False or not key.strip():
                continue
            loc = entry.get("localizations", {})
            rows[key] = {"en": apple_source(key, entry),
                         "ko": loc.get("ko", {}).get("stringUnit", {}).get("value"),
                         "current": loc.get(lang, {}).get("stringUnit", {}).get("value")}
            if entry.get("comment"):
                rows[key]["comment"] = entry["comment"]
        out[rel(path)] = rows
    json.dump(out, sys.stdout, ensure_ascii=False, indent=1)
    print()


def merge_apple(lang, source):
    data = json.load(open(source, encoding="utf-8"))
    with open("/tmp/nearclip-l10n.lock", "w") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        for catalog, entries in data.items():
            path = os.path.join(ROOT, catalog)
            raw = open(path, encoding="utf-8").read()
            d = json.loads(raw)
            strings = d["strings"]
            for key, value in entries.items():
                if isinstance(value, dict):
                    value = value.get(lang) or value.get("translation")
                if key not in strings:
                    print(f"  skipped unknown key in {catalog}: {key!r}")
                    continue
                if not isinstance(value, str) or not value.strip():
                    continue
                strings[key].setdefault("localizations", {})[lang] = {"stringUnit": {"state": "translated", "value": value}}
            with open(path, "w", encoding="utf-8") as f:
                f.write(json.dumps(d, indent=2, ensure_ascii=False) + "\n")
    print(f"merged {lang} into {len(data)} catalogs")


def _json_write(path, raw, data):
    indent = 2
    for line in raw.splitlines()[1:]:
        stripped = len(line) - len(line.lstrip(" "))
        if stripped:
            indent = stripped
            break
    with open(path, "w", encoding="utf-8") as f:
        f.write(json.dumps(data, indent=indent, ensure_ascii=False) + ("\n" if raw.endswith("\n") else ""))


def merge_store(lang, version):
    """Copies a localizer's /tmp/nc-l10n/<lang>/store.json and What's New texts into docs/store and docs/releases."""
    base = os.path.join("/tmp/nc-l10n", lang)
    src = json.load(open(os.path.join(base, "store.json"), encoding="utf-8"))
    app_locales, play_locales, ms_key = STORE_LOCALES[lang]
    path = os.path.join(ROOT, "docs/store/app-store.json")
    raw = open(path, encoding="utf-8").read()
    d = json.loads(raw)
    for loc in app_locales:
        d[loc] = {k: src["app-store"][k] for k in d["en-US"] if k in src["app-store"]}
    _json_write(path, raw, d)
    path = os.path.join(ROOT, "docs/store/google-play.json")
    raw = open(path, encoding="utf-8").read()
    d = json.loads(raw)
    for loc in play_locales:
        d[loc] = {k: src["google-play"].get(k, d["en-US"][k]) for k in d["en-US"]}
    _json_write(path, raw, d)
    path = os.path.join(ROOT, "docs/store/microsoft-listing.json")
    raw = open(path, encoding="utf-8").read()
    d = json.loads(raw)
    d[ms_key] = {k: src["microsoft"].get(k, d["en-us"][k]) for k in d["en-us"]}
    _json_write(path, raw, d)
    notes = os.path.join(ROOT, "docs/releases", version)
    for name, folder, locales, pattern in (("whatsnew-play.txt", "play", play_locales, "whatsnew-{}"),
                                          ("whatsnew-appstore.txt", "app-store", app_locales, "{}.txt")):
        text_path = os.path.join(base, name)
        if not os.path.exists(text_path):
            print(f"  no {name} for {lang}")
            continue
        body = open(text_path, encoding="utf-8").read().strip() + "\n"
        for loc in locales:
            with open(os.path.join(notes, folder, pattern.format(loc)), "w", encoding="utf-8") as f:
                f.write(body)
    print(f"merged {lang} store listings ({', '.join(app_locales)} / {', '.join(play_locales)} / {ms_key})")


def android_strings(folder):
    path = os.path.join(ANDROID_RES, folder, "strings.xml")
    if not os.path.exists(path):
        return None, path
    root = ET.parse(path).getroot()
    out = {}
    for node in root:
        name = node.get("name")
        if node.get("translatable") == "false":
            continue
        if node.tag == "string":
            out[name] = "".join(node.itertext())
        elif node.tag == "plurals":
            for item in node:
                out[f"{name}#{item.get('quantity')}"] = "".join(item.itertext())
        elif node.tag == "string-array":
            for i, item in enumerate(node):
                out[f"{name}[{i}]"] = "".join(item.itertext())
    return out, path


def windows_strings(folder):
    path = os.path.join(WINDOWS_STRINGS, folder, "Resources.resw")
    if not os.path.exists(path):
        return None, path
    root = ET.parse(path).getroot()
    return {d.get("name"): (d.findtext("value") or "") for d in root.findall("data")}, path


def check(langs):
    problems = 0

    def report(msg):
        nonlocal problems
        problems += 1
        print("  " + msg)

    base_android, _ = android_strings("values")
    base_windows, _ = windows_strings("en-US")
    for lang in langs:
        android_folder, windows_folder = LANGS[lang]
        print(f"[{lang}]")
        apple_missing = 0
        for path in catalogs():
            d = json.load(open(path, encoding="utf-8"))
            for key, entry in d["strings"].items():
                if entry.get("shouldTranslate") is False or not key.strip():
                    continue
                value = entry.get("localizations", {}).get(lang, {}).get("stringUnit", {}).get("value")
                if value is None:
                    apple_missing += 1
                    continue
                if placeholders(APPLE_FORMAT, apple_source(key, entry)) != placeholders(APPLE_FORMAT, value):
                    report(f"apple {rel(path)} {key!r}: placeholders differ in {value!r}")
        if apple_missing:
            report(f"apple: {apple_missing} strings without a {lang} translation")
        strings, path = android_strings(android_folder)
        if strings is None:
            report(f"android: {rel(path)} is missing")
        else:
            for name in sorted(set(base_android) - set(strings)):
                if "#" not in name:
                    report(f"android: missing {name}")
            for name in sorted(set(strings) - set(base_android)):
                # Languages may need plural forms English has not (Spanish "many", for example).
                if "#" not in name or name.split("#")[0] + "#other" not in base_android:
                    report(f"android: extra {name}")
            for name, value in strings.items():
                source = base_android.get(name) or (base_android.get(name.split("#")[0] + "#other") if "#" in name else None)
                if source is not None and placeholders(ANDROID_FORMAT, source) != placeholders(ANDROID_FORMAT, value):
                    report(f"android {name}: placeholders differ in {value!r}")
            raw = open(path, encoding="utf-8").read()
            if re.search(r"(?<!\\)'", re.sub(r"<!--.*?-->", "", raw, flags=re.S).split("<resources", 1)[-1]):
                report("android: unescaped apostrophe (write \\')")
        strings, path = windows_strings(windows_folder)
        if strings is None:
            report(f"windows: {rel(path)} is missing")
        else:
            for name in sorted(set(base_windows) - set(strings)):
                report(f"windows: missing {name}")
            for name in sorted(set(strings) - set(base_windows)):
                report(f"windows: extra {name}")
            for name, value in strings.items():
                if name in base_windows and placeholders(WINDOWS_FORMAT, base_windows[name]) != placeholders(WINDOWS_FORMAT, value):
                    report(f"windows {name}: placeholders differ in {value!r}")
    print("ok" if problems == 0 else f"{problems} problem(s)")
    return 1 if problems else 0


def main():
    if len(sys.argv) >= 3 and sys.argv[1] == "export-apple":
        export_apple(sys.argv[2])
    elif len(sys.argv) == 4 and sys.argv[1] == "merge-apple":
        merge_apple(sys.argv[2], sys.argv[3])
    elif len(sys.argv) == 4 and sys.argv[1] == "merge-store":
        merge_store(sys.argv[2], sys.argv[3])
    elif len(sys.argv) >= 2 and sys.argv[1] == "check":
        return check(sys.argv[2:] or list(LANGS))
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())

