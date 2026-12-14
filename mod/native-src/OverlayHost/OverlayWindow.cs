using System.Runtime.InteropServices;

namespace YxDraw;

internal static unsafe class OverlayWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int L,T,R,B; public int Width => R-L; public int Height => B-T; }
    [StructLayout(LayoutKind.Sequential)]
    struct Monitor { public int Size; public Rect Bounds,Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct Class
    {
        public uint Style;
        public delegate* unmanaged<nint,uint,nuint,nint,nint> Proc;
        public int ClassExtra,WindowExtra;
        public nint Instance,Icon,Cursor,Brush,Menu;
        public char* Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Message { public nint Hwnd; public uint Id; public nuint W; public nint L; public uint Time; public int X,Y,Private; }

    const string User = "user32", Shim = "YxWebView.dll";
    [DllImport(User)] static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("shcore")] static extern int GetDpiForMonitor(nint monitor,int kind,out uint x,out uint y);
    [DllImport(User)] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport(User)] static extern bool GetMonitorInfoW(nint monitor,ref Monitor info);
    [DllImport(User)] static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport(User)] static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport(User)] static extern bool EnumWindows(delegate* unmanaged<nint,nint,int> callback,nint arg);
    [DllImport(User)] static extern bool IsWindowVisible(nint hwnd);
    [DllImport(User)] static extern bool IsIconic(nint hwnd);
    [DllImport(User)] static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport(User)] static extern nint GetForegroundWindow();
    [DllImport(User)] static extern nint GetWindow(nint hwnd,uint cmd);
    [DllImport(User)] static extern int GetWindowTextW(nint hwnd,char* buffer,int len);
    [DllImport(User)] static extern int GetClassNameW(nint hwnd,char* buffer,int len);
    [DllImport(User)] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport(User)] static extern bool ShowWindow(nint hwnd,int cmd);
    [DllImport(User)] static extern ushort RegisterClassW(ref Class cls);
    [DllImport(User)] static extern bool UnregisterClassW(char* name,nint instance);
    [DllImport(User,CharSet=CharSet.Unicode)] static extern nint CreateWindowExW(uint ex,char* cls,string title,uint style,
        int x,int y,int width,int height,nint owner,nint menu,nint instance,nint param);
    [DllImport(User)] static extern bool DestroyWindow(nint hwnd);
    [DllImport(User)] static extern nint DefWindowProcW(nint hwnd,uint id,nuint w,nint l);
    [DllImport(User)] static extern nint LoadCursorW(nint instance,nint name);
    [DllImport(User)] static extern nuint SetTimer(nint hwnd,nuint id,uint interval,nint callback);
    [DllImport(User)] static extern bool KillTimer(nint hwnd,nuint id);
    [DllImport(User)] static extern int GetMessageW(out Message message,nint hwnd,uint min,uint max);
    [DllImport(User)] static extern bool TranslateMessage(ref Message message);
    [DllImport(User)] static extern nint DispatchMessageW(ref Message message);
    [DllImport(User)] static extern bool PostMessageW(nint hwnd,uint id,nuint w,nint l);
    [DllImport(User)] static extern void PostQuitMessage(int code);
    [DllImport(User,CharSet=CharSet.Unicode)] static extern int MessageBoxW(nint hwnd,string text,string title,uint type);
    [DllImport("kernel32")] static extern nint GetModuleHandleW(nint name);
    [DllImport("gdi32")] static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport(Shim,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wv_create(nint hwnd,string url,string dir,out nint handle);
    [DllImport(Shim)] static extern void wv_resize(nint handle,int width,int height);
    [DllImport(Shim)] static extern void wv_set_visible(nint handle,int visible);
    [DllImport(Shim)] static extern int wv_browser_pid(nint handle);
    [DllImport(Shim)] static extern void wv_drag(nint hwnd);
    [DllImport(Shim)] static extern void wv_destroy(nint handle);

    static nint view,game;
    static int parent,bestArea;
    static bool left,shown;
    static long inactive;
    static Rect gameRect;
    static (int X,int Y,int Width,int Height)? last;
    static int Pid(nint hwnd) { GetWindowThreadProcessId(hwnd,out int id); return id; }

    [UnmanagedCallersOnly]
    static int Visit(nint hwnd,nint arg)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || (parent != 0 && Pid(hwnd) != parent)) return 1;
        if (parent == 0)
        {
            char* buf = stackalloc char[256];
            string title = new(buf,0,GetWindowTextW(hwnd,buf,256));
            string cls = new(buf,0,GetClassNameW(hwnd,buf,256));
            if (cls != "YiXianPai" && title.Trim() is not ("弈仙牌" or "YiXianPai" or "Yi Xian" or "Yi Xian: The Cultivation Card Game")) return 1;
        }
        if (GetWindowRect(hwnd,out var r) && r.Width >= 300 && r.Height >= 240 && r.Width*r.Height > bestArea)
        {
            bestArea = r.Width*r.Height;
            game = hwnd;
            gameRect = r;
        }
        return 1;
    }

    static bool Foreground()
    {
        int owner = Pid(game), browser = wv_browser_pid(view);
        nint w = GetForegroundWindow();
        for (int depth=0; w != 0 && depth<32; depth++,w=GetWindow(w,4)) // GW_OWNER
        {
            int pid = Pid(w);
            if (pid != 0 && (pid == owner || pid == Environment.ProcessId || pid == browser)) return true;
        }
        return false;
    }

    static void Follow(nint hwnd)
    {
        game = 0;
        bestArea = 0;
        EnumWindows(&Visit,0);
        bool standalone = game == 0 && parent == 0;
        if (!standalone && (game == 0 || !Foreground()))
        {
            if (inactive == 0) inactive = Environment.TickCount64;
            if (shown && Environment.TickCount64-inactive >= 300)
            {
                SetWindowPos(hwnd,-2,0,0,0,0,0x13);
                ShowWindow(hwnd,0);
                wv_set_visible(view,0);
                shown = false;
                last = null;
            }
            return;
        }
        inactive = 0;
        var monitor = MonitorFromWindow(standalone ? hwnd : game,2);
        Monitor info = new() { Size=sizeof(Monitor) };
        if (!GetMonitorInfoW(monitor,ref info)) return;
        var work = info.Work;
        double scale = GetDpiForMonitor(monitor,0,out var dpi,out _) == 0 && dpi > 0 ? dpi/96d : 1;
        int width = Math.Min((int)Math.Round(376*scale),work.Width);
        int height = Math.Min(work.Height,standalone ? (int)(820*scale) : Math.Max((int)(440*scale),gameRect.Height));
        int right = gameRect.R+2, before = gameRect.L-width-2;
        bool fitsRight = right+width <= work.R, fitsLeft = before >= work.L;
        int x = standalone ? work.R-width-12 :
            left ? fitsLeft ? before : fitsRight ? right : gameRect.L :
            fitsRight ? right : fitsLeft ? before : gameRect.R-width;
        int y = standalone ? work.T+60 : gameRect.T;
        x = Math.Clamp(x,work.L,work.R-width);
        y = Math.Clamp(y,work.T,work.B-height);
        var pos = (x,y,width,height);
        if (pos == last && shown) return; // preserve a manual drag until the game moves
        if (SetWindowPos(hwnd,standalone ? -2 : -1,x,y,width,height,0x10)) last = pos;
        if (!shown)
        {
            wv_set_visible(view,1);
            ShowWindow(hwnd,4);
            shown = true;
        }
    }

    [UnmanagedCallersOnly]
    static nint WindowProc(nint hwnd,uint id,nuint w,nint l)
    {
        switch (id)
        {
            case 0x10: PostQuitMessage(0); return 0;
            case 0x113: if (view != 0) Follow(hwnd); return 0;
            case 0x8001: wv_drag(hwnd); return 0;
            case 0x8002: left = w != 0; last = null; return 0;
            case 0x2e0: last = null; return 0;
            case 5:
                if (view != 0 && GetClientRect(hwnd,out var r)) wv_resize(view,r.Width,r.Height);
                return 0;
        }
        return DefWindowProcW(hwnd,id,w,l);
    }

    public static int Run(int pid,string url,string dir,Func<bool> stopped)
    {
        parent = pid;
        SetProcessDpiAwarenessContext(-4);
        var profile = Directory.CreateDirectory(Path.Combine(dir,"webview2-userdata"));
        NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,Shim));
        fixed (char* name = "YxDrawPredictWindow")
        {
            Class cls = new() { Name=name, Proc=&WindowProc, Instance=GetModuleHandleW(0),
                Brush=CreateSolidBrush(0x16120e), Cursor=LoadCursorW(0,32512) };
            if (RegisterClassW(ref cls) == 0) return 1;
            nint hwnd = CreateWindowExW(0x88,name,"弈仙牌 · 牌序玉简",0x82000000,0,0,376,820,0,0,cls.Instance,0);
            if (hwnd == 0) return 1;
            using var cancel = new ManualResetEventSlim();
            var watcher = new Thread(() =>
            {
                while (!cancel.Wait(100))
                    if (stopped()) { PostMessageW(hwnd,0x10,0,0); break; }
            }) { IsBackground=true };
            watcher.Start();
            try
            {
                int result = wv_create(hwnd,url,profile.FullName,out view);
                if (result == -4 || stopped()) return 0;
                if (result < 0)
                {
                    MessageBoxW(0,"无法启动牌序玉简。请从微软官网下载并安装 Microsoft Edge WebView2 Runtime（常青版 x64），然后重启游戏。","换牌概率推演",0x30);
                    return 1;
                }
                Follow(hwnd);
                SetTimer(hwnd,1,100,0);
                while (GetMessageW(out var msg,0,0,0) > 0)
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
                KillTimer(hwnd,1);
                var handle = view;
                view = 0;
                wv_destroy(handle);
                DestroyWindow(hwnd);
                UnregisterClassW(name,cls.Instance);
                DeleteObject(cls.Brush);
            }
        }
    }
}
