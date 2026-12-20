using System.Reflection;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class StartupDiagnosticsTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Lists_version_system_data_root_ledger_and_driver()
    {
        var ledger = new LedgerStore(_tmp.Combine("changes.json"));
        ledger.Append(new TrackedChange { SessionId = "s1" });
        ledger.Append(new TrackedChange { SessionId = "s1" });
        ledger.MarkReverted(1, "done");

        var lines = TelemetryEngine.BuildStartupDiagnostics(_tmp.Path, ledger);

        Assert.Contains(lines, l => l.Contains(TelemetryEngine.AppVersion));
        Assert.Contains(lines, l => l.StartsWith("OS: ") && l.Contains("Runtime: "));
        Assert.Contains(lines, l => l.StartsWith("Admin: ") && l.Contains($"DataRoot: {_tmp.Path}"));
        Assert.Contains("Ledger: 1 pending change(s) across 1 session(s), 1 reverted.", lines);
        Assert.Contains(lines, l => l.StartsWith("NVIDIA driver: "));
    }

    [Fact]
    public void Unreadable_ledger_does_not_break_diagnostics()
    {
        string path = _tmp.WriteFile("changes.json", "{}");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var lines = TelemetryEngine.BuildStartupDiagnostics(_tmp.Path, new LedgerStore(path));

        Assert.Contains(lines, l => l.StartsWith("Ledger: (couldn't read"));
    }

    [Theory]
    [InlineData("Windows 10 Pro", "26300", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "22000", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "19045", "Windows 10 Pro")]
    [InlineData("Windows 11 Pro", "26100", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "not a number", "Windows 10 Pro")]
    public void Product_name_says_11_on_11(string product, string build, string expected) =>
        Assert.Equal(expected, TelemetryEngine.FixWindowsProductName(product, build));

    [Fact]
    public void App_version_matches_assembly_version()
    {
        string info = typeof(TelemetryEngine).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.Equal(TelemetryEngine.AppVersion, "v" + info.Split('+')[0]);
    }
}
