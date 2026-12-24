#!/usr/bin/env python3
"""Runs the Windows app on the desktop of a CI runner and works it like a person: real mouse and keyboard input, the real
clipboard, and real peers on 127.0.0.1. UI Automation finds the controls; every step leaves screenshots.

  pip install comtypes pillow
  python tools/acceptance/windows_ci.py [--app Nearclip.exe] [--cli Nearclip.Cli.exe] [--shots DIR] [--only prompts,toasts]
"""
import argparse, json, os, platform, shlex, shutil, socket, subprocess, sys, tempfile, time, traceback
from pathlib import Path
from xml.etree import ElementTree

from PIL import ImageChops, ImageDraw, ImageFont, Image

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import windows_desktop as desktop
from tools.acceptance.windows_desktop import keys, wait
from tools.interop.run import Peer, history_ids, is_clip, local_uri, pair_qr

APP = ROOT / "windows/src/Nearclip.App/bin/x64/Debug/net10.0-windows10.0.22621.0/win-x64/Nearclip.exe"
CLI = ROOT / "windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli.exe"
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


def named(name, **fields):
    """An event of a peer."""
    return lambda e: e.get("ev") == name and all(e.get(key) == value for key, value in fields.items())


class App:
    """The app with a data folder of its own."""

    def __init__(self, exe):
        self.exe = str(exe)
        self.data = Path(tempfile.mkdtemp(prefix="nearclip-app-"))
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.port = s.getsockname()[1]
        self.env = dict(os.environ, NEARCLIP_DATA=str(self.data), NEARCLIP_PORT=str(self.port))
        self.settings(onboardingDone=True, loginItemInitialized=True, theme="light")
        self.process = None

    def settings(self, **values):
        """Settings for the next start."""
        file = self.data / "settings.json"
        known = json.loads(file.read_text("utf-8")) if file.exists() else {}
        file.write_text(json.dumps(known | values), "utf-8")

    def start(self, language="en-US"):
        self.stop()
        texts = ElementTree.parse(ROOT / f"windows/src/Nearclip.App/Strings/{language}/Resources.resw")
        self.texts = {entry.get("name"): entry.findtext("value") for entry in texts.iter("data")}
        self.process = subprocess.Popen([self.exe, "--background", "--lang", language], env=self.env)
        # Before that, a second launch could become the running app itself.
        wait("start of the app", lambda: desktop.user32.FindWindowW("NearclipMessageWindow", None), 30)

    def run(self, *arguments):
        """A second launch, which hands its arguments over to the running app."""
        subprocess.run([self.exe, *arguments], env=self.env, timeout=30, check=True)

    def stop(self):
        if self.process is None or self.process.poll() is not None:
            return
        self.run("--quit")
        self.process.wait(20)

    def text(self, key, *arguments):
        return self.texts[key].format(*arguments)

    # What it shows

    def windows(self):
        return desktop.windows(self.process.pid)

    def elements(self):
        return [e for window in self.windows() for e in desktop.elements(window)]

    def find(self, id=None, name=None, kind=None, anywhere=False):
        """The first visible control with this automation id, name or type; anywhere: also one that has to be scrolled into view."""
        for e in self.elements():
            if (id is None or e.id == id) and (name is None or e.name == name) and (kind is None or e.kind == kind) and (anywhere or not e.offscreen and any(e.size)):
                return e

    def expect(self, id=None, name=None, kind=None, timeout=10):
        return wait(f"control {id or name or kind}", lambda: self.find(id, name, kind), timeout)

    def window(self, title=None, holding=None, timeout=10):
        """The window whose title contains this text or that has this control."""
        def look():
            for window in self.windows():
                if title and title in window.title.replace("\u2060", "") or holding and any(e.id == holding and not e.offscreen for e in desktop.elements(window)):
                    return window
        return wait(f"window '{title or holding}'", look, timeout)

    def click(self, element, button="left", holding=""):
        """Clicks the middle of a control, which has to be in view for that."""
        if isinstance(element, str):
            element = self.expect(element)
        top = desktop.window_at(*element.center)
        assert top.process == self.process.pid, f"{element} is covered by {top}"
        desktop.click(*element.center, button, holding)

    def press(self, key, *arguments):
        """Clicks the button with this text."""
        name = self.text(key, *arguments)
        button = wait(f"button {name}", lambda: self.find(name=name, kind="Button", anywhere=True))
        if button.offscreen:
            button.pattern("ScrollItem").ScrollIntoView()
            time.sleep(0.4)
        self.click(self.expect(name=name, kind="Button"))

    def close(self, window):
        desktop.user32.PostMessageW(window.handle, 0x10, 0, 0)
        wait(f"end of {window}", lambda: not window.visible)

    def gone(self, timeout=10):
        wait("end of all windows", lambda: not self.windows(), timeout)

    # The history

    def history(self):
        self.run("--show", "flyout")
        return self.window(holding="Search")

    def row(self, text):
        """The item of the history whose title starts like this."""
        def look():
            for e in self.elements():
                if e.kind == "ListItem" and not e.id and e.name.startswith(text):
                    if not e.offscreen and e.size[1] > 40:
                        return e
                    e.pattern("ScrollItem").ScrollIntoView()
                    time.sleep(0.3)
                    return None
        return wait(f"item '{text}'", look)

    def menu(self, row):
        """Opens the menu of an item. The entries by name."""
        self.click(row, "right")
        self.expect(name=self.text("DeleteEverywhere"), kind="MenuItem")
        time.sleep(0.3)
        return self.entries()

    def entries(self):
        """The menu entries in view, without those of the title bar."""
        return {e.name: e for e in self.elements() if e.kind == "MenuItem" and not e.offscreen and any(e.size) and e.name != "System"}

    def choose(self, key, *arguments):
        """Clicks the menu entry with this text."""
        self.click(self.expect(name=self.text(key, *arguments), kind="MenuItem"))
        time.sleep(0.3)

    def close_menu(self):
        while self.entries():
            keys("esc", pause=0.4)
        assert self.find("Search"), "Esc in a menu closed the history"


