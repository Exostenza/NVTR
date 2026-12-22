// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Text.Json;
using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class DriverUpdateTests : IDisposable
{
    private const string Old = "32.0.16.2147";
    private const string New = "32.0.16.2201";
    private const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    private readonly string _hivePath = @"Software\NVTR-driver-tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _hive;

    public DriverUpdateTests() => _hive = Registry.CurrentUser.CreateSubKey(_hivePath, writable: true);

    public void Dispose()
    {
        _hive.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_hivePath, throwOnMissingSubKey: false);
    }

    private static List<TaskItem> Tasks(params string[] enabled)
    {
        var tasks = TaskCatalog.CreateDefaultTasks();
        foreach (var t in tasks) t.Enabled = enabled.Contains(t.Id);
        return tasks;
    }

    private void Adapter(string key, string provider, string? version)
    {
        using var k = _hive.CreateSubKey(DisplayClass + @"\" + key);
        k.SetValue("ProviderName", provider);
        if (version != null) k.SetValue("DriverVersion", version);
    }

    [Fact]
    public void Changed_driver_asks_and_names_the_versions_and_tasks()
    {
        string? question = DriverUpdate.Question(Old, New, DriverUpdate.TasksToReapply(Tasks("1", "6")));

        Assert.NotNull(question);
        Assert.Contains("621.47 to 622.01", question);
        Assert.Contains("(#1, #6)", question);
    }

    [Theory]
    [InlineData(null, New)]
    [InlineData("", New)]
    [InlineData(Old, null)]
    [InlineData(Old, Old)]
    public void Nothing_to_ask(string? last, string? current) =>
        Assert.Null(DriverUpdate.Question(last, current, Tasks("1")));

    [Fact]
    public void Pre_install_and_disabled_tasks_are_left_out()
    {
        Assert.Equal(new[] { "2" }, DriverUpdate.TasksToReapply(Tasks("2", "7")).Select(t => t.Id));
        Assert.Null(DriverUpdate.Question(Old, New, DriverUpdate.TasksToReapply(Tasks("7"))));
    }

    [Theory]
    [InlineData("32.0.16.2147", "621.47")]
    [InlineData("31.0.15.0042", "500.42")]
    [InlineData("32.0.16.2147, 32.0.15.6094", "621.47, 560.94")]
    [InlineData("weird", "weird")]
    [InlineData("1.2.x.4", "1.2.x.4")]
    public void Short_version(string windows, string expected) =>
        Assert.Equal(expected, DriverUpdate.ShortVersion(windows));

    [Fact]
    public void Reads_only_NVIDIA_adapters_in_a_stable_order()
    {
        Adapter("0000", "Intel Corporation", "31.0.101.1");
        Adapter("0001", "NVIDIA", New);
        Adapter("0002", "NVIDIA", Old);
        Adapter("0003", "NVIDIA", New);
        Adapter("0004", "NVIDIA", null);
        Adapter("Configuration", "NVIDIA", "9.9.9.9");

        Assert.Equal($"{Old}, {New}", SystemInfo.ReadNvidiaDriverVersion(_hive));
    }

    [Fact]
    public void No_NVIDIA_adapter_reads_as_unknown()
    {
        Assert.Null(SystemInfo.ReadNvidiaDriverVersion(_hive));
        Adapter("0000", "Intel Corporation", "31.0.101.1");
        Assert.Null(SystemInfo.ReadNvidiaDriverVersion(_hive));
    }

    [Fact]
    public void Driver_survives_the_settings_file_and_older_files_have_none()
    {
        string json = JsonSerializer.Serialize(new AppSettings { LastDriver = Old }, SettingsStore.SettingsJsonOptions);
        Assert.Equal(Old, JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.SettingsJsonOptions)!.LastDriver);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}", SettingsStore.SettingsJsonOptions)!.LastDriver);
    }
}
