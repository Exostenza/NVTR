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

        var lines = StartupDiagnostics.BuildStartupDiagnostics(_tmp.Path, ledger);

        Assert.Contains(lines, l => l.Contains(AppInfo.AppVersion));
        Assert.Contains(lines, l => l.StartsWith("OS: ", StringComparison.Ordinal) && l.Contains("Runtime: "));
        Assert.Contains(lines, l => l.StartsWith("Admin: ", StringComparison.Ordinal) && l.Contains($"DataRoot: {_tmp.Path}"));
        Assert.Contains("Ledger: 1 pending change(s) across 1 session(s), 1 reverted.", lines);
        Assert.Contains(lines, l => l.StartsWith("NVIDIA driver: ", StringComparison.Ordinal));
    }

    [Fact]
    public void Damaged_ledger_gets_a_warning_line_with_the_parked_file_and_backups()
    {
        string path = _tmp.WriteFile("changes.json", "{ not json");
        var ledger = new LedgerStore(path);

        var lines = StartupDiagnostics.BuildStartupDiagnostics(_tmp.Path, ledger);

        string expected = StartupDiagnostics.FormatLedgerSetAsideWarning(
            ledger.LastSetAside!, System.IO.Path.Combine(_tmp.Path, "backups"));
        Assert.Contains("[WARN] " + expected, lines);
        Assert.Contains("changes.json couldn't be read, kept as", expected);
        Assert.Contains(ledger.LastSetAside!, expected);
    }

    [Fact]
    public void Healthy_ledger_has_no_warning_line()
    {
        var ledger = new LedgerStore(_tmp.Combine("changes.json"));
        ledger.Append(new TrackedChange { SessionId = "s1" });

        var lines = StartupDiagnostics.BuildStartupDiagnostics(_tmp.Path, ledger);

        Assert.DoesNotContain(lines, l => l.StartsWith("[WARN]", StringComparison.Ordinal));
    }

    [Fact]
    public void Unreadable_ledger_does_not_break_diagnostics()
    {
        string path = _tmp.WriteFile("changes.json", "{}");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var lines = StartupDiagnostics.BuildStartupDiagnostics(_tmp.Path, new LedgerStore(path));

        Assert.Contains(lines, l => l.StartsWith("Ledger: (couldn't read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Windows 10 Pro", "26300", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "22000", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "19045", "Windows 10 Pro")]
    [InlineData("Windows 11 Pro", "26100", "Windows 11 Pro")]
    [InlineData("Windows 10 Pro", "not a number", "Windows 10 Pro")]
    public void Product_name_says_11_on_11(string product, string build, string expected) =>
        Assert.Equal(expected, SystemInfo.FixWindowsProductName(product, build));

    [Fact]
    public void App_version_matches_assembly_version()
    {
        string info = typeof(TelemetryEngine).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.Equal(AppInfo.AppVersion, "v" + info.Split('+')[0]);
    }

    [Fact]
    public void User_guide_shows_the_real_version_and_every_bold_line_is_in_it()
    {
        string[] lines = UserGuideWindow.UserGuideText.Split('\n').Select(l => l.Trim()).ToArray();
        Assert.Contains(AppInfo.AppVersion, lines[0]);
        Assert.All(UserGuideWindow.BoldLines, b => Assert.Contains(b, lines));
    }
}
