using System.IO.Compression;
using System.Globalization;

namespace YxDraw;

internal static class ShareCodec
{
    const int Limit = 128 * 1024;
    public static readonly string[] Stages = ["1","2","3","4","5"];
    public const string Clear = "__clear__";

    static bool Printable(Rune r) => r.Value == 32 || Rune.GetUnicodeCategory(r) is not
        (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or
        UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator or
        UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    public static string Name(JsonNode? value, string? label = null)
    {
        string? s = value.Text();
        Require(s != null && s.EnumerateRunes().All(Printable) && s.Trim().EnumerateRunes().Count() is >= 1 and <= 24 &&
                (label != null || (s == s.Trim() && s != Clear)),
            label == null ? "名称须为 1 至 24 个可打印字符" : label + "名须为 1 至 24 字");
        return s.Trim();
    }

    public static string Sect(JsonNode? value, bool optional = false)
    {
        string? s = value.Text();
        Require(s != null && (optional && s == "" || Catalog.Sects.Contains(s)), "请选择有效的门派");
        return s;
    }

    public const int MaxQuota = 16;

    public static (string Name, int Wanted) ParseTarget(string raw)
    {
        int star = raw.IndexOf('*');
        if (star < 0) return (raw, 0);
        string name = raw[..star], suffix = raw[(star + 1)..];
        if (name.Length > 0 && suffix.Length is >= 1 and <= 2 &&
            suffix[0] != '0' && suffix.All(char.IsAsciiDigit) &&
            int.TryParse(suffix, out int n) && n is >= 1 and <= MaxQuota)
            return (name, n);
        return (raw, -1);
    }

    public static JsonArray Selection(JsonNode? value, bool allowIds = false)
    {
        Require(value is JsonArray { Count: <= 512 }, "请提交目标牌列表");
        HashSet<string> names = [];
        HashSet<int> ids = [];
        JsonArray result = [];
        foreach (var item in value.AsArray())
        {
            if (allowIds && item.Number() is int id && id > 0)
            {
                if (ids.Add(id)) result.Add((JsonNode)id);
                continue;
            }
            string? s = item.Text();
            Require(!string.IsNullOrWhiteSpace(s) && s.EnumerateRunes().Count() <= 64 &&
                s.EnumerateRunes().All(Printable) && !s.Contains('"') && !s.Contains('\\'), "牌名无效");
            var (baseName, wanted) = ParseTarget(s);
            Require(wanted >= 0 && !string.IsNullOrWhiteSpace(baseName) && !baseName.Contains('*'), "牌名无效");
            if (names.Add(baseName)) result.Add((JsonNode)(wanted > 0 ? $"{baseName}*{wanted}" : baseName));
        }
        return result;
    }

    public static (JsonArray Presets, JsonArray Routes) Validate(JsonNode? payload)
    {
        Require(payload is JsonObject { Count: 3 } && payload["v"].Number() == 1 &&
            payload.AsObject().ContainsKey("p") && payload.AsObject().ContainsKey("r"), "分享码版本或结构无效");
        Require(payload["p"] is JsonArray && payload["r"] is JsonArray, "预设和路线须为列表");
        HashSet<string> presets = [], routes = [];
        JsonArray ps = [], rs = [];
        foreach (var row in payload["p"]!.AsArray())
        {
            Require(row is JsonArray { Count: 3 }, "预设格式无效");
            string name = Name(row[0]), sect = Sect(row[1]);
            Require(presets.Add(name), "分享码含同名预设");
            var cards = Selection(row[2]);
            Require(cards.Count > 0, "预设至少需要一张牌");
            ps.Add((JsonNode)new JsonObject { ["name"]=name, ["sect"]=sect, ["cards"]=cards });
        }
        foreach (var row in payload["r"]!.AsArray())
        {
            Require(row is JsonArray { Count: 3 }, "路线格式无效");
            string name = Name(row[0]), sect = Sect(row[1], true);
            Require(routes.Add(name), "分享码含同名路线");
            Require(row[2] is JsonArray { Count: 5 }, "路线必须包含五个境界");
            JsonObject stages = new();
            for (int i=0; i<5; i++)
            {
                string? stage = row[2]![i].Text();
                Require(stage != null && (stage is "" or Clear || presets.Contains(stage)), "路线绑定无效，请检查引用的预设是否齐全");
                stages[Stages[i]] = stage;
            }
            rs.Add((JsonNode)new JsonObject { ["name"]=name, ["sect"]=sect, ["stages"]=stages });
        }
        return (ps,rs);
    }

    static string Token(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');

    // Match compact ensure_ascii=False output, including supplementary characters.
    // All strings have passed Printable, so only quotes and backslashes need escaping.
    static void WriteRows(Utf8JsonWriter writer, string field, JsonArray rows)
    {
        void StringValue(JsonNode? value)
        {
            string s = value.Text()!.Replace("\\","\\\\").Replace("\"","\\\"");
            writer.WriteRawValue("\"" + s + "\"");
        }
        writer.WriteStartArray(field);
        foreach (var row in rows)
        {
            writer.WriteStartArray();
            StringValue(row![0]);
            StringValue(row[1]);
            writer.WriteStartArray();
            foreach (var value in row[2]!.AsArray()) StringValue(value);
            writer.WriteEndArray();
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }

    public static JsonObject Encode(IEnumerable<JsonNode?> presets, IEnumerable<JsonNode?> routes)
    {
        var ps = ArrayOf(presets.Select(p => new JsonArray(p!["name"].Text(), p["sect"].Text(), p["cards"]?.DeepClone())));
        var rs = ArrayOf(routes.Select(r => new JsonArray(r!["name"].Text(), r["sect"].Text() ?? "",
            ArrayOf(Stages.Select(key => (JsonNode)(r["stages"]![key].Text() ?? ""))))));
        JsonObject payload = new() { ["v"]=1, ["p"]=ps, ["r"]=rs };
        Validate(payload);
        using var raw = new MemoryStream();
        using (var writer = new Utf8JsonWriter(raw))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v",1);
            WriteRows(writer,"p",ps);
            WriteRows(writer,"r",rs);
            writer.WriteEndObject();
        }
        Require(raw.Length <= Limit, "内容超过 128 KiB，请分批导出");
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize, true))
            z.Write(raw.GetBuffer(),0,(int)raw.Length);
        return new() { ["ok"]=true, ["code"]="YXP1:" + Token(output.ToArray()), ["preset_count"]=ps.Count, ["route_count"]=rs.Count };
    }

