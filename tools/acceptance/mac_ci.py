#!/usr/bin/env python3
"""Runs the Mac app on the desktop of a CI runner and works it like a person: real keys and mouse, the real clipboard, TextEdit, Preview, Safari and
Chrome to copy from and paste into, and real peers on 127.0.0.1. Accessibility finds the controls; every step leaves pictures.

  python3 tools/acceptance/mac_ci.py [--app Nearclip.app] [--cli nearclip-cli] [--shots DIR] [--only pairing,pasting]

On a Mac that somebody uses only the looks run: an app with a clipboard of its own, worked through Accessibility without keys and mouse.
"""
import argparse, base64, hashlib, http.server, json, math, os, plistlib, queue, random, re, shlex, shutil, signal, socket, subprocess, sys, tempfile, threading, time, traceback
from pathlib import Path
from urllib.parse import quote

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.interop.run import Peer, free_port, history_ids, is_clip, local_uri, pair_qr, query

ON_RUNNER = "CI" in os.environ
# What signs the sums of a release (docs/PROTOCOL.md 17.2), where somebody has it.
RELEASE_KEY = os.environ.get("UPDATE_SIGNING_KEY")
CATALOG = json.loads((ROOT / "apple/Shared/Localizable.xcstrings").read_text("utf-8"))["strings"]
LOCALES = {"en": "en_US", "ko": "ko_KR"}

PERSON = ("Seo Namjun", "415-555-0132", "175 Sejong-daero, Seoul")
COMPANY = ("Rosa Garden Ltd", "+49 30 901820", "17 Heidestrasse, Cologne")
FRUITS = ("Apple", "Banana", "Cherry", "Damson")
DINNER = "Dinner with Anna on Friday at 7:30 PM"
LINK = "https://example.com/article?id=7"
CARD, OTHER_CARD, CODE = "4111 1111 1111 1111", "5555 5555 5555 4444", "482913"
PASSWORD = "correct horse battery staple"


def wait(what, condition, timeout=10, step=0.05):
    """The first true result of the condition."""
    started = asked = time.monotonic()
    while True:
        result = condition()
        if result:
            return result
        now = time.monotonic()
        if now > started + timeout:
            raise AssertionError(f"no {what} within {timeout} s")
        if now > asked + 1:
            asked = now
            answer_system()
        time.sleep(step)


def answer_system():
    """The system may ask at any time whether programs may look for devices in the network. The question takes the keys, and hides what is behind it."""
    for window in desktop.windows() if ON_RUNNER else ():
        if window.app == "Dictation":
            # Pressing the control key twice asks for it, and the shortcut of the history has that key.
            print("  the system offers to take dictation", flush=True)
            os.kill(window.pid, signal.SIGKILL)
            return True
        if window.app in ("UserNotificationCenter", "CoreServicesUIAgent"):
            controls = desktop.elements(window.pid)
            asked = [e.name for e in controls if e.role in ("StaticText", "Button")]
            print("  the system asks:", *asked, sep="\n    ", flush=True)
            # A program of the system can crash on a runner. For Nearclip there is a step of its own at the end.
            answers = ("Ignore",) if any("quit unexpectedly" in text for text in asked) else ("Allow", "OK")
            desktop("act", n=next(e.n for e in controls if e.role == "Button" and e.name in answers), action="AXPress")
            return True


def settle_network():
    """The system asks once whether this script may look for devices in the network. A packet for all devices makes it ask now, and not while a step needs the keys."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
        try:
            sender.sendto(b"\0", ("224.0.0.251", 5353))
        except OSError as error:
            print(f"  the network before the question: {error}", flush=True)
    for _ in range(40):
        if answer_system():
            return time.sleep(1)
        time.sleep(0.2)
    print("  the system does not ask about the network", flush=True)


def named(event, /, **fields):
    """An event of a peer."""
    return lambda e: e.get("ev") == event and all(e.get(key) == value for key, value in fields.items())


def deletions(peer, *texts):
    """Says which of these texts have been deleted on a peer from now on. A code that an earlier step left there goes by itself after three minutes."""
    ids = {c["id"]: c["text"] for c in history_ids(peer) if c.get("text") in texts}
    return lambda: sorted(ids[e["id"]] for e in peer.events[peer.cursor:] if e.get("ev") == "deleted" and e["id"] in ids)


def plain(text):
    """On one line, and without the special spaces of dates."""
    return " ".join(text.replace("\u2060", "").split())


# ---------------------------------------------------------------------- the desktop

class Box:
    """Something with a place on the screen."""

    def __init__(self, fields):
        self.__dict__.update(fields)
        self.left, self.top, self.width, self.height = self.rect

    center = property(lambda self: [self.left + self.width / 2, self.top + self.height / 2])

    def holds(self, point):
        return self.left <= point[0] < self.left + self.width and self.top <= point[1] < self.top + self.height


class Window(Box):
    def __repr__(self):
        return f"<{self.app} '{self.title}' {[round(v) for v in self.rect]}>"


class Element(Box):
    """A control as it was when it was read."""

    def __init__(self, fields, window):
        super().__init__(fields)
        self.window = window or self
        self.name = plain(self.title or self.label or self.value)

    def __repr__(self):
        value = plain(self.value)
        flags = "".join(flag for flag, on in ((" off", not self.enabled), (" selected", self.selected), (" focus", self.focused)) if on)
        return f"{self.role} [{self.id}] '{self.name}'{f' = {value}' if value not in ('', self.name) else ''} {[round(v) for v in self.rect]}{flags}"


class Desktop:
    """mac_desktop.swift, which does what Python cannot: windows, Accessibility, keys, the mouse and the clipboard."""

    def start(self, program):
        self.program = str(program)
        self.number, self.turn = 0, threading.Lock()
        self.connect()

    def connect(self):
        self.process = subprocess.Popen([self.program], stdin=subprocess.PIPE, stdout=subprocess.PIPE, encoding="utf-8")
        self.answers = answers = queue.Queue()
        threading.Thread(target=lambda lines: [answers.put(json.loads(line)) for line in lines], args=(self.process.stdout,), daemon=True).start()

    def __call__(self, do, timeout=20, **fields):
        with self.turn:
            if self.process.poll() is not None:
                print("  mac_desktop is started again", flush=True)
                self.connect()
            self.number += 1
            self.process.stdin.write(json.dumps({"do": do, "number": self.number, **fields}) + "\n")
            self.process.stdin.flush()
            deadline, answer = time.monotonic() + timeout, {}
            while answer.get("number") != self.number:
                try:
                    answer = self.answers.get(timeout=max(0.01, deadline - time.monotonic()))
                except queue.Empty:
                    raise AssertionError(f"no answer to {do} within {timeout} s") from None
        if "error" in answer:
            raise AssertionError(f"{do}: {answer['error']}")
        return answer["ok"]

    def windows(self):
        """Everything on the screen, front to back."""
        return [Window(fields) for fields in self("windows")]

    def elements(self, pid, menuBar=False):
        """All controls of an app in the order of their tree. Each knows the window it is in."""
        window, out = None, []
        for fields in self("elements", pid=pid, menuBar=menuBar):
            element = Element(fields, window)
            if element.depth == 1:
                window = element.window = element
            out.append(element)
        return out

    def text(self):
        """The text on the clipboard. Not while a list is open: it notices who asks."""
        return self("clipboard", read=True).get("text")


desktop = Desktop()


def keys(*chords, gap=0.12, lead=0.05):
    """keys("cmd+a", "delete"), with so many seconds between two keys, and between ⌘ and what follows it."""
    desktop("keys", chords=chords, gap=gap, lead=lead)


def keep(*names):
    """These modifier keys stay down until this comes again without them."""
    desktop("keep", holding=names)


def click(point, right=False, holding=(), count=1):
    desktop("click", at=point, right=right, holding=holding, count=count)


def park():
    """The mouse out of the way: a notice waits while it is over it."""
    desktop("move", at=[20, 400])


def in_front(pid):
    return desktop("state")["frontPid"] == pid


def bring_to_front(pid):
    def look():
        desktop("front", pid=pid)
        return in_front(pid)
    wait("the program in front", look, 20, step=0.3)


def running(bundle):
    return desktop("running", bundle=bundle)


def window_at(point):
    """The window in front at this place. Some windows of the system lie over the whole screen and let clicks through."""
    system = "Dock", "Window Server", "Notification Center", "Control Center"
    window = next((w for w in desktop.windows() if w.holds(point) and w.app not in system), None)
    assert window, f"no window at {point}"
    return window


def end_program(bundle):
    """Without asking, so only where nobody has something open in it. The system may start it again at once."""
    assert ON_RUNNER

    def look():
        for pid in running(bundle):
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        return not running(bundle)
    wait(f"end of {bundle}", look, 20, step=0.3)


def capture(file, *options):
    subprocess.run(["screencapture", "-x", *options, str(file)], check=True, timeout=20, capture_output=True)


def picture(name, **what):
    """A picture to copy or to send, with lines of text or a QR code."""
    path = Path(tempfile.mkdtemp(prefix="nearclip-picture-"), f"{name}.png")
    desktop("draw", path=str(path), **what)
    return path


def page_picture(title):
    """The picture of a page as the devices keep it, for a command of a peer."""
    png = picture("Page", width=640, height=336, lines=[title])
    jpeg = png.with_suffix(".jpg")
    subprocess.run(["sips", "-s", "format", "jpeg", str(png), "--out", str(jpeg)], check=True, timeout=30, capture_output=True)
    return base64.b64encode(jpeg.read_bytes()).decode()


class Reader:
    """A program that reads the clipboard every time it changes, as clipboard managers do."""

    def __enter__(self):
        self.process = subprocess.Popen([desktop.program, "reader"], stdout=subprocess.PIPE, encoding="utf-8")
        return self

    def __exit__(self, *_):
        self.process.terminate()
        print("  the other program", *self.process.communicate(timeout=10)[0].splitlines(), sep="\n    ", flush=True)


class SecondDisplay:
    """One more display for as long as it is needed: "right" of the main one, "below" it or to its "left"."""
    program = None

    def __init__(self, where):
        self.where = where

    def __enter__(self):
        self.process = subprocess.Popen([self.program, "1400", "900", self.where], stdout=subprocess.PIPE, encoding="utf-8")
        self.main, self.second = (Box({"rect": rect}) for rect in json.loads(self.process.stdout.readline()))
        return self

    def __exit__(self, *_):
        self.process.kill()
        self.process.wait(10)
        time.sleep(3)


# ---------------------------------------------------------------------- programs to copy from and paste into

def choose(pid, *titles):
    """Clicks an entry of the menu bar of a program, and then what opens. Returns the places."""
    places = []
    for n, title in enumerate(titles):
        role = "MenuItem" if n else "MenuBarItem"
        entry = wait(f"'{title}' in the menus", lambda: next((e for e in desktop.elements(pid, menuBar=True) if e.role == role and e.title == title and e.height > 0), None))
        time.sleep(0.3)
        click(entry.center)
        places.append(entry.center)
    return places


class Program:
    """Another program, in front. It ends when a step is through with it."""
    bundle = None

    def __exit__(self, error, *_):
        if error:
            Program.witness()
        end_program(self.bundle)

    in_front = property(lambda self: in_front(self.pid))


class Document(Program):
    """A file that is open in a program of the system."""
    program = None

    def __enter__(self):
        # Fresh: without the windows of the last time.
        subprocess.run(["open", "-F", "-a", self.program, str(self.path)], check=True, timeout=60)
        self.pid = wait(self.program, lambda: next(iter(running(self.bundle)), None), 30)
        wait(f"window of {self.path.name}", lambda: any(e.role == "Window" and self.path.stem in e.title for e in desktop.elements(self.pid)), 30)
        self.focus()
        return self

    def focus(self):
        bring_to_front(self.pid)


class TextEdit(Document):
    program, bundle = "TextEdit", "com.apple.TextEdit"

    def __init__(self, lines=(), formatted=False):
        self.lines = lines
        self.path = Path(tempfile.mkdtemp(prefix="nearclip-text-"), "Notes.rtf" if formatted else "Notes.txt")
        self.path.write_text(r"{\rtf1\ansi}" if formatted else "".join(line + "\n" for line in lines), "utf-8")

    def area(self):
        return next((e for e in desktop.elements(self.pid) if e.role == "TextArea"), None)

    def focus(self):
        """In front, with the cursor behind the text."""
        super().focus()
        area = wait("text area", self.area)
        click([area.left + 60, area.top + area.height / 2])
        keys("cmd+down")

    def spread(self):
        """Over nearly the whole screen, also below the history along its lower edge."""
        window = next(e for e in desktop.elements(self.pid) if e.role == "Window")
        desktop("set", n=window.n, attribute="AXPosition", to=[140, 40])
        desktop("set", n=window.n, attribute="AXSize", to=[1000, desktop("state")["screen"][1] - 50])
        self.focus()

    def copy(self, line):
        """Selects one of its lines and copies it."""
        keys("cmd+up", *["down"] * line, "shift+cmd+right", "cmd+c", gap=0.05)

    def collect(self, app, rest=0):
        """Copies its lines one after another into the list that is open, with a rest after each."""
        for n in range(len(self.lines)):
            self.copy(n)
            app.listed("> " + self.lines[0], *self.lines[1:n + 1])
            time.sleep(rest)
        keys("cmd+down")

    def written(self):
        """What follows the lines it was opened with."""
        return self.area().value[sum(len(line) + 1 for line in self.lines):]


class Preview(Document):
    program, bundle = "Preview", "com.apple.Preview"

    def __init__(self, path):
        self.path = path

    def copy(self):
        self.focus()
        keys("cmd+a", "cmd+c")


class Page(Program):
    """A page with a form in a browser. It tells what is in its fields and what was pasted. A click anywhere goes to its first field."""
    HTML = """<!doctype html><meta charset=utf-8><title>Nearclip form</title>
<style>body{font:18px sans-serif;margin:20px} input,textarea,#note{display:block;width:60%;margin:4px 0 12px;padding:5px;font-size:18px;border:1px solid gray}</style>
Name <input id=a> Phone <input id=b KIND> Address <input id=c> Message <textarea id=d rows=2></textarea> Note <div id=note contenteditable></div>
<script>
const fields = [a, b, c, d], pasted = [], log = [], [place, reads] = location.search.slice(1).split("&"), first = document.getElementById(place);
let count = 0;
VALUES.forEach((value, i) => fields[i].value = value);
const tell = () => fetch("/", {method: "POST", body: JSON.stringify(
  {count: ++count, fields: fields.map(field => field.value), pasted, log, focus: document.hasFocus() && document.activeElement == first})});
for (const kind of ["keydown", "paste", "input", "focus", "blur"])
  addEventListener(kind, e => { log.push([Date.now(), kind + (e.key ? " " + e.key : ""), e.target.id || ""]); tell(); }, true);
