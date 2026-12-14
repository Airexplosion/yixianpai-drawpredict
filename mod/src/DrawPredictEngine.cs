using System;
using System.Collections.Generic;
using System.Globalization;

namespace YxDrawPredict
{
    public sealed class CardInfo
    {
        public int BaseId;
        public string Name;
        public int Phase;
        public bool IsSideJob;
        public bool NoPoolRemove;
    }

    /// <summary>IL2CPP-safe int -> int map (no CLR value-type generic Dictionary).</summary>
    public sealed class IntIntMap
    {
        int[] _keys;
        int[] _vals;
        int _count;

        public int Count { get { return _count; } }

        public IntIntMap(int capacity = 32)
        {
            if (capacity < 8) capacity = 8;
            _keys = new int[capacity];
            _vals = new int[capacity];
            _count = 0;
        }

        public int KeyAt(int index) { return _keys[index]; }
        public int ValAt(int index) { return _vals[index]; }

        int IndexOf(int key)
        {
            for (int i = 0; i < _count; i++)
                if (_keys[i] == key) return i;
            return -1;
        }

        public bool Contains(int key) { return IndexOf(key) >= 0; }

        public int GetOrZero(int key)
        {
            int idx = IndexOf(key);
            return idx >= 0 ? _vals[idx] : 0;
        }

        public void Set(int key, int value)
        {
            int idx = IndexOf(key);
            if (idx >= 0) { _vals[idx] = value; return; }
            if (_count == _keys.Length)
            {
                int cap = _keys.Length * 2;
                int[] nk = new int[cap];
                int[] nv = new int[cap];
                Array.Copy(_keys, nk, _count);
                Array.Copy(_vals, nv, _count);
                _keys = nk;
                _vals = nv;
            }
            _keys[_count] = key;
            _vals[_count] = value;
            _count++;
        }

        public void Remove(int key)
        {
            int idx = IndexOf(key);
            if (idx < 0) return;
            _count--;
            if (idx < _count)
            {
                _keys[idx] = _keys[_count];
                _vals[idx] = _vals[_count];
            }
        }

        public void Clear() { _count = 0; }

        public IntIntMap Clone()
        {
            var copy = new IntIntMap(_count > 8 ? _count : 8);
            Array.Copy(_keys, copy._keys, _count);
            Array.Copy(_vals, copy._vals, _count);
            copy._count = _count;
            return copy;
        }
    }

    /// <summary>IL2CPP-safe int -> double map.</summary>
    public sealed class IntDoubleMap
    {
        int[] _keys;
        double[] _vals;
        int _count;

        public int Count { get { return _count; } }

        public IntDoubleMap(int capacity = 32)
        {
            if (capacity < 8) capacity = 8;
            _keys = new int[capacity];
            _vals = new double[capacity];
            _count = 0;
        }

        public int KeyAt(int index) { return _keys[index]; }
        public double ValAt(int index) { return _vals[index]; }

        int IndexOf(int key)
        {
            for (int i = 0; i < _count; i++)
                if (_keys[i] == key) return i;
            return -1;
        }

        public bool TryGet(int key, out double val)
        {
            int idx = IndexOf(key);
            if (idx >= 0) { val = _vals[idx]; return true; }
            val = 0.0;
            return false;
        }

        public double GetOrZero(int key)
        {
            int idx = IndexOf(key);
            return idx >= 0 ? _vals[idx] : 0.0;
        }

        public void Set(int key, double value)
        {
            int idx = IndexOf(key);
            if (idx >= 0) { _vals[idx] = value; return; }
            if (_count == _keys.Length)
            {
                int cap = _keys.Length * 2;
                int[] nk = new int[cap];
                double[] nv = new double[cap];
                Array.Copy(_keys, nk, _count);
                Array.Copy(_vals, nv, _count);
                _keys = nk;
                _vals = nv;
            }
            _keys[_count] = key;
            _vals[_count] = value;
            _count++;
        }

