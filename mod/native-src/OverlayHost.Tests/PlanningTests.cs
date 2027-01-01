using Xunit;
using YxDraw;

// Drive the real API without the HTTP timer so the first reader of a new
// snapshot and the lifetime of a sharing violation are deterministic.
public sealed class PlanningTests : IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("yx-planning-");
    readonly Files files;
    readonly Api api;
    readonly string session;
    string[] Plan => File.ReadAllLines(files.FileName("live_plan.txt"));

    public PlanningTests()
    {
        files = new Files(dir.FullName);
        files.Write("planning.json", true);
        files.Write("live_targets.json", new JsonArray());
        files.Write("presets.json", JsonNode.Parse("""[{"name":"筑基","cards":["剑挡*3"]}]""")!);
        files.Write("routes.json", JsonNode.Parse("""
            {"enabled":true,"active_route":"自动","routes":[{"name":"自动","stages":{"2":"筑基"}}]}
            """)!);
        api = new Api(files, new Catalog(AppContext.BaseDirectory,files));
        Snapshot(1);
        api.SyncBackground();
        session = Plan[0];
        Assert.Equal([session,"0"], Plan);
    }

    public void Dispose() => dir.Delete(true);

    void Snapshot(int phase, int match = 123)
    {
        var raw = JsonNode.Parse("""
            {"connected":true,"sect_id":1,"round":1,"hand_cards":[{"id":2,"name":"剑挡"}],
             "pool_catalog":[{"id":2,"name":"剑挡","phase":1,"deck":"sect"}],"counts":[[2,7]]}
            """)!;
        raw["begin_ts"] = match;
        raw["phase"] = phase;
        files.Write("live_raw.json",raw);
    }

    void Click(string ids) => File.WriteAllText(files.FileName("live_clicks.txt"), $"{session}\n0\n{ids}");
    FileStream LockPlan() => File.Open(files.FileName("live_plan.txt"), FileMode.Open, FileAccess.Read, FileShare.None);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreviousClickPrecedesNewRoute(bool overlayFirst)
    {
        Click("2");
        Snapshot(2);
        if (overlayFirst)
            Assert.Equal("剑挡*3", api.Get("/api/overlay")!["active_targets"]![0].Text());
        else api.SyncBackground();
        api.SyncBackground();
        Assert.Equal("剑挡*3", Assert.Single(files.Load("live_targets.json")!.AsArray()).Text());
        Assert.Equal([session,"1","2"],Plan);
    }

    [Fact]
    public void UnboundPhaseKeepsClickButNewMatchDiscardsPendingClicks()
    {
        Click("2");
        Snapshot(3);
        api.SyncBackground();
        Assert.Equal([session,"1","2"],Plan);
        Click("2\n2");
        Snapshot(1,456);
        api.Get("/api/overlay");
        api.SyncBackground();
        Assert.NotEqual(session,Plan[0]);
        Assert.Equal([Plan[0],"0","2"],Plan);
        Assert.Equal("剑挡", Assert.Single(files.Load("live_targets.json")!.AsArray()).Text());
    }

    [Fact]
    public void UnlockRetriesSidebarChangeWithoutMoreInput()
    {
        using (LockPlan())
            api.Post("/api/plan-target",new JsonObject { ["id"]=2, ["name"]="剑挡", ["count"]=1 });
        Assert.Equal([session,"0"],Plan);
        api.SyncBackground();
        Assert.Equal([session,"0","2"],Plan);
    }

    [Fact]
    public void UnlockPublishesLatestAckEvenIfDoubleClickLeavesTargetsUnchanged()
    {
        using (LockPlan())
        {
            Click("2");
            api.SyncBackground();
            Assert.Equal("剑挡", Assert.Single(files.Load("live_targets.json")!.AsArray()).Text());
            Click("2\n2");
            api.SyncBackground();
        }
        api.SyncBackground();
        Assert.Empty(files.Load("live_targets.json")!.AsArray());
        Assert.Equal([session,"2"],Plan);
    }

    [Fact]
    public void UnlockRetriesAckAloneWithoutReplayingClicks()
    {
        Click("2\n2");
        using (LockPlan()) api.SyncBackground();
        api.SyncBackground();
        Assert.Equal([session,"2"],Plan);
        Click("2\n2\n2");
        api.SyncBackground();
        api.SyncBackground();
        Assert.Equal([session,"3","2"],Plan);
    }

    [Fact]
    public void NewMatchSupersedesBlockedAcknowledgement()
    {
        using (LockPlan())
        {
            Click("2");
            api.SyncBackground();
            Snapshot(2,456);
            api.SyncBackground();
        }
        api.SyncBackground();
        var plan = Plan;
        Assert.StartsWith("456:",plan[0]);
        Assert.Equal([plan[0],"0","2"],plan);
        Assert.Equal("剑挡*3",Assert.Single(files.Load("live_targets.json")!.AsArray()).Text());
    }
}