onmousedown = e => { e.preventDefault(); first.focus(); tell(); };
if (reads) document.addEventListener("paste", async e => {
  const file = e.clipboardData.files[0], place = pasted.push(e.clipboardData.getData("text/plain")) - 1;
  if (file) { const picture = await createImageBitmap(file); pasted[place] = picture.width + "×" + picture.height; }
  tell();
});
const work = ms => { for (const end = Date.now() + ms; Date.now() < end;); };
// Chrome looks at the clipboard once the page has seen the key, and tells the page to paste when that is through with other things.
if (BUSY) addEventListener("keydown", e => { if (e.metaKey && e.key == "v") { setTimeout(() => work(700)); work(200); } });
tell();
</script>"""
    BUNDLES = {"Google Chrome": "com.google.Chrome", "Safari": "com.apple.Safari"}

    def __init__(self, browser, values=(), first="a", reads=True, secret=False, busy=False):
        """reads: it looks at what is pasted itself, before the browser puts it into the field, as many pages do. secret: its second field is one for a password.
        busy: it always has something else to do first when something is pasted."""
        self.browser, self.values, self.first, self.reads, self.secret, self.busy, self.state = browser, values, first, reads, secret, busy, None
        self.bundle = self.BUNDLES[browser]

    def __enter__(self):
        page = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                self.send_response(200)
                self.send_header("content-type", "text/html")
                self.end_headers()
                self.wfile.write(page.HTML.replace("VALUES", json.dumps(page.values)).replace("KIND", "type=password" if page.secret else "").replace("BUSY", str(page.busy).lower()).encode())

            def do_POST(self):
                state = json.loads(self.rfile.read(int(self.headers["content-length"])))
                if page.state is None or state["count"] > page.state["count"]:
                    page.state = state
                self.send_response(204)
                self.end_headers()

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        # Not behind a #, for which Safari gives the field the focus by itself, but no cursor.
        address = f"http://127.0.0.1:{self.server.server_port}/?{self.first}{'&reads' if self.reads else ''}"
        if self.browser == "Safari":
            subprocess.run(["open", "-F", "-a", "Safari", address], check=True, timeout=60)
        else:
            profile = tempfile.mkdtemp(prefix="nearclip-browser-")
            # It would look for devices to cast to, and the system asks about that.
            subprocess.Popen([f"/Applications/{self.browser}.app/Contents/MacOS/{self.browser}", "--no-first-run", "--no-default-browser-check", "--use-mock-keychain",
                              "--disable-search-engine-choice-screen", "--disable-features=MediaRouter", f"--user-data-dir={profile}", address],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        wait(f"page in {self.browser}", lambda: self.state, 60)
        self.pid = wait(self.browser, lambda: next(iter(running(self.bundle)), None))
        self.focus()
        return self

    def __exit__(self, *error):
        super().__exit__(*error)
        self.server.shutdown()

    def focus(self):
        """In front, with the cursor in the first field."""

        def look():
            # Another program that is still starting can come before it, and would get the click.
            bring_to_front(self.pid)
            window = max((w for w in desktop.windows() if w.pid == self.pid), key=lambda w: w.width * w.height)
            click([window.left + window.width * 0.4, window.top + window.height * 0.7])
            time.sleep(0.4)
            return self.state["focus"]
        wait(f"cursor in the page in {self.browser}", look, 15)
        # A click is a paste too, for a second. Here it has to be the keys.
        time.sleep(1)

    fields = property(lambda self: self.state["fields"])
    pasted = property(lambda self: self.state["pasted"])

    def filled(self, count):
        """Whether there is a text in each of the first fields. A person looks at that before going on."""
        try:
            return wait(f"text in field {count}", lambda: all(self.fields[:count]), 5)
        except AssertionError:
            return False

    def has(self, app, wanted, found):
        """Whether everything arrived. If not, it prints what happened in the page and what Nearclip was asked for, by the clock. Otherwise how much time there was
        from when a text was in its field until the next item took its place on the clipboard."""
        events = sorted([(at, f"{what} {where}".strip()) for at, what, where in self.state["log"]] + app.requests())
        start = next((at for at, what in events if what.startswith("keydown Meta")), events[0][0]) - 2000
        if found == wanted:
            after, spare = None, []
            for at, what in events:
                if at < start:
                    continue
                if what.startswith("input"):
                    after = at
                elif "offers item" in what and after:
                    spare.append(at - after)
                    after = None
            print(f"  {self.browser}: the next item came {', '.join(map(str, spare))} ms after a text was in its field", flush=True)
            return True
        print(f"  {self.browser} has {found}, and not {wanted}. The page was given {self.pasted}", *(f"{at - start:7} {what}" for at, what in events if at >= start), sep="\n  ", flush=True)
        return False


class Share:
    """Another program that shares something, and the window of Nearclip for it. That one is an extension, which the system runs in a process of its own."""
    EXTENSION = "studio.ivlis.nearclip.share"
    # How often the system lost its window.
    missed = 0

    def __init__(self, *what, window="560x440", loses=None):
        """`loses`: how the program misses the first window, see mac_desktop.swift."""
        self.command, self.window, self.loses = [desktop.program, "share", self.EXTENSION, *map(str, what)], window, loses

    def start(self):
        environment = os.environ | {"WINDOW": self.window} | ({"LOSES": self.loses} if self.loses else {})
        self.others = self.extensions()
        self.process = subprocess.Popen(self.command, env=environment, stdout=subprocess.PIPE, encoding="utf-8")

    def __enter__(self):
        if self.loses:
            self.start()
            return self
        for is_last in (False, True):
            self.start()
            try:
                self.expect("share.cancel", 10)
                break
            except AssertionError as error:
                # The extension runs, but the system has lost its window, as in the step sharing-lost.
                Share.missed += 1
                told = self.process.stdout.read().strip() if self.process.poll() is not None else "nothing"
                print(f"  no window of the extension. The program is told: {told}", flush=True)
                self.print_log()
                self.__exit__(error if is_last else None)
                if is_last:
                    raise
        return self

    def __exit__(self, error, *_):
        if error:
            print("  the program and the extension show:", *self.elements(), sep="\n    ", flush=True)
            if self.process.poll() is not None and not self.process.stdout.closed:
                print("  the program has ended:", self.process.stdout.read().strip(), flush=True)
            Program.witness()
        self.process.kill()

    def print_log(self):
        """What the system noted about the program and the extension."""
        about = f'process IN {{"NearclipShare", "mac_desktop"}} OR eventMessage CONTAINS "{self.EXTENSION}"'
        lines = subprocess.run(["log", "show", "--last", "20s", "--style", "compact", "--predicate", about], capture_output=True, text=True, timeout=90).stdout.splitlines()
        print("  The system says:", *(line[:300] for line in lines[-80:]), sep="\n    ", flush=True)

    def extensions(self):
        return [int(pid) for pid in subprocess.run(["pgrep", "-x", "NearclipShare"], capture_output=True, text=True, timeout=20).stdout.split()]

    def elements(self):
        """What both of them show: the window of the extension can be listed under either."""
        return [e for pid in (self.process.pid, *self.extensions()) for e in desktop.elements(pid)]

    def expect(self, id, timeout=20):
        return wait(f"control {id} of the extension", lambda: next((e for e in self.elements() if e.id == id), None), timeout)

    def ready(self):
        """It knows the devices and can send."""
        wait("button that sends", lambda: next((e for e in self.elements() if e.id == "share.send" and e.enabled), None), 60)
        self.fits()

    def fits(self):
        """Its window is as large as what is in it, from the logo at the top to the buttons at the bottom. When it has not followed a change, it is no longer in
        the middle of the window of the program."""
        margins, middle = [], []

        def look():
            elements = self.elements()
            frame = next(e for e in elements if e.role == "Group")
            logo, send = next(e for e in elements if e.role == "Image"), next(e for e in elements if e.id == "share.send")
            margins[:] = (logo.left - frame.left, logo.top - frame.top, frame.left + frame.width - send.left - send.width, frame.top + frame.height - send.top - send.height)
            middle[:] = [frame.center[1] - frame.window.center[1]]
            return all(abs(margin - 18) <= 2 for margin in margins) and (self.window != "560x440" or abs(middle[0]) <= 2)
        try:
            wait("window that fits", look, 5)
        except AssertionError:
            raise AssertionError(f"the window does not fit what is in it: the margins are {margins}, and it is {middle} below the middle") from None

    def picked(self):
        """The devices with a check mark."""
        return [e.name for e in self.elements() if e.id in ("share.all", "share.device") and e.value == "1"]

    def pick(self, name):
        """Clicks the row of a device, or of all of them, which leaves only that one picked when all were."""
        click(next(e for e in self.elements() if e.id in ("share.all", "share.device") and e.name.startswith(name)).center)
        wait(f"check mark at {name}", lambda: len(self.picked()) == 1 and self.picked()[0].startswith(name))

    def shot(self, run, name):
        # The window moves to its new size.
        time.sleep(0.4)
        capture(run.shots / f"{name}.png", "-o", "-l", str(window_at(self.expect("share.preview").center).id))
        run.screen(f"{name}-screen")

    def ended(self, how):
        said = self.process.communicate(timeout=20)[0].strip()
        assert said == how, f"the program says: {said}"

    def hears(self):
        """What a program without the window is told when the extension has given up, or None."""
        extension, started = wait("extension", lambda: next((pid for pid in self.extensions() if pid not in self.others), None), 20), time.monotonic()
        if self.loses == "deaf":
            time.sleep(2)
            click(self.expect("again").center)
            time.sleep(0.5)
            print(f"  a click on the program now: '{self.expect('again').name}'", flush=True)
        wait("end of the extension", lambda: extension not in self.extensions())
        ended = time.monotonic() - started
        try:
            told = wait("program that is told", lambda: next((e.name for e in desktop.elements(self.process.pid) if e.id == "again" and e.name.startswith("not")), None))
        except AssertionError:
            told = None
            self.print_log()
        print(f"  the extension ended after {ended:.1f} s, and the program is told: {told}", flush=True)
        return told


# ---------------------------------------------------------------------- the app

class App:
    """The app with a state folder, settings and a port of its own, and also with a clipboard of its own when it gets a name for it. On a runner it is worked by
    hand. Where somebody else has the mouse and the keys, Accessibility presses its buttons."""

    def __init__(self, path, shots, board=None):
        self.path, self.shots, self.board = path, shots, board
        self.bundle = plistlib.loads((path / "Contents/Info.plist").read_bytes())["CFBundleIdentifier"]
        self.folder = Path(tempfile.mkdtemp(prefix="nearclip-app-"))
        self.ticket, self.log, self.queue_log, self.env = self.folder / "ticket.txt", self.folder / "app.log", self.folder / "queue.log", {}
        self.port, self.suite = free_port(), f"studio.ivlis.nearclip.acceptance.{self.folder.name}"
        self.process = self.pid = None
        # How often it had to be killed.
        self.hung = 0
        subprocess.run(["defaults", "write", self.suite, "onboardingDone", "-bool", "true"], check=True, timeout=20)

    def start(self, language="en", dark=False, show="none", trusted=True):
        """Started from here it may control the computer, like the shell of the runner. Opened as from Finder (not trusted) it may not."""
        self.stop()
        self.texts = {key: entry.get("localizations", {}).get(language, {}).get("stringUnit", {}).get("value", key) for key, entry in CATALOG.items()}
        env = {"NC_STATE_DIR": str(self.folder / "state"), "NC_PORT": str(self.port), "NC_DEFAULTS_SUITE": self.suite, "NC_TICKET_FILE": str(self.ticket), "NC_SHOW": show}
        env |= {"NC_QUEUE_LOG": str(self.queue_log), **self.env}
        if self.board:
            env["NC_PASTEBOARD"] = self.board
        arguments = ["-AppleLanguages", f"({language})", "-AppleLocale", LOCALES[language]]
        if ON_RUNNER:
            subprocess.run(["osascript", "-e", f'tell application "System Events" to tell appearance preferences to set dark mode to {str(dark).lower()}'], check=True, timeout=30)
        else:
            env["NC_DARK"] = "1" if dark else "0"
        if trusted:
            with open(self.log, "a") as log:
                # With the priorities of an app: what a shell starts gets its timers late.
                self.process = subprocess.Popen(["taskpolicy", "-a", str(self.path / "Contents/MacOS/Nearclip"), *arguments], env=os.environ | env, stdout=log, stderr=log)
            self.pid = self.process.pid
        else:
            given = [part for name, value in env.items() for part in ("--env", f"{name}={value}")]
            subprocess.run(["open", "-n", "-g", "-a", str(self.path), *given, "--args", *arguments], check=True, timeout=60)
            self.process, self.pid = None, wait("start of the app", self.listener, 30)
        wait("start of the app", self.listens, 30)

    def listens(self):
        with socket.socket() as s:
            return s.connect_ex(("127.0.0.1", self.port)) == 0

    def listener(self):
        """The process that has its port, because there can be two of the app."""
        found = subprocess.run(["lsof", "-nP", f"-iTCP:{self.port}", "-sTCP:LISTEN", "-t"], capture_output=True, text=True, timeout=20).stdout.split()
        return int(found[0]) if found else None

    def requests(self):
        """What the list for pasting in order was asked for and made of it, with the times."""
        lines = self.queue_log.read_text("utf-8").splitlines() if self.queue_log.exists() else []
        return [(int(at), "Nearclip " + what) for at, what in (line.split(" ", 1) for line in lines)]

    @property
    def running(self):
        if self.process:
            return self.process.poll() is None
        try:
            return self.pid is not None and os.kill(self.pid, 0) is None
        except ProcessLookupError:
            return False

    def stop(self):
        if not self.running:
            return
        # It does not quit while a menu is open.
        if self.entries():
            self.close_menu()
        desktop("quit", pid=self.pid)
        try:
            self.ended()
        except AssertionError:
            print("  the app did not quit", flush=True)
            self.hung += 1
            subprocess.run(["sample", str(self.pid), "1", "-file", str(self.shots / f"FAIL-quit-{self.pid}.txt")], capture_output=True, timeout=60)
            os.kill(self.pid, signal.SIGKILL)
            self.ended()

    def ended(self):
        wait("end of the app", lambda: not self.running)

    def text(self, key, *arguments):
        """What the app says for a key of the catalog."""
        left = iter(arguments)
        return plain(re.sub(r"%(?:(\d)\$)?(?:@|lld)", lambda m: str(arguments[int(m[1]) - 1] if m[1] else next(left)), self.texts[key]))

    # What it shows

    def windows(self):
        """Its windows, front to back, without the icon in the menu bar."""
        return [w for w in desktop.windows() if w.pid == self.pid and w.height > 40]

    def still(self):
        """Its windows once they no longer move or fade."""
        seen = [None]

        def look():
            seen.append([(w.id, w.rect, w.alpha) for w in self.windows()])
            return seen[-1] and seen[-1] == seen[-2] and all(alpha == 1 for *_, alpha in seen[-1])
        wait("window that stands still", look, step=0.15)
        return self.windows()

    def shows(self, window):
        return any(w.id == window.id for w in self.windows())

    def gone(self, window, timeout=10):
        wait(f"end of {window}", lambda: not self.shows(window), timeout)

    def elements(self):
        return desktop.elements(self.pid)

    def find(self, id=None, name=None, role=None):
        """The first control with this identifier, text and role."""
        return next((e for e in self.elements() if (id is None or e.id == id) and (name is None or e.name == name) and (role is None or e.role == role)), None)

    def expect(self, id=None, name=None, role=None, timeout=10):
        return wait(f"control {id or name or role}", lambda: self.find(id, name, role), timeout)

    def saying(self, key, *arguments, timeout=10):
        """The first control with this text of the catalog in it."""
        text = self.text(key, *arguments)
        return wait(f"'{text}'", lambda: next((e for e in self.elements() if text in e.name), None), timeout)

    def window(self, title=None, holding=None):
        """The window with this title or with this control in it."""
        def look():
            element = next((e.window for e in self.elements() if e.depth == 1 and e.title == title or holding and e.id == holding), None)
            return element and next((w for w in self.windows() if max(abs(a - b) for a, b in zip(w.rect, element.rect)) < 2), None)
        return wait(f"window '{title or holding}'", look)

    def click(self, target, right=False, holding=(), count=1):
        """Clicks a control, given as it is or by its identifier."""
        element = self.expect(target) if isinstance(target, str) else target
        if self.board:
            return desktop("act", n=element.n, action="AXShowMenu" if right else "AXPress")
        self.click_by_hand(element, right, holding, count)

    def click_by_hand(self, element, right=False, holding=(), count=1):
        top = window_at(element.center)
        if top.pid != self.pid and answer_system():
            time.sleep(0.5)
            top = window_at(element.center)
        assert top.pid == self.pid, f"{element} is covered by {top}"
        click(element.center, right, holding, count)

    def press(self, key, *arguments):
        """Clicks the button with this text."""
        self.click(self.expect(name=self.text(key, *arguments), role="Button"))

    def set(self, **settings):
        """Changes stored settings for the next start. None: as if they had never been touched."""
        for key, value in settings.items():
            if value is None:
                subprocess.run(["defaults", "delete", self.suite, key], capture_output=True, timeout=20)
            else:
                kind = "-bool" if isinstance(value, bool) else "-string"
                subprocess.run(["defaults", "write", self.suite, key, kind, str(value).lower() if kind == "-bool" else value], check=True, timeout=20)

    def shot(self, name, *windows):
        """Pictures of these windows, or of all it shows, each without what is behind it."""
        still = self.still()
        for n, window in enumerate(windows or still):
            capture(self.shots / f"{name}{f'-{n + 1}' if n else ''}.png", "-o", "-l", str(window.id))

    # Menus

    def entries(self):
        """The entries of the open menu by their titles."""
        return {e.title: e for e in self.elements() if e.role == "MenuItem" and e.title and e.height > 0}

    def menu(self, target):
        """Opens the menu of a row, with a right click, or of a button."""
        for _ in range(3):
            # On macOS 15 and 26 the menu of a button does not open for Accessibility.
            if ON_RUNNER and target.role != "Button":
                self.click_by_hand(target)
            else:
                self.click(target, right=target.role == "Button")
            try:
                return wait("menu", self.entries, 2)
            except AssertionError:
                continue  # Another menu was still closing.
        raise AssertionError(f"no menu of {target}")

    # What stands under "More" in the menu of an item.
    MORE = ("View larger", "Copy as plain text", "Copy without tracking", "Show QR code", "Move to folder", "Add keywords…", "Edit keywords…", "Set shortcut…", "Change shortcut…",
            "Remove shortcut", "Select", "Split and paste in order (%@)", "Show what was copied around it", "Take back from all devices")

    def choose(self, *titles):
        """Clicks entries of the open menu: one, or a submenu and then what is in it. Accessibility reaches what is in it at once."""
        def click_entry(title):
            entry = wait(f"entry '{title}'", lambda: next((e for e in self.elements() if e.role == "MenuItem" and e.title == title and (e.height > 0 or self.board)), None))
            time.sleep(0.25)
            self.click(entry)
        if any(re.fullmatch(re.escape(plain(self.texts[key])).replace("%@", ".+"), titles[0]) for key in self.MORE):
            titles = self.text("More"), *titles
        for title in titles[:-1] if not self.board else ():
            self.open_submenu(lambda: click_entry(title))
        click_entry(titles[-1])
        self.menu_closed()

    def open_submenu(self, click_entry):
        """Until its window is there and stays: the pointer opens it as well, and then the click closes it again. Accessibility says where its entries are in both cases."""
        menus = {w.id for w in self.windows()}
        for _ in range(4):
            click_entry()
            try:
                wait("submenu", lambda: any(w.id not in menus for w in self.windows()), 2)
            except AssertionError:
                continue
            if any(w.id not in menus for w in self.still()):
                return
        raise AssertionError("the submenu does not open")

    def close_menu(self):
        if self.board:
            desktop("act", n=self.expect(role="Menu").n, action="AXCancel")
        else:
            keys("esc")
        self.menu_closed()

    def menu_closed(self):
        wait("end of the menu", lambda: not self.entries())
        time.sleep(0.2)

    # The history

    def history(self):
        """Opens it with its shortcut."""
        keys("ctrl+cmd+v")
        self.typing_in("history.search")
        return self.window(holding="history.scope")

    def typing_in(self, id):
        """Waits for the cursor in this field."""
        wait(f"cursor in {id}", lambda: any(e.id == id and e.focused for e in self.elements()))

    def rows(self):
        """The items of the history that are in view."""
        return [e for e in self.elements() if e.role == "Button" and e.width > 300]

    def row(self, text):
        """The item that starts like this."""
        return wait(f"item '{text}'", lambda: next((e for e in self.rows() if e.name.startswith(text)), None))

    def lost(self, text):
        """The history no longer has this item."""
        wait(f"history without '{text}'", lambda: self.find("history.scope") and not any(e.name.startswith(text) for e in self.rows()))

    def clip_card(self, text):
        """The card of an item in the row along the bottom of the screen. It begins with where the item is from."""
        return wait(f"card with '{text}'", lambda: next((e for e in self.elements() if e.id == "history.card" and text in e.name), None))

    # The card for pasting in order

    def card(self):
        return self.window(self.text("Paste in order"))

    def collect(self, texts):
        """Opens a list and copies these texts into it, as quickly as it takes them."""
        keys("ctrl+cmd+c")
        card = self.card()
        for n, text in enumerate(texts):
            # The key belongs to the copy: without one, a change shortly after an item was put there is the answer of another program to it.
            keys("right")
            desktop("copy", text=text)
            self.expect(name=self.text("%@ of %@ pasted", 0, n + 1))
        return card

    def listed(self, *rows):
        """Waits until these are the rows of the card: "✓ pasted", "> next", "later"."""
        title, done, shown = self.text("Paste in order"), self.text("Done"), []

        def look():
            found = sorted((e for e in self.elements() if e.role == "Button" and e.window.title == title and e.width > 200), key=lambda e: e.top)
            shown[:] = [("✓ " if e.value == done else "> " if e.selected else "") + e.name for e in found]
            return len(shown) == len(rows) and all(a[:2] == b[:2] and b[2:] in a if b[:2] in ("✓ ", "> ") else a[:2] not in ("✓ ", "> ") and b in a for a, b in zip(shown, rows))
        try:
            wait("rows", look)
        except AssertionError:
            raise AssertionError(f"the card shows {shown}, and not {list(rows)}") from None

    def finished(self, card):
        """"All pasted" shows for a moment, then the card goes."""
        self.saying("All pasted", timeout=4)
        self.gone(card, 5)


def is_signed(app):
    """Whether it is signed like a release, and not only for this computer."""
    return re.search(r"TeamIdentifier=\w{10}", subprocess.run(["codesign", "-dv", str(app)], capture_output=True, text=True, timeout=30).stderr) is not None


class Run:
    def __init__(self, path, cli, shots, newer=None):
        self.path, self.cli, self.shots, self.newer = path, cli, shots, newer
        self.app = App(path, shots)
        self.peers, self.failures, self.copies = [], [], 0
        # The apps that are only looked at, by language, each with its devices.
        self.shown = {}

    def peer(self, name, platform):
        return Peer("swift", f"{shlex.quote(str(self.cli))} --platform {platform}", name)

    def begin(self, trusted=True):
        """A fresh start of the app on a tidy desktop, connected to the other devices."""
        for bundle in (TextEdit.bundle, Preview.bundle, *Page.BUNDLES.values()):
            end_program(bundle)
        # What a step that failed has left on top of the history.
        for clip in history_ids(self.phone) if self.peers else ():
            if clip.get("pinned"):
                self.phone.send(cmd="delete", id=clip["id"])
        for peer in self.peers:
            peer.mark()
        self.app.start(trusted=trusted)
        for peer in self.peers:
            peer.expect("the app", named("peer_up", id=self.id), timeout=30)
        # Both sides can dial at the same moment. Then one of the two connections is dropped, and a text that was sent on it comes as an old one.
        time.sleep(0.5)
        for _ in range(0 if trusted else 15):
            if answer_system():
                break
            time.sleep(0.2)
        park()
        return self.app

    def copy(self):
        """A text of its own that another program copied. It has reached the phone."""
        self.copies += 1
        text = f"Copied before, {self.copies}"
        self.phone.mark()
        desktop("copy", text=text)
        self.phone.expect(f"copy of '{text}'", is_clip(text=text))
        return text

    def receive(self, peer, text, **fields):
        """A text copied on another device arrives on this clipboard."""
        peer.send(cmd="send_text", text=text, **fields)
        # The same text can be there already, and two copies of one millisecond have no order.
        time.sleep(0.1)
        wait(f"'{text}' on the clipboard", lambda: desktop.text() == text)

    def sent(self):
        """What reached the phone since its last mark: texts, or the kind."""
        return [e.get("text", e.get("kind")) for e in self.phone.events[self.phone.cursor:] if e.get("ev") == "clip"]

    def screen(self, name):
        """The whole screen, where nobody's windows are on it."""
        if ON_RUNNER:
            capture(self.shots / f"{name}.png")

    def step(self, name, function, limit=300):
        started = time.monotonic()
        Program.witness = lambda: self.evidence(name)
        signal.alarm(limit)
        try:
            function()
            signal.alarm(0)
            print(f"PASS {name} ({time.monotonic() - started:.0f} s)", flush=True)
        except Exception as e:
            signal.alarm(60)
            print(f"FAIL {name} ({time.monotonic() - started:.0f} s): {e}", flush=True)
            traceback.print_exc()
            self.evidence(name)
        finally:
            signal.alarm(0)

    def evidence(self, name):
        """What was on the screen when a step failed. The first look counts: later the programs are gone."""
        if name in self.failures:
            return
        self.failures.append(name)
        try:
            self.look_around(name)
        except Exception:
            traceback.print_exc()

    def look_around(self, name):
        self.screen(f"FAIL-{name}")
        for peer in self.peers:
            print(f"  {peer.name} got:", *peer.events[peer.cursor:][-6:], sep="\n    ", flush=True)
        with open(self.shots / f"FAIL-{name}.txt", "w", encoding="utf-8") as file:
            for app in (self.app, *(shown[0] for shown in self.shown.values())):
                if app.running:
                    print("  shown:", app.windows(), flush=True)
                    print(*app.elements(), sep="\n", file=file)
            if ON_RUNNER:
                print("  in front:", desktop("state")["front"], flush=True)
                print("", *desktop.windows(), sep="\n", file=file)


