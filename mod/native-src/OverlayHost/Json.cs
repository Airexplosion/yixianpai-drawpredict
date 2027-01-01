global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text;
global using static YxDraw.Json;
using System.Text.Encodings.Web;

namespace YxDraw;

internal static class Json
{
    public static string? Text(this JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static int? Number(this JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out int i) ? i : null;
    public static bool? Bool(this JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out bool b) ? b : null;
    public static int Int(this JsonNode? n, int fallback = 0) => n == null ? fallback :
        n.Number() ?? (int.TryParse(n.Text(), out var i) ? i : throw new InvalidDataException());
    public static JsonArray ArrayOf(IEnumerable<JsonNode?> nodes)
    {
        JsonArray a = [];
        foreach (var n in nodes) a.Add(n);
        return a;
    }
    public static JsonNode? Parse(ReadOnlySpan<byte> bytes) => JsonNode.Parse(bytes);
    public static byte[] Bytes(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            node.WriteTo(writer);
        return stream.ToArray();
    }
    public static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}

internal sealed class Files(string root)
{
    public string FileName(string name) => Path.Combine(root, name);
    public byte[]? Read(string name)
    {
        try
        {
            using var f = new FileStream(FileName(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var stream = new MemoryStream();
            f.CopyTo(stream);
            return stream.ToArray();
        }
        catch (FileNotFoundException) { return null; }
    }

    public static JsonNode? Decode(byte[]? bytes)
    {
        if (bytes == null) return null;
        ReadOnlySpan<byte> span = bytes;
        return Parse(span.StartsWith(Encoding.UTF8.Preamble) ? span[3..] : span);
    }

    public JsonNode? Load(string name) => Decode(Read(name));
    public void Write(string name, JsonNode value) => WriteBytes(name, Bytes(value));

    public void WriteBytes(string name, byte[] data, int retries = 5)
    {
        string tmp = FileName(Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(tmp, data);
            for (int i = 0; ; i++)
            {
                try { File.Move(tmp, FileName(name), true); return; }
                catch (Exception e) when (i < retries && e is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }
            }
        }
        finally { File.Delete(tmp); }
    }

    public void SaveLibrary(JsonArray? presets, JsonObject? routes)
    {
        byte[]? before = null;
        if (presets != null)
        {
            if (routes != null) before = Read("presets.json");
            Write("presets.json", presets);
        }
        if (routes == null) return;
        try { Write("routes.json", routes); }
        catch
        {
            if (presets != null)
            {
                if (before == null) File.Delete(FileName("presets.json"));
                else WriteBytes("presets.json", before);
            }
            throw;
        }
    }
}
