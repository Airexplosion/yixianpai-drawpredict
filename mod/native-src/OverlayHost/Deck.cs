namespace YxDraw;

internal sealed record Card(int Id, string Name, int Phase, string Deck, int Copies);

internal sealed class Deck
{
    public int Cumulative;
    public int ExtraWeight;
    public int PriorityWindowLeft;
    public int Size { get; private set; }
    public readonly OrderedDictionary<int, int> Remaining = new();
    public readonly Dictionary<int, int> Front = new();
    readonly OrderedDictionary<int, double[]> ghosts = new();
    readonly Dictionary<int, double> priorityMult = new();
    double nonPriorityMult = 1.0;
    bool initialized;

    public static int BaseWeight(int phase, bool isSide) =>
        isSide ? (phase >= 5 ? 114 : Math.Max(1, phase) * 24)
               : (phase >= 5 ? 456 : Math.Max(1, phase) * 96);

    public static int DualStudyBonus(int phase) =>
        phase >= 5 ? 38 : Math.Max(1, phase) * 8;

    public static int PriorityWindowSize(int phase, bool isSide) =>
        phase < 2 ? 0 : (isSide ? 5 + 3 * phase : 5 + 12 * phase);

    public void Reset(Dictionary<int,int> counts)
    {
        Front.Clear();
        Remaining.Clear();
        Size = 0;
        foreach (var (id, n) in counts)
            if (n > 0) Change(id, n);
    }

    public void ClearPriorityWindow()
    {
        PriorityWindowLeft = 0;
        priorityMult.Clear();
        nonPriorityMult = 1.0;
    }

    /// <summary>
    /// v48 Appendix: Breakthrough priority shuffle guarantees >= 1 copy of each new-realm
    /// priority card name inside the top window W = 5 + 12*p (sect) or 5 + 3*p (side).
    /// </summary>
    public void InitBreakthroughPriority(int phase, bool isSide, IEnumerable<int> priorityIds)
    {
        ClearPriorityWindow();
        int w = PriorityWindowSize(phase, isSide);
        if (w <= 0 || Size <= w) return;
        int n0 = Size;
        var pSet = new HashSet<int>();
        foreach (int id in priorityIds)
            if (Remaining.GetValueOrDefault(id) > 0) pSet.Add(id);
        if (pSet.Count == 0) return;

        double delta = 0.0;
        int priorityCopies = 0;
        foreach (int id in pSet)
        {
            int c = Remaining[id];
            priorityCopies += c;
            double miss = 1.0;
            if (c > n0 - w) miss = 0.0;
            else
            {
                for (int j = 0; j < c; j++)
                    miss *= (double)(n0 - w - j) / (n0 - j);
            }
            delta += miss;
            double expectedUniform = (double)c * w / n0;
            priorityMult[id] = expectedUniform > 0 ? 1.0 + miss / expectedUniform : 1.0;
        }
        int nonPriorityCopies = n0 - priorityCopies;
        if (nonPriorityCopies > 0)
        {
            double nonUniform = (double)nonPriorityCopies * w / n0;
            nonPriorityMult = nonUniform > 0 ? Math.Max(0.05, 1.0 - delta / nonUniform) : 1.0;
        }
        else
        {
            nonPriorityMult = 1.0;
        }
        PriorityWindowLeft = w;
    }

    public void ConsumeTopWindow(int n = 1)
    {
        if (PriorityWindowLeft <= 0 || n <= 0) return;
        PriorityWindowLeft = Math.Max(0, PriorityWindowLeft - n);
        if (PriorityWindowLeft == 0) ClearPriorityWindow();
    }

    public void ApplyPriorityBoost(Dictionary<int, double> probs)
    {
        if (PriorityWindowLeft <= 0 || priorityMult.Count == 0 || probs.Count == 0) return;
        double sum = 0.0;
        foreach (int id in probs.Keys.ToArray())
        {
            double m = priorityMult.TryGetValue(id, out double pm) ? pm : nonPriorityMult;
            double v = probs[id] * m;
            probs[id] = v;
            sum += v;
        }
        if (sum > 0)
            foreach (int id in probs.Keys.ToArray())
                probs[id] /= sum;
    }

    public void Change(int id, int delta)
    {
        int n = Remaining.GetValueOrDefault(id) + delta;
        if (n > 0) Remaining[id] = n;
        else Remaining.Remove(id);
        Size += delta;
    }

