"""The Windows desktop for windows_ci.py: windows and screenshots, UI Automation, real mouse and keyboard input, the clipboard,
programs to paste into, and the display settings a test changes. Needs comtypes and Pillow."""
import contextlib, ctypes, http.server, json, os, struct, subprocess, sys, tempfile, threading, time, winreg
from ctypes import wintypes as w

sys.coinit_flags = 0  # UI Automation clients belong in the multithreaded apartment.
import comtypes.client
from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageGrab, ImageStat

comtypes.client.GetModule("UIAutomationCore.dll")
from comtypes.gen import UIAutomationClient as uia

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)
dwmapi = ctypes.WinDLL("dwmapi")
ntdll = ctypes.WinDLL("ntdll")

_EnumProc = ctypes.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)


def _declare(lib, result, *signatures):
    for name, *args in signatures:
        function = getattr(lib, name)
        function.restype, function.argtypes = result, args


_declare(user32, w.BOOL, ("SetProcessDpiAwarenessContext", w.LPVOID), ("IsWindowVisible", w.HWND), ("EnumWindows", _EnumProc, w.LPARAM),
         ("EnumChildWindows", w.HWND, _EnumProc, w.LPARAM),
         ("InitializeTouchInjection", w.UINT, w.DWORD), ("InjectTouchInput", w.UINT, w.LPVOID),
         ("PostMessageW", w.HWND, w.UINT, w.WPARAM, w.LPARAM), ("OpenClipboard", w.HWND), ("CloseClipboard",), ("EmptyClipboard",),
         ("SystemParametersInfoW", w.UINT, w.UINT, w.LPVOID, w.UINT), ("EnumDisplaySettingsW", w.LPCWSTR, w.DWORD, w.LPVOID),
         ("EnumDisplayDevicesW", w.LPCWSTR, w.DWORD, w.LPVOID, w.DWORD), ("IsWindow", w.HWND))
_declare(user32, w.HWND, ("GetForegroundWindow",), ("WindowFromPoint", w.POINT), ("GetAncestor", w.HWND, w.UINT), ("FindWindowW", w.LPCWSTR, w.LPCWSTR),
         ("CreateWindowExW", w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, w.INT, w.INT, w.INT, w.INT, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID))
_declare(user32, w.HANDLE, ("GetClipboardData", w.UINT), ("SetClipboardData", w.UINT, w.HANDLE), ("LoadImageW", w.HINSTANCE, w.LPCWSTR, w.UINT, w.INT, w.INT, w.UINT))
_declare(user32, w.UINT, ("GetDpiForWindow", w.HWND), ("SendInput", w.UINT, w.LPVOID, w.INT), ("EnumClipboardFormats", w.UINT),
         ("RegisterClipboardFormatW", w.LPCWSTR), ("MapVirtualKeyW", w.UINT, w.UINT))
_declare(user32, w.LONG, ("ChangeDisplaySettingsW", w.LPVOID, w.DWORD), ("ChangeDisplaySettingsExW", w.LPCWSTR, w.LPVOID, w.HWND, w.DWORD, w.LPVOID),
         ("QueryDisplayConfig", w.UINT, w.LPVOID, w.LPVOID, w.LPVOID, w.LPVOID, w.LPVOID),
         ("GetDisplayConfigBufferSizes", w.UINT, w.LPVOID, w.LPVOID), ("DisplayConfigGetDeviceInfo", w.LPVOID), ("DisplayConfigSetDeviceInfo", w.LPVOID),
         ("SetWindowLongW", w.HWND, w.INT, w.LONG))
_declare(user32, w.BOOL, ("SetWindowPos", w.HWND, w.HWND, w.INT, w.INT, w.INT, w.INT, w.UINT))
_declare(user32, w.INT, ("GetWindowTextW", w.HWND, w.LPWSTR, w.INT), ("GetClassNameW", w.HWND, w.LPWSTR, w.INT),
         ("GetClipboardFormatNameW", w.UINT, w.LPWSTR, w.INT), ("GetSystemMetrics", w.INT))
_declare(user32, w.DWORD, ("GetWindowThreadProcessId", w.HWND, w.LPDWORD), ("GetClipboardSequenceNumber",))
_declare(user32, ctypes.c_ssize_t, ("SendMessageW", w.HWND, w.UINT, ctypes.c_size_t, w.LPVOID),
         ("SendMessageTimeoutW", w.HWND, w.UINT, ctypes.c_size_t, w.LPCWSTR, w.UINT, w.UINT, w.LPVOID))
_declare(user32, w.SHORT, ("GetAsyncKeyState", w.INT))
_declare(kernel32, w.HANDLE, ("GlobalAlloc", w.UINT, ctypes.c_size_t))
_declare(kernel32, w.HANDLE, ("GetCurrentProcess",), ("OpenProcess", w.DWORD, w.BOOL, w.DWORD))
_declare(ntdll, ctypes.c_long, ("NtSuspendProcess", w.HANDLE), ("NtResumeProcess", w.HANDLE))
_declare(kernel32, w.LPVOID, ("GlobalLock", w.HANDLE))
_declare(kernel32, w.BOOL, ("GlobalUnlock", w.HANDLE), ("GetExitCodeProcess", w.HANDLE, w.LPDWORD), ("TerminateProcess", w.HANDLE, w.UINT))
_declare(kernel32, w.DWORD, ("WaitForSingleObject", w.HANDLE, w.DWORD))
_declare(kernel32, ctypes.c_size_t, ("GlobalSize", w.HANDLE))
_declare(advapi32, w.BOOL, ("OpenProcessToken", w.HANDLE, w.DWORD, w.LPVOID), ("ConvertStringSidToSidW", w.LPCWSTR, w.LPVOID),
         ("CreateRestrictedToken", w.HANDLE, w.DWORD, w.DWORD, w.LPVOID, w.DWORD, w.LPVOID, w.DWORD, w.LPVOID, w.LPVOID),
         ("SetTokenInformation", w.HANDLE, w.INT, w.LPVOID, w.DWORD),
         ("CreateProcessAsUserW", w.HANDLE, w.LPCWSTR, w.LPVOID, w.LPVOID, w.LPVOID, w.BOOL, w.DWORD, w.LPVOID, w.LPCWSTR, w.LPVOID, w.LPVOID))
