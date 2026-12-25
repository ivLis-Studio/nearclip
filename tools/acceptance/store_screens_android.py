#!/usr/bin/env python3
"""The screenshots of the Android phone and tablet for the pictures of the stores, as promo/screens.json asks for them.

    python3 tools/acceptance/store_screens_android.py --device phone --out promo/out/screens [--languages ko,en] [--serial emulator-5554]

Command line peers are the other devices (tools/acceptance/store_screens.py), and the device test StoreScreensTest works the app. The emulator gets the size, the language, the
time zone and the status bar for it, and afterwards what it had. Nearclip on it begins anew for every language, so this refuses real devices. Needs adb and a system image on
which adb can be root, like those with the Google APIs. What is not built yet gets built first.
"""
import argparse, os, shlex, struct, subprocess, sys, tempfile, threading, time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance.store_screens import PLAN, Demo

# What the device is in the group, the folder of its pictures, its size, its density, and what it says it is: an emulator calls itself "sdk_gphone64".
DEVICES = {"phone": ("phone", "android", (1440, 3120), 560, "Pixel 10 Pro"), "tablet": ("tablet", "android-tablet", (2560, 1600), 320, "Pixel Tablet")}
LOCALES = {"ko": "ko-KR", "en": "en-US", "ja": "ja-JP", "zh-Hans": "zh-Hans-CN", "zh-Hant": "zh-Hant-TW", "es": "es-ES", "de": "de-DE"}
APP, FOLDER = "studio.ivlis.nearclip", "/data/local/tmp/nearclip-store"
# Where the device tests put a picture of the screen when they fail.
FAILED = "/data/local/tmp/nearclip-shots/failed"


class Emulator:
    def __init__(self, serial):
        self.adb_path = next((str(p) for home in (os.environ.get("ANDROID_HOME"), os.environ.get("ANDROID_SDK_ROOT")) if home and (p := Path(home) / "platform-tools/adb").exists()), "adb")
        self.serial = serial or self.only_one()
        if self.shell("getprop ro.kernel.qemu").strip() != "1" and self.shell("getprop ro.boot.qemu").strip() != "1":
            raise SystemExit(f"{self.serial} is no emulator")

    def only_one(self):
        lines = subprocess.run([self.adb_path, "devices"], capture_output=True, text=True, check=True).stdout.splitlines()[1:]
        found = [line.split()[0] for line in lines if line.startswith("emulator-") and line.endswith("device")]
        if len(found) != 1:
            raise SystemExit(f"which one? --serial with one of {found}" if found else "there is no emulator")
        return found[0]

    def adb(self, *arguments, check=True, timeout=300):
        done = subprocess.run([self.adb_path, "-s", self.serial, *arguments], capture_output=True, text=True, timeout=timeout)
        if check and done.returncode:
            raise RuntimeError(f"adb {' '.join(arguments)}: {done.stdout}{done.stderr}")
        return done.stdout

    def shell(self, command, check=False, timeout=300):
        return self.adb("shell", command, check=check, timeout=timeout)

    def speak(self, locale):
        """The whole system in this language, so that the keyboard has it, too. Android starts again for it, which is quicker than the emulator, and has a new status bar then."""
        self.adb("root")
        time.sleep(2)
        self.adb("wait-for-device")
        self.shell(f"setprop persist.sys.locale '{locale}'; setprop sys.boot_completed 0; setprop ctl.restart zygote")
        self.wait_for_start()

    def wait_for_start(self, timeout=300):
        end = time.time() + timeout
        while self.shell("getprop sys.boot_completed").strip() != "1" or "package:" not in self.shell(f"pm path {APP}") or "mCurrentFocus=Window" not in self.shell("dumpsys window"):
            if time.time() > end:
                raise RuntimeError("Android does not start")
            time.sleep(1)
        time.sleep(5)

    def look(self, size, density, zone):
        """Large and light, and in the afternoon."""
        self.shell("settings put global window_animation_scale 0; settings put global transition_animation_scale 0; settings put global animator_duration_scale 0")
        self.shell("settings put system screen_off_timeout 1800000; svc power stayon true; input keyevent KEYCODE_WAKEUP; wm dismiss-keyguard; settings put system accelerometer_rotation 0")
        self.shell("cmd overlay enable-exclusive com.android.internal.systemui.navbar.gestural; cmd uimode night no; settings put system font_scale 1.0")
        self.shell(f"wm size {size[0]}x{size[1]}; wm density {density}; cmd alarm set-timezone {zone}", check=True)
        time.sleep(3)
        self.clean_status_bar()

    def clean_status_bar(self):
        """Ten o'clock, full battery, full signal, and nothing else. A busy system does not hear all of it, so this comes again before the pictures. The mobile network keeps the kind it is shown
        with first, and that is none."""
        commands = ("enter", "clock -e hhmm 1000", "battery -e level 100 -e plugged false -e powersave false", "network -e wifi show -e level 4 -e fully true",
                    "network -e mobile show -e slot 0 -e datatype not -e level 4 -e fully true", "notifications -e visible false",
                    "status -e location hide -e bluetooth hide -e volume hide -e alarm hide -e mute hide -e speakerphone hide -e cast hide -e hotspot hide")
        self.shell("; ".join(["settings put global sysui_demo_allowed 1", *(f"am broadcast -a com.android.systemui.demo -e command {command}" for command in commands)]))

    def own_look(self, zone, locale):
        """As it was before, and Nearclip without the history of the pictures."""
        self.shell("am broadcast -a com.android.systemui.demo -e command exit; settings put global sysui_demo_allowed 0")
        self.shell(f"pm clear {APP}; wm size reset; wm density reset; cmd alarm set-timezone {zone}")
        self.speak(locale)


