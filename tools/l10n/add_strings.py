#!/usr/bin/env python3
"""Writes the strings of tools/l10n/strings-<version>.json into the catalogs of the four apps, in every language.

    python3 tools/l10n/add_strings.py tools/l10n/strings-1.6.json          # write
    python3 tools/l10n/add_strings.py tools/l10n/strings-1.6.json --list   # print the name of each string per platform

One entry per string, with {0} {1} for its arguments:

    "open_on_done": {"en": "Opened on {0}", "ko": "...", "ja": "...", ...}

    Apple     apple/Shared/Localizable.xcstrings   the English text with %@            String(localized: "Opened on \\(name)")
    Android   values*/strings.xml                  the id, %1$s                        stringResource(R.string.open_on_done, name)
    Windows   Strings/*/Resources.resw             the id in PascalCase, {0}           "OpenOnDone"

Every argument is text, so numbers are passed as text too (an interpolated Int would look for %lld on Apple).
"windows" gives another resw name, "only" limits a string to some platforms, and "replaces" names an Apple key to remove.
"services" as the only platform is an entry of the Mac's Services menu, whose names the system looks up in a table of their own.
"apple" holds the languages in which Apple says it differently, for example paste in German and Japanese.
Running it again changes nothing. An Apple text that exists already keeps its translations.
"""
import json, os, re, sys
from xml.sax.saxutils import escape

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from l10n import ANDROID_RES, LANGS, ROOT, WINDOWS_STRINGS

CATALOG = os.path.join(ROOT, "apple/Shared/Localizable.xcstrings")
SERVICES = os.path.join(ROOT, "apple/macOS/ServicesMenu.xcstrings")
FOLDERS = {"en": ("values", "en-US"), "ko": ("values-ko", "ko-KR"), **LANGS}
ARGUMENT = re.compile(r"\{(\d)\}")


def apple_text(text, key=False):
    count = len(set(ARGUMENT.findall(text)))
    if count:
        text = text.replace("%", "%%")
    # The key is what the compiler makes of the interpolated text; translations may reorder two arguments.
    return ARGUMENT.sub(lambda m: "%@" if key or count == 1 else f"%{int(m.group(1)) + 1}$@", text)


def android_text(text):
    if ARGUMENT.search(text):
        text = text.replace("%", "%%")
    text = ARGUMENT.sub(lambda m: f"%{int(m.group(1)) + 1}$s", text)
    return escape(text).replace("\\", "\\\\").replace("'", "\\'").replace('"', '\\"').replace("\n", "\\n")


def windows_name(name, entry):
    return entry.get("windows") or "".join(part[:1].upper() + part[1:] for part in name.split("_"))


def wanted(entry, platform):
    return platform in entry.get("only", ("apple", "android", "windows"))


def write(path, old, new):
    if new != old:
        with open(path, "w", encoding="utf-8") as f:
            f.write(new)
    return new != old


def add_apple(strings, path=CATALOG, platform="apple"):
    raw = open(path, encoding="utf-8").read()
    data = json.loads(raw)
    rows = data["strings"]
    for entry in strings.values():
        rows.pop(entry.get("replaces"), None)
        if not wanted(entry, platform):
            continue
        key = apple_text(entry["en"], key=True)
        if any(loc.get("stringUnit", {}).get("value") for loc in rows.get(key, {}).get("localizations", {}).values()):
            continue
        own = entry.get("apple", {})
        rows[key] = {"localizations": {lang: {"stringUnit": {"state": "translated", "value": apple_text(own.get(lang, entry[lang]))}}
                                       for lang in ("ko", *LANGS)}}
    return write(path, raw, json.dumps(data, indent=2, ensure_ascii=False) + "\n")


def add_xml(path, rows, start, end, line):
    """Replaces the elements that exist and puts the others at the end."""
    raw = text = open(path, encoding="utf-8").read()
    extra = []
    for name, value in rows:
        pattern = re.compile(re.escape(start.format(name)) + r".*?" + re.escape(end), re.S)
        element = line.format(name, value)
        if pattern.search(text):
            text = pattern.sub(lambda m: element, text, count=1)
        else:
            extra.append(element)
    if extra:
        close = "</root>" if path.endswith(".resw") else "</resources>"
        indent = "  " if path.endswith(".resw") else "    "
        head, _, tail = text.rpartition(close)
        text = head.rstrip() + "\n" + "".join(indent + e + "\n" for e in extra) + close + tail
    return write(path, raw, text)


def add_android(strings, lang):
    rows = [(name, android_text(entry[lang])) for name, entry in strings.items() if wanted(entry, "android")]
    return add_xml(os.path.join(ANDROID_RES, FOLDERS[lang][0], "strings.xml"), rows,
                   '<string name="{}">', "</string>", '<string name="{}">{}</string>')


def add_windows(strings, lang):
    rows = [(windows_name(name, entry), escape(entry[lang])) for name, entry in strings.items() if wanted(entry, "windows")]
    return add_xml(os.path.join(WINDOWS_STRINGS, FOLDERS[lang][1], "Resources.resw"), rows, '<data name="{}" xml:space="preserve">',
                   "</data>", '<data name="{}" xml:space="preserve"><value>{}</value></data>')


def main():
    if len(sys.argv) < 2 or not os.path.exists(sys.argv[1]):
        print(__doc__)
        return 2
    strings = json.load(open(sys.argv[1], encoding="utf-8"))
    for name, entry in strings.items():
        missing = [lang for lang in FOLDERS if not entry.get(lang)]
        uneven = [lang for lang in FOLDERS if lang not in missing
                  and sorted(ARGUMENT.findall(entry[lang])) != sorted(ARGUMENT.findall(entry["en"]))]
        if missing or uneven:
            print(f"{name}: missing {missing}, other arguments in {uneven}")
            return 1
    if "--list" in sys.argv:
        for name, entry in strings.items():
            print(" | ".join([name if wanted(entry, "android") else "-", windows_name(name, entry) if wanted(entry, "windows") else "-",
                              apple_text(entry["en"], key=True) if wanted(entry, "apple") or wanted(entry, "services") else "-", entry["ko"]]))
        return 0
    changed = add_apple(strings) | add_apple(strings, SERVICES, "services")
    for lang in FOLDERS:
        changed = add_android(strings, lang) | add_windows(strings, lang) | changed
    print(f"{len(strings)} strings, " + ("catalogs updated" if changed else "nothing to change"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