_declare(dwmapi, ctypes.c_long, ("DwmGetWindowAttribute", w.HWND, w.DWORD, w.LPVOID, w.DWORD))

# Physical pixels everywhere, like the app.
user32.SetProcessDpiAwarenessContext(-4 & 0xFFFFFFFFFFFFFFFF)


def wait(what, condition, timeout=10, step=0.05):
    """The first true result of the condition."""
    deadline = time.monotonic() + timeout
    while True:
        result = condition()
        if result:
            return result
        if time.monotonic() > deadline:
            raise AssertionError(f"no {what} within {timeout} s")
        time.sleep(step)


# ---------------------------------------------------------------------- windows and screenshots

class Window:
    def __init__(self, handle):
        self.handle = handle

    def _text(self, function):
        text = ctypes.create_unicode_buffer(512)
        function(self.handle, text, 512)
        return text.value

    title = property(lambda self: self._text(user32.GetWindowTextW))
    kind = property(lambda self: self._text(user32.GetClassNameW))
    scale = property(lambda self: user32.GetDpiForWindow(self.handle) / 96)

    @property
    def process(self):
        process = w.DWORD()
        user32.GetWindowThreadProcessId(self.handle, ctypes.byref(process))
        return process.value

    @property
    def visible(self):
        cloaked = w.DWORD()
        dwmapi.DwmGetWindowAttribute(self.handle, 14, ctypes.byref(cloaked), 4)
        return bool(user32.IsWindowVisible(self.handle)) and not cloaked.value

    @property
    def rect(self):
        """The frame one sees: left, top, right, bottom."""
        r = w.RECT()
        dwmapi.DwmGetWindowAttribute(self.handle, 9, ctypes.byref(r), ctypes.sizeof(r))
        return r.left, r.top, r.right, r.bottom

    def __repr__(self):
        return f"<{self.kind} '{self.title}' {self.rect}>"


def windows(process=None):
    """Visible top-level windows, topmost first."""
    found = []

    def each(handle, _):
        window = Window(handle)
        if process in (None, window.process) and window.visible:
            left, top, right, bottom = window.rect
            if right - left > 1 and bottom - top > 1:
                found.append(window)
        return True

    user32.EnumWindows(_EnumProc(each), 0)
    return found


def window_at(x, y):
    return Window(user32.GetAncestor(user32.WindowFromPoint(w.POINT(x, y)), 2))


def in_front():
    return Window(user32.GetForegroundWindow())


def work_area():
    """The screen without the taskbar: left, top, right, bottom."""
    r = w.RECT()
    user32.SystemParametersInfoW(0x30, 0, ctypes.byref(r), 0)
    return r.left, r.top, r.right, r.bottom


def screen():
    """All of it: left, top, right, bottom."""
    return 0, 0, user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)


def picture(rect=None):
    return ImageGrab.grab(bbox=rect, include_layered_windows=True, all_screens=True)


def still_picture(rect=None, timeout=1.5):
    """The screen once its animations are over."""
    deadline = time.monotonic() + timeout
    last = picture(rect)
    while time.monotonic() < deadline:
        time.sleep(0.12)
        now = picture(rect)
        if now.tobytes() == last.tobytes():
            break
        last = now
    return last


# ---------------------------------------------------------------------- UI Automation

_client = comtypes.client.CreateObject(uia.CUIAutomation, interface=uia.IUIAutomation)
_TYPES = {getattr(uia, name): name[4:-13] for name in dir(uia) if name.startswith("UIA_") and name.endswith("ControlTypeId")}
_request = _client.CreateCacheRequest()
for _property in ("AutomationId", "Name", "ControlType", "ClassName", "BoundingRectangle", "IsEnabled", "IsOffscreen", "HasKeyboardFocus"):
    _request.AddProperty(getattr(uia, f"UIA_{_property}PropertyId"))
_request.TreeFilter = _client.RawViewCondition