class Run:
    def __init__(self, app, cli, shots):
        self.app, self.cli, self.shots = app, cli, shots
        self.clipboard = desktop.Clipboard()
        self.peers, self.failures = [], []

    def peer(self, name, kind, version="1.6.0"):
        peer = Peer("dotnet", f"{shlex.quote(str(self.cli))} --platform {kind} --app-version {version}", name)
        self.peers.append(peer)
        return peer

    def begin(self, language="en-US", theme="light", **settings):
        """A fresh start of the app, connected to the devices that are on."""
        self.app.stop()
        self.app.settings(theme=theme, paused=False, **settings)
        for peer in self.peers:
            if peer.proc.poll() is None:
                peer.mark()
            else:
                peer.restart()
        self.app.start(language)
        for peer in self.peers:
            peer.expect("the app", named("peer_up"), timeout=30)
        park()
        return self.app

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

    def step(self, name, function):
        started = time.monotonic()
        try:
            function()
            print(f"PASS {name} ({time.monotonic() - started:.0f} s)", flush=True)
        except Exception as e:
            self.failures.append(name)
            print(f"FAIL {name} ({time.monotonic() - started:.0f} s): {e}", flush=True)
            traceback.print_exc()
            try:
                print("  in front:", desktop.Window(desktop.user32.GetForegroundWindow()), flush=True)
                desktop.picture().save(self.shots / f"FAIL-{name}.png")
                with open(self.shots / f"FAIL-{name}.txt", "w", encoding="utf-8") as file:
                    for window in self.app.windows():
                        print(window, *desktop.elements(window), sep="\n  ", file=file)
            except Exception:
                traceback.print_exc()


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


def nothing_sent(peer, seconds=1.5):
    """No clip reached the peer since its last mark."""
    time.sleep(seconds)
    sent = [e for e in peer.events[peer.cursor:] if e.get("ev") == "clip"]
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


# ---------------------------------------------------------------------- the steps

