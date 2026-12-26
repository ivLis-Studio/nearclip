#!/usr/bin/env python3
"""Runs the Windows app on the desktop of a CI runner and works it like a person: real mouse and keyboard input, the real
clipboard, and real peers on 127.0.0.1. UI Automation finds the controls; every step leaves screenshots.

  pip install comtypes pillow
  python tools/acceptance/windows_ci.py [--app Nearclip.exe] [--cli Nearclip.Cli.exe] [--shots DIR] [--only prompts,toasts] [--part 1/4] [--newer Nearclip-Windows-x64.zip]
"""
import argparse, base64, contextlib, ctypes, hashlib, http.server, io, itertools, json, os, platform, re, shlex, shutil, subprocess, sys, tempfile, threading, time, traceback, uuid, zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from xml.etree import ElementTree

from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageStat

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import windows_desktop as desktop
from tools.acceptance.windows_desktop import keys, wait
from tools.interop.run import Peer, free_port, history_ids, is_clip, local_uri, pair_qr, query

APP = ROOT / "windows/src/Nearclip.App/bin/x64/Debug/net10.0-windows10.0.22621.0/win-x64/Nearclip.exe"
CLI = ROOT / "windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli.exe"
VERSION = ElementTree.parse(ROOT / "windows/Directory.Build.props").findtext(".//Version")
# What signs the sums of a release (docs/PROTOCOL.md 17.2), where somebody has it.
RELEASE_KEY = os.environ.get("UPDATE_SIGNING_KEY")
LONG_NAME = "Maximilian Schwarzenbergers Galaxy Tab S10 Ultra im Wohnzimmer"

DINNER = "Dinner with Anna on December 31, 2027 at 7:30 PM. Call 415-555-0132 or write to anna@example.com"
PLACE = "우리집: 서울특별시 종로구 세종대로 175"
LINK = "https://example.com/article?id=7&utm_source=share&utm_medium=social"
CLEAN_LINK = "https://example.com/article?id=7"
COLOR = "rgb(242, 100, 52)"
RICH = "Quarterly report: revenue is up 12 %"
RICH_HTML = "<p>Quarterly report: revenue is <b>up 12 %</b></p>"
CARD = "4111 1111 1111 1111"
SNIPPET = "Hello, see you on {weekday}, {date} at {time}. {clipboard}"
INVOICE = ("Invoice 2027-118", "Garden chairs, 4 pieces", "Total 348.50 EUR")
BEFORE = "Copied before the list"
PERSON = ("Seo Namjun", "415-555-0132", "175 Sejong-daero, Seoul")
COMPANY = ("Rosa Garden Ltd", "030 901820", "17 Heidestrasse, Cologne")
ACCOUNT = "110-482-930174"
CODE = "482913"
# Folders with something in each, more than there is room for in the popup.
FOLDERS = (("Antworten an unsere Kunden", "Vielen Dank für Ihre Nachricht"), ("Travel", "Window seat, please"), ("Work", "Kind regards, Namjun"), ("여행 준비", "창가 쪽 자리로 부탁드려요"))
# Counts for three seconds how often V goes down.
WATCH_V = """import ctypes, sys, time
seen, end = 0, time.time() + 3
while time.time() < end:
    seen += ctypes.windll.user32.GetAsyncKeyState(0x56) & 1
    time.sleep(0.005)
open(sys.argv[1], "w").write(str(seen))"""
# The buttons while items are being selected.
PICKING = ("PickCopy", "PickQueue", "PickFolder", "PickDelete", "PickCancel")
# The pages of the settings (DESIGN.md §12.2).
PAGES = ("devices", "window", "exchange", "keeping", "privacy", "keys", "general")
# What stands under "More" in the menu of an item.
MORE = ("ViewLarge", "CopyPlain", "CopyClean", "ShowQr", "FolderMove", "KeywordsAdd", "KeywordsEdit", "ShortcutSet", "ShortcutChange", "ShortcutRemove", "Select", "SplitQueue", "ShowAround",
        "TakeBack")


def named(event, /, **fields):
    """An event of a peer."""
    return lambda e: e.get("ev") == event and all(e.get(key) == value for key, value in fields.items())


def deletions(peer, *texts):
    """Says which of these texts have been deleted on a peer from now on. A code that an earlier step left there goes by itself after three minutes."""
    ids = {c["id"]: c["text"] for c in history_ids(peer) if c.get("text") in texts}
    return lambda: sorted(ids[e["id"]] for e in peer.events[peer.cursor:] if e.get("ev") == "deleted" and e["id"] in ids)


class Releases:
    """What GitHub is for the app (PROTOCOL.md §17.2), on this PC. The version that is tested is the newest one until a step offers another."""
    ZIP = "Nearclip-Windows-x64.zip"

    def __init__(self):
        releases = self

        class Answer(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                # The app can hang up in the middle of it.
                with contextlib.suppress(OSError):
                    releases.answer(self)

            def log_message(self, *_):
                pass
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Answer)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.address = f"http://127.0.0.1:{server.server_port}"
        self.offer(VERSION)

    def offer(self, version, zip=None, key=None, goes_on=lambda: True):
        """From now on this is the newest version, with this ZIP, signed with this key. goes_on is asked when half of the ZIP is on its way."""
        content = zip.read_bytes() if zip else b"-"
        sums = f"{hashlib.sha256(content).hexdigest()}  {self.ZIP}\n".encode()
        self.version, self.goes_on = version, goes_on
        self.files = {self.ZIP: content, "SHA256SUMS.txt": sums, "SHA256SUMS.txt.sig": base64.b64encode(key.sign(sums)) if key else b"-"}

    def answer(self, request):
        folder, name = request.path[1:].partition("/")[::2]
        if folder == "download":
            # GitHub has its files on another server as well.
            request.send_response(302)
            request.send_header("Location", f"{self.address}/files/{name}")
            request.end_headers()
            return
        assets = [{"name": file, "size": len(content), "browser_download_url": f"{self.address}/download/{file}"} for file, content in self.files.items()]
        content = self.files[name] if folder == "files" else json.dumps({"tag_name": f"v{self.version}", "draft": False, "prerelease": False, "assets": assets}).encode()
        request.send_response(200)
        request.send_header("Content-Length", str(len(content)))
        request.end_headers()
        half = len(content) // 2
        request.wfile.write(content[:half])
        if name != self.ZIP or self.goes_on():
            request.wfile.write(content[half:])


class Key:
    """A key like the one that signs the versions, made and used with the same program, or that one itself."""

    def __init__(self, pem=None):
        self.file = Path(tempfile.mkdtemp(prefix="nearclip-key-"), "key.pem")
        if pem:
            self.file.write_text(pem)
        else:
            self.openssl("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", self.file)
        self.public = base64.b64encode(self.openssl("ec", "-in", self.file, "-pubout", "-outform", "DER")).decode()

    def sign(self, content):
        file = self.file.with_name("content")
        file.write_bytes(content)
        return self.openssl("dgst", "-sha256", "-sign", self.file, file)

    @staticmethod
    def openssl(*arguments):
        # Git for Windows brings one, but not everywhere on the path.
        return subprocess.run([shutil.which("openssl") or r"C:\Program Files\Git\usr\bin\openssl.exe", *arguments], check=True, capture_output=True).stdout


class App:
    """The app with a data folder of its own."""

    def __init__(self, exe):
        self.exe = str(exe)
        self.data = Path(tempfile.mkdtemp(prefix="nearclip-app-"))
        self.port = free_port()
        self.releases = Releases()
        self.env = dict(os.environ, NEARCLIP_DATA=str(self.data), NEARCLIP_PORT=str(self.port), NEARCLIP_UPDATE_FEED=self.releases.address)
        self.process = None

    def settings(self, **values):
        """All settings for the next start. The others are those of a new user, who has closed what stands above the history at first."""
        first = {"onboardingDone": True, "loginItemInitialized": True, "historyOfferClosed": True}
        (self.data / "settings.json").write_text(json.dumps(first | values), "utf-8")

    def start(self, language="en-US", as_user=False):
        self.stop()
        texts = ElementTree.parse(ROOT / f"windows/src/Nearclip.App/Strings/{language}/Resources.resw")
        self.texts = {entry.get("name"): entry.findtext("value") for entry in texts.iter("data")}
        self.process = (desktop.UserProcess if as_user else subprocess.Popen)([self.exe, "--background", "--lang", language], env=self.env)
        # Before that, a second launch could become the running app itself.
        wait("start of the app", lambda: desktop.user32.FindWindowW("NearclipMessageWindow", None), 30)

    def run(self, *arguments):
        """A second launch, which hands its arguments over to the running app."""
        subprocess.run([self.exe, *arguments], env=self.env, timeout=30, check=True)

    def follow(self):
        """The app ends by itself, and another process of it takes its place."""
        assert self.process.wait(120) == 0, "it did not end as it should"
        window = wait("the app again", lambda: desktop.user32.FindWindowW("NearclipMessageWindow", None), 90)
        self.process = desktop.RunningProcess(desktop.Window(window).process)

    def stop(self):
        """Quits it like the menu does. One that does not, or that has crashed, is a failure, and is gone all the same."""
        if self.process is None:
            return
        try:
            if self.process.poll() is None:
                self.run("--quit")
            code = self.process.wait(20)
        except subprocess.SubprocessError:
            raise AssertionError("the app does not quit") from None
        finally:
            self.kill()
        assert code == 0, f"the app ended with {code & 0xFFFFFFFF:#x}"

    def kill(self):
        if self.process:
            self.process.kill()
            self.process.wait(10)
            self.process = None

    def text(self, key, *arguments):
        return self.texts[key].format(*arguments)

    # What it shows

    def windows(self):
        return desktop.windows(self.process.pid) if self.process else []

    def elements(self):
        return [e for window in self.windows() for e in desktop.elements(window)]

    def find(self, id=None, name=None, kind=None, anywhere=False):
        """The first visible control with this automation id, name or type; anywhere: also one that has to be scrolled into view."""
        for e in self.elements():
            if (id is None or e.id == id) and (name is None or e.name == name) and (kind is None or e.kind == kind) and (anywhere or not e.offscreen and any(e.size)):
                return e

    def expect(self, id=None, name=None, kind=None, timeout=10):
        return wait(f"control {id or name or kind}", lambda: self.find(id, name, kind), timeout)

    def starting(self, start, kind=None):
        """The first visible control whose name starts like this."""
        return wait(f"control '{start}…'", lambda: next((e for e in self.elements() if e.name.startswith(start) and kind in (None, e.kind) and not e.offscreen and any(e.size)), None))

    def window(self, title=None, holding=None, timeout=10):
        """The window whose title contains this text or that has this control."""
        def look():
            for window in self.windows():
                if title and title in window.title.replace("\u2060", "") or holding and any(e.id == holding and not e.offscreen for e in desktop.elements(window)):
                    return window
        return wait(f"window '{title or holding}'", look, timeout)

    def scroll_to(self, id=None, name=None, kind=None):
        """The control, which can be further down on its page."""
        found = wait(f"control {id or name or kind}", lambda: self.find(id, name, kind, anywhere=True))
        if found.offscreen:
            found.pattern("ScrollItem").ScrollIntoView()
            time.sleep(0.4)
        return self.expect(id, name, kind)

    def click(self, element, button="left", holding=""):
        """Clicks the middle of a control, which has to be in view for that."""
        if isinstance(element, str):
            element = self.expect(element)
        top = desktop.window_at(*element.center)
        assert top.process == self.process.pid, f"{element} is covered by {top}"
        desktop.click(*element.center, button, holding)

    def press(self, key, *arguments):
        """Clicks the button with this text."""
        self.click(self.scroll_to(name=self.text(key, *arguments), kind="Button"))

    def close(self, window):
        desktop.user32.PostMessageW(window.handle, 0x10, 0, 0)
        wait(f"end of {window}", lambda: not window.visible)

    def chosen(self, name):
        """What is chosen in a closed box, as a screen reader hears it. The words that show in it are no control of their own."""
        found = self.expect(name=name, kind="ComboBox").pattern("Selection").GetCurrentSelection()
        return [found.GetElement(i).CurrentName for i in range(found.Length)]

    def gone(self, timeout=10):
        wait("end of all windows", lambda: not self.windows(), timeout)

    # The history

    def history(self):
        self.run("--show", "flyout")
        window = self.window(holding="Search")
        # A menu that opens while the window is still coming to the front closes again.
        time.sleep(0.4)
        return window

    def row(self, text):
        """The item of the history whose title starts like this, once the list stands still."""
        places = [None]

        def look():
            for e in self.elements():
                if e.kind == "ListItem" and not e.id and e.name.startswith(text):
                    if not e.offscreen and e.size[1] > 40:
                        places.append(e.rect)
                        return e if places[-2] == e.rect else None
                    e.pattern("ScrollItem").ScrollIntoView()
                    time.sleep(0.3)
                    return None
        return wait(f"item '{text}'", look)

    def items(self):
        """The names of the items in the history that are built, in their order."""
        return [e.name for e in self.elements() if e.kind == "ListItem" and not e.id]

    def folders(self):
        """The buttons of the folders above the history, also those that have to be scrolled into view."""
        return [e for e in self.elements() if e.id == "Folder"]

    def folder(self, name, count):
        """The button of this folder with so many items."""
        return self.expect("Folder", self.text("FolderA11y", name, count))

    def is_chosen(self, id, name=None):
        """Whether this filter or folder shows."""
        return bool(self.expect(id, name).pattern("SelectionItem").CurrentIsSelected)

    def is_selected(self, text):
        """Whether the item whose title starts like this is the one that the keys are at."""
        return bool(self.row(text).pattern("SelectionItem").CurrentIsSelected)

    def search(self, text):
        """Types into the search, in place of what is there. The list follows a moment later."""
        keys("ctrl+a")
        desktop.type_text(text)
        time.sleep(0.7)

    def searched(self):
        """What the search box says."""
        return self.expect("TextBox", kind="Edit").pattern("Value").CurrentValue

    def shortcut(self):
        """Opens the history with its shortcut."""
        keys("win+alt+v")
        window = self.window(holding="Search")
        time.sleep(0.4)
        return window

    def pick(self, text):
        """Opens the history with its shortcut and chooses an item, all with the keyboard."""
        self.shortcut()
        self.search(text)
        keys("enter")

    def trash(self, row):
        """Clicks the button that a row shows under the pointer. The one that empties the search has the same id."""
        desktop.move(*row.center)
        self.click(self.expect("DeleteButton", self.text("DeleteEverywhere")))

    def menu(self, row):
        """Opens the menu of an item. The entries by name."""
        self.click(row, "right")
        self.expect(name=self.text("DeleteEverywhere"), kind="MenuItem")
        time.sleep(0.3)
        return self.entries()

    def more(self):
        """Opens the second level of the menu of an item. Its entries by name."""
        first = self.entries()
        self.click(first[self.text("More")])
        self.expect(name=self.text("ViewLarge"), kind="MenuItem")
        time.sleep(0.4)
        return {name: e for name, e in self.entries().items() if name not in first}

    def entries(self):
        """The menu entries in view, without those of the title bar."""
        return {e.name: e for e in self.elements() if e.kind == "MenuItem" and not e.offscreen and any(e.size) and e.name != "System"}

    def choose(self, key, *arguments):
        """Clicks the menu entry with this text, wherever it stands."""
        name = self.text(key, *arguments)
        if key in MORE and not self.find(name=name, kind="MenuItem"):
            self.more()
        self.click(self.expect(name=name, kind="MenuItem"))
        time.sleep(0.3)

    def close_menu(self):
        for _ in range(5):
            if not self.entries():
                break
            keys("esc", pause=0.4)
        # For a moment while the menu goes, Windows can have no controls to tell of.
        wait("history after Esc in a menu", lambda: self.find("Search"), 3)

    # The card for pasting in order

    def card(self):
        return self.window(self.text("QueueTitle"))

    def listed(self, *rows):
        """Waits until these are the rows of the card: "✓ pasted", "> next", "later"."""
        wanted = [row.replace("> ", self.text("QueueNext") + ": ", 1) if row.startswith("> ") else row for row in rows]
        shown = []

        def look():
            shown[:] = [e.name for e in desktop.elements(self.card()) if e.kind == "ListItem"]
            return shown == wanted
        try:
            wait("rows", look)
        except AssertionError:
            raise AssertionError(f"the card shows {shown}, and not {wanted}") from None


class Run:
    def __init__(self, app, cli, shots, newer=None):
        self.app, self.cli, self.shots, self.newer = app, cli, shots, newer
        self.clipboard = desktop.Clipboard()
        self.peers, self.failures = [], []
        self.looked = set()
        self.saved = None

    def peer(self, name, kind, version=VERSION):
        """Another device, with a port of its own for as long as this runs."""
        peer = Peer("dotnet", f"{shlex.quote(str(self.cli))} --platform {kind} --app-version {version}", name, port=free_port())
        self.peers.append(peer)
        return peer

    def older(self, peer, version):
        """The same device with an earlier Nearclip, until the end of this step."""
        peer.cmd = peer.cmd.replace(f"--app-version {VERSION}", f"--app-version {version}")
        peer.restart()
        peer.expect("the app", named("peer_up"), timeout=30)

    def save(self):
        """Keeps what the app and the devices know right now, for the start of every step."""
        self.app.stop()
        folder = Path(tempfile.mkdtemp(prefix="nearclip-saved-"))
        shutil.copytree(self.app.data / "state", folder / "app")
        for peer in self.peers:
            peer.quit()
            shutil.copytree(peer.state, folder / peer.id)
        self.saved = folder, [(peer, peer.cmd) for peer in self.peers]

    def restore(self):
        """No history, no pinned items, no folders, no rules and no other devices of an earlier step, whatever became of it."""
        folder, peers = self.saved
        for peer in self.peers:
            peer.quit()
        state, old = self.app.data / "state", Path(tempfile.mkdtemp(prefix="nearclip-old-"), "state")

        def moved():
            try:
                return state.rename(old)
            except PermissionError:
                return None  # Windows can hold on to a file for a moment longer than the app
        wait("files of the app", moved)
        shutil.copytree(folder / "app", state)
        for peer, cmd in peers:
            peer.cmd = cmd
            peer.state = shutil.copytree(folder / peer.id, Path(tempfile.mkdtemp(prefix="nearclip-peer-"), "state"))
        self.peers = [peer for peer, _ in peers]
        with ThreadPoolExecutor() as pool:
            list(pool.map(lambda peer: peer.restart(), self.peers))

    def begin(self, language="en-US", theme="light", as_user=False, **settings):
        """A fresh start of the app, with these settings, an empty clipboard and all devices connected. as_user: it has the rights of a normal user, and
        everything else on the desktop those of an administrator."""
        self.app.stop()
        desktop.let_go()
        self.clipboard.clear()
        self.app.settings(theme=theme, **settings)
        if self.saved:
            self.restore()
        self.app.start(language, as_user)
        for peer in self.peers:
            peer.expect("the app", named("peer_up"), timeout=30)
        # Both sides can dial at the same moment. Then one of the two connections is dropped, and a text that was sent on it comes as an old one.
        time.sleep(0.5)
        park()
        return self.app

    def receive(self, peer, text, **fields):
        """A text copied on another device arrives on this clipboard. One at a time, as people copy: of two within the same
        milliseconds the app can take the second for the older one."""
        peer.send(cmd="send_text", text=text, **fields)
        wait(f"'{text}' on the clipboard", lambda: self.clipboard.text() == text)

    def copy(self, text, **fields):
        """A text copied on this PC has reached the phone."""
        self.phone.mark()
        self.clipboard.copy(text, **fields)
        self.phone.expect(f"copy of '{text}'", is_clip(text=text))

    def shot(self, name, *windows, margin=0):
        """A screenshot of these windows, or of everything the app shows, next to a list of its controls."""
        windows = windows or self.app.windows()
        for window in windows:
            left, top, right, bottom = window.rect
            if right - left > 200:
                wait(f"contents of {window}", lambda: desktop.picture((left + 8, top + 8, right - 60, bottom - 8)).getcolors(6) is None, 6)
        rects = [window.rect for window in windows]
        rect = None
        if rects:
            left, top, right, bottom = (pick(sides) for pick, sides in zip((min, min, max, max), zip(*rects)))
            rect = max(0, left - margin), max(0, top - margin), right + margin, bottom + margin
        desktop.still_picture(rect).save(self.shots / f"{name}.png")
        with open(self.shots / f"{name}.txt", "w", encoding="utf-8") as file:
            for window in windows:
                print(window, *desktop.elements(window), sep="\n  ", file=file)

    def evidence(self, name):
        """What there was to see when a step failed. The first look counts: later the programs are gone."""
        if name in self.looked:
            return
        self.looked.add(name)
        try:
            process = self.app.process
            print("  the app", "is off" if process is None else "runs" if process.poll() is None else f"ended with {process.poll() & 0xFFFFFFFF:#x}", flush=True)
            window = desktop.user32.FindWindowW("NearclipMessageWindow", None)
            if window and not desktop.user32.SendMessageTimeoutW(window, 0, 0, None, 2, 2000, None):
                print("  it does not answer", flush=True)
            print("  in front:", desktop.Window(desktop.user32.GetForegroundWindow()), flush=True)
            desktop.picture().save(self.shots / f"FAIL-{name}.png")
            with open(self.shots / f"FAIL-{name}.txt", "w", encoding="utf-8") as file:
                for window in self.app.windows():
                    print(window, *desktop.elements(window), sep="\n  ", file=file)
        except Exception:
            traceback.print_exc()

    def step(self, name, function):
        started = time.monotonic()
        desktop.Program.witness = lambda: self.evidence(name)
        try:
            function()
            self.app.stop()
            print(f"PASS {name} ({time.monotonic() - started:.0f} s)", flush=True)
        except Exception as e:
            self.failures.append(name)
            print(f"FAIL {name} ({time.monotonic() - started:.0f} s): {e}", flush=True)
            traceback.print_exc()
            self.evidence(name)
            # Nothing it left open gets in the way of the next one.
            self.app.kill()
            for program in ("notepad.exe", "msedge.exe", "OpenWith.exe"):
                subprocess.run(["taskkill", "/f", "/im", program], capture_output=True)


def check_buttons(window, *ids):
    """The buttons are inside the window with their whole labels, next to each other, and a click reaches them."""
    controls = desktop.elements(window)
    rects = []
    for id in ids:
        index = next((i for i, e in enumerate(controls) if e.id == id), None)
        assert index is not None, f"no {id} in {window}"
        button = controls[index]
        assert desktop.inside(button.rect, window.rect), f"{button} reaches out of {window}"
        for label in controls[index + 1:]:
            if label.kind != "Text" or not label.name or label.name not in button.name:
                break
            assert desktop.inside(label.rect, button.rect, slack=1), f"the label {label} is cut off by {button}"
        assert desktop.window_at(*button.center).handle == window.handle, f"{button} is covered"
        assert not any(desktop.inside(button.center * 2, other) for other in rects), f"{button} overlaps another button"
        rects.append(button.rect)


def check_all_visible(window):
    """Nothing in the window has to be scrolled."""
    for e in desktop.elements(window):
        scroll = e.kind == "Pane" and e.pattern("Scroll")
        if scroll and scroll.CurrentVerticallyScrollable:
            raise AssertionError(f"{window} has to be scrolled")


def park():
    """The mouse out of the way: a toast waits while it is over it."""
    desktop.move(960, 40)


def nothing_sent(peer, seconds=1.5, what="clip"):
    """No clip, or nothing else of this kind, reached the peer since its last mark."""
    time.sleep(seconds)
    sent = [e for e in peer.events[peer.cursor:] if e.get("ev") == what]
    assert not sent, f"sent to {peer.name}: {sent}"


def knows(peer, id):
    peer.mark()
    peer.send(cmd="members")
    return any(m["id"] == id for m in peer.expect("members", named("members"))["members"])


def picture_of(lines):
    """A picture with text in it."""
    picture = Image.new("RGB", (900, 420), "white")
    draw = ImageDraw.Draw(picture)
    draw.rectangle((0, 0, 900, 90), fill="#264653")
    for i, line in enumerate(lines):
        draw.text((40, 22 + i * 130), line, fill="white" if i == 0 else "black", font=ImageFont.truetype("segoeui.ttf", 44))
    path = Path(tempfile.mkdtemp(prefix="nearclip-picture-")) / "picture.png"
    picture.save(path)
    return str(path)


def preview_of(size, *colors):
    """A small JPEG as a device keeps it of a page, in stripes of these colors."""
    picture = Image.new("RGB", size)
    draw, width = ImageDraw.Draw(picture), size[0] // len(colors)
    for i, color in enumerate(colors):
        draw.rectangle((i * width, 0, (i + 1) * width, size[1]), fill=color)
    file = io.BytesIO()
    picture.save(file, "JPEG", quality=80)
    return base64.b64encode(file.getvalue()).decode()