class Element:
    """A control as it was when it was read."""

    def __init__(self, raw):
        self.raw = raw
        # The app joins the letters of Korean words with invisible characters, so that lines break between words.
        name = (raw.CachedName or "").replace("\u2060", "")
        self.id, self.name, self.kind = raw.CachedAutomationId or "", name, _TYPES.get(raw.CachedControlType, "?")
        r = raw.CachedBoundingRectangle
        self.rect = r.left, r.top, r.right, r.bottom
        self.enabled, self.offscreen, self.focused = bool(raw.CachedIsEnabled), bool(raw.CachedIsOffscreen), bool(raw.CachedHasKeyboardFocus)

    center = property(lambda self: ((self.rect[0] + self.rect[2]) // 2, (self.rect[1] + self.rect[3]) // 2))
    size = property(lambda self: (self.rect[2] - self.rect[0], self.rect[3] - self.rect[1]))

    def pattern(self, name):
        """A UI Automation pattern such as "Toggle", or None."""
        raw = self.raw.GetCurrentPattern(getattr(uia, f"UIA_{name}PatternId"))
        return raw.QueryInterface(getattr(uia, f"IUIAutomation{name}Pattern")) if raw else None

    def __repr__(self):
        flags = "".join(flag for flag, on in ((" off", not self.enabled), (" offscreen", self.offscreen), (" focus", self.focused)) if on)
        return f"{self.kind} [{self.id}] '{self.name}' {self.rect}{flags}"


def elements(window):
    """All controls of a window in the order of its tree."""
    for _ in range(4):
        try:
            root = _client.ElementFromHandleBuildCache(window.handle, _request)
            found = root.FindAllBuildCache(uia.TreeScope_Subtree, _client.CreateTrueCondition(), _request)
            return [Element(found.GetElement(i)) for i in range(found.Length)]
        except (comtypes.COMError, ValueError):
            if not window.visible:
                break  # it closed meanwhile
            time.sleep(0.05)  # something in it did
    return []


def inside(inner, outer, slack=0):
    return inner[0] >= outer[0] - slack and inner[1] >= outer[1] - slack and inner[2] <= outer[2] + slack and inner[3] <= outer[3] + slack


# ---------------------------------------------------------------------- the fonts of East Asia

# What Windows has for each of these languages: files in its folder of fonts with the place in each, regular and bold.
_FONTS = {"Microsoft YaHei UI": (("msyh.ttc", 1), ("msyhbd.ttc", 1)), "Microsoft JhengHei UI": (("msjh.ttc", 1), ("msjhbd.ttc", 1)),
          "Yu Gothic UI": (("YuGothM.ttc", 1), ("YuGothB.ttc", 1), ("YuGothB.ttc", 2)), "Malgun Gothic": (("malgun.ttf", 0), ("malgunbd.ttf", 0))}
# So many times as large as on the screen letters are drawn here, because there they lie between the pixels.
_FINE = 4


def _letters(picture):
    """How much of every pixel is covered by letters, cut to these. Most of the picture is what they stand on."""
    gray = picture.convert("L")
    ink = ImageChops.difference(gray, Image.new("L", gray.size, max(gray.getcolors(256))[1]))
    least = ink.getextrema()[1] // 4
    return ink.crop(ink.point(lambda value: 255 * (value > least)).getbbox())


def _drawn(text, file, index, size):
    font = ImageFont.truetype(file, size * _FINE, index=index)
    left, top, right, bottom = font.getbbox(text)
    image = Image.new("L", (right - left, bottom - top))
    ImageDraw.Draw(image).text((-left, -top), text, fill=255, font=font)
    return image.crop(image.getbbox())


def _likeness(letters, drawn):
    """How well the letters on the screen lie over those drawn here: 1 is the same."""
    if max(abs(there - here / _FINE) for there, here in zip(letters.size, drawn.size)) > 3:
        return 0
    size, best = tuple(side + 4 for side in letters.size), 0
    screen = Image.new("L", size)
    screen.paste(letters, (2, 2))

    def product(one, other):
        return ImageStat.Stat(ImageChops.multiply(one, other)).sum[0]
    for left in range(_FINE, 3 * _FINE + 1):
        for top in range(_FINE, 3 * _FINE + 1):
            moved = Image.new("L", tuple(side * _FINE for side in size))
            moved.paste(drawn, (left, top))
            moved = moved.resize(size, Image.BOX)
            best = max(best, product(screen, moved) / (product(screen, screen) * product(moved, moved)) ** 0.5)
    return best


def fonts_of(element):
    """How well each of these fonts fits a text that has nothing but characters of East Asia, by how well its letters lie over those on the screen: 1 is the same. Windows does not tell
    which one it has taken for characters that the font of the app lacks."""
    letters, likeness = _letters(picture(element.rect)), {}
    for name, files in _FONTS.items():
        for file, index in files:
            size = 50 * letters.width * _FINE / _drawn(element.name, file, index, 50).width
            likeness[name] = max(likeness.get(name, 0), *(_likeness(letters, _drawn(element.name, file, index, size + more)) for more in (-0.4, 0, 0.4)))
    return likeness


# ---------------------------------------------------------------------- mouse and keyboard

class _Mouse(ctypes.Structure):
    _fields_ = [("dx", w.LONG), ("dy", w.LONG), ("data", w.DWORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", ctypes.c_void_p)]


class _Key(ctypes.Structure):
    _fields_ = [("code", w.WORD), ("scan", w.WORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", ctypes.c_void_p)]


class _Union(ctypes.Union):
    _fields_ = [("mouse", _Mouse), ("key", _Key)]


class _Input(ctypes.Structure):
    _fields_ = [("type", w.DWORD), ("u", _Union)]


class _Pointer(ctypes.Structure):
    _fields_ = [("type", w.DWORD), ("id", w.UINT), ("frame", w.UINT), ("flags", w.UINT), ("device", w.HANDLE), ("window", w.HWND), ("at", w.POINT), ("others", w.POINT * 3),
                ("time", w.DWORD), ("history", w.UINT), ("data", w.INT), ("keys", w.DWORD), ("counter", ctypes.c_uint64), ("button", w.INT)]


class _Touch(ctypes.Structure):
    _fields_ = [("pointer", _Pointer), ("flags", w.UINT), ("mask", w.UINT), ("contact", w.RECT), ("raw", w.RECT), ("orientation", w.UINT), ("pressure", w.UINT)]


KEYS = {"ctrl": 0x11, "alt": 0x12, "shift": 0x10, "win": 0x5B, "enter": 0x0D, "esc": 0x1B, "tab": 0x09, "space": 0x20, "back": 0x08, "menu": 0x5D,
        "left": 0x25, "up": 0x26, "right": 0x27, "down": 0x28, "pageup": 0x21, "pagedown": 0x22, "end": 0x23, "home": 0x24, "delete": 0x2E,
        "insert": 0x2D, "plus": 0xBB, "minus": 0xBD, "comma": 0xBC, "hangul": 0x15, "f2": 0x71}
_EXTENDED = {0x5B, 0x5D, *range(0x21, 0x29), 0x2D, 0x2E}
_MODIFIERS = {"ctrl", "alt", "shift", "win"}


def _send(*events):
    if user32.SendInput(len(events), (_Input * len(events))(*events), ctypes.sizeof(_Input)) != len(events):
        raise AssertionError("Windows did not take the input")


def _press(code, up=False):
    if not up:
        _note(next((name for name in KEYS if KEYS[name] == code), chr(code)))
    _send(_Input(1, _Union(key=_Key(code, user32.MapVirtualKeyW(code, 0), (2 if up else 0) | (1 if code in _EXTENDED else 0), 0, None))))


def keys(*chords, pause=0.12, lead=0.03, meanwhile=contextlib.nullcontext()):
    """keys("ctrl+a", "delete"). Ctrl goes down a moment before the letter, as it does with people. "ctrl+v+v" holds it for both.
    meanwhile: from when Ctrl is down until everything is up again."""
    for chord in chords:
        names = chord.split("+")
        held = [KEYS[name] for name in names if name in _MODIFIERS]
        for code in held:
            _press(code)
        if held:
            time.sleep(lead)
        with meanwhile:
            for i, name in enumerate(name for name in names if name not in _MODIFIERS):
                if i:
                    time.sleep(pause)
                code = KEYS.get(name) or ord(name.upper())
                _press(code)
                time.sleep(0.03)
                _press(code, up=True)
            for code in reversed(held):
                _press(code, up=True)
        time.sleep(pause)


def type_text(text):
    for unit in memoryview(text.encode("utf-16-le")).cast("H"):
        _send(_Input(1, _Union(key=_Key(0, unit, 4, 0, None))), _Input(1, _Union(key=_Key(0, unit, 6, 0, None))))
        time.sleep(0.01)


@contextlib.contextmanager
def holding(*names):
    """These modifier keys stay down meanwhile. Nobody lets go of all of them at once."""
    for name in names:
        _press(KEYS[name])
    time.sleep(0.03)
    try:
        yield
    finally:
        for name in names:
            _press(KEYS[name], up=True)
            time.sleep(0.03)


def keep_down(name, times=12):
    """A key that stays down for a while, and comes again and again."""
    code = KEYS.get(name) or ord(name.upper())
    for _ in range(times):
        _press(code)
        time.sleep(0.03)
    _press(code, up=True)
    time.sleep(0.12)


def move(x, y):
    """Two steps like those of a real mouse, the second one to this point. SetCursorPos, or a step that is taken back at once, does not tell a
    window that the pointer is over it."""
    for near in (x - 1 if x else 1, x):
        across, down = (at * 65536 // user32.GetSystemMetrics(side) + 1 for side, at in enumerate((near, y)))
        _send(_Input(0, _Union(mouse=_Mouse(across, down, 0, 0x8001, 0, None))))
        time.sleep(0.015)


def click(x, y, button="left", holding="", slip=(0, 0)):
    """slip: how far the pointer moves before the button comes up again."""
    held = [KEYS[key] for key in holding.split("+") if key]
    down, up = {"left": (2, 4), "right": (8, 16)}[button]
    move(x, y)
    time.sleep(0.08)
    for code in held:
        _press(code)
    _note("click")
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, down, 0, None))))
    time.sleep(0.09)  # as long as a finger takes
    if any(slip):
        move(x + slip[0], y + slip[1])
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, up, 0, None))))
    time.sleep(0.05)
    for code in reversed(held):
        _press(code, up=True)


