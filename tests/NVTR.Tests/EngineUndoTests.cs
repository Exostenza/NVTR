using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class EngineUndoTests : IDisposable
{
    private sealed class FakeScope(bool active) : ITrustedInstallerScope
    {
        public bool IsActive { get; } = active;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<FakeScope> _scopes = new();
    private readonly List<string> _log = new();
    private bool _tiAvailable = true;

    public EngineUndoTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), _ledger, _ =>
    {
        var scope = new FakeScope(_tiAvailable);
        _scopes.Add(scope);
        return scope;
    }, () => new UndoTargets(
        _tmp.Combine("data", "backups"),
        new[] { _tmp.Combine("nvidia"), _tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x") },
        new[] { _tmp.Combine("Windows") }));

    [Fact]
    public void Entry_from_a_driver_package_that_is_gone_is_skipped_not_flagged()
    {
        // Applied on an older driver, then updated: the old DriverStore package isn't a trusted root anymore,
        // but that's normal, not a forged ledger.
        string backup = _tmp.WriteFile(@"data\backups\s1\files\x.conf", "{ \"LogLevel\": 4 }");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = _tmp.Combine(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_old\x.conf"),
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup),
            AfterSha256 = "B"
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.SkippedExternal);
        Assert.Equal(0, summary.Failed);
        Assert.DoesNotContain(_log, l => l.Contains("changes.json"));
    }

    [Fact]
    public void Forged_ledger_entry_is_refused_and_target_left_alone()
    {
        // What a non-admin process could append to changes.json: "restore" its own file over something outside NVIDIA's folders.
        string victim = _tmp.WriteFile(@"Windows\System32\something.json", "original");
        string payload = _tmp.WriteFile(@"data\backups\s1\files\payload.json", "planted");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified,
            IsLiveSystem = true,
            TargetPath = victim,
            BackupPath = payload,
            OriginalSha256 = Hashing.Sha256File(payload),
            AfterSha256 = Hashing.Sha256File(victim)
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("original", File.ReadAllText(victim));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Contains(_log, l => l.Contains("changes.json"));
    }

    private List<string> Roots => new() { _tmp.Combine("nvidia") };

    [Fact]
    public void Undo_restores_file_written_by_apply()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(conf));
        Assert.True(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.Empty(_scopes);
    }

    [Fact]
    public void Undo_skips_file_changed_after_apply()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        File.WriteAllText(conf, "{ \"LogLevel\": 2, \"newDriver\": true }");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.SkippedExternal);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 2, \"newDriver\": true }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
    }

    [Fact]
    public void Undo_walks_newest_first_so_double_changes_come_back_whole()
    {
        // #2 sets logLevel, then #10 kills the endpoint, both on the same NvTelemetry.json
        const string original = "{\n  \"logLevel\": 3,\n  \"endpoint\": \"https://prod.otel.kaizen.nvidia.com\"\n}";
        string json = _tmp.WriteFile(@"nvidia\NvTelemetry\NvTelemetry.json", original);
        var engine = NewEngine();
        engine.RunTask2Json(Roots, Log);
        engine.RunTask10TelemetryEndpoint(Roots, Log);
        Assert.Equal(2, _ledger.Load().Changes.Count);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(2, summary.Restored);
        Assert.Equal(original, File.ReadAllText(json));
    }

    [Fact]
    public void Undo_restores_deleted_file()
    {
        string backup = _tmp.WriteFile(@"data\backups\s1\files\C\x\McpServerPlugin.dll", "dll bytes");
        string target = _tmp.Combine("nvidia", "Plugins", "aiuser", "McpServerPlugin.dll");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileDeleted,
            IsLiveSystem = true,
            TargetPath = target,
            BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup)
        });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("dll bytes", File.ReadAllText(target));
    }

    [Fact]
    public void Missing_backup_counts_as_failed()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        File.Delete(_ledger.Load().Changes[0].BackupPath!);

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.Contains(_log, l => l.Contains("backup", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Already_reverted_entries_are_left_alone()
    {
        string conf = _tmp.WriteFile(@"nvidia\nvtopps\nvtopps.conf", "{ \"LogLevel\": 4 }");
        NewEngine().RunTask1Conf(Roots, Log);
        NewEngine().UndoEntries(Log);
        File.WriteAllText(conf, "{ \"LogLevel\": 0 }");

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(0, summary.Restored + summary.AlreadyOriginal + summary.SkippedExternal + summary.Failed);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
    }

    [Fact]
    public void Undo_marks_failed_when_trustedinstaller_unavailable()
    {
        string conf = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\x.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine("System32") };
        NewEngine().RunTask1Conf(roots, Log);
        _tiAvailable = false;
        _scopes.Clear();

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.Equal(0, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(conf));
        Assert.False(Assert.Single(_ledger.Load().Changes).Reverted);
        Assert.True(Assert.Single(_scopes).Disposed);
        Assert.Contains(_log, l => l.Contains("TrustedInstaller"));
    }

    [Fact]
    public void Undo_restores_driverstore_file_inside_trustedinstaller_scope()
    {
        string conf = _tmp.WriteFile(@"System32\DriverStore\FileRepository\nv_dispi.inf_amd64_x\Display.NvContainer\x.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine("System32") };
        NewEngine().RunTask1Conf(roots, Log);
        _scopes.Clear();

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Restored);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(conf));
        Assert.True(Assert.Single(_scopes).Disposed);
    }
}
