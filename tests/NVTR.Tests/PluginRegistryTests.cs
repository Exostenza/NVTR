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

    [Theory]
    [InlineData(Svc + @"\_NvTopps")]
    [InlineData(Svc + @"\Parameters\LocalSystem\_DisplayDriverRAS")]
    [InlineData(Svc + @"\Parameters\LocalSystem\Watchdog")]
    public void Other_keys_only_remove_themselves(string subKey)
    {
        Assert.Equal(new[] { subKey }, TelemetryEngine.EmptyKeysToRemove(subKey));
    }
}
