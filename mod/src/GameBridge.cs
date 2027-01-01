using System;
using System.Collections.Generic;
using System.Globalization;
using Proto;
using UnityEngine;

namespace YxDrawPredict
{
    public sealed class HandCardRef
    {
        public CardItem Item;
        public RectTransform Rt;
        public int BaseId;
        public int RawId;
        public bool Exchangeable;
        public int Copies;
        public int Rarity;
    }

    public sealed class Exchange
    {
        public int Out, Result;
    }

    public sealed class SeasonPoolCard
    {
        public int BaseId;
        public string Name;
        public int Phase;
        public bool IsSideJob;
        public int GroupId;
        public int InitialCopies;
    }

    public sealed class LiveSnapshot
    {
        public long BeginTs;
        public int SectId, CareerId;
        public int SectInitial, SideInitial;
        public int Round;
        public int Phase;
        public int ReplaceChance;
        public int CharacterId, DeckFirst, ChoiceType, ChoiceId;
        public int PrefSect, PrefSide, PrefPhase, Luck, Curiosity, Exchanges;
        public bool BestChoice, ShiftAsCloud, HeavenlyBestChoice, PerfectlyPlannedResonance;
        public bool HadCatnip, CanExchange;
        public List<Exchange> Events;
        public IntSet ReportedIds;
        public IntIntMap SectCounts;
        public IntIntMap SideCounts;
        public IntIntMap OwnedCounts;
        public IntIntMap HeldSlots;
        public List<HandCardRef> HandCards;
        public List<SeasonPoolCard> PoolCatalog;

        static bool SameCounts(IntIntMap a, IntIntMap b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!b.Contains(a.KeyAt(i)) || a.ValAt(i) != b.GetOrZero(a.KeyAt(i))) return false;
            return true;
        }

