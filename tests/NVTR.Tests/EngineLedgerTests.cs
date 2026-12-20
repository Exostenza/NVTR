using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class EngineLedgerTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly TelemetryEngine _engine;
    private readonly List<string> _log = new();

    public EngineLedgerTests()
    {
        _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));
        _engine = new TelemetryEngine(_tmp.Combine("data", "backups"), _ledger);
    }

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private List<string> Roots => new() { _tmp.Combine("nvidia") };

    private string WriteConf(string content) => _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", content);

    [Fact]
    public void Write_records_hashes_and_backup()
    {
        string conf = WriteConf("{ \"LogLevel\": 4 }");
        string originalHash = Hashing.Sha256File(conf);

        _engine.RunTask1Conf(Roots, Log);

        var entry = Assert.Single(_ledger.Load().Changes);
        Assert.Equal(ChangeKind.FileModified, entry.Kind);
        Assert.Equal(conf, entry.TargetPath);
        Assert.Equal(originalHash, entry.OriginalSha256);
        Assert.Equal(Hashing.Sha256File(conf), entry.AfterSha256);
        Assert.Equal(_engine.SessionId, entry.SessionId);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(entry.BackupPath!));
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
    }

    [Fact]
    public void Second_apply_on_unchanged_file_records_nothing()
    {
        WriteConf("{ \"LogLevel\": 4 }");

        _engine.RunTask1Conf(Roots, Log);
        _engine.RunTask1Conf(Roots, Log);

        var entry = Assert.Single(_ledger.Load().Changes);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(entry.BackupPath!));
    }

    [Fact]
    public void Second_change_in_same_session_gets_its_own_backup()
    {
        // e.g. NvTelemetry.json gets hit by Task #2 (*.json) and then Task #10 in the same run.
        string conf = WriteConf("{ \"LogLevel\": 4 }");
        _engine.RunTask1Conf(Roots, Log);
        File.WriteAllText(conf, "{ \"LogLevel\": 5 }");

        _engine.RunTask1Conf(Roots, Log);

        var changes = _ledger.Load().Changes;
        Assert.Equal(2, changes.Count);
        Assert.NotEqual(changes[0].BackupPath, changes[1].BackupPath);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(changes[0].BackupPath!));
        Assert.Equal("{ \"LogLevel\": 5 }", File.ReadAllText(changes[1].BackupPath!));
        Assert.Equal(changes[1].OriginalSha256, Hashing.Sha256File(changes[1].BackupPath!));
    }
}
