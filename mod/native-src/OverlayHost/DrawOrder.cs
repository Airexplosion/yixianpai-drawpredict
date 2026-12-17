using System.Runtime.InteropServices;

namespace YxDraw;

internal readonly record struct DrawOptions(Dictionary<int,Card> Meta, int Phase, bool First = false,
    string? Pile = null, bool Current = false, bool Deal = false, bool Top = false)
{
    public bool Preference => Current || Pile != null;

    // A low first exchange retries once, reselecting the pile. Other retries stay in it.
    public double Retry(int id, int size)
    {
        int level = Meta[id].Phase;
        if (Top || level >= Phase) return 0;
        if (First && level <= 2) return -1;
        return Math.Min(1, (double)size / (Deal ? 1 << (7 + Phase) : Phase == 2 ? 512 : 1024));
    }
}

// A hidden retry can change both piles even when only one supplies the reward.
// Each branch therefore carries a pair of histories with one joint probability.
internal sealed class DrawOrder
{
    // Start with a uniform shuffle and apply edits in time order. Rank 0 cuts
    // the first matching copy, rank k skips k matches first, -1 inserts in a
    // uniformly chosen gap. An insertion into a uniform shuffle stays uniform.
    readonly record struct Edit(int Id, int Rank);

    // A hidden front cut usually drops just one edit. Defer copying the
    // array until we know this branch survives compaction.
    readonly record struct History(Edit[] Source, int Omit = -1)
    {
        public Edit[] Edits
        {
            get
            {
                if (Omit < 0) return Source;
                var edits = new Edit[Source.Length - 1];
                Source.AsSpan(0, Omit).CopyTo(edits);
                Source.AsSpan(Omit + 1).CopyTo(edits.AsSpan(Omit));
                return edits;
            }
        }

        public History Insert(int id, int n = 1) => Edits.Length == 0 ? this :
            new([.. Edits, .. Enumerable.Repeat(new Edit(id,-1), n)]);

        public History Cut(int id, int n, int left)
        {
            if (n == 0) return this;
            if (left == 0 && Edits.All(e => e.Rank >= 0))
                return new(Edits.Where(e => e.Id != id).ToArray());
            return new([.. Edits, .. Enumerable.Repeat(new Edit(id,0), n)]);
        }

        public bool Equals(History other) => Edits.AsSpan().SequenceEqual(other.Edits);
        public override int GetHashCode()
        {
            HashCode hash = new();
            for (int i = 0; i < Source.Length; i++)
                if (i != Omit) { hash.Add(Source[i].Id); hash.Add(Source[i].Rank); }
            return hash.ToHashCode();
        }
    }

    readonly record struct Pair(History Sect, History Side)
    {
        public History this[int k] => k == 0 ? Sect : Side;
    }

    const int Width = 1024;
    static readonly Pair Empty = new(new([]), new([]));
    static readonly KeyValuePair<Pair,double>[] Shuffled = [new(Empty, 1)];
    KeyValuePair<Pair,double>[] branches = Shuffled;
    bool fast;

    static void Add<T>(Dictionary<T,double> map, T key, double p) where T : notnull
    {
        if (p > 0) CollectionsMarshal.GetValueRefOrAddDefault(map, key, out _) += p;
    }

    // Bound long histories. Keep the heaviest branches intact and sample
    // equal-mass intervals of the tail deterministically, at their midpoints.
    static IEnumerable<KeyValuePair<T,double>> Compact<T>(ICollection<KeyValuePair<T,double>> rows, int limit)
    {
        if (rows.Count <= limit) return rows;
        var sorted = rows.OrderByDescending(r => r.Value).ToArray();
        int half = limit / 2;
        List<KeyValuePair<T,double>> kept = new(limit);
        for (int i = 0; i < half; i++) kept.Add(sorted[i]);
        double mass = 0;
        for (int i = half; i < sorted.Length; i++) mass += sorted[i].Value;
        double step = mass / (limit - half);
        double threshold = step / 2, sum = 0;
        for (int i = half; i < sorted.Length && kept.Count < limit; i++)
        {
            sum += sorted[i].Value;
            while (sum >= threshold && kept.Count < limit)
            {
                kept.Add(new(sorted[i].Key, step));
                threshold += step;
            }
        }
        return kept;
    }

