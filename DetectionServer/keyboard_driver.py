"""Windows keyboard execution and window capture for the screen-grounded driving agent.

The model only *requests* an action; this module executes it on the desktop:
  * finds the Unity window (Editor or player) and captures its client area;
  * checks that the window has keyboard focus before and during every action;
  * presses the requested keys together (key-down), holds them for a bounded time, and always
    releases them (key-up), also on errors, focus loss, Ctrl+C and interpreter exit;
  * accepts only W, A, S, D and SPACE, never W with S or A with D.

Keys are sent with SendInput as hardware scan codes, which Unity's input system reads like a
physical keyboard. Windows blocks input to windows of a more privileged (elevated) process, so
run this at the same privilege level as Unity.
"""

import atexit
import ctypes
import sys
import time
from ctypes import wintypes

ALLOWED_KEYS = ("W", "A", "S", "D", "SPACE")
# Set-1 scan codes (US layout positions; Unity reads the physical key).
SCAN_CODES = {"W": 0x11, "A": 0x1E, "S": 0x1F, "D": 0x20, "SPACE": 0x39}
CONFLICTS = ({"W", "S"}, {"A", "D"})


def validate_keys(raw_keys):
    """Normalise a model's key list. Returns (keys, problem); problem is None when valid."""
    if isinstance(raw_keys, str):
        raw_keys = [raw_keys]
    if not isinstance(raw_keys, list):
        return [], "keys is not a list"
    keys = []
    for key in raw_keys:
        if not isinstance(key, str):
            return [], f"non-string key {key!r}"
        name = key.strip().upper()
        if name == "SPACEBAR" or name == " ":
            name = "SPACE"
        if name not in ALLOWED_KEYS:
            return [], f"key {key!r} not allowed"
        if name not in keys:
            keys.append(name)
    for pair in CONFLICTS:
        if pair <= set(keys):
            return [], f"conflicting keys {sorted(pair)}"
    return keys, None


# ---------------------------------------------------------------------------------------------
# Win32 plumbing
# ---------------------------------------------------------------------------------------------

_IS_WINDOWS = sys.platform == "win32"
if _IS_WINDOWS:
    user32 = ctypes.WinDLL("user32", use_last_error=True)

    INPUT_KEYBOARD = 1
    KEYEVENTF_KEYUP = 0x0002
    KEYEVENTF_SCANCODE = 0x0008

    class KEYBDINPUT(ctypes.Structure):
        _fields_ = [("wVk", wintypes.WORD), ("wScan", wintypes.WORD), ("dwFlags", wintypes.DWORD),
                    ("time", wintypes.DWORD), ("dwExtraInfo", ctypes.POINTER(wintypes.ULONG))]

    class MOUSEINPUT(ctypes.Structure):
        _fields_ = [("dx", wintypes.LONG), ("dy", wintypes.LONG), ("mouseData", wintypes.DWORD),
                    ("dwFlags", wintypes.DWORD), ("time", wintypes.DWORD),
                    ("dwExtraInfo", ctypes.POINTER(wintypes.ULONG))]

    class _INPUTUNION(ctypes.Union):
        _fields_ = [("ki", KEYBDINPUT), ("mi", MOUSEINPUT)]

    class INPUT(ctypes.Structure):
        _anonymous_ = ("u",)
        _fields_ = [("type", wintypes.DWORD), ("u", _INPUTUNION)]

    user32.SendInput.argtypes = (wintypes.UINT, ctypes.POINTER(INPUT), ctypes.c_int)
    user32.SendInput.restype = wintypes.UINT
    WNDENUMPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.GetAncestor.restype = wintypes.HWND
    user32.GetForegroundWindow.restype = wintypes.HWND


def make_dpi_aware():
    """Use physical pixels for window rectangles and screenshots (no DPI scaling)."""
    if not _IS_WINDOWS:
        return
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(2)  # per-monitor aware
    except (AttributeError, OSError):
        try:
            user32.SetProcessDPIAware()
        except (AttributeError, OSError):
            pass


def send_scan_code(key, down):
    """One key event as a hardware scan code. Raises OSError if Windows rejects it."""
    event = INPUT(type=INPUT_KEYBOARD)
    event.ki = KEYBDINPUT(0, SCAN_CODES[key], KEYEVENTF_SCANCODE | (0 if down else KEYEVENTF_KEYUP), 0, None)
    if user32.SendInput(1, ctypes.byref(event), ctypes.sizeof(INPUT)) != 1:
        raise OSError(f"SendInput failed for {key} {'down' if down else 'up'} "
                      f"(error {ctypes.get_last_error()}; is Unity running elevated?)")


def list_windows():
    """(hwnd, title) for every visible top-level window with a title."""
    found = []

    def callback(hwnd, _):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length:
                buffer = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buffer, length + 1)
                found.append((hwnd, buffer.value))
        return True

    user32.EnumWindows(WNDENUMPROC(callback), 0)
    return found


def find_window(title_substring):
    """First visible window whose title contains the substring (case-insensitive)."""
    needle = title_substring.lower()
    for hwnd, title in list_windows():
        if needle in title.lower():
            return hwnd, title
    raise LookupError(f"No visible window title contains '{title_substring}'. "
                      "Use --list-windows to see the titles.")


