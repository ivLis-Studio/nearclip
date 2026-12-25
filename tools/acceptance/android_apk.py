#!/usr/bin/env python3
"""What R8 may have broken in a release APK, found without a device.

R8 renames and removes what the code does not use. It cannot see what is only found by its name, and this follows those names:

* the manifest names activities, services, receivers, providers and classes for the start,
* native methods and the functions in the libraries of every processor belong together, and libraries look up classes and members,
* META-INF/services names classes, and the code loads some with Class.forName,
* the language models and the notices are files that are opened by their name.

  python3 tools/acceptance/android_apk.py Nearclip-Android.apk [--mapping mapping.txt]

The mapping of the same build tells what a class was called before. Only the standard library is needed.
"""
import argparse, collections, os, re, struct, sys, zipfile

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
PLATFORM = re.compile(r"(java|javax|android|dalvik|libcore|sun|org\.json|org\.xml|com\.android\.internal)\.")
CLASS_NAME = re.compile(r"(?:[a-z][\w]*\.)+[A-Z]\w*(?:\$\w+)*")
CONSTANT = re.compile(r"[A-Z0-9_]+")
# Kept by proguard-rules.pro with all of their members, because native code looks for them.
KEPT = re.compile(r"com\.googlecode\.(tesseract|leptonica)\.android\.|studio\.ivlis\.nearclip\.core\.tailnet\.TailnetNative$")
# Shizuku starts it in a process of its own, by its name.
HELPER = "studio.ivlis.nearclip.runtime.ClipboardUserService"
# Loaded by name and not there, which the library expects.
OPTIONAL = {
    "kotlin.reflect.jvm.internal.ReflectionFactoryImpl": "kotlin-reflect is not used",
    "androidx.compose.ui.platform.AndroidCompositionLocals_androidKt": "only for Compose 1.6 and older",
}


# ---- dex files ---------------------------------------------------------------------------------------------------

def uleb(b, i):
    value = shift = 0
    while True:
        c = b[i]
        i += 1
        value |= (c & 0x7F) << shift
        if c < 0x80:
            return value, i
        shift += 7


# The lengths of Dalvik's instructions in units of two bytes, by the first byte.
LENGTHS = {}
for span, units in (("00-01", 1), ("02", 2), ("03", 3), ("04", 1), ("05", 2), ("06", 3), ("07", 1), ("08", 2), ("09", 3), ("0a-12", 1), ("13", 2), ("14", 3), ("15-16", 2),
                    ("17", 3), ("18", 5), ("19-1a", 2), ("1b", 3), ("1c", 2), ("1d-1e", 1), ("1f-20", 2), ("21", 1), ("22-23", 2), ("24-26", 3), ("27-28", 1), ("29", 2),
                    ("2a-2c", 3), ("2d-3d", 2), ("3e-43", 1), ("44-6d", 2), ("6e-72", 3), ("73", 1), ("74-78", 3), ("79-8f", 1), ("90-af", 2), ("b0-cf", 1), ("d0-e2", 2),
                    ("e3-f9", 1), ("fa-fb", 4), ("fc-fd", 3), ("fe-ff", 2)):
    first, _, last = span.partition("-")
    for op in range(int(first, 16), int(last or first, 16) + 1):
        LENGTHS[op] = units

Method = collections.namedtuple("Method", "name access code")