        public void Add(int key, double delta)
        {
            int idx = IndexOf(key);
            if (idx >= 0) { _vals[idx] += delta; return; }
            Set(key, delta);
        }
    }

    /// <summary>IL2CPP-safe int -> double[] map for Ghost-Prefix distributions.</summary>
    internal sealed class GhostMap
    {
        int[] _keys = new int[16];
        double[][] _vals = new double[16][];
        int _count;

        public int Count { get { return _count; } }
        public int KeyAt(int i) { return _keys[i]; }
        public double[] ValAt(int i) { return _vals[i]; }

        int IndexOf(int key)
        {
            for (int i = 0; i < _count; i++)
                if (_keys[i] == key) return i;
            return -1;
        }

        public double[] GetOrNull(int key)
        {
            int idx = IndexOf(key);
            return idx >= 0 ? _vals[idx] : null;
        }

        public void Set(int key, double[] val)
        {
            int idx = IndexOf(key);
            if (idx >= 0) { _vals[idx] = val; return; }
            if (_count == _keys.Length)
            {
                int cap = _keys.Length * 2;
                int[] nk = new int[cap];
                double[][] nv = new double[cap][];
                Array.Copy(_keys, nk, _count);
                Array.Copy(_vals, nv, _count);
                _keys = nk;
                _vals = nv;
            }
            _keys[_count] = key;
            _vals[_count] = val;
            _count++;
        }

        public void Remove(int key)
        {
            int idx = IndexOf(key);
            if (idx < 0) return;
            _count--;
            if (idx < _count)
            {
                _keys[idx] = _keys[_count];
                _vals[idx] = _vals[_count];
            }
        }

        public void Clear() { _count = 0; }

        public GhostMap Clone()
        {
            var copy = new GhostMap();
            if (_count > copy._keys.Length)
            {
                copy._keys = new int[_count];
                copy._vals = new double[_count][];
            }
            Array.Copy(_keys, copy._keys, _count);
            Array.Copy(_vals, copy._vals, _count);
            copy._count = _count;
            return copy;
        }
    }

    /// <summary>IL2CPP-safe int set.</summary>
    public sealed class IntSet
    {
        int[] _items = new int[16];
        int _count;

        public int Count { get { return _count; } }
        public int At(int i) { return _items[i]; }

        public bool Contains(int val)
        {
            for (int i = 0; i < _count; i++)
                if (_items[i] == val) return true;
            return false;
        }

        public bool Add(int val)
        {
            if (Contains(val)) return false;
            if (_count == _items.Length)
            {
                int[] next = new int[_items.Length * 2];
                Array.Copy(_items, next, _count);
                _items = next;
            }
            _items[_count++] = val;
            return true;
        }

        public void Clear() { _count = 0; }
    }

    /// <summary>IL2CPP-safe int -> CardInfo map.</summary>
    public sealed class CardMetaMap
    {
        int[] _keys = new int[64];
        CardInfo[] _vals = new CardInfo[64];
        int _count;

        public int Count { get { return _count; } }
        public int KeyAt(int i) { return _keys[i]; }
        public CardInfo ValAt(int i) { return _vals[i]; }

        public CardInfo GetOrNull(int key)
        {
            for (int i = 0; i < _count; i++)
                if (_keys[i] == key) return _vals[i];
            return null;
        }

        public void Set(int key, CardInfo info)
        {
            for (int i = 0; i < _count; i++)
                if (_keys[i] == key) { _vals[i] = info; return; }
            if (_count == _keys.Length)
            {
                int cap = _keys.Length * 2;
                int[] nk = new int[cap];
                CardInfo[] nv = new CardInfo[cap];
                Array.Copy(_keys, nk, _count);
                Array.Copy(_vals, nv, _count);
                _keys = nk;
                _vals = nv;
            }
            _keys[_count] = key;
            _vals[_count] = info;
            _count++;
        }
    }