# ---------------------------------------------------------------------- the steps

def looking_around(run):
    """What kind of desktop this is."""
    print(" ", *subprocess.run(["sw_vers"], capture_output=True, text=True, timeout=20).stdout.split(), flush=True)
    print(" ", desktop("state"), flush=True)
    print("  on the screen:", *desktop.windows(), sep="\n    ", flush=True)
    answer_system()
    run.screen("desktop")


def pairing(run):
    """A phone with the link of "Add Device", and a PC with a code and a click on Add."""
    app = run.app
    app.start(show="add")
    link = wait("link", lambda: app.ticket.exists() and app.ticket.read_text())
    app.shot("pairing-link")
    run.phone = run.peer("Pixel 9", "android")
    run.phone.send(cmd="pair_qr", uri=local_uri(link))
    run.phone.expect("paired", named("paired"))
    run.id = run.phone.expect("the app", named("peer_up"))["id"]
    run.peers.append(run.phone)
    run.begin()
    laptop = run.peer("Studio PC", "win")
    laptop.send(cmd="pair_code", host="127.0.0.1", port=app.port)
    code = " ".join(laptop.expect("code", named("pair_sas"))["sas"])
    wait("the same code", lambda: any(code in e.name for e in app.elements()))
    app.shot("pairing-code")
    app.press("Add")
    laptop.expect("paired", named("paired"))
    run.peers.append(laptop)


def pasting(run):
    """Three copies in TextEdit, then a form: paste, Tab, paste, Tab, paste. Step by step in Chrome, without waiting in Safari. The clipboard gets back what
    it held, and nothing of the list goes to the other devices or into the history a second time."""
    app, phone = run.begin(), run.phone
    for browser, lines in (("Google Chrome", PERSON), ("Safari", COMPANY)):
        before = run.copy()
        phone.mark()
        with Page(browser) as form, TextEdit(lines) as source:
            keys("ctrl+cmd+c")
            card = app.card()
            app.saying("Copy several things one after another. Each paste takes the next one.")
            app.shot("queue-empty", card)
            source.collect(app)
            app.expect(name=app.text("%@ of %@ pasted", 0, 3))
            types = desktop("clipboard")["types"]
            assert "org.nspasteboard.TransientType" in types, f"clipboard managers would keep the next item: {types}"
            park()
            app.shot("queue", card)
            run.screen(f"queue-{browser}")
            form.focus()
            if browser == "Safari":
                keys("cmd+v", "tab", "cmd+v", "tab", "cmd+v", gap=0.2)
            else:
                for n in range(3):
                    keys("cmd+v")
                    app.expect(name=app.text("%@ of %@ pasted", n + 1, 3))
                    form.filled(n + 1)
                    keys("tab")
            app.saying("All pasted", timeout=4)
            app.shot("queue-done", card)
            app.gone(card, 5)
            assert form.in_front, "the card took the focus"
            assert form.has(app, list(lines), form.fields[:3]), f"not everything arrived in {browser}"
            wait("the earlier text on the clipboard", lambda: desktop.text() == before)
        clips = [(e.get("text"), e.get("app")) for e in phone.events[phone.cursor:] if e.get("ev") == "clip"]
        assert clips == [(line, "TextEdit") for line in lines], f"sent: {clips}"
    app.history()
    names = [e.name for e in app.rows()]
    for line in (*PERSON, *COMPANY):
        assert [name.count("TextEdit") for name in names if name.startswith(line)] == [1], f"the history has {names}"


def clicking(run):
    """Copies from a form in Safari, pasted into TextEdit with the mouse on Edit > Paste."""
    app = run.begin()
    before = run.copy()
    with TextEdit() as notes, Page("Safari", PERSON):
        keys("ctrl+cmd+c")
        card = app.card()
        for n in range(3):
            keys("cmd+a", "cmd+c")
            app.listed("> " + PERSON[0], *PERSON[1:n + 1])
            keys("tab")
        notes.focus()
        for n in range(3):
            if n:
                keys("return")
            choose(notes.pid, "Edit", "Paste")
            app.expect(name=app.text("%@ of %@ pasted", n + 1, 3))
        app.gone(card, 5)
        assert notes.written() == "\n".join(PERSON), notes.written()
        wait("the earlier text on the clipboard", lambda: desktop.text() == before)


def many(run, trusted):
    """Twelve lines pasted one right after the other: none is lost, and none comes twice."""
    app, lines, wrong = run.begin(trusted=trusted), [f"Line {n:02}" for n in range(1, 13)], []
    for browser in Page.BUNDLES:
        for _ in range(2):
            with Page(browser, first="d") as form:
                card = app.collect(lines)
                keys(*["cmd+v", "return"] * len(lines), gap=0.2)
                app.gone(card)
                arrived = form.has(app, lines, form.fields[3].splitlines())
            if arrived or form.pasted != lines:
                break
            # When Chrome is held up, ⌘V comes after a key that was pressed later. A person waits for the text.
            print(f"  every line was the right one, but Return came before ⌘V in {browser}: once more", flush=True)
        if not arrived:
            wrong.append(browser)
    assert not wrong, f"not everything arrived in {wrong}"


def fresh(run, trusted):
    """The first paste into a browser that has only just started is the slowest: it must not be lost either. Some pages read the text themselves first."""
    app, wrong = run.begin(trusted=trusted), []

    def paste(browser, reads):
        """Whether everything arrived, and how many milliseconds the browser was behind the keys."""
        card = app.collect(PERSON)
        with Page(browser, reads=reads) as form:
            start = time.time() * 1000
            keys("cmd+v", "tab", "cmd+v", "tab", "cmd+v", gap=0.25)
            try:
                app.gone(card)
            except AssertionError as stays:  # What happened in the page tells why.
                print(f"  {stays}", flush=True)
            arrived = form.has(app, list(PERSON), form.fields[:3])
            log = form.state["log"]
            behind, pressed = next((at for at, what, _ in log if what == "paste"), start) - start, None
            for at, what, _ in log:
                if what == "keydown Meta":
                    pressed = at
                elif what == "paste" and pressed:
                    behind = max(behind, at - pressed)
        if app.shows(card):
            arrived = False
            app.click("queue.end")
            app.gone(card)
        return arrived, behind

    for reads in (False, True):
        for browser in Page.BUNDLES:
            for _ in range(3):
                arrived, behind = paste(browser, reads)
                if arrived or behind < 500:
                    break
                # Nobody goes on before the text is there, but on a busy runner the keys here do.
                print(f"  {browser} was {behind:.0f} ms behind the keys, and the next ones were pressed already: once more", flush=True)
            if not arrived:
                wrong.append(f"{browser}{', which reads' if reads else ''}")
    assert not wrong, f"not everything arrived in {wrong}"


def busy(run, trusted):
    """A page that is busy when ⌘V comes: the browser is late to ask for the text, and the page has it another 0.7 s later. Until then the next item must not be there. The one who
    pastes waits for each text."""
    app, wrong = run.begin(trusted=trusted), []
    for browser in Page.BUNDLES:
        card = app.collect(PERSON)
        with Page(browser, busy=True) as form:
            for n in range(3):
                keys(*["tab"][:n], "cmd+v")
                if not form.filled(n + 1):
                    break
            if not form.has(app, list(PERSON), form.fields[:3]):
                wrong.append(browser)
        try:
            app.gone(card, 5)
        except AssertionError:
            # Not every paste has counted.
            app.click("queue.end")
            app.gone(card)
    assert not wrong, f"not everything arrived in {wrong}"


def rapid(run, trusted):
    """Whoever is quick gets the next item as well: V a moment after ⌘, V again and again with ⌘ held down, and Edit > Paste twice in a row. The keys here are quicker than
    fingers. When the runner is busy for 30 ms in that very moment, the item before is still on the clipboard, so what went wrong has a second try."""
    app = run.begin(trusted=trusted)

    def attempt():
        wrong = []

        def paste(what, items, work, found):
            """Pastes the items in one go and looks at what arrived."""
            card, start = app.collect(items), time.time() * 1000
            work()
            try:
                app.gone(card)
            except AssertionError as stays:
                print(f"  {stays}", flush=True)
            arrived = found()
            print(f"  {what}: {arrived}", *(f"{at - start:7.0f} {line}" for at, line in app.requests() if at >= start), sep="\n  ", flush=True)
            stays = app.shows(card)
            if stays:
                app.click("queue.end")
                app.gone(card)
            if stays or arrived != list(items):
                wrong.append(what)

        for browser in Page.BUNDLES:
            with Page(browser) as form:
                paste(f"a form in {browser}", PERSON, lambda: keys("cmd+v", "tab", "cmd+v", "tab", "cmd+v", gap=0.3), lambda: form.fields[:3])
                keys("shift+tab", "shift+tab")
                # In place of what is there. Tab selects that by itself.
                paste(f"V 30 ms after ⌘ in {browser}", COMPANY, lambda: keys("cmd+a", "cmd+v", "tab", "cmd+v", "tab", "cmd+v", gap=0.05, lead=0.03), lambda: form.fields[:3])
        with TextEdit() as notes:
            def lines():
                return notes.written().split("\n")

            # Each item ends with a line break of its own, since nothing is pressed in between.
            items = [fruit + "\n" for fruit in FRUITS]
            paste("V V V V with ⌘ held down", items, lambda: keys("cmd+v+v+v+v", gap=0.1), lambda: [line + "\n" for line in lines()[:-1]])
            keys("cmd+a", "delete")
            paste("⌘V four times", items, lambda: keys(*["cmd+v"] * 4, gap=0.1), lambda: [line + "\n" for line in lines()[:-1]])
            keys("cmd+a", "delete")

            def twice():
                places = choose(notes.pid, "Edit", "Paste")
                app.expect(name=app.text("%@ of %@ pasted", 1, 2))
                for place in places:
                    click(place)
                    time.sleep(0.2)
            paste("Edit > Paste twice in a row", items[:2], twice, lambda: [line + "\n" for line in lines()[:-1]])
        return wrong

    wrong = attempt()
    if wrong:
        print(f"  not everything arrived: {wrong}. Once more", flush=True)
        again = attempt()
        wrong = [what for what in wrong if what in again]
    assert not wrong, f"not everything arrived, twice: {wrong}"


def secret(run, trusted):
    """A name, a password and an address, one after another into a form. In the field for the password the system hides the keys."""
    app, wrong = run.begin(trusted=trusted), []
    for browser in Page.BUNDLES:
        with Page(browser, secret=True) as form:
            card, items = app.collect((PERSON[0], PASSWORD, PERSON[2])), [PERSON[0], PASSWORD, PERSON[2]]
            # Slowly in the one, quickly in the other.
            keys("cmd+v", "tab", "cmd+v", "tab", "cmd+v", gap=0.4 if browser == "Safari" else 0.1)
            app.gone(card)
            if not form.has(app, items, form.fields[:3]):
                wrong.append(browser)
    assert not wrong, f"not everything arrived in {wrong}"


def arranging(run):
    """A list from the history in the order its items were picked. Its rows are dragged, clicked and removed with the mouse, and the card keeps its place."""
    app, phone = run.begin(), run.phone
    for text in ("Red", "Green", "Blue", "White"):
        run.receive(phone, text)
    history = app.history()
    picks = ("Blue", "Red", "Green", "White")
    for text in picks:
        app.click(app.row(text), holding=["cmd"])
    app.expect(name=app.text("%@ selected", 4))
    numbers = [app.row(text).value for text in picks]
    assert numbers == ["1", "2", "3", "4"], f"the rows show {numbers}"
    park()
    app.shot("picked", history)
    app.click("pick.queue")
    app.listed("> Blue", "Red", "Green", "White")
    card = app.card()

    def row(text):
        return next(e for e in app.elements() if e.role == "Button" and e.window.title == app.text("Paste in order") and e.width > 200 and text in e.name)
    desktop("drag", at=row("Green").center, to=[row("Blue").center[0], row("Blue").top + 6])
    app.listed("> Green", "Blue", "Red", "White")
    app.click(row("Red"))
    app.listed("Green", "Blue", "> Red", "White")
    # The button that takes a row out only shows under the mouse.
    blue = row("Blue")
    desktop("move", at=blue.center)
    time.sleep(0.4)
    app.shot("queue-hover", card)
    click([blue.left + blue.width - 21, blue.center[1]])
    app.listed("Green", "> Red", "White")
    desktop("drag", at=row("Green").center, to=[row("White").center[0], row("White").top + row("White").height - 4])
    app.listed("> Red", "White", "Green")
    with TextEdit() as notes:
        keys("cmd+v", "return", "cmd+v", "return", "cmd+v", gap=0.25)
        app.finished(card)
        assert notes.written() == "Red\nWhite\nGreen", notes.written()
    wait("the last clip of the phone on the clipboard", lambda: desktop.text() == "White")

    keys("ctrl+cmd+c")
    first = app.card()
    x, y = first.left + 60, first.top + 22
    desktop("drag", at=[x, y], to=[x - 240, y - 180])
    moved = app.card()
    assert first.left - moved.left > 200 and first.top - moved.top > 150, f"dragged from {first} to {moved}"
    app.click("queue.close")
    app.gone(moved)
    keys("ctrl+cmd+c")
    again = app.card()
    assert max(abs(a - b) for a, b in zip(again.rect[:2], moved.rect[:2])) <= 2, f"it was at {moved} and came back at {again}"
    app.stop()
    subprocess.run(["defaults", "delete", app.suite, "queuePlace"], check=True, timeout=20)


