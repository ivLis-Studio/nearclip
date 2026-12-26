#!/usr/bin/env python3
"""Installs the Microsoft Store edition of the Windows app on the desktop of a CI runner and works it like a person. Some steps of windows_ci.py run
on the installed package, and those for what is different in a package: the list of all apps, nearclip: links, backups with a double click, the
startup task, the rules of the firewall, the language, files for other apps, and the share sheet.

  windows/scripts/package-msix.ps1 -Version 1.9.0 -TestCertificate -OutDir DIR
  python tools/acceptance/windows_store_ci.py --packages DIR [--cli Nearclip.Cli.exe] [--shots DIR] [--only sharing,again]
"""
import argparse, collections, csv, ctypes, hashlib, io, json, os, shutil, subprocess, sys, tempfile, threading, time, traceback, winreg
from ctypes import wintypes as w
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from tools.acceptance import windows_ci as ci, windows_desktop as desktop
from tools.acceptance.windows_desktop import keys, wait
from tools.interop.run import is_clip

# After windows_desktop, which says how it uses COM.
import comtypes.client
from comtypes import COMMETHOD, GUID, HRESULT, IUnknown

SOURCE = ROOT / "windows/tests/ShareSource/ShareSource.csproj"
SOURCE_EXE = SOURCE.parent / "bin/Release/net10.0-windows10.0.22621.0/ShareSource.exe"
PASSWORD = "correct horse"
# Most of the Nearclip icon has this color.
ICON = 76, 91, 245

desktop._declare(desktop.kernel32, w.HANDLE, ("OpenProcess", w.DWORD, w.BOOL, w.DWORD))
desktop._declare(desktop.kernel32, w.LONG, ("GetPackageFullName", w.HANDLE, w.LPVOID, w.LPWSTR))
desktop._declare(desktop.advapi32, w.BOOL, ("GetTokenInformation", w.HANDLE, w.INT, w.LPVOID, w.DWORD, w.LPVOID))
desktop._declare(desktop.user32, w.BOOL, ("MoveWindow", w.HWND, w.INT, w.INT, w.INT, w.INT, w.BOOL))


class IApplicationActivationManager(IUnknown):
    """How the taskbar and the Start menu start the app of a package."""
    _iid_ = GUID("{2E941141-7F97-4756-BA1D-9DECDE894A3D}")
    _methods_ = [COMMETHOD([], HRESULT, "ActivateApplication", (["in"], w.LPCWSTR, "app"), (["in"], w.LPCWSTR, "arguments"), (["in"], ctypes.c_int, "options"),
                           (["out"], ctypes.POINTER(w.DWORD), "process"))]


def powershell(command, check=True):
    """Runs a command in Windows PowerShell, which has the cmdlets for packages, and returns what it prints."""
    # The modules of PowerShell 7, which started this script, are not for it.
    env = {name: value for name, value in os.environ.items() if name.upper() != "PSMODULEPATH"}
    start = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.Encoding]::UTF8; " + ("$ErrorActionPreference = 'Stop'; " if check else "")
    done = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", start + command],
                          capture_output=True, encoding="utf-8", errors="replace", env=env, timeout=600)
    if check and done.returncode:
        raise AssertionError(f"{command}\n{done.stdout}\n{done.stderr}")
    return done.stdout.strip("\ufeff\r\n ")


def belong_to_user():
    """What this script creates belongs to the user from now on, and not to the administrators. Python opens its temporary folders to their owner only,
    and Windows can start the package with the rights of a normal user."""
    token, size, user = w.HANDLE(), w.DWORD(), ctypes.create_string_buffer(256)
    # A TOKEN_USER (1) begins with the pointer to the user, which is all there is in a TOKEN_OWNER (4).
    if not (desktop.advapi32.OpenProcessToken(desktop.kernel32.GetCurrentProcess(), 0x88, ctypes.byref(token))  # to query it and change its defaults
            and desktop.advapi32.GetTokenInformation(token, 1, user, len(user), ctypes.byref(size))
            and desktop.advapi32.SetTokenInformation(token, 4, user, ctypes.sizeof(w.LPVOID))):
        raise ctypes.WinError(ctypes.get_last_error())