    internal static class Marginal
    {
        internal static double Branch(double[] ghosts, int live, int other, bool match, double[] posterior)
        {
            double probability = 0.0;
            for (int h = 0; h < ghosts.Length; h++)
            {
                double weight = ghosts[h];
                for (int left = h; weight > 0.0 && left >= 0; left--)
                {
                    double total = (double)live + other + left;
                    if (total == 0.0) break;
                    double mass = match ? (left == 0 ? weight * live / total : 0.0) : weight * other / total;
                    probability += mass;
                    if (posterior != null) posterior[left] += mass;
                    weight *= (live + left) / total;
                }
            }
            if (posterior != null && probability > 0.0)
                for (int i = 0; i < posterior.Length; i++) posterior[i] /= probability;
            return probability;
        }
    }

    public sealed class DeckTracker
    {
        public int CumulativeAdded { get; private set; }
        public IntIntMap Remaining { get; private set; }
        public IntIntMap InitialAtShuffle { get; private set; }
        public IntIntMap FrontRemovedSinceShuffle { get; private set; }
        public int DrawnFromTopSinceShuffle { get; private set; }

        GhostMap _ghosts = new GhostMap();
        int _size;
        bool _initialized;
        internal bool HasBias { get { return _ghosts.Count > 0; } }
        internal int Size { get { return _size; } }

        public DeckTracker()
        {
            Remaining = new IntIntMap();
            InitialAtShuffle = new IntIntMap();
            FrontRemovedSinceShuffle = new IntIntMap();
        }

        void Insert(int id, int n)
        {
            int live = Remaining.GetOrZero(id);
            double[] prior = _ghosts.GetOrNull(id);
            if (prior != null)
            {
                double fraction = (double)live / (live + n);
                double[] next = new double[prior.Length];
                for (int h = 0; h < prior.Length; h++) next[h] = prior[h] * fraction;
                next[0] += 1.0 - fraction;
                _ghosts.Set(id, next);
            }
            Remaining.Set(id, live + n);
            _size += n;
        }

        void Remove(int id, int n)
        {
            int left = Remaining.GetOrZero(id) - n;
            if (left > 0) Remaining.Set(id, left);
            else
            {
                Remaining.Remove(id);
                _ghosts.Remove(id);
            }
            _size -= n;
        }

        void RemoveFront(int id, int n)
        {
            int cur = Remaining.GetOrZero(id);
            if (n < cur)
            {
                double[] prior = _ghosts.GetOrNull(id);
                if (prior == null) prior = new double[] { 1.0 };
                double[] next = new double[prior.Length + n];
                Array.Copy(prior, 0, next, n, prior.Length);
                _ghosts.Set(id, next);
            }
            Remove(id, n);
        }

        internal void DrawTop(int id)
        {
            int gCount = _ghosts.Count;
            int[] tracked = new int[gCount];
            for (int i = 0; i < gCount; i++) tracked[i] = _ghosts.KeyAt(i);
            for (int i = 0; i < gCount; i++)
            {
                int target = tracked[i];
                int live = Remaining.GetOrZero(target);
                double[] prior = _ghosts.GetOrNull(target);
                if (prior == null) continue;
                double[] next = new double[prior.Length];
                Marginal.Branch(prior, live, _size - live, target == id, next);
                _ghosts.Set(target, next);
            }
            Remove(id, 1);
        }

