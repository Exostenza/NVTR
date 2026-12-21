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

    // _NvTopps is in the guide, so it's stopped by default. The only side effect found: NVIDIA App's
    // Performance tab shows dots, then N/A, and fills in ~10 s later. Users can keep it running.
    [Fact]
    public void Nvtopps_is_stopped_by_default()
    {
        Assert.False(new AppSettings().KeepNvTopps);
        Assert.True(new RunOptions().StopNvTopps);
    }

    [Fact]
    public void Keeping_nvtopps_leaves_it_out()
    {
        Assert.Equal(new[] { "_NvGSTPlugin", "_DisplayDriverRAS" }, TelemetryEngine.PluginsToStop(stopNvTopps: false));
    }

    [Fact]
    public void Stopping_nvtopps_puts_it_back_in_the_list()
    {
        Assert.Equal(new[] { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" }, TelemetryEngine.PluginsToStop(stopNvTopps: true));
    }

    // 0.0.6 saved "StopNvTopps": false for everyone, since that was its default. That old value
    // mustn't turn into "keep it running" now.
    [Fact]
    public void Settings_saved_by_0_0_6_go_back_to_stopping_nvtopps()
    {
        var loaded = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            """{ "PluginMode": "DisableLoadOnly", "StopNvTopps": false }""", TelemetryEngine.SettingsJsonOptions)!;

        Assert.False(loaded.KeepNvTopps);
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