# ---------------------------------------------------------------------- the installed app

class Process(desktop.UserProcess):
    """A process that Windows started."""

    def __init__(self, pid):
        self.pid = pid
        # To end it, to wait for its end, and to ask what it is. None: it has ended already.
        self._handle = desktop.kernel32.OpenProcess(0x101001, False, pid)

    @property
    def package(self):
        """The full name of the package it runs as."""
        length, name = w.UINT(512), ctypes.create_unicode_buffer(512)
        return name.value if desktop.kernel32.GetPackageFullName(self._handle, ctypes.byref(length), name) == 0 else None

    @property
    def rights(self):
        """Whose rights it has, by its integrity level."""
        token, size, label = w.HANDLE(), w.DWORD(), ctypes.create_string_buffer(256)
        if not (desktop.advapi32.OpenProcessToken(self._handle, 8, ctypes.byref(token))
                and desktop.advapi32.GetTokenInformation(token, 25, label, len(label), ctypes.byref(size))):
            raise ctypes.WinError(ctypes.get_last_error())
        # A TOKEN_MANDATORY_LABEL begins with the pointer to a SID, which has the level at its end.
        level = int.from_bytes(ctypes.string_at(ctypes.cast(label, ctypes.POINTER(w.LPVOID))[0] + 8, 4), "little")
        return {0x2000: "a normal user", 0x3000: "an administrator"}.get(level, hex(level))

    def wait(self, timeout):
        return super().wait(timeout) if self._handle else None


def processes():
    """All processes of Nearclip."""
    found = subprocess.run(["tasklist", "/fi", "imagename eq Nearclip.exe", "/fo", "csv", "/nh"], capture_output=True, encoding="utf-8", errors="replace").stdout
    return sorted(int(row[1]) for row in csv.reader(found.splitlines()) if len(row) > 1)


class StoreApp(ci.App):
    """Nearclip as a package. Windows starts it, says which package it is, and decides where its data is."""

    def __init__(self, family, name, folder):
        self.family, self.name, self.folder = family, name, Path(folder)
        self.id = family + "!Nearclip"
        self.exe = str(self.folder / "Nearclip.exe")
        self.port = 45821
        self.process = None
        # Starts with arguments go through Windows as well, unless it loses them (first_start).
        self.direct = False
        self.opened = []
        self.speak("en-US")

    def speak(self, language):
        """The language that its texts are expected in."""
        texts = ElementTree.parse(ROOT / f"windows/src/Nearclip.App/Strings/{language}/Resources.resw")
        self.texts = {entry.get("name"): entry.findtext("value") for entry in texts.iter("data")}

    @property
    def data(self):
        """Windows can keep what a package writes to AppData in a folder of its own."""
        local = Path(os.environ["LOCALAPPDATA"])
        apart = local / "Packages" / self.family / "LocalCache/Local/Nearclip"
        return apart if (apart / "logs").exists() else local / "Nearclip"

    @property
    def temp(self):
        return Path(os.environ["LOCALAPPDATA"], "Packages", self.family, "TempState")

    def elements(self):
        """Says when UI Automation takes long, because a notice that shows for a few seconds can be over by then."""
        started = time.monotonic()
        found = super().elements()
        if time.monotonic() - started > 1:
            print(f"  UI Automation took {time.monotonic() - started:.1f} s for {self.windows()}", flush=True)
        return found

    def start(self, language="en-US", as_user=False):
        self.stop()
        self.speak(language)
        if language == "en-US":
            self.open()
        else:
            self.launch("--lang", language)
        self.attach()

    def open(self):
        """Like a click on it in the Start menu."""
        subprocess.run(["explorer.exe", f"shell:AppsFolder\\{self.id}"])

    def launch(self, *arguments):
        """A start with arguments."""
        if self.direct:
            return subprocess.Popen([self.exe, *arguments])
        manager = comtypes.client.CreateObject("{45BA127D-10A8-46EA-8AB7-56EA9078943C}", interface=IApplicationActivationManager)
        return Process(manager.ActivateApplication(self.id, subprocess.list2cmdline(arguments), 0))

    def attach(self):
        """Finds the running Nearclip."""
        handle = wait("start of the app", lambda: desktop.user32.FindWindowW("NearclipMessageWindow", None), 60)
        self.process = Process(desktop.Window(handle).process)
        assert self.process.package == self.name, f"it does not run as the package {self.name}: {self.process.package}"

    def run(self, *arguments):
        """A later start, which hands its arguments over to the running app. Links and backups go the way that Windows takes them."""
        if arguments[0].startswith("nearclip:"):
            known = {x.handle for x in desktop.windows()}
            os.startfile(arguments[0])
            which_app(wait("answer to the link", lambda: next((x for x in desktop.windows() if x.handle not in known), None), 20))
        elif arguments[0].endswith(".nearclip"):
            self.opened.append(Path(arguments[0]))
            double_click(self.opened[-1])
        else:
            code = self.launch(*arguments).wait(30)
            assert not code, f"the start with {arguments} ended with {code & 0xFFFFFFFF:#x}"