    static double Branch(double[] prior, int live, int other, bool match, out double[] post)
    {
        double prob = 0;
        post = new double[prior.Length];
        const int lanes = 32;
        for (int i = 0; i < Math.Min(lanes,prior.Length); ++i)
        {
            bool tail = i == lanes - 1;
            double weight = tail ? 0 : prior[i];
            for (int h = tail ? prior.Length - 1 : i; h >= 0; --h)
            {
                if (tail && h >= i) weight += prior[h];
                if (weight <= 0) continue;
                int total = live + other + h;
                if (total == 0) break;
                double mass = weight * (match ? (h == 0 ? live : 0) : other) / total;
                prob += mass;
                post[h] += mass;
                weight *= (double)(live + h) / total;
            }
        }
        if (prob > 0)
        {
            double inv = 1 / prob;
            for (int i = 0; i < post.Length; i++) post[i] *= inv;
        }
        return prob;
    }

    void Remove(int id, int n, bool front = false)
    {
        int left = Remaining[id] - n;
        Size -= n;
        if (left <= 0)
        {
            Remaining.Remove(id);
            ghosts.Remove(id);
            return;
        }
        Remaining[id] = left;
        if (!front) return;
        double[] prior = ghosts.GetValueOrDefault(id) ?? [1];
        var next = new double[n + prior.Length];
        prior.CopyTo(next, n);
        ghosts[id] = next;
    }

    void Draw(int id)
    {
        foreach (int g in ghosts.Keys.ToArray())
        {
            int live = Remaining[g];
            Branch(ghosts[g], live, Size - live, id == g, out var post);
            ghosts[g] = post;
        }
        Remove(id, 1);
    }

    public bool Sync(Dictionary<int,int> counts, bool breakthrough, bool exchange, int initial, bool mid, bool side)
    {
        foreach (var (id, count) in counts)
        {
            int live = Remaining.GetValueOrDefault(id);
            if (count <= live) continue;
            if (ghosts.TryGetValue(id, out var prior))
            {
                double frac = (double)live / count;
                var next = prior.Select(p => p * frac).ToArray();
                next[0] += 1 - frac;
                ghosts[id] = next;
            }
            Size += count - live;
            Cumulative += count - live;
            Remaining[id] = count;
        }
        var ids = Remaining.Keys.ToArray();
        if (breakthrough || !initialized)
        {
            foreach (int id in ids)
            {
                int drop = Remaining[id] - counts.GetValueOrDefault(id);
                if (drop > 0) Remove(id, drop);
            }
            Cumulative = Math.Max(Cumulative, initial);
            Front.Clear();
            ghosts.Clear();
            initialized = true;
            return false;
        }
        bool removed = false;
        foreach (int id in ids)
        {
            int drop = Remaining[id] - counts.GetValueOrDefault(id);
            if ((mid && (side ? drop == 2 : drop >= 3)) || (exchange && drop >= 2))
            {
                Remove(id, drop, true);
                Front[id] = Front.GetValueOrDefault(id) + drop;
                removed = true;
            }
        }
        foreach (int id in ids)
        {
            int drop = Remaining.GetValueOrDefault(id) - counts.GetValueOrDefault(id);
            for (int i = 0; i < drop; i++) Draw(id);
        }
        return removed;
    }

    public Deck Project(int id, int max)
    {
        var copy = new Deck
        {
            Size = Size,
            Cumulative = Cumulative,
            ExtraWeight = ExtraWeight,
            PriorityWindowLeft = PriorityWindowLeft,
            nonPriorityMult = nonPriorityMult,
            initialized = initialized
        };
        foreach (var (k,v) in Remaining) copy.Remaining.Add(k,v);
        foreach (var (k,v) in ghosts) copy.ghosts.Add(k,v);
        foreach (var (k,v) in priorityMult) copy.priorityMult.Add(k,v);
        int n = Math.Min(max, Remaining.GetValueOrDefault(id));
        if (n > 0) copy.Remove(id, n, initialized);
        return copy;
    }

