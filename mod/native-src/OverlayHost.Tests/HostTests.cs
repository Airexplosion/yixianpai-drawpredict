using System.Diagnostics;
using System.Text;
using Xunit;

public sealed class HostTests
{
    [Theory]
    [InlineData("test_live_enrichment")]
    [InlineData("test_presets_and_targets")]
    [InlineData("test_phase_routes")]
    [InlineData("test_offthread_live_raw_and_reco")]
    [InlineData("test_share_merge_respects_existing_state")]
    [InlineData("test_share_rejects_invalid_or_bomb_without_writes")]
    [InlineData("test_delete_detaches_only_matching_bindings")]
    [InlineData("test_numeric_targets_export_by_name")]
    [InlineData("test_share_round_trip")]
    [InlineData("test_rollback")]
    [InlineData("test_oversize")]
    [InlineData("test_catalog")]
    [InlineData("test_parity")]
    [InlineData("test_torn")]
    [InlineData("test_disable")]
    [InlineData("test_parent_exit")]
    public async Task PublishedHost(string scenario)
    {
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../.."));
        var start = new ProcessStartInfo("python")
        {
            WorkingDirectory=Path.GetFullPath(Path.Combine(project,"../../..")),
            UseShellExecute=false, RedirectStandardError=true, StandardErrorEncoding=Encoding.UTF8,
            ArgumentList={"-B","-X","utf8",Path.Combine(project,"parity.py"),"Native."+scenario}
        };
        using var proc = Process.Start(start);
        var log = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(proc.ExitCode==0,await log);
    }

    [Fact]
    public async Task BackgroundSync_Updates_Reco_Across_Second_Match_Without_Http_Poll()
    {
        string modDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        string hostExe = Path.Combine(modDir, "native", "YxDrawOverlayHost.exe");
        string tempDir = Path.Combine(Path.GetTempPath(), "yxp-bg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "presets.json"),
                "[{\"name\":\"一境\",\"sect\":\"cloud-spirit\",\"cards\":[\"云剑•探云\"]}]", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "routes.json"),
                "{\"enabled\":true,\"active_route\":\"自动\",\"routes\":[{\"name\":\"自动\",\"sect\":\"\",\"stages\":{\"1\":\"一境\",\"2\":\"\",\"3\":\"\",\"4\":\"\",\"5\":\"\"}}]}", Encoding.UTF8);

            var start = new ProcessStartInfo(hostExe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "--headless", "--mod-dir", modDir, "--data-dir", tempDir, "--parent-pid", Environment.ProcessId.ToString() }
            };
            using var proc = Process.Start(start)!;
            try
            {
                string url = await proc.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(string.IsNullOrEmpty(url));

                async Task<string> WaitReco(string expected)
                {
                    string recoPath = Path.Combine(tempDir, "live_reco.txt");
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    string last = "";
                    while (DateTime.UtcNow < deadline)
                    {
                        if (File.Exists(recoPath))
                        {
                            last = File.ReadAllText(recoPath, Encoding.UTF8).Trim();
                            if (last == expected) return last;
                        }
                        await Task.Delay(50);
                    }
                    return last;
                }

                string raw1 = "{\"connected\":true,\"begin_ts\":1001,\"sect_id\":1,\"career_id\":0,\"round\":1,\"phase\":1,\"replace_chance\":2," +
                    "\"hand_cards\":[{\"id\":1000001,\"name\":\"云剑•探云\"},{\"id\":1000010,\"name\":\"剑劈\"}]," +
                    "\"counts\":[[1000001,7],[1000010,7]],\"extra_meta\":[]," +
                    "\"pool_catalog\":[{\"id\":1000001,\"name\":\"云剑•探云\",\"phase\":1,\"deck\":\"sect\",\"initial_copies\":8}," +
                    "{\"id\":1000010,\"name\":\"剑劈\",\"phase\":1,\"deck\":\"sect\",\"initial_copies\":8}]}";
                File.WriteAllText(Path.Combine(tempDir, "live_raw.json"), raw1, Encoding.UTF8);
                Assert.Equal("1000010", await WaitReco("1000010"));

                // Match 1 ends -> lobby disconnect
                File.WriteAllText(Path.Combine(tempDir, "live_raw.json"), "{\"connected\":false}", Encoding.UTF8);
                Assert.Equal("0", await WaitReco("0"));

                // Match 2 starts with different begin_ts & different non-target hand card (1000005), ZERO HTTP polls!
                string raw2 = "{\"connected\":true,\"begin_ts\":2002,\"sect_id\":1,\"career_id\":0,\"round\":1,\"phase\":1,\"replace_chance\":3," +
                    "\"hand_cards\":[{\"id\":1000001,\"name\":\"云剑•探云\"},{\"id\":1000005,\"name\":\"护身灵气\"}]," +
                    "\"counts\":[],\"extra_meta\":[]," +
                    "\"pool_catalog\":[{\"id\":1000001,\"name\":\"云剑•探云\",\"phase\":1,\"deck\":\"sect\",\"initial_copies\":8}," +
                    "{\"id\":1000005,\"name\":\"护身灵气\",\"phase\":1,\"deck\":\"sect\",\"initial_copies\":8}]}";
                File.WriteAllText(Path.Combine(tempDir, "live_raw.json"), raw2, Encoding.UTF8);
                Assert.Equal("1000005", await WaitReco("1000005"));
            }
            finally
            {
                if (!proc.HasExited) proc.Kill(true);
                await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
