using Xunit;
using YxDrawPredict;

namespace YxDrawPredict.Tests
{
    public sealed class DrawPredictEngineTests
    {
        [Fact]
        public void VoucherPhaseUsesPrintedIdOnlyForVouchers()
        {
            Assert.Equal(1, InitialPool.VoucherPhase(99000001));
            Assert.Equal(2, InitialPool.VoucherPhase(99010002));
            Assert.Equal(6, InitialPool.VoucherPhase(99050003));
            Assert.Equal(0, InitialPool.VoucherPhase(99010200));
            Assert.Equal(0, InitialPool.VoucherPhase(9010001));
        }

        static CardMetaMap MakeMeta()
        {
            var meta = new CardMetaMap();
            for (int p = 1; p <= 5; p++)
            {
                for (int i = 1; i <= 12; i++)
                {
                    int id = p * 1000 + i;
                    meta.Set(id, new CardInfo
                    {
                        BaseId = id,
                        Name = "Sect_P" + p + "_" + i,
                        Phase = p,
                        IsSideJob = false,
                        NoPoolRemove = false
                    });
                }
                for (int i = 1; i <= 3; i++)
                {
                    int id = 50000 + p * 100 + i;
                    meta.Set(id, new CardInfo
                    {
                        BaseId = id,
                        Name = "Side_P" + p + "_" + i,
                        Phase = p,
                        IsSideJob = true,
                        NoPoolRemove = false
                    });
                }
            }
            return meta;
        }

        [Fact]
        public void SparseFirstTurnKeepsUnseenCardsButNeverRefillsReportedZero()
        {
            var meta = new CardMetaMap();
            int[] ids = InitialPool.Ids(1);
            int[] jobs = InitialPool.Ids(5);
            for (int i = 0; i < ids.Length; i++)
                meta.Set(ids[i], new CardInfo { BaseId = ids[i], Phase = 1 + i / 12 });
            for (int i = 0; i < jobs.Length; i++)
                meta.Set(jobs[i], new CardInfo { BaseId = jobs[i], Phase = 1 + i / 3, IsSideJob = true });
            var counts = new IntIntMap();
            var jobCounts = new IntIntMap();
            counts.Set(ids[0], 6);
            counts.Set(ids[1], 0);
            var sect = new DeckTracker();
            var side = new DeckTracker();
            sect.SyncSnapshot(counts, true, false, 0, InitialPool.Complete(counts, meta, 1, 1));
            side.SyncSnapshot(jobCounts, true, false, 0, InitialPool.Complete(jobCounts, meta, 5, 1));
            Assert.Equal(96, sect.CumulativeAdded);
            Assert.Equal(86, sect.Size);
            Assert.Equal(24, side.Size);
            Assert.Equal(0, sect.Remaining.GetOrZero(ids[1]));
            Assert.Equal(8, sect.Remaining.GetOrZero(ids[11]));
            Assert.False(counts.Contains(ids[12]));
            var pred = PredictionEngine.PredictNextExchange(sect, side, meta, 1, true, 0);
            Assert.Equal(14, pred.Cards.Count);
            Assert.Equal(0.8, pred.SectSelectProb, 10);
            Assert.Equal(1.0, pred.PhaseOrderProbs[1], 10);
            var target = new IntSet();
            target.Add(ids[11]);
            var advice = PredictionEngine.RankHandExchanges(sect, side, meta, 1, true,
                new int[] { ids[0], jobs[0] }, 2, target);
            Assert.Equal(ids[0], advice[0].OutBaseId);
            Assert.True(advice[0].TargetProb > 0.0);
            InitialPool.Complete(jobCounts, meta, 5, 5);
            Assert.Equal(3, jobCounts.GetOrZero(2000012));
            Assert.Equal(3, jobCounts.GetOrZero(2000015));
            Assert.Equal(6, jobCounts.GetOrZero(2000013));
        }

