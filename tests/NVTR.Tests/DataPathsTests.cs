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
    public void Migrate_skips_a_session_that_is_a_junction()
    {
        var (local, _) = InitUnderTmp();
        string secret = _tmp.WriteFile(@"elsewhere\secret.txt", "not yours");
        _tmp.CreateJunction(@"temp\NvidiaLogReducer_Backup\20261218_120000", Path.GetDirectoryName(secret)!);

        Assert.Equal(0, DataPaths.MigrateLegacyTempBackups());
        Assert.False(Directory.Exists(Path.Combine(local, @"NvidiaTelemetryReducer\backups\20261218_120000")));
    }

    [Fact]
    public void Migrate_does_not_follow_a_junction_inside_a_session()
    {
        var (local, _) = InitUnderTmp();
        _tmp.WriteFile(@"temp\NvidiaLogReducer_Backup\20261218_120000\files\C\a.conf", "a");
        string secret = _tmp.WriteFile(@"elsewhere\secret.txt", "not yours");
        _tmp.CreateJunction(@"temp\NvidiaLogReducer_Backup\20261218_120000\files\link", Path.GetDirectoryName(secret)!);

        Assert.Equal(1, DataPaths.MigrateLegacyTempBackups());
        string session = Path.Combine(local, @"NvidiaTelemetryReducer\backups\20261218_120000");
        Assert.True(File.Exists(Path.Combine(session, @"files\C\a.conf")));
        Assert.False(Directory.Exists(Path.Combine(session, @"files\link")));
    }

    [Fact]
    public void IsReparsePoint_tells_junctions_from_folders()
    {
        string real = _tmp.Combine("real");
        Directory.CreateDirectory(real);
        _tmp.CreateJunction("link", real);

        Assert.False(DataPaths.IsReparsePoint(real));
        Assert.True(DataPaths.IsReparsePoint(_tmp.Combine("link")));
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
