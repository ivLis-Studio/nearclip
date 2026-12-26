#!/usr/bin/env python3
"""The screenshots of iPhone and iPad for the pictures of the stores, as promo/screens.json asks for them.

    python3 apple/tools/store_screens_ios.py --device iphone --out promo/out/screens [--languages ko,en] [--derived-data DIR]

Command line peers are the other devices (tools/acceptance/store_screens.py), and the UI test StoreScreens works the app on a new simulator for each language, which is deleted
afterwards. Simulators that are there already stay as they are. Needs Xcode and the built nearclip-cli; without --derived-data the app is built first.
"""
import argparse, json, os, plistlib, re, shlex, shutil, subprocess, sys, tempfile, threading, time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance.store_screens import PLAN, Demo

DEVICES = {"iphone": ("phone", "iPhone", ("iPhone-17-Pro-Max", "iPhone-16-Pro-Max")), "ipad": ("tablet", "iPad", ("iPad-Pro-13-inch-M5-12GB", "iPad-Pro-13-inch-M5", "iPad-Pro-13-inch-M4-8GB"))}
LOCALES = {"ko": "ko_KR", "en": "en_US", "ja": "ja_JP", "zh-Hans": "zh_CN", "zh-Hant": "zh_TW", "es": "es_ES", "de": "de_DE"}


def simctl(*arguments, check=True):
    return subprocess.run(["xcrun", "simctl", *arguments], capture_output=True, text=True, check=check).stdout


def simulator(kind, language):
    """A new one that speaks this language, with the status bar of the App Store."""
    _, name, models = DEVICES[kind]
    sdk = subprocess.run(["xcrun", "--sdk", "iphonesimulator", "--show-sdk-version"], capture_output=True, text=True, check=True).stdout.strip()
    runtimes = [r for r in json.loads(simctl("list", "runtimes", "-j"))["runtimes"] if r.get("platform") == "iOS" and r.get("isAvailable") and r["version"].split(".")[0] == sdk.split(".")[0]]
    runtime = min(runtimes, key=lambda r: [int(n) for n in r["version"].split(".")])
    known = {t["identifier"] for t in runtime.get("supportedDeviceTypes", [])}
    model = next(f"com.apple.CoreSimulator.SimDeviceType.{m}" for m in models if not known or f"com.apple.CoreSimulator.SimDeviceType.{m}" in known)
    udid = simctl("create", name, model, runtime["identifier"]).strip()
    settings = Path.home() / f"Library/Developer/CoreSimulator/Devices/{udid}/data/Library/Preferences/.GlobalPreferences.plist"
    settings.parent.mkdir(parents=True, exist_ok=True)
    values = plistlib.loads(settings.read_bytes()) if settings.exists() else {}
    settings.write_bytes(plistlib.dumps(values | {"AppleLanguages": [language], "AppleLocale": LOCALES[language]}, fmt=plistlib.FMT_BINARY))
    simctl("boot", udid)
    simctl("bootstatus", udid, "-b")
    simctl("status_bar", udid, "override", "--time", "9:41", "--dataNetwork", "wifi", "--wifiMode", "active", "--wifiBars", "3", "--cellularMode", "active", "--cellularBars", "4",
           "--batteryState", "discharging", "--batteryLevel", "100")
    return udid


def port_of(name):
    """Where the app on the simulator listens. It has the network of this Mac, and says so over Bonjour."""
    browser = subprocess.Popen(["dns-sd", "-L", name, "_nearclip._tcp", "local."], stdout=subprocess.PIPE, text=True)
    threading.Timer(10, browser.kill).start()
    for line in browser.stdout:
        if found := re.search(r"can be reached at \S+:(\d+)", line):
            browser.kill()
            return int(found[1])


