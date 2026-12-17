using System.Diagnostics;
using System.Runtime.InteropServices;

namespace YxDraw;

internal static class Program
{
    [DllImport("kernel32")] static extern bool AttachConsole(uint pid);
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            string? Option(string flag)
            {
                int i = Array.IndexOf(args,flag);
                return i >= 0 ? args[i+1] : null;
            }
            bool headless = args.Contains("--headless");
            string mod = Path.GetFullPath(Option("--mod-dir") ?? Path.Combine(AppContext.BaseDirectory,".."));
            string dir = Path.GetFullPath(Option("--data-dir") ?? Environment.GetEnvironmentVariable("YXP_DRAW_DATA_DIR")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YxDrawPredict"));
            Directory.CreateDirectory(dir);
            var files = new Files(dir);
            int pid = int.Parse(Option("--parent-pid") ?? "0");
            int port = int.Parse(Option("--port") ?? "0");
            using var parent = pid == 0 ? null : Process.GetProcessById(pid);
            using var stop = new EventWaitHandle(false,EventResetMode.ManualReset,$@"Local\YxDrawPredictStop-{pid}-{Environment.ProcessId}");
            using var toggle = new EventWaitHandle(false,EventResetMode.AutoReset,$@"Local\YxDrawPredictToggle-{pid}-{Environment.ProcessId}");
            if (stop.WaitOne(0) || parent?.HasExited == true) return 0;
            bool english = args.Contains("--english");
            using var server = new HttpServer(new Api(files,new Catalog(mod,files,english)),port,mod);
            string url = server.Start();
            // A previous disable marker can still be present until the loader
            // delivers overlay_open's callback on the next game update.
            long startup = Environment.TickCount64;
            bool Stopped()
            {
                if (stop.WaitOne(0) || parent?.HasExited == true) return true;
                if (pid != 0 && Environment.TickCount64-startup < 1000) return false;
                try
                {
                    byte[]? raw = files.Read("live_raw.json");
                    if (raw == null) return false;
                    int start = raw.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
                    using var doc = JsonDocument.Parse(raw.AsMemory(start));
                    return doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("mod_disabled",out var flag) && flag.ValueKind == JsonValueKind.True;
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
            }
            if (headless)
            {
                AttachConsole(uint.MaxValue);
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
                Console.WriteLine(url);
                Console.Out.Flush();
                while (!stop.WaitOne(100) && !Stopped()) { }
                return 0;
            }
            return OverlayWindow.Run(pid,url+"overlay",dir,Stopped,toggle,english);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
