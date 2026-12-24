#!/usr/bin/env python3
"""Runs the Windows app on the desktop of a CI runner and works it like a person: real mouse and keyboard input, the real
clipboard, and real peers on 127.0.0.1. UI Automation finds the controls; every step leaves a screenshot.

  pip install comtypes pillow
  python tools/acceptance/windows_ci.py [--app Nearclip.exe] [--cli Nearclip.Cli.exe] [--shots DIR] [--only prompts,windows]
"""
import argparse, json, os, platform, shutil, socket, subprocess, sys, tempfile, time, traceback
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import windows_desktop as desktop
from tools.acceptance.windows_desktop import keys, wait

APP = ROOT / "windows/src/Nearclip.App/bin/x64/Debug/net10.0-windows10.0.22621.0/win-x64/Nearclip.exe"
CLI = ROOT / "windows/src/Nearclip.Cli/bin/Release/net10.0/Nearclip.Cli.exe"
LANGUAGES = ("en-US", "ko-KR", "de-DE")
LONG_NAME = "Maximilian Schwarzenbergers Galaxy Tab S10 Ultra im Wohnzimmer"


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
        self.process = subprocess.Popen([self.exe, "--background", "--lang", language], env=self.env)

    def run(self, *arguments):
        """A second launch, which hands its arguments over to the running app."""
        subprocess.run([self.exe, *arguments], env=self.env, timeout=30, check=True)

    def stop(self):
        if self.process is None or self.process.poll() is not None:
            return
        self.run("--quit")
        self.process.wait(20)

    # What it shows

    def windows(self):
        return desktop.windows(self.process.pid)

    def elements(self):
        return [e for window in self.windows() for e in desktop.elements(window)]

    def find(self, id=None, name=None, kind=None):
        """The first visible control with this automation id, name or type."""
        for e in self.elements():
            if (id is None or e.id == id) and (name is None or e.name == name) and (kind is None or e.kind == kind) and not e.offscreen:
                return e

    def expect(self, id=None, name=None, kind=None, timeout=10):
        return wait(f"control {id or name or kind}", lambda: self.find(id, name, kind), timeout)

    def window(self, title, timeout=10):
        """The window whose title contains this text."""
        return wait(f"window '{title}'", lambda: next((x for x in self.windows() if title in x.title), None), timeout)

    def click(self, element, button="left", holding=""):
        """Clicks the middle of a control, which has to be in view for that."""
        if isinstance(element, str):
            element = self.expect(element)
        top = desktop.window_at(*element.center)
        assert top.process == self.process.pid, f"{element} is covered by {top}"
        desktop.click(*element.center, button, holding)


class Run:
    def __init__(self, app, shots):
        self.app, self.shots = app, shots
        self.failures = []

    def shot(self, name, *windows, margin=0):
        """A screenshot of these windows, or of everything the app shows, next to a list of its controls."""
        windows = windows or self.app.windows()
        rects = [window.rect for window in windows]
        rect = None
        if rects:
            rect = (min(r[0] for r in rects) - margin, min(r[1] for r in rects) - margin, max(r[2] for r in rects) + margin, max(r[3] for r in rects) + margin)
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
            print(f"FAIL {name}: {e}", flush=True)
            traceback.print_exc()
            try:
                desktop.picture().save(self.shots / f"FAIL-{name}.png")
                self.shot(f"FAIL-{name}-app")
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
    """Nothing in the window has to be scrolled, unless the window already takes up the screen."""
    for e in desktop.elements(window):
        scroll = e.kind == "Pane" and e.pattern("Scroll")
        if scroll and scroll.CurrentVerticallyScrollable:
            raise AssertionError(f"{window} has to be scrolled")


# ---------------------------------------------------------------------- what is looked at

def probe(run):
    """What kind of desktop this is."""
    fonts = {name: os.path.exists(rf"C:\Windows\Fonts\{name}") for name in
             ("SegoeIcons.ttf", "segmdl2.ttf", "SegUIVar.ttf", "malgun.ttf", "msyh.ttc", "msjh.ttc", "YuGothM.ttc", "CascadiaMono.ttf")}
    print("Windows", platform.version(), platform.win32_edition(), "resolutions", desktop.modes(), "scaling", desktop.scales(), "fonts", fonts, flush=True)
    desktop.picture().save(run.shots / "desktop-before.png")
    if not desktop.set_resolution(1920, 1080):
        print("the resolution stays", desktop.picture().size, flush=True)
    desktop.prepare()
    print("scaling now", desktop.scales(), flush=True)
    desktop.picture().save(run.shots / "desktop.png")


def prompts(run, language, text_size):
    """The questions before pairing and merging, short and long, light and dark."""
    app = run.app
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
                    time.sleep(0.4)
                    run.shot(f"{kind}-{language}-{theme}-{text_size}-{length}-done", window, margin=12)
                wait("end of the prompt", lambda: not app.windows())
    app.stop()


def windows(run):
    """Every window once, without other devices."""
    app = run.app
    app.start()
    app.run("--show", "flyout")
    app.expect("Search")
    run.shot("flyout-empty")
    keys("esc")
    wait("closed history", lambda: not app.windows())
    for page in ("general", "devices", "privacy", "history", "about"):
        app.run("--show", f"settings:{page}")
        app.expect("NavGeneral")
        run.shot(f"settings-{page}-empty")
    app.run("--show", "add:address")
    app.expect("LinkBox")
    time.sleep(1)
    run.shot("add-device", app.window("Add device"))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--app", type=Path, default=APP)
    parser.add_argument("--cli", type=Path, default=CLI)
    parser.add_argument("--shots", type=Path, default=Path(tempfile.gettempdir()) / "nearclip-windows-shots")
    parser.add_argument("--only", default="", help="names of steps or their beginnings, separated by commas")
    args = parser.parse_args()
    args.shots.mkdir(parents=True, exist_ok=True)
    if not args.app.exists():
        subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.App/Nearclip.App.csproj", "-c", "Debug", "-p:Platform=x64", "-p:NearclipTailnet=false"], check=True)
    if not args.cli.exists():
        subprocess.run(["dotnet", "build", ROOT / "windows/src/Nearclip.Cli/Nearclip.Cli.csproj", "-c", "Release"], check=True)

    app = App(args.app)
    run = Run(app, args.shots)
    only = [name for name in args.only.split(",") if name]

    def step(name, function):
        if not only or any(name.startswith(start) for start in only):
            run.step(name, function)

    try:
        run.step("probe", lambda: probe(run))
        step("windows", lambda: windows(run))
        for language in LANGUAGES:
            step(f"prompts-{language}", lambda: prompts(run, language, 100))
        desktop.set_text_size(200)
        for language in LANGUAGES:
            step(f"prompts-{language}-large", lambda: prompts(run, language, 200))
        desktop.set_text_size(100)
    finally:
        try:
            app.stop()
        except Exception:
            traceback.print_exc()
            app.process.kill()
        shutil.copytree(app.data / "logs", args.shots / "logs", dirs_exist_ok=True)
    print("failed:", ", ".join(run.failures) or "nothing", flush=True)
    return 1 if run.failures else 0


if __name__ == "__main__":
    sys.exit(main())