class Answers(threading.Thread):
    """Does what the test asks for in its folder."""
    def __init__(self, demo, emulator):
        super().__init__(daemon=True)
        self.demo, self.emulator, self.over, self.failure = demo, emulator, False, None

    def run(self):
        while not self.over:
            files = self.emulator.shell(f"ls {FOLDER}").split()
            for wish in ("invite", "first", "connected", "sent", "second"):
                if wish in files:
                    self.emulator.shell(f"rm {FOLDER}/{wish}")
                    try:
                        getattr(self, wish)()
                        self.emulator.shell(f"touch {FOLDER}/{wish}.done")
                    except Exception as problem:
                        self.failure = f"{wish}: {problem}"
                        print("FAIL", self.failure, flush=True)
            time.sleep(0.3)

    def invite(self):
        """The host of the emulator has this address there."""
        self.emulator.shell(f"printf %s {shlex.quote(self.demo.invite('10.0.2.2'))} > {FOLDER}/link")

    def first(self):
        self.demo.first()
        self.everywhere()

    def second(self):
        self.demo.second()
        self.everywhere(second=True)

    def everywhere(self, second=False):
        for peer in self.demo.peers.values():
            self.demo.wait_for(peer, second)

    def sent(self):
        """The text that was sent for a picture goes again."""
        sent = next(e["id"] for e in reversed(self.demo.host.events) if e.get("ev") == "clip" and e.get("text") == self.demo.texts["sent"])
        self.demo.host.send(cmd="delete", id=sent)
        time.sleep(1)

    def connected(self):
        """The peers do not look for anybody themselves. The app says where it listens with the name of a file."""
        port = next(name.removeprefix("port-") for name in self.emulator.shell(f"ls {FOLDER}").split() if name.startswith("port-"))
        here = self.emulator.adb("forward", "tcp:0", f"tcp:{port}").strip()
        self.demo.connect("127.0.0.1", int(here))
        self.emulator.clean_status_bar()


def size_of(png):
    return struct.unpack(">II", Path(png).read_bytes()[16:24])


