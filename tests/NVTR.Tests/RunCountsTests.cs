// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// What a run says it did has to be what it did.
public sealed class RunCountsTests : IDisposable
{
    private const string Local = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem\Parameters\LocalSystem";

    private readonly TempDir _tmp = new();
    private readonly List<string> _log = new();
    private readonly string _hivePath = @"Software\NVTR-counts-tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _hive;

    public RunCountsTests() => _hive = Registry.CurrentUser.CreateSubKey(_hivePath, writable: true);

    public void Dispose()
    {
        _tmp.Dispose();
        _hive.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_hivePath, throwOnMissingSubKey: false);
    }

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), new LedgerStore(_tmp.Combine("data", "changes.json")),
        _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), Array.Empty<string>(), new[] { _tmp.Combine("Windows") }),
        hive: _hive);

    private RunCounts Run(params string[] ids)
    {
        var engine = NewEngine();
        return engine.Execute(new RunOptions
        {
            Scope = TargetScope.PreInstallOnly,
            PreInstallPath = _tmp.Combine("extracted"),
            SelectedTasks = engine.Tasks.Where(t => ids.Contains(t.Id)).ToList()
        }, Log).Counts;
    }

    private string Write(string name, string text) => _tmp.WriteFile(@"extracted\" + name, text);

    private static (int, int, int, int) All(RunCounts c) => (c.Changed, c.AlreadySet, c.Failed, c.Unexpected);

    [Fact]
    public void Second_run_says_already_set_for_every_task()
    {
        Write("a.conf", "{ \"LogLevel\": 4 }");
        Write("NvTelemetry.json", "{\n  \"logSizeLimit\": 1,\n  \"u\": \"prod.otel.kaizen.nvidia.com/api\"\n}\n");
        Write("product-config.json", "{ \"level\": \"debug\" }");
        Write("c.nvi", "\"LogLevel\" value=\"4\"");
        Write(@"Display.NvContainer\arguments.txt", "-l\r\n4\r\n-d\r\n");
        Write(@"Display.Driver\nv.inf", "HKR,,LogLevel,%REG_DWORD%,0x00000004\r\n");
        string[] ids = { "1", "2", "3", "4", "7", "10" };

        Assert.Equal((7, 0, 0, 0), All(Run(ids)));
        var second = Run(ids);

        Assert.Equal((0, 7, 0, 0), All(second));
        Assert.Null(second.ProblemText());
        Assert.StartsWith("Header: Completed: 0 changed, 7 already set, 0 failed.", _log[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_file_counts_as_failed_and_the_rest_goes_on()
    {
        using var held = File.Open(Write("a.conf", "{ \"LogLevel\": 4 }"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Write("b.conf", "{ \"LogLevel\": 4 }");

        var counts = Run("1");

        Assert.Equal((1, 0, 1, 0), All(counts));
        Assert.Contains("1 couldn't be changed", counts.ProblemText());
        Assert.StartsWith("Warning: Finished with problems: 1 changed, 0 already set, 1 failed.", _log[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", "a.conf", "{ \"LogVerbosity\": 4 }")]
    [InlineData("2", "NvTelemetry.json", "{ \"verbosity\": 4 }")]
    [InlineData("2", "product-config.json", "{ \"level\": \"trace\" }")]
    [InlineData("3", "NvContainerUser.nvi", "<x/>")]
    [InlineData("4", @"Display.NvContainer\arguments.txt", "--log\n4\n")]
    [InlineData("7", @"Display.Driver\a.inf", "HKR,,Verbosity,,4\n")]
    [InlineData("10", "NvTelemetry.json", "{ \"u\": \"new.nvidia.com\" }")]
    public void Setting_that_moved_is_reported(string id, string file, string text)
    {
        Write(file, text);

        Assert.Equal((0, 0, 0, 1), All(Run(id)));
        Assert.Contains(_log, l => l.StartsWith("Warning: [WARN]", StringComparison.Ordinal) && l.Contains("NVIDIA may have changed it", StringComparison.Ordinal));
    }

    [Fact]
    public void Files_that_never_had_it_are_not_a_problem()
    {
        Write("a.conf", "{ \"LogLevel\": 0 }");
        Write("b.conf", "{ }");
        Write("strings.json", "{ \"level\": \"debug\" }");
        // Older NVIDIA App versions have this file without a collectorUrl.
        Write(@"www\assets\config\config.json", "{ \"theme\": \"dark\" }");
        // All there is without NVIDIA App.
        Write("DisplayDriver.nvi", "<x/>");
        Write("PhysX.nvi", "<x/>");

        Assert.Equal((0, 1, 0, 0), All(Run("1", "2", "3", "4", "10")));
    }

    [Theory]
    [InlineData("-r -l 3 -p 1", 3, 0, 0)]
    [InlineData("-r -l 0 -p 1", 2, 1, 0)]
    [InlineData("--log=3", 2, 0, 1)]
    [InlineData(null, 2, 0, 0)]
    public void Watchdog_parameters_are_counted(string? parameters, int changed, int already, int unexpected)
    {
        using (var key = _hive.CreateSubKey(Local + @"\Watchdog\Session"))
        {
            if (parameters != null) key.SetValue("Parameters", parameters);
        }
        var engine = NewEngine();

        engine.RunTask9PostInstallRegistry(Log);

        Assert.Equal((changed, already, 0, unexpected), All(engine.Writer.Counts));
    }

    [Fact]
    public void One_registry_value_that_fails_does_not_stop_the_others()
    {
        _hive.CreateSubKey(Local + @"\NvcDispCorePlugin").Dispose();
        // Nothing can be created under a volatile key unless it's volatile too, so Watchdog's value goes in but not this one.
        using (_hive.CreateSubKey(Local + @"\Watchdog", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile)) { }
        var engine = NewEngine();

        Assert.False(engine.Writer.SetTrackedRegistryValue(Local + @"\Watchdog\New", "LogLevel", 0, RegistryValueKind.DWord, Log));
        engine.RunTask9PostInstallRegistry(Log);

        Assert.Equal((2, 0, 1, 0), All(engine.Writer.Counts));
    }
}
