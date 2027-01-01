using static YxDraw.ShareCodec;

namespace YxDraw;

internal sealed class Api(Files files, Catalog catalog)
{
    readonly LiveSessionEngine live = new(catalog);
    readonly Planning planning = new(files,catalog);
    byte[]? lastRaw, lastTargets;
    int? written;
    string lastAutoKey = "";
    JsonArray Presets => files.Load("presets.json")?.AsArray() ?? [];
    JsonArray Targets => files.Load("live_targets.json")?.AsArray() ?? [];
    JsonObject PresetState() => new() { ["presets"]=Presets, ["active_targets"]=Targets };

    JsonObject Routes()
    {
        var raw = files.Load("routes.json");
        Require(raw == null || (raw is JsonObject && raw["routes"] is JsonArray), "本地路线文件格式无效");
        return new() { ["enabled"]=raw?["enabled"].Bool() ?? false, ["active_route"]=raw?["active_route"].Text() ?? "",
            ["routes"]=raw?["routes"]?.DeepClone() ?? new JsonArray() };
    }

    void ApplyAutoRoute(JsonObject raw)
    {
        if (raw["connected"].Bool() != true) { lastAutoKey = ""; return; }
        long ts = raw.ContainsKey("begin_ts") ? long.Parse(raw["begin_ts"]!.ToString()) : 0;
        int phase = Math.Clamp(raw["phase"].Int(1), 1, 5);
        string key = $"{ts}:{phase}";
        if (key == lastAutoKey) return;
        lastAutoKey = key;
        try
        {
            var rts = Routes();
            if (rts["enabled"].Bool() != true) return;
            string? activeName = rts["active_route"].Text();
            if (string.IsNullOrEmpty(activeName)) return;
            var route = rts["routes"]!.AsArray().OfType<JsonObject>()
                .FirstOrDefault(r => r["name"].Text() == activeName);
            string? stagePreset = route?["stages"]?[phase.ToString()].Text();
            if (string.IsNullOrEmpty(stagePreset)) return;
            if (stagePreset == Clear)
            {
                files.Write("live_targets.json", new JsonArray());
                return;
            }
            var preset = Presets.OfType<JsonObject>().FirstOrDefault(p => p["name"].Text() == stagePreset);
            if (preset?["cards"] is JsonArray cards)
                files.Write("live_targets.json", cards.DeepClone());
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    public void SyncBackground()
    {
        try
        {
            var rawBytes = files.Read("live_raw.json");
            if (rawBytes == null) return;
            if (rawBytes.AsSpan().SequenceEqual(lastRaw)) planning.Receive();
            var targetBytes = files.Read("live_targets.json");
            if (written != null && rawBytes.AsSpan().SequenceEqual(lastRaw) && targetBytes.AsSpan().SequenceEqual(lastTargets))
                return;
            Live();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }

    JsonObject Live()
    {
        for (int i=0; i<2; i++)
        {
            try
            {
                var rawBytes = files.Read("live_raw.json");
                if (rawBytes == null) break;
                var targetBytes = files.Read("live_targets.json");
                bool rawChanged = !rawBytes.AsSpan().SequenceEqual(lastRaw);
                if (rawChanged || !targetBytes.AsSpan().SequenceEqual(lastTargets))
                {
                    var raw = Files.Decode(rawBytes)?.AsObject();
                    if (raw == null || raw["connected"].Bool() == null) throw new InvalidDataException();
                    if (rawChanged)
                    {
                        ApplyAutoRoute(raw);
                        planning.Bind(raw);
                        targetBytes = files.Read("live_targets.json");
                    }
                    var targets = raw["connected"].Bool() == true ? Files.Decode(targetBytes)?.AsArray() ?? [] : [];
                    live.Process(raw, targets, rawChanged);
                    lastRaw = rawBytes;
                    lastTargets = targetBytes;
                    planning.Publish(targets);
                }
                int reco = live.Cached["recommended_id"].Int();
                if (reco != written)
                {
                    try { files.Write("live_reco.txt", reco); written = reco; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                return catalog.Enrich(live.Cached);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (i == 0) Thread.Sleep(20);
                else return catalog.Enrich(live.Cached);
            }
        }
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(files.FileName("live_state.json")) < TimeSpan.FromSeconds(15))
                return catalog.Enrich(files.Load("live_state.json")!.AsObject());
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return new() { ["connected"]=false };
    }

    JsonObject ChangePreset(JsonObject data)
    {
        string name = Name(data["name"], "预设");
        var state = PresetState();
        var ps = state["presets"]!.AsArray();
        var old = ps.FirstOrDefault(p => p!["name"].Text() == name);
        Require(old?["builtin"].Bool() != true, "内置预设无法修改，请另存新名");
        JsonObject? changed = null;
        switch (data["action"].Text())
        {
            case "save":
                Require(name != Clear, "此名称已用于清空目标");
                string sect = Sect(data["sect"]);
                var cards = Selection(data["cards"]);
                Require(cards.Count > 0, "请先标记目标牌");
                JsonObject item = new() { ["name"]=name, ["sect"]=sect, ["cards"]=cards };
                if (old == null) ps.Add((JsonNode)item);
                else ps[ps.IndexOf(old)] = item;
                break;
            case "delete":
                Require(old != null, "未找到预设");
                var bindings = Routes();
                foreach (var route in bindings["routes"]!.AsArray())
                {
                    var stages = route!["stages"]!.AsObject();
                    foreach (string k in stages.Select(p => p.Key).ToArray())
                        if (stages[k].Text() == name)
                        {
                            stages[k] = "";
                            changed = bindings;
                        }
                }
                ps.Remove(old);
                break;
            default: throw new ArgumentException("预设操作无效");
        }
        files.SaveLibrary(ps, changed);
        if (changed != null) state["routes"] = changed;
        state["ok"] = true;
        return state;
    }

    JsonObject ChangeRoute(JsonObject data)
    {
        var state = Routes();
        var routes = state["routes"]!.AsArray();
        string? name = data["name"].Text()?.Trim();
        var old = routes.FirstOrDefault(r => r!["name"].Text() == name);
        switch (data["action"].Text())
        {
            case "toggle":
                state["enabled"] = data["enabled"].Bool() ?? throw new ArgumentException("自动开关 需要布尔值");
                break;
            case "select":
                Require(name != null,"路线名无效");
                Require(name == "" || old != null, "未找到路线");
                state["active_route"] = name;
                break;
            case "save":
                name = Name(data["name"],"路线");
                Require(name != Clear, "此名称已用于清空目标");
                string sect = data["sect"] == null ? "" : Sect(data["sect"],true);
                Require(data["stages"] is JsonObject, "阶段映射无效");
                var raw = data["stages"]!.AsObject();
                JsonObject stages = new();
                foreach (var key in Stages)
                {
                    string? s = raw.ContainsKey(key) ? raw[key].Text() : "";
                    Require(s != null && s.EnumerateRunes().Count() <= 32, $"第 {key} 境预设名无效");
                    stages[key] = s.Trim();
                }
                JsonObject item = new() { ["name"]=name, ["sect"]=sect, ["stages"]=stages };
                if (old == null) routes.Add((JsonNode)item);
                else routes[routes.IndexOf(old)] = item;
                state["active_route"] = name;
                break;
            case "delete":
                Require(!string.IsNullOrEmpty(name), "请提供路线名");
                Require(old != null,"未找到路线");
                routes.Remove(old);
                if (state["active_route"].Text() == name)
                {
                    state["active_route"] = routes.Count > 0 ? routes[0]!["name"].Text() : "";
                    if (routes.Count == 0) state["enabled"] = false;
                }
                break;
            default: throw new ArgumentException("路线操作无效");
        }
        files.Write("routes.json",state);
        state["ok"] = true;
        return state;
    }

    JsonArray TargetNames()
    {
        var cards = Selection(Targets,true);
        Require(cards.Count > 0, "请先标记目标牌");
        if (!cards.Any(c => c.Number() != null)) return cards;
        Dictionary<int,string> names = [];
        if (files.Load("card_id_map.json") is JsonObject map)
            foreach (var (key,n) in map)
                if (int.TryParse(key,out int id) && n.Text() is string name) names[id]=name;
        void Remember(JsonArray rows)
        {
            foreach (var row in rows)
                if (row!["id"].Number() is int id) names[id] = row["name"].Text()!;
        }
        var cat = catalog.Current();
        foreach (var key in new[] {"sects","side_jobs"})
            foreach (var g in cat[key]!.AsArray()) Remember(g!["cards"]!.AsArray());
        foreach (var key in new[] {"pool_catalog","card_probs"})
            if (live.Cached[key] is JsonArray rows) Remember(rows);
        for (int i=0; i<cards.Count; i++)
            if (cards[i].Number() is int id)
            {
                Require(names.TryGetValue(id,out var name), "部分目标编号无法识别，请在对局中重新标星");
                cards[i] = name;
            }
        return cards;
    }

    JsonObject Export(JsonObject data)
    {
        var name = data["name"].Text();
        IEnumerable<JsonNode?> ps = Presets, rs = [];
        switch (data["scope"].Text())
        {
            case "preset":
                ps = ps.Where(p => p!["name"].Text() == name);
                Require(ps.Any(),"未找到预设");
                break;
            case "route":
                rs = Routes()["routes"]!.AsArray().Where(r => r!["name"].Text() == name).ToArray();
                Require(rs.Any(),"未找到路线");
                var refs = Stages.Select(k => rs.First()!["stages"]![k].Text()).ToHashSet();
                ps = ps.Where(p => refs.Contains(p!["name"].Text()));
                break;
            case "targets":
                int index = live.Cached["sect_id"].Int()-1;
                string sect = Catalog.Sects[index >= 0 && index < Catalog.Sects.Length ? index : 0];
                ps = [new JsonObject { ["name"]=data.ContainsKey("name") ? name : "当前目标",
                    ["sect"]=data.ContainsKey("sect") ? data["sect"].Text() : sect, ["cards"]=TargetNames() }];
                break;
            case "all": rs = Routes()["routes"]!.AsArray(); break;
            default: throw new ArgumentException("请选择有效的导出范围");
        }
        return Encode(ps,rs);
    }

    JsonObject Import(JsonObject data)
    {
        bool overwrite = !data.ContainsKey("overwrite") || (data["overwrite"].Bool() ?? throw new ArgumentException("同名覆盖 需要布尔值"));
        var (ps,rs) = Decode(data["code"]);
        int Merge(JsonArray dest, JsonArray src)
        {
            var names = new Dictionary<string,int>();
            for (int i=0; i<dest.Count; i++)
                Require(names.TryAdd(dest[i]!["name"].Text()!, i), "本地存在重名记录，请先检查存档");
            int count = 0;
            foreach (var item in src)
            {
                if (names.TryGetValue(item!["name"].Text()!, out int i))
                {
                    if (!overwrite || dest[i]!["builtin"].Bool() == true) continue;
                    dest[i] = item.DeepClone();
                }
                else dest.Add(item.DeepClone());
                count++;
            }
            return count;
        }
        var presets = Presets;
        var state = Routes();
        int np = Merge(presets,ps), nr = Merge(state["routes"]!.AsArray(),rs);
        files.SaveLibrary(np > 0 ? presets : null, nr > 0 ? state : null);
        return new() { ["ok"]=true, ["imported_presets"]=np, ["imported_routes"]=nr, ["presets"]=presets, ["routes"]=state };
    }

    public JsonNode? Get(string path) => path switch
    {
        "/api/catalog" => catalog.Current(), "/api/live" => Live(), "/api/presets" => PresetState(),
        "/api/overlay" => new JsonObject { ["live"]=Live(), ["active_targets"]=Targets, ["planning"]=planning.Enabled },
        "/api/live-targets" => Targets, "/api/routes" => Routes(), _ => null
    };

    JsonObject SaveTargets(JsonNode? data)
    {
        var targets = Selection(data,true);
        files.Write("live_targets.json", targets);
        Live();
        return new JsonObject { ["ok"]=true, ["count"]=targets.Count };
    }

    public JsonNode? Post(string path, JsonNode? data)
    {
        JsonObject Object(string error) => data as JsonObject ?? throw new ArgumentException(error);
        if (path is "/api/planning" or "/api/plan-target" or "/api/live-targets") SyncBackground();
        switch (path)
        {
            case "/api/planning":
                bool enabled = Object("开关无效")["enabled"].Bool() ?? throw new ArgumentException("开关无效");
                planning.SetEnabled(enabled);
                planning.Bind(files.Load("live_raw.json")?.AsObject() ?? new());
                planning.Publish(Targets);
                return new JsonObject { ["enabled"]=enabled };
            case "/api/plan-target":
                var edit = Object("牌名无效");
                string name = edit["name"].Text() ?? "";
                int count = edit["count"].Number() ?? -2;
                Require(count is >= -1 and <= MaxQuota && !string.IsNullOrWhiteSpace(name) && !name.Contains('*'), "牌名无效");
                var selection = Targets;
                planning.Edit(selection, edit["id"].Int(), name, count < 0 ? null : count);
                return SaveTargets(selection);
            case "/api/presets": return ChangePreset(Object("预设需要 JSON 对象"));
            case "/api/routes": return ChangeRoute(Object("路线需要 JSON 对象"));
            case "/api/share/export": return Export(Object("导出参数无效"));
            case "/api/share/import": return Import(Object("导入参数无效"));
            case "/api/live-targets": return SaveTargets(data);
            default: return null;
        }
    }
}