        public void SyncSnapshot(IntIntMap liveCounts, bool isBreakthrough,
                                 bool exchangeOccurred, int exchangedOutBaseId, int initialMass = 0)
        {
            for (int i = 0; i < liveCounts.Count; i++)
            {
                int id = liveCounts.KeyAt(i);
                int cnt = liveCounts.ValAt(i);
                if (cnt < 0) throw new ArgumentOutOfRangeException("liveCounts");
                int gain = cnt - Remaining.GetOrZero(id);
                if (gain <= 0) continue;
                CumulativeAdded += gain;
                Insert(id, gain);
            }

            // Joining after the opening deal must not change the selection weights.
            if (CumulativeAdded < initialMass) CumulativeAdded = initialMass;
            int prevCount = Remaining.Count;
            int[] prevIds = new int[prevCount];
            for (int i = 0; i < prevCount; i++) prevIds[i] = Remaining.KeyAt(i);

            if (isBreakthrough || !_initialized)
            {
                for (int i = 0; i < prevCount; i++)
                {
                    int id = prevIds[i];
                    int drop = Remaining.GetOrZero(id) - liveCounts.GetOrZero(id);
                    if (drop > 0) Remove(id, drop);
                }
                InitialAtShuffle = Remaining.Clone();
                FrontRemovedSinceShuffle.Clear();
                _ghosts.Clear();
                DrawnFromTopSinceShuffle = 0;
                _initialized = true;
                return;
            }

            for (int i = 0; i < prevCount; i++)
            {
                int id = prevIds[i];
                int drop = Remaining.GetOrZero(id) - liveCounts.GetOrZero(id);
                if (drop > 0 && exchangeOccurred && (id == exchangedOutBaseId || drop >= 2))
                {
                    RemoveFront(id, drop);
                    FrontRemovedSinceShuffle.Set(id, FrontRemovedSinceShuffle.GetOrZero(id) + drop);
                }
            }
            for (int i = 0; i < prevCount; i++)
            {
                int id = prevIds[i];
                int drop = Remaining.GetOrZero(id) - liveCounts.GetOrZero(id);
                for (int j = 0; j < drop; j++) DrawTop(id);
                if (drop > 0) DrawnFromTopSinceShuffle += drop;
            }
        }

        internal DeckTracker Project(int outId, int removeMax)
        {
            var copy = new DeckTracker();
            copy.Remaining = Remaining.Clone();
            copy._ghosts = _ghosts.Clone();
            copy._size = _size;
            int cur = Remaining.GetOrZero(outId);
            int n = removeMax < cur ? removeMax : cur;
            if (n > 0) copy.RemoveFront(outId, n);
            return copy;
        }

        internal IntDoubleMap Top(bool ordered)
        {
            var result = new IntDoubleMap(Remaining.Count);
            if (_size <= 0) return result;
            double biasedMass = 0.0;
            int ordinary = _size;
            if (ordered)
            {
                for (int i = 0; i < Remaining.Count; i++)
                {
                    int id = Remaining.KeyAt(i);
                    double[] prior = _ghosts.GetOrNull(id);
                    if (prior == null) continue;
                    int live = Remaining.ValAt(i);
                    double p = Marginal.Branch(prior, live, _size - live, true, null);
                    result.Set(id, p);
                    biasedMass += p;
                    ordinary -= live;
                }
            }
            double remMass = 1.0 - biasedMass;
            if (remMass < 0.0) remMass = 0.0;
            double scale = ordinary == 0 ? 0.0 : remMass / ordinary;
            double total = biasedMass + ordinary * scale;
            if (total <= 0.0) return result;
            for (int i = 0; i < Remaining.Count; i++)
            {
                int id = Remaining.KeyAt(i);
                double p;
                if (!result.TryGet(id, out p)) p = Remaining.ValAt(i) * scale;
                result.Set(id, p / total);
            }
            return result;
        }

        internal bool IsBiased(int id) { return _ghosts.GetOrNull(id) != null; }

