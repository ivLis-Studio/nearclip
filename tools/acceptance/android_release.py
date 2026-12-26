#!/usr/bin/env python3
"""The signed release APK on an emulator, the way users get it.

The release before is installed, set up and paired with a CLI peer on this computer, and gets a pinned item, a snippet and other settings.
Then the new APK is installed over it. Everything has to be there still, and what the app can do is used once: this is the build that R8
shrank and renamed, which no instrumented test can look into. So there is only adb, uiautomator's view of the screen and the peer.

  python3 tools/acceptance/android_release.py --old before/Nearclip-Android.apk --new Nearclip-Android.apk [--mapping mapping.txt]
                                              [--results DIR] [--serial emulator-5554] [--cli PATH] [--only step,step]

Every step starts at the history and stands on its own, so that one that fails does not hide the others. A crash of Nearclip or an
"isn't responding" fails the step it happened in. The results folder gets a picture of every screen, logcat, the peer's events and what was
on the screen when a step failed. Labels are those of the English catalog in this checkout, so the emulator has to speak English.
"""
import argparse, collections, html, json, os, re, shlex, struct, subprocess, sys, tempfile, threading, time, traceback, uuid, zlib
from urllib.parse import parse_qsl, quote, urlencode, urlsplit, urlunsplit
from xml.etree import ElementTree

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
sys.path.insert(0, ROOT)
from tools.acceptance import android_apk
from tools.interop.run import Peer, detect, history_by_text, is_clip, query, wait_until

PKG = "studio.ivlis.nearclip"
ACTIVITY = PKG + "/.ui.MainActivity"
PEER = "Runner PC"
PASSWORD = "release-1234"
FOLDER = "Nearclip files"
KOREAN = "오늘 회의는 세 시에 시작합니다. 장소는 서울 본사 대회의실입니다."
JAPANESE = "会議は三時に始まります。場所は東京の本社です。"
LINK = "https://example.com/release-test"
PAGE = "https://ivlis-studio.github.io/nearclip/"


def catalog():
    with open(os.path.join(ROOT, "android/app/src/main/res/values/strings.xml"), encoding="utf-8") as f:
        found = re.findall(r'<string name="(\w+)"[^>]*>(.*?)</string>', f.read(), re.S)
    return {name: html.unescape(text).replace("\\'", "'").replace('\\"', '"') for name, text in found}


TEXTS = catalog()


def t(name, *values):
    """A text of the app, filled in like String.format does."""
    text = TEXTS[name]
    for i, value in enumerate(values, 1):
        text = re.sub(rf"%{i}\$[sd]|%[sd]", lambda _: str(value), text, count=1)
    return text


class Node(collections.namedtuple("Node", "text desc box checkable checked enabled package")):
    @property
    def label(self): return self.text or self.desc
    @property
    def middle(self): return (self.box[0] + self.box[2]) // 2, (self.box[1] + self.box[3]) // 2
    @property
    def width(self): return self.box[2] - self.box[0]


def says(what):
    """A label, exactly, or a function that knows the node."""
    return what if callable(what) else lambda n: what in (n.text, n.desc)


def is_search(n):
    """The search field of the history. It had another name in 1.9, and another one before 1.8."""
    return any(name in (n.text, n.desc) for name in (t("search_hint"), "Search (phone, yesterday…)", "Search history"))


