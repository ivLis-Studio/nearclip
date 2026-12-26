#!/usr/bin/env python3
"""The windows of the Mac app for the pictures of the stores, as promo/screens.json asks for them.

    CI=1 python3 apple/tools/store_screens_mac.py --out promo/out/screens [--languages ko,en]

For a Mac that nobody is using, like a CI runner: it makes a display with two pixels for each point the main one, moves the mouse and presses keys (tools/acceptance/mac_ci.py). Command
line peers are the other devices (tools/acceptance/store_screens.py). It shows the edition of the App Store, which does not offer to paste into other apps.
"""
import argparse, os, shlex, subprocess, sys, tempfile, time, traceback
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import mac_ci as mac
from tools.acceptance.store_screens import PLAN, Demo
from tools.interop.run import Peer

SIZE, PAPER = (1440, 900), "F2F1EC"
mac.LOCALES.update({"ja": "ja_JP", "zh-Hans": "zh_CN", "zh-Hant": "zh_TW", "es": "es_ES", "de": "de_DE"})


def build(folder):
    """The helpers, the command line peer and the edition of the App Store, unsigned and so without the sandbox."""
    here, acceptance = Path(__file__).parent, ROOT / "tools/acceptance"
    commands = {
        "mac_desktop": ["swiftc", "-O", "-swift-version", "5", "-o", folder / "mac_desktop", acceptance / "mac_desktop.swift"],
        "mac_display": ["clang", "-fobjc-arc", "-framework", "Cocoa", "-o", folder / "mac_display", acceptance / "mac_display.m"],
        "backdrop": ["swiftc", "-O", "-o", folder / "backdrop", here / "backdrop.swift"],
        "nearclip-cli": ["swift", "build", "--package-path", ROOT / "apple/NearclipKit", "--product", "nearclip-cli"],
        "Nearclip": ["xcodebuild", "-project", ROOT / "apple/Nearclip.xcodeproj", "-scheme", "NearclipAppStore", "-configuration", "Debug", "-destination", "platform=macOS", "-derivedDataPath",
                     folder / "app", "CODE_SIGN_STYLE=Manual", "CODE_SIGN_IDENTITY=-", "DEVELOPMENT_TEAM=", "CODE_SIGN_ENTITLEMENTS=", "ENABLE_HARDENED_RUNTIME=NO", "build"]}
    processes = {name: subprocess.Popen([str(part) for part in command], stdout=open(folder / f"{name}.log", "w"), stderr=subprocess.STDOUT) for name, command in commands.items()}
    for name, process in processes.items():
        if process.wait(1500):
            lines = (folder / f"{name}.log").read_text("utf-8", "replace").splitlines()
            raise SystemExit("\n".join([line for line in lines if "error:" in line][-30:] or lines[-30:]) + f"\n{name} does not build")
        print("built", name, flush=True)
    return next((folder / "app/Build/Products/Debug").glob("Nearclip*.app")), ROOT / "apple/NearclipKit/.build/debug/nearclip-cli"


