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
    const uint TimerIdleMs = 50, TimerAnimMs = 16;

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
    [DllImport(User)] static extern bool UpdateWindow(nint hwnd);
    [DllImport(User)] static extern int SetWindowRgn(nint hwnd, nint hrgn, bool redraw);
    [DllImport(User)] static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport(User)] static extern nint BeginPaint(nint hwnd, out PaintStruct ps);
    [DllImport(User)] static extern bool EndPaint(nint hwnd, ref PaintStruct ps);
    [DllImport(User)] static extern int FillRect(nint hdc, ref Rect rect, nint brush);
    [DllImport(User, CharSet = CharSet.Unicode)] static extern int DrawTextW(nint hdc, string text, int count, ref Rect rect, uint format);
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
    [DllImport(Gdi, CharSet = CharSet.Unicode)] static extern nint CreateFontW(int height, int width, int esc, int orient,
        int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [DllImport(Gdi)] static extern nint SelectObject(nint hdc, nint obj);
    [DllImport(Gdi)] static extern int SetBkMode(nint hdc, int mode);
    [DllImport(Gdi)] static extern uint SetTextColor(nint hdc, uint color);
    [DllImport(Gdi)] static extern bool DeleteObject(nint obj);
    [DllImport(Shim, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int wv_create(nint hwnd, string url, string dir, out nint handle);
    [DllImport(Shim)] static extern void wv_resize(nint handle, int width, int height);
    [DllImport(Shim)] static extern void wv_set_visible(nint handle, int visible);
    [DllImport(Shim)] static extern int wv_browser_pid(nint handle);
    [DllImport(Shim)] static extern void wv_drag(nint hwnd);
    [DllImport(Shim, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern void wv_eval(nint handle, string script);
    [DllImport(Shim)] static extern void wv_destroy(nint handle);

    static readonly EdgeDrawer Drawer = new();
    static nint mainHwnd, view, game, tabHwnd, lastFg;
    static int parent, bestArea;
    static double tabScale = 1.0;
    static bool left, shown, tabShown, pinned, inputLocked, userHidden, english;
    static bool? notifiedDrawer;
    static uint timerInterval;
    static long inactive, lastTopmostMs;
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

    static bool Foreground(out nint fg)
    {
        int owner = Pid(game), browser = wv_browser_pid(view);
        fg = GetForegroundWindow();
        nint w = fg;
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

    static void ShowTab(Box box, bool forceTopmost)
    {
        if (tabHwnd == 0) return;
        if (!tabShown || lastTab != box)
        {
            // SWP_NOACTIVATE (0x10) | SWP_SHOWWINDOW (0x40) atomically moves, raises topmost, and shows.
            SetWindowPos(tabHwnd, -1, box.L, box.T, box.Width, box.Height, 0x50);
            InvalidateRect(tabHwnd, 0, false);
            UpdateWindow(tabHwnd);
            tabShown = true;
            lastTab = box;
        }
        else if (forceTopmost)
        {
            // Fullscreen/windowed-fullscreen transitions can push the game above topmost tool windows.
            SetWindowPos(tabHwnd, -1, 0, 0, 0, 0, 0x13);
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

        if (!standalone && (game == 0 || !Foreground(out var fg)))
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
        if (userHidden)
        {
            HidePanel(hwnd, false);
            HideTab();
            SetPollInterval(hwnd, TimerIdleMs);
            return;
        }

        nint curFg = standalone ? 0 : GetForegroundWindow();
        bool forceTopmost = !standalone && (curFg != lastFg || now - lastTopmostMs >= 1000);
        if (forceTopmost) { lastFg = curFg; lastTopmostMs = now; }

        var monitor = MonitorFromWindow(standalone ? hwnd : game, 2);
        Monitor info = new() { Size = sizeof(Monitor) };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        double scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96d : 1;
        tabScale = scale;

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
            else if (forceTopmost)
            {
                SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x13);
            }
            if (!shown)
            {
                wv_set_visible(view, 1);
                ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
                shown = true;
                wv_eval(view, "window.__yxRefresh?.()");
            }
        }

        if (frame.TabVisible) ShowTab(frame.TabBox, forceTopmost);
        else HideTab();
    }

    [UnmanagedCallersOnly]
    static nint TabProc(nint hwnd, uint id, nuint w, nint l)
    {
        switch (id)
        {
            case 0x0014: // WM_ERASEBKGND
                return 1;
            case 0x0021: // WM_MOUSEACTIVATE -> do not steal focus from the game
                return 3; // MA_NOACTIVATE
            case 0x0200: // WM_MOUSEMOVE -> trigger hover check immediately
                if (mainHwnd != 0 && view != 0) Follow(mainHwnd);
                return 0;
            case 0x0201: // WM_LBUTTONDOWN -> click edge bookmark to expand immediately
                if (mainHwnd != 0)
                {
                    userHidden = false;
                    Drawer.ForceExpand(Environment.TickCount64);
                    Follow(mainHwnd);
                }
                return 0;
            case 0x000F: // WM_PAINT
            {
                nint hdc = BeginPaint(hwnd, out var ps);
                if (hdc != 0 && GetClientRect(hwnd, out var r))
                {
                    nint bg = CreateSolidBrush(0x1b1713);      // ink slip #13171b
                    nint inner = CreateSolidBrush(0x28231c);   // warm ink highlight #1c2328
                    nint gold = CreateSolidBrush(0x69b8df);    // bright antique gold #dfb869
                    nint jade = CreateSolidBrush(0x96ba6f);    // celadon jade #6fba96
                    FillRect(hdc, ref r, bg);

                    // Subtle inner panel tint
                    Rect body = new() { L = 2, T = 2, R = Math.Max(3, r.R - 2), B = Math.Max(3, r.B - 2) };
                    FillRect(hdc, ref body, inner);

                    // Crisp 2px antique-gold border facing game + top/bottom caps
                    Rect edge = left
                        ? new Rect { L = r.R - 2, T = 0, R = r.R, B = r.B }
                        : new Rect { L = 0, T = 0, R = 2, B = r.B };
                    FillRect(hdc, ref edge, gold);
                    Rect top = new() { L = 0, T = 0, R = r.R, B = 2 };
                    Rect bot = new() { L = 0, T = r.B - 2, R = r.R, B = r.B };
                    FillRect(hdc, ref top, gold);
                    FillRect(hdc, ref bot, gold);

                    // Subtle celadon hairline beside the gold edge
                    Rect accent = left
                        ? new Rect { L = r.R - 4, T = 4, R = r.R - 3, B = r.B - 4 }
                        : new Rect { L = 3, T = 4, R = 4, B = r.B - 4 };
                    if (accent.R > accent.L && accent.B > accent.T) FillRect(hdc, ref accent, jade);

                    // Vertical gold label + subtle arrow
                    int fontPx = Math.Max(12, (int)Math.Round(13 * tabScale));
                    nint font = CreateFontW(-fontPx, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Microsoft YaHei UI");
                    nint oldFont = font != 0 ? SelectObject(hdc, font) : 0;
                    SetBkMode(hdc, 1); // TRANSPARENT
                    SetTextColor(hdc, 0x87d0f2); // bright warm gold #f2d087
                    int x1 = left ? 0 : 3, x2 = left ? r.R - 3 : r.R;
                    int seg = r.Height / 4;
                    Rect rArrow = new() { L = x1, T = 6, R = x2, B = 6 + seg };
                    Rect rYu = new() { L = x1, T = r.Height / 2 - seg, R = x2, B = r.Height / 2 + 2 };
                    Rect rJian = new() { L = x1, T = r.Height / 2 - 2, R = x2, B = r.Height / 2 + seg };
                    DrawTextW(hdc, left ? "›" : "‹", -1, ref rArrow, 0x25); // DT_CENTER|DT_VCENTER|DT_SINGLELINE
                    DrawTextW(hdc, english ? "F" : "玉", -1, ref rYu, 0x25);
                    DrawTextW(hdc, english ? "9" : "简", -1, ref rJian, 0x25);
                    if (oldFont != 0) SelectObject(hdc, oldFont);
                    if (font != 0) DeleteObject(font);

                    DeleteObject(jade);
                    DeleteObject(gold);
                    DeleteObject(inner);
                    DeleteObject(bg);
                }
                EndPaint(hwnd, ref ps);
                return 0;
            }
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
            case 0x8007 when parent == 0: // Standalone has no game hotkey to reopen it.
                PostQuitMessage(0);
                return 0;
            case 0x8007: // In-game × only collapses. Keep the server and click session alive.
            case 0x8006: // F9 hotkey toggle
                if (userHidden)
                {
                    if (id == 0x8007) return 0;
                    userHidden = false;
                    if (Drawer.InDrawerMode) Drawer.ForceExpand(Environment.TickCount64);
                }
                else if (Drawer.InDrawerMode)
                {
                    if (pinned)
                    {
                        pinned = false;
                        wv_eval(view, "window.__yxSetPinned?.(false)");
                    }
                    if (id == 0x8006 || Drawer.TargetExpanded)
                        Drawer.ForceToggle(Environment.TickCount64);
                }
                else
                {
                    userHidden = true;
                }
                last = null;
                Follow(hwnd);
                return 0;
            case 0x2e0: last = null; lastTab = null; return 0;
            case 5:
                if (view != 0 && GetClientRect(hwnd, out var r)) wv_resize(view, r.Width, r.Height);
                return 0;
        }
        return DefWindowProcW(hwnd, id, w, l);
    }

    public static int Run(int pid, string url, string dir, Func<bool> stopped, EventWaitHandle? toggleEvent, bool useEnglish)
    {
        parent = pid;
        english = useEnglish;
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
                Brush = bgBrush, Cursor = LoadCursorW(0, 32649) // IDC_HAND
            };
            if (RegisterClassW(ref tabCls) == 0)
            {
                UnregisterClassW(name, inst);
                DeleteObject(bgBrush);
                return 1;
            }

            nint hwnd = CreateWindowExW(0x88, name, english ? "Yi Xian · Draw Predictor" : "弈仙牌 · 牌序玉简", 0x82000000, 0, 0, 376, 820, 0, 0, inst, 0);
            if (hwnd == 0)
            {
                UnregisterClassW(tabName, inst);
                UnregisterClassW(name, inst);
                DeleteObject(bgBrush);
                return 1;
            }
            mainHwnd = hwnd;
            // Non-layered topmost tool window (0x08000088 = WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST)
            // so DWM MPO never drops it over borderless / maximized windowed-fullscreen games.
            tabHwnd = CreateWindowExW(0x08000088, tabName, "", 0x80000000, 0, 0, 22, 116, 0, 0, inst, 0);

            using var cancel = new ManualResetEventSlim();
            var watcher = new Thread(() =>
            {
                while (!cancel.Wait(80))
                {
                    if (stopped()) { PostMessageW(hwnd, 0x10, 0, 0); break; }
                    if (toggleEvent != null && toggleEvent.WaitOne(0))
                        PostMessageW(hwnd, 0x8006, 0, 0);
                }
            })
            { IsBackground = true };
            watcher.Start();
            try
            {
                int result = wv_create(hwnd, url, profile.FullName, out view);
                if (result == -4 || stopped()) return 0;
                if (result < 0)
                {
                    MessageBoxW(0, english ? "Install the Microsoft Edge WebView2 Runtime (Evergreen x64) from Microsoft and restart the game." :
                        "无法启动牌序玉简。请从微软官网下载并安装 Microsoft Edge WebView2 Runtime（常青版 x64），然后重启游戏。", english ? "Draw Predictor" : "换牌概率推演", 0x30);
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
                mainHwnd = 0;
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