def client_rect_on_screen(hwnd):
    """(left, top, right, bottom) of the window's client area in screen pixels."""
    rect = wintypes.RECT()
    if not user32.GetClientRect(hwnd, ctypes.byref(rect)):
        raise OSError("GetClientRect failed (window closed?)")
    origin = wintypes.POINT(0, 0)
    user32.ClientToScreen(hwnd, ctypes.byref(origin))
    return origin.x, origin.y, origin.x + rect.right, origin.y + rect.bottom


def activate_window(hwnd):
    """Bring the window to the front and give it keyboard focus. Returns True if it has focus.

    Windows only lets the foreground process hand focus away; a synthetic ALT tap first counts
    as user input, which permits SetForegroundWindow from a background console.
    """
    if user32.IsIconic(hwnd):
        user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    alt = 0x12  # VK_MENU
    user32.keybd_event(alt, 0, 0, 0)
    user32.keybd_event(alt, 0, 2, 0)  # KEYEVENTF_KEYUP
    user32.BringWindowToTop(hwnd)
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.3)
    return window_has_focus(hwnd)


def window_has_focus(hwnd):
    foreground = user32.GetForegroundWindow()
    if not foreground:
        return False
    root = lambda h: user32.GetAncestor(h, 2)  # GA_ROOT
    return root(foreground) == root(hwnd)


# ---------------------------------------------------------------------------------------------
# Capture
# ---------------------------------------------------------------------------------------------

class ScreenCapture:
    """Grabs the Unity Game view: the window's client area, optionally cropped.

    crop = (left, top, right, bottom) pixels to cut from the client area's edges (e.g. the
    Editor's toolbar and panels around a maximised Game view); region = an absolute screen box
    that overrides the window rectangle.
    """

    def __init__(self, hwnd=None, crop=(0, 0, 0, 0), region=None):
        self.hwnd, self.crop, self.region = hwnd, crop, region

    def bbox(self):
        if self.region:
            return tuple(self.region)
        left, top, right, bottom = client_rect_on_screen(self.hwnd)
        box = (left + self.crop[0], top + self.crop[1], right - self.crop[2], bottom - self.crop[3])
        if box[2] - box[0] < 32 or box[3] - box[1] < 32:
            raise ValueError(f"Capture area {box} is too small (window minimised or crop too large).")
        return box

    def grab(self):
        from PIL import ImageGrab
        return ImageGrab.grab(bbox=self.bbox(), all_screens=True).convert("RGB")


# ---------------------------------------------------------------------------------------------
# Execution
# ---------------------------------------------------------------------------------------------

class KeyboardDriver:
    """Executes bounded key holds. `send(key, down)` and `has_focus()` are injectable for tests;
    with dry_run nothing is sent but timing, validation and focus checks still run."""

    def __init__(self, hwnd=None, min_hold_ms=100, max_hold_ms=1000, dry_run=False,
                 require_focus=True, send=None, has_focus=None, poll_s=0.02):
        self.min_hold_ms, self.max_hold_ms = min_hold_ms, max_hold_ms
        self.dry_run, self.require_focus, self.poll_s = dry_run, require_focus, poll_s
        self._send = send or (lambda key, down: None if dry_run else send_scan_code(key, down))
        self._has_focus = has_focus or ((lambda: window_has_focus(hwnd)) if hwnd else (lambda: True))
        self._down = []   # pressed keys, in press order
        atexit.register(self.release_all)

    def clamp_ms(self, duration_ms):
        try:
            value = int(round(float(duration_ms)))
        except (TypeError, ValueError):
            value = self.min_hold_ms
        return max(self.min_hold_ms, min(self.max_hold_ms, value))

    def release_all(self):
        """Key-up for every key we pressed, then for all allowed keys (in case one stuck)."""
        for key in list(reversed(self._down)) + [k for k in ALLOWED_KEYS if k not in self._down]:
            try:
                self._send(key, False)
            except OSError:
                pass
        self._down.clear()

    def hold(self, keys, duration_ms):
        """Press `keys` together for duration_ms (clamped), then release them.

        Returns a dict: executed (bool), held_ms, requested_ms, aborted (reason or None),
        t_start / t_end (time.time()). An empty key list just waits (coasting).
        """
        keys, problem = validate_keys(keys)
        requested = duration_ms
        duration_ms = self.clamp_ms(duration_ms)
        result = {"keys": keys, "requested_ms": requested, "clamped_ms": duration_ms, "held_ms": 0.0,
                  "executed": False, "aborted": None, "t_start": time.time(), "t_end": None}
        if problem:
            result.update(aborted=f"invalid: {problem}", t_end=time.time())
            return result
        if self.require_focus and not self._has_focus():
            result.update(aborted="window not focused", t_end=time.time())
            return result

        start = time.perf_counter()
        try:
            for key in keys:
                self._send(key, True)
                self._down.append(key)
            result["executed"] = True
            deadline = start + duration_ms / 1000.0
            while True:
                remaining = deadline - time.perf_counter()
                if remaining <= 0:
                    break
                time.sleep(min(self.poll_s, remaining))
                if self.require_focus and not self._has_focus():
                    result["aborted"] = "focus lost during hold"
                    break
        except OSError as error:
            result["aborted"] = f"send failed: {error}"
        finally:
            for key in list(reversed(self._down)):
                try:
                    self._send(key, False)
                except OSError as error:
                    result["aborted"] = result["aborted"] or f"key-up failed: {error}"
                self._down.remove(key)
            result["held_ms"] = round((time.perf_counter() - start) * 1000.0, 1)
            result["t_end"] = time.time()
        return result
