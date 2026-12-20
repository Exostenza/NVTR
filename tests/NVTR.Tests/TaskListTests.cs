using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class TaskListTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    // m_w_h dropped NvSupportNvtopps / NvSupportTelemetry from the guide as inert, so #8 is gone.
    // The other ids stay as they were so saved settings and old ledgers still line up.
    [Fact]
    public void Task_8_is_gone_and_the_rest_keep_their_ids()
    {
        Assert.Equal(new[] { "1", "2", "3", "4", "5", "6", "7", "9", "10" }, TelemetryEngine.CreateDefaultTasks().Select(t => t.Id));
        Assert.DoesNotContain("8", TelemetryEngine.GetDefaultTaskEnabledMap().Keys);
    }

    [Fact]
    public void Settings_saved_with_task_8_still_load()
    {
        var engine = new TelemetryEngine(_tmp.Combine("backups"), new LedgerStore(_tmp.Combine("changes.json")));
        var saved = TelemetryEngine.GetDefaultTaskEnabledMap();
        saved["8"] = true;
        saved["5"] = true;

        engine.ApplyTaskStates(saved);

        Assert.True(engine.Tasks.Single(t => t.Id == "5").Enabled);
        Assert.DoesNotContain(engine.Tasks, t => t.Id == "8");
    }
}
