#!/usr/bin/env python3
"""The screens of the Windows app for the pictures of the stores, as promo/screens.json asks for them.

  CI=1 python tools/acceptance/store_screens_windows.py --out promo/out/screens [--languages ko,en] [--app Nearclip.exe] [--cli Nearclip.Cli.exe]

For a PC that nobody is using, like a CI runner: it moves the mouse and presses keys (windows_ci.py), and changes the displays, the colors, the taskbar and the time zone, which it puts back
at the end. Command line peers are the other devices (store_screens.py). The pictures are made on the display that can have 3840 x 2160. Where there is none, it takes the largest size there
is, with a scaling at which as much fits on it, and says so."""
import argparse, os, shlex, subprocess, sys, tempfile, time, traceback, winreg
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import windows_ci as ci
from tools.acceptance import windows_desktop as desktop
from tools.acceptance.store_screens import PLAN, Demo
from tools.acceptance.windows_desktop import keys, wait

SIZE, PAPER = (3840, 2160), "#F2F1EC"
LOCALES = {"ko": "ko-KR", "en": "en-US", "ja": "ja-JP", "es": "es-ES", "de": "de-DE"}
# What Windows calls the time so many hours ahead of UTC, without daylight saving.
ZONES = {-12: "Dateline Standard Time", -11: "UTC-11", -10: "Hawaiian Standard Time", -9: "UTC-09", -8: "UTC-08", -7: "US Mountain Standard Time",
         -6: "Central America Standard Time", -5: "SA Pacific Standard Time", -4: "SA Western Standard Time", -3: "SA Eastern Standard Time", -2: "UTC-02",
         -1: "Cape Verde Standard Time", 0: "UTC", 1: "W. Central Africa Standard Time", 2: "South Africa Standard Time", 3: "Arab Standard Time",
         4: "Arabian Standard Time", 5: "West Asia Standard Time", 6: "Bangladesh Standard Time", 7: "SE Asia Standard Time", 8: "Singapore Standard Time",
         9: "Tokyo Standard Time", 10: "West Pacific Standard Time", 11: "Central Pacific Standard Time"}
WINDOWS = r"Software\Microsoft\Windows\CurrentVersion"
# The taskbar without pinned programs, search and task view. The byte ends the list of the pinned ones: without a list Windows would pin its own again. None: there is no such value.
TASKBAR = ((rf"{WINDOWS}\Explorer\Taskband", "Favorites", (b"\xff", winreg.REG_BINARY)), (rf"{WINDOWS}\Explorer\Taskband", "FavoritesResolve", None),
           (rf"{WINDOWS}\Explorer\Advanced", "ShowTaskViewButton", (0, winreg.REG_DWORD)), (rf"{WINDOWS}\Search", "SearchboxTaskbarMode", (0, winreg.REG_DWORD)))


def time_zone(name=None):
    """The time zone of this PC, or another one from now on."""
    if name:
        subprocess.run(["tzutil", "/s", name], check=True)
    return subprocess.run(["tzutil", "/g"], check=True, capture_output=True, text=True).stdout.strip()


def set_value(path, name, value):
    """Sets a value of this user in the registry, which is the value itself and its kind, or takes it away. Returns what it was."""
    with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, path, access=winreg.KEY_READ | winreg.KEY_WRITE) as key:
        try:
            former = winreg.QueryValueEx(key, name)
        except FileNotFoundError:
            former = None
        if value:
            winreg.SetValueEx(key, name, 0, value[1], value[0])
        elif former:
            winreg.DeleteValue(key, name)
        return former


def restart_shell():
    """Only then the taskbar looks at these values. Windows starts it again by itself, as a rule."""
    def taskbar():
        return next((x for x in desktop.windows() if x.kind == "Shell_TrayWnd"), None)
    subprocess.run(["taskkill", "/f", "/im", "explorer.exe"], capture_output=True)
    time.sleep(3)
    if not taskbar():
        subprocess.Popen(["explorer.exe"])
    wait("taskbar", taskbar, 60)
    time.sleep(4)
    print("  taskbar", [e.name for e in desktop.elements(taskbar()) if e.kind == "Button"], flush=True)