    bool Update(Deck[] decks, Dictionary<Pair,double> next)
    {
        if (next.Count == 0) return false;
        bool large = decks[0].Size + decks[1].Size > 36;
        int maxEdits = large ? 7 : 18;
        fast = (large && (fast || next.Count > 8)) ||
            next.Keys.Any(pair => pair.Sect.Edits.Length > maxEdits || pair.Side.Edits.Length > maxEdits);
        branches = Compact(next, fast ? 8 : Width).ToArray();
        double norm = branches.Sum(row => row.Value);
        for (int i = 0; i < branches.Length; i++)
            branches[i] = new(branches[i].Key, branches[i].Value / norm);
        return true;
    }

    public void Change(Deck[] decks, int k, int id, int n, string kind)
    {
        int count = decks[k].Remaining.GetValueOrDefault(id);
        Dictionary<Pair,double> next = [];
        foreach (var (pair,p) in branches)
        {
            var history = pair[k];
            void Send(History edited, double mass) =>
                Add(next, k == 0 ? new(edited, pair.Side) : new(pair.Sect, edited), mass);
            if (kind == "add") Send(history.Insert(id, n), p);
            else if (kind == "random" && history.Edits.Length == 0) Send(history, p);
            else if (kind == "random" && count > 1)
                for (int rank = 0; rank < count; rank++)
                    Send(new([.. history.Edits, new(id, rank)]), p * (1d / count));
            else Send(history.Cut(id, n, count - n), p);
        }
        Update(decks, next);
    }

    // Undo edits to find the candidate at the front, then replay subsequent
    // cuts to see whether it survived. Deleted copies consume no live count.
    void Heads(History start, IReadOnlyDictionary<int,int> counts, int size,
        Action<int,History,double> emit, int wanted = 0)
    {
        int depth = 0;
        bool visible = false;
        var original = new Dictionary<int,int>(counts.Count);
        var scratch = new List<Edit>(start.Edits.Length);
        KeyValuePair<(History,int),double>[] frontier = [new((start,start.Edits.Length),1)];
        Dictionary<(History,int),double> hidden = [];
        while (true)
        {
            foreach (var ((history,limit),p) in frontier)
            {
                var ops = history.Edits;
                if (ops.Length == 0)
                {
                    if (wanted != 0) emit(wanted, new(ops), p * counts.GetValueOrDefault(wanted) / size);
                    else foreach (var (id,n) in counts)
                        if (n > 0) emit(id, new(ops), p * n / size);
                    continue;
                }

                void Candidate(int id, int from, double weight)
                {
                    if (weight <= 0) return;
                    scratch.Clear();
                    for (int j = from + 1; j < ops.Length; j++)
                    {
                        var (key,rank) = ops[j];
                        if (key != id || rank < 0) continue;
                        if (rank == 0 && from < 0 && scratch.Count == 0 && ops[0].Rank >= 0)
                        {
                            Add(hidden, (new History(ops, j),j), weight);
                            return;
                        }
                        if (scratch.Count == 0) scratch.AddRange(ops);
                        if (rank == 0)
                        {
                            scratch.RemoveAt(j);
                            if (from >= 0) scratch.RemoveAt(from);
                            // Later insertions missed the first gap already.
                            int before = j - (from >= 0 ? 1 : 0);
                            while (before > 0 && scratch[0].Rank < 0) { scratch.RemoveAt(0); before--; }
                            Add(hidden, (new History(scratch.ToArray()),before), weight);
                            return;
                        }
                        scratch[j] = new(id, rank - 1);
                    }
                    if (wanted != 0 && id != wanted) return;
                    if (from >= 0)
                    {
                        if (scratch.Count == 0) scratch.AddRange(ops);
                        scratch.RemoveAt(from);
                    }
                    visible = true;
                    emit(id, from < 0 && scratch.Count == 0 ? new(ops) : new(scratch.ToArray()), weight);
                }

                int total = size;
                double pass = p;
                original.Clear();
                foreach (var item in counts) original.Add(item.Key, item.Value);
                for (int j = ops.Length - 1; j >= 0; j--)
                {
                    var (id,rank) = ops[j];
                    if (rank < 0)
                    {
                        if (j < limit)
                        {
                            Candidate(id, j, pass / total);
                            pass *= (double)(total - 1) / total;
                        }
                        total--;
                        original[id]--;
                    }
                    else
                    {
                        total++;
                        original[id] = original.GetValueOrDefault(id) + 1;
                    }
                }
                if (total > 0 && pass > 0)
                    foreach (var (id,n) in original)
                        if (n > 0) Candidate(id, -1, pass * n / total);
            }
            if (hidden.Count == 0 || (fast && ++depth >= 5 && visible && wanted == 0)) return;
            frontier = Compact(hidden, fast ? 2 : Width).ToArray();
            hidden.Clear();
        }
    }

