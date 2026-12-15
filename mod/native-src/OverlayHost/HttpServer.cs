using System.Net;
using System.Net.Sockets;

namespace YxDraw;

internal sealed class HttpServer(Api api, int port, string mod) : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, port);
    readonly byte[] html = File.ReadAllBytes(Path.Combine(mod,"assets","overlay.html"));
    readonly Lock gate = new();
    readonly CancellationTokenSource bgCts = new();
    string authority = "";

    public string Start()
    {
        listener.Start();
        authority = listener.LocalEndpoint.ToString()!;
        _ = Accept();
        _ = SyncLoop();
        return "http://" + authority + "/";
    }

    async Task SyncLoop()
    {
        try
        {
            while (!bgCts.IsCancellationRequested)
            {
                lock (gate) api.SyncBackground();
                await Task.Delay(200, bgCts.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task Accept()
    {
        try
        {
            while (true)
            {
                var socket = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => Handle(socket));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    void Handle(TcpClient client)
    {
        using (client)
        try
        {
            client.ReceiveTimeout = client.SendTimeout = 5000;
            using var stream = client.GetStream();
            using var input = new BufferedStream(stream,8192);
            void Send(int status, byte[] body, string mime = "application/json")
            {
                string reason = status switch { 200=>"OK",400=>"Bad Request",404=>"Not Found",_=>"Internal Server Error" };
                stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: {mime}; charset=utf-8\r\n" +
                    $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
                stream.Write(body);
            }
            void Error(int status, string text) => Send(status, Bytes(new JsonObject { ["error"]=text }));
            bool post = false;
            try
            {
                int budget = 16384;
                string Line()
                {
                    StringBuilder s = new();
                    while (--budget >= 0)
                    {
                        int b = input.ReadByte();
                        if (b < 0) throw new EndOfStreamException();
                        if (b == 10) return s.ToString().TrimEnd('\r');
                        s.Append((char)b);
                    }
                    throw new ArgumentException("请求头过大");
                }
                var request = Line().Split(' ');
                Require(request.Length == 3, "请求格式无效");
                string path = request[1].Split('?')[0];
                post = request[0] == "POST";
                Dictionary<string,string> headers = new(StringComparer.OrdinalIgnoreCase);
                string line;
                while ((line = Line()).Length != 0)
                {
                    int pos = line.IndexOf(':');
                    Require(pos > 0 && headers.TryAdd(line[..pos],line[(pos+1)..].Trim()), "请求头无效");
                }
                Require(!headers.ContainsKey("Transfer-Encoding"),"请求格式无效");
                Require(long.TryParse(headers.GetValueOrDefault("Content-Length","0"),out long size) && size >= 0,"请求体为空或过大");
                if (headers.GetValueOrDefault("Expect") == "100-continue") stream.Write("HTTP/1.1 100 Continue\r\n\r\n"u8);
                int limit = path == "/api/share/import" ? 192*1024 : 64*1024;
                if (size > limit || post && size == 0)
                {
                    byte[] chunk = new byte[65536];
                    for (long left = Math.Min(size,2*1024*1024); left > 0;)
                    {
                        int read = input.Read(chunk,0,(int)Math.Min(left,chunk.Length));
                        if (read == 0) break;
                        left -= read;
                    }
                    Error(400,"请求体为空或过大");
                    return;
                }
                byte[] body = new byte[size];
                input.ReadExactly(body);
                Require(headers.GetValueOrDefault("Host",authority) == authority &&
                    headers.GetValueOrDefault("Origin","http://"+authority) == "http://"+authority, "请求来源无效");
                if (request[0] == "GET" && path is "/" or "/overlay")
                {
                    Send(200,html,"text/html");
                    return;
                }
                var data = post ? Parse(body) : null;
                byte[]? response;
                lock (gate)
                {
                    var result = post ? api.Post(path,data) : request[0] == "GET" ? api.Get(path) : null;
                    response = result == null ? null : Bytes(result);
                }
                if (response == null) Error(404,"路径不存在");
                else Send(200,response);
            }
            catch (ArgumentException e) when (post) { Error(400,e.Message); }
            catch (Exception e) when (post && e is JsonException or InvalidOperationException or FormatException)
            { Error(400,"请求格式无效，请检查分享码"); }
            catch (Exception) { Error(500,post ? "写入失败，请检查数据目录" : "无法读取预设或目标文件"); }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        bgCts.Cancel();
        listener.Stop();
        bgCts.Dispose();
    }
}
