using System.Runtime.InteropServices;

namespace YxDraw;

internal static unsafe class OverlayWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int L, T, R, B; public int Width => R - L; public int Height => B - T; }
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct Monitor { public int Size; public Rect Bounds, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct PaintStruct
    {
        public nint Hdc;
        public int Erase;
        public Rect Paint;
        public int Restore, IncUpdate;
        public fixed byte Reserved[32];
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Class
    {
        public uint Style;
        public delegate* unmanaged<nint, uint, nuint, nint, nint> Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Brush, Menu;
        public char* Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Hwnd; public uint Id; public nuint W; public nint L; public uint Time; public int X, Y, Private; }

    const string User = "user32", Gdi = "gdi32", Shim = "YxWebView.dll";
    const uint TimerIdleMs = 60, TimerAnimMs = 16;

    [DllImport(User)] static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [DllImport(User)] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport(User)] static extern bool GetMonitorInfoW(nint monitor, ref Monitor info);
    [DllImport(User)] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport(User)] static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport(User)] static extern bool GetCursorPos(out Point pt);
    [DllImport(User)] static extern short GetAsyncKeyState(int vKey);
    [DllImport(User)] static extern bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint arg);
    [DllImport(User)] static extern bool IsWindowVisible(nint hwnd);
    [DllImport(User)] static extern bool IsIconic(nint hwnd);
    [DllImport(User)] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport(User)] static extern nint GetForegroundWindow();
    [DllImport(User)] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport(User)] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport(User)] static extern int GetWindowTextW(nint hwnd, char* buffer, int len);
    [DllImport(User)] static extern int GetClassNameW(nint hwnd, char* buffer, int len);
    [DllImport(User)] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport(User)] static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport(User)] static extern bool SetLayeredWindowAttributes(nint hwnd, uint color, byte alpha, uint flags);
    [DllImport(User)] static extern int SetWindowRgn(nint hwnd, nint hrgn, bool redraw);
    [DllImport(User)] static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport(User)] static extern nint BeginPaint(nint hwnd, out PaintStruct ps);
    [DllImport(User)] static extern bool EndPaint(nint hwnd, ref PaintStruct ps);
    [DllImport(User)] static extern int FillRect(nint hdc, ref Rect rect, nint brush);
    [DllImport(User)] static extern ushort RegisterClassW(ref Class cls);
    [DllImport(User)] static extern bool UnregisterClassW(char* name, nint instance);
    [DllImport(User, CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint ex, char* cls, string title, uint style,
        int x, int y, int width, int height, nint owner, nint menu, nint instance, nint param);
    [DllImport(User)] static extern bool DestroyWindow(nint hwnd);
    [DllImport(User)] static extern nint DefWindowProcW(nint hwnd, uint id, nuint w, nint l);
    [DllImport(User)] static extern nint LoadCursorW(nint instance, nint name);
    [DllImport(User)] static extern nuint SetTimer(nint hwnd, nuint id, uint interval, nint callback);
    [DllImport(User)] static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport(User)] static extern int GetMessageW(out Message message, nint hwnd, uint min, uint max);
    [DllImport(User)] static extern bool TranslateMessage(ref Message message);
    [DllImport(User)] static extern nint DispatchMessageW(ref Message message);
    [DllImport(User)] static extern bool PostMessageW(nint hwnd, uint id, nuint w, nint l);
    [DllImport(User)] static extern void PostQuitMessage(int code);
    [DllImport(User, CharSet = CharSet.Unicode)] static extern int MessageBoxW(nint hwnd, string text, string title, uint type);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint name);
    [DllImport(Gdi)] static extern nint CreateSolidBrush(uint color);
    [DllImport(Gdi)] static extern nint CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport(Gdi)] static extern bool DeleteObject(nint obj);
    [DllImport(Shim, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int wv_create(nint hwnd, string url, string dir, out nint handle);
    [DllImport(Shim)] static extern void wv_resize(nint handle, int width, int height);
    [DllImport(Shim)] static extern void wv_set_visible(nint handle, int visible);
    [DllImport(Shim)] static extern int wv_browser_pid(nint handle);
    [DllImport(Shim)] static extern void wv_drag(nint hwnd);
    [DllImport(Shim, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void wv_eval(nint handle, string script);
    [DllImport(Shim)] static extern void wv_destroy(nint handle);

    static readonly EdgeDrawer Drawer = new();
    static nint view, game, tabHwnd;
    static int parent, bestArea;
    static bool left, shown, tabShown, pinned, inputLocked;
    static bool? notifiedDrawer;
    static uint timerInterval;
    static long inactive;
    static Rect gameRect;
    static (int X, int Y, int Width, int Height, int ClipL, int ClipR)? last;
    static Box? lastTab;
    static int Pid(nint hwnd) { GetWindowThreadProcessId(hwnd, out int id); return id; }

    [UnmanagedCallersOnly]
    static int Visit(nint hwnd, nint arg)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || (parent != 0 && Pid(hwnd) != parent)) return 1;
        if (parent == 0)
        {
            char* buf = stackalloc char[256];
            string title = new(buf, 0, GetWindowTextW(hwnd, buf, 256));
            string cls = new(buf, 0, GetClassNameW(hwnd, buf, 256));
            if (cls != "YiXianPai" && title.Trim() is not ("弈仙牌" or "YiXianPai" or "Yi Xian" or "Yi Xian: The Cultivation Card Game")) return 1;
        }
        if (GetWindowRect(hwnd, out var r) && r.Width >= 300 && r.Height >= 240 && r.Width * r.Height > bestArea)
        {
            bestArea = r.Width * r.Height;
            game = hwnd;
            gameRect = r;
        }
        return 1;
    }

    static bool IsOverlayForeground()
    {
        int browser = wv_browser_pid(view);
        nint w = GetForegroundWindow();
        for (int depth = 0; w != 0 && depth < 32; depth++, w = GetWindow(w, 4)) // GW_OWNER
        {
            int pid = Pid(w);
            if (pid != 0 && (pid == Environment.ProcessId || (browser != 0 && pid == browser))) return true;
        }
        return false;
    }

    static bool Foreground()
    {
        int owner = Pid(game), browser = wv_browser_pid(view);
        nint w = GetForegroundWindow();
        for (int depth = 0; w != 0 && depth < 32; depth++, w = GetWindow(w, 4)) // GW_OWNER
        {
            int pid = Pid(w);
            if (pid != 0 && (pid == owner || pid == Environment.ProcessId || (browser != 0 && pid == browser))) return true;
        }
        return false;
    }

    static void SetPollInterval(nint hwnd, uint ms)
    {
        if (timerInterval == ms) return;
        timerInterval = ms;
        SetTimer(hwnd, 1, ms, 0);
    }

    static void HidePanel(nint hwnd, bool returnFocusToGame)
    {
        if (!shown) return;
        bool hadFocus = returnFocusToGame && game != 0 && IsOverlayForeground();
        SetWindowRgn(hwnd, 0, false);
        SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13);
        ShowWindow(hwnd, 0);
        wv_set_visible(view, 0);
        shown = false;
        last = null;
        if (hadFocus) SetForegroundWindow(game);
    }

    static void HideTab()
    {
        if (!tabShown || tabHwnd == 0) return;
        ShowWindow(tabHwnd, 0);
        tabShown = false;
        lastTab = null;
    }

    static void ShowTab(Box box)
    {
        if (tabHwnd == 0) return;
        if (!tabShown || lastTab != box)
        {
            SetWindowPos(tabHwnd, -1, box.L, box.T, box.Width, box.Height, 0x10);
            if (!tabShown) ShowWindow(tabHwnd, 4); // SW_SHOWNOACTIVATE
            InvalidateRect(tabHwnd, 0, false);
            tabShown = true;
            lastTab = box;
        }
    }

    static void ApplyClip(nint hwnd, int clipL, int clipR, int width, int height)
    {
        if (clipL <= 0 && clipR >= width)
        {
            SetWindowRgn(hwnd, 0, true);
            return;
        }
        nint rgn = CreateRectRgn(clipL, 0, clipR, height);
        if (rgn != 0 && SetWindowRgn(hwnd, rgn, true) == 0)
            DeleteObject(rgn);
    }

    static void NotifyDrawerMode(bool isDrawer)
    {
        if (view == 0 || notifiedDrawer == isDrawer) return;
        notifiedDrawer = isDrawer;
        wv_eval(view, isDrawer ? "window.__yxSetDrawerMode?.(true)" : "window.__yxSetDrawerMode?.(false)");
    }

    static void Follow(nint hwnd)
    {
        game = 0;
        bestArea = 0;
        EnumWindows(&Visit, 0);
        bool standalone = game == 0 && parent == 0;
        long now = Environment.TickCount64;

        if (!standalone && (game == 0 || !Foreground()))
        {
            if (inactive == 0) inactive = now;
            if (now - inactive >= 300)
            {
                HidePanel(hwnd, false);
                HideTab();
                Drawer.ResetHidden();
                SetPollInterval(hwnd, TimerIdleMs);
            }
            return;
        }
        inactive = 0;

        var monitor = MonitorFromWindow(standalone ? hwnd : game, 2);
        Monitor info = new() { Size = sizeof(Monitor) };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        double scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96d : 1;

        GetCursorPos(out var pt);
        bool mouseDown = ((GetAsyncKeyState(0x01) | GetAsyncKeyState(0x02)) & 0x8000) != 0;
        var frame = Drawer.Step(new DrawerInput(
            now, standalone,
            new Box(info.Bounds.L, info.Bounds.T, info.Bounds.R, info.Bounds.B),
            new Box(info.Work.L, info.Work.T, info.Work.R, info.Work.B),
            new Box(gameRect.L, gameRect.T, gameRect.R, gameRect.B),
            scale, left, pt.X, pt.Y, mouseDown, pinned, inputLocked));

        NotifyDrawerMode(frame.DrawerMode);
        SetPollInterval(hwnd, frame.Animating ? TimerAnimMs : TimerIdleMs);

        if (!frame.PanelVisible)
        {
            HidePanel(hwnd, frame.DrawerMode);
        }
        else
        {
            var pos = (frame.PanelX, frame.PanelY, frame.PanelWidth, frame.PanelHeight, frame.ClipL, frame.ClipR);
            bool needPos = pos != last || !shown;
            if (needPos)
            {
                if (SetWindowPos(hwnd, standalone ? -2 : -1, frame.PanelX, frame.PanelY, frame.PanelWidth, frame.PanelHeight, 0x10))
                {
                    ApplyClip(hwnd, frame.ClipL, frame.ClipR, frame.PanelWidth, frame.PanelHeight);
                    last = pos;
                }
            }
            if (!shown)
            {
                wv_set_visible(view, 1);
                ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
                shown = true;
            }
        }

        if (frame.TabVisible) ShowTab(frame.TabBox);
        else HideTab();
    }

    [UnmanagedCallersOnly]
    static nint TabProc(nint hwnd, uint id, nuint w, nint l)
    {
        if (id == 0x000F) // WM_PAINT
        {
            nint hdc = BeginPaint(hwnd, out var ps);
            if (hdc != 0 && GetClientRect(hwnd, out var r))
            {
                nint bg = CreateSolidBrush(0x161412);      // deep ink #121416
                nint gold = CreateSolidBrush(0x5aa5c8);    // antique gold #c8a55a
                nint jade = CreateSolidBrush(0x889c64);    // celadon highlight #649c88
                FillRect(hdc, ref r, bg);
                // Inner accent edge facing the game
                Rect edge = left ? new Rect { L = r.R - 1, T = 0, R = r.R, B = r.B } : new Rect { L = 0, T = 0, R = 1, B = r.B };
                FillRect(hdc, ref edge, gold);
                // Top and bottom hairline caps
                Rect top = new() { L = 0, T = 0, R = r.R, B = 1 };
                Rect bot = new() { L = 0, T = r.B - 1, R = r.R, B = r.B };
                FillRect(hdc, ref top, gold);
                FillRect(hdc, ref bot, gold);
                // Center vertical jade-gold slip indicator
                int cx = Math.Max(1, r.Width / 2);
                int pad = Math.Max(14, r.Height / 4);
                Rect bar = new() { L = cx, T = pad, R = Math.Min(r.R - 1, cx + 2), B = Math.Max(pad + 6, r.Height - pad) };
                FillRect(hdc, ref bar, jade);
                DeleteObject(jade);
                DeleteObject(gold);
                DeleteObject(bg);
            }
            EndPaint(hwnd, ref ps);
            return 0;
        }
        return DefWindowProcW(hwnd, id, w, l);
    }

    [UnmanagedCallersOnly]
    static nint WindowProc(nint hwnd, uint id, nuint w, nint l)
    {
        switch (id)
        {
            case 0x10: PostQuitMessage(0); return 0;
            case 0x113: if (view != 0) Follow(hwnd); return 0;
            case 0x8001: if (!Drawer.InDrawerMode) wv_drag(hwnd); return 0;
            case 0x8002:
                left = w != 0;
                last = null;
                lastTab = null;
                Drawer.NotifyDockSwitched(Environment.TickCount64, left);
                if (tabShown && tabHwnd != 0) InvalidateRect(tabHwnd, 0, false);
                return 0;
            case 0x8003: pinned = w != 0; return 0;
            case 0x8004: inputLocked = w != 0; return 0;
            case 0x8005: notifiedDrawer = null; return 0;
            case 0x2e0: last = null; lastTab = null; return 0;
            case 5:
                if (view != 0 && GetClientRect(hwnd, out var r)) wv_resize(view, r.Width, r.Height);
                return 0;
        }
        return DefWindowProcW(hwnd, id, w, l);
    }

    public static int Run(int pid, string url, string dir, Func<bool> stopped)
    {
        parent = pid;
        SetProcessDpiAwarenessContext(-4);
        var profile = Directory.CreateDirectory(Path.Combine(dir, "webview2-userdata"));
        NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, Shim));
        nint inst = GetModuleHandleW(0);
        nint bgBrush = CreateSolidBrush(0x16120e);
        fixed (char* name = "YxDrawPredictWindow", tabName = "YxDrawPredictEdgeTab")
        {
            Class cls = new()
            {
                Name = name, Proc = &WindowProc, Instance = inst,
                Brush = bgBrush, Cursor = LoadCursorW(0, 32512)
            };
            if (RegisterClassW(ref cls) == 0) { DeleteObject(bgBrush); return 1; }
            Class tabCls = new()
            {
                Name = tabName, Proc = &TabProc, Instance = inst,
                Brush = bgBrush, Cursor = LoadCursorW(0, 32512)
            };
            if (RegisterClassW(ref tabCls) == 0)
            {
                UnregisterClassW(name, inst);
                DeleteObject(bgBrush);
                return 1;
            }

            nint hwnd = CreateWindowExW(0x88, name, "弈仙牌 · 牌序玉简", 0x82000000, 0, 0, 376, 820, 0, 0, inst, 0);
            if (hwnd == 0)
            {
                UnregisterClassW(tabName, inst);
                UnregisterClassW(name, inst);
                DeleteObject(bgBrush);
                return 1;
            }
            // WS_EX_TOPMOST (0x8) | WS_EX_TOOLWINDOW (0x80) | WS_EX_LAYERED (0x80000) | WS_EX_NOACTIVATE (0x08000000)
            tabHwnd = CreateWindowExW(0x08080088, tabName, "", 0x80000000, 0, 0, 6, 96, 0, 0, inst, 0);
            if (tabHwnd != 0) SetLayeredWindowAttributes(tabHwnd, 0, 210, 0x02);

            using var cancel = new ManualResetEventSlim();
            var watcher = new Thread(() =>
            {
                while (!cancel.Wait(100))
                    if (stopped()) { PostMessageW(hwnd, 0x10, 0, 0); break; }
            })
            { IsBackground = true };
            watcher.Start();
            try
            {
                int result = wv_create(hwnd, url, profile.FullName, out view);
                if (result == -4 || stopped()) return 0;
                if (result < 0)
                {
                    MessageBoxW(0, "无法启动牌序玉简。请从微软官网下载并安装 Microsoft Edge WebView2 Runtime（常青版 x64），然后重启游戏。", "换牌概率推演", 0x30);
                    return 1;
                }
                Follow(hwnd);
                SetPollInterval(hwnd, TimerIdleMs);
                while (GetMessageW(out var msg, 0, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                return 0;
            }
            finally
            {
                cancel.Set();
                watcher.Join();
                KillTimer(hwnd, 1);
                var handle = view;
                view = 0;
                wv_destroy(handle);
                if (tabHwnd != 0) { DestroyWindow(tabHwnd); tabHwnd = 0; }
                DestroyWindow(hwnd);
                UnregisterClassW(tabName, inst);
                UnregisterClassW(name, inst);
                DeleteObject(bgBrush);
            }
        }
    }
}
