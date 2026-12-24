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
from tools.interop.run import Peer, history_ids, is_clip, local_uri

APP = ROOT / "windows/src/Nearclip.App/bin/x64/Debug/net10.0-windows10.0.22621.0/win-x64/Nearclip.exe"
CLI = ROOT / "windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli.exe"
LONG_NAME = "Maximilian Schwarzenbergers Galaxy Tab S10 Ultra im Wohnzimmer"

DINNER = "Dinner with Anna on December 31, 2027 at 7:30 PM. Call 415-555-0132 or write to anna@example.com"
PLACE = "우리집: 서울특별시 종로구 세종대로 175"
LINK = "https://example.com/article?id=7&utm_source=share&utm_medium=social"
COLOR = "rgb(242, 100, 52)"
RICH = "Quarterly report: revenue is up 12 %"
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

    def find(self, id=None, name=None, kind=None):
        """The first visible control with this automation id, name or type."""
        for e in self.elements():
            if (id is None or e.id == id) and (name is None or e.name == name) and (kind is None or e.kind == kind) and not e.offscreen and any(e.size):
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
        self.click(self.expect(name=self.text(key, *arguments), kind="Button"))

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
        return wait(f"item '{text}'", lambda: next((e for e in self.elements() if e.kind == "ListItem" and e.name.startswith(text) and not e.offscreen), None))

    def menu(self, row):
        """Opens the menu of an item. The entries by name."""
        self.click(row, "right")
        self.expect(name=self.text("DeleteEverywhere"), kind="MenuItem")
        time.sleep(0.3)
        return self.entries()

    def entries(self):
        return {e.name: e for e in self.elements() if e.kind == "MenuItem" and not e.offscreen and any(e.size)}


class Run:
    def __init__(self, app, cli, shots):
        self.app, self.cli, self.shots = app, cli, shots
        self.clipboard = desktop.Clipboard()
        self.peers, self.failures = [], []

    def peer(self, name, kind):
        peer = Peer("dotnet", f"{shlex.quote(str(self.cli))} --platform {kind}", name)
        self.peers.append(peer)
        return peer

    def begin(self, language="en-US", theme="light", **settings):
        """A fresh start of the app, connected to the devices that are on."""
        self.app.stop()
        self.app.settings(theme=theme, paused=False, **settings)
        on = [peer for peer in self.peers if peer.proc.poll() is None]
        for peer in on:
            peer.mark()
        self.app.start(language)
        for peer in on:
            peer.expect("the app", named("peer_up"), timeout=30)
        desktop.move(960, 40)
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


def nothing_sent(peer, seconds=1.5):
    """No clip reached the peer since its last mark."""
    time.sleep(seconds)
    sent = [e for e in peer.events[peer.cursor:] if e.get("ev") == "clip"]
    assert not sent, f"sent to {peer.name}: {sent}"


def invoice():
    """A picture with text in it."""
    picture = Image.new("RGB", (900, 420), "white")
    draw = ImageDraw.Draw(picture)
    draw.rectangle((0, 0, 900, 90), fill="#264653")
    for i, line in enumerate(INVOICE):
        draw.text((40, 22 + i * 130), line, fill="white" if i == 0 else "black", font=ImageFont.truetype("segoeui.ttf", 44))
    path = Path(tempfile.gettempdir()) / "nearclip-invoice.png"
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
    wait("earlier text on the clipboard", lambda: clipboard.text() == "My own copy")
    app.expect(name=app.text("ClipboardRestored"))
    run.shot("toast-restored", app.window(holding="TitleText"), margin=12)
    nothing_sent(phone)

    phone.send(cmd="send_text", text="Sent from the phone again")
    wait("clip on the clipboard", lambda: clipboard.text() == "Sent from the phone again")
    app.history()
    app.expect("UndoButton")
    run.shot("history-replaced")
    phone.mark()
    keys("ctrl+z")
    wait("earlier text on the clipboard", lambda: clipboard.text() == "My own copy")
    app.expect(name=app.text("ClipboardRestored"))
    run.shot("history-restored")
    nothing_sent(phone)
    keys("esc")
    app.gone()

    phone.send(cmd="send_text", text="482913", otp=True)
    app.expect("CopyButton")
    toast = app.window(holding="TitleText")
    run.shot("toast-code", toast, margin=12)
    check_buttons(toast, "CopyButton", "NotNowButton")
    app.click("CopyButton")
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
    phone.send(cmd="send_image", path=invoice(), mime="image/png")
    image = next(clip for clip in history_ids(phone) if clip["kind"] == "image")
    phone.send(cmd="image_text", id=image["id"], text="\n".join(INVOICE))
    phone.send(cmd="send_text", text=RICH, html="<p>Quarterly report: revenue is <b>up 12 %</b></p>")
    phone.send(cmd="snippet", text=SNIPPET)
    time.sleep(1)
    clipboard.copy(CARD)
    phone.expect("card number", is_clip(text=CARD))


def history(run):
    """The history with every kind of item, their menus, and links on other devices."""
    app, phone, clipboard = run.begin(), run.phone, run.clipboard
    fill_history(run)
    window = app.history()
    run.shot("history")
    desktop.scroll(*window_center(window), -30)
    run.shot("history-end")
    desktop.scroll(*window_center(window), 30)
    for name, text in (("snippet", "Hello, see you"), ("card", "Card number"), ("rich", RICH), ("image", app.text("Kind_Image")), ("color", COLOR),
                       ("link", "example.com"), ("place", PLACE), ("dinner", DINNER[:20])):
        entries = app.menu(app.row(text))
        run.shot(f"menu-{name}")
        print(" ", name, list(entries), flush=True)
        for submenu in ("CopyAs", "OpenOn", "Files_SendToDevice"):
            if name in ("color", "link") and app.text(submenu) in entries and not (name == "color" and submenu == "Files_SendToDevice"):
                app.click(entries[app.text(submenu)])
                time.sleep(0.5)
                run.shot(f"menu-{name}-{submenu}")
        keys("esc", "esc") if app.find(name=app.text("DeleteEverywhere"), kind="MenuItem") else None
        if not app.find("Search"):
            app.history()


def window_center(window):
    left, top, right, bottom = window.rect
    return (left + right) // 2, (top + bottom) // 2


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
        step("pairing", pairing)
        step("toasts", toasts)
        step("history", history)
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
