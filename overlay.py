"""Frameless Yi Xian companion. The mod owns only windows started with --parent-pid."""
from __future__ import annotations

import argparse
import ctypes as ct
from ctypes import wintypes as wt
import os
import threading
import time

import webview

import server

WIDTH = 356
PORT = 8765
SYNCHRONIZE = 0x100000
WAIT_TIMEOUT = 258
user32 = ct.WinDLL("user32", use_last_error=True)
kernel32 = ct.WinDLL("kernel32", use_last_error=True)
EnumProc = ct.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)


class MonitorInfo(ct.Structure):
    _fields_ = [("size", wt.DWORD), ("monitor", wt.RECT), ("work", wt.RECT), ("flags", wt.DWORD)]


class GuiThreadInfo(ct.Structure):
    _fields_ = [("size", wt.DWORD), ("flags", wt.DWORD), ("active", wt.HWND),
                ("focus", wt.HWND), ("capture", wt.HWND), ("menu", wt.HWND),
                ("move", wt.HWND), ("caret", wt.HWND), ("rect", wt.RECT)]


def bind(lib, name, result, *args):
    fn = getattr(lib, name)
    fn.restype, fn.argtypes = result, args
    return fn


open_process = bind(kernel32, "OpenProcess", wt.HANDLE, wt.DWORD, wt.BOOL, wt.DWORD)
open_event = bind(kernel32, "OpenEventW", wt.HANDLE, wt.DWORD, wt.BOOL, wt.LPCWSTR)
wait = bind(kernel32, "WaitForSingleObject", wt.DWORD, wt.HANDLE, wt.DWORD)
close_handle = bind(kernel32, "CloseHandle", wt.BOOL, wt.HANDLE)
bind(user32, "EnumWindows", wt.BOOL, EnumProc, wt.LPARAM)
bind(user32, "GetWindowThreadProcessId", wt.DWORD, wt.HWND, ct.POINTER(wt.DWORD))
bind(user32, "IsWindowVisible", wt.BOOL, wt.HWND)
bind(user32, "IsIconic", wt.BOOL, wt.HWND)
bind(user32, "GetWindowTextW", ct.c_int, wt.HWND, wt.LPWSTR, ct.c_int)
bind(user32, "GetWindowRect", wt.BOOL, wt.HWND, ct.POINTER(wt.RECT))
bind(user32, "MonitorFromWindow", wt.HANDLE, wt.HWND, wt.DWORD)
bind(user32, "GetMonitorInfoW", wt.BOOL, wt.HANDLE, ct.POINTER(MonitorInfo))
bind(user32, "SetWindowPos", wt.BOOL, wt.HWND, wt.HWND, ct.c_int, ct.c_int, ct.c_int, ct.c_int, wt.UINT)
bind(user32, "GetDpiForWindow", wt.UINT, wt.HWND)
bind(user32, "GetForegroundWindow", wt.HWND)
bind(user32, "GetAncestor", wt.HWND, wt.HWND, wt.UINT)
bind(user32, "GetGUIThreadInfo", wt.BOOL, wt.DWORD, ct.POINTER(GuiThreadInfo))
bind(user32, "GetDpiForSystem", wt.UINT)
monitor_dpi = bind(ct.WinDLL("shcore"), "GetDpiForMonitor", ct.c_long, wt.HANDLE, ct.c_int,
                   ct.POINTER(wt.UINT), ct.POINTER(wt.UINT))
bind(user32, "SetProcessDpiAwarenessContext", wt.BOOL, wt.HANDLE)
bind(user32, "ShowWindow", wt.BOOL, wt.HWND, ct.c_int)

HWND_TOPMOST = wt.HWND(-1)
HWND_NOTOPMOST = wt.HWND(-2)
SW_HIDE = 0
SW_SHOWNOACTIVATE = 4
SWP_NOSIZE = 0x0001
SWP_NOMOVE = 0x0002
SWP_NOZORDER = 0x0004
SWP_NOACTIVATE = 0x0010


def find_game(pid):
    best, area = None, 0

    @EnumProc
    def visit(hwnd, _):
        nonlocal best, area
        if not user32.IsWindowVisible(hwnd) or user32.IsIconic(hwnd):
            return True
        owner = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ct.byref(owner))
        if pid and owner.value != pid:
            return True
        if not pid:
            title = ct.create_unicode_buffer(256)
            user32.GetWindowTextW(hwnd, title, len(title))
            if title.value.strip() not in ("弈仙牌", "YiXianPai", "Yi Xian", "Yi Xian: The Cultivation Card Game"):
                return True
        rect = wt.RECT()
        if user32.GetWindowRect(hwnd, ct.byref(rect)):
            w, h = rect.right - rect.left, rect.bottom - rect.top
            if w >= 300 and h >= 240 and w * h > area:
                best, area = (hwnd, rect), w * h
        return True

    user32.EnumWindows(visit, 0)
    return best


def dock_rect(game, work, side, scale):
    width = min(round(WIDTH * scale), work.right - work.left)
    height = min(max(round(440 * scale), game.bottom - game.top), work.bottom - work.top)
    x = game.right + 2 if side == "right" else game.left - width - 2
    return (max(work.left, min(x, work.right - width)),
            max(work.top, min(game.top, work.bottom - height)), width, height)


class OverlayApi:
    # pywebview recursively inspects public members. Do not expose the native
    # WinForms window or its accessibility tree through the JavaScript bridge.
    def __init__(self):
        self._side = "right"
        self._window = None

    def set_dock_side(self, side):
        self._side = "left" if side == "left" else "right"

    def close_window(self):
        self._window.destroy()


def window_pid(hwnd):
    if not hwnd:
        return 0
    owner = wt.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ct.byref(owner))
    return owner.value