class Phone:
    def __init__(self, serial, results):
        self.adb_command = ["adb"] + (["-s", serial] if serial else [])
        self.results = results
        self.pictures = 0
        self.sdk = int(self.sh("getprop ro.build.version.sdk") or 0)
        self.size = tuple(map(int, re.findall(r"(\d+)x(\d+)", self.sh("wm size"))[-1]))

    # ---- adb ----

    def adb(self, *args, timeout=180):
        done = subprocess.run(self.adb_command + list(args), capture_output=True, timeout=timeout)
        return (done.stdout + done.stderr).decode("utf-8", "replace").strip()

    def sh(self, command, timeout=180):
        return self.adb("shell", command, timeout=timeout)

    def key(self, code, wait=0.6):
        self.sh(f"input keyevent {code}")
        time.sleep(wait)

    def install(self, apk):
        said = self.adb("install", "-r", apk, timeout=600)
        assert "Success" in said, said
        if self.sdk >= 33:
            self.sh(f"pm grant {PKG} android.permission.POST_NOTIFICATIONS")

    def remove(self):
        self.adb("uninstall", PKG)
        # Android clears up a little later. That would close the first screen of an app that is installed again too soon.
        time.sleep(5)

    def version(self):
        return re.search(r"versionName=(\S+)", self.sh(f"dumpsys package {PKG}"))[1]

    # ---- the screen ----

    def nodes(self):
        for _ in range(5):
            # Where the system's file dialog does not see it: a folder that changes with every look never rests.
            self.sh("rm -f /data/local/tmp/nc.xml; uiautomator dump /data/local/tmp/nc.xml")
            self.xml = self.sh("cat /data/local/tmp/nc.xml")
            try:
                found = list(ElementTree.fromstring(self.xml).iter("node"))
            except ElementTree.ParseError:  # no picture of a screen that does not rest, or the end of one
                found = []
            if found:
                break
            time.sleep(1)
        out = [Node(n.get("text", ""), n.get("content-desc", ""), tuple(map(int, re.findall(r"-?\d+", n.get("bounds")))), n.get("checkable") == "true",
                    n.get("checked") == "true", n.get("enabled") == "true", n.get("package", "")) for n in found]
        # A slow emulator says this about its launcher. It must not cover Nearclip. What it says about Nearclip is in logcat.
        stuck = [n for n in out if re.search(r"(isn.t responding|keeps stopping)", n.label)]
        away = [n for n in out if n.label in ("Wait", "Close app", "Close")]
        if stuck and away:
            print("  the system says:", stuck[0].label, flush=True)
            self.touch(*away[-1].middle)
            return self.nodes()
        return out

    def look(self, what, timeout=20):
        """The lowest node that [what] says, or None: a menu or a notice is below what it is about."""
        end = time.time() + timeout
        while True:
            hits = [n for n in self.nodes() if says(what)(n) and n.width > 0]
            if hits:
                return max(hits, key=lambda n: n.box[1])
            if time.time() > end:
                return None
            time.sleep(0.5)

    def find(self, what, name=None, timeout=20):
        node = self.look(what, timeout)
        assert node, f"not on the screen: {name or what!r}. There is: {[n.label[:60] for n in self.nodes() if n.label][:40]}"
        return node

    def gone(self, what, name=None, timeout=20):
        end = time.time() + timeout
        while any(says(what)(n) for n in self.nodes()):
            assert time.time() < end, f"still on the screen: {name or what!r}"
            time.sleep(0.5)

    def touch(self, x, y, wait=0.9):
        self.sh(f"input tap {x} {y}")
        time.sleep(wait)

    def tap(self, what, name=None, timeout=20):
        node = self.find(what, name, timeout)
        if self.hide_keyboard():
            node = self.find(what, name, timeout)
        self.touch(*node.middle)
        return node

    def type(self, text):
        self.sh("input text " + shlex.quote(text.replace(" ", "%s")))
        time.sleep(0.8)

    def write(self, text):
        """Types a text until all of it is there. A slow emulator still types when the command is done, and now and then it loses some letters."""
        for _ in range(3):
            self.type(text)
            if self.look(lambda n: text in n.text, 12):
                return
            self.sh("input keyevent KEYCODE_MOVE_END" + " KEYCODE_DEL" * (len(text) + 5))
        raise AssertionError(f"not all of it was typed: {text!r}")

    def hide_keyboard(self):
        """Puts the keyboard away and says whether it was there. It covers what is behind it, which uiautomator does not show, and a finger
        that moves over it types words. The search field gets it back whenever a menu or a dialog closes."""
        if "mInputShown=true" not in self.sh("dumpsys input_method"):
            return False
        self.key("KEYCODE_BACK")
        return True

    def scroll(self, up=False):
        self.hide_keyboard()
        width, height = self.size
        a, b = int(height * 0.72), int(height * 0.40)
        if up:
            a, b = b, a
        # Slowly, so that the list does not run on.
        self.sh(f"input swipe {width // 2} {a} {width // 2} {b} 700")
        time.sleep(0.8)

    def reach(self, what, name=None):
        """Scrolls down to a node until it is where a finger gets it."""
        before = None
        for _ in range(25):
            nodes = self.nodes()
            hits = [n for n in nodes if says(what)(n) and n.box[3] - n.box[1] > 8]
            low = [n for n in hits if n.middle[1] > self.size[1] * 0.88]
            if hits and not low:
                return hits[0]
            seen = [(n.label, n.box) for n in nodes]
            if seen == before:
                if hits:
                    return hits[0]
                break
            before = seen
            self.scroll()
        raise AssertionError(f"not found by scrolling: {name or what!r}. At the end there is: {[n.label[:50] for n in nodes if n.label][:40]}")

    def shot(self, name):
        self.pictures += 1
        path = os.path.join(self.results, f"{self.pictures:02}-{name}.png")
        with open(path, "wb") as f:
            f.write(subprocess.run(self.adb_command + ["exec-out", "screencap", "-p"], capture_output=True, timeout=120).stdout)
        return path

    def pixels(self):
        """Width, height and four bytes per pixel."""
        raw = subprocess.run(self.adb_command + ["exec-out", "screencap"], capture_output=True, timeout=120).stdout
        width, height = struct.unpack_from("<II", raw)
        return width, height, raw[len(raw) - width * height * 4:]

    # ---- Nearclip ----

    def open(self):
        said = self.sh(f"am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n {ACTIVITY}")
        assert "Error" not in said, said
        time.sleep(2)

    def leave(self):
        self.key("KEYCODE_HOME", wait=1.5)

    def history(self):
        """The top of the history without a search, whatever was open."""
        self.open()
        for _ in range(6):
            nodes = self.nodes()
            if any(is_search(n) for n in nodes):
                clear = next((n for n in nodes if n.label == t("clear_search")), None)
                if clear:
                    self.touch(*clear.middle)
                self.hide_keyboard()
                if clear or not any(n.label == t("new_snippet") for n in nodes):  # further down, or a filter is on
                    width, height = self.size
                    for _ in range(2):
                        self.sh(f"input swipe {width // 2} {int(height * 0.4)} {width // 2} {int(height * 0.85)} 100")
                    time.sleep(1.5)
                return
            if not any(n.package == PKG for n in nodes):
                self.open()
            else:
                self.key("KEYCODE_BACK")
        self.sh(f"am force-stop {PKG}")
        self.open()
        self.find(is_search, "the history")

    def row(self, text):
        """The row of an item. Its description has the text, the device and the time."""
        def is_it(n): return text in n.desc and n.width > self.size[0] * 0.7

        try:
            return self.reach(is_it)
        except AssertionError:  # It can have arrived at the top while this looked further down.
            self.history()
            return self.reach(is_it, f"the row of {text!r}")

    def has_row(self, text):
        return any(text in n.desc and n.width > self.size[0] * 0.7 for n in self.nodes())

    def menu(self, text, *entries):
        """Holds an item and goes through its menu. What is needed less often stands under "More" since 1.10."""
        node = self.row(text)
        if self.hide_keyboard():
            node = self.row(text)
        # On the left: the button for the clipboard floats over the right side of the last rows.
        x, y = node.box[0] + int(node.width * 0.3), node.middle[1]
        self.sh(f"input swipe {x} {y} {x} {y} 900")
        time.sleep(1)
        self.find(t("action_copy"), "the menu of the item")
        for entry in entries:
            if not self.look(entry, 1) and self.look(t("menu_more"), 1):
                self.tap(t("menu_more"))
            self.tap(entry)

    def allow(self):
        """Since version 17 Android asks whether an app may reach the devices on its network. For a release before 1.10 it does not."""
        def question(n): return n.label == "Allow" and n.package != PKG

        if self.sdk >= 37 and self.look(question, 5):
            self.tap(question)

    def settings(self, label):
        """Opens the settings and brings a row in reach."""
        self.history()
        self.tap(t("settings"))
        return self.reach(label)

    def switched(self, label):
        """Whether the row of a switch is on."""
        title = self.reach(label)
        x, y = title.middle
        row = next(n for n in self.nodes() if n.checkable and n.box[0] <= x <= n.box[2] and n.box[1] <= y <= n.box[3])
        return row.checked

    def pasted(self):
        """What is on the clipboard, read by pasting it into the search field."""
        self.history()
        self.tap(is_search, "the search")
        self.key("KEYCODE_PASTE", wait=1.2)
        self.hide_keyboard()
        text = next((n.text for n in self.nodes() if is_search(n) or n.text and n.box[1] < self.size[1] * 0.25 and n.width > self.size[0] * 0.4), "")
        return text

    def share(self, text):
        """Sends a text from this phone, as the share sheet of another app does."""
        self.sh(f"am start -a android.intent.action.SEND -t text/plain --es android.intent.extra.TEXT {shlex.quote(text)} -n {PKG}/.ui.SendActivity")
        time.sleep(1.5)


