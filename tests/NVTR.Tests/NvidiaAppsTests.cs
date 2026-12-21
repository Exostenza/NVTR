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

    // NVIDIA App takes a moment to shut all its processes down after you close it. Checking right away
    // used to say "still open" for something the user had just closed.
    [Fact]
    public async Task Waits_for_an_app_that_is_still_closing()
    {
        int checks = 0;
        var waits = new List<TimeSpan>();

        var open = await TelemetryEngine.WaitForNvidiaAppsToClose(
            process => process == "NVIDIA App" && ++checks < 4,
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500),
            d => { waits.Add(d); return Task.CompletedTask; });

        Assert.Empty(open);
        Assert.Equal(3, waits.Count);
    }

    [Fact]
    public async Task Gives_up_after_the_timeout_and_names_what_is_still_open()
    {
        var waits = new List<TimeSpan>();

        var open = await TelemetryEngine.WaitForNvidiaAppsToClose(
            process => process == "NVIDIA App",
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500),
            d => { waits.Add(d); return Task.CompletedTask; });

        Assert.Equal(new[] { "NVIDIA App" }, open);
        Assert.Equal(10, waits.Count);
    }

    [Fact]
    public async Task Does_not_wait_when_nothing_is_open()
    {
        var waits = new List<TimeSpan>();

        var open = await TelemetryEngine.WaitForNvidiaAppsToClose(
            _ => false, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500),
            d => { waits.Add(d); return Task.CompletedTask; });

        Assert.Empty(open);
        Assert.Empty(waits);
    }
}
