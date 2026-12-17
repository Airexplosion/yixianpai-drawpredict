namespace YxDraw;

internal sealed class Catalog
{
    public static readonly string[] Sects = ["cloud-spirit", "heptastar", "five-element", "duan-xuan"];
    static readonly string[] Jobs = ["elixirist", "fuluist", "musician", "painter", "formation-master", "plant-master", "fortune-teller"];
    static readonly string[] SectLabels = ["云灵剑宗", "七星阁", "五行道盟", "锻玄宗"];
    static readonly string[] JobLabels = ["炼丹师", "符咒师", "琴师", "画师", "阵法师", "灵植师", "命理师"];
    readonly JsonObject aliases = new()
    {
        ["金灵•巨鼎"]="金灵•巨鼎落", ["崩拳•绛龙"]="崩拳•降龙", ["万法归剑"]="万法归灵剑",
        ["凶象"]="凶相", ["落纸云烟"]="纸落云烟"
    };
    readonly JsonObject fallback;
    readonly Files files;
    readonly Dictionary<int,string> namesById = [];
    public bool English { get; }
    public string? Name(int id) => namesById.GetValueOrDefault(id);
    public string Key(string name)
    {
        name = name.Replace('·', '•');
        return aliases[name].Text() ?? name;
    }

    public Catalog(string mod, Files files, bool english = false)
    {
        this.files = files;
        English = english;
        var data = Files.Decode(File.ReadAllBytes(Path.Combine(mod, "data", "card_pool.json")))!;
        fallback = Build(data, null);
        // Generated rewards (including other side jobs) need not be in the two live piles.
        if (new Files(Path.Combine(mod, "data")).Load("card_id_map.json") is JsonObject names)
            foreach (var (key, value) in names)
                if (int.TryParse(key, out int id) && value.Text() is string name) namesById[id] = name;
    }

    JsonObject Build(JsonNode? data, Dictionary<string,List<JsonObject>>? season, JsonObject? names = null)
    {
        JsonArray Groups(string section, string[] ids, string[] labels)
        {
            JsonArray result = [];
            for (int i=0; i<ids.Length; i++)
            {
                string id = ids[i];
                JsonArray cards;
                if (season != null)
                    cards = ArrayOf(season[id].OrderBy(c => c["phase"].Int()).ThenBy(c => c["id"].Int()));
                else
                {
                    cards = (JsonArray)data![section]![id]!.DeepClone();
                    if (id == "five-element" && !cards.Any(c => c!["name"].Text() == "五行璞玉"))
                        cards.Add((JsonNode)new JsonObject { ["name"]="五行璞玉", ["category"]=id, ["phase"]=2,
                            ["kind"]="sect", ["initial_copies"]=0, ["in_initial_deck"]=false, ["conditional"]=true });
                    foreach (var c in cards)
                        if (c!["aliases"] is JsonArray list)
                            foreach (var a in list) aliases[a.Text()!] = c["name"].Text();
                }
                result.Add((JsonNode)new JsonObject { ["id"]=id, ["label"]=labels[i], ["cards"]=cards });
            }
            return result;
        }
        JsonObject result = new()
        {
            ["sects"]=Groups("sects", Sects, SectLabels), ["side_jobs"]=Groups("side_jobs", Jobs, JobLabels),
            ["phases"]=new JsonArray(1,2,3,4,5), ["phase_labels"]=new JsonArray("炼气期","筑基期","金丹期","元婴期","化神期"),
            ["special_cards"]=new JsonArray("练笔","以画入道","触类旁通","妙笔生花","五行璞玉","融汇宝珠","重宝现世","灵宠认主","秘术传承"),
            ["aliases"]=aliases.DeepClone()
        };
        if (season != null) result["season_live"] = true;
        if (English)
        {
            result["language"] = "en";
            result["english_names"] = names ?? new JsonObject();
        }
        return result;
    }