class Dex:
    """The classes of a dex file with their methods and fields, by the names they have now ("a.b.C")."""

    def __init__(self, data):
        self.b = data
        sizes = struct.unpack_from("<14I", data, 56)
        def table(n, form): return [struct.unpack_from(form, data, sizes[n + 1] + i * struct.calcsize(form)) for i in range(sizes[n])]
        self.strings = [self._string(o) for (o,) in table(0, "<I")]
        types = [self._name(self.strings[i]) for (i,) in table(2, "<I")]
        fields = [self.strings[n] for _, _, n in table(6, "<HHI")]
        self.methods = [(types[c], self.strings[n]) for c, _, n in table(8, "<HHI")]
        self.classes = {}
        for c, _, _, _, _, _, body, _ in table(10, "<8I"):
            self.classes[types[c]] = self._members(body, fields) if body else ([], [])

    @staticmethod
    def _name(descriptor):
        return descriptor[1:-1].replace("/", ".") if descriptor.startswith("L") else descriptor

    def _string(self, o):
        _, o = uleb(self.b, o)
        return self.b[o:self.b.index(b"\0", o)].decode("utf-8", "replace")

    def _members(self, i, names):
        counts = []
        for _ in range(4):
            n, i = uleb(self.b, i)
            counts.append(n)
        fields, methods = [], []
        for n in counts[:2]:
            at = 0
            for _ in range(n):
                step, i = uleb(self.b, i)
                _, i = uleb(self.b, i)
                at += step
                fields.append(names[at])
        for n in counts[2:]:
            at = 0
            for _ in range(n):
                step, i = uleb(self.b, i)
                access, i = uleb(self.b, i)
                code, i = uleb(self.b, i)
                at += step
                methods.append(Method(self.methods[at][1], access, code))
        return methods, fields

    def references(self, code):
        """The texts and the calls in a method."""
        texts, calls = [], []
        at = code + 16
        end = at + 2 * struct.unpack_from("<I", self.b, code + 12)[0]
        while at < end:
            unit, index = struct.unpack_from("<HH", self.b, at)
            op, kind = unit & 0xFF, unit >> 8
            if op == 0 and kind in (1, 2, 3):  # the tables of a switch, the content of an array
                if kind == 3:
                    at += 2 * ((index * struct.unpack_from("<I", self.b, at + 4)[0] + 1) // 2 + 4)
                else:
                    at += 2 * (index * (2 if kind == 1 else 4) + (4 if kind == 1 else 2))
                continue
            if op == 0x1A:
                texts.append(self.strings[index])
            elif op == 0x1B:
                texts.append(self.strings[struct.unpack_from("<I", self.b, at + 2)[0]])
            elif 0x6E <= op <= 0x72 or 0x74 <= op <= 0x78:
                calls.append(self.methods[index])
            at += 2 * LENGTHS[op]
        return texts, calls


# ---- libraries and the manifest ----------------------------------------------------------------------------------

class Library:
    """What a shared library exports, and the alignment of its segments."""

    def __init__(self, data):
        self.b = data
        self.is64 = data[4] == 2
        programs, sections = struct.unpack_from("<QQ" if self.is64 else "<II", data, 32 if self.is64 else 28)
        size, count, section_size, section_count, _ = struct.unpack_from("<5H", data, 54 if self.is64 else 42)
        self.alignment = [
            struct.unpack_from("<Q" if self.is64 else "<I", data, at + (48 if self.is64 else 28))[0]
            for at in range(programs, programs + size * count, size) if struct.unpack_from("<I", data, at)[0] == 1
        ]
        heads = [struct.unpack_from("<IIQQQQIIQQ" if self.is64 else "<10I", data, sections + i * section_size) for i in range(section_count)]
        self.exported = set()
        for head in heads:
            if head[1] != 11:  # the dynamic symbols
                continue
            names = heads[head[6]][4]
            for at in range(head[4], head[4] + head[5], head[9]):
                name, section = struct.unpack_from("<I", data, at)[0], struct.unpack_from("<H", data, at + (6 if self.is64 else 14))[0]
                if name and section:
                    self.exported.add(self.text(names + name))

    def text(self, at):
        return self.b[at:self.b.index(b"\0", at)].decode("utf-8", "replace")

    def texts(self):
        """Everything in it that could be the name of a class or a method."""
        return {m.decode() for m in re.findall(rb"\0([A-Za-z_$][\w$/;<>]{2,200})(?=\0)", self.b)}


def manifest_texts(data):
    """The attributes in Android's binary XML: (element, attribute, text)."""
    def strings(at):
        count, _, flags, start, _ = struct.unpack_from("<5I", data, at + 8)
        for offset in struct.unpack_from(f"<{count}I", data, at + 28):
            i = at + start + offset
            if flags & 0x100:  # UTF-8, with the lengths in characters and in bytes in front
                for _ in range(2):
                    i += 2 if data[i] & 0x80 else 1
                yield data[i:data.index(b"\0", i)].decode("utf-8", "replace")
            else:
                length = struct.unpack_from("<H", data, i)[0]
                yield data[i + 2:i + 2 + 2 * length].decode("utf-16le", "replace")

    pool, at = [], struct.unpack_from("<H", data, 2)[0]
    while at < len(data):
        kind, head, size = struct.unpack_from("<HHI", data, at)
        if kind == 1:
            pool = list(strings(at))
        elif kind == 0x102:  # the start of an element
            _, name, start, each, count = struct.unpack_from("<IIHHH", data, at + head)
            for i in range(count):
                _, attribute, text = struct.unpack_from("<III", data, at + head + start + i * each)
                if text != 0xFFFFFFFF:
                    yield pool[name], pool[attribute], pool[text]
        at += size


# ---- the checks --------------------------------------------------------------------------------------------------

def read_mapping(path):
    """What the classes were called before, and their members: {now: before}, {before: [(before, now)]}."""
    before, members, current = {}, collections.defaultdict(list), None
    with open(path, encoding="utf-8") as f:
        for line in f:
            if line.lstrip().startswith("#") or " -> " not in line:
                continue
            old, new = line.strip().rsplit(" -> ", 1)
            if not line.startswith(" "):
                current = old
                before[new.rstrip(":")] = old
            else:
                name = re.sub(r"\(.*", "", re.sub(r"^\d+:\d+:", "", old)).split(" ")[-1]
                if "." not in name:  # one that was moved here from another class
                    members[current].append((name, new))
    return before, members


def jni_name(cls, method):
    def escaped(s): return "".join(c if c.isascii() and c.isalnum() else "_" if c in "./" else "_1" if c == "_" else f"_0{ord(c):04x}" for c in s)
    return f"Java_{escaped(cls)}_{escaped(method)}"


def check(apk, mapping=None):
    """The faults that were found, and what was looked at."""
    faults, seen = [], []
    with zipfile.ZipFile(apk) as z:
        files = {n: z.read(n) for n in z.namelist() if not n.startswith("res/")}
    dexes = [Dex(files[n]) for n in sorted(files) if re.fullmatch(r"classes\d*\.dex", n)]
    classes = {name: members for d in dexes for name, members in d.classes.items()}
    before, members = read_mapping(mapping) if mapping else ({}, {})
    renamed = {old for new, old in before.items() if old != new}

    def called(name): return f"{name} ({before[name]})" if before.get(name, name) != name else name

    # The manifest.
    package = next(t for e, a, t in manifest_texts(files["AndroidManifest.xml"]) if (e, a) == ("manifest", "package"))
    named = set()
    for element, attribute, text in manifest_texts(files["AndroidManifest.xml"]):
        if element in ("activity", "service", "receiver", "provider", "application") and attribute == "name":
            named.add(package + text if text.startswith(".") else text)
        elif attribute in ("name", "value", "appComponentFactory", "backupAgent") and CLASS_NAME.fullmatch(text) and not PLATFORM.match(text) and not CONSTANT.fullmatch(text.split(".")[-1]):
            named.add(text)
    faults += [f"the manifest names {n}, which is not in the APK" for n in sorted(named - classes.keys())]
    seen.append(f"{len(named)} classes from the manifest")

    # Native methods, for every processor.
    native = [(c, m.name) for c, (methods, _) in classes.items() for m in methods if m.access & 0x100]
    processors = sorted({n.split("/")[1] for n in files if n.startswith("lib/") and n.endswith(".so")})
    for processor in processors:
        libraries = {n.split("/")[-1]: Library(files[n]) for n in files if n.startswith(f"lib/{processor}/")}
        exported = {f for lib in libraries.values() for f in lib.exported}
        # A library can also hand in its functions when it is loaded. Then it has the names of the methods in it.
        registered = {t for lib in libraries.values() if "JNI_OnLoad" in lib.exported and not any(f.startswith("Java_") for f in lib.exported) for t in lib.texts()}
        for cls, method in native:
            function = jni_name(cls, method)
            if function not in exported and method not in registered and not any(f.startswith(function + "__") for f in exported):
                faults.append(f"{processor}: no library has {called(cls)}.{method}")
        for name, lib in libraries.items():
            if lib.is64 and min(lib.alignment) < 0x4000:
                faults.append(f"{processor}: {name} does not fit memory pages of 16 KB")
            for text in lib.texts():
                cls = text.strip("L;").replace("/", ".")
                if "/" in text and cls in renamed and cls not in classes:
                    faults.append(f"{processor}: {name} looks for {cls}, which has another name now")
    seen.append(f"{len(native)} native methods for {', '.join(processors)}")

    # What proguard-rules.pro keeps is there under its own name, with all of its members.
    kept = [c for c in classes if KEPT.match(c)]
    if not any(c.startswith("com.googlecode.tesseract") for c in kept) or not any(c.endswith("TailnetNative") for c in kept):
        faults.append("the classes of Tesseract or of the Tailscale node are gone")
    if not any(m.name == "<init>" and m.access & 1 for m in classes.get(HELPER, ([], []))[0]):
        faults.append(f"Shizuku cannot start {HELPER}: no public constructor under that name")
    faults += [f"{old} is called {new} now, and native code looks for it" for new, old in before.items() if KEPT.match(old) and new != old]
    faults += [f"{c}.{old} is called {new} now, and native code looks for it" for c in kept for old, new in members.get(c, []) if old != new]
    seen.append(f"{len(kept)} kept classes")

    # Classes that are loaded by their name.
    services = [line.split("#")[0].strip() for n, data in files.items() if n.startswith("META-INF/services/") for line in data.decode().splitlines()]
    faults += [f"META-INF/services names {s}, which is not in the APK" for s in services if s and s not in classes]
    loaded = 0
    for d in dexes:
        for cls, (methods, _) in d.classes.items():
            for method in methods:
                texts, calls = d.references(method.code) if method.code else ([], [])
                if not any(call in (("java.lang.Class", "forName"), ("java.lang.ClassLoader", "loadClass")) for call in calls):
                    continue
                loaded += 1
                faults += [f"{called(cls)}.{method.name} loads {n}, which has another name now" for n in texts if n in renamed and n not in classes and n not in OPTIONAL]
    seen.append(f"{len(services)} services and {loaded} methods that load classes by name")

    # Files that are opened by their name.
    with open(os.path.join(ROOT, "android/app/src/main/java/studio/ivlis/nearclip/runtime/OcrLanguage.kt"), encoding="utf-8") as f:
        models = re.findall(r'^    [A-Z_]+\("(\w+)", "[\w-]+"\)', f.read(), re.M)
    wanted = [f"assets/tessdata/{m}.traineddata" for m in models] + ["assets/THIRD_PARTY_NOTICES.txt"]
    faults += [f"{n} is missing" for n in wanted if len(files.get(n, b"")) < 1000]
    seen.append(f"{len(models)} language models")
    return list(dict.fromkeys(faults)), seen


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("apk")
    ap.add_argument("--mapping", help="mapping.txt of the same build")
    args = ap.parse_args()
    faults, seen = check(args.apk, args.mapping)
    for fault in faults:
        print("FAIL", fault)
    print(("FAIL " if faults else "PASS ") + os.path.basename(args.apk) + ": " + ", ".join(seen))
    sys.exit(1 if faults else 0)


if __name__ == "__main__":
    main()