class Release:
    """The steps, in the order a user would take them."""

    def __init__(self, phone, args):
        self.phone, self.args = phone, args
        self.log_path = os.path.join(args.results, "logcat.txt")
        self.log_read = 0
        self.follow_log()
        self.peer = Peer("kotlin", args.cli, PEER, state=tempfile.mkdtemp(prefix="nearclip-release-"))
        self.failed, self.passed = [], []

    # ---- crashes ----

    def follow_log(self):
        buffers = ["-b", "main,system,crash,events"]
        self.phone.adb("logcat", *buffers, "-c")
        self.log = open(self.log_path, "ab")
        self.reader = subprocess.Popen(self.phone.adb_command + ["logcat", "-v", "threadtime", *buffers], stdout=self.log, stderr=subprocess.DEVNULL)

    def crashes(self):
        """What went wrong in Nearclip since the last time, or ""."""
        time.sleep(1)
        with open(self.log_path, "rb") as f:
            f.seek(self.log_read)
            new = f.read()
        self.log_read += len(new)
        lines = new.decode("utf-8", "replace").splitlines()
        for i, line in enumerate(lines):
            java = "FATAL EXCEPTION" in line and any(f"Process: {PKG}" in x for x in lines[i:i + 4])
            if java or f"ANR in {PKG}" in line or f">>> {PKG}" in line or re.search(rf"am_(crash|anr).*{re.escape(PKG)}", line):
                # The lines with the same tag, without what the system does about it.
                tag = re.search(r" [A-Z] \S+", line)[0]
                return self.readable("\n".join([x for x in lines[i:i + 300] if tag in x][:60]))
        return ""

    def readable(self, crash):
        """With the names from before R8, when its mapping and the SDK's retrace are there."""
        with open(os.path.join(self.args.results, "crash.txt"), "a", encoding="utf-8") as f:
            f.write(crash + "\n\n")
        retrace = os.path.join(os.environ.get("ANDROID_HOME", ""), "cmdline-tools/latest/bin/retrace")
        if self.args.mapping and os.path.exists(retrace):
            plain = re.sub(r"(?m)^.*? [A-Z] \S+ *: ", "", crash)
            done = subprocess.run([retrace, self.args.mapping], input=plain, capture_output=True, text=True, timeout=300)
            if done.stdout.strip():
                crash = done.stdout.replace("Waiting for stack-trace input...\n", "")
        return "\n".join(crash.splitlines()[:40])

    def step(self, name, work):
        print(f"== {name}", flush=True)
        started, problem = time.time(), ""
        try:
            work()
        except Exception as e:
            problem = f"{type(e).__name__}: {e}"
            with open(os.path.join(self.args.results, f"fail-{name}.txt"), "w", encoding="utf-8") as f:
                f.write(traceback.format_exc() + "\n\n" + getattr(self.phone, "xml", ""))
            try:
                self.phone.shot(f"fail-{name}")
            except Exception as again:
                print("  no picture:", again, flush=True)
        crash = self.crashes()
        if problem:  # The next step does not start in what this one left open.
            self.phone.sh(f"am force-stop {PKG}")
        if crash:
            problem = "Nearclip crashed or hung:\n" + crash + ("\n" + problem if problem else "")
        print(f"{'FAIL' if problem else 'PASS'} {name} ({time.time() - started:.0f} s)" + (f": {problem}" if problem else ""), flush=True)
        (self.failed if problem else self.passed).append(name)

    # ---- things several steps need ----

    def pair(self):
        """Opens the link that the peer's QR code has."""
        parts = urlsplit(query(self.peer, "ticket", "ticket")["uri"])
        fields = [(k, "10.0.2.2" if k == "h" else v) for k, v in parse_qsl(parts.query, keep_blank_values=True)]
        link = urlunsplit((parts.scheme, parts.netloc, parts.path, urlencode(fields, quote_via=quote), ""))
        self.peer.mark()
        self.phone.sh(f"am start -a android.intent.action.VIEW -d {shlex.quote(link)} {PKG}")
        self.phone.tap(t("pair"), timeout=30)
        paired = self.peer.expect("paired", lambda e: e.get("ev") == "paired", timeout=60)
        self.id = paired["peer"]
        self.peer.expect("the phone", lambda e: e.get("ev") == "peer_up" and e.get("id") == self.id, timeout=60)
        self.phone.tap(t("done"), timeout=30)

    def first_start(self):
        self.phone.open()
        for label in ("get_started", "continue_label"):
            self.phone.tap(t(label), timeout=40)
        self.phone.allow()
        self.phone.tap(t("skip_for_now"), timeout=40)
        self.phone.find(is_search, "the history")

    def from_peer(self, text, shown=None):
        """Sends a text to the phone. [shown] is what its row says, when that is not the text."""
        self.peer.send(cmd="send_text", text=text)
        self.phone.history()
        self.phone.row(shown or text)
        return text

    def from_phone(self, text):
        self.peer.mark()
        self.phone.share(text)
        self.peer.expect("the text from the phone", is_clip(text=text), timeout=60)
        return text

    def picture_from_peer(self, path):
        """Sends a picture to the phone, where it is the first row with one."""
        sent = str(uuid.uuid4())
        self.peer.mark()
        self.peer.send(cmd="send_image", path=path, mime="image/png", id=sent)
        self.phone.history()
        self.phone.row(t("a11y_image_clip", PEER, "").split(",")[0])
        return sent

    def read_in_picture(self, text):
        """Photographs a text in the large view, sends the picture to the phone and returns what Tesseract reads in it.
        That goes to the other devices, so the peer gets it."""
        self.from_peer(text)
        self.phone.menu(text, t("view_large"))
        self.phone.find(t("view_text_info", len(text), 1))
        path = self.phone.shot("large-text")
        self.phone.key("KEYCODE_BACK")
        sent, started = self.picture_from_peer(path), time.time()
        read = self.peer.expect("the text in the picture", lambda e: e.get("ev") == "image_text" and e.get("id") == sent, timeout=240)["text"]
        print(f"  read in {time.time() - started:.0f} s:", " / ".join(read.split("\n"))[:160], flush=True)
        return read

    # ---- the release before ----

    def set_up(self):
        p = self.phone
        p.remove()
        p.install(self.args.old)
        self.before = p.version()
        self.one_retention = self.before.startswith("1.6.")  # 1.6 had one setting for texts and images.
        print("  with", self.before, flush=True)
        self.first_start()
        self.pair()
        p.shot("old-paired")

    def use(self):
        p = self.phone
        self.pinned = self.from_peer("Pinned before the update")
        self.sent = self.from_phone("Sent before the update")
        p.history()
        p.menu(self.pinned, t("action_pin"))
        wait_until("the pin on the peer", lambda: history_by_text(self.peer)[self.pinned].get("pinned"))
        p.tap(t("new_snippet"))
        self.snippet = "Kind regards from the release test"
        p.write(self.snippet)
        self.peer.mark()
        p.tap(t("save"))
        self.peer.expect("the snippet", is_clip(text=self.snippet), timeout=30)
        p.shot("old-history")
        label = "Keep history for" if self.one_retention else t("retention_text")
        p.settings(label)
        p.tap(label)
        p.tap(t("retention_7"))
        p.tap(t("ok"))
        p.find(t("retention_7"), "the new setting")
        p.settings(t("setting_clean_links"))
        p.tap(t("setting_clean_links"))
        p.shot("old-settings")
        # Left with a filter on: what Android keeps of the screen has names that mean something else in the next build.
        p.history()
        p.tap(t("filter_links"))
        p.leave()

    # ---- the update ----

    def update(self):
        p = self.phone
        # Running, also when the step before has failed.
        p.open()
        p.leave()
        self.peer.mark()
        p.install(self.args.new)
        print("  now", p.version(), flush=True)
        assert p.version() != self.before, "both APKs have the same version"
        if p.sdk >= 37:
            p.open()
            p.shot("updated-asks")
            p.tap(t("allow"))
            p.allow()
            p.leave()
        started = time.time()
        # The peer only talks to members of its group, so this is the same device in the same group.
        self.peer.expect("the phone after the update, without opening it", lambda e: e.get("ev") == "peer_up" and e.get("id") == self.id, timeout=120)
        print(f"  connected again by itself after {time.time() - started:.0f} s", flush=True)
        p.history()
        p.shot("updated-history")
        for text, mark in ((self.pinned, t("a11y_pinned")), (self.snippet, t("snippet_tag")), (self.sent, "")):
            assert mark in p.row(text).desc, f"{text!r} lost {mark!r}"
        p.find(lambda n: n.label.startswith("1 "), "one connected device")
        asked = [e for e in self.peer.events[self.peer.cursor:] if e.get("ev") in ("paired", "pair_prompt", "left")]
        members = {m["id"] for m in query(self.peer, "members", "members")["members"] if not m.get("removed")}
        assert not asked and members == {self.peer.id, self.id}, (asked, members)
        for label in ("retention_text", "retention_images") if self.one_retention else ("retention_text",):
            title = p.settings(t(label))
            value = next(n.label for n in p.nodes() if n.box[1] >= title.box[3] and n.label)
            assert value == t("retention_7"), f"{t(label)!r} is {value!r}"
        p.settings(t("setting_clean_links"))
        assert p.switched(t("setting_clean_links")), "the switch is off again"
        p.shot("updated-settings")

    def texts_after_update(self):
        self.from_peer("From the PC after the update")
        self.from_phone("From the phone after the update")
        self.phone.history()
        self.phone.shot("texts")

    # ---- what the app can do ----

    def large_view_of_text(self):
        read = self.read_in_picture(KOREAN)
        words = [w for w in re.findall(r"[가-힣]{2,}", KOREAN) if w in read]
        assert len(words) >= 3, f"only {words} of the Korean text was read"

    def text_in_image(self):
        """ "Copy text" in the menu, and what the search finds in a picture. """
        p = self.phone
        p.history()
        p.menu(t("a11y_image_clip", PEER, "").split(",")[0], t("action_copy_text"))
        wait_until("the text on the clipboard", lambda: "회의" in p.pasted(), timeout=120, step=3)
        p.shot("copied-text")
        self.from_peer("대회의실")
        assert "대회의실" in p.pasted()
        found = t("found_in_image", "")
        p.find(lambda n: found in n.label, "the picture among the results")
        p.shot("found-in-image")

    def large_view_of_image(self):
        p = self.phone
        path = os.path.join(self.args.results, "tiles.png")
        tiles(path)
        self.picture_from_peer(path)
        p.find(lambda n: "1200 × 1200" in n.label, "the new picture")
        p.menu(t("a11y_image_clip", PEER, "").split(",")[0], t("view_large"))
        p.find(lambda n: n.label.startswith("1200 × 1200 · "), "the size of the picture")
        time.sleep(1)
        p.shot("large-image")
        whole = p.pixels()
        for _ in range(3):
            p.key("KEYCODE_PLUS")
        time.sleep(1)
        p.shot("large-image-closer")
        assert different(whole, p.pixels()) > 0.05, "nothing got larger"
        p.key("KEYCODE_0", wait=1.5)
        assert different(whole, p.pixels()) < 0.01, "the whole picture did not come back"
        x, y = p.size[0] // 3, p.size[1] // 3
        p.sh(f"input tap {x} {y} & sleep 0.15; input tap {x} {y}; wait")
        time.sleep(1.5)
        p.shot("large-image-double-tap")
        assert different(whole, p.pixels()) > 0.05, "a double tap does nothing"

    def qr_code(self):
        p = self.phone
        shown = LINK.split("//")[1]
        self.from_peer(LINK, shown)
        p.menu(shown, t("show_qr"))
        time.sleep(1)
        path = p.shot("qr-code")
        p.key("KEYCODE_BACK")
        self.picture_from_peer(path)
        image = t("a11y_image_clip", PEER, "").split(",")[0]
        end = time.time() + 120
        while True:
            p.menu(image)
            if p.look(t("qr_copy"), 1):
                break
            assert time.time() < end, "the code in the picture was not found"
            p.key("KEYCODE_BACK", wait=3)
        p.shot("qr-menu")
        p.tap(t("qr_copy"))
        text = p.pasted()
        assert text == LINK, f"the code says {text!r}"

    def filters(self):
        p = self.phone
        mine, theirs = self.from_phone("Copied on the phone"), self.from_peer("Copied on the PC")
        p.tap(t("filter_button"))
        p.shot("filter-menu")
        p.tap(PEER)
        chip = t("filter_remove", PEER)
        p.find(chip)
        assert p.has_row(theirs) and not p.has_row(mine), "the filter by device does not filter"
        p.tap(t("filter_button"))
        # The days are at the end of the menu, below the devices.
        x, y = p.find(PEER).middle
        p.sh(f"input swipe {x} {y} {x} {y // 3} 500")
        time.sleep(1)
        p.shot("filter-menu-end")
        p.tap(t("filter_day"))
        p.find(t("ok"))
        p.shot("filter-day")
        p.tap(lambda n: n.label.startswith(t("today")), "today in the calendar")
        p.tap(t("ok"))
        wait_until("two filters", lambda: len([n for n in p.nodes() if n.desc.startswith(t("filter_remove", ""))]) == 2, timeout=15)
        assert p.has_row(theirs), "today's items are gone"
        p.shot("filtered")
        for _ in range(2):
            p.tap(lambda n: n.desc.startswith(t("filter_remove", "")), "a chip")
        p.row(mine)

    def folder(self):
        p = self.phone
        text = self.from_peer("For a folder")
        p.menu(text, t("action_pin"))
        p.history()
        p.menu(text, t("folder_move"), t("folder_new"))
        self.peer.mark()
        p.type("Release")
        p.tap(t("save"))
        self.peer.expect("the folder", lambda e: e.get("ev") == "folder" and e.get("name") == "Release", timeout=30)
        p.history()
        p.reach("Release")
        p.shot("folder")
        p.tap(t("more_actions"))
        p.tap(t("folder_rename"))
        p.type(" 2")
        p.tap(t("save"))
        self.peer.expect("the new name", lambda e: e.get("ev") == "folder" and e.get("name") == "Release 2", timeout=30)

        def is_header(n):
            """An item has the name of its folder, too, but no menu next to it."""
            return n.label == "Release 2" and any(m.label == t("more_actions") and abs(m.middle[1] - n.middle[1]) < 20 for m in p.nodes())
        p.history()
        p.touch(*p.reach(is_header, "the folder").middle)
        # Closed. What is in it stands at its time now, with the name of the folder.
        p.reach(lambda n: text in n.desc and n.desc.endswith("Release 2"), "the item below the folder")
        p.shot("folder-closed")
        p.history()
        p.touch(*p.reach(is_header, "the folder").middle)
        assert not p.row(text).desc.endswith("Release 2"), "the folder did not open again"
        p.tap(t("more_actions"))
        p.tap(t("folder_delete"))
        p.find(t("folder_deleted"))
        p.leave()
        self.peer.expect("no folder", lambda e: e.get("ev") == "folder" and e.get("name") == "", timeout=30)

    def undo(self):
        p = self.phone
        # "Time to take action" in Android's accessibility settings. Nearclip follows it, and looking at the screen takes a while here.
        for kind in ("interactive", "non_interactive"):
            p.sh(f"settings put secure accessibility_{kind}_ui_timeout_ms 60000")
        try:
            text = self.from_peer("Deleted and taken back")
            self.peer.mark()
            p.menu(text, t("action_delete"))
            p.find(t("deleted_one"))
            p.shot("undo")
            assert not p.has_row(text), "it is still in the list"
            p.tap(t("undo"))
            p.row(text)
            p.menu(text, t("action_delete"))
            p.find(t("deleted_one"))
            assert not [e for e in self.peer.events[self.peer.cursor:] if e.get("ev") == "deleted"], "deleted on the peer before the time was up"
            # Leaving makes it final.
            p.leave()
            self.peer.expect("the deletion", lambda e: e.get("ev") == "deleted", timeout=20)
        finally:
            for kind in ("interactive", "non_interactive"):
                p.sh(f"settings delete secure accessibility_{kind}_ui_timeout_ms")

    def rule(self):
        p = self.phone

        def kinds(): return next((r.get("kinds") for r in query(self.peer, "rules", "rules")["items"] if r["device"] == self.peer.id), None)

        def switch_texts():
            p.history()
            p.tap(lambda n: n.label.startswith("1 "), "the connected devices")
            p.tap(t("more_actions"))
            p.tap(t("sync_settings"))
            p.tap(t("rules_text"))

        switch_texts()
        p.shot("rule")
        wait_until("the rule on the peer", lambda: kinds() is not None and "text" not in kinds() and "link" in kinds(), timeout=30)
        p.history()
        self.peer.mark()
        p.share("This text stays here")
        self.from_phone("https://example.com/this-link-goes")
        assert "This text stays here" not in history_by_text(self.peer), "the peer got a text in spite of the rule"
        switch_texts()
        wait_until("no rule on the peer", lambda: kinds() is None, timeout=30)
        p.history()
        self.from_phone("Texts go again")

    def backup(self):
        p = self.phone

        def in_dialog(label): return lambda n: n.label.upper() == label and n.package != PKG

        kept = self.from_peer("Only in the backup")
        p.settings(t("backup_create"))
        p.tap(t("backup_create"))
        p.find(t("backup_repeat"))
        p.type(PASSWORD)
        p.tap(t("backup_repeat"))
        p.type(PASSWORD)
        p.hide_keyboard()
        p.shot("backup-password")
        p.tap(t("save"))
        p.tap(in_dialog("SAVE"), "Save in the system's dialog", timeout=40)
        p.find(lambda n: n.label.startswith(t("backup_done", "").strip()), "the end of the backup", timeout=60)
        p.shot("backup-done")
        p.tap(t("done"))
        # The dialog starts in the folder that was used last.
        saved = p.sh("find /sdcard/ -name '*.nearclip' -exec ls -t {} + 2>/dev/null").splitlines()[0]
        print("  ", saved, p.sh(f"stat -c %s {shlex.quote(saved)}"), "bytes", flush=True)
        copy = os.path.join(self.args.results, "phone.nearclip")
        p.adb("pull", saved, copy)
        # Another implementation of the format reads it as well.
        read = query(self.peer, "restore", "restored", timeout=60, path=copy, password=PASSWORD)
        print("  the peer reads it:", {k: v for k, v in read.items() if k != "ev"}, flush=True)
        assert "error" not in read and read["known"] > 3, read

        p.history()
        self.peer.mark()
        p.menu(kept, t("action_delete"))
        p.leave()
        self.peer.expect("the deletion", lambda e: e.get("ev") == "deleted", timeout=20)
        p.settings(t("backup_restore"))
        p.tap(t("backup_restore"))

        def file(n): return n.label == os.path.basename(saved) and n.package != PKG

        if not p.look(file, 10):
            p.tap("Show roots")
            p.tap("Downloads")
        p.shot("restore-dialog")
        p.tap(file, saved)
        p.find(t("restore_open"), timeout=30)
        p.type(PASSWORD)
        p.tap(t("app_lock_unlock"))
        p.find(t("restore_info"), timeout=60)
        p.shot("restore-summary")
        p.tap(t("restore_button"))
        done = p.find(lambda n: n.label.startswith(t("restore_done").split("%")[0]), "the end of the restore", timeout=60)
        print("  ", done.label, flush=True)
        p.tap(t("done"))
        p.history()
        p.row(kept)

    def received_files(self):
        p = self.phone
        # Another name in every run, so that it is not the file of the run before that is found.
        path = os.path.join(self.args.results, f"Report 한글 {int(time.time())}.txt")
        with open(path, "w", encoding="utf-8") as f:
            f.write("One line of a report.\n" * 2000)
        p.sh(f"mkdir -p {shlex.quote('/sdcard/Documents/' + FOLDER)}")
        p.settings(t("files_folder"))
        p.tap(t("files_folder"))
        p.tap(t("files_folder_choose"))
        # Android 10 offers the downloads. Later versions protect them, so there it is a folder in the documents.
        folder, target = ("Downloads", "/sdcard/Download/") if p.sdk < 30 else (FOLDER, f"/sdcard/Documents/{FOLDER}/")
        if p.sdk >= 30:
            if not p.look("Documents", 10):
                p.tap("Show roots")
                p.tap(p.sh("getprop ro.product.model"))
            p.tap("Documents")
            p.tap(FOLDER)

        def choose(n): return n.enabled and re.match("(?i)use this folder|allow access to", n.label)

        p.find(choose, "the button for this folder")
        p.shot("folder-dialog")
        p.tap(choose)
        p.tap(lambda n: n.label.upper() == "ALLOW", "Allow")
        p.reach(t("files_folder"))
        p.find(folder, "the folder in the settings")
        self.peer.send(cmd="send_file", path=path, peer=self.id)
        name = os.path.basename(path)
        wait_until("the file in the folder", lambda: p.sh(f"stat -c %s {shlex.quote(target + name)}") == str(os.path.getsize(path)), timeout=90, step=1)
        p.history()
        p.tap(t("file_transfers"))
        p.find(t("file_saved_to", folder))
        p.shot("received-file")

    def keywords(self):
        """Keywords from the menu of an item. The peer gets them, and the search finds the item by them."""
        p, text = self.phone, self.from_peer("110-234-567890")
        self.peer.mark()
        p.menu(text, t("keywords_add"))
        p.find(t("keywords_info"))
        p.type("rent")
        p.key("KEYCODE_ENTER")
        p.find(t("keywords_remove", "rent"))
        p.tap(t("done"))
        self.peer.expect("the keyword", lambda e: e.get("ev") == "keywords" and e.get("words") == ["rent"], timeout=30)
        p.history()
        p.tap(is_search, "the search")
        p.type("ren")
        p.find(lambda n: text in n.desc and "rent" in n.desc, "the item with its keyword")
        p.shot("keywords")

    def link_previews(self):
        p = self.phone
        p.settings(t("setting_link_previews"))
        p.tap(t("setting_link_previews"))
        assert p.switched(t("setting_link_previews")), "the switch stayed off"
        p.history()
        self.from_phone(PAGE)
        try:
            title = self.peer.expect("a title", lambda e: e.get("ev") == "title", timeout=30)
        except AssertionError:
            print(f"  no title: this computer may not reach {PAGE}", flush=True)
        else:
            print("  title:", title["title"], flush=True)
            self.peer.expect("the picture of the page", lambda e: e.get("ev") == "link_picture", timeout=30)
        p.history()
        p.shot("link-preview")

    def languages(self):
        p = self.phone
        p.settings(t("ocr_languages"))
        p.tap(t("ocr_languages"))
        p.find(t("ocr_languages_info"))
        for language in ("Japanese", "Simplified Chinese", "German"):
            p.tap(language)
        p.shot("languages")
        p.tap(t("ok"))
        p.reach(lambda n: "Japanese" in n.label and "German" in n.label, "the languages in the settings")
        # With one of the models that were unpacked just now.
        read = self.read_in_picture(JAPANESE)
        assert len(re.findall("[ぁ-ん]", read)) >= 5, "the Japanese text was not read"

    def licenses(self):
        p = self.phone
        p.settings(t("licenses"))
        p.tap(t("licenses"))
        p.find(t("licenses_intro"))
        p.shot("licenses")

        def open_text(section, button):
            """Taps the first button below the title of a section. The one of the section before can still be on the screen."""
            passed = False
            for _ in range(20):
                nodes = p.nodes()
                title = next((n for n in nodes if n.label == t(section)), None)
                passed = passed or title is not None
                hits = [n for n in nodes if passed and n.label == t(button) and n.box[1] > (title.box[1] if title else 0)]
                if hits:
                    p.touch(*hits[0].middle)
                    return
                p.scroll()
            raise AssertionError(f"{t(section)!r} has no {t(button)!r}")

        def reads(sentence): return lambda n: sentence in n.text

        texts = {"license_apache": "TERMS AND CONDITIONS FOR USE", "license_mit": "Permission is hereby granted", "license_ocr": "tessdata_fast language data"}
        for section, sentence in texts.items():
            open_text(section, "show_license_text")
            if not p.look(reads(sentence), 3):  # it opens below the end of the screen
                p.scroll()
            p.find(reads(sentence), f"the text of {t(section)!r}")
            p.shot(section.replace("_", "-"))
            p.reach(t("hide_license_text"))
            p.tap(t("hide_license_text"))
        open_text("license_remote", "show_notices")
        p.scroll()
        p.find(reads("Redistribution and use in source and binary forms"), "the notices")
        p.shot("license-notices")

    # ---- what R8 could break besides ----

    def app_lock(self):
        p = self.phone
        p.sh("locksettings set-pin 1111")
        try:
            p.settings(t("app_lock"))
            p.tap(t("app_lock"))
            assert p.switched(t("app_lock")), "the switch stayed off"
            p.sh(f"am force-stop {PKG}")
            p.open()
            time.sleep(3)
            assert not p.look(is_search, 1), "the history shows although it is locked"
            p.type("1111")
            p.key("KEYCODE_ENTER", wait=2)
            p.find(is_search, "the history after the PIN")
            p.settings(t("app_lock"))
            p.tap(t("app_lock"))
        finally:
            p.sh("locksettings clear --old 1111")

    def killed_in_background(self):
        """Android ends an app that waits in the background and brings its screens back later, by the names of the classes."""
        p = self.phone
        p.settings(t("ocr_languages"))
        p.tap(t("ocr_languages"))
        p.find(t("ocr_languages_info"))
        p.leave()
        said = p.adb("root")
        if "cannot" in said:
            print("  left out: this image has no root", flush=True)
            return
        if "already" not in said:  # The device disconnects for a moment, and the log ends with that.
            time.sleep(3)
            p.adb("wait-for-device")
            self.reader.wait(30)
            self.follow_log()
        p.sh(f"kill -9 $(pidof {PKG})")
        time.sleep(2)
        p.open()
        p.find(t("ocr_languages_info"), "the dialog that was open")
        p.shot("back-after-the-end")

    def new_user(self):
        """The new APK on a phone that never had Nearclip."""
        p = self.phone
        p.remove()
        p.install(self.args.new)
        self.first_start()
        self.pair()
        self.from_peer("Welcome")
        self.from_phone("Hello from a new phone")
        p.history()
        p.shot("new-user")

    def run(self):
        first = [("set-up", self.set_up), ("use-before", self.use), ("update", self.update)]
        rest = [
            ("texts-both-ways", self.texts_after_update), ("large-view-and-korean-text", self.large_view_of_text), ("text-in-image", self.text_in_image),
            ("large-view-of-image", self.large_view_of_image), ("qr-code", self.qr_code), ("filters", self.filters), ("folder", self.folder), ("undo", self.undo),
            ("rule", self.rule), ("backup", self.backup), ("received-files", self.received_files), ("keywords", self.keywords), ("link-previews", self.link_previews),
            ("languages", self.languages), ("licenses", self.licenses), ("app-lock", self.app_lock), ("killed-in-background", self.killed_in_background),
            ("new-user", self.new_user),
        ]
        for name, work in first + rest:
            if name in dict(first) or not self.args.only or name in self.args.only:
                self.step(name, work)
        self.reader.terminate()
        self.peer.quit()
        with open(os.path.join(self.args.results, "peer.txt"), "w", encoding="utf-8") as f:
            f.write("\n".join([json.dumps(e, ensure_ascii=False) for e in self.peer.events] + self.peer.log))