def pictures(run):
    """A picture between two texts: copied in Preview for Chrome, then picked in the history for Safari and for a formatted document."""
    app = run.begin()
    before, size = run.copy(), "640×400"
    chairs = picture("Chairs", width=640, height=400, lines=["Garden chairs"])

    def paste():
        for n in range(3):
            keys("cmd+v")
            app.expect(name=app.text("%@ of %@ pasted", n + 1, 3))
            keys("return")
    with Page("Google Chrome", first="note") as note, Preview(chairs) as preview, TextEdit(FRUITS[:2]) as source:
        keys("ctrl+cmd+c")
        card = app.card()
        source.copy(0)
        app.listed("> Apple")
        preview.copy()
        app.listed("> Apple", size)
        source.focus()
        source.copy(1)
        app.listed("> Apple", size, "Banana")
        app.shot("queue-picture", card)
        note.focus()
        paste()
        app.gone(card)
        time.sleep(1)
        assert note.has(app, ["Apple", size, "Banana"], note.pasted), "not everything arrived in Chrome"
    wait("the earlier text on the clipboard", lambda: desktop.text() == before)
    for program in (Page("Safari", first="note"), TextEdit(formatted=True)):
        app.history()
        for text in ("Apple", app.text("Image"), "Banana"):
            app.click(app.row(text), holding=["cmd"])
        app.click("pick.queue")
        app.listed("> Apple", size, "Banana")
        with program:
            paste()
            if isinstance(program, Page):
                time.sleep(1)
                assert program.has(app, ["Apple", size, "Banana"], program.pasted), "not everything arrived in Safari"
            else:
                # TextEdit does nothing with a Return right after a picture.
                assert "".join(program.written().split()) == "Apple\ufffcBanana", repr(program.written())


def interrupted(run):
    """Skip, Step back and End with the mouse, a copy in between, and what is not for the list: a password, a file, a clip and a code from the phone."""
    app, phone = run.begin(), run.phone
    before = run.copy()
    apple, banana, cherry, damson = FRUITS
    with TextEdit(FRUITS) as notes:
        keys("ctrl+cmd+c")
        phone.mark()
        notes.collect(app)
        card = app.card()
        app.click("queue.skip")
        app.listed("✓ " + apple, "> " + banana, cherry, damson)
        app.click("queue.back")
        app.listed("> " + apple, banana, cherry, damson)
        assert notes.in_front, "the card took the focus"

        # The key belongs to the copy: without one it would be the answer of another program to the list.
        keys("cmd+down")
        desktop("copy", text=PASSWORD, concealed=True)
        app.saying("Something else is on the clipboard.")
        app.shot("queue-paused", card)
        keys("cmd+v", "return")
        app.click("queue.continue")
        app.expect("queue.skip")
        keys("cmd+v", "return")
        app.listed("✓ " + apple, "> " + banana, cherry, damson)
        keys("cmd+down")
        desktop("copy", files=[str(notes.path)])
        app.saying("Only text and images can be added.")
        app.shot("queue-paused-file", card)
        # A copy goes on with the list just as well.
        desktop("type", text="Elder")
        keys("shift+cmd+left", "cmd+c", "right", "return")
        app.listed("✓ " + apple, "> " + banana, cherry, damson, "Elder")
        keys("cmd+v", "return")
        app.listed("✓ " + apple, "✓ " + banana, "> " + cherry, damson, "Elder")

        # The card is ahead of the clipboard. The app of a release writes no log.
        if app.requests():
            wait("the next item on the clipboard", lambda: app.requests()[-1][1] == "Nearclip offers item 3")
        else:
            time.sleep(1)
        change = desktop("clipboard")["change"]
        phone.send(cmd="send_text", text="From the phone meanwhile")
        time.sleep(1.5)
        assert [w.id for w in app.windows()] == [card.id], f"a notice about a clip that is not on the clipboard: {app.windows()}"
        assert desktop("clipboard")["change"] == change, "the clip took the place of the next item"
        phone.send(cmd="send_text", text=CODE, otp=True)
        app.expect("toast.code.copy")
        app.shot("queue-code")
        app.click("toast.code.copy")
        app.saying("Something else is on the clipboard.")
        keys("cmd+v", "return")
        app.click("queue.continue")
        app.expect("queue.skip")
        keys("cmd+v", "return")
        app.listed("✓ " + apple, "✓ " + banana, "✓ " + cherry, "> " + damson, "Elder")
        app.click("queue.end")
        app.gone(card)
        wait("the earlier text on the clipboard", lambda: desktop.text() == before)
        written = notes.written().split("\n")
        assert written == [PASSWORD, apple, "Elder", banana, CODE, cherry, ""], written
    assert run.sent() == [*FRUITS, "Elder"], f"sent: {run.sent()}"


def reading(run, trusted):
    """Another program reads every change, so that nobody asks Nearclip for an item when it is pasted. Where it may control the computer it sees ⌘V, and takes no
    other key for it. Without that, and after a paste with the mouse, the user goes on with Skip."""
    app = run.begin(trusted=trusted)
    before = run.copy()
    hint = app.text("Another app reads the clipboard too, so Nearclip can’t tell when you paste. Press Skip after each paste.")
    with TextEdit(FRUITS) as notes, Reader():
        keys("ctrl+cmd+c")
        # Without the permission any key with ⌘ counts as a paste when the other program reads just then, so the next copy waits until it is through.
        notes.collect(app, rest=0 if trusted else 0.8)
        card = app.card()
        for n in range(4):
            # It has read this item too by now.
            time.sleep(0.8)
            if n == 2:
                choose(notes.pid, "Edit", "Paste")
            else:
                keys("cmd+v")
            if n == 2 or not trusted:
                app.expect(name=hint)
                app.expect(name=app.text("%@ of %@ pasted", n, 4))
                app.shot("queue-reader", card)
                app.click("queue.skip")
            app.expect(name=app.text("%@ of %@ pasted", n + 1, 4))
            if n < 3:
                keys("return")
            assert not trusted or n == 2 or not app.find(name=hint), "the hint shows although the keys are enough"
        app.finished(card)
        assert notes.written().split() == list(FRUITS), notes.written()
        wait("the earlier text on the clipboard", lambda: desktop.text() == before)


def shortcuts(run, trusted):
    """Keys for a pinned item, in any app. Where Nearclip may control the computer they paste it, otherwise a notice says how."""
    app, phone, reply, other = run.begin(trusted=trusted), run.phone, "Kind regards, Namjun", "Best wishes, Namjun"
    phone.mark()
    phone.send(cmd="snippet", text=reply)
    snippet = phone.expect("snippet", named("snippet"))["id"]
    history = app.history()
    app.menu(app.row(reply))
    app.choose(app.text("Set shortcut…"))
    if trusted:
        app.saying("Pastes this item wherever the cursor is, in any app.")
        app.shot("shortcut", history)
        taken = app.text("These keys are already in use.")
        for chord, problem in (("k", app.text("Use at least one of %@.", "⌘ ⌃ ⌥")), ("ctrl+cmd+v", taken), ("ctrl+cmd+c", taken), ("cmd+c", taken)):
            keys(chord)
            app.expect(name=problem)
            assert not app.expect("shortcut.save").enabled, f"{chord} can be saved"
        app.shot("shortcut-taken", history)
    else:
        app.saying("Copies this item. Then press %@ to paste it.", "⌘V")
    keys("ctrl+opt+k")
    wait("Save", lambda: app.expect("shortcut.save").enabled)
    app.click("shortcut.save")
    wait("the keys in the row", lambda: "⌃⌥K" in repr(app.row(reply)))
    app.shot("shortcut-row", history)
    keys("esc")
    app.gone(history)
    phone.mark()
    with TextEdit() as notes:
        keys("ctrl+opt+k")
        if trusted:
            wait("the item in TextEdit", lambda: notes.written() == reply)
            # The keys follow an edit on another device, and in a list the item comes first.
            phone.send(cmd="edit_snippet", id=snippet, text=other)
            snippet = phone.expect("edited snippet", lambda e: e.get("ev") == "snippet" and e["id"] != snippet)["id"]
            time.sleep(1)
            keys("return", "ctrl+opt+k")
            wait("the edited item in TextEdit", lambda: notes.written().split("\n") == [reply, other])
            keys("return", "ctrl+cmd+c")
            card = app.card()
            desktop("type", text="Between")
            keys("shift+cmd+left", "cmd+c", "right", "return")
            app.listed("> Between")
            keys("ctrl+opt+k")
            app.listed("✓ " + other, "> Between")
            keys("return", "cmd+v")
            app.finished(card)
            assert notes.written().split("\n") == [reply, other, "Between", other, "Between"], notes.written()
            # Also while another program reads every change.
            keys("return")
            with Reader():
                keys("ctrl+cmd+c")
                card = app.card()
                for n, fruit in enumerate(FRUITS[:2]):
                    desktop("type", text=fruit)
                    keys("shift+cmd+left", "cmd+c", "right", "return")
                    app.expect(name=app.text("%@ of %@ pasted", 0, n + 1))
                    time.sleep(1.5)
                keys("ctrl+opt+k")
                app.listed("✓ " + other, "> Apple", "Banana")
                keys("return", "cmd+v")
                app.listed("✓ " + other, "✓ Apple", "> Banana")
                app.click("queue.end")
                app.gone(card)
            assert notes.written().split("\n")[5:] == ["Apple", "Banana", other, "Apple"], notes.written()
        else:
            app.saying("Copied. Press %@ to paste.", "⌘V")
            app.shot("notice-shortcut")
            keys("cmd+v")
            wait("the item in TextEdit", lambda: notes.written() == reply)
        assert set(run.sent()) <= {"Between", other, *FRUITS[:2]}, f"sent: {run.sent()}"
        app.history()
        app.menu(app.row(other if trusted else reply))
        app.choose(app.text("Remove shortcut"))
        wait("the row without its keys", lambda: "⌃⌥K" not in repr(app.row(other if trusted else reply)))
    phone.send(cmd="delete", id=snippet)


def viewing(run):
    """The large view with Space: a part of a text, the neighbours, zooming a picture, and choosing from it."""
    app, phone = run.begin(), run.phone
    run.receive(phone, LINK)
    phone.send(cmd="send_image", path=str(picture("Chairs", width=900, height=420, lines=["Garden chairs", "Total 348.50 EUR"])), mime="image/png")
    wait("picture on the clipboard", lambda: "public.png" in desktop("clipboard")["types"])
    run.receive(phone, DINNER)
    history = app.history()
    app.row(DINNER)
    keys("space")
    view = app.window(app.text("View larger"))
    app.expect(name=app.text("Characters: %@ · Lines: %@", len(DINNER), 1))
    app.shot("large-text", view)
    area = app.expect(role="TextArea")
    phone.mark()
    click([area.left + 40, area.top + 28], count=2)
    keys("cmd+c")
    phone.expect("a word of the text", is_clip(text=DINNER.split()[0]))

    def zoom():
        return next((int(e.name[:-1]) for e in app.elements() if re.fullmatch(r"\d+%", e.name)), None)
    keys("down")
    fits = wait("picture", zoom)
    app.shot("large-picture", view)
    keys("cmd+=", "cmd+=")
    wait("larger picture", lambda: zoom() > fits * 1.5)
    app.shot("large-picture-zoomed", view)
    keys("cmd+0")
    wait("whole picture", lambda: zoom() == fits)
    keys("down")
    app.expect(name=LINK)
    app.shot("large-link", view)
    keys("space")
    app.gone(view)
    assert app.shows(history), "the history closed with the large view"
    for _ in range(8):
        keys("space")
        view = app.window(app.text("View larger"))
        app.still()
        app.click(next(e for e in app.elements() if e.kind == "CloseButton"))
        app.gone(view)
    time.sleep(1)
    assert app.shows(history), "the history closed with the large view"
    keys("space")
    app.window(app.text("View larger"))
    keys("return")
    wait("the link on the clipboard", lambda: desktop.text() == LINK)
    wait("end of all windows", lambda: not [w for w in app.windows() if w.id in (view.id, history.id)])


def undoing(run):
    """A deletion is taken back with ⌘Z or the button, and final after five seconds."""
    app, phone = run.begin(), run.phone
    for text in ("Keep me", "Delete me", "Keep me too"):
        run.receive(phone, text)
    history = app.history()
    app.row("Keep me too")
    deleted = deletions(phone, "Delete me", "Keep me too")
    keys("down", "cmd+delete")
    app.saying("Deleted")
    app.lost("Delete me")
    app.shot("deleted", history)
    keys("cmd+z")
    app.menu(app.row("Delete me"))
    app.choose(app.text("Delete from All Devices"))
    app.lost("Delete me")
    app.click("deletion.undo")
    app.row("Delete me")
    for text in ("Delete me", "Keep me too"):
        app.click(app.row(text), holding=["cmd"])
    app.click("pick.delete")
    app.saying("%@ deleted", 2)
    assert not deleted(), "deleted on the phone although it was taken back"
    keys("esc")
    app.gone(history)
    wait("two deletions on the phone", lambda: deleted() == ["Delete me", "Keep me too"], 8)


def keyboard(run):
    """With "Keyboard navigation" on in System Settings, Tab gets to the buttons of the history and Space presses them."""
    subprocess.run(["defaults", "write", "-g", "AppleKeyboardUIMode", "-int", "2"], check=True, timeout=20)
    try:
        app = run.begin()
        run.receive(run.phone, DINNER)
        history, links, passed = app.history(), app.text("Links"), []
        app.row(DINNER)
        while not (passed and passed[-1] == links):
            assert len(passed) < 12, f"Tab only gets to {passed}"
            keys("tab")
            passed.append(next((e.name for e in app.elements() if e.focused and e.role != "Cell"), ""))
        app.shot("keyboard", history)
        keys("space")
        app.lost(DINNER)
        assert not any(e.role == "Window" and e.title == app.text("View larger") for e in app.elements()), "Space opened the large view"
    finally:
        subprocess.run(["defaults", "delete", "-g", "AppleKeyboardUIMode"], check=True, timeout=20)


def icon(run):
    """The icon in the menu bar: a click opens the history below it, and its menu starts and ends a list."""
    app = run.begin()
    click(app.expect(role="MenuBarItem").center)
    history = app.window(holding="history.scope")
    assert history.top < 60, f"the history opened at {history}"
    run.screen("icon-history")
    keys("esc")
    app.gone(history)

    def choose_list():
        click(app.expect(role="MenuBarItem").center, right=True)
        entry = wait("menu", lambda: app.entries().get(app.text("Paste in order")))
        run.screen("icon-menu")
        click(entry.center)
    choose_list()
    card = app.card()
    choose_list()
    app.gone(card)


def choosing(run, trusted):
    """What a chosen item does. At first it is copied, and with ⌥ it is pasted right away. With the other choice in the settings it is the other way round. Without the
    permission it is only copied, and the history and the settings say how to go on."""
    app, phone, suffix = run.app, run.phone, "" if trusted else "-not-allowed"
    for pastes in (False, True):
        if pastes:
            app.start(show="settings:window", trusted=trusted)
            window = app.window(app.text("Nearclip Settings"))
            assert not app.find("settings.permission")
            app.click("settings.choose.paste")
            app.saying("%@ only copies, just that once.", "⌥↩")
            if not trusted:
                app.saying("macOS has to allow this once")
            else:
                assert not app.find("settings.permission"), "the settings ask for a permission that is there"
            park()
            app.shot(f"settings-choose{suffix}", window)
        app = run.begin(trusted=trusted)
        run.receive(phone, "Chosen")
        with TextEdit() as notes:
            def written(text):
                wait(f"'{text}' in TextEdit", lambda: notes.written() == text)
            history = app.history()
            app.row("Chosen")
            keys("return" if pastes else "opt+return")
            if trusted:
                written("Chosen")
                app.gone(history, 2)
                keys("return")
                app.history()
                app.row("Chosen")
                # The program in front has the keys again at once.
                keys("opt+return" if pastes else "return", "cmd+v", gap=0.05)
                written("Chosen\nChosen")
            else:
                app.saying("Copied. Press %@ to paste.", "⌘V")
                app.shot(f"choose-{'rule' if pastes else 'once'}{suffix}", history)
                keys("cmd+v")
                written("Chosen")
            app.gone(history)
    app.stop()
    app.set(pasteAfterChoosing=None)


def keywords(run):
    """Keywords: ended by Return, by a comma and by closing the editor. The search finds the item by them, the phone gets them, and its own change shows here."""
    app, phone, account = run.begin(), run.phone, "110-234-567890"
    run.receive(phone, "Something else")
    run.receive(phone, account)
    clip = next(clip["id"] for clip in history_ids(phone) if clip.get("text") == account)

    def sent(*words):
        phone.expect(f"keywords {words}", lambda e: e.get("ev") == "keywords" and e["id"] == clip and e["words"] == list(words))
    history = app.history()
    app.row(account)
    phone.mark()
    keys("cmd+k")
    app.typing_in("keywords.field")
    app.saying("Search finds the item by these words too, on all your devices. It gets pinned so that it isn’t deleted over time.")
    desktop("type", text="Rent")
    keys("return")
    app.expect(name=app.text("Remove keyword %@", "Rent"))
    desktop("type", text="Landlord,Bank")
    app.expect(name=app.text("Remove keyword %@", "Landlord"))
    park()
    app.shot("keywords-editor", history)
    keys("esc")
    sent("Rent", "Landlord", "Bank")
    assert app.shows(history), "the history closed with the editor"
    app.typing_in("history.search")
    wait("keywords in the row", lambda: "#Rent" in app.row(account).name)
    assert next(c for c in history_ids(phone) if c["id"] == clip).get("pinned"), "it is not pinned"
    app.shot("keywords-row", history)
    desktop("type", text="bank")
    wait("the account alone", lambda: [e.name.startswith(account) for e in app.rows()] == [True])
    assert "#Bank" in app.row(account).name, f"the row does not say why it was found: {app.row(account)}"
    app.shot("keywords-search", history)
    keys("esc")
    app.row("Something else")
    phone.send(cmd="keywords", ids=[clip], words=["Wohnung"])
    wait("the keyword of the phone", lambda: "#Wohnung" in app.row(account).name)
    # There is room for eight. Backspace in the empty field takes the last one away, and Return closes the editor.
    app.menu(app.row(account))
    app.choose(app.text("Edit keywords…"))
    app.typing_in("keywords.field")
    phone.mark()
    desktop("type", text="1,2,3,4,5,6,7,")
    sent("Wohnung", *"1234567")
    app.shot("keywords-full", history)
    keys("delete")
    sent("Wohnung", *"123456")
    keys("return")
    app.typing_in("history.search")
    keys("esc")
    app.gone(history)