def take(kind, language, out, emulator, cli):
    role, folder, size, density, model = DEVICES[kind]
    texts, wanted = PLAN["texts"][language], {Path(p["file"]).stem: tuple(p["size"]) for p in PLAN["pictures"] if p["file"].startswith(f"{folder}/")}
    name = texts["all"]["androidTablet" if kind == "tablet" else role]
    emulator.speak(LOCALES[language])
    emulator.shell(f"rm -r {FOLDER} {FAILED}")
    emulator.shell(f"mkdir -p {FOLDER}; pm clear {APP}; pm grant {APP} android.permission.POST_NOTIFICATIONS")
    demo = Demo("kotlin", shlex.quote(cli), "all", role, language, name)
    answers = Answers(demo, emulator)
    answers.start()
    try:
        emulator.look(size, density, demo.zone)
        given = {"store": "true", "pictures": ",".join(wanted), "name": name, "model": model, "sent": texts["sent"], "search": texts["search"], "folder": texts["folders"]["colors"],
                 "items": len(PLAN["items"]), "sorted": sum("folder" in item for item in PLAN["items"])}
        command = f"am instrument -w -e class {APP}.StoreScreensTest " + " ".join(f"-e {key} {shlex.quote(str(value))}" for key, value in given.items())
        result = emulator.shell(command + f" {APP}.test/androidx.test.runner.AndroidJUnitRunner", timeout=1200)
        target = Path(out) / folder / language
        target.mkdir(parents=True, exist_ok=True)
        wrong = []
        for picture, expected in wanted.items():
            path = target / f"{picture}.png"
            subprocess.run([emulator.adb_path, "-s", emulator.serial, "pull", f"{FOLDER}/{picture}.png", str(path)], capture_output=True)
            if not path.exists() or size_of(path) != expected:
                wrong.append(picture)
        good = "OK (1 test)" in result and not wrong and not answers.failure
        print("PASS" if good else "FAIL", kind, language, sorted(wanted), *([f"without {wrong}"] if wrong else []), flush=True)
        if not good:
            print(result[-3000:], flush=True)
            seen = tempfile.mkdtemp(prefix="nearclip-screens-")
            emulator.adb("pull", FAILED, seen, check=False)
            print("the screen at that moment:", *(str(path) for path in Path(seen).rglob("*.png")), flush=True)
        return good
    finally:
        answers.over = True
        demo.quit()
        emulator.adb("forward", "--remove-all", check=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--device", choices=DEVICES, required=True)
    parser.add_argument("--languages", default=",".join(PLAN["languages"]))
    parser.add_argument("--out", default=str(ROOT / PLAN["folder"]))
    parser.add_argument("--serial", default=os.environ.get("ANDROID_SERIAL"))
    parser.add_argument("--cli", default=str(ROOT / "android/cli/build/install/cli/bin/cli"))
    parser.add_argument("--apks", default=str(ROOT / "android/app/build/outputs/apk"), help="the folder with debug/ and androidTest/")
    options = parser.parse_args()
    app, test = Path(options.apks) / "debug/app-debug.apk", Path(options.apks) / "androidTest/debug/app-debug-androidTest.apk"
    if not all(path.exists() for path in (Path(options.cli), app, test)):
        subprocess.run([str(ROOT / "android/gradlew"), "-p", str(ROOT / "android"), ":cli:installDist", ":app:assembleDebug", ":app:assembleDebugAndroidTest"], check=True)
    emulator = Emulator(options.serial)
    emulator.adb("install", "-r", "-g", str(app))
    emulator.adb("install", "-r", "-t", str(test))
    zone, locale = (emulator.shell(f"getprop {name}").strip() for name in ("persist.sys.timezone", "persist.sys.locale"))
    try:
        failed = [language for language in options.languages.split(",") if not any(take(options.device, language, options.out, emulator, options.cli) for _ in range(2))]
    finally:
        emulator.own_look(zone, locale)
    if failed:
        raise SystemExit(f"no pictures of the {options.device} in {', '.join(failed)}")


if __name__ == "__main__":
    main()