def probe(run):
    """What kind of desktop this is."""
    fonts = {name: os.path.exists(rf"C:\Windows\Fonts\{name}") for name in
             ("SegoeIcons.ttf", "segmdl2.ttf", "SegUIVar.ttf", "malgun.ttf", "msyh.ttc", "msjh.ttc", "YuGothM.ttc", "CascadiaMono.ttf")}
    print("Windows", platform.version(), platform.win32_edition(), "fonts", fonts, flush=True)
    ocr = r"C:\Windows\OCR"
    print("text recognition", os.listdir(ocr) if os.path.isdir(ocr) else None, flush=True)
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
    for page in ("general", "devices", "privacy", "history", "about"):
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
    for name, arguments in (("history", ["--show", "flyout"]), ("prompt", ["--show", "prompt:Pixel 9"]), ("prompt-again", ["--show", "prompt:Pixel 9"]),
                            ("settings", ["--show", "settings:general"]), ("add", ["--show", "add"])):
        started = time.monotonic()
        second = subprocess.Popen([app.exe, *arguments], env=app.env)
        window = wait("window", lambda: next(iter(app.windows()), None), step=0.005)
        frames = []
        while time.monotonic() - started < 3:
            left, top, right, bottom = window.rect
            frame = desktop.picture((left + 10, top + 40, right - 10, bottom - 10))
            frames.append((time.monotonic() - started, sum(frame.convert("L").resize((1, 1)).getdata()), frame))
        second.wait(10)
        print(" ", name, " ".join(f"{at:.2f}:{light}" for at, light, _ in frames[:40]), flush=True)
        max(frames, key=lambda f: f[1])[2].save(run.shots / f"flash-{name}.png")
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

    phone.send(cmd="send_text", text="482913", otp=True)
    app.expect("CopyButton")
    toast = app.window(holding="TitleText")
    run.shot("toast-code", toast, margin=12)
    check_buttons(toast, "CopyButton", "NotNowButton")
    app.click("CopyButton")
    park()
    wait("code on the clipboard", lambda: clipboard.text() == "482913")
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
        phone.send(cmd="send_text", text=text)
    phone.send(cmd="send_image", path=picture_of(INVOICE), mime="image/png")
    image = next(clip for clip in history_ids(phone) if clip["kind"] == "image")
    phone.send(cmd="image_text", id=image["id"], text="\n".join(INVOICE))
    phone.send(cmd="send_text", text=RICH, html=RICH_HTML)
    phone.send(cmd="snippet", text=SNIPPET)
    time.sleep(1)
    clipboard.copy(CARD)
    phone.expect("card number", is_clip(text=CARD))


def center(window):
    left, top, right, bottom = window.rect
    return (left + right) // 2, (top + bottom) // 2


def history(run):
    """The history with every kind of item, their menus, and links on other devices."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    fill_history(run)
    app.gone()
    window = app.history()
    run.shot("history")
    desktop.scroll(*center(window), -30)
    run.shot("history-end")
    desktop.scroll(*center(window), 30)
    delete, select, qr, send, pin = (app.text(key) for key in ("DeleteEverywhere", "Select", "ShowQr", "Files_SendToDevice", "Pin"))
    copy, call = app.text("Copy"), [app.text("ActionCallOn", name) for name in ("Pixel 9", LONG_NAME)]
    for name, text, wanted in (
            ("snippet", "Hello, see you", [copy, app.text("Edit"), qr, send, app.text("Unpin"), select, delete]),
            ("card", "Card number", [copy, app.text("Show"), send, delete]),
            ("rich", RICH, [copy, app.text("CopyPlain"), qr, send, pin, select, delete]),
            ("image", "Image, from", [copy, app.text("CopyText"), send, pin, select, delete]),
            ("color", COLOR, [copy, app.text("CopyAs"), qr, send, pin, select, delete]),
            ("link", "example.com", [copy, app.text("CopyClean"), app.text("OpenLink"), app.text("OpenOn"), qr, send, pin, select, delete]),
            ("place", PLACE[:4], [copy, app.text("ActionMaps"), qr, send, pin, select, delete]),
            ("dinner", DINNER[:20], [copy, app.text("ActionCalendar", "Dec 31, 2027 7:30 PM"), *call, qr, send, pin, select, delete])):
        entries = app.menu(app.row(text))
        run.shot(f"menu-{name}")
        assert [entry.replace("\u202f", " ") for entry in entries] == wanted, f"the menu of {name} has {list(entries)}"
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
    """Several items with Ctrl+click, Shift+click and the keyboard: copied together, and deleted after a question."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    for text in ("One", "Two", "Three", "Four", "Five"):
        phone.send(cmd="send_text", text=text)
    wait("clips", lambda: clipboard.text() == "Five")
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
    check_buttons(window, "PickCopy", "PickDelete", "PickCancel")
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
    app.click("PickDelete")
    app.expect(name=app.text("DeleteSelectedTitle", 2))
    run.shot("select-delete")
    phone.mark()
    app.click("PrimaryButton")
    wait("two deletions", lambda: sum(e.get("ev") == "deleted" for e in phone.events[phone.cursor:]) == 2)
    wait("the end of the rows", lambda: not any(e.kind == "ListItem" and e.name.startswith(("One", "Two")) for e in app.elements()))
    run.shot("select-deleted")


