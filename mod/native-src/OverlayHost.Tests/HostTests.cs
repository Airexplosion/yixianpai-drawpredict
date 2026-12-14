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
}
