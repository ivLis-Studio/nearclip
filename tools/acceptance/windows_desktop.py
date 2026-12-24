"""The Windows desktop for windows_ci.py: windows and screenshots, UI Automation, real mouse and keyboard input, the clipboard,
and the display settings a test changes. Needs comtypes and Pillow."""
import ctypes, sys, threading, time, winreg
from ctypes import wintypes as w

sys.coinit_flags = 0  # UI Automation clients belong in the multithreaded apartment.
import comtypes.client
from PIL import ImageGrab

comtypes.client.GetModule("UIAutomationCore.dll")
from comtypes.gen import UIAutomationClient as uia

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
dwmapi = ctypes.WinDLL("dwmapi")

_EnumProc = ctypes.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)


def _declare(lib, result, *signatures):
    for name, *args in signatures:
        function = getattr(lib, name)
        function.restype, function.argtypes = result, args


_declare(user32, w.BOOL, ("SetProcessDpiAwarenessContext", w.LPVOID), ("IsWindowVisible", w.HWND), ("EnumWindows", _EnumProc, w.LPARAM),
         ("SetCursorPos", w.INT, w.INT), ("PostMessageW", w.HWND, w.UINT, w.WPARAM, w.LPARAM), ("OpenClipboard", w.HWND), ("CloseClipboard",), ("EmptyClipboard",),
         ("SystemParametersInfoW", w.UINT, w.UINT, w.LPVOID, w.UINT), ("EnumDisplaySettingsW", w.LPCWSTR, w.DWORD, w.LPVOID))
_declare(user32, w.HWND, ("GetForegroundWindow",), ("WindowFromPoint", w.POINT), ("GetAncestor", w.HWND, w.UINT), ("FindWindowW", w.LPCWSTR, w.LPCWSTR),
         ("CreateWindowExW", w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, w.INT, w.INT, w.INT, w.INT, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID))
_declare(user32, w.HANDLE, ("GetClipboardData", w.UINT), ("SetClipboardData", w.UINT, w.HANDLE))
_declare(user32, w.UINT, ("GetDpiForWindow", w.HWND), ("SendInput", w.UINT, w.LPVOID, w.INT), ("EnumClipboardFormats", w.UINT),
         ("RegisterClipboardFormatW", w.LPCWSTR), ("MapVirtualKeyW", w.UINT, w.UINT))
_declare(user32, w.LONG, ("ChangeDisplaySettingsW", w.LPVOID, w.DWORD), ("QueryDisplayConfig", w.UINT, w.LPVOID, w.LPVOID, w.LPVOID, w.LPVOID, w.LPVOID),
         ("GetDisplayConfigBufferSizes", w.UINT, w.LPVOID, w.LPVOID), ("DisplayConfigGetDeviceInfo", w.LPVOID), ("DisplayConfigSetDeviceInfo", w.LPVOID))
_declare(user32, w.INT, ("GetWindowTextW", w.HWND, w.LPWSTR, w.INT), ("GetClassNameW", w.HWND, w.LPWSTR, w.INT),
         ("GetClipboardFormatNameW", w.UINT, w.LPWSTR, w.INT))
_declare(user32, w.DWORD, ("GetWindowThreadProcessId", w.HWND, w.LPDWORD), ("GetClipboardSequenceNumber",))
_declare(kernel32, w.HANDLE, ("GlobalAlloc", w.UINT, ctypes.c_size_t))
_declare(kernel32, w.LPVOID, ("GlobalLock", w.HANDLE))
_declare(kernel32, w.BOOL, ("GlobalUnlock", w.HANDLE))
_declare(kernel32, ctypes.c_size_t, ("GlobalSize", w.HANDLE))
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
    try:
        root = _client.ElementFromHandleBuildCache(window.handle, _request)
        found = root.FindAllBuildCache(uia.TreeScope_Subtree, _client.CreateTrueCondition(), _request)
        return [Element(found.GetElement(i)) for i in range(found.Length)]
    except (comtypes.COMError, ValueError):
        return []  # it closed meanwhile


def inside(inner, outer, slack=0):
    return inner[0] >= outer[0] - slack and inner[1] >= outer[1] - slack and inner[2] <= outer[2] + slack and inner[3] <= outer[3] + slack


# ---------------------------------------------------------------------- mouse and keyboard