def foreground_owned(game_pid, my_pid):
    # Chromium can host select menus in another process. Check ownership
    # and the foreground GUI thread (GetCapture only sees our own thread).
    owners = {game_pid, my_pid} - {0, None}

    def belongs(hwnd):
        return hwnd and (window_pid(hwnd) in owners or
                         window_pid(user32.GetAncestor(hwnd, 3)) in owners)  # GA_ROOTOWNER

    if belongs(user32.GetForegroundWindow()):
        return True
    gui = GuiThreadInfo(ct.sizeof(GuiThreadInfo))
    return bool(user32.GetGUIThreadInfo(0, ct.byref(gui)) and
                any(belongs(w) for w in (gui.capture, gui.menu, gui.move, gui.focus)))


def monitor_scale(monitor, hwnd):
    # GetDpiForWindow reports 96 for DPI-unaware games even on a scaled screen.
    dx, dy = wt.UINT(), wt.UINT()
    if monitor_dpi(monitor, 0, ct.byref(dx), ct.byref(dy)) == 0 and dx.value:
        return dx.value / 96
    return (user32.GetDpiForWindow(hwnd) or 96) / 96


def follow_window(api, pid, stopped):
    overlay = api._window.native.Handle.ToInt64()
    my_pid = os.getpid()
    last = inactive_since = None
    shown = True
    while not stopped.wait(0.1):
        game = find_game(pid)
        active = (foreground_owned(pid or window_pid(game[0]), my_pid) if game else not pid)
        if not active:
            if inactive_since is None:
                inactive_since = time.monotonic()
            elif shown and time.monotonic() - inactive_since >= .25:
                user32.SetWindowPos(overlay, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)
                user32.ShowWindow(overlay, SW_HIDE)
                shown = False
                last = None
            continue

        inactive_since = None
        if not game:
            # A standalone catalog should become usable again after game exit.
            if last is not None:
                user32.SetWindowPos(overlay, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)
            if not shown:
                user32.ShowWindow(overlay, SW_SHOWNOACTIVATE)
                shown = True
            last = None
            continue
        hwnd, rect = game
        info = MonitorInfo(ct.sizeof(MonitorInfo))
        monitor = user32.MonitorFromWindow(hwnd, 2)
        if not user32.GetMonitorInfoW(monitor, ct.byref(info)):
            continue
        scale = monitor_scale(monitor, hwnd)
        pos = dock_rect(rect, info.work, api._side, scale)
        if not shown:
            user32.ShowWindow(overlay, SW_SHOWNOACTIVATE)
            shown = True
        if pos != last:
            if user32.SetWindowPos(overlay, HWND_TOPMOST, *pos, SWP_NOACTIVATE):
                last = pos


def stop_event(pid):
    return open_event(SYNCHRONIZE, False, rf"Local\YxDrawPredictStop-{pid}-{os.getpid()}")


def mod_disabled():
    for name in ("live_raw.json", "live_state.json"):
        try:
            state = server.read_data(name, {})
            if isinstance(state, dict) and state.get("mod_disabled") is True:
                return True
        except (OSError, ValueError):
            continue
    return False


def watch_owner(api, pid, parent, stopped):
    event = stop_event(pid)
    try:
        while not stopped.wait(0.2):
            if wait(parent, 0) != WAIT_TIMEOUT or (event and wait(event, 0) == 0):
                break
            # The loader can discard queued native calls when removing a mod.
            # Only auto-launched windows honor the secondary disable signal.
            if mod_disabled():
                break
        # WebView2 can still be creating the controller after WinForms is shown.
        api._window.events.loaded.wait(2)
        if not stopped.is_set():
            api.close_window()
    finally:
        if event:
            close_handle(event)


def run(pid, parent):
    if parent:
        event = stop_event(pid)
        try:
            if wait(parent, 0) != WAIT_TIMEOUT or (event and wait(event, 0) == 0):
                return
        finally:
            if event:
                close_handle(event)
    # WinForms scales initial logical coordinates. Subsequent native docking
    # uses signed physical monitor coordinates, including left/upper screens.
    user32.SetProcessDpiAwarenessContext(wt.HANDLE(-4))  # PER_MONITOR_AWARE_V2
    api = OverlayApi()
    stopped = threading.Event()
    with server.ThreadingHTTPServer(("127.0.0.1", PORT), server.Handler) as httpd:
        scale = (user32.GetDpiForSystem() or 96) / 96
        screen_w, screen_h = (round(user32.GetSystemMetrics(i) / scale) for i in (0, 1))
        win = webview.create_window(
            "弈仙牌 · 牌序玉简", f"http://127.0.0.1:{PORT}/overlay", js_api=api,
            width=WIDTH, height=min(820, max(440, screen_h - 140)), min_size=(306, 410),
            x=max(0, screen_w - WIDTH - 12), y=60, frameless=True, on_top=False,
            easy_drag=False, resizable=True, background_color="#14110f",
        )
        api._window = win
        win.events.closed += stopped.set
        threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True).start()

        def started():
            win.events.shown.wait()
            if parent:
                threading.Thread(target=watch_owner, args=(api, pid, parent, stopped), daemon=True).start()
            follow_window(api, pid, stopped)

        try:
            webview.start(started, gui="edgechromium")
        finally:
            stopped.set()
            httpd.shutdown()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--parent-pid", type=int)
    pid = parser.parse_args().parent_pid
    parent = open_process(SYNCHRONIZE, False, pid) if pid else None
    if pid is not None and not parent:
        raise SystemExit("Parent process is unavailable")
    try:
        run(pid, parent)
    finally:
        if parent:
            close_handle(parent)