class Film(threading.Thread):
    """The last seconds of the screen, which show what a step that fails has missed."""

    def __init__(self):
        super().__init__(daemon=True)
        self._pictures = collections.deque(maxlen=50)
        self.start()

    def run(self):
        while True:
            picture = io.BytesIO()
            try:
                desktop.picture().convert("RGB").save(picture, "JPEG", quality=70)
                self._pictures.append((time.monotonic(), picture.getvalue()))
            except OSError:
                pass  # the resolution changes just now
            time.sleep(0.4)

    def save(self, folder, name):
        """Each picture is named after how many seconds ago it was."""
        now = time.monotonic()
        for at, picture in list(self._pictures):
            (folder / f"{name}-{now - at:04.1f}.jpg").write_bytes(picture)


class StoreRun(ci.Run):
    def __init__(self, cli, shots):
        super().__init__(None, cli, shots)
        self.film = Film()

    def step(self, name, function):
        super().step(name, function)
        if name in self.failures:
            self.film.save(self.shots, f"FAIL-{name}")
            # Neither a share that hangs nor a folder that is still open gets in the way of the next one.
            for program in ("ShareSource.exe", "Nearclip.exe"):
                subprocess.run(["taskkill", "/f", "/im", program], capture_output=True)
            for window in desktop.windows():
                if window.kind == "CabinetWClass":
                    desktop.user32.PostMessageW(window.handle, 0x10, 0, 0)


# ---------------------------------------------------------------------- File Explorer

def explorer(address, title):
    """Opens a folder in a window of its own."""
    known = {x.handle for x in desktop.windows()}
    subprocess.run(["explorer.exe", address])
    window = wait(f"window of {address}", lambda: next((x for x in desktop.windows()
                                                       if x.kind == "CabinetWClass" and x.handle not in known and title in x.title), None), 30)
    time.sleep(1.5)
    return window


def close(window):
    desktop.user32.PostMessageW(window.handle, 0x10, 0, 0)
    wait(f"end of {window}", lambda: not window.visible)


def which_app(window):
    """Windows can ask which app it should be when it opens something for the first time."""
    if any(e.name == "Just once" for e in desktop.elements(window)):
        print("  Windows asks which app opens it:", [e.name for e in desktop.elements(window) if e.kind in ("ListItem", "Button")], flush=True)
        for name in ("Nearclip", "Just once"):
            desktop.click(*next(e for e in desktop.elements(window) if e.name == name).center)
            time.sleep(0.5)


def double_click(path):
    """Opens a file with a double click in File Explorer. The names there have no extension when Windows knows the type."""
    folder = explorer(str(path.parent), path.parent.name)
    file = wait(path.name, lambda: next((e for e in desktop.elements(folder) if e.kind == "ListItem" and e.name in (path.name, path.stem)), None), 20)
    spot = file.rect[0] + 60, file.center[1]
    assert desktop.window_at(*spot).handle == folder.handle, f"{folder} is covered by {desktop.window_at(*spot)}"
    desktop.click(*spot)
    desktop.click(*spot)
    which_app(wait("answer to the double click", lambda: (x := desktop.in_front()).handle not in (folder.handle, None) and x.visible and x, 20))
    time.sleep(1)
    close(folder)