def drag(start, end, before_drop=lambda: None, by=()):
    """Presses the left button, moves in small steps like a hand, also by other points, and lets go."""
    move(*start)
    time.sleep(0.2)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, 2, 0, None))))
    try:
        for start, end in zip((start, *by), (*by, end)):
            for step in range(1, 26):
                time.sleep(0.02)
                move(*(a + (b - a) * step // 25 for a, b in zip(start, end)))
        time.sleep(0.2)
        before_drop()
    finally:
        _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, 4, 0, None))))
    time.sleep(0.3)


def tap(x, y):
    """A finger touches the screen for a moment. False: this Windows takes no such input."""
    finger = _Touch(_Pointer(type=2, at=(x, y)), mask=1, contact=(x - 3, y - 3, x + 3, y + 3))  # PT_TOUCH, TOUCH_MASK_CONTACTAREA
    user32.InitializeTouchInjection(1, 3)  # one finger, and no picture of it: TOUCH_FEEDBACK_NONE
    for flags in (0x10006, 0x20006, 0x20006, 0x20006, 0x40000):  # it comes down, is still there, and is gone
        finger.pointer.flags = flags
        if not user32.InjectTouchInput(1, ctypes.byref(finger)):
            return False
        time.sleep(0.02)
    return True


def let_go():
    """No key and no button is down any more, whatever came in between."""
    for code in (0x10, 0x11, 0x12, 0x5B):
        if user32.GetAsyncKeyState(code) < 0:
            _press(code, up=True)
    for code, up in ((1, 4), (2, 16)):
        if user32.GetAsyncKeyState(code) < 0:
            _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, up, 0, None))))


def scroll(x, y, notches):
    move(x, y)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, (notches * 120) & 0xFFFFFFFF, 0x0800, 0, None))))
    time.sleep(0.3)


# ---------------------------------------------------------------------- clipboard

# How password managers mark what other programs should leave alone.
PRIVATE = "ExcludeClipboardContentFromMonitorProcessing"


class Clipboard:
    """The clipboard as another program sees it. What it writes belongs to a window of its own, as a real copy does."""

    def __init__(self):
        created = threading.Event()
        threading.Thread(target=self._window, args=(created,), daemon=True).start()
        created.wait(10)
        self._html = user32.RegisterClipboardFormatW("HTML Format")
        self._private = user32.RegisterClipboardFormatW(PRIVATE)

    def _window(self, created):
        self._owner = user32.CreateWindowExW(0, "STATIC", "Copied here", 0, 0, 0, 0, 0, None, None, None, None)
        created.set()
        message = w.MSG()
        while user32.GetMessageW(ctypes.byref(message), None, 0, 0) > 0:
            user32.DispatchMessageW(ctypes.byref(message))

    def _open(self):
        wait("access to the clipboard", lambda: user32.OpenClipboard(self._owner), timeout=5, step=0.02)

    def text(self):
        self._open()
        try:
            handle = user32.GetClipboardData(13)
            if not handle:
                return None
            text = ctypes.wstring_at(kernel32.GlobalLock(handle))
            kernel32.GlobalUnlock(handle)
            return text
        finally:
            user32.CloseClipboard()

    def formats(self):
        """Names of the registered formats (HTML Format …) and numbers of the standard ones."""
        self._open()
        try:
            found, code = set(), user32.EnumClipboardFormats(0)
            while code:
                name = ctypes.create_unicode_buffer(256)
                found.add(name.value if user32.GetClipboardFormatNameW(code, name, 256) else code)
                code = user32.EnumClipboardFormats(code)
            return found
        finally:
            user32.CloseClipboard()

    def copy(self, text, html=None, private=False):
        self._open()
        try:
            user32.EmptyClipboard()
            self._put(13, (text + "\0").encode("utf-16-le"))
            if html is not None:
                self._put(self._html, _cf_html(html))
            if private:
                self._put(self._private, bytes(4))
        finally:
            user32.CloseClipboard()

    def clear(self):
        self._open()
        try:
            user32.EmptyClipboard()
        finally:
            user32.CloseClipboard()

    def copy_files(self, *paths):
        """Like Copy in File Explorer."""
        self._open()
        try:
            user32.EmptyClipboard()
            names = "".join(f"{path}\0" for path in paths) + "\0"
            self._put(15, struct.pack("<Iiiii", 20, 0, 0, 0, 1) + names.encode("utf-16-le"))
        finally:
            user32.CloseClipboard()

    @staticmethod
    def _put(code, data):
        handle = kernel32.GlobalAlloc(2, len(data))
        ctypes.memmove(kernel32.GlobalLock(handle), data, len(data))
        kernel32.GlobalUnlock(handle)
        if not user32.SetClipboardData(code, handle):
            raise ctypes.WinError(ctypes.get_last_error())