    // ZLibStream may buffer beyond the stream terminator or accept premature EOF.
    // Supply one byte per refill and fail on any request past the checksum.
    sealed class StrictInput(byte[] bytes) : MemoryStream(bytes, false)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            Position == Length ? throw new EndOfStreamException() : base.Read(buffer, offset, Math.Min(count,1));
        public override int Read(Span<byte> buffer) =>
            Position == Length ? throw new EndOfStreamException() : base.Read(buffer[..Math.Min(buffer.Length,1)]);
    }

    public static (JsonArray,JsonArray) Decode(JsonNode? value)
    {
        var code = value.Text()?.Trim();
        Require(code != null && code.StartsWith("YXP1:",StringComparison.Ordinal), "分享码须以 YXP1: 开头");
        string padded = code[5..], token = padded.TrimEnd('=');
        Require(token.Length > 0 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
            padded.Length - token.Length <= 2 && (token == padded || padded.Length % 4 == 0), "分享码字符或填充无效");
        JsonNode? payload;
        const string message = "分享码损坏、不完整或超过 128 KiB";
        try
        {
            byte[] compressed = Convert.FromBase64String(token.Replace('-','+').Replace('_','/') + new string('=', (4-token.Length%4)%4));
            Require(Token(compressed) == token, message);
            using var input = new StrictInput(compressed);
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            byte[] raw = new byte[Limit+1];
            int n = z.ReadAtLeast(raw, raw.Length, false);
            Require(n <= Limit && input.Position == input.Length, message);
            payload = Parse(raw.AsSpan(0,n));
        }
        catch (Exception e) when (e is FormatException or IOException or InvalidDataException or JsonException)
        { throw new ArgumentException(message); }
        return Validate(payload);
    }
}