        [Fact]
        public void TransferAndPresetAliasesMatchTheOfficialCountSlot()
        {
            Assert.Equal("天谕•守", InitialPool.TargetKey("天谕·攻"));
            Assert.Equal(11000003, InitialPool.CountKey(11000004));
            Assert.Equal(11000025, InitialPool.CountKey(11000026));
            Assert.Equal("金灵•巨鼎落", InitialPool.TargetKey("金灵·巨鼎"));
            Assert.Equal("崩拳•降龙", InitialPool.TargetKey("崩拳•绛龙"));
        }

        [Fact]
        public void CumulativeAddedDecouplesFromRemainingCounts()
        {
            var meta = MakeMeta();
            var sect = new DeckTracker();
            var side = new DeckTracker();

            var sInit = new IntIntMap();
            for (int i = 1; i <= 12; i++) sInit.Set(1000 + i, 8);
            var jInit = new IntIntMap();
            for (int i = 1; i <= 3; i++) jInit.Set(50100 + i, 8);

            sect.SyncSnapshot(sInit, true, false, 0);
            side.SyncSnapshot(jInit, true, false, 0);

            var sThin = new IntIntMap();
            sThin.Set(1001, 8); sThin.Set(1002, 8); sThin.Set(1003, 8); sThin.Set(1004, 6);
            var jThin = new IntIntMap();
            jThin.Set(50101, 1);
            sect.SyncSnapshot(sThin, false, false, 0);
            side.SyncSnapshot(jThin, false, false, 0);

            var res = PredictionEngine.PredictNextExchange(sect, side, meta, 1, false, 0);
            Assert.InRange(res.SideSelectProb, 0.1999, 0.2001);
            Assert.InRange(res.SectSelectProb, 0.7999, 0.8001);
        }

        [Fact]
        public void FrontRemovalMatchesExactCombinatorics()
        {
            var sect = new DeckTracker();
            var sInit = new IntIntMap();
            for (int i = 1; i <= 12; i++) sInit.Set(1000 + i, 8);
            sect.SyncSnapshot(sInit, true, false, 0);

            var top = sect.ComputeTopProbs(1001, 3);
            double expected = 70.0 / 3321960.0;
            Assert.InRange(top.GetOrZero(1001), expected - 1e-9, expected + 1e-9);
        }

        [Fact]
        public void FirstExchangeGuaranteedRerollLiftsHighPhaseProb()
        {
            var meta = MakeMeta();
            var sect = new DeckTracker();
            var side = new DeckTracker();

            var sInit = new IntIntMap();
            var jInit = new IntIntMap();
            for (int p = 1; p <= 5; p++)
            {
                int copies = p == 5 ? 6 : 8;
                for (int i = 1; i <= 12; i++) sInit.Set(p * 1000 + i, copies);
                for (int i = 1; i <= 3; i++) jInit.Set(50000 + p * 100 + i, copies);
            }
            sect.SyncSnapshot(sInit, true, false, 0);
            side.SyncSnapshot(jInit, true, false, 0);

            var first = PredictionEngine.PredictNextExchange(sect, side, meta, 5, true, 0);
            var sub = PredictionEngine.PredictNextExchange(sect, side, meta, 5, false, 0);

            Assert.True(first.PhaseOrderProbs[5] > sub.PhaseOrderProbs[5] + 0.03);
            Assert.True(first.PhaseOrderProbs[4] + first.PhaseOrderProbs[5] > sub.PhaseOrderProbs[4] + sub.PhaseOrderProbs[5] + 0.08);
        }

