// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class LiveSystemPathTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    // A folder left in the pre-install box must not make After-Install changes look like pre-install ones:
    // undo refuses those under system folders.
    [Theory]
    [InlineData("AfterInstallOnly", true)]
    [InlineData("PreInstallOnly", false)]
    [InlineData("Both", false)]
    public void Preinstall_folder_only_counts_when_the_run_uses_it(string scope, bool live)
    {
        string file = _tmp.WriteFile(@"picked\NVIDIA Corporation\a.conf", "x");

        Assert.Equal(live, TelemetryEngine.IsLiveSystemPath(file, Enum.Parse<TargetScope>(scope), _tmp.Combine("picked")));
    }

    [Fact]
    public void File_outside_the_preinstall_folder_is_live() =>
        Assert.True(TelemetryEngine.IsLiveSystemPath(_tmp.WriteFile("a.conf", "x"), TargetScope.Both, _tmp.Combine("picked")));

    [Fact]
    public void Issue_report_lists_the_session_container_plugins() =>
        Assert.Contains(IssueReport.ReadManagedRegistrySnapshot(),
            l => l.Contains(PluginRegistry.SessionConfigKey + @"\_NvGSTPlugin", StringComparison.Ordinal));
}