def keyboard(run):
    """The keys of the history: copying with and without formats, the menu key, numbers, and typing after a click in the list."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    phone.send(cmd="send_text", text=LINK)
    phone.send(cmd="send_text", text=RICH, html=RICH_HTML)
    wait("text with formats", lambda: clipboard.text() == RICH and "HTML Format" in clipboard.formats())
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
    desktop.type_text("example")
    app.click(app.row("example.com"), holding="ctrl")
    app.expect("PickCount", app.text("SelectedCount", 1))
    desktop.type_text(".com")
    wait("typing in the search", lambda: any(e.kind == "Edit" and e.pattern("Value") and e.pattern("Value").CurrentValue == "example.com" for e in app.elements()))
    keys("esc")
    wait("end of selecting", lambda: not app.find("PickCount"))
    app.row("example.com").raw.SetFocus()
    keys("menu")
    app.expect(name=app.text("CopyClean"), kind="MenuItem")
    keys("down")
    run.shot("menu-by-key")
    assert app.entries()[app.text("CopyClean")].focused, "the arrow keys do not move in the menu"
    keys("enter")
    wait("clean link on the clipboard", lambda: clipboard.text() == CLEAN_LINK)
    app.gone()

    app.history()
    desktop.type_text("example")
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
    app.run("--show", "settings:general")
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

    taskbar = next(x for x in desktop.windows() if x.kind == "Shell_TrayWnd")
    icons = {e.name: e for e in desktop.elements(taskbar) if e.kind == "Button"}
    print("  taskbar", list(icons), flush=True)
    if not any(name.startswith("Nearclip") for name in icons):
        desktop.click(*next(e for name, e in icons.items() if "Hidden" in name).center)

    def icon():
        return next((e for x in desktop.windows() if "Overflow" in x.kind or x.kind == "Shell_TrayWnd" for e in desktop.elements(x)
                     if e.name.startswith("Nearclip")), None)
    found = wait("icon in the notification area", icon)
    time.sleep(0.5)
    desktop.picture().save(run.shots / "tray.png")
    desktop.click(*wait("icon in the notification area", icon).center, "right")
    app.expect(name=app.text("Menu_Open"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("tray-menu", margin=20)
    app.click(app.expect(name=app.text("PauseSyncing"), kind="MenuItem"))
    app.expect(name=app.text("Pause60"), kind="MenuItem")
    time.sleep(0.4)
    run.shot("tray-menu-pause", margin=20)
    phone.mark()
    app.click(app.expect(name=app.text("Pause60"), kind="MenuItem"))
    phone.expect("goodbye", named("peer_down", id=run.id))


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
    """The settings with devices, their batteries, and everything new in 1.6."""
    app = run.begin()
    run.phone.send(cmd="battery", level=64, charging=True)
    run.tablet.send(cmd="battery", level=18, charging=False)
    time.sleep(1)
    for page in ("general", "devices", "privacy", "history"):
        app.run("--show", f"settings:{page}")
        whole_page(run, f"settings-{page}")
    app.run("--show", "settings:devices")
    app.expect(name=app.text("CheckTitle"))
    names = {e.name for e in app.elements()}
    route = app.text("Connected_SameNetwork")
    assert {f"{route} · 64%", f"{route} · 18%"} <= names, "a battery level is missing"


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
    app.press("CheckAgain")
    app.expect(name=app.text("CheckNotFound", LONG_NAME), timeout=20)
    run.shot("check-problems")
    app.click(app.expect(name=app.text("FixAllow") + ", " + app.text("CheckFirewall"), kind="Button"))
    wait("end of the firewall problem", lambda: app.find(name=app.text("CheckNotFound", LONG_NAME)) and not app.find(name=app.text("CheckFirewall")), 30)
    run.shot("check-missing")
    app.click("CloseButton")
    run.tablet.cmd = run.tablet.cmd.replace("--app-version 1.6.0", "--app-version 1.5.0")
    run.tablet.restart()
    run.tablet.expect("the app", named("peer_up"), timeout=30)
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
    phone.send(cmd="send_text", text="the newest text")
    wait("clip on the clipboard", lambda: clipboard.text() == "the newest text")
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
    box = next(e for e in app.elements() if e.kind == "Edit" and e.name == app.text("NewSnippet"))
    text = box.pattern("Value").CurrentValue
    assert text == "On {date}, {time} {weekday} {clipboard} ", text
    app.press("Save")
    row = app.row("On {date}")
    run.shot("snippet-saved")
    app.click(row)
    copied = wait("filled snippet on the clipboard", lambda: (clipboard.text() or "").startswith("On ") and clipboard.text())
    print("  copied:", copied, flush=True)
    assert "{" not in copied and copied.rstrip().endswith("the newest text"), copied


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
    app, phone = run.begin(), run.phone
    app.run("--debug-lock")
    app.run("--show", "flyout")
    app.expect("UnlockButton")
    run.shot("locked-history")
    keys("esc")
    app.gone()
    phone.send(cmd="send_text", text="Nothing for other eyes")
    app.expect(name=app.text("Toast_NewItemFrom", "Pixel 9"))
    run.shot("locked-toast", app.window(holding="TitleText"), margin=12)
    assert not any("other eyes" in e.name for e in app.elements())
    app.run("--debug-lock", "off")


def dragging(run):
    """A snippet dropped on another program is filled in, and text dropped on the history reaches the other devices."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    phone.send(cmd="snippet", text=SNIPPET)
    phone.send(cmd="send_text", text="the newest text")
    wait("clip on the clipboard", lambda: clipboard.text() == "the newest text")
    page = "data:text/html,<title>Drop here</title><textarea style='width:95vw;height:90vh;font-size:24px'></textarea>"
    edge = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
    browser = subprocess.Popen([edge, "--app=" + page, "--user-data-dir=" + tempfile.mkdtemp(prefix="nearclip-edge-"), "--no-first-run",
                                "--window-position=300,150", "--window-size=700,500"])
    try:
        target = wait("browser", lambda: next((x for x in desktop.windows() if x.title.startswith("Drop here")), None), 40)
        time.sleep(3)
        app.history()
        desktop.drag(app.row("Hello, see you").center, center(target), lambda: desktop.picture().save(run.shots / "drag-out.png"))
        desktop.click(*center(target))
        keys("ctrl+a", "ctrl+c")
        dropped = wait("dropped text", lambda: (clipboard.text() or "").startswith("Hello, see you on ") and clipboard.text())
        print("  dropped:", dropped, flush=True)
        assert "{" not in dropped and dropped.endswith("the newest text"), dropped
        phone.expect("copy made in the browser", is_clip(text=dropped))

        # And back: the selected text goes on the history.
        app.gone()
        window = app.history()
        phone.mark()
        left, top, right, bottom = target.rect
        desktop.drag((left + 60, top + 60), center(window), lambda: run.shot("drag-in", window))
        phone.expect("dropped text", is_clip(text=dropped))
        assert app.find("Search"), "the history closed after the drop"
    finally:
        browser.kill()
        subprocess.run(["taskkill", "/f", "/im", "msedge.exe"], capture_output=True)