        /// <summary>
        /// Exact O(K) aggregated next-top distribution after drawing any ordinary (non-ghost) card
        /// with weight w_i (total M = sum w_i). Algebraically identical to summing DrawTop(i)+Top(true)
        /// over every ordinary card i, but ~60x faster under ILRuntime!
        /// </summary>
        internal void MixAfterOrdinaryDraws(IntDoubleMap result, IntDoubleMap ordinaryWeights, double totalWeight)
        {
            if (totalWeight <= 0.0 || _size <= 1) return;
            int gCount = _ghosts.Count;
            int newSize = _size - 1;
            int ordinaryCount = _size;
            double biasedMass = 0.0;
            int[] gIds = new int[gCount];
            double[] gProbs = new double[gCount];

            for (int i = 0; i < gCount; i++)
            {
                int gid = _ghosts.KeyAt(i);
                int live = Remaining.GetOrZero(gid);
                double[] prior = _ghosts.ValAt(i);
                double[] post = new double[prior.Length];
                Marginal.Branch(prior, live, _size - live, false, post);
                double p = Marginal.Branch(post, live, newSize - live, true, null);
                gIds[i] = gid;
                gProbs[i] = p;
                biasedMass += p;
                ordinaryCount -= live;
            }

            double remMass = 1.0 - biasedMass;
            if (remMass < 0.0) remMass = 0.0;
            int remOrdinary = ordinaryCount - 1;
            double totalProb = biasedMass + (remOrdinary > 0 ? remMass : 0.0);
            if (totalProb <= 0.0) return;

            for (int i = 0; i < gCount; i++)
                result.Add(gIds[i], totalWeight * (gProbs[i] / totalProb));

            if (remOrdinary <= 0 || remMass <= 0.0) return;
            double factor = (remMass / totalProb) / remOrdinary;
            for (int i = 0; i < Remaining.Count; i++)
            {
                int id = Remaining.KeyAt(i);
                if (_ghosts.GetOrNull(id) != null) continue;
                int r = Remaining.ValAt(i);
                double wSelf = ordinaryWeights.GetOrZero(id);
                double mass = (totalWeight * r - wSelf) * factor;
                if (mass > 0.0) result.Add(id, mass);
            }
        }

        public IntDoubleMap ComputeTopProbs(int hypotheticalOutBaseId, int removeMax)
        {
            return Project(hypotheticalOutBaseId, removeMax).Top(true);
        }
    }

    public sealed class CardProbRow
    {
        public int BaseId, Phase, Remaining, FrontRemoved;
        public string Name;
        public bool IsSideJob;
        public double OrderProb, UniformProb;
        public double Delta { get { return OrderProb - UniformProb; } }
    }

    public sealed class PredictionResult
    {
        public double SectSelectProb, SideSelectProb;
        public double[] PhaseOrderProbs = new double[6];
        public double[] PhaseUniformProbs = new double[6];
        public List<CardProbRow> Cards = new List<CardProbRow>();
    }

    public sealed class HandAdviceRow
    {
        public int OutBaseId;
        public string OutName;
        public double TargetProb, DeltaVsWorst, CurrentPhaseProb;
    }

    public static class PredictionEngine
    {
        static void Mix(IntDoubleMap result, IntDoubleMap law, double mass)
        {
            for (int i = 0; i < law.Count; i++)
                result.Add(law.KeyAt(i), law.ValAt(i) * mass);
        }