# ---------------------------------------------------------------------- installing

def install(packages):
    """The bundle that goes to the Store, signed with a certificate of this PC, and the Windows App Runtime that the Store would bring along."""
    signed = packages / "test-signed"
    bundle, certificate = next(signed.glob("*.msixbundle")), next(signed.glob("*.cer"))
    needs = [file for file in packages.glob("work-*/appx-x64/*/Dependencies/**/*")
             if file.suffix in (".msix", ".appx") and file.parent.name.lower() in ("x64", "dependencies")]
    if not needs:
        needs = sorted(Path.home().glob(".nuget/packages/microsoft.windowsappsdk.runtime/*/tools/MSIX/win10-x64/Microsoft.WindowsAppRuntime.?.msix"))[-1:]
        print("the build left no Dependencies, so they come from the NuGet package", flush=True)
    print("installing", bundle.name, "with", [file.name for file in needs], flush=True)
    subprocess.run(["certutil", "-f", "-addstore", "TrustedPeople", str(certificate)], check=True, stdout=subprocess.DEVNULL)
    # Windows takes signed packages that do not come from the Store.
    with winreg.CreateKeyEx(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", 0, winreg.KEY_WRITE | winreg.KEY_WOW64_64KEY) as key:
        winreg.SetValueEx(key, "AllowAllTrustedApps", 0, winreg.REG_DWORD, 1)
    try:
        powershell(f"Add-AppxPackage -Path '{bundle}' -DependencyPath " + ", ".join(f"'{file}'" for file in needs))
    except AssertionError:
        print(powershell("Get-AppxLog | Select-Object -First 40 | Format-List TimeCreated, Message | Out-String -Width 300", check=False), flush=True)
        raise
    found = json.loads(powershell("Get-AppxPackage -Name ivLis-STUDIO.Nearclip | Select-Object PackageFamilyName, PackageFullName, InstallLocation, Version, "
                                  "@{n='Architecture';e={[string]$_.Architecture}}, @{n='Status';e={[string]$_.Status}}, "
                                  "@{n='Dependencies';e={@($_.Dependencies.PackageFullName)}} | ConvertTo-Json"))
    print("installed", json.dumps(found, indent=2), flush=True)
    assert found["Status"] == "Ok" and found["Version"] == ci.VERSION + ".0", found
    return StoreApp(found["PackageFamilyName"], found["PackageFullName"], found["InstallLocation"])


# ---------------------------------------------------------------------- the steps

def first_start(run):
    """Opened with a double click in the list of all apps, as a new user finds it: the introduction with its three pages. The firewall lets the other
    devices in already, and nothing opens at login before the user wants that."""
    app, problem = run.app, None
    apps = explorer("shell:AppsFolder", "")
    try:
        desktop.type_text("Nearclip")
        icon = wait("Nearclip in the list of all apps", lambda: next((e for e in desktop.elements(apps)
                                                                     if e.kind == "ListItem" and e.name == "Nearclip" and not e.offscreen), None), 20)
        desktop.picture().save(run.shots / "all-apps.png")
        desktop.click(*icon.center)
        desktop.click(*icon.center)
        app.attach()
    except AssertionError as e:
        problem = e
        app.open()
        app.attach()
    close(apps)
    print("  it has the rights of", app.process.rights, "and keeps its data in", app.data, flush=True)
    window = app.window(holding="NextButton", timeout=30)
    for page in range(3):
        time.sleep(0.8)
        if page == 1:
            app.expect(name="✓ " + app.text("Allowed"))
            login = next(e for e in app.elements() if e.kind == "Button" and e.pattern("Toggle"))
            assert login.pattern("Toggle").CurrentToggleState == 0, "it opens at login without being asked"
        run.shot(f"introduction-{page}", window)
        app.click("NextButton")
    app.gone()

    def settings():
        return json.loads((app.data / "settings.json").read_text("utf-8"))

    def takes_arguments():
        app.run("--theme", "light")
        return wait("argument of a later start", lambda: settings().get("theme") == "light", 8)
    assert settings()["onboardingDone"]
    try:
        takes_arguments()
    except (AssertionError, comtypes.COMError, subprocess.SubprocessError) as e:
        print("  Windows does not pass arguments on, so they go straight to the program:", e, flush=True)
        app.direct = True
        takes_arguments()
    if problem:
        raise problem


def texts(run):
    """Text both ways, with the toast."""
    app, phone = run.begin(), run.phone
    phone.send(cmd="send_text", text="From the phone to the package")
    run.shot("toast", app.window(holding="TitleText"), margin=12)
    wait("text on the clipboard", lambda: run.clipboard.text() == "From the phone to the package")
    run.copy("From the package to the phone")


def again(run):
    """Quit from the menu of the history and opened from the Start menu: the devices and the history are there. A second click shows the history."""
    app, phone = run.begin(), run.phone
    run.receive(phone, "Before the restart")
    run.copy("Copied on this PC")
    app.gone()
    keys("win+alt+v")
    app.window(holding="Search")
    time.sleep(0.4)
    app.click("MoreButton")
    phone.mark()
    app.choose("Quit")
    phone.expect("goodbye", ci.named("peer_down", id=run.id))
    assert app.process.wait(20) == 0
    app.process = None
    app.open()
    app.attach()
    phone.expect("the app again", ci.named("peer_up", id=run.id), timeout=30)
    time.sleep(1)
    assert not app.windows(), f"it opened {app.windows()}"
    app.open()
    window = app.window(holding="Search")
    app.row("Before the restart")
    app.row("Copied on this PC")
    run.shot("after-restart", window)
    wait("end of the second start", lambda: processes() == [app.process.pid])


def pages(run):
    """All pages of the settings. The pictures show what stands further down."""
    app = run.begin()
    for page in ci.PAGES:
        app.run("--show", f"settings:{page}")
        app.expect("NavGeneral")
        for said in {"devices": ["✓ " + app.text("Allowed")], "general": [app.text("About_Version", ci.VERSION)]}.get(page, []):
            wait(said, lambda: app.find(name=said, anywhere=True))
        ci.whole_page(run, f"settings-{page}")


def languages(run):
    """The texts of every language are in the package, and the language of Windows comes back. Windows keeps what was chosen for a package by itself."""
    app = run.begin()

    def shown(language):
        app.run("--show", "settings:general")
        app.expect("NavDevices")
        time.sleep(0.5)
        run.shot(f"language-{language}")
        name, wanted = app.expect("NavDevices").name, app.text("Page_Devices")
        assert name == wanted, f"with the language {language} the page for devices is called '{name}', and not '{wanted}'"
    try:
        for language in ("es-ES", "ko-KR", "ja-JP", "zh-Hans", "zh-Hant", "de-DE"):
            app.start(language)
            shown(language)
        app.stop()
        app.speak("en-US")
        app.launch("--lang", "system")
        app.attach()
        shown("system")
    finally:
        # The other steps expect English, whatever Windows has kept.
        app.stop()
        app.launch("--lang", "en-US")
        app.attach()


def login(run):
    """Open at login turns the startup task of the package on and off. Windows keeps it, so the page is opened anew each time."""
    app = run.begin()
    name = app.text("Gen_OpenAtLogin")

    def switch():
        app.run("--show", "settings:general")
        wait(name, lambda: app.find(name=name, kind="Button", anywhere=True)).pattern("ScrollItem").ScrollIntoView()
        time.sleep(0.5)
        return app.expect(name=name, kind="Button")

    def task():
        """What Windows has noted: 0 is off, 2 is on."""
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData"
                                rf"\{app.family}\NearclipStartup") as key:
                return winreg.QueryValueEx(key, "State")[0]
        except FileNotFoundError:
            return None
    assert switch().pattern("Toggle").CurrentToggleState == 0, "it opens at login without being asked"
    for on in (1, 0):
        app.click(switch())
        time.sleep(1)
        run.shot("login-on" if on else "login-off")
        app.close(app.window(holding="NavGeneral"))
        assert switch().pattern("Toggle").CurrentToggleState == on, f"the switch is not {'on' if on else 'off'} when the page is opened again"
        print(f"  the switch is {'on' if on else 'off'}, and the startup task has the state {task()}", flush=True)
        app.close(app.window(holding="NavGeneral"))