class Session:
    """The app in one language, with its devices."""

    def __init__(self, path, cli, tools, out, language):
        self.cli, self.tools, self.language, self.texts = shlex.quote(str(cli)), tools, language, PLAN["texts"][language]
        self.out = Path(out) / "mac" / language
        self.out.mkdir(parents=True, exist_ok=True)
        self.app = mac.App(path, self.out)
        self.demo = Demo("swift", self.cli, "apple", "mac", language)
        os.environ["TZ"] = self.demo.zone

    def prepare(self, work):
        """The command line opens the state of the app, which gets everything that way before anybody looks."""
        self.app.stop()
        own = Peer("swift", f"{self.cli} --platform mac", self.demo.name, state=str(self.app.folder / "state"), port=self.app.port)
        try:
            if "mac" not in self.demo.ids:
                own.send(cmd="pair_qr", uri=self.demo.invite(), includeHistory=True)
                self.demo.joined()
            self.demo.connect("127.0.0.1", self.app.port)
            work()
            self.demo.wait_for(own, second=work == self.demo.second)
            # The picture of a page and the rules have no answer of their own.
            time.sleep(3)
        finally:
            own.quit()

    def start(self, show="none"):
        self.app.start(self.language, show=show)
        self.demo.connect("127.0.0.1", self.app.port)

    def history(self):
        """Opens it, with nothing on its way any more."""
        time.sleep(1)
        window = self.app.history()
        self.app.still()
        return window

    def picture(self, name, window):
        """The window over the calm desktop, with its own outline."""
        mac.park()
        time.sleep(1.2)
        around, alone = self.tools / "around.png", self.tools / "alone.png"
        mac.capture(around, "-R", ",".join(f"{value:g}" for value in window.rect))
        mac.capture(alone, "-o", "-l", str(window.id))
        subprocess.run([str(self.tools / "backdrop"), "cut", str(around), str(alone), str(self.out / f"{name}.png")], check=True, timeout=60)
        print("  took", self.language, name, [round(value) for value in window.rect], flush=True)

    def take(self):
        app, texts = self.app, self.texts
        self.prepare(self.demo.first)
        app.set(look="popup")
        self.start()
        self.picture("history", self.history())

        self.prepare(self.demo.second)
        app.set(look="bar")
        self.start()
        row = self.history()
        app.clip_card(texts["items"]["meet"])
        self.picture("bar", row)
        folder = next(e for e in app.elements() if e.id == "history.folder" and texts["folders"]["colors"] in e.name)
        app.click(folder)
        mac.wait("the colors alone", lambda: len([e for e in app.elements() if e.id == "history.card"]) == 5)
        self.picture("folders", row)
        app.press("All")
        app.typing_in("history.search")
        mac.desktop("type", text=texts["search"])
        mac.wait("what the search finds", lambda: len([e for e in app.elements() if e.id == "history.card"]) == 2)
        self.picture("search", row)
        mac.keys("esc", "esc")
        app.gone(row)

        with mac.TextEdit():
            app.history()
            app.menu(app.clip_card(texts["items"]["row"].split("\t")[0]))
            app.choose(app.text("Split and paste in order (%@)", 4))
            mac.keys("cmd+v", "return", "cmd+v", gap=0.4)
            app.expect(name=app.text("%@ of %@ pasted", 2, 4))
            time.sleep(1)
            self.picture("queue", app.card())
            app.click("queue.end")

        self.start("add")
        self.picture("add", max(app.still(), key=lambda window: window.width * window.height))
        self.start("settings:devices")
        window = app.window(app.text("Nearclip Settings"))
        mac.desktop("set", n=next(e for e in app.elements() if e.depth == 1 and e.role == "Window").n, attribute="AXSize", to=[900, 658])
        time.sleep(1)
        self.picture("devices", app.window(app.text("Nearclip Settings")))

    def end(self):
        self.app.stop()
        self.demo.quit()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", default=str(ROOT / PLAN["folder"]))
    parser.add_argument("--languages", default=",".join(PLAN["languages"]))
    options = parser.parse_args()
    assert mac.ON_RUNNER, "This takes the mouse and the keys. Set CI=1 on a Mac that nobody is using."
    folder = Path(tempfile.mkdtemp(prefix="nearclip-screens-"))
    os.environ["DEVELOPER_DIR"] = mac.newest_xcode()
    path, cli = build(folder)
    display = subprocess.Popen([folder / "mac_display", *map(str, SIZE), "main"], stdout=subprocess.PIPE, text=True)
    print("displays", display.stdout.readline().strip(), flush=True)
    assert display.poll() is None, "there is no such display"
    backdrop = subprocess.Popen([folder / "backdrop", PAPER])
    mac.desktop.start(folder / "mac_desktop")
    mac.settle_network()
    # No Dock over the lower edge, no scroll bars where nobody scrolls, and a laptop.
    subprocess.run(["defaults", "write", "com.apple.dock", "autohide", "-bool", "true"], check=True)
    subprocess.run(["defaults", "write", "-g", "AppleShowScrollBars", "-string", "WhenScrolling"], check=True)
    subprocess.run(["killall", "Dock"], check=False)
    os.environ["NC_MODEL"] = "MacBook Air (Mac15,12)"
    failed = []
    try:
        for language in options.languages.split(","):
            for attempt in (1, 2):
                session = Session(path, cli, folder, options.out, language)
                try:
                    session.take()
                    print("PASS", language, flush=True)
                    break
                except Exception:
                    traceback.print_exc()
                    mac.capture(session.out / f"FAIL-{attempt}.png")
                    print(*session.app.elements(), sep="\n", flush=True)
                finally:
                    session.end()
            else:
                failed.append(language)
    finally:
        backdrop.kill()
        display.kill()
    if failed:
        raise SystemExit(f"no pictures in {', '.join(failed)}")


if __name__ == "__main__":
    main()
