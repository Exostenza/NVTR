using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Issue #21: on newer drivers (635.05) the session container loads _NvGSTPlugin from plugins\Session
// and reads its config from Parameters\Session, which the guide's two paths don't cover.
public sealed class PluginRegistryTests
{
    private const string Svc = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";

    [Fact]
    public void Disableload_goes_to_all_three_container_configs()
    {
        Assert.Equal(
            new[] { Svc, Svc + @"\Parameters\LocalSystem", Svc + @"\Parameters\Session" },
            TelemetryEngine.PluginRegistryRoots);
    }

    [Fact]
    public void Undo_also_clears_an_empty_session_key_we_created()
    {
        Assert.Equal(
            new[] { Svc + @"\Parameters\Session\_NvGSTPlugin", Svc + @"\Parameters\Session" },
            TelemetryEngine.EmptyKeysToRemove(Svc + @"\Parameters\Session\_NvGSTPlugin"));
    }

    // NVIDIA App's Performance tab reads its live numbers through _NvTopps. With it stopped the tab shows
    // dots, then N/A, and only fills in ~10 s later, so it's opt-in.
    [Fact]
    public void Nvtopps_is_left_alone_by_default()
    {
        Assert.Equal(new[] { "_NvGSTPlugin", "_DisplayDriverRAS" }, TelemetryEngine.PluginsToStop(stopNvTopps: false));
    }

    [Fact]
    public void Nvtopps_is_stopped_only_when_asked()
    {
        Assert.Equal(new[] { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" }, TelemetryEngine.PluginsToStop(stopNvTopps: true));
    }

    [Fact]
    public void Settings_and_runs_default_to_leaving_nvtopps_alone()
    {
        Assert.False(new AppSettings().StopNvTopps);
        Assert.False(new RunOptions().StopNvTopps);
    }

    [Theory]
    [InlineData(Svc + @"\_NvTopps")]
    [InlineData(Svc + @"\Parameters\LocalSystem\_DisplayDriverRAS")]
    [InlineData(Svc + @"\Parameters\LocalSystem\Watchdog")]
    public void Other_keys_only_remove_themselves(string subKey)
    {
        Assert.Equal(new[] { subKey }, TelemetryEngine.EmptyKeysToRemove(subKey));
    }
}