def korean(run):
    """The search counts a syllable that is still being put together, and Return right behind it chooses what it found."""
    app, phone, account = run.begin(), run.phone, "국민은행 000-00-000000"
    for text in (account, "가을 모임 장소"):
        run.receive(phone, text)
    history = app.history()
    before = desktop("input", id="com.apple.inputmethod.Korean.2SetKorean")
    if not before:
        return print("  not tried: the system does not turn the Korean input method on", flush=True)
    try:
        time.sleep(0.5)
        keys("r")
        time.sleep(0.4)
        if app.find("history.search").name == "r":
            return print("  not tried: the Korean input method is on but does nothing", flush=True)
        # "구" is on its way to "국".
        keys("n")
        wait("the account alone", lambda: [e.name.startswith(account) for e in app.rows()] == [True])
        app.shot("korean-search", history)
        keys("r", "return", gap=0.03)
        wait("the account on the clipboard", lambda: desktop.text() == account)
        app.gone(history)
    finally:
        desktop("input", id=before)


def bottom(run):
    try:
        along_the_bottom(run)
    finally:
        run.app.stop()
        run.app.set(look=None, barHeight=None, smallCards=None)


def along_the_bottom(run):
    """The history along the bottom of the screen, over a program that keeps the front: chosen in the settings, worked with keys and the mouse, and made smaller at its edge."""
    app, phone = run.app, run.phone
    app.start(show="settings:window")
    window = app.window(app.text("Nearclip Settings"))
    app.click("settings.look.bar")
    park()
    app.shot("settings-bottom", window)
    app.click("settings.try")
    row = app.window(holding="history.scope")
    width, height = desktop("state")["screen"]
    assert [row.left, row.width, row.top + row.height] == [0, width, height], f"the row is at {row}"
    keys("esc")
    app.gone(row)
    # It is remembered.
    app = run.begin()
    phone.send(cmd="snippet", text="Kind regards")
    snippet = phone.expect("snippet", named("snippet"))["id"]
    phone.send(cmd="folder", ids=[snippet], name="Work")
    for text in ("Third", "Second", "First"):
        run.receive(phone, text)
    with TextEdit() as notes:
        notes.spread()

        def written(text):
            wait(f"'{text}' in TextEdit", lambda: notes.written() == text)

        def open_row():
            row = app.history()
            app.clip_card("First")
            app.still()
            return row
        row = open_row()
        run.screen("bottom")
        assert notes.in_front, "the row took the front"
        # The program in front has the keys while the card still says what was copied.
        keys("cmd+2", "cmd+v", gap=0.03)
        written("Second")
        app.gone(row)
        open_row()
        keys("right", "right", "opt+return")
        written("SecondThird")
        app.gone(row, 2)
        desktop("type", text="!")
        written("SecondThird!")

        # A click between the controls stays in the row. Above it its window is still there, but nothing of it shows.
        row = open_row()
        time.sleep(0.6)
        search = app.expect("history.search")
        click([12, search.top + search.height / 2])
        time.sleep(0.6)
        assert app.shows(row), "a click on an empty place of the row went to the program behind it"
        click([600, row.top + 30])
        app.gone(row)
        assert notes.in_front
        keys("cmd+a", "delete")

        # Onto a folder, which pins the card there, and into the text below the row.
        open_row()
        folder, phone_folder = app.expect("history.folder"), named("folder", name="Work")
        phone.mark()
        desktop("drag", at=app.clip_card("Second").center, to=folder.center)
        phone.expect("the folder of the card", phone_folder)
        app.saying("Pinned in %@", "Work")
        run.screen("bottom-dropped")
        # The keys are still those of the row. Before macOS 26 it has to take them again, in less time than a hand needs to get to them.
        time.sleep(0.8)
        keys("cmd+right")
        wait("the filter for texts", lambda: app.expect(name=app.text("Text"), role="Button").selected)
        keys("cmd+left")
        card = app.clip_card("First").center
        # A hand waits until the row is out of the way, which takes a slow Mac a moment.
        desktop("drag", at=card, way=[[700, height - 520], [600, height - 100]], rest=1.2)
        written("First")
        app.gone(row)
        assert notes.in_front

        # The filters and folders in one line with the keys, and what opens in the row.
        row = open_row()
        keys("cmd+right")
        wait("the filter for texts", lambda: app.expect(name=app.text("Text"), role="Button").selected)
        keys(*["cmd+right"] * 4)
        wait("the folder", lambda: app.expect("history.folder").selected)
        app.clip_card("Kind regards")
        app.shot("bottom-folder", row)
        keys("cmd+k")
        app.typing_in("keywords.field")
        app.shot("bottom-keywords", row)
        keys("esc")
        app.typing_in("history.search")
        app.press("Pinned")
        app.click("history.newSnippet")
        app.expect("snippet.save")
        run.screen("bottom-snippet")
        keys("esc")
        app.typing_in("history.search")
        keys("space")
        view = app.window(app.text("View larger"))
        app.still()
        run.screen("bottom-large")
        assert view.top + view.height < app.expect("history.search").top, f"the large view covers the row: {view}"
        keys("esc")
        app.gone(view)
        assert app.shows(row), "the row closed with the large view"

        # The edge.
        app.press("All")
        tall, edge = app.clip_card("First").height, [width / 2, app.expect("history.search").top - 18]
        desktop("drag", at=edge, to=[edge[0], edge[1] - 60])
        wait("higher cards", lambda: app.clip_card("First").height > tall + 40)
        edge[1] -= 60
        desktop("drag", at=edge, to=[edge[0], height - 120])
        wait("cards of one line", lambda: app.clip_card("First").height < 70)
        park()
        app.shot("bottom-small", row)
        app.press("Larger cards")
        wait("large cards", lambda: app.clip_card("First").height > tall)

        # Kept open. The card of a list stands above it.
        keys("esc")
        app.gone(row)
        keys("cmd+a", "delete")
        names = ("Kim Minji", "Lee Jiho")
        run.receive(phone, "\n".join(names))
        row = app.history()
        app.still()
        # It slides in within its window, and until it is there a click goes through to the program behind.
        time.sleep(0.6)
        app.click("history.keepOpen")
        run.screen("bottom-kept")
        wait("pressed pin", lambda: app.expect("history.keepOpen").selected)
        app.menu(app.clip_card(names[0]))
        app.choose(app.text("Split and paste in order (%@)", 2))
        app.card()
        app.still()
        card, top = app.card(), app.expect("history.search").top
        assert card.top + card.height < top, f"the row covers the card: {card}, the row begins above {top}"
        run.screen("bottom-list")
        keys("cmd+v", "return", "cmd+v")
        app.finished(card)
        assert notes.written() == "\n".join(names), notes.written()
        assert app.shows(row), "the row closed with the list"
        keys("ctrl+cmd+v")
        app.typing_in("history.search")
        keys("ctrl+cmd+v")
        app.gone(row)


def displays(run):
    """The history opens on the display with the pointer, wherever a second one stands: the popup within it, the row along its lower edge. The large view comes there too."""
    try:
        for look in ("bar", "popup"):
            run.app.stop()
            run.app.set(look=look)
            app = run.begin()
            for text in ("Third", "Second", "First"):
                run.receive(run.phone, text)
            for where in ("right", "below", "left"):
                with SecondDisplay(where) as both:
                    for number, area in ((2, both.second), (1, both.main)):
                        def within(window):
                            return area.left <= window.left and window.left + window.width <= area.left + area.width and \
                                area.top <= window.top and window.top + window.height <= area.top + area.height
                        desktop("move", at=area.center)
                        time.sleep(0.5)
                        history = app.history()
                        app.still()
                        capture(run.shots / f"displays-{look}-{where}-{number}.png", "-D", str(number))
                        assert within(history), f"{history} is not on display {number}: {area.rect}"
                        if look == "bar":
                            assert [history.left, history.width, history.top + history.height] == [area.left, area.width, area.top + area.height], f"{history} is not along the edge of {area.rect}"
                        keys("space")
                        view = app.window(app.text("View larger"))
                        assert within(view), f"{view} is not on display {number}: {area.rect}"
                        keys("esc")
                        app.gone(view)
                        keys("esc")
                        app.gone(history)
    finally:
        run.app.stop()
        run.app.set(look=None)


def full_screen(run):
    """Over a program that has all of the screen the history opens there as well, and what is chosen goes into that program."""
    try:
        for look in ("bar", "popup"):
            run.app.stop()
            run.app.set(look=look)
            app = run.begin()
            for text in ("Third", "Second", "First"):
                run.receive(run.phone, text)
            with TextEdit() as notes:
                window = next(e for e in desktop.elements(notes.pid) if e.role == "Window")
                desktop("set", n=window.n, attribute="AXFullScreen", to=True)
                time.sleep(3)
                history = app.history()
                app.still()
                run.screen(f"full-screen-{look}")
                assert notes.in_front, "the history took the front"
                keys("cmd+2", "cmd+v", gap=0.03)
                wait("the text in TextEdit", lambda: notes.written() == "Second")
                app.gone(history)
    finally:
        run.app.stop()
        run.app.set(look=None)


def finding(run):
    """The search of the settings: a setting by another word for it. Its page opens at the row."""
    app = run.app
    app.start(show="settings:general")
    window = app.window(app.text("Nearclip Settings"))
    app.click("settings.search")
    desktop("type", text="restore")
    wait("the setting", lambda: [e.name for e in app.elements() if e.id == "settings.result"] == [f"{app.text('Backup')}, {app.text('Storage and backup')}"])
    app.shot("settings-found", window)
    keys("return")
    app.expect("backup.restore")
    app.shot("settings-shining", window)
    app.click("settings.search")
    desktop("type", text="xyzzy")
    app.saying("No setting found for “%@”", "xyzzy")


def previews(run):
    """A link that is copied here gets the title and the picture of its page, and the phone gets both. Without the setting no page is opened."""
    app, phone = run.app, run.phone
    for is_on, link in ((False, "https://example.com/"), (True, "https://ivlis-studio.github.io/nearclip/")):
        app.stop()
        app.set(linkTitles=is_on)
        app = run.begin()
        phone.mark()
        desktop("copy", text=link)
        clip = phone.expect("the link", is_clip(text=link))["id"]
        if is_on:
            title = phone.expect("title", named("title", id=clip), timeout=40)["title"]
            phone.expect("picture", named("link_picture", id=clip), timeout=40)
            history = app.history()
            app.row(title)
            app.shot("preview", history)
            keys("space")
            app.window(app.text("View larger"))
            app.shot("preview-large", app.still()[0])
        else:
            time.sleep(4)
            assert not any(e.get("ev") in ("title", "link_picture") for e in phone.events[phone.cursor:]), "a page was opened"
    app.stop()
    app.set(linkTitles=None)


def meaning(run):
    """A word in the search can stand for a kind or for a day. The kinds are in the menu with the filters as well."""
    app, phone, number = run.begin(), run.phone, "010-9876-5432"
    for text in ("Nothing special", number):
        run.receive(phone, text)
    history = app.history()

    def only_numbers():
        names = [e.name for e in app.rows()]
        return any(name.startswith(number) for name in names) and not any(name.startswith("Nothing special") for name in names)
    desktop("type", text="phone number")
    wait("the number without the rest", only_numbers)
    park()
    app.shot("search-kind", history)
    keys("esc")
    app.row("Nothing special")
    desktop("type", text="today")
    app.row(number)
    app.row("Nothing special")
    keys("esc")
    desktop("type", text="last week")
    app.saying("No matches")
    keys("esc")
    app.menu(app.expect("history.scope"))
    app.choose(app.text("Phone numbers"))
    wait("the number without the rest", only_numbers)
    park()
    app.shot("filter-kind", history)
    app.click("history.scope.kind")
    app.row("Nothing special")
    keys("esc")
    app.gone(history)


def around(run):
    """What was copied around an item that was found: the whole history with it in the middle, and the way back to the search."""
    app, phone = run.begin(), run.phone
    for n in range(1, 25):
        phone.send(cmd="send_text", text=f"Stop {n} of the tour")
        # Of two copies within one millisecond nobody can say which one was the last.
        time.sleep(0.02)
    wait("the last stop on the clipboard", lambda: desktop.text() == "Stop 24 of the tour", 20)
    history = app.history()

    def alone():
        return [e.name.startswith("Stop 12 of") for e in app.rows()] == [True]
    desktop("type", text="Stop 12 of")
    wait("the stop alone", alone)
    app.menu(app.row("Stop 12 of"))
    app.choose(app.text("Show what was copied around it"))
    app.expect("history.back")
    for n in (11, 13):
        app.row(f"Stop {n} of")
    row = app.row("Stop 12 of")
    assert abs(row.center[1] - history.center[1]) < 130, f"it is not in the middle: {row} of {history}"
    park()
    time.sleep(2)
    app.shot("around", history)
    app.click("history.back")
    wait("the stop alone again", alone)
    assert app.expect("history.search").value == "Stop 12 of", "the search has not come back"
    keys("esc")
    app.row("Stop 24 of")
    keys("esc")
    app.gone(history)


def staying(run):
    """A window that is kept open. What is clicked goes into the program in front, one item after another, and the keys stay there. The window can be moved, its shortcut brings
    it the keys, and pressed again it closes."""
    app, phone = run.app, run.phone
    app.stop()
    app.set(pasteAfterChoosing=True)
    app = run.begin()
    for text in ("First", "Second", "Third"):
        run.receive(phone, text)
    with TextEdit() as notes:
        def written(text):
            wait(f"'{text}' in TextEdit", lambda: notes.written() == text)
        history = app.history()
        app.click("history.keepOpen")
        wait("pressed pin", lambda: app.expect("history.keepOpen").selected)
        start = [history.left + 100, history.top + 24]
        desktop("drag", at=start, to=[start[0] + 280, start[1] + 30])
        moved = app.window(holding="history.scope")
        assert abs(moved.left - history.left - 280) < 12, f"it was dragged from {history} to {moved}"
        text = ""
        for item in ("Second", "Third", "First"):
            app.click(app.row(item))
            text += item
            written(text)
            wait("the mark on the item to go", lambda: not app.find(name=app.text("Copied")))
        assert notes.in_front, "TextEdit is not in front any more"
        park()
        app.shot("kept-open", moved)
        notes.focus()
        time.sleep(0.8)
        assert app.shows(moved), "a click elsewhere has closed it"
        desktop("type", text="!")
        written(text + "!")
        keys("ctrl+cmd+v")
        app.typing_in("history.search")
        desktop("type", text="Sec")
        wait("the search", lambda: all(e.name.startswith("Sec") for e in app.rows()))
        keys("return")
        written(text + "!Second")
        assert app.shows(moved), "choosing something has closed it"
        time.sleep(0.8)
        keys("ctrl+cmd+v")
        app.typing_in("history.search")
        keys("ctrl+cmd+v")
        app.gone(moved)
        history = app.history()
        assert not app.expect("history.keepOpen").selected, "it stays open the next time, too"
        keys("esc")
        app.gone(history)
    app.stop()
    app.set(pasteAfterChoosing=None)


def splitting(run):
    """The lines of a text, pasted one after another. Of a very long one the first fifty."""
    app, phone, names = run.begin(), run.phone, ("Kim Minji", "Lee Jiho", "Park Seoyeon")
    with TextEdit() as notes:
        run.receive(phone, "\n".join(names))
        app.history()
        app.menu(app.row(names[0]))
        app.choose(app.text("Split and paste in order (%@)", 3))
        card = app.card()
        app.listed("> " + names[0], *names[1:])
        park()
        app.shot("split", card)
        for n in range(3):
            keys("cmd+v")
            app.expect(name=app.text("%@ of %@ pasted", n + 1, 3))
            if n < 2:
                keys("return")
        app.finished(card)
        assert notes.written() == "\n".join(names), notes.written()
        run.receive(phone, "\n".join(f"Line {n}" for n in range(1, 61)))
        app.history()
        app.menu(app.row("Line 1"))
        app.choose(app.text("Split and paste in order (%@)", 60))
        card, note = app.card(), app.text("Only the first %@ are in the list.", 50)
        app.expect(name=note)
        app.shot("split-long", card)
        keys("return", "cmd+v")
        app.expect(name=app.text("%@ of %@ pasted", 1, 50))
        assert not app.find(name=note), "the note is still there"
        app.click("queue.end")
        app.gone(card)


def entering(run):
    """A verification code from the phone goes into the page in front with one click, by the keys of the number pad. The clipboard keeps what it has. Without the permission
    there is no such button."""
    app, phone = run.begin(), run.phone
    before = run.copy()
    with Page("Safari") as form:
        phone.send(cmd="send_text", text=CODE, otp=True)
        button = app.expect("toast.code.enter")
        assert button.name == app.text("Enter in %@", "Safari"), button.name
        park()
        app.shot("code-enter")
        app.click(button)
        wait("the code in the page", lambda: form.fields[0] == CODE)
        app.saying("Code entered")
        assert form.in_front, "the card took the focus"
        assert desktop.text() == before, "the clipboard has changed"
    app = run.begin(trusted=False)
    phone.send(cmd="send_text", text="135791", otp=True)
    app.expect("toast.code.copy")
    assert not app.find("toast.code.enter"), "it offers what it may not do"
    app.click("toast.code.dismiss")