# ---------------------------------------------------------------------- the steps

def probe(run):
    """What kind of desktop this is."""
    fonts = {name: os.path.exists(rf"C:\Windows\Fonts\{name}") for name in
             ("SegoeIcons.ttf", "segmdl2.ttf", "SegUIVar.ttf", "malgun.ttf", "msyh.ttc", "msjh.ttc", "YuGothM.ttc", "CascadiaMono.ttf")}
    print("Windows", platform.version(), platform.win32_edition(), "fonts", fonts, flush=True)
    ocr = r"C:\Windows\OCR"
    print("text recognition", os.listdir(ocr) if os.path.isdir(ocr) else None, flush=True)
    print("administrator", bool(ctypes.windll.shell32.IsUserAnAdmin()), flush=True)
    if not desktop.set_resolution(1920, 1080):
        print("the resolution stays", desktop.picture().size, flush=True)
    print("scaling", desktop.scales(), flush=True)
    desktop.prepare()
    desktop.picture().save(run.shots / "desktop.png")


def prompts(run, language, text_size):
    """The questions before pairing and merging, short and long, light and dark."""
    app = run.app
    app.stop()
    app.settings(theme="light")
    app.start(language)
    for theme in ("light", "dark"):
        app.run("--theme", theme)
        for kind in ("prompt", "merge"):
            for length, name in (("short", "Pixel 9"), ("long", LONG_NAME)):
                app.run("--show", f"{kind}:{name}")
                window = app.window(" — Nearclip")
                run.shot(f"{kind}-{language}-{theme}-{text_size}-{length}", window, margin=12)
                check_buttons(window, "DeclineButton", "AddButton")
                check_all_visible(window)
                if theme == "light":
                    app.click("DeclineButton")
                else:
                    app.click("AddButton")
                    if length == "long":
                        app.expect(name=app.text("Pair_Joined", name))
                        run.shot(f"{kind}-{language}-{theme}-{text_size}-{length}-done", window, margin=12)
                app.gone()


def windows(run):
    """Every window once, without other devices."""
    app = run.begin()
    app.history()
    run.shot("alone-history")
    keys("esc")
    app.gone()
    for page in PAGES:
        app.run("--show", f"settings:{page}")
        app.expect("NavGeneral")
        time.sleep(0.5)
        run.shot(f"alone-settings-{page}")
    app.close(app.window(holding="NavGeneral"))
    for step in range(3):
        app.run("--show", f"onboarding:{step}")
        time.sleep(0.7)
        run.shot(f"alone-onboarding-{step}")


def flashes(run):
    """In dark mode no window starts out white."""
    app = run.begin(theme="dark")
    behind = desktop.picture()

    def light(picture):
        return round(ImageStat.Stat(picture.convert("L")).mean[0])

    for surface in ("flyout", "settings:general", "add", "prompt:Pixel 9", "queue"):
        second = subprocess.Popen([app.exe, "--show", surface], env=app.env)
        window = wait("window", lambda: next(iter(app.windows()), None), step=0.005)
        frames, end = [], time.monotonic() + 2
        while time.monotonic() < end:
            left, top, right, bottom = window.rect
            if right - left > 100 and bottom - top > 60:
                inside = left + 10, top + 40, right - 10, bottom - 10
                frame = desktop.picture(inside)
                frames.append((light(frame), light(behind.crop(inside)), frame))
        second.wait(10)
        print(" ", surface, "light:", *(frame[0] for frame in frames[:30]), flush=True)
        # Until the window is drawn, the desktop shows in its place.
        brightest = max(frames, key=lambda frame: frame[0] - max(frame[1], frames[-1][0]))
        brightest[2].save(run.shots / f"flash-{surface.split(':')[0]}.png")
        assert brightest[0] <= max(brightest[1], frames[-1][0]) + 15, f"{surface} flashes in dark mode"
        app.close(window)


def pairing(run):
    """A phone by link, a tablet by code with a click on Add, a laptop that is declined first."""
    app = run.begin()
    run.phone = phone = run.peer("Pixel 9", "android")
    phone.send(cmd="ticket")
    app.run(local_uri(phone.expect("ticket", named("ticket"))["uri"]))
    app.expect("JoinButton")
    time.sleep(0.5)
    run.shot("pairing-link")
    app.click("JoinButton")
    phone.expect("paired", named("paired"))
    run.id = phone.expect("the app", named("peer_up"))["id"]
    app.expect(name=app.text("Join_SuccessTitle"))
    run.shot("pairing-link-done")
    app.press("Done")
    app.close(app.window(holding="LinkBox"))

    run.tablet = tablet = run.peer(LONG_NAME, "android")
    tablet.send(cmd="pair_code", host="127.0.0.1", port=app.port)
    prompt = app.window("Add ‘")
    code = tablet.expect("code", named("pair_sas"))["sas"]
    app.expect(name=app.text("Pair_CodeAccessible", " ".join(code)))
    run.shot("pairing-code", prompt)
    check_buttons(prompt, "DeclineButton", "AddButton")
    app.click("AddButton")
    tablet.expect("paired", named("paired"))
    app.expect(name=app.text("Pair_Joined", LONG_NAME))
    run.shot("pairing-code-done", prompt)
    app.gone()

    run.laptop = laptop = run.peer("Work MacBook", "mac")
    laptop.send(cmd="pair_code", host="127.0.0.1", port=app.port)
    app.window("Add ‘Work MacBook’")
    app.click("DeclineButton")
    assert laptop.expect("answer", named("pair_failed"))["reason"] == "declined"
    app.gone()
    # With the Add device window open the question comes there.
    app.run("--show", "add")
    app.expect("AddressExpander")
    time.sleep(0.5)
    run.shot("add-device")
    laptop.mark()
    laptop.send(cmd="pair_code", host="127.0.0.1", port=app.port)
    app.expect(name=app.text("Prompt_Title", "Work MacBook"))
    run.shot("pairing-code-dialog")
    app.press("Add")
    laptop.expect("paired", named("paired"))
    laptop.expect("the app", named("peer_up", id=run.id))
    # The phone and the tablet hear of the laptop, and it of them.
    for peer in run.peers:
        wait(f"all devices at {peer.name}", lambda: all(knows(peer, other.id) for other in run.peers), step=0.3)
    run.save()


def toasts(run):
    """What arrives, putting back what it replaced, a code, and a link from another device."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    phone.send(cmd="send_text", text="Dinner at seven?")
    toast = app.window(holding="TitleText")
    run.shot("toast", toast, margin=12)
    assert not app.find("UndoButton"), "Undo is offered for something unknown"
    wait("clip on the clipboard", lambda: clipboard.text() == "Dinner at seven?")
    app.gone()

    clipboard.copy("My own copy")
    phone.expect("own copy", is_clip(text="My own copy"))
    phone.mark()
    phone.send(cmd="send_text", text="Sent from the phone")
    app.expect("UndoButton")
    toast = app.window(holding="TitleText")
    run.shot("toast-undo", toast, margin=12)
    check_buttons(toast, "UndoButton")
    assert clipboard.text() == "Sent from the phone"
    app.click("UndoButton")
    park()
    wait("earlier text on the clipboard", lambda: clipboard.text() == "My own copy")
    app.expect(name=app.text("ClipboardRestored"))
    run.shot("toast-restored", app.window(holding="TitleText"), margin=12)
    nothing_sent(phone)
    app.gone()

    # The pointer on it keeps a toast.
    phone.send(cmd="send_text", text="Read me slowly")
    toast = app.window(holding="TitleText")
    desktop.move(*center(toast))
    time.sleep(7)
    assert toast.visible, "the toast went away under the pointer"
    park()
    app.gone(timeout=3)

    phone.send(cmd="send_text", text="Sent from the phone again")
    wait("clip on the clipboard", lambda: clipboard.text() == "Sent from the phone again")
    app.window(holding="TitleText")
    app.history()
    app.expect("UndoButton")
    assert not app.find("TitleText"), "the toast shows behind the history"
    run.shot("history-replaced")
    phone.mark()
    keys("ctrl+z")
    wait("earlier text on the clipboard", lambda: clipboard.text() == "Read me slowly")
    app.expect(name=app.text("ClipboardRestored"))
    run.shot("history-restored")
    nothing_sent(phone)
    # A new clip while the history is open: the toast keeps clear of it.
    phone.send(cmd="send_text", text="Third text from the phone")
    app.expect("TitleText")
    run.shot("history-toast")
    assert app.window(holding="TitleText").rect[3] <= app.window(holding="Search").rect[1], "the toast covers the history"
    keys("esc")
    app.gone()

    phone.send(cmd="send_text", text=CODE, otp=True)
    app.expect("CopyButton")
    toast = app.window(holding="TitleText")
    run.shot("toast-code", toast, margin=12)
    check_buttons(toast, "CopyButton", "NotNowButton")
    app.click("CopyButton")
    park()
    wait("code on the clipboard", lambda: clipboard.text() == CODE)
    app.gone()

    phone.send(cmd="open", peer=run.id, url="https://example.com/")
    assert phone.expect("answer", named("open_result"), timeout=20)["result"] == "opened"
    app.expect(name=app.text("OpenedFrom", "Pixel 9"))
    run.shot("toast-opened", app.window(holding="TitleText"), margin=12)
    subprocess.run(["taskkill", "/f", "/im", "msedge.exe"], capture_output=True)


def fill_history(run):
    """One item of each kind."""
    phone, clipboard = run.phone, run.clipboard
    for text in (DINNER, PLACE, LINK, COLOR):
        run.receive(phone, text)
    phone.send(cmd="send_image", path=picture_of(INVOICE), mime="image/png")
    wait("picture on the clipboard", lambda: "PNG" in clipboard.formats())
    image = next(clip for clip in history_ids(phone) if clip["kind"] == "image")
    phone.send(cmd="image_text", id=image["id"], text="\n".join(INVOICE))
    run.receive(phone, RICH, html=RICH_HTML)
    phone.send(cmd="snippet", text=SNIPPET)
    time.sleep(1)
    clipboard.copy(CARD)
    phone.expect("card number", is_clip(text=CARD))


def keep_in_folder(phone, folder, text):
    """Another device pins a text in this folder."""
    phone.mark()
    phone.send(cmd="snippet", text=text)
    phone.send(cmd="folder", ids=[phone.expect("snippet", named("snippet"))["id"]], name=folder)


def center(window):
    left, top, right, bottom = window.rect
    return (left + right) // 2, (top + bottom) // 2


def history(run):
    """The history with every kind of item, both levels of their menus (DESIGN.md §12.4), and links on other devices."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    fill_history(run)
    app.gone()
    window = app.history()
    run.shot("history")
    desktop.scroll(*center(window), -30)
    run.shot("history-end")
    desktop.scroll(*center(window), 30)
    copy, paste, send, pin, unpin, more, delete = map(app.text, ("Copy", "ChoosePaste", "Files_SendToDevice", "Pin", "Unpin", "More", "DeleteEverywhere"))
    view, qr, word, select, back = map(app.text, ("ViewLarge", "ShowQr", "KeywordsAdd", "Select", "TakeBack"))
    call = [app.text("ActionCallOn", name) for name in ("Pixel 9", LONG_NAME)]
    for name, text, first, second in (
            ("snippet", "Hello, see you", [app.text("Edit"), send, unpin], [qr, app.text("FolderMove"), word, app.text("ShortcutSet"), select]),
            ("card", "Card number", [app.text("Show"), send], []),
            ("rich", RICH, [send, pin], [app.text("CopyPlain"), qr, word, select]),
            ("image", "Image, from", [app.text("CopyText"), send, pin], [word, select]),
            ("color", COLOR, [app.text("CopyAs"), send, pin], [qr, word, select]),
            ("link", "example.com", [app.text("OpenLink"), app.text("OpenOn"), send, pin], [app.text("CopyClean"), qr, word, select]),
            ("place", PLACE[:4], [app.text("ActionMaps"), send, pin], [qr, word, select]),
            ("dinner", DINNER[:20], [app.text("ActionCalendar", "Dec 31, 2027 7:30 PM"), *call, send, pin], [qr, word, select])):
        entries = app.menu(app.row(text))
        run.shot(f"menu-{name}")
        assert [entry.replace("\u202f", " ") for entry in entries] == [copy, paste, *first, more, delete], f"the menu of {name} has {list(entries)}"
        entries = app.more()
        run.shot(f"menu-{name}-more")
        # All of them were copied within the last hour.
        assert list(entries) == [view, *second, back], f"under More the menu of {name} has {list(entries)}"
        assert all(desktop.inside(e.rect, desktop.screen()) for e in entries.values()), f"More reaches out of the screen for {name}"
        app.close_menu()

    app.menu(app.row(COLOR))
    app.choose("CopyAs")
    run.shot("menu-copy-as")
    assert {"#F26434", COLOR, "hsl(15, 88%, 58%)"} <= app.entries().keys(), list(app.entries())
    app.click(app.entries()["#F26434"])
    wait("color on the clipboard", lambda: clipboard.text() == "#F26434")
    app.gone()

    app.history()
    app.menu(app.row("example.com"))
    app.choose("OpenOn")
    run.shot("menu-open-on")
    phone.mark()
    app.click(app.entries()["Pixel 9"])
    assert phone.expect("link to open", named("open_request"))["url"] == LINK
    app.expect(name=app.text("OpenOnDone", "Pixel 9"))
    run.shot("opened-on")
    app.menu(app.row("example.com"))
    app.choose("CopyClean")
    wait("clean link on the clipboard", lambda: clipboard.text() == CLEAN_LINK)
    app.gone()

    app.history()
    app.menu(app.row("example.com"))
    app.choose("ShowQr")
    code = app.window(app.text("ShowQr"))
    run.shot("qr-link", code, margin=12)
    keys("esc")
    app.gone()


def selecting(run):
    """Several items with Ctrl+click, Shift+click and the keyboard: copied together, and deleted."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    for text in ("One", "Two", "Three", "Four", "Five"):
        run.receive(phone, text)
    window = app.history()

    def selected(count):
        app.expect("PickCount", app.text("SelectedCount", count))

    app.click(app.row("Four"), holding="ctrl")
    selected(1)
    app.click(app.row("Two"), holding="ctrl")
    selected(2)
    run.shot("select-ctrl")
    app.click(app.row("Five"), holding="shift")
    selected(4)
    park()
    run.shot("select-shift")
    # The numbers of the turns, as the order matters.
    for row in ("✓ 1, Four", "✓ 2, Two", "✓ 3, Three", "✓ 4, Five"):
        app.row(row)
    check_buttons(window, *PICKING)
    phone.mark()
    app.click("PickCopy")
    together = "Four\r\nTwo\r\nThree\r\nFive"
    wait("texts on the clipboard", lambda: clipboard.text() == together)
    phone.expect("texts together", is_clip(text=together, live=True))
    app.expect(name=app.text("CopiedTogether", 4))
    run.shot("select-copied")
    assert not app.find("PickCount")

    keys("down", "ctrl+space", "down", "space")
    selected(2)
    run.shot("select-keys")
    keys("ctrl+a", pause=0.5)
    run.shot("select-all")
    keys("esc")
    wait("end of selecting", lambda: app.find("StatusText") and not app.find("PickCount"))

    app.menu(app.row("One"))
    app.choose("Select")
    selected(1)
    app.click(app.row("Two"))
    selected(2)
    deleted = deletions(phone, "One", "Two")
    app.click("PickDelete")
    app.expect("DeletedText", app.text("DeletedMany", 2))
    run.shot("select-deleted")
    assert not any(e.kind == "ListItem" and e.name.startswith(("One", "Two")) for e in app.elements()), "the rows are still there"
    wait("two deletions", lambda: deleted() == ["One", "Two"])
    app.expect("StatusText")


def keyboard(run):
    """The keys of the history: copying with and without formats, the menu key, numbers, and typing after a click in the list."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.receive(phone, LINK)
    run.receive(phone, RICH, html=RICH_HTML)
    assert "HTML Format" in clipboard.formats()
    app.history()
    desktop.type_text("quarterly")
    app.row(RICH)
    keys("shift+enter")
    wait("plain text", lambda: clipboard.text() == RICH and "HTML Format" not in clipboard.formats())
    app.gone()
    app.history()
    desktop.type_text("quarterly")
    app.row(RICH)
    keys("enter")
    wait("text with formats", lambda: "HTML Format" in clipboard.formats())
    app.gone()

    app.history()
    app.search("exampl")
    app.click(app.row("example.com"), holding="ctrl")
    app.expect("PickCount", app.text("SelectedCount", 1))
    keys("e")
    wait("typing in the search", lambda: app.searched() == "example")
    keys("esc")
    wait("end of selecting", lambda: not app.find("PickCount"))
    app.row("example.com").raw.SetFocus()
    keys("menu")
    more, clean = app.expect(name=app.text("More"), kind="MenuItem").name, app.text("CopyClean")
    keys(*["down"] * list(app.entries()).index(more))
    assert app.entries()[more].focused, "the arrow keys do not move in the menu"
    keys("right")
    app.expect(name=clean, kind="MenuItem")
    keys("down")
    run.shot("menu-by-key")
    assert app.entries()[clean].focused, "the arrow keys do not move under More"
    keys("enter")
    wait("clean link on the clipboard", lambda: clipboard.text() == CLEAN_LINK)
    app.gone()

    app.history()
    app.search("example")
    app.row("example.com")
    keys("ctrl+1")
    wait("link on the clipboard", lambda: clipboard.text() == LINK)
    app.gone()


def calendar(run):
    """A date in a text becomes an event for the calendar app."""
    app = run.begin()
    run.phone.send(cmd="send_text", text=DINNER)
    app.expect("TitleText")
    app.history()
    entries = app.menu(app.row(DINNER[:20]))
    app.click(next(e for name, e in entries.items() if name.startswith(app.text("ActionCalendar", ""))))
    folder = Path(tempfile.gettempdir(), "Nearclip", "Calendar")
    event = wait("calendar file", lambda: next(folder.glob("*.ics"), None)).read_text("utf-8")
    print("  event:", event.splitlines(), flush=True)
    assert "SUMMARY:Dinner with Anna on December 31\\, 2027 at 7:30 PM. Call 415-555-013" in event and "DTSTART:20271231T193000" in event
    time.sleep(3)
    desktop.picture().save(run.shots / "calendar.png")
    keys("esc")
    subprocess.run(["taskkill", "/f", "/im", "OpenWith.exe"], capture_output=True)


