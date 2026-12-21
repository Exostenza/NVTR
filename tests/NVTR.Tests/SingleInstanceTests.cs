using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Two NVTRs at once would stop/start the same services and write the same changes.json.
public sealed class SingleInstanceTests
{
    private static string UniqueName() => @"Local\NVTR.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public void First_one_gets_it()
    {
        using var first = SingleInstance.TryAcquire(UniqueName());

        Assert.NotNull(first);
    }

    [Fact]
    public void Second_one_is_turned_away_while_the_first_runs()
    {
        string name = UniqueName();
        using var first = SingleInstance.TryAcquire(name);

        using var second = SingleInstance.TryAcquire(name);

        Assert.Null(second);
    }

    [Fact]
    public void Can_start_again_once_the_first_one_closed()
    {
        string name = UniqueName();
        SingleInstance.TryAcquire(name)!.Dispose();

        using var again = SingleInstance.TryAcquire(name);

        Assert.NotNull(again);
    }
}