def sorting(run):
    """A rule for a folder. What is copied goes there when it fits, and what was there already when that is wanted. The folder is closed at first, and what is in it also
    stands at its time."""
    app, phone = run.begin(), run.phone
    old, new = "https://github.com/ivLis-Studio/nearclip", "https://github.com/swiftlang/swift"
    run.receive(phone, old)
    app.start(show="settings:keeping")
    phone.expect("the app", named("peer_up", id=run.id), timeout=30)
    window = app.window(app.text("Nearclip Settings"))
    app.click("sorting.new")
    app.typing_in("sorting.folderName")
    assert not app.expect("sorting.save").enabled, "a rule without anything in it"
    desktop("type", text="Code")
    app.press("Links")
    app.click("sorting.words")
    desktop("type", text="github.com")
    app.expect("sorting.existing")
    park()
    app.shot("rule", app.still()[0])
    # On a small screen it is further down than the window shows.
    desktop("act", n=app.expect("sorting.existing").n, action="AXPress")
    wait("the tick", lambda: app.expect("sorting.existing").value == "1")
    phone.mark()
    app.click("sorting.save")

    def folder(link):
        return next((clip.get("folder") for clip in history_ids(phone) if clip.get("text") == link), None)
    phone.expect("the rule", named("autofolders"))
    wait("the old link in the folder", lambda: folder(old) == "Code")
    app.expect("sorting.rule")
    app.shot("rules", window)
    desktop("copy", text=new)
    wait("the new link in the folder", lambda: folder(new) == "Code", 20)
    history = app.history()
    button = app.expect("history.folder")
    assert button.name == app.text("Folder %@, items: %@", "Code", 2), button
    row = app.row("github.com/swiftlang")
    assert "Code" in row.name, f"the row does not say where it is: {row}"
    park()
    app.shot("sorted", history)
    app.press("Pinned")
    header = app.expect("folder.header")
    assert header.name == app.text("Folder %@, items: %@, closed", "Code", 2), header
    keys("esc")
    app.gone(history)
    app.click("sorting.rule")
    desktop("act", n=app.expect("sorting.delete").n, action="AXPress")
    app.saying("No rules yet")
    assert folder(new) == "Code", "the folder was emptied with its rule"


def folders(run):
    """The popup begins with what was copied last, also when much is pinned. The folders stand in one line above it: a click shows one, a row that is dropped on one is pinned
    there, and the keys go through all of them."""
    app, phone, names = run.begin(), run.phone, ("Clients", "Errands", "Family", "Recipes", "Travel", "Work")
    run.receive(phone, "Oldest")
    for n, name in enumerate(names):
        phone.mark()
        phone.send(cmd="snippet", text=f"Pinned {n + 1}")
        phone.send(cmd="folder", ids=[phone.expect("snippet", named("snippet"))["id"]], name=name)
        # They also come by way of the other device. What was made within a few milliseconds can change places then.
        time.sleep(0.2)
    run.receive(phone, "Newest")
    history = app.history()
    wait("the folders", lambda: len([e for e in app.elements() if e.id == "history.folder"]) == len(names))
    app.row("Newest")
    shown = [e.name for e in app.rows()]
    assert shown[0].startswith("Newest") and shown[1].startswith("Pinned 6") and names[-1] in shown[1], shown
    park()
    app.shot("folders", history)

    def button(name):
        return next(e for e in app.elements() if e.id == "history.folder" and e.name.startswith(app.text("Folder %@, items: %@", name, "")[:-1]))
    app.click(button("Errands"))
    wait("one item", lambda: [e.name.startswith("Pinned 2") for e in app.rows()] == [True])
    app.click(button("Errands"))
    app.row("Newest")
    phone.mark()
    desktop("drag", at=app.row("Newest").center, to=button("Clients").center)
    phone.expect("the folder of the row", named("folder", name="Clients"))
    app.saying("Pinned in %@", "Clients")
    app.shot("folder-dropped", history)
    time.sleep(0.8)
    # Past five filters to the last folder, which comes into view.
    keys(*["cmd+right"] * (4 + len(names)))
    wait("the last folder", lambda: button("Work").selected)
    app.still()
    last = button("Work")
    assert history.left < last.left and last.left + last.width < history.left + history.width, f"{last} is not in {history}"
    app.shot("folder-last", history)
    # The last item leaves it.
    app.menu(app.row("Pinned 6"))
    app.choose(app.text("Unpin"))
    app.row("Newest")
    assert app.expect(name=app.text("All"), role="Button").selected, "an empty folder still shows"
    # The line of folders still shows its end.
    app.menu(button("Travel"))
    app.choose(app.text("Rename folder…"))
    app.expect("folder.save")
    keys("esc")
    keys("esc")
    app.gone(history)
    # Into another program. The window stays, and so do its keys.
    with TextEdit() as notes:
        notes.spread()
        history = app.history()
        desktop("drag", at=app.row("Newest").center, to=[history.left - 80, history.top + 200])
        wait("the text in TextEdit", lambda: notes.written() == "Newest")
        time.sleep(0.8)
        keys("cmd+right")
        wait("the filter for texts", lambda: app.expect(name=app.text("Text"), role="Button").selected)
        keys("esc")
        app.gone(history)
        assert notes.in_front


def changing(run):
    """A long list takes the place of a short one, and the other way round, with the pointer over it. Anything that is animated in this moment hangs a window of SwiftUI on macOS 27 where scroll bars
    take room, as they do with a mouse and on a runner."""
    app, phone, pc = run.begin(), *run.peers
    # The two of the short list are the last ones of the long one: they come from beyond its end.
    for n in range(2):
        run.receive(pc, f"https://example.com/{n + 1}")
    for n in range(12):
        run.receive(phone, f"Line {n + 1}")
    history = app.history()

    def shows(first):
        """The list that begins with this item is there. The pointer goes to one of its rows."""
        rows = wait(f"list from '{first}'", lambda: (rows := app.rows()) and rows[0].name.startswith(first) and rows)
        desktop("move", at=rows[min(2, len(rows) - 1)].center)
        time.sleep(0.1)

    # There can be more links from the steps before.
    newest, newest_link = "Line 12", "example.com/2"
    shows(newest)
    # As a screen reader presses them, quicker than anybody. The pointer comes to another place of the list just when the other one appears.
    seen = app.elements()
    links, everything = (next(e for e in seen if e.role == "Button" and e.name == app.text(key)) for key in ("Links", "All"))
    for n in range(120):
        desktop("act", n=(everything if n % 2 else links).n, action="AXPress")
        for _ in range(2):
            time.sleep(random.uniform(0, 0.08))
            desktop("move", at=[history.left + random.uniform(40, history.width - 40), history.top + random.uniform(170, history.height - 60)])
        time.sleep(random.uniform(0, 0.25))
    shows(newest)
    for _ in range(4):
        for device, first in ((pc.name, newest_link), (app.text("All devices"), newest)):
            app.menu(app.expect("history.scope"))
            app.choose(device)
            shows(first)
    for _ in range(4):
        keys("cmd+right", "cmd+right", gap=0.02)
        shows(newest_link)
        keys("cmd+left", "cmd+left", gap=0.02)
        shows(newest)
    keys("esc")
    app.gone(history)


def holding(run):
    """The keys of the shortcut stay down and each V goes to the next item. Letting go copies or pastes it. Esc ends it, and somebody who only opened the window goes on in it."""
    app, phone = run.app, run.phone
    try:
        for look, pastes in ((None, False), (None, True), ("bar", False)):
            app.stop()
            app.set(look=look, pasteAfterChoosing=pastes or None)
            app = run.begin()
            for text in ("Third", "Second", "First"):
                run.receive(phone, text)
            suffix = "-bar" if look else "-pastes" if pastes else ""
            with TextEdit() as notes:
                def written(text):
                    wait(f"'{text}' in TextEdit", lambda: notes.written() == text)

                def ends():
                    wait("end of the window", lambda: not app.windows(), 5)
                # As quick as somebody who does it all day.
                keys("ctrl+cmd+v+v", gap=0.05)
                if pastes:
                    written("Second")
                else:
                    wait("the second item", lambda: desktop.text() == "Second")
                    ends()
                    keys("cmd+v")
                    written("Second")
                ends()
                # Slowly, too far, and back.
                keep("ctrl", "cmd")
                keys("v")
                history = app.window(holding="history.scope")
                app.still()
                assert not app.find("history.hold"), "it says that letting go chooses something"
                keys("v", "v", gap=0.4)
                app.saying("Let go to paste" if pastes else "Let go to copy")
                app.shot(f"held{suffix}", history)
                if not look:
                    run.screen(f"held-screen{suffix}")
                on, back = ("right", "left") if look else ("down", "up")
                keys("shift+v", on, back, on, gap=0.3)
                keep()
                if pastes:
                    written("SecondThird")
                else:
                    wait("the third item", lambda: desktop.text() == "Third")
                ends()
                before = desktop.text()
                keep("ctrl", "cmd")
                keys("v", "v", "esc", gap=0.3)
                keep()
                ends()
                time.sleep(0.5)
                assert desktop.text() == before and notes.written() == ("SecondThird" if pastes else "Second"), "Esc has chosen something"
                keys("ctrl+cmd+v")
                app.typing_in("history.search")
                time.sleep(0.6)
                assert app.windows(), "the window closed when the keys came up"
                keys("ctrl+cmd+v")
                ends()
    finally:
        keep()
        app.stop()
        app.set(look=None, pasteAfterChoosing=None)


