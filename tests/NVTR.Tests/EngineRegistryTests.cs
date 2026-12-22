// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Tasks #6 and #9 and their undo against a throwaway key under HKCU that stands in for HKLM.
public sealed class EngineRegistryTests : IDisposable
{
    private const string Parent = @"Software\NVTR-engine-tests";
    private const string Service = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";
    private const string Local = Service + @"\Parameters\LocalSystem";
    private const string Session = Service + @"\Parameters\Session";

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();
    private readonly string _hivePath = Parent + "\\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _hive;

    public EngineRegistryTests()
    {
        _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));
        _hive = Registry.CurrentUser.CreateSubKey(_hivePath, writable: true);
        using var _ = _hive.CreateSubKey(Local);
    }

    public void Dispose()
    {
        _tmp.Dispose();
        _hive.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_hivePath, throwOnMissingSubKey: false);
        using (var parent = Registry.CurrentUser.OpenSubKey(Parent))
        {
            if (parent is not { SubKeyCount: 0 }) return;
        }
        Registry.CurrentUser.DeleteSubKey(Parent, throwOnMissingSubKey: false);
    }

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), _ledger,
        _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), Array.Empty<string>(), new[] { _tmp.Combine("Windows") }),
        hive: _hive);

    private void Set(string key, string name, object value, RegistryValueKind kind)
    {
        using var k = _hive.CreateSubKey(key, writable: true);
        k.SetValue(name, value, kind);
    }

    private (object? Value, RegistryValueKind Kind) Get(string key, string name)
    {
        using var k = _hive.OpenSubKey(key);
        object? value = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return (value, value == null ? RegistryValueKind.None : k!.GetValueKind(name));
    }

    private bool Exists(string key)
    {
        using var k = _hive.OpenSubKey(key);
        return k != null;
    }

    [Fact]
    public void Task6_sets_DisableLoad_in_the_three_places_and_undo_removes_the_keys_it_made()
    {
        Assert.True(NewEngine().RunTask6DriverTelemetryPlugins(Log));

        foreach (string root in new[] { Service, Local, Session })
        {
            Assert.Equal((1, RegistryValueKind.DWord), Get(root + @"\_NvGSTPlugin", "DisableLoad"));
            Assert.Equal((1, RegistryValueKind.DWord), Get(root + @"\_DisplayDriverRAS", "DisableLoad"));
            Assert.False(Exists(root + @"\_NvTopps"));
        }
        Assert.Equal(6, _ledger.Load().Changes.Count);

        Assert.Equal((6, 0), (NewEngine().UndoEntries(Log).Restored, _ledger.Load().Changes.Count(c => !c.Reverted)));
        Assert.False(Exists(Session));
        Assert.False(Exists(Service + @"\_NvGSTPlugin"));
        Assert.True(Exists(Local));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Task6_says_so_when_nvtopps_should_run_but_is_still_stopped_from_before(bool stopped)
    {
        if (stopped) Set(Local + @"\_NvTopps", "DisableLoad", 1, RegistryValueKind.DWord);

        NewEngine().RunTask6DriverTelemetryPlugins(Log);

        Assert.Equal(stopped, _log.Any(l => l.Contains("_NvTopps is still stopped", StringComparison.Ordinal)));
    }

    [Fact]
    public void Second_run_says_already_set_and_records_nothing()
    {
        NewEngine().RunTask6DriverTelemetryPlugins(Log);
        _log.Clear();

        NewEngine().RunTask6DriverTelemetryPlugins(Log);

        Assert.Equal(6, _log.Count(l => l.StartsWith("Info: [REG] Already set: HKLM\\", StringComparison.Ordinal)));
        Assert.Equal(6, _ledger.Load().Changes.Count);
    }

    [Fact]
    public void Task9_keeps_the_value_type_and_the_raw_text_and_undo_restores_them()
    {
        const string before = @"-f %ProgramData%\x.log -r -l 3 -p 100";
        Set(Local + @"\Watchdog", "LogLevel", 4, RegistryValueKind.DWord);
        Set(Local + @"\Watchdog\Session", "Parameters", before, RegistryValueKind.ExpandString);

        Assert.True(NewEngine().RunTask9PostInstallRegistry(Log));

        Assert.Equal((0, RegistryValueKind.DWord), Get(Local + @"\Watchdog", "LogLevel"));
        Assert.Equal((0, RegistryValueKind.DWord), Get(Local + @"\NvcDispCorePlugin", "LogLevel"));
        Assert.Equal((before.Replace("-l 3", "-l 0", StringComparison.Ordinal), RegistryValueKind.ExpandString),
            Get(Local + @"\Watchdog\Session", "Parameters"));
        Assert.Equal(2, Directory.GetFiles(_tmp.Combine("data", "backups"), "*.reg", SearchOption.AllDirectories).Length);

        Assert.Equal(3, NewEngine().UndoEntries(Log).Restored);
        Assert.Equal((4, RegistryValueKind.DWord), Get(Local + @"\Watchdog", "LogLevel"));
        Assert.Equal((before, RegistryValueKind.ExpandString), Get(Local + @"\Watchdog\Session", "Parameters"));
        Assert.False(Exists(Local + @"\NvcDispCorePlugin"));
    }

    [Fact]
    public void Undo_skips_a_value_changed_since_and_keeps_a_key_that_has_other_values()
    {
        NewEngine().RunTask6DriverTelemetryPlugins(Log);
        Set(Service + @"\_NvGSTPlugin", "DisableLoad", 7, RegistryValueKind.DWord);
        Set(Local + @"\_NvGSTPlugin", "Other", "x", RegistryValueKind.String);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal((5, 1, 0), (summary.Restored, summary.SkippedExternal, summary.Failed));
        Assert.Equal((7, RegistryValueKind.DWord), Get(Service + @"\_NvGSTPlugin", "DisableLoad"));
        Assert.Equal(("x", RegistryValueKind.String), Get(Local + @"\_NvGSTPlugin", "Other"));
        Assert.Equal((null, RegistryValueKind.None), Get(Local + @"\_NvGSTPlugin", "DisableLoad"));
    }

    [Fact]
    public void Without_the_NVIDIA_service_nothing_is_written()
    {
        _hive.DeleteSubKeyTree("SYSTEM");

        Assert.True(NewEngine().RunTask6DriverTelemetryPlugins(Log));
        Assert.False(NewEngine().RunTask9PostInstallRegistry(Log));

        Assert.False(Exists("SYSTEM"));
        Assert.Empty(_ledger.Load().Changes);
    }
}