def restoring(run):
    """The backup of the step before, opened with a double click on a Nearclip that has no history: its item comes back."""
    if not run.app.opened:
        raise AssertionError("there is no backup, it comes from the step backups")
    app = run.begin()
    app.run(str(run.app.opened[0]))
    app.click(app.expect(name=app.text("BackupPassword"), kind="Edit", timeout=20))
    desktop.type_text(PASSWORD)
    keys("enter")
    app.expect(name=app.text("RestoreInfo"), timeout=30)
    wait("focus on Restore", lambda: app.expect("PrimaryButton").focused)
    keys("enter")
    app.expect(name=app.text("RestoreDone", 1, 0), timeout=30)
    run.shot("restored")
    app.click("CloseButton")
    app.close(app.window(holding="NavGeneral"))
    app.history()
    app.row("Something for the backup")
    run.shot("restored-history")


# ---------------------------------------------------------------------- the share sheet

class Source:
    """Another app that shares something. It is there until the share is over."""

    def __init__(self, kind, *what):
        self._log = Path(tempfile.mkdtemp(prefix="nearclip-source-"), "log.txt")
        # A normal app: Windows does not show the sheet over one that runs as an administrator.
        self._process = desktop.UserProcess([str(SOURCE_EXE), str(self._log), kind, *map(str, what)], os.environ)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        print("  the other app says", self._log.read_text("utf-8").splitlines() if self._log.exists() else [], flush=True)
        self._process.kill()


