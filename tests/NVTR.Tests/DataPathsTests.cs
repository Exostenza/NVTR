using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// DataPaths is static, so anything that calls Initialize can't run in parallel with anything else that does.
[CollectionDefinition("DataPaths", DisableParallelization = true)]
public sealed class DataPathsCollection { }

[Collection("DataPaths")]
public sealed class DataPathsTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private (string Local, string Temp) InitUnderTmp()
    {
        string local = _tmp.Combine("local");
        string temp = _tmp.Combine("temp");
        DataPaths.Initialize(local, temp);
        return (local, temp);
    }

    [Fact]
    public void BackupRoot_is_under_LocalAppData_not_temp()
    {
        DataPaths.Initialize(@"C:\L", @"C:\T");

        Assert.Equal(@"C:\L\NvidiaTelemetryReducer", DataPaths.DataRoot);
        Assert.Equal(@"C:\L\NvidiaTelemetryReducer\backups", DataPaths.BackupRoot);
        Assert.Equal(@"C:\L\NvidiaTelemetryReducer\changes.json", DataPaths.LedgerPath);
        Assert.Equal(@"C:\T\NvidiaLogReducer_Backup", DataPaths.LegacyTempBackupRoot);
    }

    [Fact]
    public void Migrate_copies_old_temp_sessions_and_keeps_source()
    {
        var (local, temp) = InitUnderTmp();
        string source = _tmp.WriteFile(@"temp\NvidiaLogReducer_Backup\20261218_120000\files\C\a.conf", "\"LogLevel\": 4");

        int copied = DataPaths.MigrateLegacyTempBackups();

        Assert.Equal(1, copied);
        string dest = Path.Combine(local, @"NvidiaTelemetryReducer\backups\20261218_120000\files\C\a.conf");
        Assert.Equal("\"LogLevel\": 4", File.ReadAllText(dest));
        Assert.True(File.Exists(source));
        Assert.Equal(0, DataPaths.MigrateLegacyTempBackups());
    }

    [Fact]
    public void Migrate_redoes_a_leftover_partial_copy()
    {
        var (local, _) = InitUnderTmp();
        _tmp.WriteFile(@"temp\NvidiaLogReducer_Backup\20261218_120000\files\C\a.conf", "a");
        _tmp.WriteFile(@"temp\NvidiaLogReducer_Backup\20261218_120000\reg\key.reg", "r");
        _tmp.WriteFile(@"local\NvidiaTelemetryReducer\backups\20261218_120000.partial\files\C\a.conf", "a");

        int copied = DataPaths.MigrateLegacyTempBackups();

        Assert.Equal(1, copied);
        string backups = Path.Combine(local, @"NvidiaTelemetryReducer\backups");
        Assert.True(File.Exists(Path.Combine(backups, @"20261218_120000\reg\key.reg")));
        Assert.False(Directory.Exists(Path.Combine(backups, "20261218_120000.partial")));
    }

    [Fact]
    public void Migrate_does_nothing_without_old_backups()
    {
        InitUnderTmp();

        Assert.Equal(0, DataPaths.MigrateLegacyTempBackups());
    }

    [Fact]
    public void Migrate_leaves_existing_session_alone()
    {
        var (local, _) = InitUnderTmp();
        _tmp.WriteFile(@"temp\NvidiaLogReducer_Backup\20261218_120000\files\C\a.conf", "old");
        string existing = _tmp.WriteFile(@"local\NvidiaTelemetryReducer\backups\20261218_120000\files\C\a.conf", "mine");

        Assert.Equal(0, DataPaths.MigrateLegacyTempBackups());
        Assert.Equal("mine", File.ReadAllText(existing));
    }
}