    public static double SectWeight(Deck[] decks, DrawOptions c)
    {
        var sect = decks[0];
        var side = decks[1];
        if (sect.Size == 0) return 0;
        if (side.Size == 0 || c.Pile == "sect") return 1;
        if (c.Pile == "side") return 0;
        return c.Preference ? (double)sect.Size / (sect.Size + side.Size) :
            (double)sect.Cumulative / (sect.Cumulative + side.Cumulative);
    }

    static double[] Weights(Deck[] decks, DrawOptions c)
    {
        double sp = SectWeight(decks, c);
        return [sp, decks[1].Size > 0 ? 1 - sp : 0];
    }

    // Condition on the visible card. A returned card can occupy the first
    // gap (and be drawn again), or any of the gaps after the next card.
    public bool Observe(Deck[] decks, DrawOptions c, int k, int received)
    {
        var dest = decks[k];
        if (!dest.Remaining.ContainsKey(received)) return false;
        if (branches.Length == 1 && branches[0].Key == Empty) return true;
        var weights = Weights(decks, c);
        Dictionary<Pair,double> next = [];
        foreach (var (pair,prior) in branches)
        {
            void Send(History a, History b, double p) =>
                Add(next, k == 0 ? new(a,b) : new(b,a), prior * p);
            for (int i = 0; i < 2; i++)
            {
                if (weights[i] == 0 || (i != k && !c.First)) continue;
                var d = decks[i];
                int n = d.Size;
                List<KeyValuePair<(int,History),double>> rejected = [];
                Heads(pair[i], d.Remaining, n, (id,tail,p) =>
                {
                    double r = c.Retry(id, n), mass = weights[i] * p;
                    if (i != k)
                    {
                        if (r < 0) rejected.Add(new((id,tail), mass * weights[k]));
                        return;
                    }
                    double same = r < 0 ? weights[k] : r;
                    if (id == received) Send(tail, pair[1-k], mass * ((r < 0 ? 0 : 1-r) + same / n));
                    if (same > 0 && n > 1 && (id != received || d.Remaining[id] > 1))
                        rejected.Add(new((id,tail), mass * same * (n-1) / n));
                });
                foreach (var ((id,tail),p) in Compact(rejected, fast ? 8 : Width * 4))
                {
                    if (i != k)
                        Heads(pair[k], dest.Remaining, dest.Size, (_,rest,q) =>
                            Send(rest, tail.Insert(id), p * q), received);
                    else
                    {
                        var counts = new Dictionary<int,int>(d.Remaining);
                        counts[id]--;
                        Heads(tail, counts, n-1, (_,rest,q) =>
                            Send(rest.Insert(id), pair[1-k], p * q), received);
                    }
                }
            }
        }
        return Update(decks, next);
    }

    sealed record Forecast(Dictionary<int,double> Top, Dictionary<int,double> Kept, double Cross);