def _cf_html(html):
    head = "Version:0.9\r\nStartHTML:{:010}\r\nEndHTML:{:010}\r\nStartFragment:{:010}\r\nEndFragment:{:010}\r\n"
    before, after = "<html><body><!--StartFragment-->", "<!--EndFragment--></body></html>"
    start = len(head.format(0, 0, 0, 0))
    fragment = start + len(before)
    end = fragment + len(html.encode())
    return (head.format(start, end + len(after), fragment, end) + before + html + after + "\0").encode()


class ClipboardReader:
    """A program that reads the clipboard every time it changes, as clipboard managers do."""

    def __enter__(self):
        self._over = threading.Event()
        self._thread = threading.Thread(target=self._read, args=(Clipboard(),), daemon=True)
        self._thread.start()
        return self

    def __exit__(self, *_):
        self._over.set()
        self._thread.join()

    def _read(self, clipboard):
        known = user32.GetClipboardSequenceNumber()
        while not self._over.wait(0.03):
            if user32.GetClipboardSequenceNumber() != known:
                clipboard.text()
                known = user32.GetClipboardSequenceNumber()


class Timeline:
    """When keys and buttons went down and when the clipboard changed, in milliseconds. An app that takes what is promised does not show."""
    now = None

    def __enter__(self):
        self._events, self._over = [], False
        Timeline.now = self
        self._thread = threading.Thread(target=self._watch, daemon=True)
        self._thread.start()
        return self

    def __exit__(self, *_):
        self._over, Timeline.now = True, None
        self._thread.join()

    def _watch(self):
        known = user32.GetClipboardSequenceNumber()
        while not self._over:
            number = user32.GetClipboardSequenceNumber()
            if number != known:
                self.note(f"+{number - known}")
                known = number
            time.sleep(0.001)

    def note(self, what):
        self._events.append((time.perf_counter(), what))

    def __str__(self):
        start = self._events[0][0] if self._events else 0
        return " ".join(f"{what}@{(at - start) * 1000:.0f}" for at, what in self._events)


def _note(what):
    if Timeline.now:
        Timeline.now.note(what)


# ---------------------------------------------------------------------- a program with fewer rights

class _Label(ctypes.Structure):
    _fields_ = [("sid", w.LPVOID), ("attributes", w.DWORD)]


class UserProcess:
    """A program with the rights of a normal user, used like one of subprocess.Popen. This script has those of an administrator, and so has
    everything else that it starts."""

    def __init__(self, command, env):
        token, limited, level, created = w.HANDLE(), w.HANDLE(), w.LPVOID(), (ctypes.c_uint64 * 3)()
        startup = (w.DWORD * 26)(104)  # a STARTUPINFOW with nothing but its size
        variables = "".join(f"{name}={value}\0" for name, value in env.items()) + "\0"
        if not (advapi32.OpenProcessToken(kernel32.GetCurrentProcess(), 0x8B, ctypes.byref(token))  # to query, copy, change and assign it
                and advapi32.CreateRestrictedToken(token, 0, 0, None, 0, None, 0, None, ctypes.byref(limited))
                # The medium integrity level, that of everything started from the taskbar. TokenIntegrityLevel is 25.
                and advapi32.ConvertStringSidToSidW("S-1-16-8192", ctypes.byref(level))
                and advapi32.SetTokenInformation(limited, 25, ctypes.byref(_Label(level, 0x20)), ctypes.sizeof(_Label) + 12)
                and advapi32.CreateProcessAsUserW(limited, None, ctypes.create_unicode_buffer(subprocess.list2cmdline(command)), None, None, False,
                                                  0x08000400,  # CREATE_NO_WINDOW, CREATE_UNICODE_ENVIRONMENT
                                                  ctypes.create_string_buffer(variables.encode("utf-16-le")), None, startup, created)):
            raise ctypes.WinError(ctypes.get_last_error())
        self._handle, self.pid = created[0], created[2] & 0xFFFFFFFF

    def poll(self):
        code = w.DWORD()
        kernel32.GetExitCodeProcess(self._handle, ctypes.byref(code))
        return None if code.value == 259 else code.value  # STILL_ACTIVE

    def wait(self, timeout):
        if kernel32.WaitForSingleObject(self._handle, int(timeout * 1000)):
            raise subprocess.TimeoutExpired("this program", timeout)
        return self.poll()

    def kill(self):
        kernel32.TerminateProcess(self._handle, 1)


class RunningProcess(UserProcess):
    """A program that another one has started, used in the same way."""

    def __init__(self, pid):
        # To end it, to wait for its end, and to ask how it has ended.
        self._handle, self.pid = kernel32.OpenProcess(0x101001, False, pid), pid


class Standstill:
    """A program that stands still for as long as this lasts, as any of them does now and then on a busy PC."""

    def __init__(self, pid):
        self._process = kernel32.OpenProcess(0x0800, False, pid)  # PROCESS_SUSPEND_RESUME

    def __enter__(self):
        ntdll.NtSuspendProcess(self._process)

    def __exit__(self, *_):
        ntdll.NtResumeProcess(self._process)


class Slowly:
    """A program that only gets a twentieth of its time for a while, so that one can look at what it does."""

    def __init__(self, pid):
        self._still, self._over = Standstill(pid), threading.Event()

    def __enter__(self):
        self._thread = threading.Thread(target=self._hold, daemon=True)
        self._thread.start()
        return self

    def __exit__(self, *_):
        self._over.set()
        self._thread.join()

    def _hold(self):
        while not self._over.is_set():
            with self._still:
                self._over.wait(0.1)
            time.sleep(0.005)


# ---------------------------------------------------------------------- programs to paste into

class Program:
    """A program that a step works in, in front. It ends when the step is through with it."""
    # Has a look around when a step fails, while the program is still there.
    witness = staticmethod(lambda: None)

    def __exit__(self, error, *_):
        if error:
            try:
                print(f"  in {type(self).__name__}:", repr(self.content()), flush=True)
            except Exception as e:
                print(f"  nothing to read in {type(self).__name__}: {e!r}", flush=True)
            Program.witness()
        self.end()

    in_front = property(lambda self: in_front().handle == self.window.handle)


