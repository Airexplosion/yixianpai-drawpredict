namespace YxDraw;

internal sealed record Card(int Id, string Name, int Phase, string Deck, int Copies);

internal sealed class Deck
{
    public int Cumulative;
    public int Size { get; private set; }
    public readonly OrderedDictionary<int, int> Remaining = new();
    public readonly Dictionary<int, int> Front = new();
    readonly OrderedDictionary<int, double[]> ghosts = new();
    bool initialized;

    public void Reset(Dictionary<int,int> counts)
    {
        Front.Clear();
        Remaining.Clear();
        Size = 0;
        foreach (var (id, n) in counts)
            if (n > 0) Change(id, n);
    }

    public void Change(int id, int delta)
    {
        int n = Remaining.GetValueOrDefault(id) + delta;
        if (n > 0) Remaining[id] = n;
        else Remaining.Remove(id);
        Size += delta;
    }

    // Reassociating even a single addition can change a tie in the hand
    // ranking. Keep the ordinary 8/6-copy stacks and short mixed prefixes
    // in independent lanes in reference order. For long prefixes, fold
    // higher levels into one carry. Work is bounded by 32 passes over K.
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

    // Posterior arrays are immutable once published. Only copy the maps.
    public Deck Project(int id, int max)
    {
        var copy = new Deck { Size = Size, Cumulative = Cumulative, initialized = initialized };
        foreach (var (k,v) in Remaining) copy.Remaining.Add(k,v);
        foreach (var (k,v) in ghosts) copy.ghosts.Add(k,v);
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

    public static double SectWeight(Deck sect, Deck side) => sect.Size == 0 ? 0 :
        side.Size == 0 ? 1 : (double)sect.Cumulative / (sect.Cumulative + side.Cumulative);

    public static Dictionary<int,double> Predict(Deck sect, Deck side, Dictionary<int,Card> meta,
        int phase, bool first, bool ordered)
    {
        var result = new Dictionary<int,double>();
        Deck[] decks = [sect, side];
        double sp = SectWeight(sect, side);
        double[] weights = [sp, side.Size > 0 ? 1 - sp : 0];
        var tops = new[] {sect.Top(ordered), side.Top(ordered)};
        for (int k = 0; k < 2; k++)
        {
            var d = decks[k];
            int size = d.Size;
            double other = 0, uniform = 0, ordinary = 0;
            var redrawWeights = new Dictionary<int,double>();
            foreach (var (id, tp) in tops[k])
            {
                double mass = tp * weights[k];
                int level = meta[id].Phase;
                bool reselect = first && level < phase && level <= 2;
                double chance = reselect ? 1 : level < phase ? Math.Min(1, size / (phase == 2 ? 512d : 1024d)) : 0;
                Add(result, id, mass * (1 - chance));
                if (chance == 0 || mass == 0) continue;
                double redraw = mass * chance;
                if (reselect)
                {
                    other += redraw * weights[1-k];
                    redraw *= weights[k];
                }
                if (!ordered || d.ghosts.Count == 0)
                {
                    uniform += redraw;
                    continue;
                }
                Add(result, id, redraw / size);
                if (size <= 1) continue;
                double next = redraw * (size - 1) / size;
                if (d.ghosts.ContainsKey(id))
                {
                    var after = d.Project(0, 0);
                    after.Draw(id);
                    foreach (var (key,p) in after.Top(true)) Add(result, key, p * next);
                }
                else
                {
                    Add(redrawWeights, id, next);
                    ordinary += next;
                }
            }
            if (ordinary > 0) d.MixOrdinary(result, redrawWeights, ordinary);
            if (other > 0) foreach (var (id,p) in tops[1-k]) Add(result, id, p * other);
            if (uniform > 0) foreach (var (id,p) in tops[k]) Add(result, id, p * uniform);
        }
        return result;
    }
}