def pausing(run):
    """A pause with a time from the history and from the icon in the notification area."""
    app, phone = run.begin(), run.phone
    app.history()
    app.click("FooterPause")
    app.expect(name=app.text("Pause15"), kind="MenuItem")
    run.shot("pause-menu")
    app.close_menu()
    app.click("MoreButton")
    app.expect(name=app.text("PauseSyncing"), kind="MenuItem")
    run.shot("more-menu")
    app.choose("PauseSyncing")
    app.expect(name=app.text("Pause15"), kind="MenuItem")
    run.shot("more-menu-pause")
    phone.mark()
    app.choose("Pause15")
    phone.expect("goodbye", named("peer_down", id=run.id))
    app.expect("ResumeButton")
    run.shot("paused")
    app.run("--show", "settings:exchange")
    app.expect("NavGeneral")
    time.sleep(0.6)
    run.shot("paused-settings")
    app.close(app.window(holding="NavGeneral"))
    app.history()
    phone.mark()
    app.click("ResumeButton")
    phone.expect("the app again", named("peer_up", id=run.id), timeout=30)
    keys("esc")
    app.gone()

    tray_menu(run)
    run.shot("tray-menu", margin=20)
    app.click(app.expect(name=app.text("PauseSyncing"), kind="MenuItem"))
    app.expect(name=app.text("Pause60"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("tray-menu-pause", margin=20)
    phone.mark()
    app.click(app.expect(name=app.text("Pause60"), kind="MenuItem"))
    phone.expect("goodbye", named("peer_down", id=run.id))


def tray_menu(run):
    """Opens the menu of the icon in the notification area with the mouse."""
    desktop.click(*tray_icon(run), "right")
    run.app.expect(name=run.app.text("Menu_Open"), kind="MenuItem")
    time.sleep(0.4)


def tray_icon(run):
    """Where the icon in the notification area is, once it can be clicked."""
    taskbar = next(x for x in desktop.windows() if x.kind == "Shell_TrayWnd")
    # Without the buttons of open windows, such as that of the settings.
    icons = {e.name: e for e in desktop.elements(taskbar) if e.kind == "Button" and not e.id.startswith("Appid")}
    print("  taskbar", list(icons), flush=True)
    if not any(name.startswith("Nearclip") for name in icons):
        desktop.click(*next(e for name, e in icons.items() if "Hidden" in name).center)

    def icon():
        return next((e for x in desktop.windows() if "Overflow" in x.kind or x.kind == "Shell_TrayWnd" for e in desktop.elements(x)
                     if e.name.startswith("Nearclip") and not e.id.startswith("Appid")), None)
    wait("icon in the notification area", icon)
    time.sleep(0.5)
    desktop.picture().save(run.shots / "tray.png")
    return wait("icon in the notification area", icon).center


def whole_page(run, name):
    """Pictures of a settings page from top to bottom."""
    window = run.app.window(holding="NavGeneral")
    time.sleep(0.6)
    left, top, right, bottom = window.rect
    middle = right - 200, (top + bottom) // 2
    desktop.move(right - 200, top + 20)
    for part in range(5):
        run.shot(f"{name}-{part}", window)
        before = desktop.picture(window.rect).tobytes()
        desktop.scroll(*middle, -4)
        desktop.move(right - 200, top + 20)
        time.sleep(0.6)
        if desktop.picture(window.rect).tobytes() == before:
            break


def settings(run):
    """The settings with devices, their batteries, and everything new since 1.6. Meanwhile a card number leaves the clipboard by itself."""
    app, clipboard = run.begin(), run.clipboard
    run.copy(CARD)
    copied = time.monotonic()
    run.phone.send(cmd="battery", level=64, charging=True)
    run.tablet.send(cmd="battery", level=18, charging=False)
    time.sleep(1)
    for page in PAGES:
        app.run("--show", f"settings:{page}")
        whole_page(run, f"settings-{page}")
    app.run("--show", "settings:devices")
    wait("connection check", lambda: app.find(name=app.text("CheckTitle"), anywhere=True))
    names = {e.name for e in app.elements()}
    route = app.text("Connected_SameNetwork")
    assert {f"{route} · 64%", f"{route} · 18%"} <= names, "a battery level is missing"
    app.run("--show", "settings:privacy")
    clear = app.text("SettingClearSensitive")
    app.press("Detect_Title")
    wait("switch to be off", lambda: not app.expect(name=clear, kind="Button").enabled)
    run.shot("settings-detect-off")
    app.press("Detect_Title")
    wait("switch to be on", lambda: app.expect(name=clear, kind="Button").enabled)
    app.close(app.window(holding="NavGeneral"))
    assert clipboard.text() == CARD
    wait("empty clipboard", lambda: clipboard.text() is None, 200, step=0.5)
    print(f"  the card number was gone after {time.monotonic() - copied:.0f} s", flush=True)
    assert 175 < time.monotonic() - copied < 186


def pages(run, language, theme):
    """Every page of the settings (DESIGN.md §12.2), with something in the history."""
    app = run.begin(language, theme)
    fill_history(run)
    app.gone()
    for page in PAGES:
        app.run("--show", f"settings:{page}")
        whole_page(run, f"pages-{language}-{theme}-{page}")


def looking_up(run):
    """The search in the settings (DESIGN.md §12.2): by a word, by first consonants, by another word for it, and in vain. A key or a click leads to the row. The window comes back with its page
    where it was, and into view when that screen is gone."""
    app = run.begin("ko-KR")
    app.run("--show", "settings:window")
    window = app.window(holding="NavGeneral")

    def found(*settings):
        """These are the results, in this order: the name of each and that of its page."""
        wanted, shown = [f"{app.text(name)}, {app.text(page)}" for name, page in settings], []

        def look():
            shown[:] = [e.name for e in desktop.elements(window) if e.id == "SettingsResult"]
            return shown == wanted
        try:
            wait("results", look)
        except AssertionError:
            raise AssertionError(f"the search shows {shown}, and not {wanted}") from None

    def led_to(page, key, kind="Button"):
        """The page is open, and the keys are for this row."""
        control = wait(f"focus on {key}", lambda: (e := app.find(name=app.text(key), kind=kind)) and e.focused and e)
        assert app.is_chosen(page) and app.searched() == "", f"{page} is not chosen, or the search still says something"
        return control
    keys("ctrl+f")
    wait("the cursor in the search", lambda: app.expect("TextBox", kind="Edit").focused)
    nearby = "NearbyTitle", "Page_Devices"
    for name, text, settings in (("word", "블루투스", [nearby]), ("consonants", "ㅂㄹㅌㅅ", [nearby]), ("english", "dark", [("Gen_Theme", "Page_General")]),
                                 ("both", "업데이트", [("UpdateAuto", "Page_General"), ("Page_About", "Page_General")])):
        app.search(text)
        found(*settings)
        run.shot(f"looking-up-{name}", window)
    app.search("프린터")
    app.expect(name=app.text("SettingsNone", "프린터"))
    app.expect(name=app.text("SettingsNoneInfo"))
    run.shot("looking-up-nothing", window)
    keys("enter", "down", "esc")
    app.expect("LookBar")
    assert app.is_chosen("NavWindow") and app.searched() == "", "Esc does not bring the page back"

    app.search("브라우저")
    found(("SettingOpenLinks", "PageExchange"))
    # As long as a finger takes, which also repeats the key.
    desktop.keep_down("enter")
    time.sleep(0.4)
    desktop.picture(window.rect).save(run.shots / "looking-up-row.png")
    switch = led_to("NavExchange", "SettingOpenLinks")
    assert switch.pattern("Toggle").CurrentToggleState == 1, "Enter has turned the setting off"
    middle = (window.rect[1] + 48 + window.rect[3]) // 2
    assert abs(switch.center[1] - middle) < 40, f"{switch} is not in the middle, which is at {middle}"
    keys("ctrl+e")
    app.search("잠금")
    found(("Lock_Title", "Page_Privacy"), ("Lock_After", "Page_Privacy"))
    for key, name in (("down", "Lock_Title"), ("down", "Lock_After"), ("down", "Lock_After"), ("up", "Lock_Title")):
        keys(key)
        wait(f"focus on the result {name}", lambda: app.expect("SettingsResult", f"{app.text(name)}, {app.text('Page_Privacy')}").focused)
    keys("up")
    wait("focus on the search", lambda: app.expect("TextBox", kind="Edit").focused)
    app.search("다크")
    found(("Gen_Theme", "Page_General"))
    app.click("SettingsResult")
    led_to("NavGeneral", "Gen_Theme", "ComboBox")
    app.click("TextBox")
    app.search("백업")
    app.click("NavPrivacy")
    app.expect(name=app.text("Detect_Title"), kind="Button")
    assert app.searched() == "", "the search still says something"

    desktop.user32.SetWindowPos(window.handle, None, 240, 160, 1010, 690, 0x0014)  # SWP_NOZORDER | SWP_NOACTIVATE
    time.sleep(0.5)
    place = window.rect
    app.close(window)
    app.run("--show", "settings")
    window = app.window(holding="NavGeneral")
    assert window.rect == place, f"it was at {place}, and is at {window.rect}"
    assert app.is_chosen("NavPrivacy"), "another page shows"
    desktop.user32.ShowWindow(window.handle, 3)  # SW_MAXIMIZE
    time.sleep(0.7)
    app.close(window)
    app.run("--show", "settings")
    window = app.window(holding="NavGeneral")
    wait("a window as large as the screen", lambda: desktop.inside(desktop.work_area(), window.rect, slack=2))
    desktop.user32.ShowWindow(window.handle, 9)  # SW_RESTORE
    wait("the window where it was", lambda: window.rect == place)
    app = run.begin(settingsPlace={"x": 9000, "y": 300, "width": 1010, "height": 690, "isLarge": False})
    # Links from before 1.10 have the old names.
    for old, page in (("about", "NavGeneral"), ("history", "NavKeeping")):
        app.run("--show", f"settings:{old}")
        wait(page, lambda: app.is_chosen(page))
    window = app.window(holding="NavGeneral")
    assert desktop.inside(window.rect, desktop.work_area()), f"it is out of view: {window}"


def expiring(run):
    """A card number that is next in a list leaves the clipboard after three minutes as well. Then the list waits for the user."""
    app, clipboard = run.begin(), run.clipboard
    run.copy(BEFORE)
    app.run("--show", "queue")
    run.copy(CARD)
    copied = time.monotonic()
    run.copy("After the card number")
    card = app.card()
    wait("pause", lambda: app.find("PausedText", app.text("QueuePaused")), 200, step=0.5)
    print(f"  the card number was gone after {time.monotonic() - copied:.0f} s", flush=True)
    assert 175 < time.monotonic() - copied < 186
    assert clipboard.text() is None
    run.shot("queue-expired", card, margin=12)
    app.click("ContinueButton")
    wait("end of the pause", lambda: not app.find("ContinueButton"))
    assert clipboard.text() == CARD
    app.click("EndButton")
    wait("end of the card", lambda: not card.visible)
    wait("earlier text on the clipboard", lambda: clipboard.text() == BEFORE)


def checking(run):
    """The connection check: all is well, an old version, a device that is off, the firewall, a pause."""
    app = run.begin()
    firewall("allow", app.exe)
    app.run("--show", "settings:devices")
    app.expect("NavDevices")
    app.press("CheckTitle")
    app.expect(name=app.text("CheckOk"), timeout=20)
    run.shot("check-ok")

    run.tablet.quit()
    firewall("block", app.exe)
    try:
        app.press("CheckAgain")
        app.expect(name=app.text("CheckNotFound", LONG_NAME), timeout=20)
        run.shot("check-problems")
        app.click(app.expect(name=app.text("FixAllow") + ", " + app.text("CheckFirewall"), kind="Button"))
        wait("end of the firewall problem", lambda: app.find(name=app.text("CheckNotFound", LONG_NAME)) and not app.find(name=app.text("CheckFirewall")), 30)
    finally:
        firewall("allow", app.exe)
    run.shot("check-missing")
    app.click("CloseButton")
    run.older(run.tablet, "1.5.0")
    time.sleep(0.5)
    app.press("CheckTitle")
    app.expect(name=app.text("CheckOldVersion", LONG_NAME, "1.5.0"))
    run.shot("check-old-version")
    app.click("CloseButton")


def firewall(action, program):
    """The only rule for this program from now on."""
    rules = ["netsh", "advfirewall", "firewall"]
    subprocess.run([*rules, "delete", "rule", "name=all", "dir=in", f"program={program}"], capture_output=True)
    subprocess.run([*rules, "add", "rule", "name=Nearclip test", "dir=in", f"action={action}", f"program={program}", "profile=any"], check=True, capture_output=True)


def snippets(run):
    """A new snippet with all four placeholders, and what copying it writes."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.receive(phone, "the newest text")
    app.history()
    app.click("FilterPinned")
    app.click(app.expect(name=app.text("NewSnippet"), kind="Text"))
    app.expect(name=app.text("InsertLabel"))
    run.shot("snippet-new")
    desktop.type_text("On , ")
    keys("left", "left")
    app.press("InsertDate")
    keys("end")
    for key in ("InsertTime", "InsertWeekday", "InsertClipboard"):
        app.press(key)
        desktop.type_text(" ")
    park()
    run.shot("snippet-filled")
    box = app.expect(name=app.text("NewSnippet"), kind="Edit")
    text = box.pattern("Value").CurrentValue
    assert text == "On {date}, {time} {weekday} {clipboard} ", text
    wait("field for keywords", lambda: app.find(name=app.text("KeywordsTitle"), kind="Edit", anywhere=True)).raw.SetFocus()
    desktop.type_text("today, #오늘")
    run.shot("snippet-keywords")
    app.press("Save")
    row = app.row("On {date}")
    assert row.name.endswith(", #today, #오늘"), row.name
    run.shot("snippet-saved")
    app.click(row)
    copied = wait("filled snippet on the clipboard", lambda: (clipboard.text() or "").startswith("On ") and clipboard.text())
    print("  copied:", copied, flush=True)
    assert "{" not in copied and copied.rstrip().endswith("the newest text"), copied


def pasting(run):
    """Several copies pasted one after another into Notepad with the usual keys: a step back, a skip, a copy in between, and the end."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.copy(BEFORE)
    with desktop.Notepad() as notepad:
        keys("win+alt+c")
        card = app.card()
        app.expect(name=app.text("QueueEmpty"))
        run.shot("queue-empty", card, margin=12)
        name, number, street, mail = copies = "Seo Namjun", "415-555-0132", "175 Sejong-daero, Seoul", "anna@example.com"
        phone.mark()
        for text in copies:
            clipboard.copy(text)
            phone.expect("copy", is_clip(text=text))
        app.listed(f"> {name}", number, street, mail)
        assert desktop.PRIVATE in clipboard.formats(), "clipboard managers would keep the promised item"
        park()
        run.shot("queue", card, margin=12)
        desktop.picture().save(run.shots / "queue-desktop.png")
        check_buttons(card, "CloseButton", "BackButton", "SkipButton", "EndButton")
        keys("ctrl+v")
        app.listed(f"✓ {name}", f"> {number}", street, mail)
        keys("enter")
        # Only the keys of the last paste bring the next item at once. Nobody changes them within half a second.
        time.sleep(0.5)
        keys("shift+insert")
        app.listed(f"✓ {name}", f"✓ {number}", f"> {street}", mail)
        app.click("BackButton")
        app.listed(f"✓ {name}", f"> {number}", street, mail)
        assert notepad.in_front, "the card took the focus"
        keys("enter")
        # The app stands still just then. It has seen Ctrl go down, and everything is up again when it goes on.
        keys("ctrl+v", meanwhile=desktop.Standstill(app.process.pid))
        app.listed(f"✓ {name}", f"✓ {number}", f"> {street}", mail)
        app.click("SkipButton")
        app.listed(f"✓ {name}", f"✓ {number}", f"✓ {street}", f"> {mail}")
        run.shot("queue-half", card, margin=12)
        # What is copied meanwhile comes last.
        keys("enter")
        desktop.type_text("typed here")
        keys("shift+home", "ctrl+c", "end")
        app.listed(f"✓ {name}", f"✓ {number}", f"✓ {street}", f"> {mail}", "typed here")
        keys("enter", "ctrl+v")
        app.listed(f"✓ {name}", f"✓ {number}", f"✓ {street}", f"✓ {mail}", "> typed here")
        keys("enter", "ctrl+v")
        app.expect(name=app.text("QueueDone"))
        run.shot("queue-done", card, margin=12)
        wait("end of the card", lambda: not card.visible, 4)
        written = notepad.text()
        assert written == "\n".join((name, number, number, "typed here", mail, "typed here")), written
        wait("earlier text on the clipboard", lambda: clipboard.text() == BEFORE)
        assert desktop.PRIVATE not in clipboard.formats()
    sent = [e["text"] for e in phone.events[phone.cursor:] if e.get("ev") == "clip"]
    assert sent == [*copies, "typed here"], f"sent: {sent}"


def collect(run, texts):
    """Opens a list and copies these into it. Returns the card."""
    run.app.run("--show", "queue")
    for text in texts:
        run.copy(text)
    run.app.listed(f"> {texts[0]}", *texts[1:])
    return run.app.card()


def filling(run):
    """A form in Edge: three copies, then paste, Tab, paste, Tab, paste without waiting. Then the same with the menu and the mouse."""
    app, clipboard = run.begin(), run.clipboard
    run.copy(BEFORE)
    for _ in range(2):
        with desktop.Form() as form:
            card = collect(run, PERSON)
            assert form.in_front, "the card took the focus"
            keys("ctrl+v", "tab", "ctrl+v", "tab", "ctrl+v", pause=0.2)
            desktop.picture().save(run.shots / "queue-form.png")
            wait("end of the card", lambda: not card.visible)
            fields = form.fields[:3]
            wait("earlier text on the clipboard", lambda: clipboard.text() == BEFORE)
        if fields == list(PERSON):
            break
        # Nobody goes on before the text is there. The keys here do, and an Edge that has only just started takes its time for the first one on a busy runner.
        print(f"  the form has {fields}: once more", flush=True)
    assert fields == list(PERSON), fields
    with desktop.Notepad() as notepad:
        paste_with_mouse(run, notepad)


def paste_with_mouse(run, notepad):
    """Two copies with Paste in the menu of an empty Notepad."""
    card = collect(run, ("Left", "Right"))
    for _ in range(2):
        notepad.paste_from_menu()
    wait("end of the card", lambda: not card.visible)
    # The click can move the caret.
    assert notepad.text() in ("LeftRight", "RightLeft"), notepad.text()


def paste_quickly(run, what, items, work, found):
    """Pastes the items in one go. Prints what arrived and when the keys and the next items came, and says whether everything is there."""
    card = collect(run, items)
    if len(items) > 6:
        run.shot("queue-many", card, margin=12)
    with desktop.Timeline() as timeline:
        work()
        wait("end of the card", lambda: not card.visible)
    arrived = found()
    print(f"  {what}: {arrived}\n   ", timeline, flush=True)
    return arrived == list(items)


def many(run):
    """Twelve lines pasted into a page in Edge one right after the other: none is lost, and none comes twice."""
    lines = [f"Line {n:02}" for n in range(1, 13)]
    run.begin()
    with desktop.Form("d") as form:
        assert paste_quickly(run, "twelve lines in Edge", lines, lambda: keys(*["ctrl+v", "enter"] * len(lines), pause=0.2), lambda: form.fields[3].splitlines())


def fresh(run):
    """The first paste into a browser that has only just started is the slowest: it must not be lost either. Some pages read the text themselves first."""
    run.begin()
    wrong = []
    for reads in (False, True) * 2:
        card = collect(run, PERSON)
        with desktop.Timeline() as timeline, desktop.Form(reads=reads, settled=False) as form:
            keys("ctrl+v", "tab", "ctrl+v", "tab", "ctrl+v", pause=0.25)
            wait("end of the card", lambda: not card.visible)
            print(f"  a page{' that reads' if reads else ''}: {form.fields[:3]} {form.pasted}\n   ", timeline, flush=True)
            if form.fields[:3] != list(PERSON) or reads and form.pasted != list(PERSON):
                wrong.append(form.state)
    assert not wrong, f"not everything arrived: {wrong}"


def busy(run):
    """A page that takes its time: the browser is late to ask for the text, and puts it into the field another 0.7 s later. Until then the next item must not be there. The one who
    pastes waits for each text."""
    run.begin()
    card = collect(run, PERSON)
    with desktop.Timeline() as timeline, desktop.Form(reads=True, busy=True) as form:
        for n in range(3):
            keys(*["tab"][:n], "ctrl+v")
            try:
                wait(f"text in field {n + 1}", lambda: all(form.fields[:n + 1]), 5)
            except AssertionError:
                break
        print(f"  {form.fields[:3]} {form.pasted}\n   ", timeline, flush=True)
        assert form.fields[:3] == form.pasted == list(PERSON), f"not everything arrived: {form.state}"
        wait("end of the card", lambda: not card.visible)


def rapid(run):
    """Whoever is quick gets the next item as well: V a moment after Ctrl, V again and again with Ctrl held down, and Paste in the menu again and again."""
    run.begin()
    fruits, right = ("Apple.", "Banana.", "Cherry.", "Damson."), {}
    with desktop.Form() as form:
        right["a form in Edge"] = paste_quickly(run, "a form in Edge", PERSON, lambda: keys("ctrl+v", "tab", "ctrl+v", "tab", "ctrl+v", pause=0.3), lambda: form.fields[:3])
        keys("shift+tab", "shift+tab")
        # In place of what is there. Tab selects that by itself.
        right["quick keys"] = paste_quickly(run, "V 30 ms after Ctrl in Edge", COMPANY, lambda: keys("ctrl+a", "ctrl+v", "tab", "ctrl+v", "tab", "ctrl+v", pause=0.05),
                                            lambda: form.fields[:3])
    with desktop.Notepad() as notepad:
        def written():
            text = notepad.text()
            keys("ctrl+a", "delete")
            return [part + "." for part in text.split(".")[:-1]]
        # With the time that the keys are down, about six times a second.
        right["Ctrl held down"] = paste_quickly(run, "V V V V with Ctrl held down", fruits, lambda: keys("ctrl+v+v+v+v", pause=0.13), written)
        right["Ctrl+V again and again"] = paste_quickly(run, "Ctrl+V four times", fruits, lambda: keys(*["ctrl+v"] * 4, pause=0.1), written)

        def menu():
            place, paste = notepad.paste_from_menu()
            for _ in range(3):
                desktop.click(*place, "right")
                time.sleep(0.2)
                desktop.click(*paste)
                # The caret is behind what was pasted, and not where the click was.
                time.sleep(0.05)
        # A click can move the caret, so the order says nothing here.
        right["the menu"] = paste_quickly(run, "Paste in the menu four times", fruits, menu, lambda: sorted(written()))
    assert all(right.values()), f"not everything arrived: {[what for what in right if not right[what]]}"


def interrupted(run):
    """What is not for the list: a password, files, a clip from another device, and a program that reads every change."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.copy(BEFORE)
    with desktop.Notepad() as notepad:
        app.run("--show", "queue")
        for text in ("Apple", "Banana", "Cherry", "Damson", "Elder"):
            run.copy(text)
        app.listed("> Apple", "Banana", "Cherry", "Damson", "Elder")
        card = app.card()
        phone.mark()
        clipboard.copy("correct horse battery staple", private=True)
        app.expect("PausedText", app.text("QueuePaused"))
        run.shot("queue-paused", card, margin=12)
        check_buttons(card, "ContinueButton", "BackButton", "SkipButton", "EndButton")
        keys("ctrl+v", "enter")
        time.sleep(0.5)
        app.listed("> Apple", "Banana", "Cherry", "Damson", "Elder")
        app.click("ContinueButton")
        wait("end of the pause", lambda: not app.find("ContinueButton"))
        keys("ctrl+v", "enter")
        app.listed("✓ Apple", "> Banana", "Cherry", "Damson", "Elder")
        file = Path(tempfile.mkdtemp(prefix="nearclip-file-"), "Notes.txt")
        file.write_text("A file", "utf-8")
        clipboard.copy_files(file)
        app.expect("PausedText", app.text("QueuePaused") + " " + app.text("QueueNotAdded"))
        run.shot("queue-paused-files", card, margin=12)
        app.click("ContinueButton")
        wait("end of the pause", lambda: not app.find("ContinueButton"))
        # The list keeps the clipboard, so a toast would not be true.
        phone.send(cmd="send_text", text="From the phone")
        time.sleep(1.5)
        assert [x.handle for x in app.windows()] == [card.handle], f"{app.windows()} show a clip from another device"
        # A code still asks, above the card.
        phone.send(cmd="send_text", text="730155", otp=True)
        toast = app.window(holding="NotNowButton")
        time.sleep(0.5)
        run.shot("queue-toast", card, toast, margin=12)
        assert toast.rect[3] <= card.rect[1], "the toast covers the card"
        app.click("NotNowButton")
        keys("ctrl+v", "enter")
        app.listed("✓ Apple", "✓ Banana", "> Cherry", "Damson", "Elder")
        with desktop.ClipboardReader():
            app.click("BackButton")
            app.listed("✓ Apple", "> Banana", "Cherry", "Damson", "Elder")
            time.sleep(1)
            # A request says nothing about a paste now. The keys do.
            keys("ctrl+v", "enter")
            app.listed("✓ Apple", "✓ Banana", "> Cherry", "Damson", "Elder")
            time.sleep(1)
            app.listed("✓ Apple", "✓ Banana", "> Cherry", "Damson", "Elder")
            assert not app.find("Hint"), "the hint shows although the keys are enough"
            # A paste with the mouse cannot be told.
            notepad.paste_from_menu()
            app.expect("Hint")
            run.shot("queue-reader", card, margin=12)
            check_buttons(card, "BackButton", "SkipButton", "EndButton")
            app.listed("✓ Apple", "✓ Banana", "> Cherry", "Damson", "Elder")
            app.click("SkipButton")
            app.listed("✓ Apple", "✓ Banana", "✓ Cherry", "> Damson", "Elder")
        keys("end", "enter", "ctrl+v", "enter")
        app.listed("✓ Apple", "✓ Banana", "✓ Cherry", "✓ Damson", "> Elder")
        wait("end of the hint", lambda: not app.find("Hint"), 6)
        # That program is gone, so requests tell it again.
        time.sleep(2.5)
        app.listed("✓ Apple", "✓ Banana", "✓ Cherry", "✓ Damson", "> Elder")
        assert notepad.text() == "correct horse battery staple\nApple\nBanana\nBanana\nCherry\nDamson\n", notepad.text()
        app.click("EndButton")
        wait("end of the card", lambda: not card.visible)
        wait("earlier text on the clipboard", lambda: clipboard.text() == BEFORE)
    assert not any("battery staple" in e.get("text", "") for e in phone.events), "a password was sent"


def administrator(run):
    """Notepad runs as an administrator and Nearclip does not. Windows hides from Nearclip which keys and buttons go down there, and drops the keys
    that Nearclip presses itself."""
    app, phone = run.begin(as_user=True, pasteAfterChoosing=True), run.phone
    phone.send(cmd="snippet", text="Kind regards, Namjun")
    phone.expect("snippet", named("snippet"))
    app.history()
    app.menu(app.row("Kind regards"))
    app.choose("ShortcutSet")
    app.expect(name=app.text("ShortcutInfoPaste"))
    time.sleep(0.5)
    keys("ctrl+alt+m", pause=0.3)
    wait("Save", lambda: app.expect("PrimaryButton").enabled)
    app.click("PrimaryButton")
    park()
    app.expect("Shortcut", "Ctrl+Alt+M")
    keys("esc")
    app.gone()
    with desktop.Notepad() as notepad:
        seen = Path(tempfile.mkdtemp(prefix="nearclip-keys-"), "seen")
        watcher = desktop.UserProcess([sys.executable, "-c", WATCH_V, seen], os.environ)
        time.sleep(1)
        keys("v", "v", "v", "ctrl+a", "delete")
        watcher.wait(20)
        print("  V went down 3 times, and a program with the rights of a user saw", seen.read_text(), flush=True)

        # The item is copied, and a toast says how to paste it.
        keys("ctrl+alt+m")
        app.expect(name=app.text("ShortcutCopied", "Ctrl+V"))
        run.shot("shortcut-copied")
        assert not notepad.text(), notepad.text()
        keys("ctrl+v")
        wait("the snippet in Notepad", lambda: notepad.text() == "Kind regards, Namjun")
        keys("ctrl+a", "delete")
        app.gone()
        # So is one that was chosen in the history to be pasted.
        app.pick("Kind")
        app.expect(name=app.text("ShortcutCopied", "Ctrl+V"))
        app.gone()
        assert notepad.in_front and not notepad.text(), notepad.text()

        lines = ("First", "Second", "Third")
        assert paste_quickly(run, "three lines", lines, lambda: keys(*["ctrl+v", "enter"] * len(lines), pause=0.25), lambda: notepad.text().splitlines())
        keys("ctrl+a", "delete")
        paste_with_mouse(run, notepad)
        keys("ctrl+a", "delete")
        # With a program that reads every change nothing is left to tell a paste by.
        with desktop.ClipboardReader():
            card = collect(run, ("One", "Two"))
            app.expect("Hint")
            run.shot("queue-administrator", card, margin=12)
            for _ in range(2):
                keys("ctrl+v", "enter")
                app.click("SkipButton")
                time.sleep(0.5)
            wait("end of the card", lambda: not card.visible)
        assert notepad.text() == "One\nTwo\n", notepad.text()


def arranging(run):
    """A list from the history in the order the items were picked. Its rows and the card are moved with the mouse, and the card remembers its place."""
    app, phone = run.begin(), run.phone
    for text in ("Red", "Green", "Blue", "White"):
        run.receive(phone, text)
    app.gone()
    window = app.history()
    for text in ("Blue", "Red", "Green", "White"):
        app.click(app.row(text), holding="ctrl")
    app.expect("PickCount", app.text("SelectedCount", 4))
    park()
    run.shot("queue-picks", window)
    app.click("PickQueue")
    app.listed("> Blue", "Red", "Green", "White")
    card = app.card()

    def row(text):
        return wait(f"row '{text}'", lambda: next((e for e in desktop.elements(card) if e.kind == "ListItem" and e.name.endswith(text)), None))
    desktop.drag(row("Green").center, (row("Blue").center[0], row("Blue").rect[1] + 6), lambda: run.shot("queue-drag", card, margin=12))
    app.listed("> Green", "Blue", "Red", "White")
    app.click(row("Red"))
    app.listed("Green", "Blue", "> Red", "White")
    desktop.move(*row("Blue").center)
    time.sleep(0.4)
    run.shot("queue-hover", card, margin=12)
    app.click(app.expect("RemoveButton", app.text("QueueRemove")))
    app.listed("Green", "> Red", "White")
    desktop.drag(row("Green").center, (row("White").center[0], row("White").rect[3] - 4))
    app.listed("> Red", "White", "Green")
    desktop.drag(app.expect("TitleText").center, (420, 260))
    moved = card.rect
    print("  the card was moved to", moved, flush=True)
    assert moved[0] < 600 and moved[1] < 400
    app.click("EndButton")
    wait("end of the card", lambda: not card.visible)
    park()
    app.run("--show", "queue")
    wait("the card again", lambda: card.visible)
    time.sleep(0.5)
    assert all(abs(a - b) <= 2 for a, b in zip(card.rect[:2], moved[:2])), f"the card came back at {card.rect}"


def steering(run):
    """The icon in the notification area leads to the card for the keyboard. Its keys move, remove and leave, and its menu or quitting ends the list."""
    app = run.begin()
    with desktop.Notepad() as notepad:
        app.run("--show", "queue")
        for text in ("Spring", "Summer", "Autumn"):
            run.copy(text)
        app.listed("> Spring", "Summer", "Autumn")
        card = app.card()
        tray_menu(run)
        app.click(app.expect(name=app.text("QueueTitle"), kind="MenuItem"))
        progress = app.expect(name=app.text("QueueProgress", 0, 3), kind="MenuItem")
        time.sleep(0.4)
        run.shot("tray-menu-queue", margin=20)
        app.click(progress)
        wait("focus on the card", lambda: desktop.in_front().handle == card.handle)
        keys("alt+down", pause=0.5)
        app.listed("> Summer", "Spring", "Autumn")
        run.shot("queue-keyboard", card, margin=12)
        keys("delete", pause=0.5)
        app.listed("> Summer", "Autumn")
        keys("esc")
        wait("Notepad in front", lambda: notepad.in_front)
        tray_menu(run)
        app.click(app.expect(name=app.text("QueueTitle"), kind="MenuItem"))
        app.click(app.expect(name=app.text("QueueEnd"), kind="MenuItem"))
        wait("end of the card", lambda: not card.visible)
        wait("Notepad in front", lambda: notepad.in_front)
    # Quitting ends a list as well.
    run.copy(BEFORE)
    app.run("--show", "queue")
    run.copy("Not pasted")
    app.listed("> Not pasted")
    app.stop()
    assert run.clipboard.text() == BEFORE, "the clipboard did not get back what it held"


def shortcuts(run):
    """Keys for a pinned item paste it into Notepad. They follow an edit on another device and can be removed."""
    app, phone = run.begin(pasteAfterChoosing=True), run.phone
    phone.send(cmd="snippet", text="Kind regards, Namjun")
    snippet = phone.expect("snippet", named("snippet"))["id"]
    app.history()
    app.menu(app.row("Kind regards"))
    app.choose("ShortcutSet")
    app.expect(name=app.text("ShortcutInfoPaste"))
    time.sleep(0.5)
    run.shot("shortcut-dialog")
    taken = app.text("ShortcutTaken")
    for chord, problem in (("win+alt+v", taken), ("m", app.text("ShortcutModifier", "Ctrl, Alt, Win")), ("win+alt+c", taken), ("ctrl+v", taken)):
        keys(chord, pause=0.3)
        app.expect(name=problem)
        assert not app.expect("PrimaryButton").enabled, f"{chord} can be saved"
    run.shot("shortcut-taken")
    keys("ctrl+alt+m", pause=0.3)
    wait("Save", lambda: app.expect("PrimaryButton").enabled)
    run.shot("shortcut-keys")
    app.click("PrimaryButton")
    park()
    app.expect("Shortcut", "Ctrl+Alt+M")
    run.shot("shortcut-row")
    keys("esc")
    app.gone()
    with desktop.Notepad() as notepad:
        keys("ctrl+alt+m")
        wait("the snippet in Notepad", lambda: notepad.text() == "Kind regards, Namjun")
        phone.send(cmd="edit_snippet", id=snippet, text="Best wishes, Namjun")
        time.sleep(1)
        keys("enter", "ctrl+alt+m")
        wait("the edited snippet in Notepad", lambda: notepad.text() == "Kind regards, Namjun\nBest wishes, Namjun")
        # It goes in front of a list, which then goes on.
        app.run("--show", "queue")
        run.copy("Between")
        app.listed("> Between")
        keys("enter", "ctrl+alt+m")
        app.listed("✓ Best wishes, Namjun", "> Between")
        keys("enter", "ctrl+v")
        wait("both in Notepad", lambda: notepad.text() == "Kind regards, Namjun\nBest wishes, Namjun\nBest wishes, Namjun\nBetween")
        wait("end of the card", lambda: not app.windows())
        # What is chosen in the history is pasted too, with that setting.
        keys("enter")
        app.pick("Best")
        wait("the chosen snippet in Notepad", lambda: notepad.text().endswith("\nBetween\nBest wishes, Namjun"))
        app.history()
        app.menu(app.row("Best wishes"))
        app.more()
        run.shot("shortcut-menu")
        app.choose("ShortcutRemove")
        wait("end of the shortcut", lambda: not app.find("Shortcut", "Ctrl+Alt+M"))
        keys("esc")
        app.gone()

    # The keys for pasting in order are changed in the settings, and removed.
    app.run("--show", "settings:keys")
    title = app.text("QueueShortcut")

    def button(name):
        found = wait(f"button {name}", lambda: app.find(name=name, kind="Button", anywhere=True))
        found.pattern("ScrollItem").ScrollIntoView()
        time.sleep(0.4)
        return app.expect(name=name, kind="Button")
    app.click(button(f"{title}, Win + Alt + C"))
    keys("ctrl+alt+q", pause=0.3)
    button(f"{title}, Ctrl + Alt + Q")
    run.shot("shortcut-settings")
    keys("ctrl+alt+q")
    card = app.card()
    keys("ctrl+alt+q")
    wait("end of the card", lambda: not card.visible)
    app.click(button(app.text("ShortcutRemove") + ", " + title))
    app.click(button(f"{title}, {app.text('ShortcutSet')}"))
    keys("win+alt+c", pause=0.3)
    button(f"{title}, Win + Alt + C")


def viewing(run):
    """The large view of a text, a picture and a link: the keys, zooming, copying a part, and choosing from it."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.receive(phone, LINK)
    link = next(clip for clip in history_ids(phone) if clip.get("text") == LINK)
    phone.send(cmd="title", id=link["id"], title="How to grow tomatoes on a balcony")
    phone.send(cmd="send_image", path=picture_of(INVOICE), mime="image/png")
    wait("picture on the clipboard", lambda: "PNG" in clipboard.formats())
    run.receive(phone, DINNER)
    app.gone()
    history = app.history()
    app.row("How to grow tomatoes")
    run.shot("title-row", history)
    app.menu(app.row(DINNER[:20]))
    app.choose("ViewLarge")
    view = app.window(app.text("ViewLarge"))
    app.expect("InfoText", app.text("ViewTextInfo", len(DINNER), 1))
    time.sleep(0.5)
    run.shot("view-text")
    assert history.visible and view.rect[2] <= history.rect[0], "the large view covers the history"
    phone.mark()
    keys("ctrl+shift+right", "ctrl+shift+right", "ctrl+c")
    part = phone.expect("part of the text", named("clip"))["text"]
    assert DINNER.startswith(part) and 5 < len(part) < 20, part
    run.shot("view-text-part", view)

    def zoom():
        info = app.expect("InfoText").name
        return int("".join(c for c in info.split("·")[-1] if c.isdigit()))
    keys("down")
    wait("the picture", lambda: app.find("ImagePane") and "900 × 420" in app.expect("InfoText").name)
    time.sleep(0.7)
    run.shot("view-image", view)
    fits = zoom()
    check_buttons(view, "ZoomOutButton", "ZoomFitButton", "ZoomInButton", "CopyTextButton", "CopyButton")
    app.click("ZoomInButton")
    wait("larger picture", lambda: zoom() > fits)
    keys("ctrl+plus", "ctrl+plus", "ctrl+plus", pause=0.4)
    larger = wait("much larger picture", lambda: zoom() > fits * 1.8 and zoom())
    time.sleep(0.5)
    run.shot("view-image-zoomed", view)
    x, y = app.expect("ImagePane").center
    before = desktop.picture(view.rect).tobytes()
    desktop.drag((x, y), (x - 150, y - 60))
    assert desktop.picture(view.rect).tobytes() != before, "the picture cannot be dragged"
    keys("ctrl+minus", pause=0.5)
    assert zoom() < larger
    keys("ctrl+0")
    wait("whole picture", lambda: zoom() == fits)
    keys("down")
    app.expect("PageTitle", "How to grow tomatoes on a balcony")
    run.shot("view-link", view)
    keys("esc")
    wait("end of the large view", lambda: not view.visible)
    assert history.visible, "the history closed with the large view"
    keys("space")
    app.window(app.text("ViewLarge"))
    time.sleep(0.5)
    keys("enter")
    wait("link on the clipboard", lambda: clipboard.text() == LINK)
    app.gone()


def filtering(run):
    """The filters by device and date: their menu, the calendar, the chips, and clearing them."""
    app, phone, tablet = run.begin(), run.phone, run.tablet
    run.receive(phone, "Something from the phone")
    run.receive(tablet, "Something from the tablet")
    run.copy("Something from this PC")
    window = app.history()

    def rows(*wanted):
        def names():
            return [e.name for e in desktop.elements(window) if e.kind == "ListItem" and e.name.startswith("Something")]
        wait(f"rows {wanted}", lambda: len(names()) == len(wanted) and all(name.startswith("Something from " + text) for name, text in zip(names(), wanted)))
    app.search("something")
    rows("this PC", "the tablet", "the phone")
    app.click("FilterButton")
    app.expect(name=app.text("FilterDevice"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("filter-menu")
    app.choose("FilterDevice")
    app.expect(name="Pixel 9", kind="MenuItem")
    run.shot("filter-devices")
    app.click(app.expect(name="Pixel 9", kind="MenuItem"))
    chip = app.expect(name=app.text("FilterRemove", "Pixel 9"), kind="Button")
    rows("the phone")
    app.click("FilterButton")
    app.choose("FilterDate")
    app.expect(name=app.text("FilterWeek"), kind="MenuItem")
    run.shot("filter-dates")
    app.choose("Section_Yesterday")
    app.expect(name=app.text("Empty_NoMatches"))
    park()
    run.shot("filter-none", window)
    app.click("EmptyClear")
    rows("this PC", "the tablet", "the phone")
    app.click("FilterButton")
    app.choose("FilterDate")
    app.choose("FilterDay")
    time.sleep(1)
    run.shot("filter-calendar")
    today = time.localtime().tm_mday
    app.click(wait("today in the calendar", lambda: next((e for e in app.elements() if e.kind == "DataItem" and e.enabled and not e.offscreen
                                                          and str(today) in e.name.replace(",", " ").split()), None)))
    wait("chip of the day", lambda: any(e.kind == "Button" and e.name.startswith(app.text("FilterRemove", "")) for e in app.elements()))
    rows("this PC", "the tablet", "the phone")
    run.shot("filter-day", window)
    # The calendar shows the day that is chosen.
    app.click("FilterButton")
    app.choose("FilterDate")
    app.choose("FilterDay")
    time.sleep(1)
    chosen = [e.name for e in app.elements() if e.kind == "DataItem" and e.pattern("SelectionItem").CurrentIsSelected]
    assert len(chosen) == 1 and str(today) in chosen[0].replace(",", " ").split(), f"the calendar marks {chosen}"
    run.shot("filter-calendar-chosen")
    keys("esc", pause=0.4)
    keys("esc")
    app.gone()
    app.history()
    assert not any(e.kind == "Button" and e.name.startswith(app.text("FilterRemove", "")) for e in app.elements()), "the filter is still on"


def folders(run):
    """Folders for pinned items: a new one from the menu, moving several, closing, renaming, deleting and taking that back."""
    app, phone = run.begin(), run.phone
    for text in ("Office address", "Home address", "Bank account"):
        run.receive(phone, text)
    app.gone()
    window = app.history()

    def folder(name, count, open=True):
        return app.expect(name=app.text("FolderOpenA11y" if open else "FolderClosedA11y", name, count), kind="ListItem")

    def named_dialog(name):
        app.expect("PrimaryButton")
        time.sleep(0.4)
        keys("ctrl+a")
        desktop.type_text(name)
        run.shot(f"folder-name-{name}", window)
        app.click("PrimaryButton")
    app.click(app.row("Office"), holding="ctrl")
    app.click(app.row("Home"))
    app.click("PickFolder")
    app.expect(name=app.text("FolderNew"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("folder-menu")
    app.choose("FolderNew")
    named_dialog("Addresses")
    # Everything still shows, with what is in the folder at its time.
    app.folder("Addresses", 2)
    assert [name.split(",")[0] for name in app.items()] == ["Bank account", "Home address", "Office address"], app.items()
    assert "Addresses" in app.row("Home address").name, "the row does not say where it is"
    app.click("FilterPinned")
    app.row("Home address")
    park()
    run.shot("folder", window)
    app.click(folder("Addresses", 2))
    folder("Addresses", 2, open=False)
    assert not any(e.kind == "ListItem" and e.name.startswith("Home address") for e in desktop.elements(window)), "the folder is not closed"
    run.shot("folder-closed", window)
    keys("right")
    folder("Addresses", 2)
    keys("left")
    folder("Addresses", 2, open=False)
    app.search("home")
    app.row("Home address")
    for _ in "home":
        keys("back", pause=0.05)
    folder("Addresses", 2, open=False)
    app.click("FilterAll")
    app.row("Home address")
    app.menu(app.row("Bank account"))
    app.choose("Pin")
    time.sleep(0.7)
    app.menu(app.row("Bank account"))
    app.choose("FolderMove")
    app.expect(name="Addresses", kind="MenuItem")
    run.shot("folder-move")
    app.click(app.expect(name="Addresses", kind="MenuItem"))
    app.folder("Addresses", 3)
    app.click("FilterPinned")
    folder("Addresses", 3, open=False)
    app.click(folder("Addresses", 3, open=False), "right")
    app.expect(name=app.text("FolderRename"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("folder-own-menu")
    app.choose("FolderRename")
    named_dialog("Where to")
    folder("Where to", 3, open=False)
    # By key, and typed at once.
    keys("up", "f2", pause=0)
    desktop.type_text("Places")
    keys("enter")
    folder("Places", 3, open=False)
    keys("esc")
    app.gone()
    app.history()
    assert app.is_chosen("FilterAll"), "the filter of the last visit is still on"
    app.click("FilterPinned")
    row = folder("Places", 3, open=False)
    app.click(row, "right")
    app.choose("FolderDelete")
    app.expect("DeletedText")
    app.row("Bank account")
    run.shot("folder-deleted", window)
    app.click("TakeBackButton")
    folder("Places", 3, open=False)
    phone.mark()
    app.click(folder("Places", 3, open=False), "right")
    app.choose("FolderDelete")
    phone.expect("items without a folder", lambda e: e.get("ev") == "folder" and e["name"] == "", timeout=10)


def folder_line(run):
    """The popup begins with what was copied last, however much is pinned (DESIGN.md §12.1). Its folders stand in one line under the filters: a click shows one and another click ends that, a row that is
    dropped on one is pinned there, and the wheel and the keys get to those there is no room for. The next time it opens with everything."""
    app, phone, names = run.begin(), run.phone, ("Clients", "Errands", "Family", "Recipes", "Travel", "Work")
    everything = "Newest", *(f"Pinned {n}" for n in range(6, 0, -1)), "Oldest"

    def shows(*texts):
        wait(f"items {texts}", lambda: [name.split(",")[0] for name in app.items()] == list(texts))

    def button(name, count=1):
        """The button of this folder, which can be out of view."""
        return app.scroll_to("Folder", app.text("FolderA11y", name, count))

    def chosen(name, count=1):
        wait(f"the folder {name}", lambda: app.is_chosen("Folder", app.text("FolderA11y", name, count)))

    def focused():
        return next((e for e in reversed(app.elements()) if e.focused), None)
    run.receive(phone, "Oldest")
    app.gone()
    app.history()
    app.row("Oldest")
    assert not app.find("FolderLine"), "there is a line for folders, and there are none"
    keys("esc")
    app.gone()
    for n, name in enumerate(names, 1):
        keep_in_folder(phone, name, f"Pinned {n}")
        # They also come by way of the other devices. What was made within a few milliseconds can change places then.
        time.sleep(0.2)
    run.receive(phone, "Newest")
    app.gone()
    window = app.history()
    wait("the folders", lambda: [e.name for e in app.folders()] == [app.text("FolderA11y", name, 1) for name in names])
    shows(*everything)
    assert "Work" in app.row("Pinned 6").name, "the row does not say where it is"
    park()
    run.shot("folder-line", window)

    app.click(button("Errands"))
    shows("Pinned 2")
    chosen("Errands")
    park()
    run.shot("folder-line-chosen", window)
    # A search stays in the folder, and so does the way back from what was copied around an item.
    app.search("pinned")
    shows("Pinned 2")
    app.menu(app.row("Pinned 2"))
    app.choose("ShowAround")
    app.expect("AroundBackButton")
    shows(*everything)
    assert app.is_chosen("FilterAll"), "a filter is still on"
    app.click("AroundBackButton")
    shows("Pinned 2")
    chosen("Errands")
    assert app.searched() == "pinned", "the search has not come back"
    keys("ctrl+a", "delete")
    app.click(button("Errands"))
    shows(*everything)
    assert app.is_chosen("FilterAll"), "none of the filters shows"

    def picture():
        time.sleep(0.3)
        desktop.picture().save(run.shots / "folder-line-dragging.png")
    phone.mark()
    desktop.drag(app.row("Newest").center, button("Clients").center, picture)
    phone.expect("the folder of the row", named("folder", name="Clients"))
    app.expect(name=app.text("FolderPinned", "Clients"), kind="Text")
    run.shot("folder-line-dropped", window)
    app.folder("Clients", 2)
    assert "Clients" in app.row("Newest").name, "the row does not say that it is pinned"
    # With Esc over a folder the row goes back, and nothing else happens.
    phone.mark()
    desktop.drag(app.row("Pinned 6").center, button("Errands").center, lambda: keys("esc"))
    nothing_sent(phone, what="folder")
    assert window.visible, "Esc while a row was dragged closed the popup"

    assert app.folders()[-1].offscreen, f"there is room for {app.folders()[-1]}"
    desktop.scroll(*button("Errands").center, -30)
    app.click(app.folder("Work", 1))
    shows("Pinned 6")
    park()
    run.shot("folder-line-end", window)
    app.click("FilterAll")
    shows(*everything)
    # With the keys past the filters to the last folder, which comes into view, and back.
    keys(*["ctrl+pagedown"] * (4 + len(names)))
    chosen("Work")
    last = app.folder("Work", 1)
    assert desktop.inside(last.rect, window.rect), f"{last} is not in {window}"
    keys(*["ctrl+pageup"] * len(names))
    wait("the pinned items", lambda: app.is_chosen("FilterPinned"))
    # Tab goes past the filters without choosing one of them. From a folder the arrow keys lead to the next one, and Space chooses it and ends that.
    keys("ctrl+pagedown")
    chosen("Clients", 2)
    app.click("TextBox")
    for _ in range(8):
        keys("tab", pause=0.4)
        chosen("Clients", 2)
        if (at := focused()) and at.id == "Folder":
            break
    else:
        raise AssertionError(f"Tab does not get to the folders. The focus is at {focused()}")
    run.shot("folder-line-focus", window)
    # Another device puts something into a folder. The focus stays where it is.
    keep_in_folder(phone, "Work", "Pinned 7")
    wait("two items in the last folder", lambda: app.folders()[-1].name == app.text("FolderA11y", "Work", 2))
    at = focused()
    assert at and at.name == app.text("FolderA11y", "Clients", 2), f"the focus went to {at}"
    for key, name in (("right", "Errands"), ("right", "Family"), ("left", "Errands")):
        keys(key, pause=0.4)
        at = focused()
        assert at and at.name == app.text("FolderA11y", name, 1), f"the arrow keys lead to {at}"
    chosen("Clients", 2)
    keys("space")
    chosen("Errands")
    keys("space")
    wait("the filter from before", lambda: app.is_chosen("FilterPinned"))

    # The folder that shows is still that one under another name, and comes into view at its new place.
    app.click(button("Family"))
    shows("Pinned 3")
    app.click(button("Family"), "right")
    app.expect(name=app.text("FolderRename"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("folder-line-menu")
    app.choose("FolderRename")
    app.expect("PrimaryButton")
    time.sleep(0.4)
    keys("ctrl+a")
    desktop.type_text("Zoo trips")
    app.click("PrimaryButton")
    chosen("Zoo trips")
    shows("Pinned 3")
    # Without its last item there is no such folder, and everything shows. It comes back with the item.
    keys("delete")
    app.expect("DeletedText")
    wait("all items", lambda: app.is_chosen("FilterAll"))
    assert not any("Zoo" in e.name for e in app.folders()), "an empty folder is still there"
    keys("ctrl+z")
    button("Zoo trips")
    app.click(button("Travel"))
    shows("Pinned 5")
    keys("esc")
    app.gone()
    app.history()
    app.row("Newest")
    assert app.is_chosen("FilterAll"), "the folder of the last visit still shows"
    app.folder("Clients", 2)


def undoing(run):
    """Deleting is taken back with the button or Ctrl+Z, and final after five seconds."""
    app, phone = run.begin(), run.phone
    for text in ("Keep me", "Delete me", "Keep me too"):
        run.receive(phone, text)
    app.gone()
    window = app.history()

    def gone():
        return not any(e.kind == "ListItem" and e.name.startswith("Delete me") for e in desktop.elements(window))
    deleted = deletions(phone, "Delete me")
    app.search("me")
    app.row("Keep me too")
    keys("down", "ctrl+delete")
    app.expect("DeletedText", app.text("DeletedOne"))
    assert gone()
    app.row("Keep me")
    run.shot("deleted", window)
    check_buttons(window, "TakeBackButton")
    keys("ctrl+z")
    app.row("Delete me")
    app.expect("StatusText")
    app.trash(app.row("Delete me"))
    app.expect("DeletedText")
    app.click("TakeBackButton")
    app.row("Delete me")
    time.sleep(1)
    assert not deleted(), "it was deleted on the other devices"
    # Without a search the Delete key alone does it.
    keys("esc")
    app.gone()
    app.history()
    app.menu(app.row("Delete me"))
    app.choose("DeleteEverywhere")
    app.expect("DeletedText")
    keys("esc")
    app.gone()
    wait("deletion on the phone", deleted, 8)
    app.history()
    assert gone()


def ending(run):
    """When the user logs off, the app quits like from its menu: a deletion that could still be taken back is final."""
    app, phone = run.begin(), run.phone
    run.receive(phone, "The last one")
    app.gone()
    app.history()
    deleted = deletions(phone, "The last one")
    app.menu(app.row("The last one"))
    app.choose("DeleteEverywhere")
    app.expect("DeletedText")
    desktop.user32.PostMessageW(desktop.user32.FindWindowW("NearclipMessageWindow", None), 0x16, 1, 0)
    app.process.wait(10)
    wait("deletion at the end", deleted, 20)


def scrolling(run):
    """The history stays where the user scrolled it while something arrives and while an item is deleted."""
    app, phone = run.begin(), run.phone
    for number in range(24):
        run.receive(phone, f"Line {number:02}")
    app.gone()
    window = app.history()

    def places():
        """Where the rows are that show, from top to bottom."""
        return {e.name[:7]: e.rect[1] for e in desktop.elements(window) if e.kind == "ListItem" and e.name.startswith("Line") and not e.offscreen and e.size[1] > 40}

    def stays(*lines):
        now = places()
        assert all(abs(now.get(line, 9999) - before[line]) <= 2 for line in lines), f"the list moved from {before} to {now}"

    def scrolled():
        desktop.scroll(*center(window), -2)
        time.sleep(0.5)
        return "Line 23" not in places()
    wait("another part of the list", scrolled)
    before = places()
    print("  rows:", before, flush=True)
    first, second, third, *_ = before
    run.receive(phone, "Something new")
    time.sleep(0.7)
    stays(first, second, third)
    app.trash(app.row(third))
    app.expect("DeletedText")
    time.sleep(0.5)
    stays(first, second)
    run.shot("scrolled", window)
    keys("ctrl+z")
    time.sleep(0.5)
    stays(first, second, third)
    keys("esc")
    app.gone()

    # Along the bottom the selected card can be so far away that it is not there any more. The keys go on from it all the same.
    app.stop()
    app.settings(look="bar")
    app.start()
    row = app.history()
    app.starting("Something new", "ListItem")

    def far_away():
        desktop.scroll(*center(row), -5)
        return not any(name.startswith(("Something new", "Line 23")) for name in app.items())
    wait("the other end of the row", far_away)
    keys("right")
    assert app.starting("Line 23", "ListItem").pattern("SelectionItem").CurrentIsSelected, "it is not selected"
    run.shot("scrolled-back", row)


def titles(run):
    """The title and the picture of a page on the internet, after the setting was turned on."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    app.run("--show", "settings:window")
    app.press("SettingLinkPreviews")
    app.close(app.window(holding="NavGeneral"))
    phone.mark()
    clipboard.copy("https://example.com/?utm_source=test")
    title = phone.expect("title", named("title"), timeout=20)["title"]
    assert title == "Example Domain", title
    phone.mark()
    clipboard.copy("https://ivlis-studio.github.io/nearclip/")
    print("  page:", phone.expect("title", named("title"), timeout=20)["title"], flush=True)
    phone.expect("picture", named("link_picture"), timeout=20)
    app.history()
    run.shot("preview-of-page")
    app.search("domain")
    app.row("Example Domain")
    run.shot("title-of-page")


def codes(run):
    """A QR code in a picture is found on this PC, copied here only, and its link opened."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    run.receive(phone, "https://example.com/menu?table=7")
    app.gone()
    app.history()
    app.menu(app.row("example.com/menu"))
    app.choose("ShowQr")
    window = app.window(app.text("ShowQr"))
    time.sleep(1)
    path = Path(tempfile.mkdtemp(prefix="nearclip-code-"), "code.png")
    desktop.picture(window.rect).save(path)
    app.click(app.expect(name=app.text("Done"), kind="Button"))
    app.gone()
    phone.send(cmd="send_image", path=str(path), mime="image/png")
    wait("picture on the clipboard", lambda: "PNG" in clipboard.formats())
    app.gone()
    window = app.history()

    def entries():
        found = app.menu(app.row(app.text("Kind_Image")))
        if app.text("QrCopy") in found:
            return found
        app.close_menu()
    found = wait("QR code in the menu", entries, 20, step=1)
    run.shot("menu-qr")
    assert app.text("QrOpen", "example.com") in found, list(found)
    phone.mark()
    app.choose("QrCopy")
    wait("content on the clipboard", lambda: clipboard.text() == "https://example.com/menu?table=7")
    app.expect(name=app.text("QrCopied"))
    run.shot("qr-copied", window)
    nothing_sent(phone)
    app.menu(app.row(app.text("Kind_Image")))
    app.choose("ViewLarge")
    view = app.window(app.text("ViewLarge"))
    app.expect("QrOpenButton")
    time.sleep(0.7)
    run.shot("view-qr", view)
    check_buttons(view, "CopyTextButton", "QrCopyButton", "QrOpenButton", "CopyButton")


def has_keywords(*words):
    """The event of a peer that a clip has these keywords now."""
    return lambda e: e.get("ev") == "keywords" and e["words"] == list(words)


def keywords(run):
    """Keywords from the menu and with Ctrl+K, by keyboard. The search finds the item by them, also by first consonants, and the other devices get them."""
    app, phone, tablet = run.begin(), run.phone, run.tablet
    run.receive(phone, ACCOUNT)
    run.receive(phone, "Meeting point: the fountain")
    app.gone()
    window = app.history()

    def chip(word):
        return app.expect(name=app.text("KeywordsRemove", word), kind="Button")

    def without(word):
        wait(f"end of #{word}", lambda: not app.find(name=app.text("KeywordsRemove", word)))

    def closed():
        wait("end of the editor", lambda: not app.find(name=app.text("KeywordsInfo")))
        time.sleep(0.5)

    def results(*texts):
        """These items are found, in this order."""
        def names():
            return [e.name for e in desktop.elements(window) if e.kind == "ListItem" and not e.id]
        wait(f"results {texts}", lambda: len(names()) == len(texts) and all(name.startswith(text) for name, text in zip(names(), texts)))
    phone.mark()
    tablet.mark()
    app.menu(app.row(ACCOUNT))
    app.choose("KeywordsAdd")
    app.expect(name=app.text("KeywordsInfo"))
    time.sleep(0.5)
    run.shot("keywords-empty", window)
    desktop.type_text("account")
    keys("enter")
    chip("account")
    # A comma ends one as well, and Backspace in the empty field takes the last one away.
    desktop.type_text("bank,")
    chip("bank")
    keys("back")
    without("bank")
    desktop.type_text("#계좌")
    keys("enter")
    chip("계좌")
    # What is still in the field counts too.
    desktop.type_text("rent, savings")
    run.shot("keywords", window)
    check_buttons(window, "PrimaryButton")
    app.click("PrimaryButton")
    closed()
    words = "account", "계좌", "rent", "savings"
    for peer in (phone, tablet):
        peer.expect(f"keywords on {peer.name}", has_keywords(*words))
    park()
    row = app.row(ACCOUNT)
    assert row.name.endswith(", #account, #계좌, #rent, #savings"), row.name
    assert row.rect[1] > app.row("Meeting point").rect[1], "the pinned item does not stand at its time"
    app.expect(name="#account", kind="Text")
    run.shot("keywords-row", window)

    for text, name in (("accou", "word"), ("ㄱㅈ", "consonants"), ("계조", "syllable"), ("rent 110", "both")):
        app.search(text)
        results(ACCOUNT)
        run.shot(f"keywords-search-{name}", window)
    # An item with that keyword comes before one that only has the word in its text.
    run.receive(phone, "Rent for January")
    app.search("rent")
    results(ACCOUNT, "Rent for January")
    keys("down", "up", "ctrl+k")
    chip("savings")
    for word in ("one", "two", "three", "four"):
        desktop.type_text(word)
        keys("enter")
    app.expect(name=app.text("KeywordsFull", 8))
    run.shot("keywords-full", window)
    keys("back")
    without("four")
    phone.mark()
    keys("back", "back", "enter")
    closed()
    phone.expect("five keywords", has_keywords(*words, "one"))
    assert app.searched() == "rent", "the search has changed"
    app.menu(app.row(ACCOUNT))
    assert app.text("KeywordsEdit") in app.more()
    app.close_menu()
    # What was typed also counts after Esc, and when the shortcut closes the history.
    keys("ctrl+k")
    chip("one")
    desktop.type_text("escape")
    keys("esc")
    closed()
    phone.expect("another one after Esc", has_keywords(*words, "one", "escape"))
    assert window.visible, "Esc in the editor closed the history"
    keys("ctrl+k")
    chip("escape")
    desktop.type_text("last")
    keys("win+alt+v")
    app.gone()
    phone.expect("another one after closing", has_keywords(*words, "one", "escape", "last"))

    app.history()
    app.row(ACCOUNT)
    # It is the third one, at its time.
    keys("down", "down", "space")
    view = app.window(app.text("ViewLarge"))
    for word in (*words, "one", "escape", "last"):
        app.expect(name="#" + word, kind="Text")
    time.sleep(0.5)
    run.shot("keywords-large", view)
    keys("esc")
    wait("end of the large view", lambda: not view.visible)
    # Another copy of the item shows them too, and a device changes them for all copies.
    run.copy(ACCOUNT)
    assert "#account" in app.row(ACCOUNT).name
    phone.send(cmd="keywords", ids=[clip["id"] for clip in history_ids(phone) if clip.get("text") == ACCOUNT], words=["from the phone"])
    wait("keyword of the phone", lambda: app.row(ACCOUNT).name.endswith(", #from the phone"))


def previews(run):
    """A page with a logo and one with a wide picture, as another device read them: in the rows and in the large view."""
    app, phone = run.begin(), run.phone
    pages = (("https://example.org/shop", "A small garden shop", preview_of((180, 180), "white", "#2a9d8f", "white")),
             ("https://example.com/tomatoes", "How to grow tomatoes on a balcony", preview_of((640, 336), "#264653", "#2a9d8f", "#e9c46a", "#f4a261", "#e76f51")))
    for link, title, picture in pages:
        run.receive(phone, link)
        id = next(clip["id"] for clip in history_ids(phone) if clip.get("text") == link)
        phone.send(cmd="title", id=id, title=title)
        phone.send(cmd="link_picture", id=id, data=picture)
    app.gone()
    window = app.history()
    for _, title, _ in pages:
        app.row(title)

    def pictures():
        found = [e for e in desktop.elements(window) if e.id == "Thumb" and any(e.size)]
        return found if len(found) == 2 else None
    wide, logo = wait("two pictures", pictures)
    run.shot("preview-rows", window)
    assert wide.size[0] > 1.5 * wide.size[1] and abs(logo.size[0] - logo.size[1]) <= 1, (wide, logo)
    keys("space")
    view = app.window(app.text("ViewLarge"))
    picture = app.expect("LinkPicture")
    time.sleep(0.5)
    run.shot("preview-large", view)
    assert picture.rect[3] <= app.expect("PageTitle").rect[1] and picture.size[0] > 400, picture
    assert app.expect("TextView").size[1] > 60, "there is no room for the address"
    keys("down")
    app.expect("PageTitle", pages[0][1])
    time.sleep(0.5)
    run.shot("preview-large-logo", view)
    assert app.expect("LinkPicture").size[0] < 100


def choosing(run):
    """Copying or pasting: as a rule and with Alt the other one, by key, number, click and menu, from the shortcut, the icon and the large view."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    for text in ("Apple", "Banana", "Cherry"):
        run.receive(phone, text)
    app.gone()
    with desktop.Notepad() as notepad:
        def written(text):
            wait(f"'{text}' in Notepad", lambda: notepad.text() == text)
            app.gone()
            assert notepad.in_front, desktop.in_front()
            keys("ctrl+a", "delete")

        def only_copied(text, name):
            """The keys are for Notepad again while the item still says that it is copied."""
            window = app.windows()[0]
            wait("Notepad in front", lambda: notepad.in_front, 0.4, step=0.005)
            assert window.visible, "the history closed too soon"
            picture = desktop.picture(window.rect)
            keys("ctrl+v")
            picture.save(run.shots / f"{name}.png")
            written(text)
        app.shortcut()
        app.search("ban")
        keys("enter", pause=0)
        only_copied("Banana", "choose-copied")
        app.shortcut()
        app.search("app")
        keys("alt+enter")
        written("Apple")
        # Letting go of Alt has opened no menu there.
        desktop.type_text("typed")
        written("typed")
        app.shortcut()
        keys("ctrl+alt+1")
        written("Cherry")
        app.shortcut()
        app.click(app.row("Banana"), holding="alt")
        park()
        written("Banana")
        app.shortcut()
        assert list(app.menu(app.row("Apple")))[:2] == [app.text("Copy"), app.text("ChoosePaste")]
        run.shot("choose-menu")
        app.choose("ChoosePaste")
        written("Apple")
        # After a click on the icon the taskbar is in front. The text goes to Notepad all the same.
        desktop.click(*tray_icon(run))
        app.window(holding="Search")
        time.sleep(0.4)
        app.search("che")
        keys("alt+enter")
        written("Cherry")
        # A list for pasting in order takes what is chosen, either way.
        app.run("--show", "queue")
        for text, key in (("ban", "enter"), ("app", "alt+enter")):
            app.shortcut()
            app.search(text)
            keys(key)
            wait("end of the history", lambda: not app.find("Search"))
        app.listed("> Banana", "Apple")
        app.click("EndButton")
        app.gone()

        app.run("--show", "settings:window")
        app.expect(name=app.text("ChooseOncePaste", "Alt+Enter"))
        time.sleep(0.5)
        run.shot("choose-settings")
        app.click("ChoosePaste")
        app.expect(name=app.text("ChooseOnceCopy", "Alt+Enter"))
        assert app.expect("ChoosePaste").pattern("SelectionItem").CurrentIsSelected
        park()
        run.shot("choose-settings-paste")
        app.close(app.window(holding="NavWindow"))
        notepad.focus()
        app.shortcut()
        app.search("app")
        keys("enter")
        written("Apple")
        app.shortcut()
        app.search("ban")
        keys("alt+enter", pause=0)
        only_copied("Banana", "choose-copied-alt")
        app.shortcut()
        assert list(app.menu(app.row("Cherry")))[:2] == [app.text("ChoosePaste"), app.text("Copy")]
        app.choose("ViewLarge")
        view = app.window(app.text("ViewLarge"))
        time.sleep(0.5)
        run.shot("choose-large", view)
        keys("enter")
        written("Cherry")
    assert clipboard.text() == "Cherry"


def clicking(run):
    """A click on an item chooses it, however the hand does it: with Alt, with a pointer that moves a little, twice, and as soon as there is something to click. While items are being selected it selects. In
    the popup, and along the bottom with cards of both sizes."""
    clipboard = run.clipboard
    for look, small in (("popup", False), ("bar", False), ("bar", True)):
        app = run.begin(showToasts=False, look=look, smallCards=small)
        for text in ("Fifth", "Fourth", "Third", "Second", "First"):
            run.receive(run.phone, text)
        with desktop.Notepad() as notepad:
            def place(text):
                """Opens the history. The middle of this item."""
                app.shortcut()
                return app.row(text).center

            def copied(text):
                """The program in front has the keys again, and nothing else."""
                wait(f"'{text}' on the clipboard", lambda: clipboard.text() == text)
                app.gone()
                wait("Notepad in front", lambda: notepad.in_front)
                assert not notepad.text(), notepad.text()
            desktop.click(*place("Second"))
            copied("Second")
            desktop.click(*place("Third"), holding="alt")
            wait("'Third' in Notepad", lambda: notepad.text() == "Third")
            app.gone()
            keys("ctrl+a", "delete")
            desktop.click(*place("Fourth"), slip=(3, 2))
            copied("Fourth")
            # The second one of a double click comes while the item still says that it is copied.
            x, y = place("Fifth")
            for _ in range(2):
                desktop.click(x, y)
            copied("Fifth")
            if look == "popup":
                # Who knows where the item is does not wait.
                x, y = place("Second")
                keys("esc")
                app.gone()
                keys("win+alt+v", pause=0)
                wait("the items", app.items, step=0.01)
                desktop.click(x, y)
                copied("Second")
            before = clipboard.text()
            desktop.click(*place("Third"), holding="ctrl")
            for text, count in (("Fourth", 2), ("✓ 1, Third", 1)):
                app.click(app.row(text))
                app.expect("PickCount", app.text("SelectedCount", count))
            keys("esc", "esc")
            copied(before)


def touching(run):
    """A finger chooses an item as well, where Windows takes such input. In both looks."""
    for look in ("popup", "bar"):
        app = run.begin(showToasts=False, look=look)
        for text in ("Second", "First"):
            run.receive(run.phone, text)
        app.history()
        if not desktop.tap(*app.row("Second").center):
            print("  there is no touch input here", flush=True)
            return
        wait("'Second' on the clipboard", lambda: run.clipboard.text() == "Second")
        app.gone()


def holding(run):
    """The other keys of the shortcut stay down, and each V goes to the next item (DESIGN.md §12.5). Letting go copies or pastes it, and the program in front goes on with the keys: neither a menu of it nor the
    Start menu has opened. Esc and a click end that, and somebody who has only opened the history goes on in it. In both looks."""
    app, clipboard, written = run.app, run.clipboard, ""

    def begin(**settings):
        """Five items, the last one first, and a program to go on in."""
        nonlocal written
        written = ""
        run.begin(showToasts=False, **settings)
        for text in ("Fifth", "Fourth", "Third", "Second", "First"):
            run.receive(run.phone, text)
        return desktop.Notepad()

    def goes_on(text="", stays=False):
        """The program has this text now, and what is typed next. An open menu would take that."""
        nonlocal written
        if not stays:
            wait("end of the history", lambda: not app.find("Search"))
        written += text
        wait(f"'{written}' in Notepad", lambda: notepad.text() == written)
        wait("Notepad in front", lambda: notepad.in_front)
        desktop.type_text(".")
        written += "."
        wait(f"'{written}' in Notepad", lambda: notepad.text() == written)

    def took(text):
        if not pastes:
            wait(f"'{text}' on the clipboard", lambda: clipboard.text() == text)
        goes_on(text if pastes else "")

    def selected(text):
        wait(f"'{text}' to be selected", lambda: app.is_selected(text))
    for look, pastes in (("popup", False), ("popup", True), ("bar", False), ("bar", True)):
        with begin(look=look, pasteAfterChoosing=pastes) as notepad:
            name, says = f"held-{look}" + "-pastes" * pastes, app.text("HoldPaste" if pastes else "HoldCopy")
            # As quick as somebody who does it all day.
            for chord, text in (("win+alt+v+v", "Second"), ("win+alt+v+v+v", "Third")):
                keys(chord, pause=0.05)
                took(text)
            # Slowly. A key that stays down counts once, and Shift goes back.
            with desktop.holding("win", "alt"):
                keys("v")
                window = app.window(holding="Search")
                selected("First")
                assert not app.find(name=says), "it says that letting go chooses something"
                area = app.expect("List").rect
                desktop.keep_down("v")
                selected("Second")
                keys("v", "v", "v", pause=0.3)
                selected("Fifth")
                app.expect(name=says, kind="Text")
                assert app.expect("List").rect == area, "the list has another height with the last line"
                run.shot(name, window)
                desktop.picture().save(run.shots / f"{name}-screen.png")
                keys("shift+v", pause=0.3)
                selected("Fourth")
            took("Fourth")
            before = clipboard.text()
            with desktop.holding("win", "alt"):
                keys("v", "v", pause=0.3)
                app.expect(name=says, kind="Text")
                keys("esc")
                wait("end of the history", lambda: not app.find("Search"))
            goes_on()
            # Who has only opened the history goes on in it. The same keys close it.
            keys("win+alt+v")
            app.window(holding="Search")
            time.sleep(0.8)
            desktop.type_text("thi")
            wait("the search", lambda: app.searched() == "thi")
            keys("win+alt+v")
            goes_on()
            # A click ends it. On an item it chooses that as always: Alt belongs to the shortcut.
            with desktop.holding("win", "alt"):
                keys("v", "v", pause=0.3)
                app.expect(name=says, kind="Text")
                app.click("TextBox")
                wait("end of that", lambda: not app.find(name=says))
            time.sleep(0.5)
            assert app.find("Search"), "letting go has chosen something after a click"
            keys("esc")
            goes_on()
            assert clipboard.text() == before, "something was chosen"
            with desktop.holding("win", "alt"):
                keys("v", pause=0.3)
                app.window(holding="Search")
                app.click(app.row("Fifth"))
            took("Fifth")
            # One of the two comes up later. The program must not get the text together with it.
            with desktop.holding("alt"):
                with desktop.holding("win"):
                    keys("v", "v", pause=0.2)
                time.sleep(0.3)
            took("Second")
            # With an arrow these keys can belong to Windows. Whatever it does with them, the history stays in its place.
            with desktop.holding("win", "alt"):
                keys("v", pause=0.3)
                window = app.window(holding="Search")
                selected("First")
                place = window.rect
                keys("right" if look == "bar" else "down", pause=0.5)
                print(f"  {look}: Win+Alt and an arrow key lead to", [text for text in ("First", "Second") if app.is_selected(text)], flush=True)
                assert window.visible and window.rect == place, f"it went to {window}"
                keys("esc")
            goes_on()
            if look == "bar" or not pastes:
                continue
            # What is chosen for a list for pasting in order is only copied, whatever the settings say.
            app.run("--show", "queue")
            app.card()
            with desktop.holding("win", "alt"):
                keys("v", "v", pause=0.3)
                app.expect(name=app.text("HoldCopy"), kind="Text")
            app.listed("> Second")
            app.click("EndButton")
            goes_on()
            # A window that stays open gets the keys first, and gives them back.
            window = app.history()
            app.click("KeepOpenButton")
            notepad.focus()
            keys("win+alt+v+v", pause=0.3)
            goes_on("Second", stays=True)
            assert window.visible, "choosing something has closed the window"
            keys("win+alt+v")
            wait("the keys", lambda: desktop.in_front().handle == window.handle)
            keys("win+alt+v")
            goes_on()
    # With other shortcuts the arrow keys go from item to item as well, and Enter does what letting go does: neither Alt nor Shift means anything more.
    pastes = False
    for modifiers, key, held, letter in ((6, 0x56, ("ctrl", "shift"), "v"), (1, 0x51, ("alt",), "q")):
        with begin(hotKeyModifiers=modifiers, hotKeyKey=key) as notepad:
            with desktop.holding(*held):
                keys(letter, pause=0.3)
                app.window(holding="Search")
                keys(letter, "down", "right", "up", pause=0.3)
                selected("Third")
                desktop.keep_down("left")
                selected("Second")
            took("Second")
            with desktop.holding(*held):
                keys(letter, letter, letter, "enter", pause=0.3)
            took("Third")
    # There is nothing to choose in an empty history, and in a locked one. They stay open.
    run.begin()
    with desktop.holding("win", "alt"):
        keys("v", "v", pause=0.3)
    time.sleep(0.5)
    assert app.find("EmptyTitle") and not app.find(name=app.text("HoldCopy")), "letting go did something in an empty history"
    keys("win+alt+v")
    app.gone()
    if "Debug" not in Path(app.exe).parts:
        return
    run.copy(BEFORE)
    app.run("--debug-lock")
    with desktop.holding("win", "alt"):
        keys("v", "v", pause=0.3)
    time.sleep(0.5)
    assert app.find("UnlockButton") and clipboard.text() == BEFORE, "letting go did something in a locked history"
    keys("win+alt+v")
    app.gone()


def searching(run):
    """Text in an image is found, also what this PC has read by itself."""
    app, phone = run.begin(), run.phone
    phone.mark()
    phone.send(cmd="send_image", path=picture_of(("Boarding pass", "Seoul ICN to Berlin BER", "Seat 27A, Gate 12")), mime="image/png")
    seen = phone.expect("text read on this PC", named("image_text"), timeout=40)
    print("  read:", seen["text"].splitlines(), flush=True)
    app.history()
    desktop.type_text("berlin")
    app.row(app.text("FoundInImage", "Seoul"))
    run.shot("search-image")


def rules(run):
    """What a device gets: this PC with its kinds and hours, and the phone without links."""
    app, phone, tablet, clipboard = run.begin(), run.phone, run.tablet, run.clipboard
    app.run("--show", "settings:devices")
    app.press("SyncSettings_Title")
    app.expect("PrimaryButton")
    time.sleep(0.5)
    run.shot("rules-this")
    app.press("RulesImages")
    app.press("RulesTimes")
    app.expect(name=app.text("RulesTimes"))
    time.sleep(0.5)
    run.shot("rules-hours")
    phone.mark()
    app.click("PrimaryButton")
    print("  rule:", phone.expect("rule for this PC", named("rules")), flush=True)
    app.starting(app.text("RulesText") + ", " + app.text("RulesLinks"))
    run.shot("rules-card")
    phone.mark()
    phone.send(cmd="rule", device=run.id)
    app.expect(name=app.text("RulesInfo"))

    more = wait("menu of the phone", lambda: app.find(name=app.text("More") + " Pixel 9", kind="Button", anywhere=True))
    more.pattern("ScrollItem").ScrollIntoView()
    time.sleep(0.4)
    app.click(app.expect(name=more.name, kind="Button"))
    app.choose("SyncSettings_Title")
    app.expect(name=app.text("RulesTitle", "Pixel 9"))
    time.sleep(0.5)
    run.shot("rules-phone")
    app.press("RulesLinks")
    phone.mark()
    app.click("PrimaryButton")
    phone.expect("rule for the phone", named("rules"))
    app.close(app.window(holding="NavGeneral"))
    phone.mark()
    tablet.mark()
    clipboard.copy("https://example.com/not-for-the-phone")
    tablet.expect("link", is_clip(text="https://example.com/not-for-the-phone"))
    nothing_sent(phone)
    run.copy("Text still goes there")


def receiving(run):
    """Files from another device go straight to the folder of the user, under a free name."""
    folder = Path(tempfile.mkdtemp(prefix="nearclip-received-"))
    file = Path(tempfile.mkdtemp(prefix="nearclip-file-"), "Report.pdf")
    file.write_bytes(b"%PDF-1.7 " + os.urandom(50_000))
    app = run.begin(filesFolder=str(folder))
    for name in ("Report.pdf", "Report (2).pdf"):
        run.phone.send(cmd="send_file", path=str(file), peer=run.id)
        wait(name, lambda: (folder / name).exists() and (folder / name).read_bytes() == file.read_bytes(), 20)
    app.run("--show", "transfers")
    app.expect(name=app.text("FileSavedTo", folder.name))
    time.sleep(0.5)
    run.shot("files-saved")


def backups(run):
    """A backup is written with a password through the dialog of Windows, opened as a file, and restored."""
    app = run.begin()
    run.copy("Something for the backup")
    app.run("--show", "settings:keeping")
    app.press("BackupCreate")
    first, again = (app.expect(name=app.text(key), kind="Edit") for key in ("BackupPassword", "BackupRepeat"))
    time.sleep(0.5)
    run.shot("backup")
    assert not app.expect("PrimaryButton").enabled, "a backup without a password"
    app.click(first)
    desktop.type_text("correct horse")
    app.click(again)
    desktop.type_text("correct house")
    app.expect(name=app.text("BackupMismatch"))
    run.shot("backup-mismatch")
    keys("ctrl+a")
    desktop.type_text("correct horse")
    wait("Save", lambda: app.expect("PrimaryButton").enabled)
    app.click("PrimaryButton")
    wait("dialog of Windows", lambda: any(x.kind == "#32770" for x in desktop.windows()))
    time.sleep(1.5)
    path = Path(tempfile.mkdtemp(prefix="nearclip-backup-"), "Test.nearclip")
    desktop.picture().save(run.shots / "backup-save.png")
    desktop.type_text(str(path))
    keys("enter")
    app.starting(app.text("BackupDone", ""))
    run.shot("backup-done")
    assert path.stat().st_size > 100 and b"Something for" not in path.read_bytes()
    app.click("CloseButton")
    app.close(app.window(holding="NavGeneral"))

    app.run(str(path))
    app.expect(name=app.text("RestoreOpen"))
    time.sleep(0.5)
    app.click(app.expect(name=app.text("BackupPassword"), kind="Edit"))
    desktop.type_text("wrong password")
    keys("enter")
    app.expect(name=app.text("RestoreWrongPassword"), timeout=30)
    run.shot("restore-wrong")
    keys("ctrl+a")
    desktop.type_text("correct horse")
    keys("enter")
    app.expect(name=app.text("RestoreInfo"), timeout=30)
    wait("focus on Restore", lambda: app.expect("PrimaryButton").focused)
    run.shot("restore")
    keys("enter")
    done = app.starting(app.text("RestoreDone", 0, ""))
    print("  restored:", done.name, flush=True)
    run.shot("restore-done")
    app.click("CloseButton")
    broken = path.with_name("Broken.nearclip")
    broken.write_text("This is no backup", "utf-8")
    app.run(str(broken))
    app.expect(name=app.text("RestoreNotBackup"))
    run.shot("restore-broken")
    app.click("CloseButton")


def sharing(run):
    """The window for what the share sheet of Windows hands over. The sheet itself is only there in the Microsoft Store edition."""
    app, phone, tablet = run.begin(), run.phone, run.tablet
    id = uuid.uuid4().hex
    folder = Path(tempfile.gettempdir(), "Nearclip", "Share", id)
    folder.mkdir(parents=True)
    (folder / "share.json").write_text(json.dumps({"text": "https://example.com/shared"}), "utf-8")
    app.run("--share", id)
    app.expect(name=app.text("ShareTo"))
    time.sleep(0.7)
    run.shot("share")
    app.click(app.starting("Pixel 9", "CheckBox"))
    run.shot("share-one")
    phone.mark()
    tablet.mark()
    app.press("ShareSend")
    phone.expect("shared link", is_clip(text="https://example.com/shared"))
    app.expect(name=app.text("ShareSent"))
    run.shot("share-sent")
    app.gone()
    wait("end of what was shared", lambda: not folder.exists())
    nothing_sent(tablet)


def capturing(run):
    """Hidden in screen sharing: gone from a screenshot, menus and dialogs too, and back when it is off."""
    app, phone = run.begin(), run.phone
    phone.send(cmd="send_text", text=DINNER)
    app.expect("TitleText")
    app.gone()
    empty = desktop.picture()

    def same(rect):
        return ImageChops.difference(desktop.picture(rect), empty.crop(rect)).getbbox() is None

    app.run("--show", "settings:privacy")
    window = app.window(holding="NavGeneral")
    switch = app.expect(name=app.text("SettingHideCapture"), kind="Button")
    assert not same(window.rect)
    app.click(switch)
    wait("empty screenshot", lambda: same(window.rect))
    desktop.picture().save(run.shots / "hidden.png")
    assert app.find("NavGeneral"), "the window closed"
    app.close(window)
    history = app.history()
    app.menu(app.row(DINNER[:20]))
    rects = [x.rect for x in app.windows()]
    assert len(rects) > 1 and all(same(rect) for rect in rects), "the history or its menu shows in a screenshot"
    app.close_menu()
    keys("esc")
    app.gone()
    app.run("--show", "prompt:Pixel 9")
    prompt = app.window(" — Nearclip")
    assert same(prompt.rect), "the prompt shows in a screenshot"
    app.click("DeclineButton")
    app.gone()
    app.run("--show", "settings:privacy")
    window = app.window(holding="NavGeneral")
    assert same(window.rect), "a new window shows in a screenshot"
    app.click(app.expect(name=app.text("SettingHideCapture"), kind="Button"))
    wait("the window in a screenshot", lambda: not same(window.rect))
    run.shot("shown-again", window)


def locked(run):
    """With App lock on, nothing of the history shows (Debug builds only)."""
    if "Debug" not in Path(run.app.exe).parts:
        print("  without Windows Hello only Debug builds can be locked", flush=True)
        return
    app, phone = run.begin(), run.phone
    phone.send(cmd="snippet", text="Regards for other eyes")
    snippet = phone.expect("snippet", named("snippet"))["id"]
    time.sleep(1)
    app.stop()
    app.settings(theme="light", itemShortcuts={snippet: {"keys": {"modifiers": 3, "key": ord("M")}}})
    phone.mark()
    app.start()
    phone.expect("the app again", named("peer_up", id=run.id), timeout=30)
    app.run("--debug-lock")
    app.run("--show", "flyout")
    app.expect("UnlockButton")
    run.shot("locked-history")
    keys("esc")
    app.gone()
    # The rules say what is in the folders, and the shortcuts what is pinned.
    phone.send(cmd="autofolder", rule={"id": str(uuid.uuid4()), "folder": "Other eyes", "words": ["github.com"]})
    time.sleep(1)
    for page in ("keeping", "keys"):
        app.run("--show", f"settings:{page}")
        app.scroll_to(name=app.text("Unlock"), kind="Button")
        run.shot(f"locked-{page}")
        assert not any("ther eyes" in e.name for e in app.elements())
    app.close(app.window(holding="NavGeneral"))
    phone.send(cmd="send_text", text="Nothing for other eyes")
    app.expect(name=app.text("Toast_NewItemFrom", "Pixel 9"))
    run.shot("locked-toast", app.window(holding="TitleText"), margin=12)
    assert not any("other eyes" in e.name for e in app.elements())
    app.gone()
    app.run("--show", "queue")
    for text in ("Not for other eyes", "Nor this for other eyes"):
        run.copy(text)
    app.listed("> ••••••••", "••••••••")
    run.shot("locked-queue", app.card(), margin=12)
    app.click("CloseButton")
    app.gone()
    for size, small in ("large", False), ("small", True):
        app = run.begin(look="bar", smallCards=small)
        app.run("--debug-lock")
        app.run("--show", "flyout")
        app.expect("UnlockButton")
        time.sleep(0.5)
        run.shot(f"locked-bottom-{size}")
        keys("esc")
        app.gone()


def along_the_bottom(run):
    """The history along the bottom of the screen, over a program that fills the rest: chosen in the settings, worked with keys and the mouse, and made smaller at
    its edge."""
    app, phone = run.begin(), run.phone
    app.run("--show", "settings:window")
    window = app.window(holding="NavWindow")
    assert not app.expect("CardSize").enabled, "the popup has no cards"
    app.click("LookBar")
    wait("card size", lambda: app.expect("CardSize").enabled)
    park()
    run.shot("bottom-settings", window)
    app.click("LookTry")
    row = app.window(holding="Search")
    left, top, right, bottom = desktop.work_area()

    def is_up():
        return row.visible and row.rect[0] == left and row.rect[2] == right and row.rect[3] == bottom
    wait("the row at the lower edge", is_up)
    keys("esc")
    wait("end of the row", lambda: not row.visible)
    assert json.loads((app.data / "settings.json").read_text("utf-8"))["look"] == "bar"

    app = run.begin(look="bar")
    keep_in_folder(phone, "Work", "Kind regards")
    # The name of an app that is too long for a card is shortened, and the time stays.
    run.receive(phone, "Third", app="Program for Writing Long Letters")
    for text in ("Second", "First"):
        run.receive(phone, text)
    app.gone()
    with desktop.Paper() as paper:
        def written(text):
            wait(f"'{text}' in the program", lambda: paper.text() == text)

        def gone():
            wait("end of the row", lambda: not app.find("Search"))
            assert paper.in_front, desktop.in_front()

        def open_row():
            nonlocal row
            row = app.shortcut()
            wait("the row", is_up)
            app.row("First")

        def screen(name):
            time.sleep(0.4)
            desktop.picture().save(run.shots / f"{name}.png")
        open_row()
        park()
        run.shot("bottom", row)
        screen("bottom-screen")
        # The program in front has the keys while the card still says what was copied.
        keys("ctrl+2", "ctrl+v", pause=0.02)
        written("Second")
        gone()
        open_row()
        keys("right", "right", "alt+enter")
        written("SecondThird")
        gone()
        desktop.type_text("!")
        written("SecondThird!")
        # Everything above the row belongs to the program, and a click there closes the row.
        open_row()
        desktop.click((left + right) // 2, row.rect[1] - 12)
        gone()
        keys("ctrl+a", "delete")

        # Onto a folder, which pins the card there.
        open_row()
        phone.mark()
        desktop.drag(app.row("Second").center, app.expect("Folder").center, lambda: screen("bottom-dragging"))
        phone.expect("the folder of the card", named("folder", name="Work"))
        app.expect("NoticeText", app.text("FolderPinned", "Work"))
        run.shot("bottom-pinned", row)
        # With Esc over the folder the card goes back, and nothing else happens.
        phone.mark()
        folder = app.expect("Folder").center
        desktop.drag(app.row("First").center, folder, lambda: keys("esc"))
        assert is_up(), "Esc while a card was dragged closed the row"
        # Out of the row and let go on something that does not take it, where the folder was before: the row comes back with the keys.
        above = (left + right) // 2, row.rect[1] - 200

        def refuse():
            paper.put_button(*folder)
            screen("bottom-aside")
            desktop.move(folder[0] + 2, folder[1])
            time.sleep(0.2)
        desktop.drag(app.row("First").center, folder, refuse, by=[above])
        paper.put_button(right - 190, top + 90)
        wait("the row again", is_up)
        nothing_sent(phone, what="folder")
        desktop.type_text("sec")
        wait("the search", lambda: app.searched() == "sec")
        app.row("Second")
        keys("ctrl+a", "delete")
        # Into the text that is below the row.
        desktop.drag(app.row("First").center, ((left + right) // 2 - 200, bottom - 60), by=[above])
        written("First")
        gone()

        # The filters and folders with the keys, and what opens in the row and over it. What is typed right away is for that.
        open_row()
        keys("ctrl+pagedown")
        wait("the filter for texts", lambda: app.is_chosen("FilterText"))
        keys(*["ctrl+pagedown"] * 4)
        wait("the folder", lambda: app.is_chosen("Folder"))
        keys("right")
        wait("the older one of its two items", lambda: app.is_selected("Kind regards"))
        run.shot("bottom-folder", row)
        keys("ctrl+k", pause=0)
        desktop.type_text("greeting")
        keys("enter")
        app.expect(name=app.text("KeywordsRemove", "greeting"), kind="Button")
        app.expect(name=app.text("KeywordsInfo"), kind="Text")
        run.shot("bottom-keywords", row)
        keys("esc")
        wait("end of the editor", lambda: not app.find("KeywordsDone"))
        desktop.type_text("greet")
        wait("the search", lambda: app.searched() == "greet")
        app.row("Kind regards")
        keys("ctrl+a", "delete", "ctrl+pageup")
        wait("the pinned items", lambda: app.is_chosen("FilterPinned"))
        check_buttons(row, "SnippetButton")
        app.click("SnippetButton")
        dialog = app.window(holding="PrimaryButton")
        desktop.type_text("Best wishes")
        screen("bottom-snippet")
        check_buttons(dialog, "PrimaryButton", "CloseButton")
        assert dialog.rect[3] <= bottom, dialog
        app.click("PrimaryButton")
        app.row("Best wishes")
        keys("space")
        view = app.window(app.text("ViewLarge"))
        screen("bottom-large")
        assert view.rect[3] < row.rect[1], f"the large view covers the row: {view}"
        shown = app.expect("TextView").pattern("Value").CurrentValue
        keys("right")
        wait("the next item in it", lambda: app.expect("TextView").pattern("Value").CurrentValue not in (shown, ""))
        keys("esc")
        wait("end of the large view", lambda: not view.visible)
        assert row.visible, "the row closed with the large view"

        # More folders than there is room for. The wheel moves them, what the keys choose comes into view, and the button for a new snippet stays, as its sign.
        for city in ("Amsterdam", "Barcelona", "Copenhagen", "Dublin", "Edinburgh", "Florence", "Gothenburg", "Hamburg"):
            keep_in_folder(phone, f"Project {city}", f"Notes on {city}")
        wait("all folders", lambda: len(app.folders()) == 9)
        last = app.folders()[-1]
        assert last.offscreen, f"there is room for {last}"
        desktop.scroll(*app.expect("FilterText").center, -30)
        time.sleep(0.5)
        app.click(app.expect("Folder", last.name))
        app.row("Kind regards")
        run.shot("bottom-folders", row)
        # Another click ends it. The keys get to it again, and back.
        app.click(app.expect("Folder", last.name))
        wait("the pinned items", lambda: app.is_chosen("FilterPinned"))
        keys(*["ctrl+pagedown"] * 9)
        wait("the last folder", lambda: app.is_chosen("Folder", last.name))
        keys(*["ctrl+pageup"] * 9)
        wait("the pinned items", lambda: app.is_chosen("FilterPinned"))
        sign = app.expect("SnippetButton")
        assert sign.size[0] < 40 and desktop.inside(sign.rect, row.rect), sign
        run.shot("bottom-folders-pinned", row)
        keys(*["ctrl+pageup"] * 4)
        wait("all items", lambda: app.is_chosen("FilterAll"))

        # The wheel over the cards, the edge, and the button for their size.
        def shows(text):
            return any(e.kind == "ListItem" and e.name.startswith(text) and not e.offscreen for e in app.elements())
        newest = app.row("Notes on Hamburg").center
        desktop.scroll(*newest, -30)
        wait("the end of the row", lambda: not shows("Notes on Hamburg"))
        desktop.scroll(*newest, 30)
        wait("its beginning", lambda: shows("Notes on Hamburg"))
        tall, middle = app.row("First").size[1], (left + right) // 2
        desktop.drag((middle, row.rect[1] + 6), (middle, row.rect[1] - 54))
        wait("higher cards", lambda: app.row("First").size[1] > tall + 40)
        desktop.drag((middle, row.rect[1] + 6), (middle, bottom - 120))
        wait("cards of one line", lambda: app.row("First").size[1] < 100)
        park()
        run.shot("bottom-small", row)
        # On the way there the edge went through every height. Large cards come back at the one from before.
        app.click("CardSizeButton")
        wait("large cards", lambda: app.row("First").size[1] > tall + 40)
        app.click("FilterPinned")
        wait("the pinned items", lambda: app.is_chosen("FilterPinned"))
        keys("esc")
        gone()

        # Over a program that has all of the screen, a video for example, the row is at the very bottom: the taskbar is behind that program. It stays there. The filter of the last visit is off.
        paper.fill_screen()
        row = app.shortcut()
        wait("the row over the program", lambda: row.visible and row.rect[1] > 0 and (row.rect[0], *row.rect[2:]) == (desktop.screen()[0], *desktop.screen()[2:]))
        app.row("First")
        assert app.is_chosen("FilterAll"), "the filter of the last visit is still on"
        park()
        screen("bottom-full-screen")
        keys("esc")
        gone()
        assert paper.window.rect == desktop.screen(), paper.window


def meaning(run):
    """A word in the search can stand for a kind or for a day (DESIGN.md §11.5). The kinds are in the menu with the filters as well."""
    app, phone, number = run.begin(), run.phone, "010-9876-5432"
    for text in ("Nothing special", number):
        run.receive(phone, text)
    app.gone()
    window = app.history()

    def shown(*texts):
        wait(f"items {texts}", lambda: len(names := app.items()) == len(texts) and all(name.startswith(text) for name, text in zip(names, texts)))
    both = number, "Nothing special"
    shown(*both)
    for query, texts in (("phone number", [number]), ("today", both), ("phone number today", [number])):
        app.search(query)
        shown(*texts)
    park()
    run.shot("meaning-search", window)
    app.search("phone number yesterday")
    app.expect(name=app.text("Empty_NoMatches"))
    keys("ctrl+a", "delete")
    shown(*both)
    app.click("FilterButton")
    app.expect(name=app.text("FilterKind"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("meaning-menu")
    app.choose("FilterKind")
    app.expect(name=app.text("KindColor"), kind="MenuItem")
    run.shot("meaning-kinds")
    app.choose("KindPhone")
    shown(number)
    app.click("FilterButton")
    app.choose("FilterDate")
    app.choose("Section_Today")
    chips = [app.expect(name=app.text("FilterRemove", app.text(key)), kind="Button") for key in ("KindPhone", "Section_Today")]
    shown(number)
    park()
    run.shot("meaning-filters", window)
    app.click(chips[0])
    shown(*both)


def around(run):
    """What was copied around an item that was found (DESIGN.md §11.7): the whole history with it in the middle, and the way back to the search. In both looks."""
    app, phone = run.begin(), run.phone
    for n in range(1, 25):
        run.receive(phone, f"Stop {n} of the tour")
    app.gone()

    def alone():
        return [name.startswith("Stop 12 of") for name in app.items()] == [True]

    def in_the_middle(across):
        # The list goes on making rows for a moment, and it has to stay where it is meanwhile.
        time.sleep(1.2)
        row = next((e for e in app.elements() if e.kind == "ListItem" and e.name.startswith("Stop 12 of")), None)
        area = app.expect("List")
        assert row and abs(row.center[across] - area.center[across]) < 12, f"it is not in the middle: {row} of {area}"
        assert row.pattern("SelectionItem").CurrentIsSelected, "it is not selected"
        assert app.find("TextBox").focused, "the search does not have the cursor"

    def look(name, across):
        window = app.history()
        app.search("Stop 12 of")
        wait("the stop alone", alone)
        app.menu(app.row("Stop 12 of"))
        app.more()
        run.shot(f"{name}-menu")
        app.choose("ShowAround")
        app.expect("AroundBackButton")
        in_the_middle(across)
        for n in (11, 13):
            assert any(name.startswith(f"Stop {n} of") for name in app.items()), f"stop {n} is not there"
        assert app.searched() == ""
        park()
        run.shot(name, window)
        app.click("AroundBackButton")
        wait("the stop alone again", alone)
        assert app.searched() == "Stop 12 of", "the search has not come back"
        # The keys do the same.
        app.menu(app.row("Stop 12 of"))
        app.choose("ShowAround")
        app.expect("AroundBackButton")
        in_the_middle(across)
        keys("esc")
        wait("the stop alone once more", alone)
        assert window.visible, "Esc closed the history"
        keys("esc")
        wait("end of the history", lambda: not window.visible)
    look("around", 1)
    app.stop()
    app.settings(look="bar")
    app.start()
    look("around-bottom", 0)


def after_menus(run):
    """What is chosen in the menu of an item, on either of its levels (DESIGN.md §12.4), leaves the cursor in the search or gives it to what opens, so that one can go on typing. A menu that was opened
    with the keys gives the focus back to the row, if that is still there. In both looks."""
    for look in ("popup", "bar"):
        app, phone = run.begin(showToasts=False, look=look), run.phone
        keep_in_folder(phone, "Errands", "Stamps")
        for text in ("Eggs", "Milk"):
            run.receive(phone, text)
        app.gone()
        window = app.history()

        def choose(text, *entries):
            app.menu(app.row(text))
            for entry in entries:
                app.choose(entry)

        def searches(after):
            """The menu is gone, and the search has the cursor. The rows can still change for a moment."""
            wait(f"the cursor in the search after {after}", lambda: not app.entries() and (box := app.find("TextBox")) and box.focused, 3)
            time.sleep(0.7)
        app.menu(app.row("Milk"))
        app.more()
        app.close_menu()
        searches("Esc")
        choose("Milk", "Pin")
        searches("pinning")
        choose("Milk", "FolderMove")
        run.shot(f"menu-folders-{look}")
        app.click(app.expect(name="Errands", kind="MenuItem"))
        app.folder("Errands", 2)
        searches("moving it to a folder")
        choose("Milk", "FolderMove", "FolderNew")
        app.expect("PrimaryButton")
        desktop.type_text("Kitchen")
        keys("enter")
        app.folder("Kitchen", 1)
        searches("a new folder")
        choose("Milk", "KeywordsAdd")
        desktop.type_text("fridge")
        keys("enter")
        app.expect(name=app.text("KeywordsRemove", "fridge"), kind="Button")
        keys("enter")
        searches("its keywords")
        choose("Milk", "ShortcutSet")
        app.expect("PrimaryButton")
        keys("ctrl+alt+m", pause=0.3)
        wait("Save", lambda: app.expect("PrimaryButton").enabled)
        keys("esc")
        searches("its shortcut")
        choose("Milk", "ViewLarge")
        view = app.window(app.text("ViewLarge"))
        time.sleep(0.5)
        keys("esc")
        wait("end of the large view", lambda: not view.visible)
        assert window.visible, "the history closed with the large view"
        searches("the large view")
        choose("Milk", "Select")
        app.expect("PickCount", app.text("SelectedCount", 1))
        searches("selecting it")
        keys("esc")
        choose("Eggs", "TakeBack")
        wait("end of the item", lambda: not any(name.startswith("Eggs") for name in app.items()))
        searches("taking it back")

        app.search("milk")
        app.row("Milk").raw.SetFocus()
        keys("menu", pause=0.5)
        app.expect(name=app.text("More"), kind="MenuItem")
        keys("esc", pause=0.5)
        assert app.row("Milk").focused, "the row does not have the focus after Esc"
        # The row that the menu belongs to is gone once everything around it shows.
        keys("menu", pause=0.5)
        seen = []
        for entry, key in (("More", "right"), ("ShowAround", "enter")):
            level = wait("a level of the menu", lambda: [name for name in app.entries() if name not in seen])
            seen += level
            keys(*["down"] * level.index(app.text(entry)), key)
        app.expect("AroundBackButton")
        searches("what was copied around it")
        choose("Milk", "DeleteEverywhere")
        app.expect("DeletedText")
        searches("deleting it")


def staying(run):
    """A window that is kept open (DESIGN.md §11.6). What is clicked goes into the program in front, one item after another, and the keys stay there. The window can be moved, its
    shortcut brings it the keys, and pressed again it closes."""
    app, phone = run.begin(pasteAfterChoosing=True), run.phone
    for text in ("First", "Second", "Third"):
        run.receive(phone, text)
    app.gone()

    def pinned():
        return app.expect("KeepOpenButton").pattern("Toggle").CurrentToggleState == 1
    with desktop.Notepad() as notepad:
        def written(text):
            wait(f"'{text}' in Notepad", lambda: notepad.text() == text)
            wait("Notepad in front", lambda: notepad.in_front)
            assert window.visible, "choosing something has closed the window"
        window = app.history()
        app.click("KeepOpenButton")
        wait("the pin", pinned)
        title, before = app.expect(name="Nearclip", kind="Text"), window.rect
        desktop.drag(title.center, (title.center[0] - 280, title.center[1] - 30))
        moved = [now - then for now, then in zip(window.rect, before)]
        assert all(abs(way - wanted) < 12 for way, wanted in zip(moved, (-280, -30) * 2)), f"it was moved by {moved}"
        text = ""
        for item in ("Second", "Third", "First"):
            app.click(app.row(item))
            text += item
            written(text)
        park()
        run.shot("staying", window)
        desktop.picture().save(run.shots / "staying-desktop.png")
        notepad.focus()
        time.sleep(0.8)
        assert window.visible, "a click elsewhere has closed it"
        desktop.type_text("!")
        written(text + "!")
        keys("win+alt+v")
        wait("the keys", lambda: desktop.in_front().handle == window.handle)
        desktop.type_text("sec")
        wait("the search", lambda: [name.startswith("Second") for name in app.items()] == [True])
        keys("enter")
        written(text + "!Second")
        keys("win+alt+v")
        wait("the keys", lambda: desktop.in_front().handle == window.handle)
        keys("win+alt+v")
        app.gone()
        wait("Notepad in front", lambda: notepad.in_front)
        window = app.history()
        assert not pinned(), "it stays open the next time, too"
        # Without the pin a click elsewhere closes it, as always.
        notepad.focus()
        app.gone()


def splitting(run):
    """The lines of a text pasted one after another, and of a long one the first fifty (DESIGN.md §11.8). From the row of cards, which stays open, too: the card for the list stands
    above it, and comes down when it goes."""
    app, phone, names = run.begin(), run.phone, ("Kim Minji", "Lee Jiho", "Park Seoyeon")
    with desktop.Notepad() as notepad:
        run.receive(phone, "\n".join(names))
        app.gone()
        app.history()
        app.menu(app.row(names[0]))
        app.more()
        run.shot("split-menu")
        app.choose("SplitQueue", 3)
        app.listed("> " + names[0], *names[1:])
        card = app.card()
        park()
        run.shot("split", card, margin=12)
        wait("Notepad in front", lambda: notepad.in_front)
        keys(*["ctrl+v", "enter"] * 3, pause=0.25)
        wait("end of the card", lambda: not card.visible)
        assert notepad.text() == "\n".join((*names, "")), notepad.text()
        run.receive(phone, "\n".join(f"Line {n}" for n in range(1, 61)))
        app.gone()
        app.history()
        app.menu(app.row("Line 1"))
        app.choose("SplitQueue", 60)
        note = app.text("SplitFirst", 50)
        app.expect("Hint", note)
        park()
        run.shot("split-long", card, margin=12)
        keys("ctrl+v")
        wait("end of the note", lambda: not app.find("Hint"))
        app.expect("Counter", app.text("QueueProgress", 1, 50))
        app.click("EndButton")
        app.gone()
    app = run.begin(look="bar")
    run.receive(phone, "\n".join(names))
    app.gone()
    with desktop.Paper() as paper:
        row = app.shortcut()
        app.click("KeepOpenButton")
        app.menu(app.row(names[0]))
        app.choose("SplitQueue", 3)
        app.listed("> " + names[0], *names[1:])
        card, top = app.card(), row.rect[1]
        wait("the card above the row", lambda: card.rect[3] <= top)
        assert row.visible, "the row has closed"
        wait("the program in front", lambda: paper.in_front)
        park()
        time.sleep(0.5)
        desktop.picture().save(run.shots / "split-bottom.png")
        keys("ctrl+v", "enter")
        app.listed("✓ " + names[0], "> " + names[1], names[2])
        keys("win+alt+v")
        wait("the keys for the row", lambda: desktop.in_front().handle == row.handle)
        keys("win+alt+v")
        wait("end of the row", lambda: not row.visible)
        wait("the card in its corner", lambda: card.rect[3] > top)
        wait("the program in front", lambda: paper.in_front)
        keys("ctrl+v", "enter", "ctrl+v", pause=0.25)
        wait("end of the card", lambda: not card.visible)
        assert paper.text() == "\n".join(names), paper.text()


def entering(run):
    """A verification code goes into the page in front with one click, by the keys of the number pad (DESIGN.md §11.9). The clipboard keeps what it has, and the card never takes the
    focus. For Nearclip itself there is no such button."""
    app, phone = run.begin(), run.phone
    run.copy(BEFORE)
    with desktop.Form() as form:
        phone.send(cmd="send_text", text=CODE, otp=True)
        button = app.expect("EnterButton")
        assert button.name == app.text("CodeEnter", "Microsoft Edge"), button.name
        toast = app.window(holding="EnterButton")
        run.shot("code-enter", toast, margin=12)
        check_buttons(toast, "EnterButton", "CopyButton", "NotNowButton")
        app.click("EnterButton")
        wait("the code in the page", lambda: form.fields[0] == CODE)
        app.expect(name=app.text("CodeEntered"))
        run.shot("code-entered", toast, margin=12)
        assert form.in_front, "the card took the focus"
        assert run.clipboard.text() == BEFORE, "the clipboard has changed"
        park()
        app.gone()
        phone.send(cmd="send_text", text="135791", otp=True)
        app.expect("EnterButton")
        app.history()
        wait("a card without that button", lambda: app.find("CopyButton") and not app.find("EnterButton"))
        run.shot("code-history")
        keys("esc")
        app.expect("EnterButton")
        app.click("NotNowButton")
        app.gone()
        assert form.fields[0] == CODE, form.fields


def sorting(run):
    """A rule for a folder (DESIGN.md §11.4). What is copied goes there when it fits, and what was there already when that is wanted. The folder is closed at first, and what is in it
    also stands at its time. The menu of the folder leads to its rule."""
    app, phone = run.begin(), run.phone
    old, new = "https://github.com/ivLis-Studio/nearclip", "https://github.com/dotnet/runtime"

    def folder_of(link):
        return next((clip.get("folder") for clip in history_ids(phone) if clip.get("text") == link), None)

    def editor(is_new):
        app.expect("PrimaryButton")
        time.sleep(0.6)
        assert bool(app.find("SortingDelete", anywhere=True)) != is_new, "it is a new rule" if not is_new else "it is no new rule"

    def closed():
        wait("end of the editor", lambda: not app.find("PrimaryButton"))
    run.receive(phone, old)
    app.gone()
    app.run("--show", "settings:keeping")
    window = app.window(holding="NavGeneral")
    app.expect(name=app.text("HistoryGet"))
    new_rule = app.scroll_to("SortingNew")
    app.expect(name=app.text("SortingNone"))
    park()
    run.shot("sorting-none", window)
    app.click(new_rule)
    editor(is_new=True)
    app.expect(name=app.text("SortingNeeds"))
    assert not app.expect("PrimaryButton").enabled, "a rule without anything in it"
    run.shot("sorting-empty", window)
    # The first folder needs a name right away.
    desktop.type_text("Code")
    assert app.expect(name=app.text("FolderName"), kind="Edit").pattern("Value").CurrentValue == "Code"
    app.press("Filter_Links")
    words = app.expect("SortingWords")
    app.expect(name=app.text("SortingExisting", 1), kind="CheckBox")
    assert app.expect("SortingWords").rect == words.rect, "the editor has moved under the pointer"
    app.click(words)
    desktop.type_text("github.com")
    wait("the word in the field", lambda: app.expect("SortingWords").pattern("Value").CurrentValue == "github.com")
    wait("a rule that can be saved", lambda: app.find(name=app.text("SortingAllFit"), anywhere=True) and app.expect("PrimaryButton").enabled)
    park()
    run.shot("sorting-rule", window)
    box = app.expect(name=app.text("SortingExisting", 1), kind="CheckBox")
    app.click(box)
    park()
    run.shot("sorting-existing", window)
    phone.mark()
    app.click("PrimaryButton")
    phone.expect("the rule", named("autofolders"))
    closed()
    rule = app.scroll_to("SortingRule")
    assert rule.name == f"Code, {app.text('Filter_Links')} · github.com", rule.name
    wait("the old link in the folder", lambda: folder_of(old) == "Code", step=0.3)
    park()
    run.shot("sorting-rules", window)
    app.close(window)
    run.copy(new)
    wait("the new link in the folder", lambda: folder_of(new) == "Code", step=0.3)
    history = app.history()
    app.folder("Code", 2)
    row = app.row("github.com/dotnet")
    assert "Code" in row.name, f"the row does not say where it is: {row}"
    park()
    run.shot("sorted", history)
    app.click("FilterPinned")
    app.expect(name=app.text("FolderClosedA11y", "Code", 2), kind="ListItem")

    def fill():
        app.click(app.folder("Code", 2), "right")
        app.expect(name=app.text("SortingFill"), kind="MenuItem")
        time.sleep(0.4)
    fill()
    run.shot("sorting-menu")
    app.choose("SortingFill")
    editor(is_new=False)
    assert not history.visible, "the history is still there"
    window = app.window(holding="NavGeneral")
    delete = app.scroll_to("SortingDelete")
    run.shot("sorting-edit", window)
    app.click(delete)
    closed()
    app.scroll_to("SortingNew")
    app.expect(name=app.text("SortingNone"))
    assert folder_of(new) == "Code", "the folder was emptied with its rule"
    # Now there is a new one for it.
    app.history()
    fill()
    app.choose("SortingFill")
    editor(is_new=True)
    chosen = app.chosen(app.text("FolderLabel"))
    assert chosen == ["Code"], f"the folder is not chosen: {chosen}"
    keys("esc")
    closed()


def taking_back(run):
    """What was just copied is taken back (DESIGN.md §11.11): from the history of all devices and from their clipboards, where the earlier copy returns when Nearclip knows it."""
    app, phone, clipboard, mistake = run.begin(), run.phone, run.clipboard, "Sent by mistake"
    run.copy(mistake)
    clip = next(clip["id"] for clip in history_ids(phone) if clip.get("text") == mistake)
    window = app.history()
    app.menu(app.row(mistake))
    app.more()
    run.shot("take-back-menu")
    phone.mark()
    app.choose("TakeBack")
    phone.expect("taken back", lambda e: e.get("ev") == "taken_back" and clip in e["ids"])
    app.expect(name=app.text("TakenBack"))
    assert not any(name.startswith(mistake) for name in app.items()), "it is still in the history"
    run.shot("taken-back", window)
    wait("an empty clipboard", lambda: clipboard.text() is None)
    keys("esc")
    app.gone()
    run.copy(BEFORE)
    run.receive(phone, "A mistake of the phone")
    phone.send(cmd="delete", id=next(c["id"] for c in history_ids(phone) if c.get("text") == "A mistake of the phone"), back=True)
    wait("the earlier copy", lambda: clipboard.text() == BEFORE)


def whole_history(run):
    """A PC that was added without the history of the other devices gets it later (DESIGN.md §11.3), and stays quick with nine thousand items in it (§11.2)."""
    app, archive, count = run.app, run.peer("Archive", "mac"), 9_000
    app.stop()
    # It meets nobody but the archive.
    own = app.data, app.env
    app.data = Path(tempfile.mkdtemp(prefix="nearclip-app-"))
    app.env = dict(app.env, NEARCLIP_DATA=str(app.data))
    query(archive, "fill", "filled", timeout=60, count=count, days=25)

    def timed(what, most, start, look):
        """How long it takes until it shows. Looking takes a part of a second itself."""
        began = time.monotonic()
        start()
        wait(what, look, 20, 0.01)
        took = time.monotonic() - began
        print(f"  {what}: {took:.2f} s", flush=True)
        assert took < most, f"{what} took {took:.2f} s"

    def shows(number):
        return lambda: any(name.startswith(f"filled {number} of") for name in app.items())

    def received():
        """How many have come, as the note above the history says."""
        note = app.find("HistoryGetting")
        return note and int(re.search(r"\d[\d,]*", note.name)[0].replace(",", ""))
    try:
        app.settings(historyOfferClosed=False)
        app.start()
        archive.send(cmd="ticket")
        app.run(local_uri(archive.expect("ticket", named("ticket"))["uri"]))
        app.expect("JoinButton")
        app.expect(name=app.text("PairImportInfo"))
        time.sleep(0.5)
        run.shot("history-pairing")
        app.click("JoinButton")
        archive.expect("the app", named("peer_up"), timeout=30)
        app.expect(name=app.text("Join_SuccessTitle"))
        app.press("Done")
        app.close(app.window(holding="LinkBox"))
        window = app.history()
        app.expect("HistoryGet")
        assert not app.items(), f"it has the history although it did not want it: {app.items()}"
        park()
        run.shot("history-offer", window)
        with desktop.Slowly(archive.proc.pid):
            app.click("HistoryGet")
            wait("progress", received, 60)
            park()
            run.shot("history-getting", window)
        app.expect("HistoryGot", timeout=60)
        run.shot("history-got", window)
        wait("end of the note", lambda: not app.find("HistoryGot"), 10)
        assert not app.find("HistoryGet"), "it still offers the history"
        keys("esc")
        app.gone()

        timed("opening the popup", 3, lambda: keys("win+alt+v"), shows(1))
        timed("finding an old item", 3, lambda: desktop.type_text("filled 8765 of"), lambda: (names := app.items()) and all("8765" in name for name in names) and shows(8765)())
        run.shot("history-many-found", window)
        timed("all of them again", 3, lambda: keys("ctrl+a", "delete"), shows(1))
        # All of them have to be looked at for that.
        timed("a kind that none of them is", 5, lambda: desktop.type_text("email address"), lambda: app.find(name=app.text("Empty_NoMatches")))
        keys("ctrl+a", "delete")
        wait("all of them", shows(1))

        def far():
            desktop.scroll(*center(window), -60)
            return any(int(found[1]) > 400 for name in app.items() if (found := re.match(r"filled (\d+) of", name)))
        timed("scrolling past four hundred items", 15, lambda: None, far)
        park()
        run.shot("history-many", window)
        keys("esc")
        app.gone()
        app.stop()
        app.settings(look="bar")
        timed("starting with all of them", 10, app.start, lambda: True)
        # It answers a second launch when it is through with starting. The shortcut does nothing before that.
        app.run("--background")
        time.sleep(1)
        timed("opening the row of cards", 3, lambda: keys("win+alt+v"), shows(1))
        time.sleep(0.5)
        run.shot("history-many-bottom")
        keys("esc")
        app.gone()
        app.stop()
    except Exception:
        # Before the app is gone.
        desktop.Program.witness()
        raise
    finally:
        app.kill()
        if (app.data / "logs").exists():
            shutil.copytree(app.data / "logs", run.shots / "logs-whole_history", dirs_exist_ok=True)
        app.data, app.env = own


def scene(is_bright):
    """A busy picture, nearly white or nearly black."""
    width, height = desktop.screen()[2:]
    picture = Image.new("RGB", (width, height), "#ffffff" if is_bright else "#000000")
    draw = ImageDraw.Draw(picture)
    colors = ("#ffd166", "#9bf6ff", "#ffadad", "#caffbf", "#eeeeee") if is_bright else ("#3a0ca3", "#540b0e", "#003d29", "#202020", "#5a3e00")
    for i in range(40):
        x, y, size = i * 397 % width, i * 263 % height, 80 + i * 37 % 160
        draw.ellipse((x - size, y - size, x + size, y + size), fill=colors[i % len(colors)])
    return picture


def through(run, name="through"):
    """Everything that lets shine through what is behind it (DESIGN.md §11.13), over a bright and a dark picture, in light and dark mode. Without the transparency effects of Windows it
    has a solid color, also when that changes while it is open."""
    phone, light = run.phone, {}
    former = desktop.set_personal(EnableTransparency=1)

    def shade(window):
        """How light the window itself is: a strip at its upper edge, where nothing stands on it."""
        left, top, right, _ = window.rect
        strip = left + (right - left) // 20, top + 4, left + (right - left) * 2 // 5, top + 9
        return ImageStat.Stat(desktop.still_picture(strip).convert("L")).mean[0]
    try:
        for look in ("popup", "bar"):
            app = run.begin(look=look)
            fill_history(run)
            app.gone()
            collect(run, ("Paste me first", "Paste me next"))
            for theme in ("light", "dark"):
                app.run("--theme", theme)
                shades = []
                for is_bright in (True, False):
                    with desktop.Backdrop(scene(is_bright)):
                        window = app.history()
                        park()
                        time.sleep(0.5)
                        shades.append(shade(window))
                        picture = f"{name}-{look}-{theme}-{'bright' if is_bright else 'dark'}"
                        if look == "popup":
                            # The others stand in front of it soon.
                            run.shot(f"{picture}-alone", window, margin=12)
                        phone.send(cmd="send_text", text=CODE, otp=True)
                        app.expect("NotNowButton")
                        keys("space")
                        view = app.window(app.text("ViewLarge"))
                        time.sleep(0.7)
                        desktop.still_picture().save(run.shots / f"{picture}.png")
                        keys("esc")
                        wait("end of the large view", lambda: not view.visible)
                        keys("esc")
                        wait("end of the history", lambda: not window.visible)
                        app.click("NotNowButton")
                        park()
                light[look, theme] = round(shades[0] - shades[1], 1)
        print("  so much lighter over the bright picture:", light, flush=True)
        print("  a session from another PC:", bool(desktop.user32.GetSystemMetrics(0x1000)), flush=True)
        shines = [difference > 4 for difference in light.values()]
        assert all(shines) or not any(shines), f"some windows are solid: {light}"
        if not any(shines):
            print("  nothing shines through on this desktop: look at the colors of the pictures instead", flush=True)

        with desktop.Backdrop(scene(True)) as backdrop:
            window = app.history()
            park()
            time.sleep(0.5)

            def difference():
                shades = []
                for is_bright in (True, False):
                    backdrop.show(scene(is_bright))
                    shades.append(shade(window))
                return abs(shades[0] - shades[1])
            desktop.set_personal(EnableTransparency=0)
            time.sleep(1)
            off = difference()
            run.shot(f"{name}-off", window)
            desktop.set_personal(EnableTransparency=1)
            time.sleep(1)
            on = difference()
            print(f"  with the effects off {off:.1f}, on again {on:.1f}", flush=True)
            assert off < 1, "something shines through although the effects are off"
            assert not any(shines) or on > 4, "it stays solid when the effects are on again"
    finally:
        desktop.set_personal(**former)


def through_forced(run):
    """The same with the effects forced on, as a runner has no graphics card. Nobody promises that this works: when the windows stay solid, it says so."""
    desktop.force_effects(True)
    try:
        through(run, "through-forced")
    finally:
        desktop.force_effects(False)


def largest_text(run):
    """The smallest places with the largest text that Windows offers, in the two languages with the longest words and in Korean, where what stands out is bold: the card for pasting in
    order, the one for a code and the editor of a rule. No word is cut off or broken."""
    desktop.set_text_size(225)
    try:
        for language in ("de-DE", "es-ES", "ko-KR"):
            app = run.begin(language)
            card = collect(run, PERSON)
            park()
            run.shot(f"largest-{language}-queue", card, margin=12)
            check_buttons(card, "BackButton", "SkipButton", "EndButton")
            labels = [e for e in desktop.elements(card) if e.kind == "Text" and e.name in map(app.text, ("QueueBack", "QueueSkip", "QueueEnd"))]
            line = min(label.size[1] for label in labels)
            assert all(label.size[1] < 1.5 * line for label in labels if " " not in label.name), f"a word goes on in a second line: {labels}"
            app.click("EndButton")
            app.gone()
            with desktop.Notepad():
                # From the device with the longest name: the question stands behind that.
                run.tablet.send(cmd="send_text", text=CODE, otp=True)
                app.expect("EnterButton")
                toast = app.window(holding="EnterButton")
                run.shot(f"largest-{language}-code", toast, margin=12)
                check_buttons(toast, "EnterButton", "CopyButton", "NotNowButton")
                app.click("NotNowButton")
                app.gone()
            app.run("--show", "settings:keeping")
            app.click(app.scroll_to("SortingNew"))
            app.expect("PrimaryButton")
            time.sleep(1)
            window = app.window(holding="NavGeneral")
            run.shot(f"largest-{language}-rule", window)
            check_buttons(window, "PrimaryButton", "CloseButton")
            desktop.scroll(*center(window), -30)
            time.sleep(0.6)
            run.shot(f"largest-{language}-rule-end", window)
    finally:
        desktop.set_text_size(100)


# The font that belongs to a language, and what somebody has copied in it.
EAST_ASIA = {"zh-Hans": ("Microsoft YaHei UI", "今天直接与海关联系"), "zh-Hant": ("Microsoft JhengHei UI", "今天直接與海關聯繫"),
             "ja-JP": ("Yu Gothic UI", "今日は直接税関に連絡"), "ko-KR": ("Malgun Gothic", "오늘 직접 세관에 연락")}


def fonts(run, language):
    """Chinese, Japanese and Korean share characters that each of them draws in a way of its own. Windows is English here and has no opinion, so the language of the app has to say from
    which font they come: in its windows, and in menus, tooltips and dialogs, which stand outside of them."""
    font, item = EAST_ASIA[language]
    app, phone, others = run.begin(language), run.phone, []

    def check(place, *texts, windows=()):
        """These texts are in the right font, all of them taken together: two characters alone look much the same in every font."""
        likeness = {}
        for text in texts:
            # The first element with it is the one in front.
            element = wait(f"'{text}'", lambda: next((e for e in app.elements() if e.kind == "Text" and e.name == text and not e.offscreen and any(e.size)), None))
            # A window that has just opened is there before anything is drawn in it.
            for name, value in wait(f"'{text}' in the picture", lambda: (drawn := desktop.fonts_of(element)) and any(drawn.values()) and drawn).items():
                likeness[name] = likeness.get(name, 0) + value * len(text) / len("".join(texts))
        found = max(likeness, key=likeness.get)
        print(f"  {place}: {found}", {name: round(value, 2) for name, value in likeness.items()}, *texts, flush=True)
        if found != font:
            others.append((place, found))
        run.shot(f"fonts-{language}-{place}", *windows)
    text = app.text
    phone.send(cmd="send_text", text=CODE, otp=True)
    app.expect("NotNowButton")
    time.sleep(0.6)
    check("toast", text("Copy"), text("Toast_NotNow"))
    app.click("NotNowButton")
    park()
    app.gone()
    run.receive(phone, item)
    app.gone()
    window = app.history()
    check("history", item, text("Section_Today"), windows=[window])
    app.menu(app.row(item))
    app.more()
    check("menu", text("Copy"), text("ViewLarge"), text("Pin"), text("Select"))
    app.close_menu()
    app.click("FilterButton")
    app.choose("FilterKind")
    app.expect(name=text("KindColor"), kind="MenuItem")
    time.sleep(0.4)
    check("submenu", text("FilterDevice"), text("KindPhone"), text("KindAccount"))
    app.close_menu()
    app.click("FilterButton")
    app.choose("FilterDate")
    app.choose("FilterDay")
    time.sleep(1)
    month = app.expect("HeaderButton").name
    assert ("년" if language == "ko-KR" else "年") in month, f"the calendar says {month}"
    run.shot(f"fonts-{language}-calendar")
    keys("esc")
    desktop.move(*app.expect("KeepOpenButton").center)
    app.expect(kind="ToolTip")
    time.sleep(0.4)
    check("tooltip", text("KeepOpen"))
    park()
    keys("esc")
    app.gone()
    app.run("--show", "queue")
    card = app.card()
    check("queue", text("QueueTitle"), windows=[card])
    app.click("CloseButton")
    app.gone()
    app.run("--show", "settings:devices")
    window = app.window(holding="NavGeneral")
    app.press("CheckTitle")
    app.expect("PrimaryButton")
    time.sleep(1)
    check("dialog", text("CheckTitle"), text("CheckAgain"), text("Done"), windows=[window])
    app.click("CloseButton")
    app.close(window)
    app.stop()
    app.settings(look="bar")
    app.start(language)
    window = app.history()
    app.row(item)
    check("bar", text("Filter_All"), text("Filter_Text"), text("ViewLarge"), windows=[window])
    desktop.move(*app.expect("CardSizeButton").center)
    app.expect(kind="ToolTip")
    time.sleep(0.4)
    check("bar-tooltip", text("CardMakeSmall"))
    assert not others, f"not in {font}: {others}"


def tour(run, name, language, theme):
    """What is new since 1.6 in another language, theme, text size or scaling."""
    app, phone, tablet, clipboard = run.begin(language, theme), run.phone, run.tablet, run.clipboard
    run.older(tablet, "1.5.0")
    fill_history(run)
    app.gone()
    clipboard.copy(f"Copied on this PC, {name}")
    phone.expect("own copy", is_clip(text=f"Copied on this PC, {name}"))
    tablet.send(cmd="send_text", text=DINNER)
    app.expect("UndoButton")
    toast = app.window(holding="TitleText")
    run.shot(f"{name}-toast", toast, margin=12)
    check_buttons(toast, "UndoButton")
    phone.send(cmd="send_text", text=LINK)
    wait("link on the clipboard", lambda: clipboard.text() == LINK)
    window = app.history()
    app.expect("UndoButton")
    run.shot(f"{name}-history", window)
    check_buttons(window, "UndoButton")
    app.click("UndoButton")
    app.expect(name=app.text("ClipboardRestored"))
    app.menu(app.row("example.com"))
    app.choose("OpenOn")
    run.shot(f"{name}-menu-link")
    app.close_menu()
    app.menu(app.row(DINNER[:20]))
    run.shot(f"{name}-menu-text")
    app.close_menu()

    app.click(app.row(DINNER[:20]), holding="ctrl")
    app.click(app.row("example.com"))
    app.expect("PickCount", app.text("SelectedCount", 2))
    park()
    run.shot(f"{name}-select", window)
    check_buttons(window, *PICKING)
    app.click("PickDelete")
    app.expect("DeletedText")
    run.shot(f"{name}-deleted", window)
    check_buttons(window, "TakeBackButton")
    app.click("TakeBackButton")
    app.row("example.com")
    app.click("FilterButton")
    app.choose("FilterDevice")
    app.click(app.expect(name="Pixel 9", kind="MenuItem"))
    app.click("FilterButton")
    app.choose("FilterDate")
    app.choose("FilterWeek")
    park()
    run.shot(f"{name}-filters", window)
    keys("space")
    view = app.window(app.text("ViewLarge"))
    time.sleep(0.7)
    run.shot(f"{name}-view", view)
    check_buttons(view, "CopyButton")
    keys("esc")
    wait("end of the large view", lambda: not view.visible)
    # The second one takes the place of the first.
    for text in ("Pixel 9", app.text("FilterWeek")):
        chip = app.text("FilterRemove", text)
        app.click(app.expect(name=chip, kind="Button"))
        wait(f"end of the filter '{text}'", lambda: not app.find(name=chip, kind="Button"))

    app.click("FilterPinned")
    app.click(app.expect(name=app.text("NewSnippet"), kind="Text"))
    app.expect(name=app.text("InsertLabel"))
    run.shot(f"{name}-snippet", window)
    check_buttons(window, "PrimaryButton", "CloseButton")
    app.click("CloseButton")
    app.click("FilterAll")
    app.menu(app.row("example.com"))
    app.choose("ShowQr")
    code = app.window(app.text("ShowQr"))
    run.shot(f"{name}-qr", code, margin=12)
    app.click(app.expect(name=app.text("Done"), kind="Button"))
    app.gone()

    # The folders above the history, and an item that is about to be chosen with the keys of the shortcut.
    for folder, text in FOLDERS:
        keep_in_folder(phone, folder, text)
    with desktop.holding("win", "alt"):
        keys("v")
        window = app.window(holding="Search")
        wait("the folders", lambda: len(app.folders()) == len(FOLDERS))
        keys("v", pause=0.5)
        app.expect(name=app.text("HoldCopy"), kind="Text")
        run.shot(f"{name}-held", window)
        keys("esc")
    app.gone()
    app.history()
    folder, text = FOLDERS[0]
    app.click(app.scroll_to("Folder", app.text("FolderA11y", folder, 1)))
    app.row(text)
    park()
    run.shot(f"{name}-folder", window)
    app.click("FilterPinned")
    app.row("Hello, see you")
    park()
    run.shot(f"{name}-pinned", window)
    app.menu(app.row("Hello, see you"))
    entries = app.more()
    run.shot(f"{name}-menu-more")
    assert all(desktop.inside(e.rect, desktop.screen()) for e in entries.values()), f"More reaches out of the screen: {list(entries.values())}"
    app.close_menu()
    keys("esc")
    app.gone()

    # Before the list, so that the newest item is one that takes keywords.
    with desktop.Notepad():
        phone.send(cmd="send_text", text=CODE, otp=True)
        app.expect("EnterButton")
        toast = app.window(holding="EnterButton")
        run.shot(f"{name}-code", toast, margin=12)
        check_buttons(toast, "EnterButton", "CopyButton", "NotNowButton")
        app.click("NotNowButton")
        app.gone()

    app.run("--show", "queue")
    card = app.card()
    run.shot(f"{name}-queue-empty", card, margin=12)
    for text in ("Seo Namjun", "415-555-0132", "175 Sejong-daero, Seoul", CARD, "anna@example.com", "Six", "Seven", "Eight"):
        run.copy(text)
    app.click("SkipButton")
    app.click("SkipButton")
    park()
    time.sleep(0.5)
    run.shot(f"{name}-queue", card, margin=12)
    check_buttons(card, "CloseButton", "BackButton", "SkipButton", "EndButton")
    clipboard.copy("correct horse battery staple", private=True)
    app.expect("ContinueButton")
    run.shot(f"{name}-queue-paused", card, margin=12)
    check_buttons(card, "ContinueButton", "BackButton", "SkipButton", "EndButton")
    app.click("EndButton")
    wait("end of the card", lambda: not card.visible)

    app.history()
    app.click("FooterPause")
    app.expect(name=app.text("Pause15"), kind="MenuItem")
    run.shot(f"{name}-pause-menu")
    app.choose("Pause15")
    app.expect("ResumeButton")
    park()
    run.shot(f"{name}-paused", window)
    phone.mark()
    app.click("ResumeButton")
    wait("end of the pause", lambda: not app.find("ResumeButton"))
    phone.expect("the app again", named("peer_up", id=run.id), timeout=30)
    for page in PAGES:
        app.run("--show", f"settings:{page}")
        whole_page(run, f"{name}-settings-{page}")
    app.run("--show", "settings:keeping")
    app.click(app.scroll_to("SortingNew"))
    app.expect("PrimaryButton")
    time.sleep(1)
    window = app.window(holding="NavGeneral")
    run.shot(f"{name}-rule", window)
    check_buttons(window, "PrimaryButton", "CloseButton")
    app.click("CloseButton")
    wait("end of the editor", lambda: not app.find("PrimaryButton"))
    app.run("--show", "settings:devices")
    app.press("CheckTitle")
    wait("result of the check", lambda: app.find(name="Pixel 9") and not app.find(name=app.text("CheckRunning")), 20)
    run.shot(f"{name}-check", app.window(holding="NavGeneral"))
    check_buttons(app.window(holding="NavGeneral"), "PrimaryButton", "CloseButton")
    app.click("CloseButton")
    app.close(app.window(holding="NavGeneral"))
    app.run("--show", "add:address")
    app.expect("LinkBox")
    time.sleep(0.7)
    run.shot(f"{name}-add-device")
    app.close(app.window(holding="LinkBox"))
    for step in range(3):
        app.run("--show", f"onboarding:{step}")
        time.sleep(0.7)
        run.shot(f"{name}-onboarding-{step}")
    app.close(app.window(holding="NextButton"))

    # The row along the bottom of the screen.
    app.run("--show", "settings:window")
    app.click("LookBar")
    app.close(app.window(holding="NavWindow"))
    row = app.history()
    park()
    run.shot(f"{name}-bottom", row)

    def scrolled():
        """With large text the wheel does not get there in one go, as the list goes on making cards meanwhile."""
        desktop.scroll(*center(row), -30)
        time.sleep(0.5)
        return any(name.startswith(COLOR) for name in app.items())
    wait("the card far back", scrolled)
    app.row(COLOR)
    park()
    run.shot(f"{name}-bottom-scrolled", row)
    app.click("CardSizeButton")
    park()
    run.shot(f"{name}-bottom-small", row)
    # The last card can end at the edge of the screen.
    cut = [e for e in app.elements() if e.id == "CaptionApp" and not e.offscreen and e.size[0] < 30 and e.rect[2] < row.rect[2] - 4]
    assert not cut, f"nothing can be read of these names: {cut}"
    app.click("CardSizeButton")
    keys("ctrl+k", pause=0)
    desktop.type_text("Anna, " + PLACE[:3] + ", a rather long keyword")
    keys("enter")
    app.expect(name=app.text("KeywordsRemove", "Anna"), kind="Button")
    run.shot(f"{name}-bottom-keywords", row)
    check_buttons(row, "KeywordsDone")
    app.click("KeywordsDone")
    app.click(app.scroll_to("FilterPinned"))
    park()
    run.shot(f"{name}-bottom-pinned", row)
    app.click("SnippetButton")
    dialog = app.window(holding="PrimaryButton")
    time.sleep(0.4)
    desktop.picture().save(run.shots / f"{name}-bottom-snippet.png")
    check_buttons(dialog, "PrimaryButton", "CloseButton")
    app.click("CloseButton")
    wait("end of the editor", lambda: not app.find("CloseButton"))
    keys("esc")
    app.gone()
    with desktop.holding("win", "alt"):
        keys("v", pause=0.5)
        row = app.window(holding="Search")
        keys("v", pause=0.5)
        app.expect(name=app.text("HoldCopy"), kind="Text")
        run.shot(f"{name}-bottom-held", row)
        keys("esc")
    app.gone()


def merging(run):
    """Two groups become one while a device is away: the question names it, and it is listed as following later."""
    app = run.begin()
    run.tablet.quit()
    desk, pad = run.peer("Studio iMac", "mac"), run.peer("Old iPad", "ios")
    pair_qr(desk, pad)
    desk.mark()
    desk.send(cmd="pair_code", host="127.0.0.1", port=app.port)
    prompt = app.window(app.text("Pair_MergeTitle"))
    assert app.find(name=app.text("Pair_MergeWaiting", LONG_NAME)), "the device that is away is not named"
    run.shot("merge-real", prompt)
    check_buttons(prompt, "DeclineButton", "AddButton")
    check_all_visible(prompt)
    app.click("AddButton")
    code = desk.expect("local question", lambda e: e.get("confirmOffer"))["sas"]
    desk.send(cmd="confirm_offer", sas=code)
    desk.expect("paired", named("paired"))
    app.expect(name=app.text("Pair_Joined", "Studio iMac"))
    run.shot("merge-real-done", prompt)
    # These peers do not search the network, so the iPad hears of this PC but does not find it.
    wait("the app in the other group", lambda: knows(pad, run.id), timeout=20, step=0.5)
    app.gone()
    app.run("--show", "settings:devices")
    whole_page(run, "merge-devices")
    app.press("CheckTitle")
    app.expect(name=app.text("Pair_MergeWaiting", LONG_NAME), timeout=20)
    run.shot("check-waiting")
    app.click("CloseButton")
    run.tablet.restart()
    run.tablet.expect("the app", named("peer_up", id=run.id), timeout=60)
    assert knows(run.tablet, desk.id), "the tablet did not follow into the merged group"
    time.sleep(1)
    run.shot("merge-followed")


def no_errors(run):
    """The app met nothing it did not expect."""
    log = (run.app.data / "logs/nearclip.log").read_text("utf-8")
    errors = [line for line in log.splitlines() if "unhandled:" in line or "event handling failed" in line]
    assert not errors, errors


def korean(run):
    """Typed with the Korean input method of Windows: the syllable that is still being put together counts, and a key that does something with an item
    neither loses it nor writes it twice."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    for text in (ACCOUNT, "Something else"):
        run.receive(phone, text)
    phone.send(cmd="keywords", ids=[clip["id"] for clip in history_ids(phone) if clip.get("text") == ACCOUNT], words=["계좌"])
    app.gone()

    def found():
        """The search shows the item with the keyword, and nothing else."""
        window = app.window(holding="Search")
        names = [e.name for e in desktop.elements(window) if e.kind == "ListItem" and not e.id]
        return len(names) == 1 and names[0].startswith(ACCOUNT)

    def field():
        return app.expect(name=app.text("KeywordsNew"), kind="Edit").pattern("Value").CurrentValue
    with desktop.KoreanInput() as method:
        with desktop.Notepad() as notepad:
            if not method.write(notepad.text):
                print("  there is no Korean input method here", flush=True)
                return
        window = app.shortcut()
        assert method.write(app.searched), "the search takes no Korean"
        keys("r", "shift+p", "w", "h")
        wait("the item while 조 is still open", found)
        assert app.searched() == "계조", app.searched()
        run.shot("korean-typing", window)
        keys("k")
        wait("the item", found)
        keys("down", "up")
        assert app.searched() == "계좌", app.searched()
        keys("enter")
        wait("the item on the clipboard", lambda: clipboard.text() == ACCOUNT)
        app.gone()

        window = app.shortcut()
        keys("r", "shift+p", "w")
        wait("the item by 계ㅈ", found)
        keys("ctrl+k")
        app.expect(name=app.text("KeywordsRemove", "계좌"), kind="Button")
        time.sleep(0.5)
        assert field() == "", field()
        keys("e", "k", "f")
        wait("달 in the field", lambda: field() == "달")
        keys("enter")
        app.expect(name=app.text("KeywordsRemove", "달"), kind="Button")
        time.sleep(0.5)
        assert field() == "", field()
        keys("e", "k", "f", "r", "comma")
        app.expect(name=app.text("KeywordsRemove", "닭"), kind="Button")
        time.sleep(0.5)
        assert field() == "", field()
        keys("w", "l", "q")
        run.shot("korean-keywords", window)
        phone.mark()
        app.click("PrimaryButton")
        phone.expect("all of them", has_keywords("계좌", "달", "닭", "집"))
        time.sleep(0.5)
        # ㅈ belongs to the syllable until a vowel comes.
        assert app.searched() == "곚", app.searched()
        run.shot("korean-search", window)

        # The cross takes a syllable with it that is still being put together, and nothing of it comes back with the next letter.
        keys("ctrl+a", "r", "k")
        wait("가 in the search", lambda: app.searched() == "가")
        app.click(app.expect("DeleteButton", "Delete"))
        wait("an empty search", lambda: app.searched() == "")
        keys("s", "k", pause=0.3)
        assert app.searched() == "나", app.searched()
        keys("ctrl+a", "delete")
        # A click on something else finishes it, and it stays in the field once.
        app.menu(app.row(ACCOUNT))
        app.choose("KeywordsEdit")
        app.expect(name=app.text("KeywordsRemove", "닭"), kind="Button")
        time.sleep(0.5)
        keys("d", "k")
        app.click(app.expect(name=app.text("KeywordsRemove", "닭"), kind="Button"))
        wait("end of #닭", lambda: not app.find(name=app.text("KeywordsRemove", "닭")))
        time.sleep(0.5)
        assert field() == "아", field()
        keys("enter")
        app.expect(name=app.text("KeywordsRemove", "아"), kind="Button")
        keys("enter")
        wait("end of the editor", lambda: not app.find("PrimaryButton"))
        app.click("FilterPinned")
        app.click(app.expect(name=app.text("NewSnippet"), kind="Text"))
        app.expect("PrimaryButton")
        time.sleep(0.5)
        keys("g", "k", "s", "r", "m", "f")
        app.click("PrimaryButton")
        assert app.row("한글").name.startswith("한글, "), app.row("한글")

        # The search in the settings finds with an open syllable, too, and Esc takes that with it.
        app.run("--show", "settings:window")
        window = app.window(holding="NavGeneral")
        keys("ctrl+f")
        assert method.write(app.searched), "the search in the settings takes no Korean"
        keys("q", "m", "f", "f", "n", "x", "n", "t")
        app.expect("SettingsResult", f"{app.text('NearbyTitle')}, {app.text('Page_Devices')}")
        assert app.searched() == "블루툿", app.searched()
        run.shot("korean-settings", window)
        keys("esc")
        wait("an empty search", lambda: app.searched() == "")
        keys("w", pause=0.3)
        assert app.searched() == "ㅈ", app.searched()


def updating(run):
    """A new version (DESIGN.md §12.3, PROTOCOL.md §17.2), for a copy of the app in a folder where the user has a file as well. The app finds it, refuses what is not signed, not new or not
    whole, goes back when it does not come up, and is that version in the end. A release only takes one that is signed with its key (--newer)."""
    is_release = "Debug" not in Path(run.app.exe).parts
    if is_release and not (RELEASE_KEY and run.newer):
        print("  not tried: a release needs the key of the releases and a newer one", flush=True)
        return
    app, releases, key, work = run.app, run.app.releases, Key(RELEASE_KEY if is_release else None), Path(tempfile.mkdtemp(prefix="nearclip-update-"))
    installed, place, files, zip = Path(app.exe), work / "Nearclip", work / "next", work / "next.zip"
    if is_release:
        shutil.copyfile(run.newer, zip)
        with zipfile.ZipFile(zip) as content:
            content.extractall(files)
        version = subprocess.run(["pwsh", "-NoProfile", "-Command", f"(Get-Item '{files / installed.name}').VersionInfo.FileVersion"], check=True, capture_output=True, text=True).stdout.strip()
        version = ".".join(version.split(".")[:3])
        print(f"  from {VERSION} to {version}", flush=True)
    else:
        numbers = VERSION.split(".")
        version = ".".join([*numbers[:2], str(int(numbers[2]) + 1)])
    shutil.copytree(installed.parent, place)
    notes, left = place / "Notes.txt", place / "Nearclip.update"
    notes.write_text("No file of Nearclip", "utf-8")
    app.exe, app.env["NEARCLIP_UPDATE_KEY"] = str(place / installed.name), key.public

    def pack(name, folder, paths):
        """A ZIP with some of the files of a folder."""
        with zipfile.ZipFile(work / name, "w") as content:
            for path in paths:
                content.write(path, path.relative_to(folder))
        return work / name

    def refused(name, problem):
        """The button leads to this. Nothing has changed, and nothing is left behind."""
        app.click(app.scroll_to("UpdateButton"))
        app.expect("UpdateState", app.text(problem), timeout=90)
        app.expect("UpdateButton", app.text("Files_Retry"))
        park()
        run.shot(f"update-{name}")
        assert app.process.poll() is None and not left.exists(), "the app has ended, or something of the update is left"
    try:
        releases.offer(version)
        run.begin("ko-KR")
        # Meanwhile the app looks for the first time, a minute after its start.
        if not is_release:
            build_app(f"-p:Version={version}", "-o", files)
            # As in .github/workflows/release.yml.
            subprocess.run(["pwsh", "-NoProfile", "-Command", f"Compress-Archive -Path '{files}/*' -DestinationPath '{zip}'"], check=True)
        news = app.text("UpdateAvailable", version)
        window = app.history()
        wait("the dot on the gear", lambda: news in app.expect("SettingsButton").name, 75, 0.5)
        run.shot("update-gear", window)
        keys("esc")
        app.gone()
        tray_menu(run)
        app.expect(name=app.text("UpdateTo", version), kind="MenuItem")
        run.shot("update-tray", margin=20)
        keys("esc")
        # It is remembered, so that the dot is there right after the next start.
        assert json.loads((app.data / "settings.json").read_text("utf-8"))["newVersion"] == version
        run.begin("ko-KR", look="bar", newVersion=version)
        run.clipboard.copy("Copied before the update")
        window = app.history()
        app.row("Copied before the update")
        assert news in app.expect("SettingsButton").name, app.expect("SettingsButton")
        run.shot("update-gear-bottom", window)
        app.click("SettingsButton")
        app.expect("UpdateTitle", news)
        assert app.is_chosen("NavGeneral") and news in app.expect("NavGeneral").name, app.expect("NavGeneral")
        for theme in ("dark", "light"):
            app.run("--theme", theme)
            park()
            run.shot(f"update-found-{theme}")
        releases.offer("no version")
        app.click(app.scroll_to("UpdateCheck"))
        wait("the answer", lambda: app.scroll_to("Version").name.endswith(app.text("UpdateUnknown")))
        run.shot("update-unknown")

        # What it must not take, and what can come in between.
        releases.offer(version, zip, key)
        everyone = "*S-1-1-0"
        subprocess.run(["icacls", place, "/deny", f"{everyone}:(WD,AD)"], check=True, capture_output=True)
        refused("folder", "UpdateFolder")
        subprocess.run(["icacls", place, "/remove:d", everyone], check=True, capture_output=True)
        releases.offer(version, zip, Key())
        refused("signature", "UpdateUntrusted")
        releases.offer(version, zip, key, goes_on=lambda: False)
        refused("broken-off", "UpdateFailed")
        releases.offer(version, pack("old.zip", place, [place / "Nearclip.exe", place / "Nearclip.dll"]), key)
        refused("old-version", "UpdateUntrusted")
        stopped = threading.Event()
        releases.offer(version, zip, key, goes_on=lambda: stopped.wait(60))
        app.click(app.scroll_to("UpdateButton"))
        wait("half of the download", lambda: re.search(r"[1-9]\d* / \d+ MB", app.expect("UpdateState").name))
        time.sleep(0.7)
        run.shot("update-loading")
        app.click("UpdateButton")
        app.expect("UpdateState", app.text("UpdateInfo"))
        stopped.set()
        assert app.expect("UpdateButton").name == app.text("UpdateNow") and not left.exists(), "something of the download is left"

        # One that cannot show a window.
        missing = files / "Microsoft.ui.xaml.dll"
        releases.offer(version, pack("broken.zip", files, [path for path in files.rglob("*") if path.is_file() and not path.samefile(missing)]), key)
        app.click("UpdateButton")
        app.follow()
        app.expect("UpdateState", app.text("UpdateFailed"), timeout=30)
        run.shot("update-put-back")
        assert app.scroll_to("Version").name.startswith(app.text("About_Version", VERSION)), app.expect("Version")
        wait("end of what is left", lambda: not left.exists(), 40, 0.5)

        # It works, also from the menu of the icon. A file that the new version does not have any more goes.
        (place / "Old.dll").write_bytes(b"-")
        with open(place / "Nearclip.files.txt", "a", encoding="utf-8") as names:
            names.write("Old.dll\n")
        releases.offer(version, zip, key)
        tray_menu(run)
        app.choose("UpdateTo", version)
        app.follow()
        app.expect("UpdateTitle", app.text("UpdateDone", version), timeout=30)
        park()
        run.shot("update-done")
        assert app.scroll_to("Version").name.startswith(app.text("About_Version", version)), app.expect("Version")
        wait("end of what is left", lambda: not left.exists(), 40, 0.5)
        others = {str(path.relative_to(place)) for path in place.rglob("*") if path.is_file()} ^ set((place / "Nearclip.files.txt").read_text("utf-8").splitlines())
        assert others == {notes.name}, f"other files than those of the new version: {others}"
        app.close(app.window(holding="NavGeneral"))
        app.run("--show", "settings:general")
        app.expect("NavGeneral")
        assert not app.find("UpdateTitle", anywhere=True), "the update is still news"
        app.history()
        app.row("Copied before the update")
        assert app.expect("SettingsButton").name == app.text("SettingsTitle"), app.expect("SettingsButton")
    except BaseException:
        # Whatever process of it is still on its way.
        run.evidence("updating")
        subprocess.run(["taskkill", "/f", "/im", installed.name], capture_output=True)
        raise
    finally:
        app.exe = str(installed)
        releases.offer(VERSION)


def build(app, cli):
    """What is not there yet of the app and the command line."""
    if not app.exists():
        build_app()
    if not cli.exists():
        subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.Cli/Nearclip.Cli.csproj", "-c", "Release"], check=True)


def build_app(*more):
    subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.App/Nearclip.App.csproj", "-c", "Debug", "-p:Platform=x64", "-p:NearclipTailnet=false", *more], check=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--app", type=Path, default=APP)
    parser.add_argument("--cli", type=Path, default=CLI)
    parser.add_argument("--shots", type=Path, default=Path(tempfile.gettempdir()) / "nearclip-windows-shots")
    parser.add_argument("--only", default="", help="names of steps or their beginnings, separated by commas")
    parser.add_argument("--part", default="1/1", help="which of several runs beside each other this is: each of them takes every so many steps")
    parser.add_argument("--newer", type=Path, help="the ZIP of a newer version, for the step \"updating\"")
    args = parser.parse_args()
    args.shots.mkdir(parents=True, exist_ok=True)
    build(args.app, args.cli)

    app = App(args.app)
    run = Run(app, args.cli, args.shots, args.newer)
    only, (part, parts), steps = [name for name in args.only.split(",") if name], map(int, args.part.split("/")), itertools.count()

    def step(name, function, *arguments, everywhere=False):
        if (not only or any(name.startswith(start) for start in only)) and (everywhere or next(steps) % parts == part - 1):
            run.step(name, lambda: function(run, *arguments))

    try:
        run.step("probe", lambda: probe(run))
        for language in ("en-US", "ko-KR", "de-DE"):
            step(f"prompts-{language}", prompts, language, 100)
        desktop.set_text_size(200)
        for language in ("en-US", "ko-KR", "de-DE"):
            step(f"prompts-{language}-large", prompts, language, 200)
        desktop.set_text_size(100)
        step("windows", windows)
        step("flashes", flashes)
        # The steps after it need these devices.
        step("pairing", pairing, everywhere=True)
        for function in (toasts, pasting, filling, many, fresh, busy, rapid, interrupted, administrator, arranging, steering, shortcuts, history, selecting, keyboard,
                         viewing, filtering, folders, folder_line, undoing, ending, scrolling, titles, keywords, previews, choosing, clicking, touching, holding, codes, calendar, pausing,
                         settings, looking_up, expiring, rules, receiving, backups, sharing, checking, snippets, searching, capturing, locked, along_the_bottom, meaning, around, after_menus,
                         staying, splitting, entering, sorting, taking_back, whole_history, through, largest_text):
            step(function.__name__, function)
        step("tour-dark", tour, "dark", "en-US", "dark")
        step("tour-korean", tour, "korean", "ko-KR", "light")
        # The tours have Korean in light and German in dark colors.
        step("pages-korean", pages, "ko-KR", "dark")
        step("pages-german", pages, "de-DE", "light")
        desktop.set_text_size(200)
        step("tour-large", tour, "large", "de-DE", "light")
        desktop.set_text_size(100)
        if desktop.set_scale(150):
            # Larger letters tell more about their font.
            for language in EAST_ASIA:
                step(f"fonts-{language}", fonts, language)
            step("tour-scaled", tour, "scaled", "de-DE", "dark")
            desktop.set_scale(100)
        desktop.set_high_contrast(True)
        step("tour-contrast", tour, "contrast", "en-US", "system")
        desktop.set_high_contrast(False)
        step("korean", korean)
        step("merging", merging)
        step("updating", updating)
        run.step("no-errors", lambda: no_errors(run))
        # At the very end, as it starts the window manager of Windows again.
        step("through-forced", through_forced)
    finally:
        try:
            app.stop()
        except Exception:
            traceback.print_exc()
        for peer in run.peers:
            peer.quit()
            (args.shots / f"peer-{peer.name}.log").write_text("\n".join(peer.log), "utf-8")
        shutil.copytree(app.data / "logs", args.shots / "logs", dirs_exist_ok=True)
    print("failed:", ", ".join(run.failures) or "nothing", flush=True)
    return 1 if run.failures else 0


if __name__ == "__main__":
    sys.exit(main())