    Dictionary<int,double> Top(bool ordered)
    {
        var result = new Dictionary<int,double>();
        var biased = new Dictionary<int,double>();
        double mass = 0;
        int ordinary = Size;
        if (ordered)
            foreach (var (id, prior) in ghosts)
            {
                int live = Remaining[id];
                mass += biased[id] = Branch(prior, live, Size - live, true, out _);
                ordinary -= live;
            }
        double scale = ordinary > 0 ? Math.Max(0, 1 - mass) / ordinary : 0;
        double total = mass + ordinary * scale;
        if (total > 0)
            foreach (var (id, n) in Remaining)
                result[id] = biased.GetValueOrDefault(id, n * scale) / total;
        if (ordered) ApplyPriorityBoost(result);
        return result;
    }

    static void Add(Dictionary<int,double> dest, int id, double p) => dest[id] = dest.GetValueOrDefault(id) + p;

    void MixOrdinary(Dictionary<int,double> result, Dictionary<int,double> weights, double total)
    {
        int ordinary = Size - 1;
        double mass = 0;
        var probs = new Dictionary<int,double>();
        foreach (var (id, prior) in ghosts)
        {
            int live = Remaining[id];
            Branch(prior, live, Size - live, false, out var post);
            mass += probs[id] = Branch(post, live, Size - 1 - live, true, out _);
            ordinary -= live;
        }
        double rem = Math.Max(0, 1 - mass);
        double norm = mass + (ordinary > 0 ? rem : 0);
        if (norm <= 0) return;
        foreach (var (id,p) in probs) Add(result, id, total * (p / norm));
        if (ordinary <= 0 || rem <= 0) return;
        double factor = rem / norm / ordinary;
        foreach (var (id,n) in Remaining)
        {
            if (ghosts.ContainsKey(id)) continue;
            double p = (total * n - weights.GetValueOrDefault(id)) * factor;
            if (p > 0) Add(result, id, p);
        }
    }

    public static double SectWeight(Deck sect, Deck side) =>
        side.Size == 0 ? 1 : sect.Size == 0 ? 0 : sect.Cumulative + side.Cumulative > 0
            ? (double)sect.Cumulative / (sect.Cumulative + side.Cumulative) : 0.5;

    // Legacy counts-only fallback (used only when snapshots omit ordered exchange events).
    public static Dictionary<int,double> Predict(Deck sect, Deck side, Dictionary<int,Card> meta, int phase, bool first, bool ordered)
    {
        var result = new Dictionary<int,double>();
        Deck[] decks = [sect, side];
        double sp = SectWeight(sect, side);
        double[] weights = [sp, side.Size > 0 ? 1 - sp : 0];
        var tops = new[] { sect.Top(ordered), side.Top(ordered) };
        for (int k = 0; k < 2; k++)
        {
            int size = decks[k].Size;
            if (size <= 0) continue;
            double other = 0, uniform = 0, ordinaryTotal = 0;
            Dictionary<int,double>? ordinary = null;
            foreach (var (id, tp) in tops[k])
            {
                double mass = weights[k] * tp;
                int cardPhase = meta.TryGetValue(id, out var c) ? c.Phase : phase;
                bool reselect = first && cardPhase < phase && cardPhase <= 2;
                double chance = reselect ? 1 : cardPhase < phase ? Math.Min(1, size / (phase == 2 ? 512d : 1024d)) : 0;
                Add(result, id, mass * (1 - chance));
                if (chance == 0 || mass == 0) continue;
                double redraw = mass * chance;
                if (reselect) { other += redraw * weights[1-k]; redraw *= weights[k]; }
                if (!ordered || decks[k].ghosts.Count == 0) uniform += redraw;
                else
                {
                    Add(result, id, redraw / size);
                    if (size > 1)
                    {
                        double next = redraw * (size - 1) / size;
                        if (decks[k].ghosts.ContainsKey(id))
                        {
                            var after = decks[k].Project(0, 0);
                            after.Draw(id);
                            foreach (var (nid, np) in after.Top(true)) Add(result, nid, np * next);
                        }
                        else
                        {
                            ordinary ??= new();
                            Add(ordinary, id, next);
                            ordinaryTotal += next;
                        }
                    }
                }
            }
            if (ordinaryTotal > 0) decks[k].MixOrdinary(result, ordinary!, ordinaryTotal);
            if (other > 0) foreach (var (id, p) in tops[1-k]) Add(result, id, p * other);
            if (uniform > 0) foreach (var (id, p) in tops[k]) Add(result, id, p * uniform);
        }
        return result;
    }
}
