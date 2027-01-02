using Xunit;
using YxDraw;

public sealed class LiveSessionTests
{
    static LiveSessionEngine Session(bool english = false) =>
        new(new Catalog(AppContext.BaseDirectory, new Files(AppContext.BaseDirectory), english));

    static double Odds(JsonObject live, int id) =>
        live["card_probs"]!.AsArray().Single(c => c!["id"].Int() == id)!["order_prob"]!.GetValue<double>();

    static double Target(JsonObject live) => live["hand_advice"]![0]!["target_probability"]!.GetValue<double>();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreferRemainingCopiesAndOnlyFallBackAfterEligibilityChecks(bool ordered)
    {
        var engine = Session();
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":1,"replace_chance":2,"career_id":1,
             "pool_catalog":[{"id":1,"phase":1,"deck":"sect","name":"轻剑"},
                             {"id":2,"phase":1,"deck":"side","name":"地灵丹"},
                             {"id":3,"phase":1,"deck":"sect","name":"剑挡"},
                             {"id":4,"phase":1,"deck":"sect","name":"剑劈"}],
             "counts":[[1,0],[2,7],[3,8],[4,6]],"hand_cards":[{"id":1},{"id":2}]}
            """)!.AsObject();
        if (ordered) raw["exchanges"] = 0;
        var targets = new JsonArray("剑挡");
        int Pick() => engine.Process(raw,targets)["recommended_id"].Int();
        Assert.Equal(2, Pick());
        raw["counts"] = JsonNode.Parse("[[2,7],[3,8],[4,6]]");
        Assert.Equal(2, Pick()); // Sparse counter retains the last reported zero.
        raw["hand_cards"]![1]!["exchangeable"] = false;
        Assert.Equal(1, Pick());
        raw["hand_cards"]![1]!["exchangeable"] = true;
        targets.Add("地灵丹");
        Assert.Equal(1, Pick());
        targets.Add("轻剑");
        Assert.Equal(0, Pick());
        targets = new JsonArray("剑挡");
        raw["counts"] = JsonNode.Parse("[[1,0],[2,0],[3,8],[4,6]]");
        Assert.Equal(1, Pick());
        raw["counts"] = JsonNode.Parse("[[1,0],[2,5],[3,8],[4,6]]");
        Assert.Equal(2, Pick());
    }

    [Fact]
    public void RemainingCopiesTakePriorityEvenOverHigherOddsWithoutChangingReportedOdds()
    {
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":2,"exchanges":1,"replace_chance":1,"heavenly_best_choice":true,
             "pool_catalog":[{"id":1,"phase":1,"deck":"sect","name":"轻剑"},
                             {"id":2,"phase":1,"deck":"sect","name":"练笔"},
                             {"id":3,"phase":2,"deck":"sect","name":"剑挡"}],
             "counts":[[1,0],[2,7],[3,8]],"hand_cards":[{"id":1},{"id":2}]}
            """)!.AsObject();
        var live = Session().Process(raw, new JsonArray("剑挡"));
        Assert.Equal(2, live["recommended_id"].Int());
        var rows = live["hand_advice"]!.AsArray();
        Assert.Equal(2, rows[0]!["out_id"].Int());
        Assert.True(Target(live) < rows[1]!["target_probability"]!.GetValue<double>());
        Assert.Equal(0, rows[0]!["delta_vs_worst"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("exchanges", 0, 0.2)]
    [InlineData("exchanges", 1, 0.2)]
    [InlineData("pref_phase", 1, 0.2)]
    [InlineData("pref_side", 1, 1)]
    [InlineData("best_choice", true, 0.2)]
    [InlineData("heavenly_best_choice", true, 0.2)]
    public void Preferences_And_Retries_Apply_To_The_Offer_And_The_Next_Card(string key, object value, double expected)
    {
        // v48 Section 3 Step 6: 30-sect vs 1-side keeps fixed 456:114 (80%/20%) pile weight
        // even under pref_phase / best_choice / heavenly_best_choice, and Check 甲 never reselects pile.
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":5,"exchanges":0,"replace_chance":1,
             "pool_catalog":[{"id":1,"phase":5,"deck":"sect","name":"A","initial_copies":96},
                             {"id":2,"phase":1,"deck":"side","name":"B","initial_copies":24}],
             "counts":[[1,30],[2,1]],"hand_cards":[{"id":6000002,"name":"练笔"}]}
            """)!.AsObject();
        raw[key] = value is bool flag ? JsonValue.Create(flag) : JsonValue.Create((int)value);
        var live = Session().Process(raw, new JsonArray(2));
        Assert.Equal(expected, Odds(live,2), 12);
        Assert.Equal(expected, Target(live), 12);
    }

    [Fact]
    public void Early_Refund_Does_Not_Trigger_Heavenly_Best_Choice()
    {
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":5,"exchanges":1,"replace_chance":1,"heavenly_best_choice":true,
             "pool_catalog":[{"id":1,"phase":5,"deck":"sect","name":"A","initial_copies":6},
                             {"id":2,"phase":1,"deck":"sect","name":"B","initial_copies":8}],
             "counts":[[1,6],[2,8]],
             "hand_cards":[{"id":6000002,"name":"练笔"},{"id":421,"name":"融汇宝珠"}]}
            """)!.AsObject();
        var live = Session().Process(raw, new JsonArray(1));
        var advice = live["hand_advice"]!.AsArray().OfType<JsonObject>().ToDictionary(x => x["out_id"].Int(), x => x["target_probability"]!.GetValue<double>());
        // 融汇宝珠 refunds late -> triggers 天衍-计出万全 -> guaranteed phase 5 card A (1.0).
        Assert.Equal(1.0, advice[421], 12);
        // 练笔 refunds +2 early -> does NOT trigger 天衍-计出万全 -> ordinary draw 6/14.
        Assert.Equal(6d / 14, advice[6000002], 12);
    }

    [Fact]
    public void Generated_Reward_Preserves_CheckA_For_Next_Pile_Draw()
    {
        var engine = Session();
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":3,"exchanges":0,"replace_chance":2,"curiosity":0,
             "pool_catalog":[{"id":1,"phase":3,"deck":"sect","name":"A","initial_copies":8},
                             {"id":2,"phase":1,"deck":"sect","name":"B","initial_copies":8}],
             "counts":[[1,1],[2,1]],
             "hand_cards":[{"id":99000001,"name":"重宝现世","raw_id":99010001}]}
            """)!.AsObject();
        engine.Process(raw, []);
        // First exchange is a generated voucher (重宝现世) -> consumes FirstExchange, NOT FirstPileDraw!
        raw["exchanges"] = 1;
        raw["replace_chance"] = 1;
        raw["events"] = JsonNode.Parse("""[{"out":99000001,"out_raw_id":99010001,"id":99000101}]""");
        raw["hand_cards"] = JsonNode.Parse("""[{"id":99000101,"name":"Talisman"}]""");
        var live = engine.Process(raw, new JsonArray(1));
        // Pile is [A, B] (size 2). Because Check 甲 is still active and B is unheld, P(A) = 1.0!
        Assert.Equal(1.0, Odds(live, 1), 12);
    }

    [Fact]
    public void Catnip_Guarantee_Triggers_Even_When_Exchanging_Catnip()
    {
        var catalog = new Catalog(AppContext.BaseDirectory, new Files(AppContext.BaseDirectory), false);
        var catnip = new HandCard(34, "猫薄荷", 1, 34, 1);
        var rewards = ExchangeRewards.Generate(catnip, 5, 1, curiosity: 1, hadCatnip: false,
            leading: null, added: [], catalog).ToArray();
        Assert.Single(rewards);
        Assert.Equal((34, 1, 1.0), rewards[0]);
    }

    [Fact]
    public void Held_Slots_Exclude_Jade_Bottle_For_CheckA()
    {
        // B is in owned_counts (jade bottle) but NOT in held_slots -> Check 甲 still rejects B -> P(A) = 1.0.
        var raw = JsonNode.Parse("""
            {"connected":true,"phase":3,"exchanges":0,"replace_chance":1,
             "pool_catalog":[{"id":1,"phase":3,"deck":"sect","name":"A","initial_copies":8},
                             {"id":2,"phase":1,"deck":"sect","name":"B","initial_copies":8}],
             "counts":[[1,1],[2,1]],
             "owned_counts":[[2,1]],
             "held_slots":[],
             "hand_cards":[{"id":6000002,"name":"练笔"}]}
            """)!.AsObject();
        var live = Session().Process(raw, new JsonArray(1));
        Assert.Equal(1.0, Odds(live, 1), 12);
    }

    [Fact]
    public void Two_Exchanges_In_One_File_Are_Consumed_Only_Once()
    {
        var engine = Session();
        var raw = JsonNode.Parse("""
            {"connected":true,"exchanges":0,"replace_chance":4,"pref_side":2,
             "pool_catalog":[{"id":1,"phase":1,"deck":"sect","name":"A"},
                             {"id":2,"phase":1,"deck":"sect","name":"B"},
                             {"id":3,"phase":1,"deck":"sect","name":"C"},
                             {"id":4,"phase":1,"deck":"side","name":"J"}],
             "counts":[[1,4],[2,4],[3,1],[4,2]]}
            """)!.AsObject();
        engine.Process(raw, []);
        raw["counts"] = JsonNode.Parse("[[1,1],[2,1],[3,1],[4,0]]");
        raw["events"] = JsonNode.Parse("""[{"out":1,"id":4},{"out":2,"id":4}]""");
        raw["exchanges"] = 2;
        raw["replace_chance"] = 2;
        raw["pref_side"] = 0;
        Assert.Equal(91d / 630, Odds(engine.Process(raw, []),1), 12);
        Assert.Equal(91d / 630, Odds(engine.Process(raw, new JsonArray(3)),2), 12);
    }

    [Theory]
    [InlineData("top", "choice", 9d / 34)]
    [InlineData("choice", "top", 2d / 7)]
    public void Selecting_And_Drawing_The_Same_Name_Preserves_Order(string first, string second, double expected)
    {
        var engine = Session();
        var raw = JsonNode.Parse("""
            {"connected":true,"exchanges":0,"pref_side":1,
             "pool_catalog":[{"id":1,"phase":1,"deck":"sect","name":"A"},
                             {"id":2,"phase":1,"deck":"sect","name":"B"},
                             {"id":3,"phase":1,"deck":"side","name":"J"}],
             "counts":[[1,4],[2,3],[3,1]]}
            """)!.AsObject();
        engine.Process(raw, []);
        raw["exchanges"] = 1;
        raw["pref_side"] = 0;
        raw["counts"] = JsonNode.Parse("[[1,1],[2,1],[3,0]]");
        raw["events"] = new JsonArray(new JsonObject { ["out"]=1, ["id"]=3 },
            new JsonObject { ["kind"]=first, ["id"]=2 }, new JsonObject { ["kind"]=second, ["id"]=2 });
        Assert.Equal(expected, Odds(engine.Process(raw, []),1), 12);
    }

    [Theory]
    [InlineData(99000001, 99010001, "重宝现世", 0, 99000101, 0.3)]
    [InlineData(6000002, 6000002, "练笔", 1, 34, 0)]
    [InlineData(421, 421, "融汇宝珠", 1, 34, 1)]
    public void Generated_Rewards_Use_Printed_Phase_And_Refund_Timing(
        int id, int rawId, string name, int curiosity, int target, double expected)
    {
        var raw = new JsonObject
        {
            ["connected"]=true, ["exchanges"]=0, ["phase"]=5, ["replace_chance"]=1, ["curiosity"]=curiosity,
            ["hand_cards"]=new JsonArray(new JsonObject { ["id"]=id, ["name"]=name, ["raw_id"]=rawId }),
            ["pool_catalog"]=JsonNode.Parse("""[{"id":1,"name":"A","phase":5,"deck":"sect"}]""")
        };
        Assert.Equal(expected, Target(Session().Process(raw, new JsonArray(target))), 12);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void English_Names_Keep_The_Same_Target_And_Quota(bool english)
    {
        var raw = JsonNode.Parse("""
            {"connected":true,"exchanges":0,"replace_chance":0,"luck":1,
             "pool_catalog":[{"id":1,"name":"调色","name_en":"Toning","phase":1,"deck":"side"}],
             "hand_cards":[{"id":6000002,"name":"练笔","name_en":"Practice Writing"}]}
            """)!.AsObject();
        var engine = Session(english);
        var targets = new JsonArray("调色*3");
        var live = engine.Process(raw, targets);
        var row = live["card_probs"]![0]!;
        Assert.Equal("调色", row["name"].Text());
        Assert.Equal(english ? "Toning" : null, row["name_en"].Text());
        Assert.Equal(1, Target(live));
        raw["owned_counts"] = JsonNode.Parse("[[1,3]]");
        Assert.Equal(0, Target(engine.Process(raw, targets)));
        raw["can_exchange"] = false;
        Assert.Empty(engine.Process(raw, targets)["hand_advice"]!.AsArray());
    }
}