def diagnose(run):
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    phone.send(cmd="send_text", text=LINK)
    wait("link", lambda: clipboard.text() == LINK)
    app.gone()

    def outcome(what):
        time.sleep(1.2)
        print("  ", what, "| clipboard", clipboard.text(), "| menu open", bool(app.entries()), "| history open", bool(app.find("Search")),
              "| selecting", bool(app.find("PickCount")), flush=True)
        if app.entries():
            app.close_menu()
        if app.find("PickCount"):
            app.click("PickCancel")

    app.history()
    app.menu(app.row("example.com"))
    app.choose("Select")
    outcome("first menu, Select")
    app.menu(app.row("example.com"))
    app.choose("Select")
    outcome("second menu, Select")
    app.menu(app.row("example.com"))
    app.choose("CopyClean")
    outcome("third menu, CopyClean")
    clipboard.copy("something else")
    time.sleep(1)
    app.history() if not app.find("Search") else None
    app.menu(app.row("example.com"))
    app.choose("OpenOn")
    app.click(app.entries()["Pixel 9"])
    time.sleep(1)
    app.menu(app.row("example.com"))
    app.choose("CopyClean")
    outcome("CopyClean after a submenu was used")
    app.history() if not app.find("Search") else None
    app.menu(app.row("example.com"))
    app.choose("OpenOn")
    app.close_menu()
    app.menu(app.row("example.com"))
    app.choose("Select")
    outcome("Select after a submenu was closed")
    keys("esc", "esc")

    phone.send(cmd="send_text", text="drag me")
    wait("clip", lambda: clipboard.text() == "drag me")
    app.gone()
    app.history()
    x, y = app.row("drag me").center
    for name, path in (("slow", [(0, 0), (0, 3), (0, 8), (-10, 15), (-40, 20), (-90, 20), (-200, 0)]), ("sideways", [(0, 0), (-3, 0), (-8, 0), (-20, 0), (-60, 0), (-200, 0)])):
        desktop.move(x, y)
        time.sleep(0.4)
        desktop._send(desktop._Input(0, desktop._Union(mouse=desktop._Mouse(0, 0, 0, 2, 0, None))))
        time.sleep(0.3)
        for i, (dx, dy) in enumerate(path):
            desktop.move(x + dx, y + dy)
            time.sleep(0.25)
        desktop.picture((1200, 400, 1920, 1080)).save(run.shots / f"drag-{name}.png")
        print("  ", name, [str(w) for w in desktop.windows()][:4], flush=True)
        desktop._send(desktop._Input(0, desktop._Union(mouse=desktop._Mouse(0, 0, 0, 4, 0, None))))
        outcome("drag " + name)
        if not app.find("Search"):
            app.history()