        static IntDoubleMap Predict(DeckTracker[] decks, double[] weights,
            CardMetaMap meta, int phase, bool first, bool ordered)
        {
            var result = new IntDoubleMap(64);
            var top = new IntDoubleMap[] { decks[0].Top(ordered), decks[1].Top(ordered) };
            for (int k = 0; k < 2; k++)
            {
                int size = decks[k].Size;
                if (size <= 0) continue;
                double otherDeckMass = 0.0;
                double uniformRedrawMass = 0.0;
                double ordinaryRedrawTotal = 0.0;
                IntDoubleMap ordinaryRedrawWeights = null;
                IntDoubleMap tk = top[k];
                bool useOrderedReroll = ordered && decks[k].HasBias && size > 1;
                for (int i = 0; i < tk.Count; i++)
                {
                    int id = tk.KeyAt(i);
                    double mass = weights[k] * tk.ValAt(i);
                    CardInfo ci = meta.GetOrNull(id);
                    int cardPhase = ci != null ? ci.Phase : phase;
                    bool reselect = first && cardPhase < phase && cardPhase <= 2;
                    double chance = 0.0;
                    if (reselect) chance = 1.0;
                    else if (cardPhase < phase)
                    {
                        double denom = phase == 2 ? 512.0 : 1024.0;
                        chance = size / denom;
                        if (chance > 1.0) chance = 1.0;
                    }

                    result.Add(id, mass * (1.0 - chance));
                    if (chance == 0.0 || mass == 0.0) continue;
                    double redraw = mass * chance;
                    if (reselect)
                    {
                        otherDeckMass += redraw * weights[1 - k];
                        redraw *= weights[k];
                    }
                    if (!ordered || !decks[k].HasBias) uniformRedrawMass += redraw;
                    else
                    {
                        result.Add(id, redraw / size);
                        if (useOrderedReroll)
                        {
                            double wNext = redraw * (size - 1) / size;
                            if (decks[k].IsBiased(id))
                            {
                                DeckTracker after = decks[k].Project(0, 0);
                                after.DrawTop(id);
                                Mix(result, after.Top(true), wNext);
                            }
                            else
                            {
                                if (ordinaryRedrawWeights == null) ordinaryRedrawWeights = new IntDoubleMap(tk.Count);
                                ordinaryRedrawWeights.Add(id, wNext);
                                ordinaryRedrawTotal += wNext;
                            }
                        }
                    }
                }
                if (ordinaryRedrawTotal > 0.0)
                    decks[k].MixAfterOrdinaryDraws(result, ordinaryRedrawWeights, ordinaryRedrawTotal);
                if (otherDeckMass > 0.0) Mix(result, top[1 - k], otherDeckMass);
                if (uniformRedrawMass > 0.0) Mix(result, top[k], uniformRedrawMass);
            }
            return result;
        }

        public static PredictionResult PredictNextExchange(DeckTracker sect, DeckTracker side,
            CardMetaMap meta, int currentPhase, bool isFirstExchange, int outBaseId)
        {
            if (currentPhase < 1 || currentPhase > 5) throw new ArgumentOutOfRangeException("currentPhase");
            CardInfo payment = meta.GetOrNull(outBaseId);
            bool remove = payment != null && !payment.NoPoolRemove;
            var decks = new DeckTracker[]
            {
                sect.Project(outBaseId, remove && !payment.IsSideJob ? 3 : 0),
                side.Project(outBaseId, remove && payment.IsSideJob ? 2 : 0)
            };
            var result = new PredictionResult();
            if (decks[0].Size == 0 && decks[1].Size == 0) return result;
            double total = (double)sect.CumulativeAdded + side.CumulativeAdded;
            if (decks[1].Size == 0) result.SectSelectProb = 1.0;
            else if (decks[0].Size == 0) result.SectSelectProb = 0.0;
            else result.SectSelectProb = total > 0.0 ? sect.CumulativeAdded / total : 0.5;
            result.SideSelectProb = 1.0 - result.SectSelectProb;

            var weights = new double[] { result.SectSelectProb, result.SideSelectProb };
            IntDoubleMap order = Predict(decks, weights, meta, currentPhase, isFirstExchange, true);
            IntDoubleMap uniform = Predict(decks, weights, meta, currentPhase, isFirstExchange, false);

            for (int i = 0; i < order.Count; i++)
            {
                int id = order.KeyAt(i);
                CardInfo info = meta.GetOrNull(id);
                bool isSide = info != null && info.IsSideJob;
                int cPhase = info != null ? info.Phase : currentPhase;
                string cName = info != null && info.Name != null ? info.Name : id.ToString(CultureInfo.InvariantCulture);

                DeckTracker observed = isSide ? side : sect;
                DeckTracker projected = decks[isSide ? 1 : 0];
                int rem = projected.Remaining.GetOrZero(id);
                int frontRem = observed.FrontRemovedSinceShuffle.GetOrZero(id)
                    + (observed.Remaining.GetOrZero(id) - rem);

                var row = new CardProbRow
                {
                    BaseId = id,
                    Name = cName,
                    Phase = cPhase,
                    IsSideJob = isSide,
                    Remaining = rem,
                    FrontRemoved = frontRem,
                    OrderProb = order.ValAt(i),
                    UniformProb = uniform.GetOrZero(id)
                };
                if (cPhase >= 1 && cPhase <= 5)
                {
                    result.PhaseOrderProbs[cPhase] += row.OrderProb;
                    result.PhaseUniformProbs[cPhase] += row.UniformProb;
                }
                int pos = result.Cards.Count;
                for (; pos > 0 && result.Cards[pos - 1].OrderProb < row.OrderProb; pos--) { }
                result.Cards.Insert(pos, row);
            }
            return result;
        }

