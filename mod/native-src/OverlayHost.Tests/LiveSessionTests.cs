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
    [InlineData("exchanges", 0, 0.04)]
    [InlineData("exchanges", 1, 0.2)]
    [InlineData("pref_phase", 1, 1d / 31)]
    [InlineData("pref_side", 1, 1)]
    [InlineData("best_choice", true, 1d / 31)]
    [InlineData("heavenly_best_choice", true, 1d / 31)]
    public void Preferences_And_Retries_Apply_To_The_Offer_And_The_Next_Card(string key, object value, double expected)
    {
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