        static bool SameCatalog(List<SeasonPoolCard> a, List<SeasonPoolCard> b)
        {
            if (a == b) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                SeasonPoolCard x = a[i], y = b[i];
                if (x.BaseId != y.BaseId || x.Name != y.Name || x.Phase != y.Phase ||
                    x.InitialCopies != y.InitialCopies || x.IsSideJob != y.IsSideJob) return false;
            }
            return true;
        }

        public bool SameInputs(LiveSnapshot other)
        {
            if (other == null || HandCards == null || other.HandCards == null ||
                !SameCatalog(PoolCatalog, other.PoolCatalog) || BeginTs != other.BeginTs || Round != other.Round ||
                SectId != other.SectId || CareerId != other.CareerId || Phase != other.Phase ||
                ReplaceChance != other.ReplaceChance || HandCards.Count != other.HandCards.Count ||
                CharacterId != other.CharacterId || DeckFirst != other.DeckFirst ||
                ChoiceType != other.ChoiceType || ChoiceId != other.ChoiceId || Exchanges != other.Exchanges ||
                PrefSect != other.PrefSect || PrefSide != other.PrefSide || PrefPhase != other.PrefPhase ||
                Luck != other.Luck || Curiosity != other.Curiosity || HadCatnip != other.HadCatnip ||
                BestChoice != other.BestChoice || HeavenlyBestChoice != other.HeavenlyBestChoice ||
                ShiftAsCloud != other.ShiftAsCloud || PerfectlyPlannedResonance != other.PerfectlyPlannedResonance ||
                CanExchange != other.CanExchange ||
                ReportedIds.Count != other.ReportedIds.Count || !SameCounts(SectCounts, other.SectCounts) ||
                !SameCounts(SideCounts, other.SideCounts) || !SameCounts(OwnedCounts, other.OwnedCounts) ||
                !SameCounts(HeldSlots, other.HeldSlots))
                return false;
            for (int i = 0; i < ReportedIds.Count; i++)
                if (!other.ReportedIds.Contains(ReportedIds.At(i))) return false;
            for (int i = 0; i < HandCards.Count; i++)
                if (HandCards[i] == null || other.HandCards[i] == null ||
                    HandCards[i].RawId != other.HandCards[i].RawId ||
                    HandCards[i].Exchangeable != other.HandCards[i].Exchangeable ||
                    HandCards[i].Copies != other.HandCards[i].Copies)
                    return false;
            return true;
        }
    }

    /// <summary>
    /// Reads live game state from DeckCardCountItem, BattleManager, CardPanel, CardFactory,
    /// and the current season's exact card pool from ConfigManager.GetCardConfigs.
    /// </summary>
    public sealed class GameBridge
    {
        static readonly string[] NoPoolRemoveNames = { "练笔", "以画入道", "触类旁通", "妙笔生花", "融汇宝珠" };
        static readonly string[] ThreeCopyNames = { "洗髓丹", "锻体玄丹", "悟道丹" };

        int _cachedSeason = int.MinValue;
        int _cachedSect = -1;
        int _cachedCareer = -1;
        List<SeasonPoolCard> _cachedCatalog;

        CardPanel _panel;
        public Transform HandLayout { get { return _panel?.GetHanCardContainer(); } }

        public bool StillInHand(HandCardRef card)
        {
            return _panel != null && card.Rt != null && card.Item?.cardInfo?.id == card.RawId &&
                _panel.GetHandCards().Contains(card.Item);
        }
        long _begin;
        int _round, _exchanges, _pending;
        float _pendingSince;
        bool _hadCatnip;
        readonly List<Exchange> _events = new List<Exchange>();

        void StartRound(GameStatus gs)
        {
            if (_begin == gs.beginTs && _round == gs.round) return;
            if (_begin != gs.beginTs) _hadCatnip = false;
            _begin = gs.beginTs;
            _round = gs.round;
            _exchanges = _pending = 0;
            _events.Clear();
        }

        void Owned(int id)
        {
            // v48: Catnip guarantee is only cleared by receiving Catnip via exchange,
            // never by deal or non-exchange grants (e.g. "喵喵喵？").
        }

        void BeginExchange(int id)
        {
            var gs = BattleManager.Instance?.currentGameStatus;
            if (gs != null) StartRound(gs);
            _pending++;
            _pendingSince = Time.realtimeSinceStartup;
        }

        void Exchanged(int outgoing, int result)
        {
            if (_pending > 0) _pending--;
            if (outgoing == 0 || result == 0) return;
            if (BaseId(result) == 34) _hadCatnip = true;
            _exchanges++;
            // Keep the round's receipts in order. The overlay may miss an intermediate file.
            _events.Add(new Exchange { Out = outgoing, Result = result });
        }

        public void Detach()
        {
            if (_panel == null) return;
            try
            {
                _panel.onBeginReplaceCard.RemoveListener(BeginExchange);
                _panel.onReplaceCardSuccess.RemoveListener(Exchanged);
                _panel.onDealCard.RemoveListener(Owned);
            }
            catch (Exception) { }
            _panel = null;
            _pending = 0;
        }

        public bool ExchangePending()
        {
            // Payment and refunds precede the receipt. Failed requests have no success callback.
            if (_pending > 0 && Time.realtimeSinceStartup - _pendingSince < 3f) return true;
            _pending = 0;
            return false;
        }

        static int Value(Dictionary<int, int> map, int key)
        {
            int n;
            return map != null && map.TryGetValue(key, out n) ? Math.Max(0, n) : 0;
        }

        static bool CanExchange(LiveSnapshot snap, PlayerSelfInfoItem self, ReplaceArea area)
        {
            if (area == null || area.replaceChance < 0) return false;
            if (area.dreamCoralCountLabel != null && area.dreamCoralCountLabel.gameObject.activeInHierarchy)
                return self?.privateData?.dreamData?.dreamCoral > 0;
            if (area.replaceChance > 0 || snap.ShiftAsCloud || snap.Luck > 0) return true;
            if (self?.battlePlayerData?.talents == null) return false;
            if (self.HasTalent(270))
            {
                var costs = ConfigManager.GetTalentConfig(270)?.otherParams;
                if (costs != null && costs.Count > 1 &&
                    Value(self.battlePlayerData.permanentBuffTempDatas, (int)BuffType.TiPo) >= costs[1]) return true;
            }
            int life = self.battlePlayerData.life;
            if (self.HasTalent(210) && life > 1) return true;
            if (self.privateData == null || !self.HasXianMoStrategy(30019)) return false;
            var strategy = XianMoModule.GetStrategyConfig(30019)?.otherParams;
            return strategy != null && strategy.Count > 0 && life > strategy[0];
        }

        static bool IsNoPoolRemove(string name)
        {
            if (name == null) return false;
            for (int i = 0; i < NoPoolRemoveNames.Length; i++)
                if (name == NoPoolRemoveNames[i]) return true;
            return false;
        }

        static int InitialCopiesFor(string name, int phase)
        {
            if (name != null)
            {
                for (int i = 0; i < ThreeCopyNames.Length; i++)
                    if (name == ThreeCopyNames[i]) return 3;
            }
            return phase >= 5 ? 6 : 8;
        }

        public static int BaseId(int cardId)
        {
            try { return CardFactory.GetBaseCardId(cardId); }
            catch (Exception) { return cardId; }
        }

        public static CardInfo LookupCardInfo(int baseId)
        {
            try
            {
                CardConfig cc = CardFactory.FindCardConfig(baseId);
                if (cc == null) return null;
                int career = (int)cc.career;
                bool isSide = career >= 1 && career <= 7 && !((int)cc.sect >= 1 && (int)cc.sect <= 4);
                int phase = (int)cc.level;
                if (phase < 1) phase = 1;
                if (phase > 5) phase = 5;
                string nm = cc.name;
                if (nm == null) nm = baseId.ToString(CultureInfo.InvariantCulture);
                return new CardInfo
                {
                    BaseId = baseId,
                    Name = nm,
                    Phase = phase,
                    IsSideJob = isSide,
                    NoPoolRemove = IsNoPoolRemove(nm)
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool SeasonReady()
        {
            try { if (BattleManager.Instance != null) return true; }
            catch (Exception) { }
            try { return (int)OpenManager.seasonMec > 0; }
            catch (Exception) { return false; }
        }

        public List<SeasonPoolCard> LoadAllSeasonCards()
        {
            var list = new List<SeasonPoolCard>();
            var seen = new IntSet();
            try
            {
                List<CardConfig> configs = ConfigManager.GetCardConfigs((SeasonMechanismType)(-1), false);
                if (configs == null || configs.Count == 0)
                    configs = ConfigManager.GetCardConfigs(SeasonManager.currentModeSeasonMec, false);
                if (configs == null) return list;

                for (int i = 0; i < configs.Count; i++)
                {
                    CardConfig c = configs[i];
                    if (c == null || c.rarity != 0 || c.hidden || c.obsolete) continue;
                    int phase = (int)c.level;
                    if (phase < 1 || phase > 5) continue;
                    int sect = (int)c.sect;
                    int career = (int)c.career;
                    bool isSect = sect >= 1 && sect <= 4;
                    bool isSide = career >= 1 && career <= 7 && !isSect;
                    if (!isSect && !isSide) continue;

                    int id = InitialPool.CountKey(BaseId(c.id));
                    if (!seen.Add(id)) continue;

                    string nm = c.name != null ? c.name : id.ToString(CultureInfo.InvariantCulture);
                    list.Add(new SeasonPoolCard
                    {
                        BaseId = id,
                        Name = nm,
                        Phase = phase,
                        IsSideJob = isSide,
                        GroupId = isSide ? career : sect,
                        InitialCopies = InitialCopiesFor(nm, phase)
                    });
                }
            }
            catch (Exception) { return null; }
            // A partial config load can already exceed 40 entries.
            var groups = new IntSet();
            for (int i = 0; i < list.Count; i++)
                groups.Add(list[i].GroupId + (list[i].IsSideJob ? 4 : 0));
            return groups.Count == 11 ? list : null;
        }

        List<SeasonPoolCard> LoadSeasonCatalog(int sectId, int careerId, CardMetaMap metaCache)
        {
            int season = 0;
            try { season = (int)OpenManager.seasonMec; }
            catch (Exception)
            {
                try { season = (int)SeasonManager.currentModeSeasonMec; } catch (Exception) { season = 0; }
            }
            if (_cachedCatalog != null && _cachedSeason == season && _cachedSect == sectId && _cachedCareer == careerId)
                return _cachedCatalog;

            var list = new List<SeasonPoolCard>();
            var seen = new IntSet();
            try
            {
                List<CardConfig> configs = ConfigManager.GetCardConfigs((SeasonMechanismType)(-1), false);
                if (configs == null || configs.Count == 0)
                    configs = ConfigManager.GetCardConfigs(SeasonManager.currentModeSeasonMec, false);
                if (configs != null)
                {
                    for (int i = 0; i < configs.Count; i++)
                    {
                        CardConfig c = configs[i];
                        if (c == null || c.rarity != 0 || c.hidden || c.obsolete) continue;
                        int phase = (int)c.level;
                        if (phase < 1 || phase > 5) continue;

                        bool matchSect = (int)c.sect == sectId;
                        bool matchCareer = careerId > 0 && (int)c.career == careerId && ((int)c.sect < 1 || (int)c.sect > 4);
                        if (!matchSect && !matchCareer) continue;

                        int id = InitialPool.CountKey(BaseId(c.id));
                        if (!seen.Add(id)) continue;

                        bool isSide = matchCareer && !matchSect;
                        string nm = c.name != null ? c.name : id.ToString(CultureInfo.InvariantCulture);
                        int copies = InitialCopiesFor(nm, phase);

                        var entry = new SeasonPoolCard
                        {
                            BaseId = id,
                            Name = nm,
                            Phase = phase,
                            IsSideJob = isSide,
                            GroupId = isSide ? careerId : sectId,
                            InitialCopies = copies
                        };
                        list.Add(entry);

                        if (metaCache.GetOrNull(id) == null)
                        {
                            metaCache.Set(id, new CardInfo
                            {
                                BaseId = id,
                                Name = nm,
                                Phase = phase,
                                IsSideJob = isSide,
                                NoPoolRemove = IsNoPoolRemove(nm)
                            });
                        }
                    }
                }
            }
            catch (Exception) { list.Clear(); }

            // Do not freeze a partial title-screen list for the whole match.
            bool hasSide = careerId == 0;
            for (int i = 0; i < list.Count && !hasSide; i++)
                if (list[i].IsSideJob) hasSide = true;
            if (list.Count >= 40 && hasSide)
            {
                _cachedSeason = season;
                _cachedSect = sectId;
                _cachedCareer = careerId;
                _cachedCatalog = list;
            }
            return list;
        }

        static int CompleteFromCatalog(IntIntMap counts, IntSet reported, List<SeasonPoolCard> catalog, bool isSide, int phase)
        {
            int mass = 0;
            for (int i = 0; i < catalog.Count; i++)
            {
                SeasonPoolCard c = catalog[i];
                if (c.IsSideJob != isSide || c.Phase > phase) continue;
                mass += c.InitialCopies;
                if (!reported.Contains(c.BaseId) && counts.GetOrZero(c.BaseId) <= 0)
                    counts.Set(c.BaseId, c.InitialCopies);
            }
            return mass;
        }

        static int CompleteFallback(IntIntMap counts, CardMetaMap meta, int group, int phase,
                                    List<SeasonPoolCard> catalog)
        {
            int[] ids = InitialPool.Ids(group);
            if (ids == null) return 0;
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                CardInfo info = meta.GetOrNull(id);
                if (info == null)
                {
                    info = LookupCardInfo(id);
                    if (info == null) continue;
                    meta.Set(id, info);
                }
                // The off-thread tracker also needs the initially unseen slots.
                catalog.Add(new SeasonPoolCard {
                    BaseId = id, Name = info.Name, Phase = info.Phase, IsSideJob = group > 4,
                    GroupId = group > 4 ? group - 4 : group,
                    InitialCopies = InitialCopiesFor(info.Name, info.Phase)
                });
            }
            return InitialPool.Complete(counts, meta, group, phase);
        }

        static int CardRarity(CardItem item)
        {
            if (item == null) return 0;
            try
            {
                CardConfig cc = item.cardConfig;
                int cardId = item.cardInfo != null ? item.cardInfo.id : 0;
                if (cc == null && cardId > 0)
                    cc = CardFactory.FindCardConfig(cardId);
                if (cc != null && cc.rarity >= 0) return cc.rarity;
                if (cardId > 0) return CardFactory.GetCardRarity(cardId);
            }
            catch (Exception) { }
            return 0;
        }

        static bool IsAutoGrowthCard(CardConfig cc, int cardId)
        {
            if (cc != null && cc.subcategory == Subcategory.Growth) return true;
            int rawId = cardId > 0 ? cardId : (cc != null ? cc.id : 0);
            int baseId = rawId > 0 ? BaseId(rawId) : 0;
            if (baseId > 0 && (cc == null || baseId != cc.id))
            {
                try
                {
                    CardConfig baseCc = CardFactory.FindCardConfig(baseId);
                    if (baseCc != null && baseCc.subcategory == Subcategory.Growth) return true;
                }
                catch (Exception) { }
            }
            return baseId > 0 && InitialPool.IsGrowthBaseId(baseId);
        }

        static int CardCopies(CardItem item)
        {
            if (item == null) return 1;
            try
            {
                int cardId = item.cardInfo != null ? item.cardInfo.id : 0;
                CardConfig cc = item.cardConfig;
                if (cc == null && cardId > 0)
                    cc = CardFactory.FindCardConfig(cardId);
                int rarity = cc != null && cc.rarity >= 0
                    ? cc.rarity
                    : (cardId > 0 ? CardFactory.GetCardRarity(cardId) : 0);
                return InitialPool.CopiesForCard(rarity, IsAutoGrowthCard(cc, cardId));
            }
            catch (Exception) { }
            return 1;
        }

        static void RecordOwned(CardItem item, IntIntMap owned, IntIntMap heldSlots, IntSet seenSlots, CardMetaMap metaCache)
        {
            if (item == null || item.cardInfo == null || item.cardInfo.id <= 0) return;
            try
            {
                int slotKey = ((int)item.cardInfo.position) * 1024 + item.cardInfo.index;
                if (!seenSlots.Add(slotKey)) return;
                int bid = InitialPool.CountKey(BaseId(item.cardInfo.id));
                if (metaCache.GetOrNull(bid) == null)
                {
                    CardInfo ci = LookupCardInfo(bid);
                    if (ci != null) metaCache.Set(bid, ci);
                }
                int copies = CardCopies(item);
                owned.Set(bid, owned.GetOrZero(bid) + copies);
                if (heldSlots != null)
                    heldSlots.Set(bid, heldSlots.GetOrZero(bid) + 1);
            }
            catch (Exception) { }
        }

        public LiveSnapshot ReadLive(CardMetaMap metaCache)
        {
            BattleManager bm = null;
            try { bm = BattleManager.Instance; } catch (Exception) { return null; }
            if (bm == null) return null;
            GameStatus gs = null;
            try { gs = bm.currentGameStatus; } catch (Exception) { return null; }
            if (gs == null || gs.beginTs == 0L) return null;
            try
            {
                if (gs.isEnded || SceneLoader.currentSceneName != "Battle"
                    || bm.isSpectating || bm.isRealtimeSpectating || bm.replaying)
                    return null;
            }
            catch (Exception) { return null; }

            BattlePanel bp = null;
            CardPanel cp = null;
            try
            {
                bp = ILRPanelBase.FindILRPanel<BattlePanel>();
                cp = bp == null ? null : bp.FindILRSubPanel<CardPanel>();
            }
            catch (Exception) { return null; }
            if (cp == null) return null;

            DeckCardCountItem counter = null;
            try
            {
                var area = cp.replaceArea;
                if (area != null)
                    counter = area.FindILRComponent<DeckCardCountItem>("DeckCardCountItem");
            }
            catch (Exception) { counter = null; }

            int phase = 1, sectId = 0, careerId = 0;
            BattlePlayerData mainPlayer = null;
            try
            {
                mainPlayer = gs.GetMainPlayerData();
                if (mainPlayer != null)
                {
                    phase = (int)mainPlayer.level;
                    sectId = (int)mainPlayer.sect;
                    careerId = (int)mainPlayer.career;
                }
            }
            catch (Exception) { }
            if (sectId < 1 || sectId > 4) return null;
            if (careerId < 0 || careerId > 7) careerId = 0;
            if (phase < 1) phase = 1;
            if (phase > 5) phase = 5;

            StartRound(gs);
            if (_panel != cp)
            {
                Detach();
                _panel = cp;
                cp.onBeginReplaceCard.AddListener(BeginExchange);
                cp.onReplaceCardSuccess.AddListener(Exchanged);
                cp.onDealCard.AddListener(Owned);
            }
            var data = gs.playerPrivateData;
            var buffs = mainPlayer.permanentBuffTempDatas;
            var values = mainPlayer.talentTempDatas;
            // A mid-round attach may miss earlier exchanges.
            _exchanges = Math.Max(_exchanges, Value(buffs, (int)BuffType.HuanPaiJiShu));

            // Load current-season card catalog directly from the game's ConfigManager (cached per match/career).
            List<SeasonPoolCard> catalog = LoadSeasonCatalog(sectId, careerId, metaCache);

            var reported = new IntSet();
            var sectCounts = new IntIntMap(64);
            var sideCounts = new IntIntMap(32);

            if (counter != null && counter.hasCountsData && counter.cardCountDict != null)
            {
                foreach (KeyValuePair<int, int> kv in counter.cardCountDict)
                {
                    int id = InitialPool.CountKey(BaseId(kv.Key));
                    int cnt = kv.Value;
                    if (cnt < 0) cnt = 0;
                    CardInfo info = metaCache.GetOrNull(id);
                    if (info == null)
                    {
                        info = LookupCardInfo(id);
                        if (info == null) continue;
                        metaCache.Set(id, info);
                    }
                    if (info.Phase > phase) continue;
                    reported.Add(id);
                    if (info.IsSideJob)
                        sideCounts.Set(id, sideCounts.GetOrZero(id) + cnt);
                    else
                        sectCounts.Set(id, sectCounts.GetOrZero(id) + cnt);
                }
            }

            int sectInitial;
            int sideInitial;
            if (catalog.Count > 0)
            {
                sectInitial = CompleteFromCatalog(sectCounts, reported, catalog, false, phase);
                sideInitial = careerId == 0 ? 0 : CompleteFromCatalog(sideCounts, reported, catalog, true, phase);
            }
            else
            {
                sectInitial = CompleteFallback(sectCounts, metaCache, sectId, phase, catalog);
                sideInitial = careerId == 0 ? 0 : CompleteFallback(sideCounts, metaCache, 4 + careerId, phase, catalog);
            }

            var handCards = new List<HandCardRef>();
            var ownedCounts = new IntIntMap(32);
            var heldSlots = new IntIntMap(32);
            var seenSlots = new IntSet();
            bool versus = gs.IsVersusRelate();
            try
            {
                var rawHand = cp.GetHandCards();
                if (rawHand != null)
                {
                    for (int i = 0; i < rawHand.Count; i++)
                    {
                        try
                        {
                            var item = rawHand[i];
                            if (item == null || item.cardInfo == null || item.cardInfo.id <= 0) continue;
                            int bid = InitialPool.CountKey(BaseId(item.cardInfo.id));
                            if (metaCache.GetOrNull(bid) == null)
                            {
                                CardInfo ci = LookupCardInfo(bid);
                                if (ci != null) metaCache.Set(bid, ci);
                            }
                            int copies = CardCopies(item);
                            int rarity = CardRarity(item);
                            RecordOwned(item, ownedCounts, heldSlots, seenSlots, metaCache);
                            RectTransform rt = item.movableRT != null ? item.movableRT : item.transform as RectTransform;
                            int rawId = item.cardInfo.id;
                            handCards.Add(new HandCardRef {
                                Item = item, Rt = rt, BaseId = bid, RawId = rawId, Copies = copies, Rarity = rarity,
                                Exchangeable = rawId != 19 &&
                                    (!versus || (data?.versusData?.holeCards != null && data.IsHoleCard(rawId)))
                            });
                        }
                        catch (Exception) { /* A pooled card was destroyed during layout. */ }
                    }
                }
            }
            catch (Exception) { }

            int deckFirst = 0;
            try
            {
                var grids = cp.GetCardGrids();
                if (grids != null)
                {
                    for (int i = 0; i < grids.Count; i++)
                    {
                        var gr = grids[i];
                        if (gr == null) continue;
                        var card = gr.GetCard();
                        if (i == 0 && card?.cardInfo != null)
                            deckFirst = InitialPool.CountKey(BaseId(card.cardInfo.id));
                        RecordOwned(card, ownedCounts, heldSlots, seenSlots, metaCache);
                    }
                }
            }
            catch (Exception) { }

            try
            {
                var yp = bp.FindILRSubPanel<Talent199Panel>();
                if (yp != null && yp.cardGridContainer != null && yp.cardGridContainer.cardGrids != null)
                {
                    var yg = yp.cardGridContainer.cardGrids;
                    for (int i = 0; i < yg.Count; i++)
                    {
                        var gr = yg[i];
                        if (gr != null) RecordOwned(gr.GetCard(), ownedCounts, null, seenSlots, metaCache);
                    }
                }
            }
            catch (Exception) { }

            try
            {
                var drag = CardItem.draggingCard;
                if (drag != null) RecordOwned(drag, ownedCounts, heldSlots, seenSlots, metaCache);
            }
            catch (Exception) { }

            var self = bp.readyLayer?.playerSelfInfoItem;
            var choice = data?.cardSelectionData;
            int type = choice?.group != null ? (int)choice.group.type : -1;
            var snap = new LiveSnapshot
            {
                BeginTs = gs.beginTs,
                SectInitial = sectInitial,
                SideInitial = sideInitial,
                SectId = sectId,
                CareerId = careerId,
                Round = gs.round,
                Phase = phase,
                ReplaceChance = data?.replaceCardChance ?? 0,
                CharacterId = mainPlayer.characterId,
                DeckFirst = deckFirst,
                ChoiceType = type,
                ChoiceId = type == 0 || type == 6 ? InitialPool.CountKey(BaseId(choice.selected)) : 0,
                PrefSect = Value(buffs, (int)BuffType.HuanPaiYouXianMenPai),
                PrefSide = Value(buffs, (int)BuffType.HuanPaiYouXianFuzhi),
                PrefPhase = Value(buffs, (int)BuffType.HuanPaiYouXianJingJie),
                Luck = data?.qiYun ?? 0,
                Curiosity = Value(values, 129),
                BestChoice = mainPlayer.talents?.Contains(141) == true && Value(values, 141) > 0,
                ShiftAsCloud = mainPlayer.talents?.Contains(18) == true && Value(values, 18) > 0,
                HeavenlyBestChoice = self?.privateData != null && self.HasXianMoStrategy(7108),
                PerfectlyPlannedResonance = self?.privateData?.talentResonanceData?.selectionData != null &&
                    self.HasTalentResonance(121),
                HadCatnip = _hadCatnip,
                Exchanges = _exchanges,
                Events = _events,
                ReportedIds = reported,
                SectCounts = sectCounts,
                SideCounts = sideCounts,
                OwnedCounts = ownedCounts,
                HeldSlots = heldSlots,
                HandCards = handCards,
                PoolCatalog = catalog
            };
            snap.CanExchange = CanExchange(snap, self, cp.replaceArea);
            return snap;
        }
    }
}
