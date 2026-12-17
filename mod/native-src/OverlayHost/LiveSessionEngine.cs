namespace YxDraw;

internal sealed class LiveSessionEngine(Catalog catalog)
{
    Deck sect = new(), side = new();
    long begin;
    int round, phase, career, chances, sectId, oldSideMass, sideFloor = 1;
    bool first = true;
    Dictionary<int,int> lastCounts = [];
    string[] lastHand = [];
    public JsonObject Cached { get; private set; } = new() { ["connected"]=false };
    record Advice(int Id, string Name, double Target, double Current);

    // Compensated accumulation matches the floating point tie breaks of
    // the reference implementation when many small probabilities are added.
    static double Sum(IEnumerable<double> values)
    {
        double sum = 0, error = 0;
        foreach (double x in values)
        {
            double next = sum + x;
            error += Math.Abs(sum) >= Math.Abs(x) ? (sum - next) + x : (x - next) + sum;
            sum = next;
        }
        return sum + error;
    }

    public JsonObject Process(JsonObject raw, JsonArray targets)
    {
        if (raw["connected"].Bool() != true)
            return Cached = new JsonObject { ["connected"]=false };
        long ts = raw.ContainsKey("begin_ts") ? long.Parse(raw["begin_ts"]!.ToString()) : 0;
        int rnd = raw["round"].Int(1), level = Math.Clamp(raw["phase"].Int(1),1,5);
        int group = raw["sect_id"].Int(), job = raw["career_id"].Int();
        int replace = Math.Max(0, raw["replace_chance"].Int());
        bool reset = Cached["connected"].Bool() != true || ts != begin || sectId != group || rnd < round;
        bool switched = !reset && career != job;
        int floor = reset ? 1 : switched ? (career != 0 ? Math.Max(1,level-1) : 1) : sideFloor;

        JsonArray Rows(string key) => raw[key] == null ? [] : raw[key]!.AsArray();
        Dictionary<int,Card> meta = [];
        JsonArray pool = [];
        Dictionary<int,string> english = [];
        foreach (string field in new[] { "pool_catalog", "extra_meta" })
            foreach (var c in Rows(field).OfType<JsonObject>())
            {
                if (c["id"].Number() is not int id || id <= 0 || meta.ContainsKey(id) ||
                    c["name"].Text() is not { Length: > 0 } name ||
                    c["phase"].Number() is not int p || p is < 1 or > 5 ||
                    c["deck"].Text() is not string deck || deck is not ("side" or "sect")) continue;
                int copies = c.ContainsKey("initial_copies") ? c["initial_copies"].Number() ?? -1 : p == 5 ? 6 : 8;
                if (copies is < 0 or > 512) continue;
                if ((field == "extra_meta" && pool.Count != 0) || (deck == "side" && p < floor)) copies = 0;
                meta[id] = new(id, name, p, deck, copies);
                if (catalog.English && c["name_en"].Text() is string en) english[id] = en;
                if (field == "pool_catalog")
                {
                    var row = new JsonObject { ["id"]=id, ["name"]=name, ["phase"]=p,
                        ["deck"]=deck, ["initial_copies"]=copies };
                    if (english.TryGetValue(id,out var label)) row["name_en"] = label;
                    pool.Add(row);
                }
            }

        List<(int Id, string Name, int Copies)> hand = [];
        foreach (var h in Rows("hand_cards").OfType<JsonObject>())
            if (h["id"].Number() is int id && id > 0)
            {
                string name = h["name"].Text() is { Length: > 0 } nm ? nm : meta.GetValueOrDefault(id)?.Name ?? id.ToString();
                int copies = h.ContainsKey("copies") && h["copies"].Number() is int cp && cp is >= 1 and <= 16 ? cp : 1;
                if (catalog.English && h["name_en"].Text() is string en) english[id] = en;
                hand.Add((id, name, copies));
            }

        // Owned copies per BaseId across hand + board + jade bottle + dragging.
        // Fall back to summing hand card copies when older snapshots omit owned_counts.
        Dictionary<int,int> ownedById = [];
        if (raw.ContainsKey("owned_counts") && raw["owned_counts"] is JsonArray ownedRows)
        {
            foreach (var pair in ownedRows.OfType<JsonArray>())
                if (pair.Count == 2 && pair[0].Number() is int oid && oid > 0 && pair[1].Number() is int oc && oc > 0)
                    ownedById[oid] = Math.Clamp(oc, 0, 64);
        }
        else
        {
            foreach (var (id, _, copies) in hand)
                ownedById[id] = ownedById.GetValueOrDefault(id) + copies;
        }
        Dictionary<string,int> ownedByKey = [];
        foreach (var (oid, oc) in ownedById)
        {
            string? nm = meta.GetValueOrDefault(oid)?.Name ?? hand.FirstOrDefault(h => h.Id == oid).Name;
            if (!string.IsNullOrEmpty(nm))
            {
                string k = catalog.Key(nm);
                ownedByKey[k] = ownedByKey.GetValueOrDefault(k) + oc;
            }
        }

        Dictionary<int,int> sc = [], jc = [];
        HashSet<int> reported = [];
        foreach (var pair in Rows("counts").OfType<JsonArray>())
        {
            if (pair.Count != 2 || pair[0].Number() is not int id || pair[1].Number() is not int n ||
                !meta.TryGetValue(id, out var c) || c.Phase > level) continue;
            reported.Add(id);
            var counts = c.Deck == "sect" ? sc : jc;
            counts[id] = counts.GetValueOrDefault(id) + Math.Clamp(n,0,512);
        }
        int si = 0, ji = 0;
        foreach (var (id,c) in meta)
        {
            if (c.Phase > level) continue;
            bool isSide = c.Deck == "side";
            if (isSide) ji += c.Copies; else si += c.Copies;
            if (!reported.Contains(id))
                (isSide ? jc : sc)[id] = reset || (switched && isSide) ? c.Copies : lastCounts.GetValueOrDefault(id, c.Copies);
        }

        // Parse per-card desired target counts ("牌名" => 0 unlimited, "牌名*3" => 3 copies).
        Dictionary<string,int> quotaByKey = [];
        Dictionary<int,int> quotaById = [];
        foreach (var t in targets)
        {
            if (t == null) continue;
            if (t.Number() is int tid && tid > 0)
            {
                quotaById.TryAdd(tid, 0);
                continue;
            }
            var (baseName, wanted) = ShareCodec.ParseTarget(t.ToString());
            if (wanted < 0) wanted = 0;
            quotaByKey.TryAdd(catalog.Key(baseName), wanted);
        }
        foreach (var c in meta.Values)
            if (quotaByKey.TryGetValue(catalog.Key(c.Name), out int w))
                quotaById[c.Id] = w;

        // Active (unfulfilled) target IDs participate in draw-probability optimization.
        HashSet<int> activeTargetIds = [];
        bool hasAnyTarget = quotaByKey.Count > 0 || quotaById.Count > 0;
        bool hasUnfulfilledTarget = false;
        foreach (var (k, wanted) in quotaByKey)
        {
            int owned = ownedByKey.GetValueOrDefault(k);
            if (wanted == 0 || owned < wanted) hasUnfulfilledTarget = true;
        }
        foreach (var (tid, wanted) in quotaById)
        {
            int owned = ownedById.GetValueOrDefault(tid);
            if (wanted == 0 || owned < wanted)
            {
                activeTargetIds.Add(tid);
                hasUnfulfilledTarget = true;
            }
        }
        bool allFulfilled = hasAnyTarget && !hasUnfulfilledTarget;

        // Parse and validate the whole snapshot before committing transitions.
        bool newRound = !reset && rnd > round;
        bool bt = !reset && level > phase;
        bool mid = !(reset || newRound || bt);
        bool exchange = mid && replace < chances;
        if (reset)
        {
            sect = new();
            side = new();
            oldSideMass = 0;
        }
        if (reset || newRound) first = true;
        if (switched)
        {
            oldSideMass = side.Cumulative;
            side = new() { Cumulative = oldSideMass };
        }
        bool sf = sect.Sync(sc, bt, exchange, si, mid, false);
        bool jf = side.Sync(jc, bt, exchange, oldSideMass + ji, mid, true);
        var names = hand.Select(h => h.Name).ToArray();
        bool refund = mid && replace > chances && new[] {"练笔","融汇宝珠","玄冥之水","算无遗策"}
            .Any(n => lastHand.Count(x => x == n) > names.Count(x => x == n));
        if (exchange || sf || jf || refund) first = false;
        lastHand = names;
        lastCounts = new(sc);
        foreach (var (id,n) in jc) lastCounts[id] = n;
        (begin,round,phase,sectId,career,chances,sideFloor) = (ts,rnd,level,group,job,replace,floor);

        double sp = Deck.SectWeight(sect, side);
        var order = Deck.Predict(sect, side, meta, phase, first, true);
        var uniform = Deck.Predict(sect, side, meta, phase, first, false);
        var cards = ArrayOf(sc.Keys.Concat(jc.Keys).OrderByDescending(id => order.GetValueOrDefault(id))
            .ThenBy(id => meta[id].Name, StringComparer.Ordinal).Select(id =>
            {
                var c = meta[id];
                var d = c.Deck == "side" ? side : sect;
                double op = order.GetValueOrDefault(id), up = uniform.GetValueOrDefault(id);
                var row = new JsonObject { ["id"]=id, ["name"]=c.Name, ["phase"]=c.Phase, ["deck"]=c.Deck,
                    ["count_source"]=reported.Contains(id) ? "live" : "initial", ["remaining"]=d.Remaining.GetValueOrDefault(id),
                    ["owned"]=ownedById.GetValueOrDefault(id), ["front_removed"]=d.Front.GetValueOrDefault(id),
                    ["order_prob"]=op, ["uniform_prob"]=up, ["delta"]=op-up };
                if (english.TryGetValue(id,out var en)) row["name_en"] = en;
                return row;
            }));

        // Track minimum copy-tier per BaseId in hand (e.g., if hand has both Lv2 and Lv1, exchanging Lv1 drops owned by 1).
        Dictionary<int,int> minHandCopies = [];
        foreach (var (id, _, copies) in hand)
            minHandCopies[id] = minHandCopies.TryGetValue(id, out int prev) ? Math.Min(prev, copies) : copies;

        bool IsProtected(int id, string name)
        {
            string k = catalog.Key(name);
            bool isTarget = quotaById.TryGetValue(id, out int wanted);
            if (!isTarget) isTarget = quotaByKey.TryGetValue(k, out wanted);
            if (!isTarget) return false;
            if (wanted <= 0) return true; // unlimited target: always protect
            int owned = Math.Max(ownedById.GetValueOrDefault(id), ownedByKey.GetValueOrDefault(k));
            int cost = minHandCopies.GetValueOrDefault(id, 1);
            // Protect unless exchanging the smallest copy in hand still leaves >= wanted copies!
            return owned - cost < wanted;
        }

        List<Advice> rows = [];
        if (chances > 0 && order.Count != 0)
            foreach (var (id, name, _) in hand.DistinctBy(h => h.Id))
            {
                if (IsProtected(id, name)) continue;
                var c = meta.GetValueOrDefault(id);
                bool remove = c != null && c.Name is not ("练笔" or "以画入道" or "触类旁通" or "妙笔生花" or "融汇宝珠");
                var a = remove && c!.Deck == "sect" ? sect.Project(id,3) : sect;
                var b = remove && c!.Deck == "side" ? side.Project(id,2) : side;
                var law = Deck.Predict(a,b,meta,phase,first,true);
                rows.Add(new(id,name,Sum(law.Where(k => activeTargetIds.Contains(k.Key)).Select(k => k.Value)),
                    Sum(law.Where(k => meta[k.Key].Phase == phase).Select(k => k.Value))));
            }
        var advice = rows.OrderByDescending(r => r.Target).ThenByDescending(r => r.Current).ToArray();
        int reco = 0;
        if (advice.Length > 0)
        {
            if (hasUnfulfilledTarget)
            {
                if (advice[0].Target > 0) reco = advice[0].Id;
            }
            else if (phase >= 2 && advice.Length >= 2 && advice[0].Current > advice[^1].Current + 0.0005)
            {
                reco = advice[0].Id;
            }
        }

        JsonObject ownedJson = new();
        foreach (var (oid, oc) in ownedById.OrderBy(p => p.Key)) ownedJson[oid.ToString()] = oc;

        return Cached = new JsonObject
        {
            ["connected"]=true, ["sect_id"]=sectId, ["career_id"]=career, ["begin_ts"]=begin,
            ["round"]=round, ["phase"]=phase, ["replace_chance"]=chances, ["is_first_exchange"]=first,
            ["recommended_id"]=reco, ["all_targets_fulfilled"]=allFulfilled,
            ["sect_cumulative"]=sect.Cumulative, ["side_cumulative"]=side.Cumulative,
            ["sect_remaining"]=sect.Size, ["side_remaining"]=side.Size, ["sect_select_prob"]=sp,
            ["side_select_prob"]=side.Size > 0 ? 1-sp : 0,
            ["owned_counts"]=ownedJson,
            ["hand_cards"]=ArrayOf(hand.Select(h =>
            {
                var row = new JsonObject { ["id"]=h.Id, ["name"]=h.Name, ["copies"]=h.Copies };
                if (english.TryGetValue(h.Id,out var en)) row["name_en"] = en;
                return row;
            })),
            ["targets"]=ArrayOf(activeTargetIds.Order().Select(i => (JsonNode?)i)),
            ["hand_advice"]=ArrayOf(advice.Select(r => new JsonObject { ["out_id"]=r.Id, ["out_card"]=r.Name,
                ["target_probability"]=r.Target, ["current_phase_probability"]=r.Current, ["delta_vs_worst"]=r.Target-advice[^1].Target })),
            ["card_probs"]=cards, ["pool_catalog"]=pool
        };
    }
}