        [Fact]
        public void RankHandExchangesRecommendsNonTargetCardInTargetDeck()
        {
            var meta = MakeMeta();
            var sect = new DeckTracker();
            var side = new DeckTracker();

            var sInit = new IntIntMap();
            var jInit = new IntIntMap();
            for (int p = 1; p <= 5; p++)
            {
                int copies = p == 5 ? 6 : 8;
                for (int i = 1; i <= 12; i++) sInit.Set(p * 1000 + i, copies);
                for (int i = 1; i <= 3; i++) jInit.Set(50000 + p * 100 + i, copies);
            }
            sect.SyncSnapshot(sInit, true, false, 0);
            side.SyncSnapshot(jInit, true, false, 0);

            int[] hand = { 1001, 5001, 5002, 50101 };
            var targets = new IntSet();
            targets.Add(5001);

            var ranked = PredictionEngine.RankHandExchanges(sect, side, meta, 5, false, hand, hand.Length, targets);
            Assert.Equal(4, ranked.Count);
            Assert.Equal(5001, ranked[ranked.Count - 1].OutBaseId);
            Assert.False(meta.GetOrNull(ranked[0].OutBaseId).IsSideJob);
            Assert.NotEqual(5001, ranked[0].OutBaseId);
            Assert.True(ranked[0].DeltaVsWorst > 0.005);
        }

        [Fact]
        public void SyncSnapshotDetectsBreakthroughAndExchangeFrontRemoval()
        {
            var sect = new DeckTracker();
            var p1 = new IntIntMap();
            p1.Set(1001, 8); p1.Set(1002, 8); p1.Set(1003, 8);
            sect.SyncSnapshot(p1, true, false, 0);
            Assert.Equal(24, sect.CumulativeAdded);

            var afterEx = new IntIntMap();
            afterEx.Set(1001, 5); afterEx.Set(1002, 8); afterEx.Set(1003, 8);
            sect.SyncSnapshot(afterEx, false, true, 1001);
            Assert.Equal(3, sect.FrontRemovedSinceShuffle.GetOrZero(1001));

            var p2 = new IntIntMap();
            p2.Set(1001, 5); p2.Set(1002, 8); p2.Set(1003, 8); p2.Set(2001, 8);
            sect.SyncSnapshot(p2, true, false, 0);
            Assert.Equal(32, sect.CumulativeAdded);
            Assert.Equal(0, sect.FrontRemovedSinceShuffle.Count);
        }

        [Fact]
        public void AutoGrowthPlantsStayOneCopyAcrossAutoUpgrades()
        {
            // Plant Master growth cards (e.g. 剑枝竹 9000003, 神秘种子 9000006, mutated 硬枝竹 9000018)
            Assert.True(InitialPool.IsGrowthBaseId(9000003));
            Assert.True(InitialPool.IsGrowthBaseId(9000006));
            Assert.True(InitialPool.IsGrowthBaseId(9000018));
            // Non-growth Plant Master cards (灵植浇灌 9000014, 空间灵田 9000015) and sect cards are mergeable
            Assert.False(InitialPool.IsGrowthBaseId(9000014));
            Assert.False(InitialPool.IsGrowthBaseId(9000015));
            Assert.False(InitialPool.IsGrowthBaseId(1000001));

            // Auto-growing plants always count as 1 copy at Lv1/Lv2/Lv3
            Assert.Equal(1, InitialPool.CopiesForCard(0, true));
            Assert.Equal(1, InitialPool.CopiesForCard(1, true));
            Assert.Equal(1, InitialPool.CopiesForCard(2, true));

            // Normal mergeable cards still scale 1 -> 2 -> 4
            Assert.Equal(1, InitialPool.CopiesForCard(0, false));
            Assert.Equal(2, InitialPool.CopiesForCard(1, false));
            Assert.Equal(4, InitialPool.CopiesForCard(2, false));
        }

        [Fact]
        public void HaloSelectionPrefersLowestRarityBeforeCopies()
        {
            // Lv1 (rarity 0, copies 1) beats Lv2 (rarity 1, copies 1) for growth plants
            Assert.True(InitialPool.IsBetterHaloCandidate(0, 1, 1, 1));
            Assert.False(InitialPool.IsBetterHaloCandidate(1, 1, 0, 1));
            // Lv2 beats Lv3
            Assert.True(InitialPool.IsBetterHaloCandidate(1, 1, 2, 1));
            // Equal rarity breaks ties by smaller copies
            Assert.True(InitialPool.IsBetterHaloCandidate(1, 1, 1, 2));
            Assert.False(InitialPool.IsBetterHaloCandidate(1, 1, 1, 1));
        }
    }
}