class _Mouse(ctypes.Structure):
    _fields_ = [("dx", w.LONG), ("dy", w.LONG), ("data", w.DWORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", ctypes.c_void_p)]


class _Key(ctypes.Structure):
    _fields_ = [("code", w.WORD), ("scan", w.WORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", ctypes.c_void_p)]


class _Union(ctypes.Union):
    _fields_ = [("mouse", _Mouse), ("key", _Key)]


class _Input(ctypes.Structure):
    _fields_ = [("type", w.DWORD), ("u", _Union)]


KEYS = {"ctrl": 0x11, "alt": 0x12, "shift": 0x10, "win": 0x5B, "enter": 0x0D, "esc": 0x1B, "tab": 0x09, "space": 0x20, "back": 0x08, "menu": 0x5D,
        "left": 0x25, "up": 0x26, "right": 0x27, "down": 0x28, "pageup": 0x21, "pagedown": 0x22, "end": 0x23, "home": 0x24, "delete": 0x2E}
_EXTENDED = {0x5B, 0x5D, *range(0x21, 0x29), 0x2E}


def _send(*events):
    if user32.SendInput(len(events), (_Input * len(events))(*events), ctypes.sizeof(_Input)) != len(events):
        raise AssertionError("Windows did not take the input")


def _press(code, up=False):
    _send(_Input(1, _Union(key=_Key(code, user32.MapVirtualKeyW(code, 0), (2 if up else 0) | (1 if code in _EXTENDED else 0), 0, None))))


def keys(*chords, pause=0.12):
    """keys("ctrl+a", "delete")"""
    for chord in chords:
        codes = [KEYS.get(key) or ord(key.upper()) for key in chord.split("+")]
        for code in codes:
            _press(code)
        time.sleep(0.03)
        for code in reversed(codes):
            _press(code, up=True)
        time.sleep(pause)


def type_text(text):
    for unit in memoryview(text.encode("utf-16-le")).cast("H"):
        _send(_Input(1, _Union(key=_Key(0, unit, 4, 0, None))), _Input(1, _Union(key=_Key(0, unit, 6, 0, None))))
        time.sleep(0.01)


def move(x, y):
    user32.SetCursorPos(x, y)
    # Nothing but a real movement tells a window that the pointer is over it.
    _send(_Input(0, _Union(mouse=_Mouse(1, 0, 0, 1, 0, None))), _Input(0, _Union(mouse=_Mouse(-1, 0, 0, 1, 0, None))))


def click(x, y, button="left", holding=""):
    held = [KEYS[key] for key in holding.split("+") if key]
    down, up = {"left": (2, 4), "right": (8, 16)}[button]
    move(x, y)
    time.sleep(0.08)
    for code in held:
        _press(code)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, down, 0, None))))
    time.sleep(0.05)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, up, 0, None))))
    time.sleep(0.05)
    for code in reversed(held):
        _press(code, up=True)


def scroll(x, y, notches):
    move(x, y)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, (notches * 120) & 0xFFFFFFFF, 0x0800, 0, None))))
    time.sleep(0.3)


def drag(start, end, before_drop=lambda: None):
    move(*start)
    time.sleep(0.2)
    _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, 2, 0, None))))
    try:
        for step in range(1, 41):
            time.sleep(0.02)
            move(*(round(a + (b - a) * step / 40) for a, b in zip(start, end)))
        time.sleep(0.5)
        before_drop()
    finally:
        _send(_Input(0, _Union(mouse=_Mouse(0, 0, 0, 4, 0, None))))
    time.sleep(0.5)


# ---------------------------------------------------------------------- clipboard

class Clipboard:
    """The clipboard as another program sees it. What it writes belongs to a window of its own, as a real copy does."""

    def __init__(self):
        created = threading.Event()
        threading.Thread(target=self._window, args=(created,), daemon=True).start()
        created.wait(10)
        self._html = user32.RegisterClipboardFormatW("HTML Format")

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

    def copy(self, text, html=None):
        self._open()
        try:
            user32.EmptyClipboard()
            self._put(13, (text + "\0").encode("utf-16-le"))
            if html is not None:
                self._put(self._html, _cf_html(html))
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


# ---------------------------------------------------------------------- display settings

def prepare():
    """Other programs out of the way, and new windows may come to the front."""
    user32.SystemParametersInfoW(0x2001, 0, None, 0)  # SPI_SETFOREGROUNDLOCKTIMEOUT
    comtypes.client.CreateObject("Shell.Application", dynamic=True).MinimizeAll()
    time.sleep(1)


def modes():
    """The resolutions the screen offers."""
    found, mode, i = set(), _DevMode(), 0
    mode.dmSize = ctypes.sizeof(mode)
    while user32.EnumDisplaySettingsW(None, i, ctypes.byref(mode)):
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


_SCALES = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500]


class _DeviceInfo(ctypes.Structure):
    _fields_ = [("type", w.INT), ("size", w.UINT), ("adapter", w.DWORD * 2), ("source", w.UINT), ("values", w.INT * 3)]


def _main_display(kind, size):
    paths, displays = w.UINT(), w.UINT()
    user32.GetDisplayConfigBufferSizes(2, ctypes.byref(paths), ctypes.byref(displays))
    path, display = ctypes.create_string_buffer(72 * paths.value), ctypes.create_string_buffer(64 * displays.value)
    user32.QueryDisplayConfig(2, ctypes.byref(paths), path, ctypes.byref(displays), display, None)
    info = _DeviceInfo(type=kind, size=size)
    ctypes.memmove(info.adapter, path, 8)
    info.source = int.from_bytes(path.raw[8:12], "little")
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