def tour(run, name, language, theme):
    """What is new in 1.6 in another language, theme, text size or scaling."""
    app, phone, tablet, clipboard = run.begin(language, theme), run.phone, run.tablet, run.clipboard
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
    check_buttons(window, "PickCopy", "PickDelete", "PickCancel")
    app.click("PickDelete")
    app.expect(name=app.text("DeleteSelectedTitle", 2))
    run.shot(f"{name}-delete", window)
    check_buttons(window, "PrimaryButton", "CloseButton")
    app.click("CloseButton")
    app.click("PickCancel")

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
    phone.expect("the app again", named("peer_up", id=run.id), timeout=30)
    for page in ("general", "devices", "privacy", "history"):
        app.run("--show", f"settings:{page}")
        whole_page(run, f"{name}-settings-{page}")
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


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--app", type=Path, default=APP)
    parser.add_argument("--cli", type=Path, default=CLI)
    parser.add_argument("--shots", type=Path, default=Path(tempfile.gettempdir()) / "nearclip-windows-shots")
    parser.add_argument("--only", default="", help="names of steps or their beginnings, separated by commas")
    args = parser.parse_args()
    args.shots.mkdir(parents=True, exist_ok=True)
    if not args.app.exists():
        subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.App/Nearclip.App.csproj", "-c", "Debug", "-p:Platform=x64", "-p:NearclipTailnet=false"],
                       check=True)
    if not args.cli.exists():
        subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.Cli/Nearclip.Cli.csproj", "-c", "Release"], check=True)

    app = App(args.app)
    run = Run(app, args.cli, args.shots)
    only = [name for name in args.only.split(",") if name]

    def step(name, function, *arguments):
        if not only or any(name.startswith(start) for start in only):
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
        step("pairing", pairing)
        step("diagnose", diagnose)
        for function in (toasts, history, selecting, keyboard, calendar, pausing, settings, checking, snippets, searching, capturing, locked, dragging):
            step(function.__name__, function)
        step("tour-dark", tour, "dark", "en-US", "dark")
        step("tour-korean", tour, "korean", "ko-KR", "light")
        step("tour-german", tour, "german", "de-DE", "dark")
        desktop.set_text_size(200)
        step("tour-large", tour, "large", "de-DE", "light")
        desktop.set_text_size(100)
        if desktop.set_scale(150):
            step("tour-scaled", tour, "scaled", "en-US", "light")
            desktop.set_scale(100)
        desktop.set_high_contrast(True)
        step("tour-contrast", tour, "contrast", "en-US", "system")
        desktop.set_high_contrast(False)
        step("merging", merging)
    finally:
        try:
            app.stop()
        except Exception:
            traceback.print_exc()
            app.process.kill()
        for peer in run.peers:
            peer.quit()
            (args.shots / f"peer-{peer.name}.log").write_text("\n".join(peer.log), "utf-8")
        shutil.copytree(app.data / "logs", args.shots / "logs", dirs_exist_ok=True)
    print("failed:", ", ".join(run.failures) or "nothing", flush=True)
    return 1 if run.failures else 0


if __name__ == "__main__":
    sys.exit(main())