class Releases:
    """What GitHub says about a new version, and its files, on a server of this computer."""

    def __init__(self, folder):
        self.folder, self.cut, self.slow, server = folder, False, False, self
        self.key = folder / "key.pem"
        if RELEASE_KEY:
            self.key.write_text(RELEASE_KEY)
        else:
            subprocess.run(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", self.key], check=True, timeout=30)
        self.public = base64.b64encode(subprocess.run(["openssl", "ec", "-in", self.key, "-pubout", "-outform", "DER"], check=True, capture_output=True, timeout=30).stdout).decode()

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                name = self.path.strip("/")
                data = server.answer() if name == "latest" else (folder / name).read_bytes()
                self.send_response(200)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                is_app = name.endswith(".zip")
                for start in range(0, len(data) // 2 if server.cut and is_app else len(data), 1 << 18):
                    self.wfile.write(data[start:start + (1 << 18)])
                    if server.slow and is_app:
                        time.sleep(0.2)

            def handle(self):
                try:
                    super().handle()
                except ConnectionError:
                    pass  # Cancelled.

            def log_message(self, *_):
                pass
        self.http = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.address = f"http://127.0.0.1:{self.http.server_port}"
        threading.Thread(target=self.http.serve_forever, daemon=True).start()

    def answer(self):
        files = [{"name": file.name, "size": file.stat().st_size, "browser_download_url": f"{self.address}/{file.name}"} for file in self.folder.glob("*.*") if file != self.key]
        return json.dumps({"tag_name": f"v{self.version}", "draft": False, "prerelease": False, "html_url": f"{self.address}/notes", "assets": files}).encode()

    def offer(self, app, version, says=None, signer=None):
        """Puts this app into the version, with this number in it, or another one when `says` has one. An app with the number is taken as it is."""
        self.version = version
        with tempfile.TemporaryDirectory(prefix="nearclip-version-") as folder:
            new = Path(folder) / "Nearclip.app"
            subprocess.run(["ditto", app, new], check=True, timeout=120)
            info = plistlib.loads((new / "Contents/Info.plist").read_bytes())
            if info["CFBundleShortVersionString"] != (says or version):
                (new / "Contents/Info.plist").write_bytes(plistlib.dumps(info | {"CFBundleShortVersionString": says or version}))
                subprocess.run(["codesign", "--force", "--sign", "-", "--preserve-metadata=entitlements,identifier", new], check=True, capture_output=True, timeout=120)
            zip = self.folder / "Nearclip-macOS.zip"
            zip.unlink(missing_ok=True)
            subprocess.run(["ditto", "-c", "-k", "--keepParent", new, zip], check=True, timeout=120)
        sums = self.folder / "SHA256SUMS.txt"
        sums.write_text(f"{hashlib.sha256(zip.read_bytes()).hexdigest()}  {zip.name}\n")
        made = subprocess.run(["openssl", "dgst", "-sha256", "-sign", signer or self.key, sums], check=True, capture_output=True, timeout=30).stdout
        (self.folder / "SHA256SUMS.txt.sig").write_bytes(base64.encodebytes(made))


def updating(run):
    """A new version: the dot, the card, everything that must not be installed, and the one that takes the place of the app and starts again. The app of a release only takes
    one that is signed like itself (--newer), with the key of the releases."""
    is_release = is_signed(run.path)
    if is_release and not RELEASE_KEY:
        return print("  not tried: only the key of the releases can sign for this app", flush=True)
    folder = Path(tempfile.mkdtemp(prefix="nearclip-update-"))
    place, served = folder / "Applications", folder / "served"
    place.mkdir(), served.mkdir()
    subprocess.run(["ditto", run.path, place / "Nearclip.app"], check=True, timeout=120)
    run.app.stop()
    app, releases = App(place / "Nearclip.app", run.shots), Releases(served)
    app.env = {"NC_UPDATE_FEED": releases.address + "/latest", "NC_UPDATE_KEY": releases.public}

    def version(path=app.path):
        return plistlib.loads((path / "Contents/Info.plist").read_bytes())["CFBundleShortVersionString"]
    old, newer, new = version(), run.newer or run.path, version(run.newer) if run.newer else "99.0.0"
    try:
        releases.offer(newer, new)
        app.start(show="settings:general")
        window = app.window(app.text("Nearclip Settings"))
        app.expect("update.now", timeout=20)
        assert app.expect("update.title").name == app.text("Nearclip %@ is available", new)
        park()
        app.shot("update", window)
        # What is wrong with it is said, and this version stays.
        other = folder / "other.pem"
        subprocess.run(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", other], check=True, timeout=30)
        for title, app_in_it, how in (("another-key", newer, {"signer": other}), ("old-version", newer, {"says": "1.0.0"}), *([("signed-by-anybody", run.path, {})] if is_release else ())):
            releases.offer(app_in_it, new, **how)
            app.click(app.find("update.now") or app.expect("update.again"))
            wait("the end of the download", lambda: not app.find("update.cancel"), 60)
            app.saying("The download couldn’t be verified, so it was deleted.", timeout=60)
            app.shot(f"update-{title}", window)
            assert app.running and version() == old, title
        releases.offer(newer, new)
        releases.cut = True
        app.click("update.again")
        app.saying("The update didn’t work. This version stays as it is.", timeout=60)
        releases.cut, releases.slow = False, True
        app.click("update.again")
        app.expect("update.cancel")
        time.sleep(1.5)
        app.shot("update-loading", window)
        app.click("update.cancel")
        app.expect("update.now")
        releases.slow = False
        place.chmod(0o555)
        app.click("update.now")
        app.saying("Move Nearclip to the Applications folder and try again.")
        place.chmod(0o755)
        assert version() == old and [file.name for file in place.iterdir()] == ["Nearclip.app"], f"left behind: {list(place.iterdir())}"
        # The history leads there as well, and so does the icon in the menu bar.
        history = app.history()
        gear = app.expect("history.settings")
        assert gear.help == app.text("Nearclip %@ is available", new), gear
        park()
        app.shot("update-dot", history)
        app.click(gear)
        app.gone(history)
        click(app.expect(role="MenuBarItem").center, right=True)
        entry = wait("entry in the menu", lambda: app.entries().get(app.text("Update to %@", new)))
        run.screen("update-menu")
        before = app.pid
        click(entry.center)

        def successor():
            """What runs from this folder now. A release does not hand the settings of a test on."""
            # Until its parent asks how it ended, a process is still there for the one that waits for its end. That is only so in this test.
            app.process.poll()
            found = subprocess.run(["pgrep", "-f", f"{app.path}/Contents/MacOS/Nearclip"], capture_output=True, text=True, timeout=20).stdout.split()
            return next((int(pid) for pid in found if int(pid) != before), None)
        app.pid = wait("the new version", successor, 90, 0.5)
        app.process = None
        assert version() == new
        if not is_release:
            app.saying("Updated to %@", new, timeout=20)
            park()
            app.shot("update-done", app.window(app.text("Nearclip Settings")))
            assert not app.find("update.now"), "it offers the version that it is"
        assert [file.name for file in place.iterdir()] == ["Nearclip.app"], f"left behind: {list(place.iterdir())}"
        assert subprocess.run(["codesign", "--verify", "--deep", "--strict", app.path], capture_output=True, timeout=60).returncode == 0
    except Exception:
        run.evidence("updating")
        print("  it shows:", *app.elements(), sep="\n    ", flush=True)
        raise
    finally:
        place.chmod(0o755)
        app.stop()
        releases.http.shutdown()
        # The system knows another app by this name now, and asks once more whether it may look for devices in the network.
        run.app.start()
        for _ in range(25):
            if answer_system():
                break
            time.sleep(0.2)


def taking_back(run):
    """What was just copied is taken back: from the history of all devices and from their clipboards, where the earlier copy returns when Nearclip knows it."""
    app, phone, mistake = run.begin(), run.phone, "Sent by mistake"
    phone.mark()
    desktop("copy", text=mistake)
    clip = phone.expect("the copy", is_clip(text=mistake))["id"]
    history = app.history()
    app.menu(app.row(mistake))
    app.choose(app.text("Take back from all devices"))
    phone.expect("taken back", lambda e: e.get("ev") == "taken_back" and clip in e["ids"])
    app.saying("Taken back, from the clipboards too")
    app.lost(mistake)
    app.shot("taken-back", history)
    wait("nothing on the clipboard", lambda: not desktop.text())
    keys("esc")
    app.gone(history)
    before = run.copy()
    run.receive(phone, "A mistake of the phone")
    phone.send(cmd="delete", id=next(c["id"] for c in history_ids(phone) if c.get("text") == "A mistake of the phone"), back=True)
    wait("the earlier copy", lambda: desktop.text() == before)


def whole_history(run):
    """A Mac that was added without the history of the other devices gets it later, and stays quick with ten thousand items in it."""
    if is_signed(run.path):
        return print("  A signed app keeps its keys in the keychain, where the command line cannot put them.", flush=True)
    run.app.stop()
    app, other = App(run.path, run.shots), run.peer("Archive", "win")
    count, last = 9_000, "filled 8999 of 9000"
    query(other, "fill", "filled", count=count, days=25)
    mac = Peer("swift", f"{shlex.quote(str(run.cli))} --platform mac", "MacBook Pro", state=str(app.folder / "state"))
    pair_qr(other, mac, include_history=False)
    mac.quit()
    try:
        other.mark()
        app.start()
        other.expect("the app", named("peer_up"), timeout=30)
        history = app.history()
        assert not any(e.name.startswith("filled") for e in app.rows()), "it has the history although it did not want it"
        app.shot("history-offer", history)
        started = time.monotonic()
        app.click("history.get")
        app.expect("history.got", timeout=90)
        print(f"  {count} items came in {time.monotonic() - started:.1f} s", flush=True)
        app.shot("history-got", history)
        wait("the end of the note", lambda: not app.find("history.got"), 10)

        def timed(what, most, look):
            began = time.monotonic()
            result = wait(what, look, 10, 0.02)
            took = time.monotonic() - began
            print(f"  {what}: {took:.2f} s", flush=True)
            assert took < most, f"{what} took {took:.2f} s"
            return result
        keys("esc")
        app.gone(history)
        keys("ctrl+cmd+v")
        timed("opening it", 2, lambda: any(e.id == "history.search" and e.focused for e in app.elements()))
        desktop("type", text=last)
        # The number can also be in the last part of another one, which is there by chance.
        timed("finding the oldest item", 2, lambda: (found := [e.name for e in app.rows()]) and all("8999" in name for name in found) and any(name.startswith(last) for name in found))
        keys("esc")
        timed("all of them again", 2, lambda: any(e.name.startswith("filled 0 of") for e in app.rows()))
        # The list goes on when its end is reached.
        history = app.window(holding="history.scope")

        def far():
            for _ in range(6):
                desktop("scroll", at=history.center, lines=-60)
            return any(int(re.match(r"filled (\d+)", e.name)[1]) > 400 for e in app.rows() if e.name.startswith("filled"))
        wait("items far below", far, 30)
        app.shot("history-long", history)
        keys("esc")
        app.gone(history)
    except Exception:
        # Before the app is gone.
        run.evidence("whole-history")
        print("  it shows:", *app.elements(), sep="\n    ", flush=True)
        raise
    finally:
        app.stop()
        other.quit()


def quitting(run):
    """Quitting makes a deletion final and ends a list, and a sheet does not hold it up. Afterwards everything is as it should be."""
    def quit_from_menu():
        app.menu(app.expect(name=app.text("More")))
        app.choose(app.text("Quit Nearclip"))
        app.ended()
    app, phone = run.begin(), run.phone
    run.receive(phone, "Gone for good")
    app.history()
    app.row("Gone for good")
    phone.mark()
    keys("cmd+delete")
    app.saying("Deleted")
    quit_from_menu()
    print("  the phone heard of it before the next start:", any(e.get("ev") == "deleted" for e in phone.events[phone.cursor:]), flush=True)
    app = run.begin()
    wait("the deletion on the phone", lambda: not any(clip.get("text") == "Gone for good" for clip in history_ids(phone)), step=0.5)
    app.history()
    app.lost("Gone for good")
    keys("esc")

    before = run.copy()
    with TextEdit(PERSON) as notes:
        keys("ctrl+cmd+c")
        notes.collect(app)
        keys("cmd+v", "return")
        app.listed("✓ " + PERSON[0], "> " + PERSON[1], PERSON[2])
        app.history()
        quit_from_menu()
        wait("the earlier text on the clipboard", lambda: desktop.text() == before)
        app.start()
        phone.expect("the app", named("peer_up", id=run.id), timeout=30)
        assert not app.windows(), f"after the start: {app.windows()}"
        notes.focus()
        keys("cmd+v")
        assert notes.written() == f"{PERSON[0]}\n{before}", notes.written()
    app.history()
    for text in PERSON:
        app.row(text)
    app.start(show="settings:keeping")
    # It can be further down than the window shows.
    desktop("act", n=app.expect("backup.create").n, action="AXPress")
    app.expect("backup.password")
    desktop("quit", pid=app.pid)
    app.ended()


def register(app):
    """What the system does by itself with an app in the Applications folder, and what its user does once in System Settings: turn the extension on."""
    system = Path("/System/Library")
    for command in ((system / "Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister", "-f", app.path),
                    ("pluginkit", "-a", app.path / "Contents/PlugIns/NearclipShare.appex"), ("pluginkit", "-m", "-v", "-i", Share.EXTENSION),
                    ("pluginkit", "-e", "use", "-i", Share.EXTENSION), ("pluginkit", "-m", "-v", "-i", Share.EXTENSION), (system / "CoreServices/pbs", "-update")):
        done = subprocess.run([str(part) for part in command], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=60)
        print(f"  {Path(command[0]).name} {command[1]}: {done.returncode} {done.stdout.strip()}", flush=True)
    wait("extension that is turned on", lambda: subprocess.run(Share().command, capture_output=True, text=True, timeout=30).stdout.strip() == "there: Nearclip", 30, step=1)


def files_of(peer):
    """The files that arrived there, by their names."""
    peer.mark()
    peer.send(cmd="list_files")
    return [f["name"] for f in peer.expect("files", named("files"))["files"] if f["status"] == "completed"]


def sharing(run):
    """The Share menu of another program: a text for all devices with Return, a file and a folder for one of them with the arrow keys and a click, one that is given
    up with Esc, and one while syncing is paused."""
    app = run.begin()
    phone, laptop = run.peers
    register(app)
    change, text = desktop("clipboard")["change"], "Shared from another program"
    with Share("text", text) as share:
        share.ready()
        assert share.picked() == [app.text("All my devices")], f"picked: {share.picked()}"
        share.shot(run, "share-text")
        keys("return")
        share.expect("share.sent", 5)
        run.screen("share-sent")
        share.ended("shared")
    for peer in run.peers:
        peer.expect("the text", is_clip(text=text))
    folder = Path(tempfile.mkdtemp(prefix="nearclip-files-"))
    (folder / "Trip").mkdir()
    for name in ("Report.txt", "Trip/Tickets.txt"):
        (folder / name).write_text("Garden chairs", "utf-8")
    with Share("file", folder / "Report.txt", folder / "Trip") as share:
        share.ready()
        keys("down", "down", "down", "space")
        # The first one may only give the list the keys, so this does not say which device it is.
        assert len(share.picked()) == 1 and share.picked() != [app.text("All my devices")], f"picked with the keys: {share.picked()}"
        share.pick(app.text("All my devices"))
        share.pick("Studio PC")
        share.shot(run, "share-files")
        click(share.expect("share.send").center)
        share.ended("shared")
    # Other steps have left files there too.
    shared = {"Report.txt", "Trip.zip"}
    wait("both files on the laptop", lambda: shared <= set(files_of(laptop)), step=0.5)
    assert not shared & set(files_of(phone)), f"on the phone: {files_of(phone)}"
    app.history()
    app.menu(app.expect(name=app.text("More")))
    app.choose(app.text("Pause Syncing"), app.text("For 15 minutes"))
    keys("esc")
    for peer in run.peers:
        peer.mark()
    with Share("text", "Not this one") as share:
        share.expect("share.fix")
        assert not share.expect("share.send").enabled, "it can be sent while syncing is paused"
        share.fits()
        share.shot(run, "share-paused")
        click(share.expect("share.fix").center)
        # Without the notice the window is smaller again.
        share.ready()
        keys("esc")
        share.ended("not shared: 3072")
    with Share("text", "After the pause", window="320x180") as share:
        share.ready()
        share.shot(run, "share-small")
        keys("return")
        share.ended("shared")
    for peer in run.peers:
        peer.expect("the text after the pause", is_clip(text="After the pause"))
    assert run.sent() == ["After the pause"], f"sent: {run.sent()}"
    assert desktop("clipboard")["change"] == change, "the clipboard changed"

    # Everybody can open these links. Only the extension gets an answer.
    with socket.create_server(("127.0.0.1", 0)) as server:
        server.settimeout(3)
        key = quote(base64.b64encode(bytes(32)).decode())
        for link in (f"nearclip://share?port={server.getsockname()[1]}&key={key}", "nearclip://share/add-device"):
            subprocess.run(["open", "-a", str(app.path), link], check=True, timeout=30)
        try:
            server.accept()
        except TimeoutError:
            pass
        else:
            raise AssertionError("the app connected to a stranger")
    assert not app.windows(), f"the links opened {app.windows()}"
    # That such links do arrive shows with one for pairing.
    subprocess.run(["open", "-a", str(app.path), "nearclip://pair"], check=True, timeout=30)
    app.window(app.text("Add Device"))


def sharing_alone(run):
    """Without Nearclip running the extension starts it, and nothing of that shows, not even the welcome. It has no devices, as if it had just been installed, and
    its window to add one comes to the front."""
    app = run.app
    app.stop()
    assert not running(app.bundle), "Nearclip still runs"
    with Share("text", "Nobody there") as share:
        share.expect("share.fix", 60)
        pid = running(app.bundle)[0]
        opened = [w for w in desktop.windows() if w.pid == pid and w.height > 40]
        share.fits()
        share.shot(run, "share-alone")
        assert not opened, f"Nearclip opened {opened}"
        click(share.expect("share.fix").center)
        wait("window to add a device in front", lambda: in_front(pid) and any(e.role == "Window" and e.title == app.text("Add Device") for e in desktop.elements(pid)))
        run.screen("share-add-device")
    desktop("quit", pid=pid)
    wait("end of the app", lambda: not running(app.bundle))


def sharing_often(run):
    """The window of the extension opens with the right size every time. When the system loses one, as it does with less than 1 in 100, the next one comes."""
    run.begin()
    Share.missed, times = 0, 8
    for n in range(times):
        with Share("text", f"Number {n + 1}") as share:
            share.ready()
            keys("esc")
            share.ended("not shared: 3072")
    print(f"  the system lost {Share.missed} of {times + Share.missed} windows", flush=True)


def sharing_lost(run):
    """Now and then macOS loses the window of the extension and leaves the window of the program locked; loseWindow in mac_desktop.swift does so on purpose. The
    extension ends itself then, and the program is told and can share again. So does one that was too busy to open the window. A window that is open stays.
    Some programs are not told: macOS can take the broken connection away before they hear that it broke. Nobody can help these, so the next one tries."""
    run.begin()
    for how in ("deaf", "busy"):
        text = f"Shared again by a {how} program"
        for peer in run.peers:
            peer.mark()
        for is_last in (False, False, True):
            with Share("text", text, loses=how) as share:
                if not share.hears():
                    assert not is_last, "three programs in a row were not told"
                    continue
                run.screen(f"share-lost-{how}")
                click(share.expect("again").center)
                started = time.monotonic()
                share.ready()
                print(f"  the next window came after {time.monotonic() - started:.1f} s", flush=True)
                # Longer than the extension waits for a window.
                time.sleep(6)
                share.shot(run, f"share-after-{how}")
                keys("return")
                share.ended("shared")
            break
        for peer in run.peers:
            peer.expect("the text", is_clip(text=text))


def services(run):
    """"Send with Nearclip" in the Services menu of TextEdit, for a text, and of Finder, for files. And the button in the settings for the Share menu."""
    app, name = run.begin(), "Send with Nearclip"
    resources = app.path / "Contents/Resources"
    names = subprocess.run(["plutil", "-convert", "json", "-o", "-", str(resources / "ko.lproj/ServicesMenu.strings")], check=True, capture_output=True, timeout=20).stdout
    assert json.loads(names) == {name: "Nearclip으로 보내기"}
    actions = (resources / "Metadata.appintents/extract.actionsdata").read_text("utf-8")
    for intent in ("SendTextIntent", "SendClipboardIntent", "GetLatestItemIntent"):
        assert f'"{intent}"' in actions, f"Shortcuts does not get {intent}"
    line = "Chosen in the Services menu"
    with TextEdit([line]) as notes:
        keys("cmd+up", "shift+cmd+right")
        choose(notes.pid, "TextEdit", "Services", name)
        for peer in run.peers:
            peer.expect("the text", is_clip(text=line))
    folder = Path(tempfile.mkdtemp(prefix="nearclip-files-"))
    for file in ("Offer.txt", "Plan.txt"):
        (folder / file).write_text("Garden chairs", "utf-8")
    finder = running("com.apple.finder")[0]
    subprocess.run(["open", str(folder)], check=True, timeout=60)
    wait("the folder in Finder", lambda: any(e.name == "Plan.txt" or e.value == "Plan.txt" for e in desktop.elements(finder)), 30)
    bring_to_front(finder)
    keys("cmd+a")
    run.screen("services-finder")
    choose(finder, "Finder", "Services", name)
    for peer in run.peers:
        batch = peer.expect("both files", named("file_batch"))
        assert sorted(f["name"] for f in batch["files"]) == ["Offer.txt", "Plan.txt"], batch
    keys("cmd+w")
    assert not app.windows(), f"it opened {app.windows()}"
    program = "com.apple.systempreferences"

    def listed():
        """Nearclip in the list of System Settings, or "crashed"."""
        app.start(show="settings:general")
        # It can be further down than the window shows.
        desktop("act", n=app.expect("settings.shareMenu").n, action="AXPress")
        wait("System Settings", lambda: running(program), 30)
        return wait("list with Nearclip in System Settings",
                    lambda: "crashed" if not running(program) else [e.name for e in desktop.elements(running(program)[0]) if e.name == "Nearclip"], 30)
    try:
        shown = listed()
        if shown == "crashed":
            answer_system()
            shown = listed()
        print("  System Settings show:", shown, flush=True)
        assert "Nearclip" in shown, shown
    finally:
        pid = next(iter(running(program)), 0)
        time.sleep(1)
        run.screen("share-system-settings")
        print("  System Settings:", *[e for e in (desktop.elements(pid) if pid else ()) if e.role in ("Window", "Sheet", "StaticText", "CheckBox", "Button")], sep="\n    ", flush=True)
        end_program(program)


class Watch(threading.Thread):
    """Notes when the clipboard changes, without reading it."""

    def __init__(self):
        super().__init__(daemon=True)
        self.changes, self.known = [], desktop("clipboard")["change"]
        self.start()

    def run(self):
        while not self.changes:
            time.sleep(0.5)
            if desktop("clipboard")["change"] != self.known:
                self.changes.append(time.monotonic())


def lasting(run, first, second):
    """A code of the phone and a card number, one after the other on the clipboard. What comes next in the run leaves this clipboard alone."""
    # The number that is the newest item already would not go to the phone again.
    app, phone, number = run.begin(), run.phone, CARD if first == "code" else OTHER_CARD

    def code():
        phone.send(cmd="send_text", text=CODE, otp=True)
        sent = time.monotonic()
        app.click("toast.code.copy")
        wait("the code on the clipboard", lambda: desktop.text() == CODE)
        return sent

    def card():
        phone.mark()
        with TextEdit([number]) as source:
            source.copy(0)
            phone.expect("card number", is_clip(text=number))
            return time.monotonic()
    puts = {"code": code, "card": card}
    earlier = puts[first]()
    # So that it shows which of the two times was over.
    time.sleep(max(0, earlier + 10 - time.monotonic()))
    run.over = puts[second]() + 180
    assert run.over - 180 - earlier < 60, "the first one would not have been over in time"
    run.watch = Watch()


def cleared(run):
    """The time of the first one changed nothing. The second one was gone after three minutes."""
    wait("change of the clipboard", lambda: run.watch.changes, max(1, run.over + 10 - time.monotonic()), step=0.5)
    late = run.watch.changes[0] - run.over
    print(f"  cleared {late:+.1f} s from when its time was over", flush=True)
    assert -4 < late < 5
    held = desktop("clipboard", read=True)
    assert "text" not in held, f"on the clipboard: {held}"


def no_crashes(run):
    """The app never went away by itself and always quit when it was asked to."""
    reports = [path for path in (Path.home() / "Library/Logs/DiagnosticReports").glob("Nearclip*") if path.stat().st_mtime > run.started]
    for path in reports:
        shutil.copy(path, run.shots)
    apps = [run.app, *(shown[0] for shown in run.shown.values())]
    assert not reports and not any(app.hung for app in apps), f"reports: {reports}, did not quit: {sum(app.hung for app in apps)} times"


# ---------------------------------------------------------------------- for looking at

SAMPLES = {
    "en": {"person": ("Jordan Lee", "+1 415 555 0132", "1 Ferry Building, San Francisco"),
           "notes": ("The address has changed, please use the new one.", "The train is late, please start without me."),
           "replies": ("Thanks, I’ll get back to you soon.", "Kind regards, Jordan"),
           "mail": "jordan@example.com", "folders": ("Work", "Family and friends"), "keywords": ("Address", "Newsletter", "Invoices"),
           "link": "https://en.wikipedia.org/wiki/Clipboard_(computing)", "title": "Clipboard (computing) - Wikipedia",
           "long": ("Meeting on Thursday", "", "1. Which rooms are free in March?", "2. Anna sends the offer to the printer.",
                    "3. The new address goes on the invoice, the website and the letterhead.", "", "We meet again next Thursday at ten."),
           "invoice": ("Invoice 2027-118", "Garden chairs, 4 pieces", "Total 348.50 EUR")},
    "ko": {"person": ("홍길동", "010-1234-5678", "서울특별시 중구 세종대로 110"),
           "notes": ("주소가 바뀌었어요. 새 주소로 보내 주세요.", "기차가 늦어요. 먼저 시작해 주세요."),
           "replies": ("안녕하세요, 곧 연락드릴게요.", "감사합니다. 홍길동 드림"),
           "mail": "hong@example.com", "folders": ("업무", "가족과 친구"), "keywords": ("메일", "뉴스레터", "청구서"),
           "link": "https://ko.wikipedia.org/wiki/클립보드", "title": "클립보드 - 위키백과",
           "long": ("목요일 회의", "", "1. 3월에 비어 있는 회의실을 확인하기", "2. 지은 님이 인쇄소에 견적서를 보내기", "3. 청구서와 웹사이트, 편지지에 새 주소를 넣기", "",
                    "다음 회의는 다음 주 목요일 열 시예요."),
           "invoice": ("청구서 2027-118", "정원 의자 4개", "합계 348,500원")},
}


def settle_in(run, language):
    """An app with a clipboard of its own, a phone, a laptop, and something of everything in its history."""
    samples = SAMPLES[language]
    app = App(run.path, run.shots, board=f"nearclip-looks-{os.getpid()}-{language}")
    phone, laptop = devices = run.peer("Pixel 9", "android"), run.peer("MacBook Pro", "mac")
    run.shown[language] = app, phone, laptop
    app.start(language)
    for device in devices:
        device.send(cmd="pair_code", host="127.0.0.1", port=app.port)
        app.expect(name=app.text("Add"), role="Button")
        if device is phone:
            app.shot(f"{language}-pairing")
        app.press("Add")
        device.expect("paired", named("paired"))

    def send(device, **what):
        device.send(**what)
        time.sleep(0.3)
    # The app looks through the newest picture first.
    for name, what in (("Invoice", {"lines": samples["invoice"]}), ("Code", {"code": "https://example.com/menu"})):
        send(laptop, cmd="send_image", path=str(picture(name, width=900, height=600, **what)), mime="image/png")
    send(phone, cmd="send_text", text="rgb(242, 100, 52)")
    send(phone, cmd="send_text", text=CARD)
    send(laptop, cmd="send_text", text="\n".join(samples["long"]), app="Microsoft Outlook")
    send(laptop, cmd="send_text", text=samples["link"], app="Safari")
    link = next(clip["id"] for clip in history_ids(laptop) if clip.get("text") == samples["link"])
    send(laptop, cmd="title", id=link, title=samples["title"])
    send(laptop, cmd="link_picture", id=link, data=page_picture(samples["title"].split(" - ")[0]))
    for text in reversed(samples["person"]):
        send(phone, cmd="send_text", text=text)
    snippets = {}
    for text in (*samples["replies"], samples["mail"]):
        phone.mark()
        phone.send(cmd="snippet", text=text)
        snippets[text] = phone.expect("snippet", named("snippet"))["id"]
    work, family = samples["folders"]
    send(phone, cmd="folder", ids=[snippets[text] for text in samples["replies"]], name=work)
    send(phone, cmd="folder", ids=[snippets[samples["mail"]]], name=family)
    send(phone, cmd="keywords", ids=[snippets[samples["mail"]]], words=samples["keywords"])


def look(run, language, dark):
    """What is new in 1.7 and 1.8, in this language and appearance, for a person to look at afterwards."""
    if language not in run.shown:
        settle_in(run, language)
    app, *devices = run.shown[language]
    phone, samples = devices[0], SAMPLES[language]
    name, number, address = samples["person"]
    prefix = f"{language}-{'dark' if dark else 'light'}"

    def start(show="none"):
        for device in devices:
            device.mark()
        app.start(language, dark, show)
        for device in devices:
            device.expect("the app", named("peer_up"), timeout=30)

    def shot(title, *windows):
        app.shot(f"{prefix}-{title}", *windows)

    def dialog(title, entry, control):
        """Opens a dialog over the list with an entry of the open menu, and closes it again."""
        app.choose(*entry)
        app.expect(control)
        shot(title, history)
        app.press("Cancel")

    start()
    phone.send(cmd="send_text", text=samples["notes"][dark])
    app.saying("Copied from %@", "Pixel 9")
    shot("notice")
    phone.send(cmd="send_text", text=CODE, otp=True)
    app.expect("toast.code.copy")
    shot("notice-code")
    app.click("toast.code.dismiss")

    start("panel")
    history = app.window(holding="history.scope")
    app.row(name)
    shot("history", history)
    run.screen(f"{prefix}-history-screen")
    for key, title, place, what in (("Text", samples["long"][0], 0, "text"), ("Links", samples["title"], 0, "link"), ("Images", app.text("Image"), 0, "code"),
                                    ("Images", app.text("Image"), 1, "picture")):
        app.press(key)
        app.row(title)
        shot(f"history-{what}", history)
        app.menu([row for row in app.rows() if row.name.startswith(title)][place])
        app.choose(app.text("View larger"))
        view = app.window(app.text("View larger"))
        if what == "code":
            app.expect("large.qrOpen", timeout=60)
        shot(f"large-{what}", view)
        app.click(next(e for e in app.elements() if e.kind == "CloseButton"))
        app.gone(view)
        app.menu([row for row in app.rows() if row.name.startswith(title)][place])
        shot(f"menu-{what}", app.still()[0])
        app.close_menu()
    if ON_RUNNER:
        # Both levels of the menu of a text, as they stand on the screen.
        app.press("All")
        app.menu(app.row(address))
        app.open_submenu(lambda: app.click(app.entries()[app.text("More")]))
        run.screen(f"{prefix}-menu-more-screen")
        app.close_menu()

    app.press("Pinned")
    reply = samples["replies"][0]
    app.row(reply)
    shot("folders", history)
    app.menu(app.row(samples["mail"]))
    app.choose(app.text("Edit keywords…"))
    app.expect("keywords.field")
    shot("keywords", history)
    app.click("keywords.done")
    app.click("folder.header")
    shot("folder-closed", history)
    app.click("folder.header")
    app.menu(app.row(reply))
    shot("menu-pinned", app.still()[0])
    dialog("shortcut", [app.text("Set shortcut…")], "shortcut.save")
    app.menu(app.row(reply))
    dialog("folder-name", [app.text("Move to folder"), app.text("New folder…")], "folder.save")
    app.click("history.newSnippet")
    app.expect("snippet.save")
    shot("snippet", history)
    app.press("Cancel")

    app.press("All")

    def filtered(entry, control, says=None, picture=None):
        """Chooses in the menu of the filters. On macOS 26 an entry that is pressed through Accessibility now and then only closes the menu, or the one above it is chosen. With
        the mouse that never happened."""
        for is_last in (False, False, True):
            app.menu(app.expect("history.scope"))
            if picture:
                shot(picture, app.still()[0])
            app.choose(entry)
            try:
                return wait(f"'{entry}' as a filter", lambda: next((e for e in app.elements() if e.id == control and (says or entry) in e.name), None), 5)
            except AssertionError:
                if is_last:
                    raise
                print(f"  '{entry}' had no effect", flush=True)

    filtered("Pixel 9", "history.scope.device", picture="filter-menu")
    shot("filter-device", history)
    filtered(app.text("Yesterday"), "history.scope.date")
    app.saying("No matches")
    shot("filter-nothing", history)
    app.click("history.scope.clear")
    filtered(app.text("Choose a day…"), "history.scope.done", says=app.text("Done"))
    shot("filter-day", app.still()[0])
    app.click("history.scope.done")
    app.click("history.scope.date")
    app.menu(app.row(number))
    app.choose(app.text("Delete from All Devices"))
    app.expect("deletion.undo")
    shot("deleted", history)
    app.click("deletion.undo")

    for key, text in (("All", name), ("All", number), ("Images", app.text("Image")), ("All", address)):
        app.press(key)
        app.menu(app.row(text))
        app.choose(app.text("Select"))
    shot("picked", history)
    app.click("pick.queue")
    card = app.card()
    app.listed("> " + name, number, "900×600", address)
    shot("queue", card)
    run.screen(f"{prefix}-queue-screen")
    app.click("queue.skip")
    app.click("queue.skip")
    app.listed("✓ " + name, "✓ " + number, "> 900×600", address)
    shot("queue-half", card)
    for title, what, said in (("queue-paused", {"text": PASSWORD, "concealed": True}, "Something else is on the clipboard."),
                              ("queue-paused-file", {"files": [str(app.log)]}, "Only text and images can be added.")):
        # Without a key, a copy within two seconds is the answer of another program to the list.
        time.sleep(2.2)
        desktop("copy", board=app.board, **what)
        app.saying(said)
        shot(title, card)
        app.click("queue.continue")

    if ON_RUNNER:
        # A program that reads every change, and a click that may have been a paste.
        for _ in range(3):
            desktop("clipboard", board=app.board, read=True)
            time.sleep(0.4)
        # Not on the wallpaper: with that the system shows the desktop, and moves all windows away.
        click([card.left + 60, card.top + 22])
        app.saying("Another app reads the clipboard too, so Nearclip can’t tell when you paste. Press Skip after each paste.")
        shot("queue-reader", card)
    app.click("queue.skip")
    app.click("queue.skip")
    app.saying("All pasted", timeout=4)
    shot("queue-done", card)
    app.gone(card)
    start("panel")
    app.menu(app.expect(name=app.text("More")))
    shot("menu-more", app.still()[0])
    app.choose(app.text("Paste in order"))
    shot("queue-empty", app.card())
    app.click("queue.close")

    # The history along the bottom of the screen.
    app.stop()
    app.set(look="bar")
    start("panel-centered")
    row = app.window(holding="history.scope")
    app.clip_card(name)
    shot("bottom", row)
    run.screen(f"{prefix}-bottom-screen")
    app.press("Pinned")
    app.clip_card(samples["mail"])
    shot("bottom-pinned", row)
    app.menu(app.clip_card(samples["mail"]))
    app.choose(app.text("Edit keywords…"))
    app.expect("keywords.field")
    shot("bottom-keywords", row)
    app.click("keywords.done")
    app.click("history.newSnippet")
    app.expect("snippet.save")
    shot("bottom-snippet", row)
    app.press("Cancel")
    app.press("Links")
    app.menu(app.clip_card(samples["title"]))
    app.choose(app.text("View larger"))
    view = app.window(app.text("View larger"))
    run.screen(f"{prefix}-bottom-large-screen")
    app.click(next(e for e in app.elements() if e.kind == "CloseButton"))
    app.gone(view)
    app.press("All")
    app.press("Smaller cards")
    app.clip_card(name)
    shot("bottom-small", row)
    app.stop()
    app.set(look=None, smallCards=None)
    start("settings:devices")
    settings(run, app, prefix)


def settings(run, app, prefix):
    """Every page of the settings from top to bottom, what its search finds, and the sheets."""
    window = app.window(app.text("Nearclip Settings"))
    tall = next(e for e in app.elements() if e.depth == 1 and e.role == "Window")
    desktop("set", n=tall.n, attribute="AXSize", to=[900, desktop("state")["screen"][1] - 110])

    def sheet(title, opened, *closing):
        """A picture of the sheet that opened, once this control is there. Clicks on the others end it."""
        app.expect(opened)
        front = app.still()[0]
        app.shot(f"{prefix}-{title}", front)
        for control in closing:
            app.click(control)
        app.gone(front)
    for page, control in (("devices", "devices.check"), ("window", "settings.look.bar"), ("exchange", "settings.filesFolder"), ("keeping", "backup.create"),
                          ("privacy", "settings.detectSensitive"), ("keys", None), ("general", "settings.shareMenu")):
        app.click("settings.page." + page)
        if control:
            app.expect(control)
        else:
            app.saying("In the history window")
        # The page takes the whole window, so its scroll bar is the last one.
        bars = [e for e in app.elements() if e.role in ("ScrollBar", "ValueIndicator") and e.height > e.width]
        count = math.ceil(bars[-2].height / bars[-1].height - 0.1) if len(bars) > 1 else 1
        for part in range(count):
            if count > 1:
                desktop("set", n=bars[-2].n, attribute="AXValue", to=part / (count - 1))
            app.shot(f"{prefix}-settings-{page}{f'-{part + 1}' if part else ''}", window)
        if page == "window":
            run.screen(f"{prefix}-settings-screen")
        elif page == "devices":
            app.click("devices.ownRule")
            app.click("rule.times")
            # Left on, this app would keep out what comes at other times.
            sheet("rules-this", "rule.from", "rule.times", "rule.done")
            app.click(next(e for e in app.elements() if e.role == "Button" and e.help == app.text("Sync settings…")))
            sheet("rules-device", "policy.done", "policy.done")
            app.click("devices.check")
            sheet("check", "check.ok", "check.done")
        elif page == "keeping":
            app.click("backup.create")
            sheet("backup", "backup.password", "backup.cancel")


# ---------------------------------------------------------------------- building and running

def newest_xcode():
    """The app needs the SDK of Xcode 26 or later, and macos-15 starts with an older one. Where there is a 26 it is that one, the others build with the newest."""
    found = []
    for path in Path("/Applications").glob("Xcode*.app"):
        version = plistlib.loads((path / "Contents/version.plist").read_bytes())["CFBundleShortVersionString"]
        found.append(([int(part) for part in version.split(".")], str(path / "Contents/Developer")))
    return max([each for each in found if each[0][0] == 26] or found)[1]


def build(folder, app, cli):
    """The helper, and the app and the command line peer when they are not given, all at the same time."""
    commands = {"mac_desktop": ["swiftc", "-O", "-swift-version", "5", "-o", folder / "mac_desktop", Path(__file__).with_name("mac_desktop.swift")]}
    if ON_RUNNER:
        SecondDisplay.program = folder / "mac_display"
        commands["mac_display"] = ["clang", "-fobjc-arc", "-framework", "Cocoa", "-o", SecondDisplay.program, Path(__file__).with_name("mac_display.m")]
    if not cli:
        commands["nearclip-cli"] = ["swift", "build", "--package-path", ROOT / "apple/NearclipKit", "--product", "nearclip-cli"]
    if not app:
        commands["Nearclip"] = ["xcodebuild", "-project", ROOT / "apple/Nearclip.xcodeproj", "-scheme", "Nearclip", "-configuration", "Debug", "-destination", "platform=macOS",
                                "-derivedDataPath", folder / "app", "build"]
    started, processes = time.monotonic(), {}
    for name, command in commands.items():
        with open(folder / f"{name}.log", "w") as log:
            processes[name] = subprocess.Popen([str(part) for part in command], stdout=log, stderr=subprocess.STDOUT)
    for name, process in processes.items():
        if process.wait(1200):
            lines = (folder / f"{name}.log").read_text("utf-8", "replace").splitlines()
            print(*([line for line in lines if "error:" in line] or lines)[-40:], sep="\n", flush=True)
            raise SystemExit(f"{name} does not build")
        print(f"built {name} ({time.monotonic() - started:.0f} s)", flush=True)
    return app or folder / "app/Build/Products/Debug/Nearclip.app", cli or ROOT / "apple/NearclipKit/.build/debug/nearclip-cli"


STEPS = {
    "looking-around": looking_around, "pairing": pairing, "pasting": pasting,
    # Without the permission to control the computer, as in the edition of the App Store, the system does not say that V is down.
    "many": lambda run: many(run, True), "many-untrusted": lambda run: many(run, False),
    "fresh": lambda run: fresh(run, True), "fresh-untrusted": lambda run: fresh(run, False),
    "busy": lambda run: busy(run, True), "busy-untrusted": lambda run: busy(run, False),
    "rapid": lambda run: rapid(run, True), "rapid-untrusted": lambda run: rapid(run, False),
    "clicking": clicking, "arranging": arranging, "pictures": pictures, "interrupted": interrupted,
    "secret": lambda run: secret(run, True), "secret-untrusted": lambda run: secret(run, False),
    "reading": lambda run: reading(run, True), "reading-untrusted": lambda run: reading(run, False),
    "shortcuts": lambda run: shortcuts(run, True), "shortcuts-untrusted": lambda run: shortcuts(run, False),
    "viewing": viewing, "undoing": undoing, "keyboard": keyboard, "icon": icon, "quitting": quitting,
    "choosing": lambda run: choosing(run, True), "choosing-untrusted": lambda run: choosing(run, False),
    "keywords": keywords, "korean": korean, "bottom": bottom, "displays": displays, "full-screen": full_screen, "finding": finding, "previews": previews,
    "meaning": meaning, "around": around, "staying": staying, "splitting": splitting, "entering": entering, "sorting": sorting, "taking-back": taking_back,
    "whole-history": whole_history, "folders": folders, "changing": changing, "holding": holding, "updating": updating,
    "sharing": sharing, "sharing-alone": sharing_alone, "sharing-often": sharing_often, "services": services,
    "sharing-lost": sharing_lost,
    # While these wait for the clipboard to be cleared, the looks have one of their own.
    "lasting-code-card": lambda run: lasting(run, "code", "card"),
    "looks-en-light": lambda run: look(run, "en", False), "looks-en-dark": lambda run: look(run, "en", True),
    "cleared-card": cleared,
    "lasting-card-code": lambda run: lasting(run, "card", "code"),
    "looks-ko-light": lambda run: look(run, "ko", False), "looks-ko-dark": lambda run: look(run, "ko", True),
    "cleared-code": cleared,
    "no-crashes": no_crashes,
}


def too_late(*_):
    raise TimeoutError("the step took too long")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--app", type=Path)
    parser.add_argument("--newer", type=Path, help="a newer version, signed like the app, for the step \"updating\"")
    parser.add_argument("--cli", type=Path)
    parser.add_argument("--shots", type=Path, default=Path(tempfile.gettempdir()) / "nearclip-mac-shots")
    parser.add_argument("--only", default="", help="names of steps or their beginnings, separated by commas")
    args = parser.parse_args()
    args.shots.mkdir(parents=True, exist_ok=True)
    folder = Path(tempfile.mkdtemp(prefix="nearclip-mac-"))
    if ON_RUNNER:
        os.environ["DEVELOPER_DIR"] = newest_xcode()
    app, cli = build(folder, args.app, args.cli)
    desktop.start(folder / "mac_desktop")
    signal.signal(signal.SIGALRM, too_late)
    if ON_RUNNER:
        try:
            settle_network()
        except Exception:
            # The steps answer the question too.
            traceback.print_exc()

    run = Run(app, cli, args.shots, args.newer)
    run.started = time.time()
    only = [name for name in args.only.split(",") if name]
    try:
        for name, function in STEPS.items():
            # Keys, the mouse and the clipboard belong to whoever uses this Mac.
            if (ON_RUNNER or name.startswith("looks")) and (not only or any(name.startswith(start) for start in only)):
                run.step(name, lambda: function(run))
    finally:
        for app, *devices in ((run.app, *run.peers), *run.shown.values()):
            try:
                app.stop()
            except Exception:
                # Nothing stays behind on a Mac that somebody uses, whatever went wrong.
                traceback.print_exc()
                if app.running:
                    os.kill(app.pid, signal.SIGKILL)
            for device in devices:
                device.quit()
                (args.shots / f"{app.suite}-{device.name}.log").write_text("\n".join(device.log), "utf-8")
            for log in (app.log, app.queue_log):
                if log.exists():
                    shutil.copy(log, args.shots / f"{app.suite}-{log.name}")
            subprocess.run(["defaults", "delete", app.suite], capture_output=True, timeout=20)
            (Path.home() / f"Library/Preferences/{app.suite}.plist").unlink(missing_ok=True)
    print("failed:", ", ".join(run.failures) or "nothing", flush=True)
    return 1 if run.failures else 0


if __name__ == "__main__":
    sys.exit(main())