class Answers(threading.Thread):
    """Does what the test asks for in its folder."""
    def __init__(self, demo, folder, name):
        super().__init__(daemon=True)
        self.demo, self.folder, self.name_of_app, self.over, self.failure = demo, folder, name, False, None

    def run(self):
        while not self.over:
            for wish in ("invite", "first", "connected", "sent", "second"):
                file = self.folder / wish
                if file.exists():
                    file.unlink()
                    try:
                        getattr(self, wish)()
                        (self.folder / f"{wish}.done").touch()
                    except Exception as problem:
                        self.failure = f"{wish}: {problem}"
                        print("FAIL", self.failure, flush=True)
            time.sleep(0.1)

    def invite(self):
        (self.folder / "link").write_text(self.demo.invite())

    def first(self):
        self.demo.first()
        self.everywhere()

    def second(self):
        self.demo.second()
        self.everywhere(second=True)

    def everywhere(self, second=False):
        """The app cannot be asked what it has. The peers got it in the same way."""
        for peer in self.demo.peers.values():
            self.demo.wait_for(peer, second)
        time.sleep(4)

    def sent(self):
        """The text that was sent for a picture goes again."""
        sent = next(e["id"] for e in reversed(self.demo.host.events) if e.get("ev") == "clip" and e.get("text") == self.demo.texts["sent"])
        self.demo.host.send(cmd="delete", id=sent)
        time.sleep(1)

    def connected(self):
        """The peers do not look for anybody themselves."""
        self.demo.connect("127.0.0.1", port_of(self.name_of_app))
        time.sleep(1)


def take(kind, language, out, derived, cli):
    role, name, _ = DEVICES[kind]
    texts = PLAN["texts"][language]
    folder = Path(tempfile.mkdtemp(prefix="nearclip-screens-", dir="/tmp"))
    udid = simulator(kind, language)
    demo = Demo("swift", shlex.quote(cli), "apple", role, language)
    answers = Answers(demo, folder, name)
    answers.start()
    try:
        env = os.environ | {f"TEST_RUNNER_{key}": value for key, value in {
            "NC_SCREENS": str(folder), "NC_LANG": language, "NC_LOCALE": LOCALES[language], "NC_ZONE": demo.zone, "NC_SENT": texts["sent"], "NC_SEARCH": texts["search"],
            "NC_FOLDER": texts["folders"]["colors"]}.items()}
        test = subprocess.run(["xcodebuild", "test-without-building", "-project", str(ROOT / "apple/Nearclip.xcodeproj"), "-scheme", "NearclipiOS", "-derivedDataPath", derived,
                               "-destination", f"platform=iOS Simulator,id={udid}", "-only-testing:NearclipiOSUITests/StoreScreens/testScreens", "-test-timeouts-enabled", "YES",
                               "-maximum-test-execution-time-allowance", "900", "CODE_SIGNING_ALLOWED=YES", "CODE_SIGN_IDENTITY=-"], env=env, capture_output=True, text=True)
        shots = sorted(folder.glob("*.png"))
        target = Path(out) / kind / language
        target.mkdir(parents=True, exist_ok=True)
        for shot in shots:
            shutil.copy(shot, target / shot.name)
        print("PASS" if test.returncode == 0 else "FAIL", kind, language, [shot.stem for shot in shots], flush=True)
        if test.returncode:
            print("\n".join(line for line in test.stdout.splitlines() if "error:" in line)[-3000:] or test.stdout[-3000:], test.stderr[-1500:], flush=True)
        return test.returncode == 0
    finally:
        answers.over = True
        demo.quit()
        simctl("shutdown", udid, check=False)
        simctl("delete", udid, check=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--device", choices=DEVICES, required=True)
    parser.add_argument("--languages", default=",".join(PLAN["languages"]))
    parser.add_argument("--out", default=str(ROOT / PLAN["folder"]))
    parser.add_argument("--derived-data")
    parser.add_argument("--cli")
    options = parser.parse_args()
    derived = options.derived_data or str(ROOT / "apple/build/dd")
    if not options.derived_data:
        subprocess.run(["xcodebuild", "build-for-testing", "-quiet", "-project", str(ROOT / "apple/Nearclip.xcodeproj"), "-scheme", "NearclipiOS", "-derivedDataPath", derived,
                        "-destination", "generic/platform=iOS Simulator", "CODE_SIGNING_ALLOWED=YES", "CODE_SIGN_IDENTITY=-"], check=True)
    builds = [ROOT / f"apple/NearclipKit/.build/{kind}/nearclip-cli" for kind in ("release", "debug")]
    cli = options.cli or str(next(path for path in builds if path.exists()))
    failed = [language for language in options.languages.split(",") if not take(options.device, language, options.out, derived, cli) and not take(options.device, language, options.out, derived, cli)]
    if failed:
        raise SystemExit(f"no pictures of {options.device} in {', '.join(failed)}")


if __name__ == "__main__":
    main()