    public JsonObject Current()
    {
        try
        {
            if (files.Load("season_catalog.json") is not JsonArray { Count: >= 40 } rows) return fallback;
            var groups = Sects.Concat(Jobs).ToDictionary(k => k, _ => new List<JsonObject>());
            JsonObject names = new();
            foreach (var item in rows.OfType<JsonObject>())
            {
                if (item["phase"].Number() is not int p || p is < 1 or > 5 ||
                    item["id"].Number() is not int id || item["name"].Text() is not string name ||
                    item.ContainsKey("group") && item["group"].Number() == null ||
                    item.ContainsKey("initial_copies") && item["initial_copies"].Number() == null) return fallback;
                int g = item["group"].Int();
                var deck = item["deck"].Text();
                string[] keys = deck == "sect" ? Sects : deck == "side" ? Jobs : [];
                if (g < 1 || g > keys.Length) continue;
                string key = keys[g-1];
                groups[key].Add(new JsonObject { ["id"]=id, ["name"]=name, ["phase"]=p,
                    ["initial_copies"]=item["initial_copies"].Int(p==5 ? 6 : 8), ["in_initial_deck"]=true,
                    ["category"]=key, ["kind"]=deck=="sect" ? "sect" : "side-jobs" });
                if (English && item["name_en"].Text() is { Length: > 0 } en) names[Key(name)] = en;
            }
            if (groups.Values.Any(g => g.Count == 0)) return fallback;
            // A previous Chinese session may still be on disk until the first season export.
            if (English && names.Count == 0) return fallback;
            return Build(null, groups, names);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { return fallback; }
    }

    public JsonObject Enrich(JsonObject live)
    {
        if (!(live["connected"].Bool() ?? live.ContainsKey("card_probs"))) return new() { ["connected"]=false };
        var result = (JsonObject)live.DeepClone();
        var cards = result["card_probs"]!.AsArray();
        int phase = result["phase"].Int();
        HashSet<string> seen = [];
        foreach (var c in cards)
        {
            seen.Add(Key(c!["name"].Text()!));
            c["unlocked"] = true;
        }
        var ownedMap = live["owned_counts"] as JsonObject;
        void Append(JsonArray list, string? deck = null)
        {
            foreach (var row in list.OfType<JsonObject>())
            {
                if (!seen.Add(Key(row["name"].Text()!))) continue;
                var c = row.DeepClone();
                if (deck != null) c["deck"] = deck;
                int level = c["phase"].Int();
                bool unlocked = level <= phase;
                c["unlocked"] = unlocked;
                c["front_removed"] = 0;
                c["owned"] = ownedMap != null && c["id"].Number() is int oid ? ownedMap[oid.ToString()].Int() : 0;
                c["count_source"] = unlocked ? "exhausted" : "catalog";
                c["remaining"] = unlocked ? 0 : c["initial_copies"].Int(level >= 5 ? 6 : 8);
                c["order_prob"] = 0d;
                c["uniform_prob"] = 0d;
                c["delta"] = 0d;
                cards.Add(c);
            }
        }
        if (live["pool_catalog"] is JsonArray { Count: > 0 } pool) Append(pool);
        else
        {
            var cat = Current();
            foreach (var (field, section, deck) in new[] { ("sect_id","sects","sect"), ("career_id","side_jobs","side") })
            {
                int i = live[field].Int();
                var groups = cat[section]!.AsArray();
                if (i > 0 && i <= groups.Count) Append(groups[i-1]!["cards"]!.AsArray(), deck);
            }
        }
        var sorted = cards.OrderByDescending(c => c!["unlocked"].Bool()).ThenByDescending(c => c!["order_prob"]!.GetValue<double>())
            .ThenBy(c => c!["phase"].Int()).ToArray();
        cards.Clear();
        foreach (var c in sorted) cards.Add(c);
        result["connected"] = true;
        return result;
    }
}