    // Cards without edits that obey the same retry rule are interchangeable.
    // Track three groups, then split their mass by the remaining copy counts.
    Forecast PredictPile(Deck d, History history, DrawOptions c, double own)
    {
        var marked = history.Edits.Select(e => e.Id).ToHashSet();
        Dictionary<int,int> groups = [], counts = [];
        Dictionary<int,double> rates = [], top = [], kept = [];
        foreach (var (id,n) in d.Remaining)
        {
            double r = c.Retry(id, d.Size);
            int label = marked.Contains(id) ? id : r < 0 ? -1 : r > 0 ? -2 : -3;
            counts[label] = counts.GetValueOrDefault(label) + n;
            rates[label] = r;
            if (label < 0) groups[id] = label;
        }
        Dictionary<(int,History),double> again = [];
        double cross = 0;
        Heads(history, counts, d.Size, (id,tail,p) =>
        {
            Add(top, id, p);
            double r = rates[id], same = r < 0 ? own : r;
            if (r < 0) cross += p * (1-own);
            Add(kept, id, p * ((r < 0 ? 0 : 1-r) + same / d.Size));
            if (same > 0 && d.Size > 1)
                Add(again, (id,tail), p * same * (d.Size-1) / d.Size);
        });
        foreach (var ((id,tail),p) in Compact(again, fast ? 5 : Width * 4))
        {
            counts[id]--;
            Heads(tail, counts, d.Size-1, (j,_,q) => Add(kept, j, p * q));
            counts[id]++;
        }
        if (fast)
        {
            double total = top.Values.Sum(), mass = kept.Values.Sum();
            cross /= total;
            foreach (int id in top.Keys) top[id] /= total;
            foreach (int id in kept.Keys) kept[id] = kept[id] / mass * (1-cross);
        }
        foreach (var (id,label) in groups)
        {
            double fraction = (double)d.Remaining[id] / counts[label];
            top[id] = top.GetValueOrDefault(label) * fraction;
            kept[id] = kept.GetValueOrDefault(label) * fraction;
        }
        return new(top, kept, cross);
    }

    public Dictionary<int,double> Predict(Deck[] decks, DrawOptions c, bool uniform = false,
        (int K, int Id, int N)? payment = null)
    {
        Dictionary<int,double> result = [];
        var weights = Weights(decks, c);
        if (c.Preference)
        {
            for (int k = 0; k < 2; k++)
            {
                if (weights[k] == 0) continue;
                var d = decks[k];
                int match = c.Current ? d.Remaining.Where(x => c.Meta[x.Key].Phase == c.Phase).Sum(x => x.Value) : 0;
                foreach (var (id,n) in d.Remaining)
                    if (match == 0 || c.Meta[id].Phase == c.Phase)
                        Add(result, id, weights[k] * n / (match == 0 ? d.Size : match));
            }
            return result;
        }

        Dictionary<(int,History),Forecast> cache = [];
        Forecast?[] stats = new Forecast?[2];
        foreach (var (pair,p) in uniform ? Shuffled : branches)
        {
            for (int i = 0; i < 2; i++)
            {
                if (weights[i] == 0) continue;
                var history = pair[i];
                if (payment is { } pay && pay.K == i)
                    history = history.Cut(pay.Id, pay.N, decks[i].Remaining.GetValueOrDefault(pay.Id));
                if (!cache.TryGetValue((i,history), out var f))
                    cache[(i,history)] = f = PredictPile(decks[i], history, c, weights[i]);
                stats[i] = f;
            }
            for (int i = 0; i < 2; i++)
            {
                if (weights[i] == 0) continue;
                var own = stats[i]!;
                double other = (stats[1-i]?.Cross ?? 0) * weights[1-i];
                foreach (int id in decks[i].Remaining.Keys)
                    Add(result, id, p * (weights[i] * own.Kept.GetValueOrDefault(id) + other * own.Top.GetValueOrDefault(id)));
            }
        }
        return result;
    }
}
