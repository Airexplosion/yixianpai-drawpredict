namespace YxDraw;

internal readonly record struct HandCard(int Id, string Name, int Copies, int RawId, int Level, bool Exchangeable = true)
{
    public int Cost(Card? card) => card == null ||
        Name is "练笔" or "以画入道" or "触类旁通" or "妙笔生花" or "融汇宝珠" ? 0 : card.Deck == "side" ? 2 : 3;
}

// Multiple exchanges can complete between file reads. Replay the costs and
// one-use effects in receipt order, starting with the previous snapshot.
internal struct ExchangeState(JsonObject raw, int chances, bool firstExchange, bool firstPileDraw)
{
    public bool FirstExchange = firstExchange;
    public bool FirstPileDraw = firstPileDraw;
    public bool HadCatnip = raw["had_catnip"].Bool() == true;
    int remaining = chances, luck = raw["luck"].Int(), curiosity = raw["curiosity"].Int();
    int sect = raw["pref_sect"].Int(), side = raw["pref_side"].Int(), phase = raw["pref_phase"].Int();
    readonly bool cloud = raw["shift_as_cloud"].Bool() == true, best = raw["best_choice"].Bool() == true;
    readonly bool heavenly = raw["heavenly_best_choice"].Bool() == true;
    readonly bool resonance = raw["perfectly_planned_resonance"].Bool() == true;
    public readonly bool Free => FirstExchange && cloud;

    public readonly DrawOptions Options(Dictionary<int,Card> meta, int level,
        HandCard? outCard = null, IReadOnlySet<int>? heldIds = null, int dualStudy = 0)
    {
        // v48 Section 3 Step 1 & Step 5: early refunds (练笔, 触类旁通) happen before the
        // 0-chance check, so they do not trigger 天衍-计出万全 ("last replace chance").
        bool earlyRefund = outCard?.Name is "练笔" or "触类旁通";
        bool lastChance = !Free && remaining == 1 && !earlyRefund;
        bool current = phase > 0 || (FirstExchange && best) || (lastChance && heavenly);
        return new(meta, level, FirstPileDraw, sect > 0 ? "sect" : side > 0 ? "side" : null,
            current, OutId: outCard?.Id ?? 0, HeldIds: heldIds, DualStudyCount: dualStudy);
    }

    // Early refunds precede Curiosity. Late refunds cannot prevent it.
    public int Spend(HandCard card)
    {
        bool useLuck = !Free && remaining == 0 && luck > 0;
        if (useLuck) luck--;
        else if (!Free && remaining > 0) remaining--;
        FirstExchange = false;
        remaining += card.Name switch { "练笔" => 2, "触类旁通" => 1, _ => 0 };
        int uses = 0;
        if (remaining == 0 && !useLuck && curiosity > 0)
        {
            uses = curiosity--;
            remaining++;
        }
        remaining += card.Name switch
        {
            "融汇宝珠" => card.Level == 2 ? 6 : 3,
            "玄冥之水" => 3,
            "算无遗策" => resonance ? 21 : 7,
            _ => 0
        };
        return uses;
    }

    public void ConsumePileDraw()
    {
        FirstPileDraw = false;
    }

    public void ConsumePreference()
    {
        if (sect > 0) sect--;
        if (side > 0) side--;
        if (phase > 0) phase--;
    }
}

internal static class ExchangeRewards
{
    // These draws generate a card independently of the remaining copies.
    // Rows are indexed by printed phase minus one, including the sixth tier.
    static readonly int[][] Talismans = [
        [99000100,99000107], [99000101,99000108,99000215], [99000102,99000109,99000112],
        [99000103,99000110,99000113], [99000104,99000106,99000114], [99000105,99000111,99000213]
    ];
    static readonly int[][] Pets = [
        [99000200,99000208], [99000201,99000209], [99000202,99000203,99000216],
        [99000205,99000207,99000212], [99000204,99000210], [99000206,99000211,99000214]
    ];
    static readonly int[][][] Secrets = [
        [[1000047,1000054], [1000048,1000055], [1000049,1000056,1000062],
         [1000050,1000051], [1000053,1000057,1000061], [1000052,1000058]],
        [[4000047,4000053], [4000048,4000054], [4000050,4000055],
         [4000056,4000051,4000064], [4000057,4000049,4000065], [4000058,4000052]],
        [[7000068,7000069,7000070,7000071,7000072], [7000063,7000048,7000049], [7000064,7000050,7000055],
         [7000046,7000051,7000047], [7000045,7000044], [7000052,7000065]],
        [[10000053,10000054], [10000055,10000056], [10000058,10000061],
         [10000057,10000060,10000067], [10000062,10000064], [10000065,10000066]]
    ];
    // Two cards per element in Wood, Fire, Earth, Metal, Water order.
    static readonly int[][] Jade = [
        [7000003,7000004,7000009,7000010,7000011,7000013,7000001,7000002,7000006,7000007],
        [7000018,7000017,7000021,7000022,7000023,7000024,7000016,7000015,7000019,7000037],
        [7000036,7000028,7000031,7000032,7000012,7000062,7000025,7000026,7000029,7000059],
        [7000061,7000027,7000038,7000039,7000040,7000033,7000034,7000035,7000030,7000020],
        [7000043,7000112,7000056,7000113,7000053,7000114,7000042,7000116,7000057,7000115]
    ];
    // Other jobs from Foundation onward, including plant variations.
    static readonly int[][] Analogy = [
        [],
        [2000006,2000005,2000004,3000005,3000006,3000004,5000006,5000005,5000004,8000004,8000005,8000006,
         9000008,9000006,9000009,11000009,11000023,11000007,9000016,9000018,9000021,9000022,9000027],
        [2000009,2000007,2000008,3000009,3000007,3000008,5000007,5000008,5000009,8000007,8000008,8000009,
         9000004,9000007,9000005,11000005,11000024,11000011,9000017,9000023],
        [2000011,2000010,2000012,3000010,3000011,3000012,5000010,5000011,5000012,8000011,8000010,8000016,
         9000010,9000012,9000013,11000013,11000014,11000025,9000020,9000024,9000026],
        [2000013,2000014,2000015,3000014,3000013,3000015,5000015,5000013,5000014,8000013,8000012,8000014,
         9000014,9000015,9000011,11000018,11000021,11000019,9000019,9000025]
    ];

