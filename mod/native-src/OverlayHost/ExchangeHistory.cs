namespace YxDraw;

// The game exports all successful exchanges this round. Only apply the suffix
// we haven't seen. Changing a star can resubmit exactly the same snapshot.
internal sealed class ExchangeHistory(Deck[] decks, Catalog catalog)
{
    public DrawOrder Order { get; private set; } = new();
    public readonly Dictionary<int,Card> Added = [];
    public bool FirstPileDraw => previous.FirstPileDraw;
    HashSet<int> poolIds = [];
    List<HandCard> lastHand = [];
    Dictionary<int,int> lastHeldSlots = [];
    ExchangeState previous;
    int phase, round, receipts, lastChoice;

    public void Sync(JsonObject raw, Dictionary<int,Card> meta, JsonArray pool, List<HandCard> hand,
        Dictionary<int,int>[] counts, int level, int rnd, bool switched, ExchangeState current,
        Dictionary<int,int> heldSlots, int dualStudy)
    {
        int Pile(int id) => meta.GetValueOrDefault(id)?.Deck == "side" ? 1 : 0;
        foreach (var (id,c) in meta)
            if (c.Phase <= level && (c.Copies > 0 || counts[Pile(id)].GetValueOrDefault(id) > 0))
                Added[id] = c;
        // A receipt can consume the last copy before its extra metadata is exported.
        foreach (var (id,c) in Added) meta.TryAdd(id,c);

        var events = raw["events"] as JsonArray;
        int choice = raw["choice_type"].Number() == 0 ? raw["choice_id"].Int() : 0;
        bool newRound = round != rnd;
        if (phase == 0 || level > phase)
        {
            // Breakthrough shuffles both piles. Count every new copy once,
            // including cards already dealt before the first status update.
            Order = new();
            bool breakthrough = phase > 0 && level > phase;
            bool hasRotation = raw["has_rotation"].Bool() != false;
            for (int k = 0; k < 2; k++)
            {
                var deck = decks[k];
                if (phase == 0) deck.ExtraWeight = 0;
                foreach (var (id,n) in counts[k])
                {
                    var card = meta[id];
                    bool fresh = card.Phase > phase || (k == 1 && switched && card.Copies > 0);
                    deck.Cumulative += fresh ? Math.Max(n,card.Copies) :
                        Math.Max(0,n-deck.Remaining.GetValueOrDefault(id));
                }
                deck.Reset(counts[k]);
                if (breakthrough && hasRotation && level >= 2)
                {
                    var prioIds = counts[k].Keys.Where(id => meta[id].Phase == level && meta[id].Copies > 0);
                    deck.InitBreakthroughPriority(level, k == 1, prioIds);
                }
                else
                {
                    deck.ClearPriorityWindow();
                }
            }
            if (phase == 0)
            {
                receipts = 0;
                previous = current;
            }
            else if (newRound)
            {
                receipts = 0;
                previous.FirstExchange = true;
                previous.FirstPileDraw = true;
            }
        }
        else
        {
            if (newRound)
            {
                receipts = 0;
                previous.FirstExchange = true;
                previous.FirstPileDraw = true;
            }
            void Change(int k, int id, int delta, string kind, bool trackExtra = false)
            {
                if (delta == 0) return;
                var d = decks[k];
                Order.Change(decks,k,id,Math.Abs(delta),kind);
                d.Change(id,delta);
                if (delta > 0)
                {
                    d.Cumulative += delta;
                    if (trackExtra) d.ExtraWeight += delta;
                }
                if (kind == "cut") d.Front[id] = d.Front.GetValueOrDefault(id) - delta;
            }
            void Take(int id, DrawOptions options, bool random)
            {
                int k = Pile(id);
                if (!decks[k].Remaining.ContainsKey(id)) return;
                if (random || !Order.Observe(decks,options,k,id)) Change(k,id,-1,"random");
                else
                {
                    decks[k].Change(id,-1);
                    decks[k].ConsumeTopWindow(1);
                }
            }

            var deal = new DrawOptions(meta,level,Deal:true);
            if (switched)
            {
                // Career switch keeps fixed base weight (v48 Section 2), so do not add ExtraWeight.
                foreach (var (id,n) in decks[1].Remaining.ToArray())
                    if (poolIds.Contains(id) || counts[1].GetValueOrDefault(id) == 0) Change(1,id,-n,"retire");
                decks[1].Front.Clear();
                foreach (var row in pool)
                {
                    var c = meta[row!["id"].Int()];
                    if (c.Deck == "side" && c.Phase <= level) Change(1,c.Id,c.Copies,"add");
                }
            }

            var replayHeld = new Dictionary<int,int>(lastHeldSlots);
            if (events != null)
                foreach (var e in events.Skip(receipts).OfType<JsonObject>())
                {
                    int id = e["id"].Int(), sent = e["out"].Int();
                    if (sent == 0)
                    {
                        // Recordings may identify individual draws even when the
                        // same name was both drawn and selected in one update.
                        switch (e["kind"].Text())
                        {
                            case "top": Take(id,deal with { Top=true },false); break;
                            case "deal" or "ordinary": Take(id,deal,false); break;
                            case "choice" or "restricted" or "fruit" or "physique": Take(id,deal,true); break;
                        }
                        if (id > 0) replayHeld[id] = replayHeld.GetValueOrDefault(id) + 1;
                        continue;
                    }
                    var c = meta.GetValueOrDefault(sent);
                    string name = c?.Name ?? lastHand.FirstOrDefault(h => h.Id == sent).Name ?? catalog.Name(sent) ?? "";
                    var card = new HandCard(sent,name,1,e["out_raw_id"].Int(sent),e["out_level"].Int(1));
                    int k = Pile(sent);
                    int cost = Math.Min(card.Cost(c),decks[k].Remaining.GetValueOrDefault(sent));
                    Change(k,sent,-cost,"cut");

                    // Exchanged-out card leaves hand before Check 甲 evaluates held copies.
                    if (replayHeld.TryGetValue(sent, out int slotCnt))
                    {
                        if (slotCnt <= 1) replayHeld.Remove(sent);
                        else replayHeld[sent] = slotCnt - 1;
                    }
                    var heldAfter = replayHeld.Count > 0 ? replayHeld.Keys.ToHashSet() : null;
                    var options = previous.Options(meta,level,card,heldAfter,dualStudy);
                    int curiosity = previous.Spend(card);
                    if (!ExchangeRewards.Generated(name,level,curiosity))
                    {
                        Take(id,options,options.Preference);
                        previous.ConsumePreference();
                        previous.ConsumePileDraw();
                    }
                    if (id > 0) replayHeld[id] = replayHeld.GetValueOrDefault(id) + 1;
                }

            // A type-0 selection removes a random matching copy. A generated
            // result can share its name but never debits the pile.
            if (choice > 0 && choice != lastChoice && decks[Pile(choice)].Remaining.GetValueOrDefault(choice)
                > counts[Pile(choice)].GetValueOrDefault(choice)) Take(choice,deal,true);

            // Reconcile only the differences left after the confirmed events.
            var arrived = new List<int>();
            foreach (var card in hand)
            {
                int index = lastHand.FindIndex(h => h.Id == card.Id);
                if (index >= 0) lastHand.RemoveAt(index);
                else arrived.Add(card.Id);
            }
            List<int> drops = [];
            for (int k = 0; k < 2; k++)
            {
                var d = decks[k];
                foreach (var (id,n) in counts[k])
                    Change(k,id,Math.Max(0,n-d.Remaining.GetValueOrDefault(id)),"add",trackExtra:true);
                foreach (var (id,n) in d.Remaining.ToArray())
                {
                    int left = counts[k].GetValueOrDefault(id);
                    if (left == 0 && !arrived.Contains(id)) Change(k,id,-n,"retire");
                    else for (int i = left; i < n; i++) drops.Add(id);
                }
            }
            foreach (int id in arrived)
                if (drops.Remove(id)) drops.Add(id);

            // Tu Kui's extra Physique card is the last sect receipt. Absorbing
            // Demonic Dao Fruit selects Incarnation copies regardless of order.
            int physique = newRound && raw["character_id"].Number() == 4000002 &&
                (drops.Count == 1 || drops.Count >= (rnd == 2 ? 3 : rnd < 12 ? 4 : 5))
                ? drops.FindLastIndex(id => Pile(id) == 0) : -1;
            int fruit = lastHand.FirstOrDefault(h => h.Id == 9000025 || h.Name == "魔韵道果").Level;
            for (int i = 0; i < drops.Count; i++)
            {
                int id = drops[i];
                bool random = i == physique && id is 205 or 207 or 10000004 or 10000006 or 10000016 or 10000027
                    or 10000031 or 10000037 or 10000048 or 10000054 or 10000058 or 10000062 or 10000066 or 10000102 or 10000104;
                if (fruit > 0 && meta[id].Phase == 5) { fruit--; random = true; }
                Take(id,deal,random);
            }
        }
        bool keptFirstPile = current.FirstExchange ? true : previous.FirstPileDraw;
        previous = current;
        previous.FirstPileDraw = keptFirstPile;
        lastHand = hand;
        lastHeldSlots = new Dictionary<int,int>(heldSlots);
        poolIds = pool.Select(c => c!["id"].Int()).ToHashSet();
        receipts = events?.Count ?? 0;
        lastChoice = choice;
        phase = level;
        round = rnd;
    }
}
