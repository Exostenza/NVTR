using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// m_w_h's guide, General a) 1): close NVIDIA App.exe and nvcplui.exe (or ask the user to) before 'after install' changes.
public sealed class NvidiaAppsTests
{
    [Fact]
    public void Nothing_open_means_nothing_to_close() =>
        Assert.Empty(TelemetryEngine.FindOpenNvidiaApps(_ => false));

    [Fact]
    public void Lists_the_open_ones_by_their_friendly_name()
    {
        var open = TelemetryEngine.FindOpenNvidiaApps(process => process == "nvcplui");

        Assert.Equal(new[] { "NVIDIA Control Panel" }, open);
    }

    [Fact]
    public void Looks_for_the_process_names_from_the_guide()
    {
        var asked = new List<string>();

        TelemetryEngine.FindOpenNvidiaApps(process => { asked.Add(process); return true; });

        Assert.Equal(new[] { "NVIDIA App", "nvcplui" }, asked);
    }
}