        static IntDoubleMap PredictOrderedOnly(DeckTracker sect, DeckTracker side,
            CardMetaMap meta, int currentPhase, bool isFirstExchange, int outBaseId)
        {
            CardInfo payment = meta.GetOrNull(outBaseId);
            bool remove = payment != null && !payment.NoPoolRemove;
            var decks = new DeckTracker[]
            {
                sect.Project(outBaseId, remove && !payment.IsSideJob ? 3 : 0),
                side.Project(outBaseId, remove && payment.IsSideJob ? 2 : 0)
            };
            if (decks[0].Size == 0 && decks[1].Size == 0) return new IntDoubleMap(8);
            double total = (double)sect.CumulativeAdded + side.CumulativeAdded;
            double sectProb;
            if (decks[1].Size == 0) sectProb = 1.0;
            else if (decks[0].Size == 0) sectProb = 0.0;
            else sectProb = total > 0.0 ? sect.CumulativeAdded / total : 0.5;
            var weights = new double[] { sectProb, 1.0 - sectProb };
            return Predict(decks, weights, meta, currentPhase, isFirstExchange, true);
        }

        public static List<HandAdviceRow> RankHandExchanges(DeckTracker sect, DeckTracker side,
            CardMetaMap meta, int currentPhase, bool isFirstExchange,
            int[] handBaseIds, int handCount, IntSet targetBaseIds)
        {
            var rows = new List<HandAdviceRow>();
            var seen = new IntSet();
            for (int i = 0; i < handCount; i++)
            {
                int id = handBaseIds[i];
                if (!seen.Add(id)) continue;
                IntDoubleMap order = PredictOrderedOnly(sect, side, meta, currentPhase, isFirstExchange, id);
                CardInfo info = meta.GetOrNull(id);
                string outName = info != null && info.Name != null
                    ? info.Name
                    : id.ToString(CultureInfo.InvariantCulture);
                double targetProb = 0.0;
                double curPhaseProb = 0.0;
                for (int j = 0; j < order.Count; j++)
                {
                    int cid = order.KeyAt(j);
                    double p = order.ValAt(j);
                    if (targetBaseIds.Contains(cid)) targetProb += p;
                    CardInfo ci = meta.GetOrNull(cid);
                    if (ci != null && ci.Phase == currentPhase) curPhaseProb += p;
                }
                var row = new HandAdviceRow
                {
                    OutBaseId = id,
                    OutName = outName,
                    TargetProb = targetProb,
                    CurrentPhaseProb = curPhaseProb
                };

                int pos = rows.Count;
                for (; pos > 0; pos--)
                {
                    HandAdviceRow prev = rows[pos - 1];
                    if (prev.TargetProb > row.TargetProb
                        || (prev.TargetProb == row.TargetProb && prev.CurrentPhaseProb >= row.CurrentPhaseProb))
                        break;
                }
                rows.Insert(pos, row);
            }
            if (rows.Count > 0)
            {
                double worst = rows[rows.Count - 1].TargetProb;
                for (int i = 0; i < rows.Count; i++)
                    rows[i].DeltaVsWorst = rows[i].TargetProb - worst;
            }
            return rows;
        }
    }
}