def icon_in(window):
    """The middle of the first Nearclip icon that a window shows."""
    picture = desktop.picture(window.rect).convert("RGB")
    found = ci.ImageChops.difference(picture, ci.Image.new("RGB", picture.size, ICON)).convert("L").point(lambda difference: 255 * (difference < 3))
    if not found.getbbox():
        return None
    top = found.getbbox()[1]
    left = found.crop((0, top, picture.width, top + 16)).getbbox()[0]
    _, _, right, bottom = found.crop((left, top, left + 64, top + 64)).getbbox()
    return (window.rect[0] + left + right // 2, window.rect[1] + top + bottom // 2) if min(right, bottom) >= 16 else None


def share(run, name, kind, *what, to=None):
    """Another app shares this. The user chooses Nearclip in the share sheet, and in its window one device or all of them."""
    app, known, places = run.app, {x.handle for x in desktop.windows()}, []

    def tile():
        """Nearclip in the sheet, once that stands still. The sheet does not answer UI Automation, so its picture has to do."""
        places.append(next((spot for x in desktop.windows() if x.handle not in known and x.title != "Share source" and (spot := icon_in(x))), None))
        return places[-1] in places[-2:-1] and places[-1]
    with Source(kind, *what):
        spot = wait("Nearclip in the share sheet", tile, 40, step=0.4)
        desktop.picture().save(run.shots / f"sheet-{name}.png")
        desktop.click(*spot)
        if app.process is None:
            app.attach()
        app.expect(name=app.text("ShareTo"), timeout=40)
        time.sleep(0.8)
        if to:
            app.click(app.starting(to, "CheckBox"))
        ci.park()
        run.shot(f"share-{name}")
        app.press("ShareSend")
        app.expect(name=app.text("ShareSent"), timeout=30)
        run.shot(f"share-{name}-sent")
        app.gone()
        # The process that Windows started for the share tells the other app, and ends.
        wait("end of the process for the share", lambda: processes() == [app.process.pid], 20)
        time.sleep(1)
    left = list((app.temp / "Share").glob("*")) if (app.temp / "Share").exists() else []
    assert not left, f"the share left {left} behind"


def share_text(run):
    """A text for one device."""
    run.begin()
    run.phone.mark()
    run.tablet.mark()
    share(run, "text", "text", "Shared by another app ✓ 안녕", to="Pixel 9")
    print("  arrived:", run.phone.expect("shared text", is_clip(text="Shared by another app ✓ 안녕")), flush=True)
    ci.nothing_sent(run.tablet)


def share_link(run):
    """A link for all devices."""
    run.begin()
    peers = run.phone, run.tablet, run.laptop
    for peer in peers:
        peer.mark()
    share(run, "link", "link", "https://example.com/shared?id=7")
    for peer in peers:
        peer.expect("shared link", is_clip(text="https://example.com/shared?id=7"))


def share_picture(run):
    """A picture for all devices."""
    run.begin()
    path = Path(ci.picture_of(ci.INVOICE))
    run.phone.mark()
    share(run, "picture", "picture", path)
    clip = run.phone.expect("shared picture", lambda e: e.get("ev") == "clip" and e.get("kind") == "image", timeout=30)
    print("  arrived:", clip, "the same file:", clip["sha"] == hashlib.sha256(path.read_bytes()).hexdigest(), flush=True)


def share_files(run):
    """Two files for one device."""
    run.begin()
    phone, folder = run.phone, Path(tempfile.mkdtemp(prefix="nearclip-shared-"))
    contents = {"Plan für Montag.txt": "Milk, bread, 우유".encode(), "Archive.bin": os.urandom(300_000)}
    for name, content in contents.items():
        (folder / name).write_bytes(content)
    share(run, "files", "files", *(folder / name for name in contents), to="Pixel 9")

    def arrived():
        phone.mark()
        phone.send(cmd="list_files")
        files = phone.expect("files", ci.named("files"))["files"]
        return sorted(f["name"] for f in files if f["status"] == "completed") == sorted(contents) and files
    files = wait("both files", arrived, 30, step=0.5)
    for file in files:
        phone.mark()
        phone.send(cmd="received_file", id=file["id"])
        path = phone.expect("file", ci.named("file_path", id=file["id"]))["path"]
        assert Path(path).read_bytes() == contents[file["name"]], f"{file['name']} arrived with other contents"
    print("  arrived:", [(f["name"], f["size"]) for f in files], flush=True)


def share_first(run):
    """A share while Nearclip does not run. It starts for that, without anything else, and stays."""
    app = run.begin()
    app.stop()
    run.phone.mark()
    share(run, "first", "text", "Shared while Nearclip was off", to="Pixel 9")
    run.phone.expect("shared text", is_clip(text="Shared while Nearclip was off"), timeout=40)
    time.sleep(3)
    assert app.process.poll() is None, "Nearclip ended with the share"
    run.copy("Copied after the share")


# ---------------------------------------------------------------------- files for other apps

def dragging(run):
    """A picture dragged out of the history into a folder. The package writes a file for that, which File Explorer has to find."""
    app, target = run.begin(), Path(tempfile.mkdtemp(prefix="nearclip-dropped-"))
    run.phone.send(cmd="send_image", path=ci.picture_of(ci.INVOICE), mime="image/png")
    wait("picture on the clipboard", lambda: "PNG" in run.clipboard.formats())
    app.gone()
    folder = explorer(str(target), target.name)
    # The history opens at the right edge.
    desktop.user32.MoveWindow(folder.handle, 100, 100, 1000, 700, True)
    app.history()
    row, (left, top, right, bottom) = app.row(app.text("Kind_Image")), folder.rect
    desktop.drag(row.center, (left + (right - left) * 3 // 4, top + (bottom - top) * 3 // 4), lambda: desktop.picture().save(run.shots / "dragging.png"))
    file = wait("picture in the folder", lambda: next(target.iterdir(), None), 15)
    time.sleep(1)
    print("  dropped:", file.name, flush=True)
    assert ci.Image.open(file).size == (900, 420)
    close(folder)


def no_errors(run, since):
    """Nearclip met nothing it did not expect, and Windows knows of no crash."""
    log = (run.app.data / "logs/nearclip.log").read_text("utf-8")
    print("  in its log:", *(line for line in log.splitlines() if any(word in line for word in ("unavailable", "failed", "share", "stays"))), sep="\n    ", flush=True)
    crashes = powershell(f"Get-WinEvent -FilterHashtable @{{LogName='Application'; StartTime=[datetime]'{since}'}} -ErrorAction SilentlyContinue | "
                         "Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error', 'Application Hang' -and $_.Message -match 'Nearclip\\.exe' } | "
                         "Format-List TimeCreated, ProviderName, Message | Out-String -Width 400", check=False)
    (run.shots / "crashes.txt").write_text(crashes, "utf-8")
    assert not crashes, crashes
    ci.no_errors(run)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--packages", type=Path, required=True, help="what package-msix.ps1 -TestCertificate wrote")
    parser.add_argument("--cli", type=Path, default=ci.CLI)
    parser.add_argument("--shots", type=Path, default=Path(tempfile.gettempdir()) / "nearclip-store-shots")
    parser.add_argument("--only", default="", help="names of steps or their beginnings, separated by commas. The first start and pairing always run")
    args = parser.parse_args()
    args.shots.mkdir(parents=True, exist_ok=True)
    for project, made in ((ROOT / "windows/src/Nearclip.Cli/Nearclip.Cli.csproj", args.cli), (SOURCE, SOURCE_EXE)):
        if not made.exists():
            subprocess.run(["dotnet", "build", project, "-c", "Release"], check=True)

    belong_to_user()
    # Where people keep their files. The usual place for temporary ones lies below AppData, and what a package writes there can end up in a folder of its own.
    tempfile.tempdir = tempfile.mkdtemp(prefix="nearclip-store-", dir=Path.home())
    since = time.strftime("%Y-%m-%d %H:%M:%S")
    run = StoreRun(args.cli, args.shots)
    app = run.app = install(args.packages)
    only = [name for name in args.only.split(",") if name]

    def step(name, function):
        if not only or any(name.startswith(start) for start in only):
            run.step(name, lambda: function(run))

    try:
        run.step("probe", lambda: ci.probe(run))
        run.step("first_start", lambda: first_start(run))
        # The phone comes in through a link that Windows hands to the package.
        run.step("pairing", lambda: ci.pairing(run))
        # Without the other devices none of these can work.
        for function in () if "pairing" in run.failures else (texts, again, ci.toasts, ci.pasting, ci.codes, ci.searching, ci.titles, ci.receiving, ci.backups,
                                                              restoring, pages, languages, login, share_text, share_link, share_picture, share_files,
                                                              share_first, dragging):
            step(function.__name__, function)
        run.step("no-errors", lambda: no_errors(run, since))
    finally:
        try:
            app.stop()
        except Exception:
            traceback.print_exc()
        for peer in run.peers:
            peer.quit()
            (args.shots / f"peer-{peer.name}.log").write_text("\n".join(peer.log), "utf-8")
        if (app.data / "logs").exists():
            shutil.copytree(app.data / "logs", args.shots / "logs", dirs_exist_ok=True)
        # What Windows says about starting and installing packages.
        for log in ("Microsoft-Windows-TWinUI/Operational", "Microsoft-Windows-AppModel-Runtime/Admin", "Microsoft-Windows-AppXDeploymentServer/Operational"):
            events = powershell(f"Get-WinEvent -FilterHashtable @{{LogName='{log}'; StartTime=[datetime]'{since}'; Level=1,2,3}} -MaxEvents 200 "
                                "-ErrorAction SilentlyContinue | Format-List TimeCreated, Id, Message | Out-String -Width 300", check=False)
            (args.shots / "logs").mkdir(exist_ok=True)
            (args.shots / "logs" / f"{log.split('/')[0]}.txt").write_text(events, "utf-8")
    print("failed:", ", ".join(run.failures) or "nothing", flush=True)
    return 1 if run.failures else 0


if __name__ == "__main__":
    sys.exit(main())
