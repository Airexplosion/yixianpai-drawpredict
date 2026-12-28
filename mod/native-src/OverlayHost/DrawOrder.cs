using System.Runtime.InteropServices;

namespace YxDraw;

internal readonly record struct DrawOptions(
    Dictionary<int,Card> Meta,
    int Phase,
    bool First = false,
    string? Pile = null,
    bool Current = false,
    bool Deal = false,
    bool Top = false,
    int OutId = 0,
    IReadOnlySet<int>? HeldIds = null,
    int DualStudyCount = 0)
{
    public bool Preference => Current || Pile != null;

    // v48 Section 3 Step 7 甲: first pile-draw exchange of the round, phase >= 2,
    // low card (phase 2 -> level 1; phase >= 3 -> level <= 2), and not held in hand/board.
    public bool TriggersCheckA(int id)
    {
        if (Top || Deal || Preference || !First || Phase < 2) return false;
        if (!Meta.TryGetValue(id, out var c)) return false;
        bool low = Phase == 2 ? c.Phase == 1 : c.Phase <= 2;
        if (!low) return false;
        return HeldIds == null || !HeldIds.Contains(id);
    }

    // v48 Section 3 Step 7 乙: top card matches the exchanged-out card name/id.
    public bool TriggersCheckB(int id)
    {
        if (Top || Deal || Preference || OutId <= 0) return false;
        return id == OutId;
    }
}

// Each branch carries a pair of pile edit histories with one joint probability.
internal sealed class DrawOrder
{
    // Start with a uniform shuffle and apply edits in time order:
    //   Rank >= 0 : cut the (Rank+1)-th matching copy from the front (0 = first)
    //   Rank == -1: insert in a uniformly chosen gap
    //   Rank == -2: append to the very bottom of the pile (FIFO at bottom, v48 甲/乙)
    readonly record struct Edit(int Id, int Rank);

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
            new([.. Edits, .. Enumerable.Repeat(new Edit(id, -1), n)]);

        public History AppendBottom(int id) =>
            new([.. Edits, new Edit(id, -2)]);