    public static bool Generated(string name, int phase, int curiosity) =>
        curiosity > 0 || name is "以画入道" or "触类旁通" or "五行璞玉" or "重宝现世" or "灵宠认主" or "秘术传承" ||
        (name == "妙笔生花" && phase >= 3);

    public static IEnumerable<(int Id, int Phase, double Probability)> Generate(
        HandCard card, int phase, int group, int curiosity, bool hadCatnip, string? leading,
        IEnumerable<Card> added, Catalog catalog)
    {
        if (curiosity > 0)
        {
            // v48 Section 5: Catnip guarantee triggers even when exchanging out Catnip itself.
            if (curiosity == 1 && !hadCatnip)
            {
                yield return (34,1,1);
                yield break;
            }
            int gifts = card.Id is >= 33 and <= 37 ? 4 : 5;
            for (int id = 33; id <= 37; id++)
                if (id != card.Id) yield return (id,1,0.9/gifts);
            foreach (var table in new[] { Talismans, Pets })
            {
                int last = Math.Max(phase, Array.FindIndex(table, row => row.Contains(card.Id)) + 1);
                // Weight each tier before excluding the offered card.
                double Weight(int p) => table[p-1].Length / Math.Pow(p,1.5) * (p == last ? 2.0/3 : 1);
                double total = Enumerable.Range(1,last).Sum(Weight);
                for (int p = 1; p <= last; p++)
                {
                    var row = table[p-1];
                    double probability = 0.05 * Weight(p) / total / (row.Length - (row.Contains(card.Id) ? 1 : 0));
                    foreach (int id in row)
                        if (id != card.Id) yield return (id,p,probability);
                }
            }
        }
        else if (card.Name is "以画入道" or "妙笔生花")
        {
            // Names already added remain eligible even when exhausted.
            var choices = added.Where(c => card.Name == "以画入道" ? c.Deck == "sect" && c.Phase == phase :
                c.Phase >= 3 && c.Phase <= phase && c.Id is not (155 or 6000009 or 6000010 or 6000015 or 7000109 or >= 450 and <= 454))
                .DistinctBy(c => catalog.Key(c.Name)).ToArray();
            foreach (var c in choices) yield return (c.Id,c.Phase,1.0/choices.Length);
        }
        else if (card.Name is "五行璞玉" or "触类旁通")
        {
            bool jade = card.Name == "五行璞玉";
            int element = jade && leading is [var e,'灵',..] ? "木火土金水".IndexOf(e) : -1;
            var rows = jade ? Jade : Analogy;
            int count = element >= 0 ? 2 * phase : rows.Take(phase).Sum(row => row.Length);
            for (int i = 0; i < phase; i++)
                for (int j = 0; j < rows[i].Length; j++)
                    if (element < 0 || j / 2 == element) yield return (rows[i][j],i+1,1.0/count);
        }
        else
        {
            var table = card.Name switch
            {
                "重宝现世" => Talismans,
                "灵宠认主" => Pets,
                "秘术传承" when group is >= 1 and <= 4 => Secrets[group-1],
                _ => []
            };
            int printed = card.RawId / 10000 % 100;
            for (int i = printed; i < table.Length && i <= printed+1; i++)
                foreach (int id in table[i])
                    yield return (id,i+1,(i == printed ? 0.9 : 0.1) / table[i].Length);
        }
        // Empty lists (including a missing higher tier) yield Deviation Syndrome.
    }
}