class Stage:
    """The screen of the pictures: one flat color, and a taskbar with nothing but its own buttons."""

    def __enter__(self):
        self.zone, self.places, self.paper = time_zone(), desktop.places(), None
        # An open program is on the taskbar, also when it is minimized.
        self.hidden = [x for x in desktop.windows() if x.kind not in ("Progman", "WorkerW") and not x.kind.startswith("Shell_")]
        for window in self.hidden:
            desktop.user32.ShowWindow(window.handle, 0)
        desktop.prepare()
        # Servers have an icon there that offers Azure Arc. It is back after the next sign-in.
        subprocess.run(["taskkill", "/f", "/im", "AzureArcSysTray.exe"], capture_output=True)
        self.choose_display()
        self.scaling = desktop.scales()[0]
        self.colors = desktop.set_personal(AppsUseLightTheme=1, SystemUsesLightTheme=1, EnableTransparency=1)
        self.values = [(path, name, set_value(path, name, value)) for path, name, value in TASKBAR]
        restart_shell()
        return self

    def __exit__(self, *_):
        self.clear()
        desktop.set_scale(self.scaling)
        desktop.arrange(self.places)
        for path, name, former in self.values:
            set_value(path, name, former)
        desktop.set_personal(**self.colors)
        restart_shell()
        for window in self.hidden:
            desktop.user32.ShowWindow(window.handle, 8)
        time_zone(self.zone)

    def choose_display(self):
        """The display that can have the size of the pictures, or else the one with the largest, becomes the main one. The others stand to its right."""
        largest = {name: max(desktop.modes(name), key=lambda size: (size == SIZE, size[0] * 9 == size[1] * 16, size[0] * size[1])) for name in self.places}
        print("  displays:", self.places, "at most:", largest, flush=True)
        for main in sorted(largest, key=lambda name: (largest[name] == SIZE, largest[name][0] * largest[name][1]), reverse=True):
            places, right = {main: (0, 0, *largest[main])}, largest[main][0]
            for name, (_, _, width, height) in self.places.items():
                if name != main:
                    places[name], right = (right, 0, width, height), right + width
            desktop.arrange(places)
            print("  displays now:", desktop.places(), flush=True)
            # A driver can offer a size and not take it.
            if desktop.screen()[2:] == largest[main]:
                break
        self.size = desktop.screen()[2:]
        if self.size != SIZE:
            print(f"No screen here has {SIZE[0]} x {SIZE[1]}. The pictures have {self.size[0]} x {self.size[1]}.", flush=True)
        # The windows of the app open where the pointer is.
        ci.park()

    def clear(self):
        if self.paper:
            self.paper.__exit__()
            self.paper = None

    def scale(self, percent):
        """Sets the scaling, and puts the paper over the desktop with what Windows writes there."""
        self.clear()
        now, choices = desktop.scales()
        if self.size != SIZE:
            # As much as on the full size fits on the screen.
            percent = min(choices, key=lambda choice: abs(choice - percent * self.size[0] / SIZE[0]))
        elif percent not in choices:
            percent = 200
        assert now == percent or desktop.set_scale(percent), f"no scaling of {percent} %"
        # The taskbar follows a moment later. promo/stores/build.mjs counts on its height, too.
        wait("the taskbar in its size", lambda: self.size[1] - desktop.work_area()[3] == 48 * percent // 100)
        self.paper = desktop.Backdrop(Image.new("RGB", self.size, PAPER)).__enter__()
        print(f"  scaling {percent} %", flush=True)


class Session:
    """The app in one language, with its devices."""

    def __init__(self, stage, app, cli, out, language):
        self.stage, self.language, self.texts = stage, language, PLAN["texts"][language]
        self.out = Path(out) / "windows" / language
        self.out.mkdir(parents=True, exist_ok=True)
        self.app = ci.App(app)
        self.demo = Demo("dotnet", shlex.quote(str(cli)), "all", "work", language)
        # "Etc/GMT-9" is nine hours ahead.
        time_zone(ZONES[-int(self.demo.zone.removeprefix("Etc/GMT") or 0)])

    def start(self, look="popup"):
        self.app.stop()
        self.app.settings(theme="light", look=look)
        self.app.start(LOCALES.get(self.language, self.language))

    def again(self, look="popup"):
        """A fresh start with all devices connected."""
        self.start(look)
        self.demo.connect("127.0.0.1", self.app.port)

    def join(self):
        """It gets its name, and joins with the whole history, the way a person does it."""
        app = self.app
        self.start()
        app.run("--show", "settings:general")
        app.click(app.expect(name=app.text("Gen_Name"), kind="Edit"))
        keys("ctrl+a")
        desktop.type_text(self.demo.name)
        keys("enter")
        app.close(app.window(holding="NavGeneral"))
        app.run(self.demo.invite())
        app.expect("JoinButton")
        time.sleep(0.5)
        app.click("ImportHistory")
        app.click("JoinButton")
        self.demo.joined()
        app.expect(name=app.text("Join_SuccessTitle"))
        app.press("Done")
        app.close(app.window(holding="LinkBox"))
        self.demo.connect("127.0.0.1", app.port)

    def has_all(self, second=False):
        """Until the other devices and the app have everything. The settings of the app say how many items it has, and how many are pinned."""
        for peer in self.demo.peers.values():
            self.demo.wait_for(peer, second)
        counts = {str(len(self.demo.items)), str(sum("folder" in item for item in self.demo.items) if second else 0)}
        self.app.run("--show", "settings:history")
        window = self.app.window(holding="NavGeneral")
        wait(f"the numbers {counts}", lambda: counts <= {e.name for e in desktop.elements(window) if e.kind == "Text"}, 60, 0.5)
        self.app.close(window)
        # The pictures of pages have no number.
        time.sleep(3)

    def picture(self, name):
        ci.park()
        time.sleep(1.2)
        picture = desktop.still_picture(desktop.screen())
        picture.save(self.out / f"{name}.png")
        print("  took", self.language, name, picture.size, flush=True)

    def take(self):
        app, texts, items = self.app, self.texts, self.texts["items"]
        self.stage.scale(300)
        self.join()
        self.demo.first()
        self.has_all()
        self.again()
        app.history()
        app.row(items["meet"].splitlines()[0])
        self.picture("history")

        self.demo.second()
        self.has_all(second=True)
        self.again("bar")
        row = app.history()
        app.row(items["meet"].splitlines()[0])
        self.picture("bar")
        app.click(next(e for e in app.elements() if e.id == "Folder" and texts["folders"]["colors"] in e.name))
        wait("the colors alone", lambda: len(app.items()) == sum(item.get("folder") == "colors" for item in self.demo.items))
        self.picture("folders")
        app.click("FilterAll")
        desktop.type_text(texts["search"])
        wait("what the search finds", lambda: len(app.items()) == len(PLAN["states"]["search"]["hits"]))
        self.picture("search")
        keys("esc")
        wait("end of the row", lambda: not row.visible)

        with desktop.Notepad() as notepad:
            app.history()
            app.menu(app.row(items["row"].split("\t")[0]))
            app.choose("SplitQueue", 4)
            wait("Notepad in front", lambda: notepad.in_front)
            keys("ctrl+v", "enter", "ctrl+v", pause=0.5)
            app.expect("Counter", app.text("QueueProgress", 2, 4))
            time.sleep(1)
        # The list goes on without the program that it was pasted into.
        self.picture("queue")
        app.click("EndButton")
        app.gone()

        with desktop.Form() as form:
            self.put_aside(form)
            self.demo.code()
            wait("Edge in the button", lambda: app.expect("EnterButton").name == app.text("CodeEnter", "Microsoft Edge"))
            self.picture("code")
            app.click("NotNowButton")
            app.gone()

        self.stage.scale(200)
        self.again()
        app.run("--show", "add")
        app.expect("AddressExpander")
        wait("the QR code", lambda: not app.find("QrProgress"))
        self.picture("add")
        app.close(app.window(holding="AddressExpander"))
        app.run("--show", "settings:devices")
        app.expect("NavDevices")
        self.demo.battery()
        levels = [f"{device['battery']}%" for role, device in self.demo.devices.items() if role != self.demo.me and "battery" in device]
        wait("all devices with their batteries", lambda: all(any(level in e.name for e in app.elements()) for level in levels), 30, 0.3)
        self.picture("devices")

    @staticmethod
    def put_aside(form):
        """Edge stays the program in front, so that the card names it, but beyond the edge of the screen and without a button on the taskbar."""
        user32, handle = desktop.user32, form.window.handle
        user32.ShowWindow(handle, 0)
        user32.SetWindowLongW(handle, -20, 0x80)  # GWL_EXSTYLE, WS_EX_TOOLWINDOW
        user32.SetWindowPos(handle, None, desktop.screen()[2] + 200, 100, 0, 0, 0x0005)  # SWP_NOSIZE, SWP_NOZORDER
        user32.ShowWindow(handle, 5)
        user32.SetForegroundWindow(handle)
        wait("Edge in front", lambda: form.in_front)

    def end(self):
        self.app.kill()
        self.demo.quit()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--app", type=Path, default=ci.APP)
    parser.add_argument("--cli", type=Path, default=ci.CLI)
    parser.add_argument("--out", default=str(ROOT / PLAN["folder"]))
    parser.add_argument("--languages", default=",".join(PLAN["languages"]))
    options = parser.parse_args()
    if not os.environ.get("CI"):
        raise SystemExit("This takes the mouse and the keys and changes settings of Windows. Set CI=1 on a PC that nobody is using.")
    ci.build(options.app, options.cli)
    # The page with the devices says whether Windows Firewall lets it through.
    ci.firewall("allow", options.app)
    failed = []
    with Stage() as stage:
        for language in options.languages.split(","):
            for attempt in (1, 2):
                session = Session(stage, options.app, options.cli, options.out, language)
                try:
                    session.take()
                    print("PASS", language, flush=True)
                    break
                except Exception:
                    traceback.print_exc()
                    desktop.picture().save(session.out / f"FAIL-{attempt}.png")
                    print(*session.app.elements(), sep="\n", flush=True)
                finally:
                    session.end()
                    for program in ("notepad.exe", "msedge.exe"):
                        subprocess.run(["taskkill", "/f", "/im", program], capture_output=True)
            else:
                failed.append(language)
    if failed:
        raise SystemExit(f"no pictures in {', '.join(failed)}")


if __name__ == "__main__":
    main()