        public History Cut(int id, int n, int left)
        {
            if (n == 0) return this;
            if (left == 0 && Edits.All(e => e.Rank >= 0))
                return new(Edits.Where(e => e.Id != id).ToArray());
            return new([.. Edits, .. Enumerable.Repeat(new Edit(id, 0), n)]);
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
                            int before = j - (from >= 0 ? 1 : 0);
                            while (before > 0 && scratch[0].Rank == -1) { scratch.RemoveAt(0); before--; }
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
                    if (rank == -2)
                    {
                        // Bottom-placed card can only appear at head when it is the sole remaining card.
                        if (total == 1 && j < limit)
                        {
                            Candidate(id, j, pass);
                            pass = 0;
                        }
                        total--;
                        original[id] = original.GetValueOrDefault(id) - 1;
                    }
                    else if (rank == -1)
                    {
                        if (j < limit)
                        {
                            Candidate(id, j, pass / total);
                            pass *= (double)(total - 1) / total;
                        }
                        total--;
                        original[id] = original.GetValueOrDefault(id) - 1;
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

    // v48 Sections 2 & 3 Step 6: Fixed base weights by realm + extra individual cards
    // (+ dual-study bonus only on ordinary exchanges without priority effects).
    public static double SectWeight(Deck[] decks, DrawOptions c)
    {
        var sect = decks[0];
        var side = decks[1];
        if (sect.Size == 0) return 0;
        if (side.Size == 0 || c.Pile == "sect") return 1;
        if (c.Pile == "side") return 0;
        double sw = Deck.BaseWeight(c.Phase, false) + sect.ExtraWeight;
        double jw = Deck.BaseWeight(c.Phase, true) + side.ExtraWeight;
        if (!c.Preference && !c.Deal && c.DualStudyCount > 0)
            jw += c.DualStudyCount * Deck.DualStudyBonus(c.Phase);
        return sw / (sw + jw);
    }

    static double[] Weights(Deck[] decks, DrawOptions c)
    {
        double sp = SectWeight(decks, c);
        return [sp, decks[1].Size > 0 ? 1 - sp : 0];
    }

    // Condition on the visible card received from pile k under v48 Check 甲 & Check 乙.
    // Rejected cards move to the bottom of the same pile (AppendBottom).
    public bool Observe(Deck[] decks, DrawOptions c, int k, int received)
    {
        var d = decks[k];
        if (!d.Remaining.ContainsKey(received)) return false;
        int n = d.Size;
        if (n <= 0) return false;

        // If no check can trigger and history is empty, pile remains uniform after top draw.
        bool anyCheck = !c.Top && !c.Deal && !c.Preference && (c.OutId > 0 || (c.First && c.Phase >= 2));
        if (!anyCheck && branches.Length == 1 && branches[0].Key == Empty) return true;

        Dictionary<Pair,double> next = [];
        foreach (var (pair, prior) in branches)
        {
            void Send(History updated, double p) =>
                Add(next, k == 0 ? new(updated, pair.Side) : new(pair.Sect, updated), prior * p);

            if (n == 1)
            {
                Heads(pair[k], d.Remaining, 1, (_, tail, p) => Send(tail, p), received);
                continue;
            }

            List<KeyValuePair<(int Id1, History Tail1, bool CheckBAfterA), double>> after1 = [];
            Heads(pair[k], d.Remaining, n, (id1, tail1, p1) =>
            {
                bool a1 = c.TriggersCheckA(id1);
                bool b1 = !a1 && c.TriggersCheckB(id1);
                if (!a1 && !b1)
                {
                    if (id1 == received) Send(tail1, p1);
                    return;
                }
                if (id1 != received || d.Remaining[id1] > 1)
                    after1.Add(new((id1, tail1, a1), p1));
            });

            foreach (var ((id1, tail1, checkBAfterA), p1) in Compact(after1, fast ? 8 : Width * 4))
            {
                var counts1 = new Dictionary<int,int>(d.Remaining);
                counts1[id1]--;
                if (counts1[id1] == 0) counts1.Remove(id1);

                if (!checkBAfterA || n < 3)
                {
                    Heads(tail1, counts1, n - 1, (_, tail2, p2) =>
                        Send(tail2.AppendBottom(id1), p1 * p2), received);
                    continue;
                }

                // Check 甲 moved id1 to bottom; now check 乙 on id2.
                List<KeyValuePair<(int Id2, History Tail2), double>> after2 = [];
                Heads(tail1, counts1, n - 1, (id2, tail2, p2) =>
                {
                    if (c.TriggersCheckB(id2))
                    {
                        if (id2 != received || counts1[id2] > 1)
                            after2.Add(new((id2, tail2), p1 * p2));
                    }
                    else if (id2 == received)
                    {
                        Send(tail2.AppendBottom(id1), p1 * p2);
                    }
                });

                foreach (var ((id2, tail2), p12) in Compact(after2, fast ? 8 : Width * 4))
                {
                    var counts2 = new Dictionary<int,int>(counts1);
                    counts2[id2]--;
                    if (counts2[id2] == 0) counts2.Remove(id2);
                    Heads(tail2, counts2, n - 2, (_, tail3, p3) =>
                        Send(tail3.AppendBottom(id1).AppendBottom(id2), p12 * p3), received);
                }
            }
        }
        return Update(decks, next);
    }

    // Predict next card distribution for one pile under v48 Check 甲 & Check 乙.
    Dictionary<int,double> PredictPile(Deck d, History history, DrawOptions c, bool applyPriority)
    {
        Dictionary<int,double> kept = [];
        int size = d.Size;
        if (size <= 0) return kept;

        var marked = history.Edits.Select(e => e.Id).ToHashSet();
        if (c.OutId > 0) marked.Add(c.OutId);

        Dictionary<int,int> groups = [], counts = [];
        Dictionary<int,bool> isCheckA = [];
        foreach (var (id, n) in d.Remaining)
        {
            bool a = c.TriggersCheckA(id);
            int label = marked.Contains(id) ? id : (a ? -1 : -2);
            counts[label] = counts.GetValueOrDefault(label) + n;
            isCheckA[label] = a;
            if (label < 0) groups[id] = label;
        }

        if (size == 1)
        {
            foreach (var (id, n) in d.Remaining)
                if (n > 0) kept[id] = 1.0;
            return kept;
        }

        Dictionary<(int Id1, History Tail1, bool CheckBAfterA), double> after1 = [];
        Heads(history, counts, size, (id1, tail1, p1) =>
        {
            bool a1 = isCheckA.GetValueOrDefault(id1);
            bool b1 = !a1 && id1 > 0 && c.TriggersCheckB(id1);
            if (!a1 && !b1)
            {
                Add(kept, id1, p1);
                return;
            }
            Add(after1, (id1, tail1, a1), p1);
        });

        foreach (var ((id1, tail1, checkBAfterA), p1) in Compact(after1, fast ? 6 : Width * 4))
        {
            counts[id1]--;
            if (!checkBAfterA || size < 3)
            {
                Heads(tail1, counts, size - 1, (id2, _, p2) => Add(kept, id2, p1 * p2));
            }
            else
            {
                Dictionary<(int Id2, History Tail2), double> after2 = [];
                Heads(tail1, counts, size - 1, (id2, tail2, p2) =>
                {
                    if (id2 > 0 && c.TriggersCheckB(id2))
                        Add(after2, (id2, tail2), p1 * p2);
                    else
                        Add(kept, id2, p1 * p2);
                });
                foreach (var ((id2, tail2), p12) in Compact(after2, fast ? 6 : Width * 4))
                {
                    counts[id2]--;
                    Heads(tail2, counts, size - 2, (id3, _, p3) => Add(kept, id3, p12 * p3));
                    counts[id2]++;
                }
            }
            counts[id1]++;
        }

        // Expand lumped groups back to individual card IDs proportional to remaining copies.
        var expanded = new Dictionary<int,double>(d.Remaining.Count);
        foreach (var (id, n) in d.Remaining)
        {
            if (groups.TryGetValue(id, out int label))
            {
                double mass = kept.GetValueOrDefault(label);
                if (mass > 0 && counts[label] > 0)
                    expanded[id] = mass * n / counts[label];
            }
            else
            {
                double mass = kept.GetValueOrDefault(id);
                if (mass > 0) expanded[id] = mass;
            }
        }
        double norm = expanded.Values.Sum();
        if (norm > 0 && Math.Abs(norm - 1.0) > 1e-12)
            foreach (int id in expanded.Keys.ToArray()) expanded[id] /= norm;

        if (applyPriority) d.ApplyPriorityBoost(expanded);
        return expanded;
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
                foreach (var (id, n) in d.Remaining)
                    if (match == 0 || c.Meta[id].Phase == c.Phase)
                        Add(result, id, weights[k] * n / (match == 0 ? d.Size : match));
            }
            return result;
        }

        Dictionary<(int,History), Dictionary<int,double>> cache = [];
        foreach (var (pair, p) in uniform ? Shuffled : branches)
        {
            for (int i = 0; i < 2; i++)
            {
                if (weights[i] == 0) continue;
                var history = pair[i];
                if (payment is { } pay && pay.K == i)
                    history = history.Cut(pay.Id, pay.N, decks[i].Remaining.GetValueOrDefault(pay.Id));
                if (!cache.TryGetValue((i, history), out var pileDist))
                    cache[(i, history)] = pileDist = PredictPile(decks[i], history, c, !uniform);
                foreach (var (id, prob) in pileDist)
                    Add(result, id, p * weights[i] * prob);
            }
        }
        return result;
    }
}