class Notepad(Program):
    """Windows Notepad, empty and in front."""

    def __enter__(self):
        subprocess.Popen(["notepad.exe"])
        self.window = wait("Notepad", lambda: next((x for x in windows() if x.kind == "Notepad"), None), 20)
        time.sleep(1.5)
        self.focus()
        # It can open what was in it the last time.
        keys("ctrl+a", "delete")
        return self

    def end(self):
        subprocess.run(["taskkill", "/f", "/im", "notepad.exe"], capture_output=True)
        time.sleep(0.5)

    def focus(self):
        left, top, right, bottom = self.window.rect
        click(left + (right - left) // 4, (top + bottom) // 2)
        wait("Notepad in front", lambda: self.in_front)

    def paste_from_menu(self):
        """A right click, and a click on Paste. Returns where these were."""
        left, top, right, bottom = self.window.rect
        place = left + (right - left) // 4, (top + bottom) // 2
        click(*place, "right")
        paste = wait("Paste in the menu", lambda: next((e for x in windows(self.window.process) for e in elements(x) if e.kind == "MenuItem" and e.name.startswith("Paste")), None))
        time.sleep(0.7)
        click(*paste.center)
        time.sleep(0.5)
        return place, paste.center

    def text(self):
        """What is written in it, with \\n between the lines."""
        fields = []

        def each(handle, _):
            # The first one in newer versions.
            if Window(handle).kind in ("RichEditD2DPT", "Edit"):
                fields.append(handle)
            return True

        user32.EnumChildWindows(self.window.handle, _EnumProc(each), 0)
        length = user32.SendMessageW(fields[0], 14, 0, None)  # WM_GETTEXTLENGTH
        text = ctypes.create_unicode_buffer(length + 1)
        user32.SendMessageW(fields[0], 13, length + 1, text)  # WM_GETTEXT
        return text.value.replace("\r\n", "\n").replace("\r", "\n")

    content = text


class Paper(Program):
    """A program that is nothing but a text field, as large as the screen. It takes text that is dragged into it, which not every Notepad does. Over it is a button,
    which takes nothing."""

    PROGRAM = """import ctypes
from ctypes import wintypes as w
user32 = ctypes.WinDLL("user32")
user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
user32.CreateWindowExW.restype = w.HWND
user32.CreateWindowExW.argtypes = [w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, w.INT, w.INT, w.INT, w.INT, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID]
ctypes.OleDLL("ole32").OleInitialize(None)
ctypes.WinDLL("msftedit")
area = w.RECT()
user32.SystemParametersInfoW(0x30, 0, ctypes.byref(area), 0)
user32.CreateWindowExW(0, "RICHEDIT50W", None, 0x10CF0004, area.left, area.top, area.right - area.left, area.bottom - area.top, None, None, None, None)
user32.CreateWindowExW(0x08000008, "BUTTON", "Nothing can be dropped here", 0x90000000, area.right - 320, area.top + 60, 260, 60, None, None, None, None)
message = w.MSG()
while user32.GetMessageW(ctypes.byref(message), None, 0, 0) > 0:
    user32.TranslateMessage(ctypes.byref(message))
    user32.DispatchMessageW(ctypes.byref(message))"""

    def __enter__(self):
        self._process = subprocess.Popen([sys.executable, "-c", self.PROGRAM])
        self.window = wait("Paper", lambda: next((x for x in windows() if x.kind == "RICHEDIT50W"), None), 20)
        time.sleep(0.5)
        left, top, right, bottom = self.window.rect
        click((left + right) // 2, top + (bottom - top) // 4)
        wait("Paper in front", lambda: self.in_front)
        return self

    def end(self):
        self._process.kill()
        self._process.wait(10)

    def fill_screen(self):
        """Takes all of the screen, as a video does. Windows puts the taskbar behind it."""
        user32.SetWindowLongW(self.window.handle, -16, 0x90000004 - (1 << 32))  # GWL_STYLE: a popup of several lines, without a frame
        user32.SetWindowPos(self.window.handle, None, *screen(), 0x0020)  # SWP_FRAMECHANGED
        wait("Paper on all of the screen", lambda: self.window.rect == screen())

    def put_button(self, x, y):
        """The middle of the button comes here, over everything else."""
        button = next(x for x in windows(self.window.process) if x.kind == "Button")
        user32.SetWindowPos(button.handle, -1, x - 130, y - 30, 0, 0, 0x0011)  # HWND_TOPMOST; SWP_NOSIZE | SWP_NOACTIVATE

    def text(self):
        length = user32.SendMessageW(self.window.handle, 14, 0, None)  # WM_GETTEXTLENGTH
        text = ctypes.create_unicode_buffer(length + 1)
        user32.SendMessageW(self.window.handle, 13, length + 1, text)  # WM_GETTEXT
        return text.value.replace("\r\n", "\n").replace("\r", "\n")

    content = text


class Form(Program):
    """A page in Edge with three fields and one for longer texts, which tells what is in them. One has the focus, also after a click anywhere.
    reads: it looks at what is pasted itself, before the browser puts it into the field, as many pages do. busy: it takes its time, before that and with it."""

    PAGE = """<!doctype html><meta charset=utf-8><title>Nearclip form</title>
<style>body{font:22px sans-serif;margin:40px} input,textarea{display:block;width:80%;margin:12px 0 28px;padding:8px;font-size:22px}</style>
Name <input id=a> Phone <input id=b> Address <input id=c> Notes <textarea id=d rows=3></textarea>
<script>
let count = 0;
const pasted = [], tell = () => fetch("/", {method: "POST", body: JSON.stringify({count: ++count, fields: [a, b, c, d].map(field => field.value), pasted})});
onmousedown = e => { e.preventDefault(); FIRST.focus(); };
oninput = tell;
if (READS) addEventListener("paste", e => { pasted.push(e.clipboardData.getData("text/plain")); tell(); });
const work = ms => { for (const end = Date.now() + ms; Date.now() < end;); };
if (BUSY) {
  addEventListener("keydown", e => { if (e.ctrlKey && e.key == "v") work(200); });
  addEventListener("paste", () => work(700));
}
FIRST.focus();
tell();
</script>"""

    def __init__(self, first="a", reads=False, settled=True, busy=False):
        self.first, self.reads, self.settled, self.busy = first, reads, settled, busy

    def __enter__(self):
        self.state = None
        form = self

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                self.send_response(200)
                self.send_header("content-type", "text/html")
                self.end_headers()
                self.wfile.write(form.PAGE.replace("FIRST", form.first).replace("READS", str(form.reads).lower()).replace("BUSY", str(form.busy).lower()).encode())

            def do_POST(self):
                state = json.loads(self.rfile.read(int(self.headers["content-length"])))
                # Two of them can overtake each other.
                if form.state is None or state["count"] > form.state["count"]:
                    form.state = state
                self.send_response(204)
                self.end_headers()

        self._server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=self._server.serve_forever, daemon=True).start()
        edge = os.path.expandvars(r"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe")
        subprocess.Popen([edge, "--no-first-run", "--new-window", f"http://127.0.0.1:{self._server.server_port}/"])
        wait("page in Edge", lambda: self.state, 60)
        self.window = wait("window of Edge", lambda: next((x for x in windows() if "Nearclip form" in x.title), None))
        time.sleep(3 if self.settled else 0.2)
        left, top, right, bottom = self.window.rect
        click((left + right) // 2, top + (bottom - top) * 2 // 3)
        wait("Edge in front", lambda: self.in_front)
        return self

    def end(self):
        subprocess.run(["taskkill", "/f", "/im", "msedge.exe"], capture_output=True)
        self._server.shutdown()
        time.sleep(0.5)

    fields = property(lambda self: self.state["fields"])
    pasted = property(lambda self: self.state["pasted"])

    def content(self):
        return self.state


# ---------------------------------------------------------------------- display settings

class Backdrop:
    """A picture behind all windows. It covers the desktop with its icons and what Windows writes there, and never comes to the front. The place of the taskbar stays free: over a window
    that is as large as the screen Windows does not show it."""

    def __init__(self, picture):
        self._picture = picture

    def __enter__(self):
        shown = threading.Event()
        threading.Thread(target=self._stand, args=(shown,), daemon=True).start()
        assert shown.wait(10), "no window for a picture"
        self.show(self._picture)
        return self

    def __exit__(self, *_):
        user32.PostMessageW(self._window, 0x10, 0, 0)
        wait("end of the picture", lambda: not user32.IsWindow(self._window))

    def show(self, picture):
        """Another one in its place, which has to be as large as the screen."""
        path = os.path.join(tempfile.mkdtemp(prefix="nearclip-picture-"), "picture.bmp")
        picture.convert("RGB").crop(work_area()).save(path)
        user32.SendMessageW(self._window, 0x172, 0, user32.LoadImageW(None, path, 0, 0, 0, 0x10))  # STM_SETIMAGE, LR_LOADFROMFILE
        time.sleep(0.5)

    def _stand(self, shown):
        left, top, right, bottom = work_area()
        place = left, top, right - left, bottom - top
        # A label that shows a picture: WS_EX_NOACTIVATE and WS_EX_TOOLWINDOW, WS_POPUP, WS_VISIBLE and SS_BITMAP. SetWindowPos puts it at the very bottom.
        self._window = user32.CreateWindowExW(0x08000080, "STATIC", None, 0x9000000E, *place, None, None, None, None)
        user32.SetWindowPos(self._window, 1, *place, 0x10)
        shown.set()
        message = w.MSG()
        while user32.IsWindow(self._window) and user32.GetMessageW(ctypes.byref(message), None, 0, 0) > 0:
            user32.DispatchMessageW(ctypes.byref(message))


def set_personal(**values):
    """Settings > Personalization > Colors, by the names in the registry: EnableTransparency, AppsUseLightTheme, SystemUsesLightTheme. Returns what they were."""
    former = {}
    with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", access=winreg.KEY_READ | winreg.KEY_WRITE) as key:
        for name, value in values.items():
            try:
                former[name] = winreg.QueryValueEx(key, name)[0]
            except FileNotFoundError:
                former[name] = 1
            winreg.SetValueEx(key, name, 0, winreg.REG_DWORD, value)
    # As the settings do, so that programs that run already hear of it.
    user32.SendMessageTimeoutW(0xFFFF, 0x1A, 0, "ImmersiveColorSet", 2, 1000, None)
    time.sleep(1)
    return former


def force_effects(on):
    """Acrylic also without a graphics card (ForceEffectMode, which Microsoft does not document). The window manager looks at that when it starts, and Windows starts it again by itself."""
    with winreg.CreateKeyEx(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Microsoft\Windows\Dwm", access=winreg.KEY_SET_VALUE) as key:
        if on:
            winreg.SetValueEx(key, "ForceEffectMode", 0, winreg.REG_DWORD, 2)
        else:
            winreg.DeleteValue(key, "ForceEffectMode")
    done = subprocess.run(["taskkill", "/f", "/im", "dwm.exe"], capture_output=True, text=True)
    print("  window manager:", (done.stdout + done.stderr).strip(), flush=True)
    time.sleep(8)


def prepare():
    """Other programs out of the way, and new windows may come to the front."""
    user32.SystemParametersInfoW(0x2001, 0, None, 0)  # SPI_SETFOREGROUNDLOCKTIMEOUT
    comtypes.client.CreateObject("Shell.Application", dynamic=True).MinimizeAll()
    time.sleep(1)


class _Display(ctypes.Structure):
    _fields_ = [("size", w.DWORD), ("name", w.WCHAR * 32), ("adapter", w.WCHAR * 128), ("flags", w.DWORD), ("id", w.WCHAR * 128), ("key", w.WCHAR * 128)]


def displays():
    """The names of the displays with a part of the desktop, the main one first."""
    found, display, i = [], _Display(ctypes.sizeof(_Display)), 0
    while user32.EnumDisplayDevicesW(None, i, ctypes.byref(display), 0):
        if display.flags & 1:
            found.insert(0 if display.flags & 4 else len(found), display.name)
        i += 1
    return found


def modes(display=None):
    """The resolutions that this display offers, or the main one."""
    found, mode, i = set(), _DevMode(), 0
    mode.dmSize = ctypes.sizeof(mode)
    while user32.EnumDisplaySettingsW(display, i, ctypes.byref(mode)):
        found.add((mode.dmPelsWidth, mode.dmPelsHeight))
        i += 1
    return sorted(found)


class _DevMode(ctypes.Structure):
    _fields_ = [("dmDeviceName", w.WCHAR * 32), ("dmSpecVersion", w.WORD), ("dmDriverVersion", w.WORD), ("dmSize", w.WORD), ("dmDriverExtra", w.WORD),
                ("dmFields", w.DWORD), ("dmPosition", w.LONG * 2), ("dmDisplayOrientation", w.DWORD), ("dmDisplayFixedOutput", w.DWORD),
                ("dmColor", w.SHORT * 5), ("dmFormName", w.WCHAR * 32), ("dmLogPixels", w.WORD), ("dmBitsPerPel", w.DWORD),
                ("dmPelsWidth", w.DWORD), ("dmPelsHeight", w.DWORD), ("dmDisplayFlags", w.DWORD), ("dmDisplayFrequency", w.DWORD), ("rest", w.DWORD * 8)]


def set_resolution(width, height):
    mode = _DevMode()
    mode.dmSize = ctypes.sizeof(mode)
    mode.dmPelsWidth, mode.dmPelsHeight, mode.dmFields = width, height, 0x80000 | 0x100000
    result = user32.ChangeDisplaySettingsW(ctypes.byref(mode), 0)
    time.sleep(2)
    return result == 0


def places():
    """Where every display is and how large, by its name: left, top, width and height. The main one comes first."""
    found, mode = {}, _DevMode()
    mode.dmSize = ctypes.sizeof(mode)
    for name in displays():
        user32.EnumDisplaySettingsW(name, 0xFFFFFFFF, ctypes.byref(mode))  # ENUM_CURRENT_SETTINGS
        found[name] = *mode.dmPosition, mode.dmPelsWidth, mode.dmPelsHeight
    return found


def arrange(places):
    """Gives all displays these places in one go. The one at 0, 0 becomes the main one."""
    mode = _DevMode()
    mode.dmSize, mode.dmFields = ctypes.sizeof(mode), 0x20 | 0x80000 | 0x100000
    for name, (left, top, width, height) in places.items():
        mode.dmPosition[0], mode.dmPosition[1], mode.dmPelsWidth, mode.dmPelsHeight = left, top, width, height
        # CDS_UPDATEREGISTRY and CDS_NORESET, so that nothing changes before the last call, and CDS_SET_PRIMARY.
        user32.ChangeDisplaySettingsExW(name, ctypes.byref(mode), None, 0x10000001 | (0x10 if (left, top) == (0, 0) else 0), None)
    user32.ChangeDisplaySettingsExW(None, None, None, 0, None)
    time.sleep(3)


_SCALES = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500]


class _DeviceInfo(ctypes.Structure):
    _fields_ = [("type", w.INT), ("size", w.UINT), ("adapter", w.DWORD * 2), ("source", w.UINT), ("values", w.INT * 3)]


def _main_display(kind, size):
    paths, infos, main = w.UINT(), w.UINT(), displays()[0]
    user32.GetDisplayConfigBufferSizes(2, ctypes.byref(paths), ctypes.byref(infos))
    path, about = ctypes.create_string_buffer(72 * paths.value), ctypes.create_string_buffer(64 * infos.value)
    user32.QueryDisplayConfig(2, ctypes.byref(paths), path, ctypes.byref(infos), about, None)
    for i in range(paths.value):
        source = path.raw[72 * i:][:12]
        name = ctypes.create_string_buffer(struct.pack("<II12s64x", 1, 84, source))  # DISPLAYCONFIG_SOURCE_DEVICE_NAME
        user32.DisplayConfigGetDeviceInfo(name)
        if name.raw[20:84].decode("utf-16-le").split("\0")[0] == main:
            break
    info = _DeviceInfo(type=kind, size=size)
    ctypes.memmove(info.adapter, source, 8)
    info.source = int.from_bytes(source[8:], "little")
    return info


def scales():
    """The display scaling now and the choices for this screen, in percent (what Settings > Display offers)."""
    info = _main_display(-3, 32)
    if user32.DisplayConfigGetDeviceInfo(ctypes.byref(info)):
        return 100, [100]
    lowest, current, highest = info.values
    return _SCALES[current - lowest], _SCALES[: highest - lowest + 1]


def set_scale(percent):
    lowest = _main_display(-3, 32)
    user32.DisplayConfigGetDeviceInfo(ctypes.byref(lowest))
    info = _main_display(-4, 24)
    info.values[0] = _SCALES.index(percent) + lowest.values[0]
    result = user32.DisplayConfigSetDeviceInfo(ctypes.byref(info))
    time.sleep(2)
    return result == 0


def set_text_size(percent):
    """Settings > Accessibility > Text size. Programs that start afterwards use it."""
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Accessibility") as key:
        winreg.SetValueEx(key, "TextScaleFactor", 0, winreg.REG_DWORD, percent)


class _HighContrast(ctypes.Structure):
    _fields_ = [("size", w.UINT), ("flags", w.DWORD), ("scheme", w.LPWSTR)]


def set_high_contrast(on):
    """Settings > Accessibility > Contrast themes."""
    now = _HighContrast(ctypes.sizeof(_HighContrast))
    user32.SystemParametersInfoW(0x42, now.size, ctypes.byref(now), 0)
    now.flags = now.flags | 1 if on else now.flags & ~1
    user32.SystemParametersInfoW(0x43, now.size, ctypes.byref(now), 2)
    time.sleep(4)


# ---------------------------------------------------------------------- typing Korean

class KoreanInput:
    """The Korean input method of Windows beside the English keyboard, for as long as it is needed."""

    def __enter__(self):
        self._languages("en-US,ko-KR")
        return self

    def __exit__(self, *_):
        self._languages("en-US")

    @staticmethod
    def _languages(languages):
        """Settings > Time & language > Language."""
        done = subprocess.run(["powershell", "-NoProfile", "-Command", f"Set-WinUserLanguageList {languages} -Force"], capture_output=True, text=True)
        print("  languages", languages, done.stderr.strip()[:300], flush=True)
        time.sleep(3)

    def write(self, read):
        """Switches it on in the empty field with the cursor, whose text read tells. False: it is not installed here."""
        # It starts with Latin letters. The input method of the last window goes on in the next one, but not always how it writes.
        for switch in (None, "hangul", "win+space", "hangul"):
            if switch:
                keys(switch, pause=0.7)
            keys("r", "k", pause=0.1)
            time.sleep(0.3)
            text = read()
            print(f"  r and k after {switch}: {text!r}", flush=True)
            keys("ctrl+a", "delete")
            if text == "가":
                return True
        return False
