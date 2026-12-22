// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.ServiceProcess;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class StoppedServicesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string _path;
    private readonly StoppedServices _stopped;

    public StoppedServicesTests()
    {
        _path = _tmp.Combine("data", "services-stopped.txt");
        _stopped = new StoppedServices(_path, new[] { "Display", "App" });
    }

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Nothing_written_means_nothing_stopped()
    {
        Assert.Empty(_stopped.Load());
        _stopped.Remove("App");
        _stopped.Clear();
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Added_one_at_a_time_and_gone_once_all_are_running()
    {
        _stopped.Add(new[] { "App" });
        _stopped.Add(new[] { "Display" });
        _stopped.Add(new[] { "app" });
        Assert.Equal(new[] { "Display", "App" }, _stopped.Load());

        _stopped.Remove("App");
        Assert.Equal(new[] { "Display" }, _stopped.Load());
        _stopped.Remove("display");
        Assert.False(File.Exists(_path));
    }

    // Anything can write that file, and NVTR runs as admin.
    [Fact]
    public void Other_services_in_the_file_are_ignored()
    {
        _tmp.WriteFile(@"data\services-stopped.txt", "RemoteRegistry\r\n app \r\n\r\nApp\r\n\0garbage");
        Assert.Equal(new[] { "App" }, _stopped.Load());
    }

    [Theory]
    [InlineData(ServiceControllerStatus.Stopped, ServiceStartMode.Automatic, true)]
    [InlineData(ServiceControllerStatus.StopPending, ServiceStartMode.Manual, true)]
    [InlineData(ServiceControllerStatus.Stopped, ServiceStartMode.Disabled, false)]
    [InlineData(ServiceControllerStatus.Running, ServiceStartMode.Automatic, false)]
    [InlineData(ServiceControllerStatus.StartPending, ServiceStartMode.Automatic, false)]
    public void Only_stopped_and_not_disabled_needs_a_start(ServiceControllerStatus status, ServiceStartMode mode, bool expected) =>
        Assert.Equal(expected, NvidiaServiceControl.NeedsStart(status, mode));

    [Fact]
    public void Question_names_the_services() =>
        Assert.Contains("• Display\n• App", StoppedServices.Question(new[] { "Display", "App" }));
}
