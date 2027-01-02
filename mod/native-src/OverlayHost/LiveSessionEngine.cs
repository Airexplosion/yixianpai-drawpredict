namespace YxDraw;

internal sealed class LiveSessionEngine(Catalog catalog)
{
    Deck sect = new(), side = new();
    ExchangeHistory? history;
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

    public JsonObject Process(JsonObject raw, JsonArray targets, bool rawChanged = true)
    {
        if (raw["connected"].Bool() != true)
            return Cached = new JsonObject { ["connected"]=false };
        long ts = raw.ContainsKey("begin_ts") ? long.Parse(raw["begin_ts"]!.ToString()) : 0;
        int rnd = raw["round"].Int(1), level = Math.Clamp(raw["phase"].Int(1),1,5);
        int group = raw["sect_id"].Int(), job = raw["career_id"].Int();
        int replace = Math.Max(0, raw["replace_chance"].Int());
        bool orderedEvents = raw["exchanges"].Number() != null;
        bool reset = orderedEvents != (history != null) || Cached["connected"].Bool() != true || ts != begin || sectId != group || rnd < round;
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
                    pool.Add((JsonNode)row);
                }
            }

        List<HandCard> hand = [];
        foreach (var h in Rows("hand_cards").OfType<JsonObject>())
            if (h["id"].Number() is int id && id > 0)
            {
                string name = h["name"].Text() is { Length: > 0 } nm ? nm : meta.GetValueOrDefault(id)?.Name ?? id.ToString();
                int copies = h.ContainsKey("copies") && h["copies"].Number() is int cp && cp is >= 1 and <= 16 ? cp : 1;
                if (catalog.English && h["name_en"].Text() is string en) english[id] = en;
                if (orderedEvents && name == id.ToString()) name = catalog.Name(id) ?? name;
                hand.Add(new(id,name,copies,h["raw_id"].Int(id),h["level"].Int(1),h["exchangeable"].Bool() != false));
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
            foreach (var h in hand)
                ownedById[h.Id] = ownedById.GetValueOrDefault(h.Id) + h.Copies;
        }
        Dictionary<string,int> ownedByKey = [];
        foreach (var (oid, oc) in ownedById)
        {
            string? nm = meta.GetValueOrDefault(oid)?.Name ?? hand.FirstOrDefault(h => h.Id == oid).Name ?? catalog.Name(oid);
            if (!string.IsNullOrEmpty(nm))
            {
                string k = catalog.Key(nm);
                ownedByKey[k] = ownedByKey.GetValueOrDefault(k) + oc;
            }
        }

        // v48 Section 3 Step 7 甲: held slots in hand + board + dragging (excluding jade bottle).
        Dictionary<int,int> heldSlots = [];
        if (raw.ContainsKey("held_slots") && raw["held_slots"] is JsonArray heldRows)
        {
            foreach (var pair in heldRows.OfType<JsonArray>())
                if (pair.Count == 2 && pair[0].Number() is int hid && hid > 0 && pair[1].Number() is int hc && hc > 0)
                    heldSlots[hid] = Math.Clamp(hc, 0, 64);
        }
        else
        {
            foreach (var h in hand)
                heldSlots[h.Id] = heldSlots.GetValueOrDefault(h.Id) + 1;
        }
        var currentHeldIds = heldSlots.Keys.ToHashSet();
        int dualStudy = Math.Max(0, raw["dual_study_count"].Int());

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
        if (reset)
        {
            sect = new();
            side = new();
            oldSideMass = 0;
            history = orderedEvents ? new ExchangeHistory([sect,side],catalog) : null;
        }
        Deck[] decks = [sect,side];
        bool firstEx = raw["exchanges"].Int() == 0;
        bool firstPile = firstEx || reset || rnd != round || history == null ? firstEx : history.FirstPileDraw;
        var state = new ExchangeState(raw,replace,firstEx,firstPile);
        if (history != null)
        {
            if (rawChanged || reset) history.Sync(raw,meta,pool,hand,[sc,jc],level,rnd,switched,state,heldSlots,dualStudy);
            state.FirstPileDraw = firstEx ? true : history.FirstPileDraw;
            first = state.FirstExchange;
        }
        else
        {
            // Older recordings provide only counts. Keep their original inference
            // and the Python research model's interpretation of count drops.
            bool newRound = !reset && rnd > round;
            bool bt = !reset && level > phase;
            bool mid = !(reset || newRound || bt);
            bool exchange = mid && replace < chances;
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
        }
        lastCounts = new(sc);
        foreach (var (id,n) in jc) lastCounts[id] = n;
        (begin,round,phase,sectId,career,chances,sideFloor) = (ts,rnd,level,group,job,replace,floor);

        var options = state.Options(meta,phase,outCard:null,heldIds:currentHeldIds,dualStudy:dualStudy);
        double sp = history != null ? DrawOrder.SectWeight(decks,options) : Deck.SectWeight(sect,side);
        var order = history?.Order.Predict(decks,options) ?? Deck.Predict(sect,side,meta,phase,first,true);
        var uniform = history?.Order.Predict(decks,options,true) ?? Deck.Predict(sect,side,meta,phase,first,false);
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

        bool IsProtected(HandCard card)
        {
            string k = catalog.Key(card.Name);
            if (!quotaById.TryGetValue(card.Id, out int wanted) && !quotaByKey.TryGetValue(k, out wanted)) return false;
            int owned = Math.Max(ownedById.GetValueOrDefault(card.Id), ownedByKey.GetValueOrDefault(k));
            return wanted <= 0 || owned - card.Copies < wanted;
        }

        bool Wanted(int id)
        {
            if (activeTargetIds.Contains(id)) return true;
            var name = meta.GetValueOrDefault(id)?.Name ?? history?.Added.GetValueOrDefault(id)?.Name ?? catalog.Name(id);
            if (name == null) return false;
            var key = catalog.Key(name);
            return quotaByKey.TryGetValue(key,out int wanted) && (wanted == 0 || ownedByKey.GetValueOrDefault(key) < wanted);
        }

        List<Advice> rows = [];
        if (raw["can_exchange"].Bool() ?? (chances > 0 || state.Free || raw["luck"].Int() > 0))
            foreach (var groupById in hand.Where(h => h.Exchangeable).GroupBy(h => h.Id))
            {
                // Match the lowest-rarity halo, including auto-growing one-copy plants.
                var h = groupById.MinBy(h => (h.Level,h.Copies));
                int id = h.Id;
                if (IsProtected(h)) continue;
                var c = meta.GetValueOrDefault(id);
                if (history != null)
                {
                    var projected = state;
                    int curiosity = projected.Spend(h);
                    if (ExchangeRewards.Generated(h.Name,phase,curiosity))
                    {
                        int top = raw["deck_first"].Int();
                        string? leading = meta.GetValueOrDefault(top)?.Name ?? catalog.Name(top);
                        var rewards = ExchangeRewards.Generate(h,phase,sectId,curiosity,state.HadCatnip,
                            leading,history.Added.Values,catalog).ToArray();
                        rows.Add(new(id,h.Name,Sum(rewards.Where(r => Wanted(r.Id)).Select(r => r.Probability)),
                            Sum(rewards.Where(r => r.Phase == phase).Select(r => r.Probability))));
                        continue;
                    }
                }
                if (order.Count == 0) continue;
                int k = c?.Deck == "side" ? 1 : 0;
                var d = k == 0 ? sect : side;
                int cost = Math.Min(h.Cost(c),d.Remaining.GetValueOrDefault(id));
                var law = order;
                if (history != null)
                {
                    HashSet<int> heldAfter = new(currentHeldIds);
                    if (heldSlots.GetValueOrDefault(id) <= 1) heldAfter.Remove(id);
                    var cardOpts = state.Options(meta,phase,outCard:h,heldIds:heldAfter,dualStudy:dualStudy);
                    if (cost > 0)
                    {
                        var a = k == 0 ? sect.Project(id,cost) : sect;
                        var b = k == 1 ? side.Project(id,cost) : side;
                        law = history.Order.Predict([a,b],cardOpts,payment:(k,id,cost));
                    }
                    else
                    {
                        law = history.Order.Predict(decks,cardOpts);
                    }
                }
                else if (cost > 0)
                {
                    var a = k == 0 ? sect.Project(id,cost) : sect;
                    var b = k == 1 ? side.Project(id,cost) : side;
                    law = Deck.Predict(a,b,meta,phase,first,true);
                }
                rows.Add(new(id,h.Name,Sum(law.Where(k => activeTargetIds.Contains(k.Key)).Select(k => k.Value)),
                    Sum(law.Where(k => meta[k.Key].Phase == phase).Select(k => k.Value))));
            }
        // An exhausted name can still yield a good draw. Keep its actual odds,
        // but only suggest it as a fallback. Missing counts (e.g. vouchers)
        // are not evidence that a card has run out.
        var advice = rows.OrderBy(r => lastCounts.TryGetValue(r.Id, out int n) && n == 0)
            .ThenByDescending(r => r.Target).ThenByDescending(r => r.Current).ToArray();
        double worstTarget = advice.Length == 0 ? 0 : advice.Min(r => r.Target);
        int reco = 0;
        if (advice.Length > 0)
        {
            if (hasUnfulfilledTarget)
            {
                if (advice[0].Target > 0) reco = advice[0].Id;
            }
            else if (phase >= 2 && advice.Length >= 2 && advice[0].Current > advice.Min(r => r.Current) + 0.0005)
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
                ["target_probability"]=r.Target, ["current_phase_probability"]=r.Current, ["delta_vs_worst"]=r.Target-worstTarget })),
            ["card_probs"]=cards, ["pool_catalog"]=pool
        };
    }
}