def tiles(path, side=100, count=12):
    """A PNG of tiles that all have their own color, so that every part of it looks different."""
    lines = b""
    for y in range(count):
        colors = [(40 + 18 * x, 40 + 18 * y, 60 if (x + y) % 2 else 220) for x in range(count)]
        lines += (b"\0" + b"".join(bytes(c) * side for c in colors)) * side
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        for kind, body in ((b"IHDR", struct.pack(">IIBBBBB", side * count, side * count, 8, 2, 0, 0, 0)), (b"IDAT", zlib.compress(lines)), (b"IEND", b"")):
            f.write(struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body)))


def different(a, b):
    """The part of the pixels between the bars at the top and at the bottom that is not the same in two pictures."""
    width, height, one = a
    other = b[2]
    places = range(int(height * 0.2) * width * 4, int(height * 0.7) * width * 4, 4 * 53)
    return sum(1 for i in places if one[i:i + 3] != other[i:i + 3]) / len(places)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--old", required=True, help="the APK of the release before")
    ap.add_argument("--new", required=True, help="the APK to test, signed with the same key")
    ap.add_argument("--mapping", help="mapping.txt of the new APK, for readable crashes")
    ap.add_argument("--results", default=tempfile.mkdtemp(prefix="nearclip-android-release-"))
    ap.add_argument("--serial", default=os.environ.get("ANDROID_SERIAL"), help="when there is more than one device")
    ap.add_argument("--cli", default=detect().get("kotlin"), help="the CLI peer, built with gradlew :cli:installDist")
    ap.add_argument("--only", type=lambda s: s.split(","), help="these steps after the update")
    args = ap.parse_args()
    assert args.cli, "build the peer first: android/gradlew -p android :cli:installDist"
    os.makedirs(args.results, exist_ok=True)
    print("results in", args.results, flush=True)

    faults, seen = android_apk.check(args.new, args.mapping)
    print("\n".join([f"FAIL {f}" for f in faults] + [f"{'FAIL' if faults else 'PASS'} apk: {', '.join(seen)}"]), flush=True)

    phone = Phone(args.serial, args.results)
    assert "1" in (phone.sh("getprop ro.kernel.qemu"), phone.sh("getprop ro.boot.qemu")), "only for an emulator: this removes Nearclip with all its data"
    print("Android", phone.sh("getprop ro.build.version.release"), phone.sh("getprop ro.product.cpu.abi"), phone.sh("getprop ro.build.fingerprint"), flush=True)
    phone.sh("input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard; cmd statusbar collapse; settings put system screen_off_timeout 1800000")
    for kind in ("window_animation_scale", "transition_animation_scale", "animator_duration_scale"):
        phone.sh(f"settings put global {kind} 0")
    # A slow emulator says that its launcher isn't responding, and the dialog takes the keys. What happens to Nearclip is in the log. Android reads this when the look changes.
    phone.sh("settings put global hide_error_dialogs 1; cmd uimode night yes; cmd uimode night no")
    release = Release(phone, args)
    release.run()
    failed = (["apk"] if faults else []) + release.failed
    print(f"{len(release.passed)} steps passed" + (f", failed: {', '.join(failed)}" if failed else ", no crash"), flush=True)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
